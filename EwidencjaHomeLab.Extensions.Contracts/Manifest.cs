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
    ExtensionUiManifest? Ui = null,
    ExtensionLocalizationManifest? Localization = null,
    IReadOnlyList<ExtensionIdDefinition>? Ids = null,
    ExtensionSearchManifest? Search = null);

public sealed record ExtensionLocalizationManifest(string Default, IReadOnlyList<string> Languages);

public sealed record ExtensionIdDefinition(string Key, string Prefix);

/// <summary>
/// API 1.4: udział rozszerzenia w wyszukiwarce hosta (szybkiej i zaawansowanej). Rozszerzenie niczego nie wykonuje:
/// DEKLARUJE tabele i kolumny, a zapytanie buduje i wykonuje host na własnej tabeli rozszerzenia.
/// </summary>
public sealed record ExtensionSearchManifest(IReadOnlyList<ExtensionSearchSource> Sources);

/// <param name="Table">Tabela z własnego schematu rozszerzenia (bez prefiksu schematu).</param>
/// <param name="IdColumn">Kolumna z identyfikatorem rekordu, np. SPL/1/04/12/2026.</param>
/// <param name="TitleColumn">Kolumna z nazwą pokazywaną na liście wyników.</param>
/// <param name="Label">Rodzaj obiektu w wynikach (np. „Szpula”); może być kluczem „@klucz” z i18n. Domyślnie nazwa rozszerzenia.</param>
/// <param name="Columns">Dodatkowe kolumny przeszukiwane w szybkim wyszukiwaniu (identyfikator i nazwa są zawsze).</param>
public sealed record ExtensionSearchSource(
    string Table,
    string IdColumn,
    string TitleColumn,
    string? Label = null,
    IReadOnlyList<ExtensionSearchColumn>? Columns = null);

/// <param name="Label">Opis dopasowania pokazywany w wynikach (np. „kolor”); może być kluczem „@klucz”. Domyślnie nazwa kolumny.</param>
public sealed record ExtensionSearchColumn(string Column, string? Label = null);

/// <summary>
/// Schemat bazy rozszerzenia. Obiekty powstają wyłącznie w schemacie <see cref="Schema"/> (ext_*), z deklaratywnych
/// migracji (pliki migrations/&lt;id&gt;.json w pakiecie). Rozszerzenie nie przesyła SQL – DDL generuje i wykonuje host.
/// </summary>
public sealed record ExtensionDatabaseManifest(
    string Schema,
    string SchemaVersion,
    IReadOnlyList<ExtensionMigrationRef> Migrations);

/// <param name="Checksum">"SHA256:&lt;hex&gt;" pliku migracji; niezgodność = odmowa wykonania.</param>
/// <param name="File">Ścieżka pliku w pakiecie; domyślnie migrations/&lt;Id&gt;.json.</param>
public sealed record ExtensionMigrationRef(
    string Id,
    string From,
    string To,
    string Checksum,
    string? File = null,
    string? Description = null,
    bool Reversible = false);

public sealed record ExtensionUiManifest(
    IReadOnlyList<ExtensionTabDefinition>? Tabs = null,
    IReadOnlyList<ExtensionActionDefinition>? Actions = null);

public static class ManifestValidator
{
    /// <summary>1.1: schematy rozszerzeń, dane własne i zakładki. Pakiety 1.0 nadal są zgodne (ta sama wersja główna).</summary>
    public const string SupportedApiVersion = "1.4";

    private static readonly Regex LangRegex = new("^[a-z]{2,3}(-[A-Za-z]{2,4})?$", RegexOptions.Compiled);
    private static readonly Regex IdKeyRegex = new("^[a-z][a-z0-9_]{0,30}$", RegexOptions.Compiled);
    private static readonly Regex IdPrefixRegex = new("^[A-Z0-9]{2,8}$", RegexOptions.Compiled);
    private static readonly Regex HexRegex = new("^#[0-9A-Fa-f]{6}$", RegexOptions.Compiled);

    private static readonly Regex IdRegex = new("^[a-z0-9][a-z0-9._-]{2,63}$", RegexOptions.Compiled);
    private static readonly Regex SchemaRegex = new("^ext_[a-z0-9_]{1,59}$", RegexOptions.Compiled);
    private static readonly Regex MigrationIdRegex = new("^[a-z0-9][a-z0-9._-]{2,99}$", RegexOptions.Compiled);
    private static readonly Regex ChecksumRegex = new("^SHA256:[0-9a-fA-F]{64}$", RegexOptions.Compiled);

    public static readonly IReadOnlyList<string> AllowedTabViewTypes = new[] { "data-table" };

    private static readonly Regex ActionIdRegex = new("^[a-z0-9][a-z0-9._-]{2,63}$", RegexOptions.Compiled);
    private static readonly Regex FieldIdRegex = new("^[a-z][a-z0-9_]{0,40}$", RegexOptions.Compiled);
    private static readonly Regex DbNameRegex = new("^[a-z][a-z0-9_]{0,62}$", RegexOptions.Compiled);
    private static readonly Regex AcceptRegex = new("^\\.[a-z0-9]{1,8}$", RegexOptions.Compiled);

    public const int MaxActionsPerTab = 8;
    public const int MaxFormFields = 20;
    public const int MaxSearchSources = 10;
    public const int MaxSearchColumns = 20;


    private static IEnumerable<string> ValidateAction(ExtensionActionDefinition a, ISet<string> tabIds,
        ISet<string> seen)
    {
        var id = a.Id ?? "";
        if (a.Role is not null && (a.Role != "edit" || a.Scope != "row"))
            yield return $"action {id}: role must be 'edit' and the scope 'row'";
        if (a.Prefill is { Count: > 0 } &&
            (a.Form is null || a.Prefill.Keys.Any(k => a.Form.Fields.All(f => f.Id != k))))
            yield return $"action {id}: prefill refers to a missing form field";

        if (!ActionIdRegex.IsMatch(id) || !seen.Add(id)) yield return $"invalid or duplicate action id: {id}";
        if (string.IsNullOrWhiteSpace(a.Title) || a.Title.Length > 40) yield return $"invalid action title: {id}";
        if (a.Scope is not ("tab" or "row")) yield return $"invalid action scope: {id}";
        if (!tabIds.Contains(a.TabId ?? "")) yield return $"action {id} refers to an undeclared tab: {a.TabId}";
        if (a.Confirm is { Length: > 300 }) yield return $"action confirm text too long: {id}";
        if (a.Form is null) yield break;

        if (a.Form.Fields is not { Count: > 0 and <= MaxFormFields })
        {
            yield return $"action {id}: form needs 1–{MaxFormFields} fields";
            yield break;
        }

        var fieldIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var f in a.Form.Fields)
        {
            var fid = f.Id ?? "";
            if (!FieldIdRegex.IsMatch(fid) || !fieldIds.Add(fid))
                yield return $"action {id}: invalid or duplicate field id: {fid}";
            if (string.IsNullOrWhiteSpace(f.Label) || f.Label.Length > 80)
                yield return $"action {id}: invalid label of field {fid}";
            if (!FormFieldTypes.All.Contains(f.Type ?? ""))
            {
                yield return $"action {id}: unsupported field type: {f.Type}";
                continue;
            }

            if (f.Type == FormFieldTypes.Select)
            {
                var hasStatic = f.Options is { Count: > 0 };
                if (hasStatic == f.OptionsFrom is not null)
                    yield return $"action {id}: select {fid} needs exactly one of options / optionsFrom";
                if (f.OptionsFrom is { } src)
                {
                    if (!DbNameRegex.IsMatch(src.Table ?? "") || !DbNameRegex.IsMatch(src.ValueColumn ?? "") ||
                        !DbNameRegex.IsMatch(src.LabelColumn ?? ""))
                        yield return $"action {id}: invalid optionsFrom of field {fid}";
                    foreach (var w in src.Where ?? Array.Empty<QueryFilter>())
                        if (!DbNameRegex.IsMatch(w.Column ?? "") || !QueryOps.All.Contains(w.Op ?? ""))
                            yield return $"action {id}: invalid optionsFrom filter of field {fid}";
                }
            }

            if (f.Type == FormFieldTypes.File)
            {
                if (f.Accept is { } accept && accept.Any(x => !AcceptRegex.IsMatch(x ?? "")))
                    yield return $"action {id}: invalid accept list of field {fid}";
                if (f.MaxBytes is { } max && (max <= 0 || max > FileLimits.MaxFileBytes))
                    yield return $"action {id}: invalid maxBytes of field {fid}";
            }
        }
    }


    private static IEnumerable<string> ValidateSearch(ExtensionManifest m, ExtensionSearchManifest search)
    {
        var permissions = m.Permissions ?? Array.Empty<string>();
        if (m.Database is null) yield return "search requires a database section";
        if (!permissions.Contains(Permissions.ExtensionDataRead) && !permissions.Contains(Permissions.UiTabsRegister))
            yield return $"search requires the {Permissions.ExtensionDataRead} permission";

        if (search.Sources is not { Count: > 0 and <= MaxSearchSources })
        {
            yield return $"search: 1–{MaxSearchSources} sources required";
            yield break;
        }

        var tables = new HashSet<string>(StringComparer.Ordinal);
        foreach (var s in search.Sources)
        {
            if (!DbNameRegex.IsMatch(s.Table ?? "") || !tables.Add(s.Table!))
                yield return $"search: invalid or duplicate table: {s.Table}";
            if (!DbNameRegex.IsMatch(s.IdColumn ?? "")) yield return $"search {s.Table}: invalid idColumn";
            if (!DbNameRegex.IsMatch(s.TitleColumn ?? "")) yield return $"search {s.Table}: invalid titleColumn";
            if (s.Label is { Length: > 40 }) yield return $"search {s.Table}: label too long";

            if (s.Columns is null) continue;
            if (s.Columns.Count > MaxSearchColumns)
                yield return $"search {s.Table}: more than {MaxSearchColumns} columns";
            foreach (var c in s.Columns)
            {
                if (!DbNameRegex.IsMatch(c.Column ?? "")) yield return $"search {s.Table}: invalid column {c.Column}";
                if (c.Label is { Length: > 40 }) yield return $"search {s.Table}: label too long for column {c.Column}";
            }
        }
    }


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
        if (!Version.TryParse(m.Version, out _)) errors.Add("invalid version");
        if ((m.ApiVersion ?? "").Split('.')[0] != SupportedApiVersion.Split('.')[0])
            errors.Add("unsupported apiVersion");
        else if (Version.TryParse(m.ApiVersion, out var api) && api > Version.Parse(SupportedApiVersion))
            errors.Add($"apiVersion {m.ApiVersion} is newer than supported {SupportedApiVersion}");

        // tylko nazwa pliku w katalogu pakietu: żadnych ścieżek, żadnego "..".
        if (string.IsNullOrWhiteSpace(m.EntryPoint)
            || m.EntryPoint != Path.GetFileName(m.EntryPoint)
            || !m.EntryPoint.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            errors.Add("invalid entryPoint (expected a .dll file name in the package root)");

        if (m.Permissions is null)
            errors.Add("missing permissions");
        else
            errors.AddRange(m.Permissions.Where(p => !Permissions.IsSupported(p))
                .Select(p => $"unsupported permission: {p}"));

        if (m.Database is { } db)
        {
            if (!SchemaRegex.IsMatch(db.Schema ?? "")) errors.Add("invalid database.schema (expected ext_<name>)");
            if (!int.TryParse(db.SchemaVersion, out var target) || target < 0)
                errors.Add("invalid database.schemaVersion");

            var expectedFrom = 0;
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var mig in db.Migrations ?? Array.Empty<ExtensionMigrationRef>())
            {
                if (!MigrationIdRegex.IsMatch(mig.Id ?? "") || !ids.Add(mig.Id!))
                    errors.Add($"invalid or duplicate migration id: {mig.Id}");
                if (!ChecksumRegex.IsMatch(mig.Checksum ?? "")) errors.Add($"invalid checksum for migration {mig.Id}");
                if (!int.TryParse(mig.From, out var from) || !int.TryParse(mig.To, out var to) ||
                    from != expectedFrom || to != from + 1)
                    errors.Add(
                        $"migration {mig.Id} must move the schema version by one step ({expectedFrom} → {expectedFrom + 1})");
                else expectedFrom = to;

                var file = mig.File ?? $"migrations/{mig.Id}.json";
                if (file.Contains("..") || Path.IsPathRooted(file) || file.Contains('\\'))
                    errors.Add($"invalid file path for migration {mig.Id}");
            }

            if (int.TryParse(db.SchemaVersion, out var tv) && tv != expectedFrom)
                errors.Add("database.schemaVersion does not match the last migration");

            if (db.Migrations is { Count: > 0 } &&
                !(m.Permissions ?? Array.Empty<string>()).Contains(Permissions.ExtensionSchemaMigrate))
                errors.Add($"migrations require the {Permissions.ExtensionSchemaMigrate} permission");
        }

        foreach (var tab in m.Ui?.Tabs ?? Array.Empty<ExtensionTabDefinition>())
        {
            if (!IdRegex.IsMatch(tab.Id ?? "")) errors.Add($"invalid tab id: {tab.Id}");
            if (string.IsNullOrWhiteSpace(tab.Title) || tab.Title.Length > 40)
                errors.Add($"invalid tab title: {tab.Id}");
            if (!AllowedTabViewTypes.Contains(tab.ViewType)) errors.Add($"unsupported tab viewType: {tab.ViewType}");
        }

        var tabIds = (m.Ui?.Tabs ?? Array.Empty<ExtensionTabDefinition>()).Select(t => t.Id)
            .ToHashSet(StringComparer.Ordinal);
        var actions = m.Ui?.Actions ?? Array.Empty<ExtensionActionDefinition>();

        if (actions.Count > 0 && !(m.Permissions ?? Array.Empty<string>()).Contains(Permissions.UiActionsRegister))
            errors.Add($"actions require the {Permissions.UiActionsRegister} permission");

        var seenActions = new HashSet<string>(StringComparer.Ordinal);
        foreach (var action in actions) errors.AddRange(ValidateAction(action, tabIds, seenActions));
        foreach (var group in actions.GroupBy(a => a.TabId))
            if (group.Count() > MaxActionsPerTab)
                errors.Add($"tab {group.Key}: more than {MaxActionsPerTab} actions");

        if (m.Localization is { } loc)
        {
            if (loc.Languages is not { Count: > 0 } || loc.Languages.Any(l => !LangRegex.IsMatch(l ?? "")))
                errors.Add("localization: invalid language list");
            else if (!loc.Languages.Contains(loc.Default))
                errors.Add("localization: the default language must be on the list");
        }

        if (m.Ids is { Count: > 0 } idsM)
        {
            if (m.Database is null) errors.Add("ids require a database section");
            if (idsM.Any(i => !IdKeyRegex.IsMatch(i.Key ?? "")) ||
                idsM.Select(i => i.Key).Distinct(StringComparer.Ordinal).Count() != idsM.Count)
                errors.Add("ids: invalid or duplicate key");
            if (idsM.Any(i => !IdPrefixRegex.IsMatch(i.Prefix ?? "")) ||
                idsM.Select(i => i.Prefix).Distinct(StringComparer.Ordinal).Count() != idsM.Count)
                errors.Add("ids: prefixes must be 2-8 characters A-Z/0-9 and unique");
        }


        if (m.Search is { } search)
            errors.AddRange(ValidateSearch(m, search));

        foreach (var g in actions.Where(a => a.Role == "edit").GroupBy(a => a.TabId))
            if (g.Count() > 1)
                errors.Add($"tab {g.Key}: more than one edit action");

        foreach (var tab in m.Ui?.Tabs ?? Array.Empty<ExtensionTabDefinition>())
        {
            if (tab.Columns is not { } columns) continue;
            if (columns.Count > 30) errors.Add($"tab {tab.Id}: more than 30 columns");
            foreach (var col in columns)
            {
                if (!DbNameRegex.IsMatch(col.Column ?? "") || !ColumnRenders.All.Contains(col.Render ?? ""))
                    errors.Add($"tab {tab.Id}: invalid column {col.Column}");
                if (col.Colors?.Values.Any(v => !HexRegex.IsMatch(v ?? "")) == true)
                    errors.Add($"tab {tab.Id}: invalid colour in column {col.Column}");
            }
        }

        return errors;
    }
}