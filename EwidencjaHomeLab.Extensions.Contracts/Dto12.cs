using System.Text.Json;
using System.Text.RegularExpressions;

namespace EwidencjaHomeLab.Extensions.Contracts;

// ---------- akcje i formularze ----------

public static class FormFieldTypes
{
    public const string Text = "text",
        TextArea = "textarea",
        Number = "number",
        Integer = "integer",
        Date = "date",
        Select = "select",
        Checkbox = "checkbox",
        Color = "color",
        File = "file";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
        { Text, TextArea, Number, Integer, Date, Select, Checkbox, Color, File };
}

/// <summary>Scope: "tab" (przycisk w pasku zakładki) albo "row" (wymaga zaznaczonego wiersza; host podaje jego klucz główny).</summary>
/// <summary>Render: text (domyślnie), progress (pasek 0–100), color (próbka z #RRGGBB), badge (plakietka wg Colors).</summary>
public sealed record ExtensionTabColumn(
    string Column,
    string? Header = null,
    string Render = "text",
    string? Format = null,
    string? TextColumn = null,
    string? ColorBy = null,
    IReadOnlyDictionary<string, string>? Colors = null);

public static class ColumnRenders
{
    public const string Text = "text", Progress = "progress", Color = "color", Badge = "badge";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
        { Text, Progress, Color, Badge };
}

/// <param name="Prefill">pole formularza → kolumna wiersza; host wpisuje wartości wiersza jako domyślne (edycja).</param>
/// <param name="Role">"edit": akcja uruchamiana dwukliknięciem wiersza (scope „row”, jedna na zakładkę).</param>
public sealed record ExtensionActionDefinition(
    string Id,
    string Title,
    string TabId,
    string Scope = "tab",
    string? Confirm = null,
    ExtensionFormDefinition? Form = null,
    IReadOnlyDictionary<string, string>? Prefill = null,
    string? Role = null);

public sealed record ExtensionFormDefinition(
    string Title,
    IReadOnlyList<FormFieldDefinition> Fields,
    string? SubmitLabel = null);

/// <summary>Teksty (Title, Label, Help, opcje, Confirm) mogą być kluczami „@klucz” z i18n/{kod}.json rozszerzenia.</summary>
public sealed record FormFieldDefinition(
    string Id,
    string Label,
    string Type,
    bool Required = false,
    JsonElement? Default = null,
    IReadOnlyList<FormOption>? Options = null,
    FormOptionsSource? OptionsFrom = null,
    double? Min = null,
    double? Max = null,
    int? MaxLength = null,
    IReadOnlyList<string>? Accept = null,
    long? MaxBytes = null,
    string? Help = null);

public sealed record FormOption(string Value, string Label);

public sealed record FormOptionsSource(
    string Table,
    string ValueColumn,
    string LabelColumn,
    IReadOnlyList<QueryFilter>? Where = null,
    int Limit = 200);

/// <summary>Host → worker. Language: kod języka aplikacji w chwili wywołania (do tłumaczenia komunikatów).</summary>
public sealed record ActionInvocation(
    string ActionId,
    string TabId,
    IReadOnlyDictionary<string, JsonElement>? RowKey,
    IReadOnlyDictionary<string, JsonElement>? Values,
    string InvocationId,
    string? Language = null);

/// <summary>FileId/FileName: host zaproponuje użytkownikowi zapis tego pliku i usunie go z magazynu.</summary>
public sealed record ActionResult(
    bool Success,
    string? Message = null,
    bool Refresh = false,
    string? ErrorCode = null,
    string? FileId = null,
    string? FileName = null)
{
    public static ActionResult Ok(string? message = null, bool refresh = true)
    {
        return new ActionResult(true, message, refresh);
    }

    public static ActionResult Fail(string code, string message)
    {
        return new ActionResult(false, message, false, code);
    }

    public static ActionResult SaveFile(StoredFileDto file, string? message = null)
    {
        return new ActionResult(true, message, false, null, file.FileId, file.Name);
    }
}

// ---------- zapytania i wsad ----------

public static class QueryOps
{
    public const string Eq = "eq",
        Ne = "ne",
        Lt = "lt",
        Lte = "lte",
        Gt = "gt",
        Gte = "gte",
        In = "in",
        Prefix = "prefix",
        Contains = "contains",
        IsNull = "isnull",
        NotNull = "notnull";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
        { Eq, Ne, Lt, Lte, Gt, Gte, In, Prefix, Contains, IsNull, NotNull };
}

public sealed record QueryFilter(string Column, string Op, JsonElement? Value = null);

public sealed record QueryOrder(string Column, bool Descending = false);

public sealed record ExtensionQueryRequest(
    string Table,
    IReadOnlyList<QueryFilter>? Where = null,
    IReadOnlyList<QueryOrder>? OrderBy = null,
    int Limit = 100,
    int Offset = 0);

public sealed record ExtensionCountRequest(string Table, IReadOnlyList<QueryFilter>? Where = null);

public sealed record CountDto(long Count);

public static class BatchOps
{
    public const string Insert = "insert", Update = "update", Delete = "delete";
}

public sealed record BatchOperation(
    string Op,
    string Table,
    IReadOnlyDictionary<string, JsonElement>? Values = null,
    IReadOnlyDictionary<string, JsonElement>? Key = null,
    long? ExpectedVersion = null)
{
    public static BatchOperation Insert(string table, IReadOnlyDictionary<string, JsonElement> values)
    {
        return new BatchOperation(BatchOps.Insert, table, values);
    }

    public static BatchOperation Update(
        string table, IReadOnlyDictionary<string, JsonElement> key, IReadOnlyDictionary<string, JsonElement> values,
        long? expectedVersion = null)
    {
        return new BatchOperation(BatchOps.Update, table, values, key, expectedVersion);
    }

    public static BatchOperation Delete(string table, IReadOnlyDictionary<string, JsonElement> key)
    {
        return new BatchOperation(BatchOps.Delete, table, null, key);
    }
}

public sealed record ExtensionBatchRequest(IReadOnlyList<BatchOperation> Operations);

/// <summary>Wszystko albo nic. Generated: numery nadane z tokenów {id:klucz} (klucz tokenu → wartość).</summary>
public sealed record BatchResultDto(
    bool Success,
    IReadOnlyList<string?> Ids,
    string? Error,
    string? ErrorCode,
    int? FailedIndex,
    IReadOnlyDictionary<string, string>? Generated = null);

/// <summary>
/// Tokeny numeracji w wartościach tekstowych operacji wsadu: {id:klucz} lub {id:klucz#2} (różne sufiksy = różne numery).
/// Host podstawia je w tej samej transakcji; ten sam token w jednym wsadzie daje tę samą wartość.
/// Wynik ma format rdzenia: PREFIKS/N/DD/MM/RRRR (prefiksy deklaruje manifest w sekcji "ids").
/// </summary>
public static class IdTokens
{
    private static readonly Regex Pattern = new(@"\{id:([a-z][a-z0-9_]{0,30})(#[0-9]{1,3})?\}", RegexOptions.Compiled);

    public static IEnumerable<(string Token, string Key)> Find(string text)
    {
        return Pattern.Matches(text).Select(m => (m.Groups[1].Value + m.Groups[2].Value, m.Groups[1].Value));
    }

    public static string Apply(string text, IReadOnlyDictionary<string, string>? generated)
    {
        return generated is null || generated.Count == 0
            ? text
            : Pattern.Replace(text,
                m => generated.TryGetValue(m.Groups[1].Value + m.Groups[2].Value, out var value) ? value : m.Value);
    }
}

// ---------- pliki ----------

public static class FileLimits
{
    public const int MaxChunkBytes = 512 * 1024;
    public const long MaxFileBytes = 256L * 1024 * 1024;
    public const int MaxOpenUploads = 4;
}

public sealed record StoredFileDto(string FileId, string Name, long Size, string Sha256, DateTimeOffset CreatedAt);

public sealed record BeginUploadRequest(string FileName, long? ExpectedSize = null);

public sealed record BeginUploadDto(string UploadId, int MaxChunkBytes);

public sealed record AppendChunkRequest(string UploadId, long Offset, string Data);

public sealed record UploadIdRequest(string UploadId);

public sealed record FileIdRequest(string FileId);

public sealed record ReadChunkRequest(string FileId, long Offset, int Length);

public sealed record FileChunkDto(long Offset, string Data, bool Eof);