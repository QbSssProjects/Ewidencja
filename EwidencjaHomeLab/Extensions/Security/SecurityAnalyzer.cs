/*using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text.RegularExpressions;
using EwidencjaHomeLab.Extensions.Contracts;

namespace EwidencjaHomeLab.Extensions.Security;

public enum FindingSeverity { Info = 0, Warning = 1, Blocked = 2 }

public sealed record AnalysisFinding(FindingSeverity Severity, string Code, string Message, string? Evidence = null);

/// <summary>Wynik analizy pakietu. Verdict = najwyższa waga znaleziska; Blocked uniemożliwia włączenie rozszerzenia.</summary>
public sealed record AnalysisReport(string PackageSha256, IReadOnlyList<AnalysisFinding> Findings)
{
    public FindingSeverity Verdict => Findings.Count == 0 ? FindingSeverity.Info : Findings.Max(f => f.Severity);
    public bool Blocked => Verdict == FindingSeverity.Blocked;
}

/// <summary>
/// Analiza STATYCZNA pakietu rozszerzenia przed jego zatwierdzeniem. Nic nie uruchamia: czyta metadane zestawów (.dll)
/// i szuka odwołań do ryzykownych API, kodu natywnego, obcych zależności i plików wykonywalnych w paczce, a manifest
/// porównuje z faktycznym użyciem SDK (nadmiarowe i brakujące uprawnienia).
/// To wsparcie decyzji użytkownika i ostrzeżenie, a NIE gwarancja: kod może ukrywać wywołania przez refleksję czy
/// składanie nazw w czasie działania (takie użycia są zgłaszane jako ostrzeżenie "reflection"). Izolację daje osobny proces,
/// a pełną dopiero piaskownica systemowa.
/// </summary>
public static class SecurityAnalyzer
{
    private sealed record Rule(
        string Code, FindingSeverity Severity, string Message,
        string[]? TypePrefixes = null, string[]? Types = null, string[]? Members = null);

    private static readonly string[] ExecutableExtensions =
        { ".exe", ".com", ".bat", ".cmd", ".ps1", ".vbs", ".js", ".jse", ".wsf", ".lnk", ".msi", ".scr", ".sh", ".so", ".dylib", ".jar" };

    private static readonly string[] HarmlessExtensions = { ".json", ".pdb", ".txt", ".md", ".xml", ".png", ".svg", ".resx" };

    private static readonly Rule[] Rules =
    {
        new("process.start", FindingSeverity.Blocked, "Uruchamianie procesów",
            Types: new[] { "System.Diagnostics.Process", "System.Diagnostics.ProcessStartInfo" }),

        new("code.load", FindingSeverity.Blocked, "Ładowanie lub generowanie kodu w czasie działania",
            TypePrefixes: new[] { "System.Reflection.Emit." },
            Types: new[] { "System.Runtime.Loader.AssemblyLoadContext", "System.Runtime.InteropServices.NativeLibrary" },
            Members: new[]
            {
                "System.Reflection.Assembly::Load", "System.Reflection.Assembly::LoadFrom", "System.Reflection.Assembly::LoadFile",
                "System.Reflection.Assembly::UnsafeLoadFrom", "System.Reflection.Assembly::LoadWithPartialName"
            }),

        new("native.pointer", FindingSeverity.Blocked, "Wskaźniki do kodu natywnego",
            Members: new[] { "System.Runtime.InteropServices.Marshal::GetDelegateForFunctionPointer", "System.Runtime.InteropServices.Marshal::GetFunctionPointerForDelegate" }),

        new("db.direct", FindingSeverity.Blocked, "Bezpośredni sterownik bazy danych (omija bramę rozszerzeń)",
            TypePrefixes: new[] { "YBNpgsql", "Npgsql", "System.Data.", "Microsoft.Data." }),

        new("net.access", FindingSeverity.Warning, "Dostęp do sieci (możliwy wyciek danych)", TypePrefixes: new[] { "System.Net." }),

        new("fs.access", FindingSeverity.Warning, "Bezpośredni dostęp do plików (zapis powinien iść przez IExtensionFilesApi)",
            Types: new[] { "System.IO.File", "System.IO.Directory", "System.IO.FileStream", "System.IO.FileInfo", "System.IO.DirectoryInfo", "System.IO.FileSystemWatcher" }),

        new("registry.access", FindingSeverity.Warning, "Dostęp do rejestru systemu", TypePrefixes: new[] { "Microsoft.Win32." }),

        new("env.access", FindingSeverity.Warning, "Odczyt środowiska i ścieżek systemowych",
            Members: new[]
            {
                "System.Environment::GetEnvironmentVariable", "System.Environment::GetEnvironmentVariables", "System.Environment::SetEnvironmentVariable",
                "System.Environment::ExpandEnvironmentVariables", "System.Environment::GetFolderPath", "System.Environment::GetCommandLineArgs"
            }),

        new("reflection", FindingSeverity.Warning, "Refleksja i dynamiczne wywołania (mogą ukrywać użycie innych API)",
            TypePrefixes: new[] { "System.Reflection." },
            Types: new[] { "System.Activator" },
            Members: new[] { "System.Type::GetType" })
    };

    // metody SDK -> uprawnienia, których wymagają (nazwa typu SDK + "::" + metoda)
    private static readonly (string Member, string[] Permissions)[] SdkUsage =
    {
        ("IExtensionDataApi::GetDevicesAsync", new[] { Permissions.DevicesRead }),
        ("IExtensionDataApi::GetDeviceAsync", new[] { Permissions.DevicesRead }),
        ("IExtensionDataApi::GetSetsAsync", new[] { Permissions.SetsRead }),
        ("IExtensionDataApi::CreateDeviceAsync", new[] { Permissions.DevicesCreate }),
        ("IExtensionDataApi::UpdateDeviceAsync", new[] { Permissions.DevicesUpdate }),
        ("IExtensionDataApi::DeleteDeviceAsync", new[] { Permissions.DevicesDelete }),
        ("IExtensionDataApi::CreateSetAsync", new[] { Permissions.SetsCreate }),
        ("IExtensionDataApi::UpdateSetAsync", new[] { Permissions.SetsUpdate }),
        ("IExtensionDataApi::DeleteSetAsync", new[] { Permissions.SetsDelete }),
        ("IExtensionDataApi::SetParameterValuesAsync", new[] { Permissions.ParametersWrite }),
        ("IExtensionGridApi::RegisterColumnAsync", new[] { Permissions.UiDevicesColumnsRegister }),
        ("IExtensionGridApi::GetGridAsync", new[] { Permissions.UiDevicesRowsRead }),
        ("IExtensionActionsApi::RegisterAsync", new[] { Permissions.UiDevicesActionsRegister }),
        ("IExtensionFilesApi::SaveAsync", new[] { Permissions.FilesExport }),
        ("IExtensionFilesApi::OpenWriteAsync", new[] { Permissions.FilesExport }),
        ("FilesApiExtensions::SaveTextAsync", new[] { Permissions.FilesExport }),
        ("ExportFileExtensions::SaveAsync", new[] { Permissions.FilesExport })
    };

    // odczyty datasetów: nie wiadomo, który dataset, więc uznajemy za możliwe użycie wszystkich uprawnień odczytu
    private static readonly string[] DatasetMembers =
        { "IExtensionDataApi::GetDatasetsAsync", "IExtensionDataApi::GetDatasetPageAsync", "ExportFileExtensions::GetTableAsync" };

    private static readonly string[] DatasetPermissions =
        { Permissions.DevicesRead, Permissions.SetsRead, Permissions.KindsRead, Permissions.ParametersRead };

    private static readonly string[] SensitivePermissions =
    {
        Permissions.DevicesCreate, Permissions.DevicesUpdate, Permissions.DevicesDelete, Permissions.SetsCreate,
        Permissions.SetsUpdate, Permissions.SetsDelete, Permissions.ParametersWrite, Permissions.FilesExportFolder
    };

    private static readonly Regex UrlRegex = new(@"https?://[^\s""']+", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly string[] ExecutableLiterals = { "cmd.exe", "powershell", "wscript", "cscript", "/bin/sh", "/bin/bash", "bash -c" };

    public static AnalysisReport Analyze(string directory, ExtensionManifest manifest, string packageSha256)
    {
        var findings = new List<AnalysisFinding>();
        var members = new HashSet<string>(StringComparer.Ordinal);
        var root = Path.GetFullPath(directory);

        foreach (var info in new DirectoryInfo(root).EnumerateFileSystemInfos("*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(root, info.FullName);

            if (info.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                findings.Add(new(FindingSeverity.Blocked, "package.link", "Dowiązanie symboliczne w paczce (może wskazywać poza paczkę)", relative));
                continue;
            }

            if (info is DirectoryInfo) continue;

            var extension = info.Extension.ToLowerInvariant();
            if (ExecutableExtensions.Contains(extension))
                findings.Add(new(FindingSeverity.Blocked, "package.executable", "Plik wykonywalny lub skrypt w paczce", relative));
            else if (extension == ".dll")
                AnalyzeAssembly(info.FullName, relative, findings, members);
            else if (!HarmlessExtensions.Contains(extension))
                findings.Add(new(FindingSeverity.Warning, "package.file", "Nietypowy plik w paczce", relative));
        }

        CheckPermissions(manifest, members, findings);

        return new AnalysisReport(packageSha256, findings.OrderByDescending(f => f.Severity).ThenBy(f => f.Code).ToList());
    }

    private static void AnalyzeAssembly(string path, string relative, List<AnalysisFinding> findings, HashSet<string> sdkMembers)
    {
        try
        {
            using var stream = File.OpenRead(path);
            using var pe = new PEReader(stream);

            if (!pe.HasMetadata)
            {
                findings.Add(new(FindingSeverity.Blocked, "native.binary", "Biblioteka natywna (nie .NET)", relative));
                return;
            }

            var md = pe.GetMetadataReader();
            var types = new HashSet<string>(StringComparer.Ordinal);
            var members = new HashSet<string>(StringComparer.Ordinal);

            foreach (var handle in md.TypeReferences) types.Add(FullName(md, handle));

            foreach (var handle in md.MemberReferences)
            {
                var member = md.GetMemberReference(handle);
                if (member.Parent.Kind != HandleKind.TypeReference) continue;

                var type = FullName(md, (TypeReferenceHandle)member.Parent);
                members.Add(type + "::" + md.GetString(member.Name));

                if (type.StartsWith("EwidencjaHomeLab.Extensions.SDK.", StringComparison.Ordinal))
                    sdkMembers.Add(type["EwidencjaHomeLab.Extensions.SDK.".Length..].Replace("Export.", "") + "::" + md.GetString(member.Name));
            }

            // P/Invoke: metody z importem z biblioteki natywnej
            var pinvoke = md.MethodDefinitions.Count(h => !md.GetMethodDefinition(h).GetImport().Module.IsNil);
            if (pinvoke > 0)
                findings.Add(new(FindingSeverity.Blocked, "native.pinvoke", "Wywołania kodu natywnego (P/Invoke)", $"{relative}: {pinvoke} metod"));

            foreach (var rule in Rules)
            {
                var hits = types.Where(t => rule.Types?.Contains(t) == true || rule.TypePrefixes?.Any(p => t.StartsWith(p, StringComparison.Ordinal)) == true)
                    .Concat(members.Where(m => rule.Members?.Contains(m) == true))
                    .Distinct().Take(3).ToList();

                if (hits.Count > 0) findings.Add(new(rule.Severity, rule.Code, rule.Message, $"{relative}: {string.Join(", ", hits)}"));
            }

            // obce zależności (poza platformą i SDK)
            foreach (var handle in md.AssemblyReferences)
            {
                var name = md.GetString(md.GetAssemblyReference(handle).Name);
                if (!IsTrustedAssembly(name))
                    findings.Add(new(FindingSeverity.Warning, "dependency.thirdparty", "Zależność od zewnętrznej biblioteki", $"{relative}: {name}"));
            }

            ScanLiterals(md, relative, findings);
        }
        catch (Exception ex) when (ex is BadImageFormatException or InvalidOperationException or IOException)
        {
            findings.Add(new(FindingSeverity.Blocked, "assembly.unreadable", "Nie można odczytać zestawu (uszkodzony lub nietypowy)", $"{relative}: {ex.Message}"));
        }
    }

    private static bool IsTrustedAssembly(string name) =>
        name.StartsWith("System", StringComparison.Ordinal) || name.StartsWith("Microsoft.", StringComparison.Ordinal)
        || name is "netstandard" or "mscorlib" or "WindowsBase"
        || name.StartsWith("EwidencjaHomeLab.Extensions.", StringComparison.Ordinal);

    private static string FullName(MetadataReader md, TypeReferenceHandle handle)
    {
        var type = md.GetTypeReference(handle);
        var name = md.GetString(type.Name);

        if (type.ResolutionScope.Kind == HandleKind.TypeReference)
            return FullName(md, (TypeReferenceHandle)type.ResolutionScope) + "/" + name;

        var ns = md.GetString(type.Namespace);
        return ns.Length == 0 ? name : ns + "." + name;
    }

    /// <summary>Literały tekstowe w kodzie: adresy sieciowe, nazwy powłok i fragmenty parametrów połączenia z bazą.</summary>
    private static void ScanLiterals(MetadataReader md, string relative, List<AnalysisFinding> findings)
    {
        var urls = new List<string>();
        var executables = new List<string>();
        var credentials = false;

        var handle = MetadataTokens.UserStringHandle(0);
        while (!handle.IsNil)
        {
            var text = md.GetUserString(handle);
            if (text.Length is > 0 and < 2000)
            {
                var url = UrlRegex.Match(text);
                if (url.Success && urls.Count < 3) urls.Add(url.Value);

                var lower = text.ToLowerInvariant();
                var exe = ExecutableLiterals.FirstOrDefault(lower.Contains);
                if (exe is not null && executables.Count < 3) executables.Add(exe);

                if (lower.Contains("password=") || lower.Contains("pwd=") || (lower.Contains("host=") && lower.Contains("username="))) credentials = true;
            }

            handle = md.GetNextHandle(handle);
        }

        if (urls.Count > 0) findings.Add(new(FindingSeverity.Warning, "net.endpoint", "Adresy sieciowe w kodzie", $"{relative}: {string.Join(", ", urls)}"));
        if (executables.Count > 0) findings.Add(new(FindingSeverity.Warning, "exec.literal", "Nazwy powłok i interpreterów w kodzie", $"{relative}: {string.Join(", ", executables)}"));
        if (credentials) findings.Add(new(FindingSeverity.Warning, "db.credentials", "Fragmenty parametrów połączenia z bazą w kodzie", relative));
    }

    /// <summary>Manifest a faktyczne użycie SDK: brakujące uprawnienia (wywołanie zostanie odrzucone) i nadmiarowe (zasada najmniejszych uprawnień).</summary>
    private static void CheckPermissions(ExtensionManifest manifest, HashSet<string> sdkMembers, List<AnalysisFinding> findings)
    {
        var used = new HashSet<string>(StringComparer.Ordinal);

        foreach (var (member, permissions) in SdkUsage)
            if (sdkMembers.Contains(member))
                foreach (var p in permissions) used.Add(p);

        var datasetAccess = DatasetMembers.Any(sdkMembers.Contains);
        var filesAccess = used.Contains(Permissions.FilesExport);

        foreach (var p in used.Where(p => !manifest.Permissions.Contains(p)))
            findings.Add(new(FindingSeverity.Warning, "permission.missing", "Kod używa API, ale manifest nie prosi o uprawnienie (wywołanie zostanie odrzucone)", p));

        foreach (var p in manifest.Permissions)
        {
            if (used.Contains(p)) continue;
            if (datasetAccess && DatasetPermissions.Contains(p)) continue;                      // dataset: nie wiadomo który
            if (filesAccess && p == Permissions.FilesExportFolder) continue;                    // tryb zapisu jest parametrem wywołania

            findings.Add(new(
                SensitivePermissions.Contains(p) ? FindingSeverity.Warning : FindingSeverity.Info,
                "permission.unused", "Uprawnienie z manifestu bez widocznego użycia w kodzie (nadmiarowe?)", p));
        }
    }
}*/