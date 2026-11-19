using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using EwidencjaHomeLab.Data;
using EwidencjaHomeLab.Extensions.Contracts;
using EwidencjaHomeLab.Extensions.Data;
using EwidencjaHomeLab.Extensions.Gateway;
using EwidencjaHomeLab.Extensions.Runtime;
using EwidencjaHomeLab.Extensions.Security;
using EwidencjaHomeLab.Extensions.UI;
using EwidencjaHomeLab.Localization;
using Avalonia.Platform.Storage;
using EwidencjaHomeLab.Extensions.Files;

namespace EwidencjaHomeLab.Extensions.Manager;

public enum ExtensionState { Disabled, Starting, Running, Failed, Invalid, Blocked }


/// <summary>Rozszerzenie znalezione w katalogu Extensions (Invalid = zły manifest lub plik; nigdy nie jest uruchamiane).</summary>
public sealed class InstalledExtension
{
    
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Directory { get; init; }
    public ExtensionManifest? Manifest { get; init; }
    public string EntryPointPath { get; init; } = "";
    public ExtensionState State { get; internal set; }
    public string? Error { get; internal set; }

    internal ExtensionProcess? Process { get; set; }
    /// <summary>Wynik analizy statycznej paczki (liczony przy wykrywaniu i przed każdym startem).</summary>
    public AnalysisReport? Analysis { get; internal set; }
    
    
    
}



/// <summary>
/// Extension Manager: wykrywanie pakietów (manifest.json), zgody użytkownika, uruchamianie i zatrzymywanie workerów.
/// Aplikacja nie ładuje kodu rozszerzeń do swojego procesu: robi to wyłącznie ExtensionWorker.
/// </summary>
public sealed class ExtensionManager
{
    private readonly PermissionManager _perms = new();
    private readonly ExtensionAudit _audit = new();
    private readonly ExtensionDataService _data;
    private readonly ExtensionGateway _gateway;
    private readonly ExtensionGrid _devicesGrid;
    private readonly RuntimeLimits _limits = new();
    private readonly List<InstalledExtension> _extensions = new();
    private readonly ExtensionActions _actions;
    private readonly FileExportService _files = new();
    private readonly InvocationTracker _invocations = new();
    private readonly DatasetService _datasets;
    private readonly FileUploadService _uploads;
    
    
    internal ExtensionManager(InwentarzRepository repo, RejestrZmian rejestr, ExtensionGrid devicesGrid, ExtensionActions actions)
    {
        _datasets = new DatasetService(repo);
        _uploads = new FileUploadService(_files);   // <-- brakowało
        
        _devicesGrid = devicesGrid;
        _actions = actions;
        _data = new ExtensionDataService(repo, rejestr);
        _gateway = new ExtensionGateway(_perms, new PolicyEngine(_perms.ConfirmWrites), _data, devicesGrid,
            actions, _files, _uploads, _invocations, _datasets, _audit, _limits);
        _gateway.Log = text => Message?.Invoke(text);
        _perms.Changed += OnPermissionsChanged;
    }
    
    /// <summary>Okno zapisu pliku (ustawia je okno główne): (proponowana nazwa, nazwa rozszerzenia) -> wybrany plik albo null.</summary>
    public Func<string, string, Task<IStorageFile?>>? PickSaveFile
    {
        get => _files.PickSaveFile;
        set => _files.PickSaveFile = value;
    }
    
    /// <summary>
    /// Kliknięcie przycisku rozszerzenia. Host otwiera „akcję” (bez niej zapis plików jest niemożliwy), wywołuje procedurę
    /// w workerze z limitem czasu i pokazuje wynik na pasku statusu. Uprawnienie jest sprawdzane przy każdym kliknięciu.
    /// </summary>
    public async Task InvokeActionAsync(ActionButton button, string? deviceId)
    {
        var ext = _extensions.FirstOrDefault(e => e.Id == button.Owner);
        if (ext is null || ext.State != ExtensionState.Running || ext.Process is not { } process) return;

        if (!_perms.IsGranted(ext.Id, Permissions.UiDevicesActionsRegister))
        {
            _actions.RemoveOwner(ext.Id);
            return;
        }

        var invocation = _invocations.Start(ext.Id);
        ActionResult result;

        try
        {
            result = await process.InvokeActionAsync(
                new ActionInvocation(invocation.Id, button.ActionId, button.Placement, deviceId), _limits.ActionTimeout);
        }
        catch (OperationCanceledException)
        {
            result = new ActionResult(false, Loc.T("ext_action_timeout"));
        }
        catch (Exception ex)
        {
            result = new ActionResult(false, ex.Message);
        }
        finally
        {
            _invocations.End(invocation.Id);
            _uploads.AbortInvocation(invocation.Id); // niedokończone zapisy znikają razem z akcją
        }

        _audit.Record(new ExtensionAuditEntry(
            ext.Id, RpcOperations.ActionInvoke, button.ActionId, DateTimeOffset.UtcNow, result.Success,
            result.Success ? null : result.Message, invocation.Id, Permissions.UiDevicesActionsRegister, $"device={deviceId}"));

        var text = result.Message is { Length: > 200 } m ? m[..200] : result.Message;
        Message?.Invoke(string.IsNullOrWhiteSpace(text)
            ? Loc.T(result.Success ? "ext_action_done" : "ext_action_failed", ext.Name)
            : $"[{ext.Name}] {text}");
    }

    /// <summary>Wszystko, co rozszerzenie wniosło do interfejsu (kolumny i przyciski), znika razem z nim.</summary>
    private void Cleanup(string extensionId)
    {
        _devicesGrid.RemoveOwner(extensionId);
        _actions.RemoveOwner(extensionId);
        _uploads.AbortExtension(extensionId);
    }

    public static string ExtensionsDirectory => Path.Combine(AppContext.BaseDirectory, "Extensions");

    public static string WorkerPath => Path.Combine(
        AppContext.BaseDirectory, "Worker",
        OperatingSystem.IsWindows() ? "EwidencjaHomeLab.Extensions.Worker.exe" : "EwidencjaHomeLab.Extensions.Worker");

    public IReadOnlyList<InstalledExtension> Extensions => _extensions;

    /// <summary>Okno Tak/Nie (ustawia je okno główne). Brak = każda operacja wymagająca zgody jest odrzucana.</summary>
    public Func<string, Task<bool>>? Confirm
    {
        get => _gateway.Confirm;
        set => _gateway.Confirm = value;
    }

    /// <summary>Po zapisie z rozszerzenia (zbiór, id): host odświeża widoki.</summary>
    public Action<string, string?>? AfterWrite
    {
        set => _data.AfterWrite = value;
    }

    /// <summary>Komunikaty do paska statusu.</summary>
    public Action<string>? Message { get; set; }

    /// <summary>Zmieniła się lista lub stan rozszerzeń (do odbudowy menu). Może być zgłoszone z dowolnego wątku.</summary>
    public event Action? Changed;

    public bool IsGranted(InstalledExtension ext, string permission) => _perms.Get(ext.Id).Granted.Contains(permission);

    // ---------- wykrywanie ----------

    public void Discover()
    {
        _extensions.Clear();
        if (!System.IO.Directory.Exists(ExtensionsDirectory)) return;

        foreach (var dir in System.IO.Directory.EnumerateDirectories(ExtensionsDirectory).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
            _extensions.Add(Read(dir));

        Changed?.Invoke();
    }

    private InstalledExtension Read(string dir)
    {
        var folder = Path.GetFileName(dir);
        InstalledExtension Invalid(string error) => new()
        {
            Id = "invalid:" + folder, Name = folder, Directory = dir, State = ExtensionState.Invalid, Error = error
        };

        try
        {
            var manifest = JsonSerializer.Deserialize<ExtensionManifest>(
                File.ReadAllText(Path.Combine(dir, "manifest.json")), RpcOperations.RpcJson.Options);
            if (manifest is null) return Invalid("empty manifest");

            var errors = ManifestValidator.Validate(manifest);
            if (errors.Count > 0) return Invalid(string.Join("; ", errors));

            if (_extensions.Any(e => e.Id == manifest.Id)) return Invalid("duplicate extension id");

            var entry = Path.GetFullPath(Path.Combine(dir, manifest.EntryPoint));
            if (!entry.StartsWith(Path.GetFullPath(dir) + Path.DirectorySeparatorChar, StringComparison.Ordinal) || !File.Exists(entry))
                return Invalid("entry point not found in the package");

            // analiza statyczna całej paczki (wszystkie .dll i pliki), nie tylko pliku wejściowego
            var report = SecurityAnalyzer.Analyze(dir, manifest, PackageSha256(dir));
            _audit.WriteAnalysis(manifest.Id, report);

            return new InstalledExtension
            {
                Id = manifest.Id, Name = manifest.Name, Directory = dir, Manifest = manifest,
                EntryPointPath = entry, Analysis = report,
                State = report.Blocked ? ExtensionState.Blocked : ExtensionState.Disabled,
                Error = report.Blocked ? BlockedSummary(report) : null
            };
        }
        catch (Exception ex)
        {
            return Invalid(ex.Message);
        }
    }

    /// <summary>Skrót CAŁEJ paczki (ścieżki i zawartość wszystkich plików): zmiana dowolnego pliku, także zależności, unieważnia zgodę.</summary>
    private static string PackageSha256(string directory)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var root = Path.GetFullPath(directory);

        foreach (var file in System.IO.Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
                     .OrderBy(f => Path.GetRelativePath(root, f).Replace('\\', '/'), StringComparer.Ordinal))
        {
            hash.AppendData(System.Text.Encoding.UTF8.GetBytes(Path.GetRelativePath(root, file).Replace('\\', '/') + "\n"));
            hash.AppendData(SHA256.HashData(File.ReadAllBytes(file)));
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static string BlockedSummary(AnalysisReport report) => string.Join("; ",
        report.Findings.Where(f => f.Severity == FindingSeverity.Blocked).Take(3).Select(f => $"{f.Code} ({f.Evidence})"));

    /// <summary>Skrót analizy do okna zgody: liczba znalezisk wg wagi i najważniejsze z nich.</summary>
    private static string AnalysisSummary(AnalysisReport report)
    {
        if (report.Findings.Count == 0) return Loc.T("ext_analysis_clean");

        var top = string.Join("\n", report.Findings.Take(8).Select(f =>
            $"• [{f.Severity}] {f.Code}: {f.Message}{(f.Evidence is null ? "" : " (" + f.Evidence + ")")}"));

        return Loc.T("ext_analysis_findings",
            report.Findings.Count(f => f.Severity == FindingSeverity.Blocked),
            report.Findings.Count(f => f.Severity == FindingSeverity.Warning),
            report.Findings.Count(f => f.Severity == FindingSeverity.Info), top);
    }

    // ---------- uruchamianie ----------

    /// <summary>Uruchamia rozszerzenia, które użytkownik wcześniej włączył i zatwierdził (z tym samym hashem pliku).</summary>
    public async Task StartEnabledAsync()
    {
        foreach (var ext in _extensions.Where(e => e.State == ExtensionState.Disabled && _perms.Get(e.Id).Enabled).ToList())
            await StartAsync(ext);
    }

    public async Task ToggleAsync(InstalledExtension ext)
    {
        if (ext.Manifest is null || ext.State is ExtensionState.Invalid or ExtensionState.Blocked) return;

        if (ext.State is ExtensionState.Running or ExtensionState.Starting)
        {
            _perms.SetEnabled(ext.Id, false);
            await StopAsync(ext);
            return;
        }

        var sha = PackageSha256(ext.Directory);

// paczka mogła się zmienić od wykrycia: analiza od nowa, zablokowana nie ruszy
        ext.Analysis = SecurityAnalyzer.Analyze(ext.Directory, ext.Manifest, sha);
        if (ext.Analysis.Blocked)
        {
            ext.State = ExtensionState.Blocked;
            ext.Error = BlockedSummary(ext.Analysis);
            _audit.WriteAnalysis(ext.Id, ext.Analysis);
            Changed?.Invoke();
            return;
        }

        if (!_perms.IsApproved(ext.Id, sha))
        {
            // pierwsze włączenie (albo plik się zmienił): użytkownik widzi autora, hash i uprawnienia
            if (Confirm is null || !await Confirm(ApprovalText(ext, sha))) return;

            _perms.Approve(ext.Id, sha, ext.Manifest.Permissions);
        }

        _perms.SetEnabled(ext.Id, true);
        await StartAsync(ext);
    }

    public void SetPermission(InstalledExtension ext, string permission, bool granted) =>
        _perms.SetPermission(ext.Id, permission, granted);

    private string ApprovalText(InstalledExtension ext, string sha)
    {
        var m = ext.Manifest!;
        var permissions = string.Join("\n", m.Permissions.Select(p => $"• {p}: {Loc.T("perm_" + p)}"));
        return Loc.T("ext_confirm_enable", m.Name, m.Version, m.Author ?? "—", m.Description ?? "", sha, permissions,
            ext.Analysis is null ? "" : AnalysisSummary(ext.Analysis));
    }

    private async Task StartAsync(InstalledExtension ext)
    {
        if (ext.State is ExtensionState.Running or ExtensionState.Starting) return;

        if (!File.Exists(WorkerPath))
        {
            Fail(ext, "ExtensionWorker not found: " + WorkerPath);
            return;
        }

        // skrót i analiza liczone tuż przed startem; zmieniona paczka wymaga ponownej zgody, zablokowana nie startuje
        var sha = PackageSha256(ext.Directory);
        if (SecurityAnalyzer.Analyze(ext.Directory, ext.Manifest!, sha).Blocked)
        {
            _perms.SetEnabled(ext.Id, false);
            Fail(ext, "Blocked by the security analysis.");
            return;
        }

        if (!_perms.IsApproved(ext.Id, sha))
        {
            _perms.SetEnabled(ext.Id, false);
            Fail(ext, "The package changed since it was approved.");
            return;
        }

        ext.State = ExtensionState.Starting;
        ext.Error = null;
        Changed?.Invoke();

        var process = new ExtensionProcess(ext, _gateway, _limits, WorkerPath, _audit);
        process.Exited += reason => OnExited(ext, process, reason);
        ext.Process = process;

        try
        {
            await process.StartAsync();
            ext.State = ExtensionState.Running;
            Message?.Invoke(Loc.T("ext_status_on", ext.Name));
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            Fail(ext, ex.Message);
        }

        Changed?.Invoke();
    }

    private void Fail(InstalledExtension ext, string error)
    {
        ext.State = ExtensionState.Failed;
        ext.Error = error;
        Cleanup(ext.Id);
        Message?.Invoke(Loc.T("ext_status_fail", ext.Name, error));
        Changed?.Invoke();
    }

    private async Task StopAsync(InstalledExtension ext)
    {
        if (ext.Process is { } p) await p.StopAsync();
        ext.State = ExtensionState.Disabled;
        Cleanup(ext.Id);
        Message?.Invoke(Loc.T("ext_status_off", ext.Name));
        Changed?.Invoke();
    }

    /// <summary>Worker się zakończył (awaria, limit, kill switch). Hosta to nie dotyczy: znikają tylko dane rozszerzenia.</summary>
    private void OnExited(InstalledExtension ext, ExtensionProcess process, string reason)
    {
        if (!ReferenceEquals(ext.Process, process)) return;

        Cleanup(ext.Id);
        ext.Process = null;

        if (reason != "stopped" && ext.State != ExtensionState.Disabled)
        {
            ext.State = ExtensionState.Failed;
            ext.Error = reason;
            Message?.Invoke(Loc.T("ext_status_fail", ext.Name, reason));
        }

        Changed?.Invoke();
    }

    private void OnPermissionsChanged(string extensionId)
    {
        // cofnięcie rejestracji kolumn usuwa kolumny natychmiast, także przy działającym workerze
        if (!_perms.IsGranted(extensionId, Permissions.UiDevicesColumnsRegister))
            _devicesGrid.RemoveOwner(extensionId);
        
        if (!_perms.IsGranted(extensionId, Permissions.UiDevicesActionsRegister))
            _actions.RemoveOwner(extensionId);

        Changed?.Invoke();
    }

    /// <summary>Zamknięcie aplikacji: kończy wszystkie workery.</summary>
    public void StopAll()
    {
        foreach (var ext in _extensions) ext.Process?.Kill("stopped");
    }
}