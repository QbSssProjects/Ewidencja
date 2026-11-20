using System.Text.RegularExpressions;

namespace EwidencjaHomeLab.Extensions.Contracts;

/// <summary>manifest.json w katalogu rozszerzenia. Manifest tylko DEKLARUJE wymagania; uprawnienia przyznaje użytkownik (po stronie hosta).</summary>
public sealed record ExtensionManifest(
    string Id,
    string Name,
    string Version,
    string ApiVersion,
    string? Author,
    string? Description,
    string EntryPoint,
    IReadOnlyList<string> Permissions,
    ExtensionDatabaseManifest? Database = null,
    ExtensionUiManifest? Ui = null);

/// <summary>
/// Schemat bazy rozszerzenia. Obiekty powstają wyłącznie w schemacie <see cref="Schema"/> (ext_*), z deklaratywnych
/// migracji (pliki migrations/&lt;id&gt;.json w pakiecie). Rozszerzenie nie przesyła SQL – DDL generuje i wykonuje host.
/// </summary>
public sealed record ExtensionDatabaseManifest(string Schema, string SchemaVersion, IReadOnlyList<ExtensionMigrationRef> Migrations);

/// <param name="Checksum">"SHA256:&lt;hex&gt;" pliku migracji; niezgodność = odmowa wykonania.</param>
/// <param name="File">Ścieżka pliku w pakiecie; domyślnie migrations/&lt;Id&gt;.json.</param>
public sealed record ExtensionMigrationRef(
    string Id, string From, string To, string Checksum, string? File = null, string? Description = null, bool Reversible = false);

public sealed record ExtensionUiManifest(IReadOnlyList<ExtensionTabDefinition>? Tabs = null);

public static class ManifestValidator
{
    /// <summary>1.1: schematy rozszerzeń, dane własne i zakładki. Pakiety 1.0 nadal są zgodne (ta sama wersja główna).</summary>
    public const string SupportedApiVersion = "1.1";

    private static readonly Regex IdRegex = new("^[a-z0-9][a-z0-9._-]{2,63}$", RegexOptions.Compiled);
    private static readonly Regex SchemaRegex = new("^ext_[a-z0-9_]{1,59}$", RegexOptions.Compiled);
    private static readonly Regex MigrationIdRegex = new("^[a-z0-9][a-z0-9._-]{2,99}$", RegexOptions.Compiled);
    private static readonly Regex ChecksumRegex = new("^SHA256:[0-9a-fA-F]{64}$", RegexOptions.Compiled);

    public static readonly IReadOnlyList<string> AllowedTabViewTypes = new[] { "data-table" };

    /// <summary>Nazwa schematu proponowana dla identyfikatora rozszerzenia (np. qbsss.device-barcode → ext_device_barcode).</summary>
    public static string SuggestSchema(string extensionId)
    {
        var tail = extensionId.Contains('.') ? extensionId[(extensionId.LastIndexOf('.') + 1)..] : extensionId;
        var name = Regex.Replace(tail.ToLowerInvariant(), "[^a-z0-9]+", "_").Trim('_');
        return "ext_" + (name.Length > 59 ? name[..59] : name);
    }

    /// <returns>Lista błędów; pusta = manifest poprawny.</returns>
    public static IReadOnlyList<string> Validate(ExtensionManifest m)
    {
        var errors = new List<string>();

        if (!IdRegex.IsMatch(m.Id ?? "")) errors.Add("invalid id");
        if (string.IsNullOrWhiteSpace(m.Name) || m.Name.Length > 80) errors.Add("invalid name");
        if (!System.Version.TryParse(m.Version, out _)) errors.Add("invalid version");
        if ((m.ApiVersion ?? "").Split('.')[0] != SupportedApiVersion.Split('.')[0]) errors.Add("unsupported apiVersion");
        else if (System.Version.TryParse(m.ApiVersion, out var api) && api > System.Version.Parse(SupportedApiVersion))
            errors.Add($"apiVersion {m.ApiVersion} is newer than supported {SupportedApiVersion}");

        // tylko nazwa pliku w katalogu pakietu: żadnych ścieżek, żadnego "..".
        if (string.IsNullOrWhiteSpace(m.EntryPoint)
            || m.EntryPoint != Path.GetFileName(m.EntryPoint)
            || !m.EntryPoint.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            errors.Add("invalid entryPoint (expected a .dll file name in the package root)");

        if (m.Permissions is null)
            errors.Add("missing permissions");
        else
            errors.AddRange(m.Permissions.Where(p => !Contracts.Permissions.IsSupported(p)).Select(p => $"unsupported permission: {p}"));

        if (m.Database is { } db)
        {
            if (!SchemaRegex.IsMatch(db.Schema ?? "")) errors.Add("invalid database.schema (expected ext_<name>)");
            if (!int.TryParse(db.SchemaVersion, out var target) || target < 0) errors.Add("invalid database.schemaVersion");

            var expectedFrom = 0;
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var mig in db.Migrations ?? Array.Empty<ExtensionMigrationRef>())
            {
                if (!MigrationIdRegex.IsMatch(mig.Id ?? "") || !ids.Add(mig.Id!)) errors.Add($"invalid or duplicate migration id: {mig.Id}");
                if (!ChecksumRegex.IsMatch(mig.Checksum ?? "")) errors.Add($"invalid checksum for migration {mig.Id}");
                if (!int.TryParse(mig.From, out var from) || !int.TryParse(mig.To, out var to) || from != expectedFrom || to != from + 1)
                    errors.Add($"migration {mig.Id} must move the schema version by one step ({expectedFrom} → {expectedFrom + 1})");
                else expectedFrom = to;

                var file = mig.File ?? $"migrations/{mig.Id}.json";
                if (file.Contains("..") || Path.IsPathRooted(file) || file.Contains('\\'))
                    errors.Add($"invalid file path for migration {mig.Id}");
            }

            if (int.TryParse(db.SchemaVersion, out var tv) && tv != expectedFrom)
                errors.Add("database.schemaVersion does not match the last migration");

            if (db.Migrations is { Count: > 0 } && !(m.Permissions ?? Array.Empty<string>()).Contains(Contracts.Permissions.ExtensionSchemaMigrate))
                errors.Add($"migrations require the {Contracts.Permissions.ExtensionSchemaMigrate} permission");
        }

        foreach (var tab in m.Ui?.Tabs ?? Array.Empty<ExtensionTabDefinition>())
        {
            if (!IdRegex.IsMatch(tab.Id ?? "")) errors.Add($"invalid tab id: {tab.Id}");
            if (string.IsNullOrWhiteSpace(tab.Title) || tab.Title.Length > 40) errors.Add($"invalid tab title: {tab.Id}");
            if (!AllowedTabViewTypes.Contains(tab.ViewType)) errors.Add($"unsupported tab viewType: {tab.ViewType}");
        }

        return errors;
    }
}
