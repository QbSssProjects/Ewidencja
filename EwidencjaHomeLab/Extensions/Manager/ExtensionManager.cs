using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using EwidencjaHomeLab.Data;
using EwidencjaHomeLab.Database.Extensions;
using EwidencjaHomeLab.Database.Schema;
using EwidencjaHomeLab.Extensions.Contracts;
using EwidencjaHomeLab.Extensions.Data;
using EwidencjaHomeLab.Extensions.Gateway;
using EwidencjaHomeLab.Extensions.Runtime;
using EwidencjaHomeLab.Extensions.Security;
using EwidencjaHomeLab.Extensions.UI;
using EwidencjaHomeLab.Localization;
using EwidencjaHomeLab.Models;


namespace EwidencjaHomeLab.Extensions.Manager;

public enum ExtensionState
{
    Disabled,
    Starting,
    Running,
    Failed,
    Invalid
}

public enum ExtensionSource
{
    Bundled,
    User
}

/// <summary>Rozszerzenie znalezione w katalogu rozszerzeń (Invalid = zły manifest lub plik; nigdy nie jest uruchamiane).</summary>
public sealed class InstalledExtension
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Directory { get; init; }
    public ExtensionManifest? Manifest { get; init; }
    public string EntryPointPath { get; init; } = "";
    public ExtensionSource Source { get; init; }
    public ExtensionState State { get; internal set; }
    public string? Error { get; internal set; }

    /// <summary>Wbudowane rozszerzenie odinstalowane przez użytkownika (pliki zostają w katalogu programu).</summary>
    public bool Hidden { get; internal set; }

    internal ExtensionProcess? Process { get; set; }

    internal ExtensionPackageInfo? Package => Manifest is null ? null : new ExtensionPackageInfo(Manifest, Directory);
}

/// <summary>Decyzja użytkownika przy odinstalowaniu.</summary>
public sealed record UninstallChoice(UninstallPolicy Policy, bool Backup);

/// <summary>Podgląd skutków odinstalowania w aktywnej bazie (null = rozszerzenie nie ma części bazodanowej albo brak bazy).</summary>
public sealed record UninstallPreview(UninstallPlan Keep, UninstallPlan Delete, ExtensionSchemaStateDto State);

/// <summary>
/// Extension Manager: wykrywanie pakietów (wbudowanych i zainstalowanych przez użytkownika), instalacja, aktualizacja,
/// zgody, przygotowanie schematu w aktywnej bazie, uruchamianie/zatrzymywanie workerów i odinstalowanie.
/// Aplikacja nie ładuje kodu rozszerzeń do swojego procesu: robi to wyłącznie ExtensionWorker.
/// </summary>
public sealed class ExtensionManager
{
    private readonly PermissionManager _perms = new();
    private readonly ExtensionAudit _audit = new();
    private readonly ExtensionDataService _data;
    private readonly ExtensionDatabaseBridge _bridge;
    private readonly ExtensionGateway _gateway;
    private readonly ExtensionGrid _devicesGrid;
    private readonly RuntimeLimits _limits = new();
    private readonly ExtensionFileStore _files = new();
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _actionLocks = new();
    private readonly List<InstalledExtension> _extensions = new();
    private readonly SemaphoreSlim _ops = new(1, 1);

    /// <summary>Wpisuje wartości zaznaczonego wiersza jako domyślne pola formularza (mapa Prefill: pole → kolumna).</summary>
    private async Task<ExtensionFormDefinition> ApplyPrefillAsync(
        string extId, ExtensionActionDefinition action, ExtensionFormDefinition form,
        IReadOnlyDictionary<string, JsonElement>? rowKey)
    {
        if (action.Prefill is not { Count: > 0 } map || rowKey is not { Count: > 0 }) return form;

        var table = Tabs.Snapshot().FirstOrDefault(t => t.OwnerId == extId && t.Definition.Id == action.TabId)?.Table;
        if (table is null) return form;

        var filters = rowKey.Select(kv => new QueryFilter(kv.Key, QueryOps.Eq, kv.Value)).ToList();
        var page = await _bridge.QueryAsync(extId, new ExtensionQueryRequest(table, filters, null, 1));
        if (page is null || page.Rows.Count == 0) return form;

        var row = page.Rows[0];
        return form with
        {
            Fields = form.Fields.Select(f =>
                map.TryGetValue(f.Id, out var column) && row.TryGetValue(column, out var value) &&
                value.ValueKind != JsonValueKind.Null
                    ? f with { Default = value }
                    : f).ToList()
        };
    }

    internal ExtensionManager(InwentarzRepository repo, RejestrZmian rejestr, ExtensionGrid devicesGrid,
        HostDatabase db)
    {
        _devicesGrid = devicesGrid;
        _data = new ExtensionDataService(repo, rejestr);
        _bridge = new ExtensionDatabaseBridge(db);
        _gateway = new ExtensionGateway(_perms, new PolicyEngine(_perms.ConfirmWrites), _data, devicesGrid, _audit,
            _limits, _bridge, Tabs, _files);
        _gateway.Log = text => Message?.Invoke(text);
        _perms.Changed += OnPermissionsChanged;

        // lokalizacja tekstów z manifestu (tytuły, potwierdzenia, formularze) – źródłem jest katalog pakietu rozszerzenia
        ExtensionLoc.Instance.Source = id =>
            _extensions.FirstOrDefault(e => e.Id == id) is { Manifest: { } m } e
                ? new ExtensionLocSource(e.Directory, m.Version, m.Localization)
                : null;
    }

    public static string ExtensionsDirectory => Path.Combine(AppContext.BaseDirectory, "Extensions");

    /// <summary>Pakiety zainstalowane przez użytkownika (bez uprawnień administratora, poza katalogiem programu).</summary>
    public static string UserExtensionsDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Inwentarz", "extensions");

    public static string BackupDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Inwentarz", "extension-backups");

    public static string WorkerPath => Path.Combine(
        AppContext.BaseDirectory, "Worker",
        OperatingSystem.IsWindows() ? "EwidencjaHomeLab.Extensions.Worker.exe" : "EwidencjaHomeLab.Extensions.Worker");

    public IReadOnlyList<InstalledExtension> Extensions => _extensions;

    /// <summary>Zakładki zarejestrowane przez rozszerzenia (okno główne buduje z nich TabItemy).</summary>
    public ExtensionTabRegistry Tabs { get; } = new();

    /// <summary>Okno Tak/Nie (ustawia je okno główne). Brak = każda operacja wymagająca zgody jest odrzucana.</summary>
    public Func<string, Task<bool>>? Confirm
    {
        get => _gateway.Confirm;
        set => _gateway.Confirm = value;
    }

    /// <summary>Okno formularza (ustawia je okno główne). Null z okna = użytkownik anulował.</summary>
    public Func<ExtensionFormRequest, Task<ExtensionFormSubmission?>>? ShowForm { get; set; }

    /// <summary>Okno „Zapisz jako” (ustawia je okno główne). Zwraca strumień do zapisu albo null.</summary>
    public Func<string, Task<Stream?>>? OpenSaveStream { get; set; }

    /// <summary>Po zapisie z rozszerzenia (zbiór, id): host odświeża widoki.</summary>
    public Action<string, string?>? AfterWrite
    {
        set => _data.AfterWrite = value;
    }

    /// <summary>Komunikaty do paska statusu.</summary>
    public Action<string>? Message { get; set; }

    /// <summary>Zmieniła się lista lub stan rozszerzeń (do odbudowy menu). Może być zgłoszone z dowolnego wątku.</summary>
    public event Action? Changed;

    public bool IsGranted(InstalledExtension ext, string permission)
    {
        return _perms.Get(ext.Id).Granted.Contains(permission);
    }

    public bool HasActiveDatabase => _bridge.HasActive;

    /// <summary>Pakiety z częścią bazodanową (dla walidatora: odtwarzanie brakujących obiektów rozszerzeń).</summary>
    public IReadOnlyList<ExtensionPackageInfo> Packages()
    {
        return _extensions.Where(e => e.Manifest is not null && !e.Hidden).Select(e => e.Package!).ToList();
    }

    /// <summary>Dane do zakładki rozszerzenia (host czyta własną tabelę rozszerzenia; uprawnienie sprawdzane jak w bramie).</summary>
    public Task<ExtensionRowsDto?> LoadTabRowsAsync(string extId, ExtensionRowsRequest req)
    {
        return _perms.IsGranted(extId, Permissions.ExtensionDataRead) ||
               _perms.IsGranted(extId, Permissions.UiTabsRegister)
            ? _bridge.ListAsync(extId, req with { Limit = Math.Clamp(req.Limit, 1, ExtensionDataStore.MaxRows) })
            : Task.FromResult<ExtensionRowsDto?>(null);
    }


    /// <summary>Dane do zakładki z filtrem (np. pojedynczy rekord znaleziony wyszukiwarką); uprawnienie jak wyżej.</summary>
    public Task<ExtensionRowsDto?> LoadTabRowsAsync(string extId, ExtensionQueryRequest req)
    {
        return CanReadData(extId)
            ? _bridge.QueryAsync(extId, req with { Limit = Math.Clamp(req.Limit, 1, ExtensionDataStore.MaxRows) })
            : Task.FromResult<ExtensionRowsDto?>(null);
    }

    private bool CanReadData(string extId)
    {
        return _perms.IsGranted(extId, Permissions.ExtensionDataRead) ||
               _perms.IsGranted(extId, Permissions.UiTabsRegister);
    }

    // ---------- wyszukiwarka ----------

    private const int SearchLimitPerSource = 50;

    /// <summary>
    /// Źródła wyszukiwania: rozszerzenia uruchomione, z przyznanym odczytem danych i sekcją „search” w manifeście.
    /// Wyłączenie rozszerzenia albo odebranie uprawnienia od razu wyłącza je z wyszukiwarki.
    /// </summary>
    private List<(InstalledExtension Ext, ExtensionSearchSource Source)> SearchSources()
    {
        var list = new List<(InstalledExtension, ExtensionSearchSource)>();
        if (!_bridge.HasActive) return list;

        foreach (var e in _extensions.ToList())
        {
            if (e.Hidden || e.State != ExtensionState.Running ||
                e.Manifest?.Search?.Sources is not { } sources) continue;
            if (!CanReadData(e.Id)) continue;
            foreach (var s in sources) list.Add((e, s));
        }

        return list;
    }

    /// <summary>Szybkie wyszukiwanie we wszystkich źródłach rozszerzeń. Awaria jednego źródła nie psuje wyników pozostałych.</summary>
    public async Task<List<WynikWyszukiwania>> SzukajSzybkoAsync(string tekst, CancellationToken ct)
    {
        tekst = tekst.Trim();
        var zrodla = SearchSources();
        if (zrodla.Count == 0 || tekst.Length == 0) return new List<WynikWyszukiwania>();

        var zadania = zrodla.Select(z => SzukajZrodlaAsync(z.Ext, z.Source,
            () => _bridge.SearchAsync(z.Ext.Id, z.Source, tekst, SearchLimitPerSource, ct), ct));
        return (await Task.WhenAll(zadania)).SelectMany(x => x).ToList();
    }

    /// <summary>
    /// Wyszukiwanie zaawansowane w rozszerzeniach. Obsługuje kryteria „ID” i „Nazwa”; inne pola i parametry nie istnieją
    /// w danych rozszerzeń, więc – tak jak w rdzeniu – kryterium bez pola daje FALSE (przy AND wynik pusty, przy OR pomijane).
    /// </summary>
    public async Task<List<WynikWyszukiwania>> SzukajAsync(DefinicjaWyszukiwania def, CancellationToken ct)
    {
        if (def.Zakres is not (ZakresWyszukiwania.Wszystko or ZakresWyszukiwania.Rozszerzenia))
            return new List<WynikWyszukiwania>();

        var kryteria = new List<ExtensionSearchCriterion>();
        var pominieto = false;
        foreach (var k in def.Kryteria)
        {
            ExtensionSearchField? pole = k.Pole switch
            {
                PoleWyszukiwania.Id => ExtensionSearchField.Id,
                PoleWyszukiwania.Nazwa => ExtensionSearchField.Title,
                _ => null
            };

            if (pole is null) pominieto = true;
            else
                kryteria.Add(new ExtensionSearchCriterion(pole.Value, k.Operator == OperatorWyszukiwania.Rowna,
                    k.Wartosc));
        }

        if (def.Kryteria.Count > 0 && (def.Wszystkie ? pominieto : kryteria.Count == 0))
            return new List<WynikWyszukiwania>();

        var zrodla = SearchSources();
        if (zrodla.Count == 0) return new List<WynikWyszukiwania>();

        var zadania = zrodla.Select(z => SzukajZrodlaAsync(z.Ext, z.Source,
            () => _bridge.FindAsync(z.Ext.Id, z.Source, kryteria, def.Wszystkie, 500, ct), ct));
        return (await Task.WhenAll(zadania)).SelectMany(x => x).ToList();
    }

    private async Task<List<WynikWyszukiwania>> SzukajZrodlaAsync(
        InstalledExtension ext, ExtensionSearchSource source, Func<Task<IReadOnlyList<ExtensionSearchHit>?>> zapytanie,
        CancellationToken ct)
    {
        try
        {
            var trafienia = await zapytanie();
            return trafienia?.Select(h => NaWynik(ext, source, h)).ToList() ?? new List<WynikWyszukiwania>();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // brak tabeli (migracja jeszcze nie wykonana), rozłączona baza, błędny manifest: dodatek nie może zepsuć wyszukiwania w rdzeniu
            return new List<WynikWyszukiwania>();
        }
    }

    private static WynikWyszukiwania NaWynik(InstalledExtension ext, ExtensionSearchSource source,
        ExtensionSearchHit hit)
    {
        var etykieta = string.IsNullOrWhiteSpace(source.Label)
            ? ext.Name
            : ExtensionLoc.Instance.Resolve(ext.Id, source.Label);

        string? opis = null;
        if (hit.MatchColumn == source.IdColumn)
        {
            opis = Loc.T("match_id");
        }
        else if (hit.MatchColumn == source.TitleColumn)
        {
            opis = Loc.T("match_name");
        }
        else if (hit.MatchColumn is not null)
        {
            var kolumna = source.Columns?.FirstOrDefault(c => c.Column == hit.MatchColumn);
            var nazwa = string.IsNullOrWhiteSpace(kolumna?.Label)
                ? hit.MatchColumn
                : ExtensionLoc.Instance.Resolve(ext.Id, kolumna.Label);
            var wartosc = hit.MatchValue is { Length: > 80 } dluga ? dluga[..80] + "…" : hit.MatchValue;
            opis = $"{nazwa}: {wartosc}";
        }

        return new WynikWyszukiwania(
            hit.Id, "✦", hit.Title, opis is null ? etykieta : $"{etykieta} · {opis}", hit.Rank,
            new ZrodloRozszerzenia(ext.Id, source.Table, source.IdColumn, etykieta));
    }


    // ---------- akcje rozszerzeń ----------

    /// <summary>Uruchamia akcję zadeklarowaną w manifeście: zgoda → formularz → worker → (zapis pliku).</summary>
    public async Task<ActionResult> RunActionAsync(string extId, string actionId,
        IReadOnlyDictionary<string, JsonElement>? rowKey)
    {
        var ext = _extensions.FirstOrDefault(e => e.Id == extId);
        if (ext?.Process is not { } process || ext.State != ExtensionState.Running || ext.Manifest is null)
            return ActionResult.Fail("unavailable", Loc.T("ext_action_unavailable"));
        if (!_perms.IsGranted(extId, Permissions.UiActionsRegister))
            return ActionResult.Fail("denied", Loc.T("ext_action_denied"));

        var action = ext.Manifest.Ui?.Actions?.FirstOrDefault(a => a.Id == actionId);
        if (action is null) return ActionResult.Fail("not_found", actionId);
        if (action.Scope == "row" && rowKey is not { Count: > 0 }) return ActionResult.Fail("invalid", actionId);

        var gate = _actionLocks.GetOrAdd(extId, _ => new SemaphoreSlim(1, 1));
        if (!await gate.WaitAsync(0)) return ActionResult.Fail("busy", Loc.T("ext_action_busy"));

        var imported = new List<string>();
        try
        {
            // tekst potwierdzenia z manifestu może być kluczem lokalizacji rozszerzenia
            if (action.Confirm is { Length: > 0 } confirm &&
                (Confirm is null || !await Confirm(ExtensionLoc.Instance.Resolve(extId, confirm))))
                return ActionResult.Fail("cancelled", "");

            var values = new Dictionary<string, JsonElement>();
            if (action.Form is { } rawForm)
            {
                // formularz z przetłumaczonymi etykietami, podpowiedziami i opcjami
                var form = ExtensionLoc.Instance.Localize(extId, rawForm);
                form = await ApplyPrefillAsync(extId, action, form, rowKey);
                if (ShowForm is null) return ActionResult.Fail("unavailable", Loc.T("ext_action_unavailable"));

                var fields = new List<ResolvedField>();
                foreach (var f in form.Fields) fields.Add(new ResolvedField(f, await ResolveOptionsAsync(extId, f)));

                var request = new ExtensionFormRequest(ext.Name, ext.Id, form, fields, async (stream, name, max, ct) =>
                {
                    var file = await _files.ImportAsync(extId, stream, name, max, ct);
                    imported.Add(file.FileId);
                    return file.FileId;
                });

                var submission = await ShowForm(request);
                if (submission is null)
                {
                    foreach (var id in imported)
                        await TryDeleteFileAsync(extId, id); // anulowanie: nie zostawiamy osieroconych plików
                    return ActionResult.Fail("cancelled", "");
                }

                var missing = form.Fields.FirstOrDefault(f => f.Required && !submission.Values.ContainsKey(f.Id));
                if (missing is not null) return ActionResult.Fail("invalid", Loc.T("ext_form_required"));
                values = new Dictionary<string, JsonElement>(submission.Values);
            }

            // worker dostaje bieżący język interfejsu, żeby jego komunikaty były w tym samym języku
            var invocation = new ActionInvocation(actionId, action.TabId, rowKey, values, Guid.NewGuid().ToString("N"),
                Loc.Instance.Kod);
            ActionResult result;
            try
            {
                result = await process.InvokeActionAsync(invocation, TimeSpan.FromMinutes(5));
            }
            catch (Exception ex) when (ex is OperationCanceledException or TimeoutException or IOException)
            {
                result = ActionResult.Fail("timeout", ex.Message);
            }

            _audit.Record(new ExtensionAuditEntry(
                extId, "action.invoke", actionId, DateTimeOffset.UtcNow, result.Success,
                result.Success ? null : result.Message,
                invocation.InvocationId, Permissions.UiActionsRegister,
                rowKey is null ? null : string.Join(",", rowKey.Keys)));

            return result.Success && result.FileId is not null ? await OfferFileAsync(ext, result) : result;
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<IReadOnlyList<FormOption>> ResolveOptionsAsync(string extId, FormFieldDefinition field)
    {
        if (field.Type != FormFieldTypes.Select) return Array.Empty<FormOption>();
        if (field.Options is not null) return field.Options;
        if (field.OptionsFrom is not { } src) return Array.Empty<FormOption>();

        try
        {
            var rows = await _bridge.QueryAsync(extId, new ExtensionQueryRequest(
                src.Table, src.Where, new[] { new QueryOrder(src.LabelColumn) },
                Math.Clamp(src.Limit, 1, ExtensionDataStore.MaxRows)));
            if (rows is null) return Array.Empty<FormOption>();

            static string Text(JsonElement v)
            {
                return v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : v.GetRawText();
            }

            return rows.Rows
                .Where(r => r.ContainsKey(src.ValueColumn) && r.ContainsKey(src.LabelColumn))
                .Select(r => new FormOption(Text(r[src.ValueColumn]), Text(r[src.LabelColumn])))
                .ToList();
        }
        catch
        {
            return Array.Empty<FormOption>();
        }
    }

    /// <summary>Plik z wyniku akcji: okno „Zapisz jako”, kopia, a potem usunięcie z magazynu (to plik jednorazowy).</summary>
    private async Task<ActionResult> OfferFileAsync(InstalledExtension ext, ActionResult result)
    {
        try
        {
            if (OpenSaveStream is null) return ActionResult.Fail("unavailable", Loc.T("ext_action_save_failed", "-"));

            await using var stream = await OpenSaveStream(result.FileName ?? "export");
            if (stream is null) return result with { FileId = null, FileName = null };

            await _files.CopyToAsync(ext.Id, result.FileId!, stream, CancellationToken.None);
            return result with { FileId = null, FileName = null };
        }
        catch (Exception ex)
        {
            return ActionResult.Fail("error", Loc.T("ext_action_save_failed", ex.Message));
        }
        finally
        {
            await TryDeleteFileAsync(ext.Id, result.FileId!);
        }
    }

    private async Task TryDeleteFileAsync(string extId, string fileId)
    {
        try
        {
            await _files.DeleteAsync(extId, fileId, CancellationToken.None);
        }
        catch
        {
            /* już nie istnieje */
        }
    }

    // ---------- wykrywanie ----------

    public void Discover()
    {
        _extensions.Clear();

        // pakiety użytkownika najpierw: zainstalowana aktualizacja przesłania wersję wbudowaną o tym samym id
        Scan(UserExtensionsDirectory, ExtensionSource.User);
        Scan(ExtensionsDirectory, ExtensionSource.Bundled);

        Changed?.Invoke();
    }

    private void Scan(string root, ExtensionSource source)
    {
        if (!Directory.Exists(root)) return;
        foreach (var dir in Directory.EnumerateDirectories(root).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
        {
            if (Path.GetFileName(dir).StartsWith('.')) continue; // .staging, .backup
            var ext = Read(dir, source);
            if (ext.Manifest is not null && _extensions.Any(e => e.Id == ext.Id))
            {
                if (source == ExtensionSource.Bundled) continue; // przesłonięte przez pakiet użytkownika
                ext = new InstalledExtension
                {
                    Id = "invalid:" + Path.GetFileName(dir), Name = ext.Name, Directory = dir, Source = source,
                    State = ExtensionState.Invalid, Error = "duplicate extension id"
                };
            }

            if (ext.Manifest is not null && source == ExtensionSource.Bundled) ext.Hidden = _perms.Get(ext.Id).Hidden;
            _extensions.Add(ext);
        }
    }

    private static InstalledExtension Read(string dir, ExtensionSource source)
    {
        var folder = Path.GetFileName(dir);

        InstalledExtension Invalid(string error)
        {
            return new InstalledExtension
            {
                Id = "invalid:" + folder, Name = folder, Directory = dir, Source = source,
                State = ExtensionState.Invalid, Error = error
            };
        }

        try
        {
            var manifest = JsonSerializer.Deserialize<ExtensionManifest>(
                File.ReadAllText(Path.Combine(dir, "manifest.json")), RpcJson.Options);
            if (manifest is null) return Invalid("empty manifest");

            var errors = ManifestValidator.Validate(manifest);
            if (errors.Count > 0) return Invalid(string.Join("; ", errors));

            var entry = Path.GetFullPath(Path.Combine(dir, manifest.EntryPoint));
            if (!entry.StartsWith(Path.GetFullPath(dir) + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
                !File.Exists(entry))
                return Invalid("entry point not found in the package");

            return new InstalledExtension
            {
                Id = manifest.Id, Name = manifest.Name, Directory = dir, Manifest = manifest, Source = source,
                EntryPointPath = entry, State = ExtensionState.Disabled
            };
        }
        catch (Exception ex)
        {
            return Invalid(ex.Message);
        }
    }

    private static string Sha256(string path)
    {
        return Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
    }

    // ---------- baza: aktywacja, przełączenie ----------

    /// <summary>Nowa baza jest aktywna: uruchamiamy włączone rozszerzenia (każde przygotuje swój schemat w tej bazie).</summary>
    public Task OnDatabaseActivatedAsync()
    {
        return StartEnabledAsync();
    }

    /// <summary>Przed przełączeniem bazy/rozłączeniem: zatrzymuje workery bez zmiany decyzji „włączone”.</summary>
    public async Task StopAllAsync()
    {
        foreach (var ext in _extensions.Where(e => e.State is ExtensionState.Running or ExtensionState.Starting)
                     .ToList())
            await StopAsync(ext, true);
    }

    // ---------- uruchamianie ----------

    /// <summary>Uruchamia rozszerzenia, które użytkownik wcześniej włączył i zatwierdził (z tym samym hashem pliku).</summary>
    public async Task StartEnabledAsync()
    {
        foreach (var ext in _extensions.Where(e =>
                     e.State is ExtensionState.Disabled or ExtensionState.Failed && !e.Hidden &&
                     _perms.Get(e.Id).Enabled).ToList())
            await StartAsync(ext);
    }

    public async Task ToggleAsync(InstalledExtension ext)
    {
        if (ext.Manifest is null || ext.State == ExtensionState.Invalid || ext.Hidden) return;

        if (ext.State is ExtensionState.Running or ExtensionState.Starting)
        {
            _perms.SetEnabled(ext.Id, false);
            await StopAsync(ext);
            await _bridge.SetEnabledAsync(ext.Manifest, false);
            return;
        }

        var sha = Sha256(ext.EntryPointPath);
        if (!_perms.IsApproved(ext.Id, sha))
        {
            // pierwsze włączenie (albo plik się zmienił): użytkownik widzi autora, hash, uprawnienia i część bazodanową
            if (Confirm is null || !await Confirm(ApprovalText(ext, sha))) return;

            _perms.Approve(ext.Id, sha, ext.Manifest.Permissions);
        }

        _perms.SetEnabled(ext.Id, true);
        await StartAsync(ext);
    }

    public void SetPermission(InstalledExtension ext, string permission, bool granted)
    {
        _perms.SetPermission(ext.Id, permission, granted);
    }

    private string ApprovalText(InstalledExtension ext, string sha)
    {
        var m = ext.Manifest!;
        var permissions = string.Join("\n", m.Permissions.Select(p =>
            $"• {p}: {Loc.T("perm_" + p)}" +
            (Permissions.NeverGranted.Contains(p) ? " " + Loc.T("perm_never_granted") : "")));
        var text = Loc.T("ext_confirm_enable", m.Name, m.Version, m.Author ?? "—", m.Description ?? "", sha,
            permissions);
        if (m.Database is { } db)
            text += "\n\n" + Loc.T("ext_confirm_db", db.Schema, db.SchemaVersion, db.Migrations.Count);
        if (m.Ui?.Tabs is { Count: > 0 } tabs)
            text += "\n" + Loc.T("ext_confirm_tabs", string.Join(", ", tabs.Select(t => t.Title)));
        return text;
    }

    private async Task StartAsync(InstalledExtension ext)
    {
        if (ext.State is ExtensionState.Running or ExtensionState.Starting) return;

        if (!File.Exists(WorkerPath))
        {
            Fail(ext, "ExtensionWorker not found: " + WorkerPath);
            return;
        }

        // hash liczony tuż przed startem; zmieniony plik wymaga ponownej zgody
        if (!_perms.IsApproved(ext.Id, Sha256(ext.EntryPointPath)))
        {
            _perms.SetEnabled(ext.Id, false);
            Fail(ext, Loc.T("ext_changed_reapprove"));
            return;
        }

        ext.State = ExtensionState.Starting;
        ext.Error = null;
        Changed?.Invoke();

        // schemat rozszerzenia w aktywnej bazie musi być gotowy, zanim worker wystartuje
        if (!await PrepareDatabaseAsync(ext)) return;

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

    /// <summary>
    /// Przygotowanie schematu rozszerzenia w aktywnej bazie: przejęcie danych pozostawionych (za zgodą),
    /// migracje niedestrukcyjne (za zgodą, z podglądem). Migracje usuwające dane – tylko z Menedżera rozszerzeń
    /// z potwierdzeniem kopii. Niepowodzenie = rozszerzenie nie startuje.
    /// </summary>
    private async Task<bool> PrepareDatabaseAsync(InstalledExtension ext)
    {
        var m = ext.Manifest!;
        if (m.Database is null) return true;

        if (!_bridge.HasActive)
        {
            ext.State = ExtensionState.Disabled;
            ext.Error = Loc.T("ext_waiting_db");
            Changed?.Invoke();
            return false;
        }

        try
        {
            var state = await _bridge.StateAsync(ext.Package!);
            if (state.State == "Retained" && !await TakeoverAsync(ext)) return false;
            if (state.State == "Retained") state = await _bridge.StateAsync(ext.Package!);

            switch (state.State)
            {
                case "UpToDate":
                    break;

                case "NotInstalled":
                case "MigrationRequired":
                {
                    var plan = await _bridge.PreviewAsync(ext.Package!);
                    if (plan.Steps.Any(s => s.Operations.Any(o => o.StartsWith("ERROR:", StringComparison.Ordinal))))
                    {
                        Fail(ext,
                            Loc.T("ext_migration_invalid",
                                string.Join("; ",
                                    plan.Steps.SelectMany(s => s.Operations).Where(o => o.StartsWith("ERROR:")))));
                        return false;
                    }

                    if (plan.Steps.Any(s => s.Destructive))
                    {
                        Fail(ext, Loc.T("ext_migration_destructive_manager"));
                        return false;
                    }

                    if (Confirm is null || !await Confirm(MigrationText(ext, state, plan)))
                    {
                        Fail(ext, Loc.T("ext_migration_declined"));
                        return false;
                    }

                    var r = await _bridge.ApplyAsync(ext.Package!, null, false);
                    if (!r.Success)
                    {
                        Fail(ext, Loc.T("ext_migration_failed", r.Error));
                        return false;
                    }

                    Message?.Invoke(Loc.T("ext_migration_done", ext.Name, r.SchemaVersion));
                    break;
                }

                case "NewerThanPackage":
                    Fail(ext, Loc.T("ext_schema_newer", state.InstalledVersion, state.TargetVersion));
                    return false;

                default:
                    Fail(ext, Loc.T("ext_schema_unavailable"));
                    return false;
            }

            await _bridge.SetEnabledAsync(m, true);
            return true;
        }
        catch (Exception ex)
        {
            Fail(ext,
                Loc.T("ext_migration_failed", ex.Message == "meta_missing" ? Loc.T("ext_meta_missing") : ex.Message));
            return false;
        }
    }

    private static string MigrationText(InstalledExtension ext, ExtensionSchemaStateDto state, MigrationPlanDto plan)
    {
        var steps = string.Join("\n", plan.Steps.Select(s =>
            $"• {s.Id} ({s.From} → {s.To}){(s.Description is null ? "" : " – " + s.Description)}\n" +
            string.Join("\n", s.Operations.Take(12).Select(o => "    " + o)) +
            (s.Operations.Count > 12 ? "\n    …" : "")));
        return Loc.T("ext_confirm_migration", ext.Name, state.Schema, state.InstalledVersion, state.TargetVersion,
            steps);
    }

    private async Task<bool> TakeoverAsync(InstalledExtension ext)
    {
        var plan = await _bridge.PlanTakeoverAsync(ext.Package!);
        if (!plan.Possible)
        {
            Fail(ext, Loc.T("ext_takeover_impossible", string.Join("; ", plan.Problems)));
            return false;
        }

        var lista = string.Join("\n", plan.Objects.Take(15).Select(o => $"• {o.ObjectType} {o.Path}")) +
                    (plan.Objects.Count > 15 ? "\n…" : "");
        if (Confirm is null ||
            !await Confirm(Loc.T("ext_confirm_takeover", ext.Name, plan.RecordedSchemaVersion, lista)))
        {
            Fail(ext, Loc.T("ext_takeover_declined"));
            return false;
        }

        if (!await _bridge.ExecuteTakeoverAsync(plan, ext.Manifest!))
        {
            Fail(ext, Loc.T("ext_takeover_failed"));
            return false;
        }

        Message?.Invoke(Loc.T("ext_takeover_done", ext.Name));
        return true;
    }

    private void Fail(InstalledExtension ext, string error)
    {
        ext.State = ExtensionState.Failed;
        ext.Error = error;
        _devicesGrid.RemoveOwner(ext.Id);
        Tabs.RemoveOwner(ext.Id);
        Message?.Invoke(Loc.T("ext_status_fail", ext.Name, error));
        Changed?.Invoke();
    }

    private async Task StopAsync(InstalledExtension ext, bool quiet = false)
    {
        if (ext.Process is { } p) await p.StopAsync();
        ext.State = ExtensionState.Disabled;
        _devicesGrid.RemoveOwner(ext.Id);
        Tabs.RemoveOwner(ext.Id);
        if (!quiet) Message?.Invoke(Loc.T("ext_status_off", ext.Name));
        Changed?.Invoke();
    }

    /// <summary>Worker się zakończył (awaria, limit, kill switch). Hosta to nie dotyczy: znikają tylko dane rozszerzenia.</summary>
    private void OnExited(InstalledExtension ext, ExtensionProcess process, string reason)
    {
        if (!ReferenceEquals(ext.Process, process)) return;
        _files.AbortAll(ext.Id);

        _devicesGrid.RemoveOwner(ext.Id);
        Tabs.RemoveOwner(ext.Id);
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
        // cofnięcie rejestracji kolumn/zakładek usuwa je natychmiast, także przy działającym workerze
        if (!_perms.IsGranted(extensionId, Permissions.UiDevicesColumnsRegister))
            _devicesGrid.RemoveOwner(extensionId);
        if (!_perms.IsGranted(extensionId, Permissions.UiTabsRegister))
            Tabs.RemoveOwner(extensionId);

        Changed?.Invoke();
    }

    // ---------- Menedżer rozszerzeń: stan schematu, aktualizacja schematu ----------

    public Task<ExtensionSchemaStateDto> SchemaStateAsync(InstalledExtension ext)
    {
        return _bridge.StateAsync(ext.Package!);
    }

    public Task<MigrationPlanDto> PreviewMigrationsAsync(InstalledExtension ext)
    {
        return _bridge.PreviewAsync(ext.Package!);
    }

    public Task<IReadOnlyList<ExtensionSchemaObjectDto>> OwnedObjectsAsync(string extId)
    {
        return _bridge.OwnedObjectsAsync(extId);
    }

    public Task<IReadOnlyList<ExtensionInstallation>> InstallationsAsync()
    {
        return _bridge.InstallationsAsync();
    }

    /// <summary>Historia: migracje w aktywnej bazie i ostatnie wpisy audytu (instalacja, aktualizacja, błędy, odmowy).</summary>
    public async Task<IReadOnlyList<string>> HistoryAsync(string extId, int max = 20)
    {
        var lines = new List<(DateTimeOffset At, string Text)>();
        try
        {
            foreach (var m in await _bridge.MigrationsAsync(extId))
                lines.Add((m.AppliedAt,
                    $"migration {m.MigrationId} ({m.FromVersion} → {m.ToVersion}): {m.Status}{(m.Details is null ? "" : " – " + m.Details)}"));
        }
        catch
        {
            // historia migracji jest opcjonalna (np. brak dostępu do ehm_meta)
        }

        foreach (var a in _audit.Recent.Where(a => a.ExtensionId == extId &&
                                                   (!a.Success ||
                                                    a.Operation.StartsWith("extension.", StringComparison.Ordinal) ||
                                                    a.Operation.StartsWith("schema.", StringComparison.Ordinal))))
            lines.Add((a.Timestamp,
                $"{a.Operation}{(a.TargetId is null ? "" : " " + a.TargetId)}: {(a.Success ? "OK" : "✗ " + a.Reason)}"));

        return lines.OrderByDescending(l => l.At).Take(max)
            .Select(l => $"{l.At.ToLocalTime():dd.MM.yyyy HH:mm}  {l.Text}").ToList();
    }

    /// <summary>Migracje ze świadomą zgodą (także destrukcyjne – wtedy wymagane potwierdzenie kopii zapasowej).</summary>
    public async Task<ExtensionMigrationOutcome> ApplyMigrationsAsync(InstalledExtension ext, bool allowDestructive)
    {
        await _ops.WaitAsync();
        try
        {
            var wasRunning = ext.State == ExtensionState.Running;
            if (wasRunning) await StopAsync(ext, true);
            var r = await _bridge.ApplyAsync(ext.Package!, null, allowDestructive);
            if (wasRunning && r.Success) await StartAsync(ext);
            return r;
        }
        finally
        {
            _ops.Release();
        }
    }

    // ---------- instalacja / aktualizacja ----------

    /// <summary>Instaluje albo aktualizuje pakiet .zip. Zwraca komunikat dla użytkownika.</summary>
    public async Task<string> InstallAsync(string zipPath)
    {
        await _ops.WaitAsync();
        StagedPackage? staged = null;
        try
        {
            var staging = Path.Combine(UserExtensionsDirectory, ".staging");
            staged = ExtensionInstaller.Stage(zipPath, staging);
            var m = staged.Manifest;

            var existing = _extensions.FirstOrDefault(e => e.Id == m.Id && e.Manifest is not null);
            if (existing is not null)
            {
                var cmp = ExtensionInstaller.CompareVersions(m.Version, existing.Manifest!.Version);
                var key = cmp > 0 ? "ext_confirm_update" : cmp == 0 ? "ext_confirm_reinstall" : "ext_confirm_downgrade";
                if (Confirm is null || !await Confirm(Loc.T(key, m.Name, existing.Manifest.Version, m.Version)))
                    return Loc.T("ext_install_cancelled");
            }
            else if (Confirm is null || !await Confirm(Loc.T("ext_confirm_install", m.Name, m.Version, m.Author ?? "—",
                         m.Description ?? "")))
            {
                return Loc.T("ext_install_cancelled");
            }

            var wasEnabled = _perms.Get(m.Id).Enabled;
            if (existing is not null) await StopAsync(existing, true);

            var target = Path.Combine(UserExtensionsDirectory, SafeFolder(m.Id));
            if (Directory.Exists(target))
            {
                // poprzednia wersja trafia do kopii (przywrócenie ręczne w razie problemów z nową)
                var backup = Path.Combine(UserExtensionsDirectory, ".backup",
                    $"{SafeFolder(m.Id)}-{existing?.Manifest?.Version ?? "old"}-{DateTime.Now:yyyyMMddHHmmss}");
                Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
                Directory.Move(target, backup);
            }

            Directory.Move(staged.Directory, target);
            staged = null;
            _perms.SetHidden(m.Id, false);

            _audit.Record(new ExtensionAuditEntry(m.Id, existing is null ? "extension.install" : "extension.update",
                m.Version,
                DateTimeOffset.UtcNow, true, null, "-", null, existing?.Manifest?.Version));
            Discover();

            // nowy plik = nowy hash: przy włączeniu użytkownik ponownie zatwierdzi pakiet (i ewentualne migracje)
            if (wasEnabled && _extensions.FirstOrDefault(e => e.Id == m.Id) is { } fresh) await ToggleAsync(fresh);
            return Loc.T(existing is null ? "ext_installed" : "ext_updated", m.Name, m.Version);
        }
        catch (Exception ex)
        {
            return Loc.T("ext_install_failed", ex.Message);
        }
        finally
        {
            if (staged is not null) ExtensionInstaller.TryDelete(staged.Directory);
            _ops.Release();
        }
    }

    private static string SafeFolder(string id)
    {
        return string.Concat(id.Select(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '_'));
    }

    public void Restore(InstalledExtension ext)
    {
        _perms.SetHidden(ext.Id, false);
        Discover();
    }

    // ---------- odinstalowanie ----------

    public async Task<UninstallPreview?> PreviewUninstallAsync(string extId, ExtensionPackageInfo? pkg)
    {
        if (!_bridge.HasActive) return null;
        var installs = await _bridge.InstallationsAsync();
        var inst = installs.FirstOrDefault(i => i.ExtensionId == extId);
        if (inst is null && pkg?.Manifest.Database is null) return null;

        var state = pkg is not null
            ? await _bridge.StateAsync(pkg)
            : new ExtensionSchemaStateDto(inst?.SchemaName, inst?.SchemaVersion ?? "0", inst?.SchemaVersion ?? "0",
                Array.Empty<string>(), inst?.State.ToString() ?? "NotInstalled");
        if (state.State is "NotInstalled" or "NoDatabase" or "Unavailable" && inst is null) return null;

        return new UninstallPreview(
            await _bridge.PlanUninstallAsync(extId, UninstallPolicy.KeepData),
            await _bridge.PlanUninstallAsync(extId, UninstallPolicy.DeleteData),
            state);
    }

    /// <summary>
    /// Odinstalowanie: zatrzymanie → (dane w aktywnej bazie: zachowanie albo usunięcie wg planu, z kopią) → usunięcie
    /// zakładek, kolumn i zgód → usunięcie pakietu (użytkownika) albo ukrycie (wbudowanego). Błąd części bazodanowej
    /// przerywa operację przed usunięciem plików, więc nic nie zostaje „w połowie”.
    /// </summary>
    public async Task<string> UninstallAsync(InstalledExtension ext, UninstallChoice? choice)
    {
        await _ops.WaitAsync();
        try
        {
            await StopAsync(ext, true);
            _perms.SetEnabled(ext.Id, false);

            if (choice is not null && _bridge.HasActive)
            {
                var r = await _bridge.ExecuteUninstallAsync(ext.Id, choice.Policy, choice.Backup, BackupDirectory);
                if (!r.Success) return Loc.T("ext_uninstall_failed", r.Error);
            }

            Tabs.RemoveOwner(ext.Id);
            _devicesGrid.RemoveOwner(ext.Id);

            if (choice is null || choice.Policy == UninstallPolicy.DeleteData) _files.DropExtension(ext.Id);

            if (ext.Source == ExtensionSource.User)
            {
                ExtensionInstaller.TryDelete(ext.Directory);
                _perms.Forget(ext.Id, false);
            }
            else
            {
                _perms.Forget(ext.Id, true);
            }

            _audit.Record(new ExtensionAuditEntry(ext.Id, "extension.uninstall", choice?.Policy.ToString(),
                DateTimeOffset.UtcNow, true, null, "-", null,
                choice is null ? "no database part" : $"backup={choice.Backup}"));
            Discover();

            return choice?.Policy switch
            {
                UninstallPolicy.DeleteData => Loc.T("ext_uninstalled_deleted", ext.Name),
                UninstallPolicy.KeepData => Loc.T("ext_uninstalled_kept", ext.Name),
                _ => Loc.T("ext_uninstalled", ext.Name)
            };
        }
        catch (Exception ex)
        {
            return Loc.T("ext_uninstall_failed", ex.Message);
        }
        finally
        {
            _ops.Release();
        }
    }

    /// <summary>Usunięcie danych pozostawionych przez rozszerzenie, którego pakietu już nie ma.</summary>
    public async Task<string> DeleteRetainedAsync(string extId, bool backup)
    {
        await _ops.WaitAsync();
        try
        {
            var r = await _bridge.ExecuteUninstallAsync(extId, UninstallPolicy.DeleteData, backup, BackupDirectory);
            return r.Success ? Loc.T("ext_retained_deleted", extId) : Loc.T("ext_uninstall_failed", r.Error);
        }
        catch (Exception ex)
        {
            return Loc.T("ext_uninstall_failed", ex.Message);
        }
        finally
        {
            _ops.Release();
        }
    }

    /// <summary>Zamknięcie aplikacji: kończy wszystkie workery.</summary>
    public void StopAll()
    {
        foreach (var ext in _extensions) ext.Process?.Kill("stopped");
    }
}