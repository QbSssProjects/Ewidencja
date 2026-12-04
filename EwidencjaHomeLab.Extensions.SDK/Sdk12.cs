using System.Globalization;
using System.Text;
using System.Text.Json;
using EwidencjaHomeLab.Extensions.Contracts;

namespace EwidencjaHomeLab.Extensions.SDK;

public delegate Task<ActionResult> ActionHandler(ActionContext context, CancellationToken cancellationToken);

/// <summary>Dane akcji: klucz zaznaczonego wiersza (scope "row"), wartości formularza i język wywołania.</summary>
public sealed record ActionContext(
    string ActionId,
    string TabId,
    IReadOnlyDictionary<string, JsonElement>? RowKey,
    IReadOnlyDictionary<string, JsonElement> Values,
    string? Language = null,
    IExtensionLocalizer? Localizer = null)
{
    /// <summary>
    /// Tłumaczy klucz z i18n/{kod}.json rozszerzenia w języku aplikacji z chwili wywołania akcji
    /// (fallback: język domyślny, potem „!klucz”). Argumenty jak w string.Format.
    /// </summary>
    public string T(string key, params object?[] args)
    {
        return Localizer is null ? "!" + key : Localizer.T(key, Language, args);
    }

    public string? GetString(string field)
    {
        return Values.TryGetValue(field, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    }

    public decimal? GetDecimal(string field)
    {
        return Values.TryGetValue(field, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDecimal() : null;
    }

    public long? GetInt64(string field)
    {
        return Values.TryGetValue(field, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n)
            ? n
            : null;
    }

    public bool GetBool(string field)
    {
        return Values.TryGetValue(field, out var v) && v.ValueKind == JsonValueKind.True;
    }

    public Guid? GetGuid(string field)
    {
        return Guid.TryParse(GetString(field), out var g) ? g : null;
    }

    public DateOnly? GetDate(string field)
    {
        return DateOnly.TryParse(GetString(field), CultureInfo.InvariantCulture, out var d) ? d : null;
    }

    /// <summary>Wartość kolumny klucza głównego zaznaczonego wiersza.</summary>
    public string? KeyString(string column)
    {
        return RowKey is not null && RowKey.TryGetValue(column, out var v)
            ? (v.ValueKind == JsonValueKind.String ? v.GetString() : v.GetRawText())
            : null;
    }
}

public interface IExtensionActionsApi
{
    /// <summary>Rejestruje obsługę akcji zadeklarowanej w manifeście. Wywołaj w InitializeAsync.</summary>
    void Register(string actionId, ActionHandler handler);
}

public interface IExtensionFilesApi
{
    Task<StoredFileDto> GetInfoAsync(string fileId, CancellationToken cancellationToken = default);

    /// <summary>Strumień tylko do odczytu z Seek (np. dla ZipArchive/3MF); dane przychodzą z hosta w kawałkach.</summary>
    Task<Stream> OpenReadAsync(string fileId, CancellationToken cancellationToken = default);

    Task<StoredFileDto> WriteAsync(string fileName, Stream content, CancellationToken cancellationToken = default);

    Task<StoredFileDto> WriteAllBytesAsync(string fileName, ReadOnlyMemory<byte> content,
        CancellationToken cancellationToken = default);

    Task DeleteAsync(string fileId, CancellationToken cancellationToken = default);
}

public static class FilesApiExtensions
{
    /// <summary>Tekst jako UTF-8 (domyślnie z BOM, żeby Excel poprawnie czytał polskie znaki w CSV).</summary>
    public static Task<StoredFileDto> WriteAllTextAsync(
        this IExtensionFilesApi files, string fileName, string text, CancellationToken cancellationToken = default,
        bool utf8Bom = true)
    {
        var encoding = new UTF8Encoding(utf8Bom);
        var bytes = encoding.GetPreamble().Concat(encoding.GetBytes(text)).ToArray();
        return files.WriteAllBytesAsync(fileName, bytes, cancellationToken);
    }
}

/// <summary>Pomocnicy do budowania i czytania wierszy tabel rozszerzenia (bez enumów: serializują się jako liczby).</summary>
public static class ExtensionRow
{
    public static Dictionary<string, JsonElement> Of(params (string Column, object? Value)[] fields)
    {
        return fields.ToDictionary(f => f.Column,
            f => JsonSerializer.SerializeToElement(f.Value, f.Value?.GetType() ?? typeof(object)));
    }

    public static string? Str(this IReadOnlyDictionary<string, JsonElement> row, string column)
    {
        return row.TryGetValue(column, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    }

    public static decimal? Dec(this IReadOnlyDictionary<string, JsonElement> row, string column)
    {
        return row.TryGetValue(column, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDecimal() : null;
    }

    public static long? Long(this IReadOnlyDictionary<string, JsonElement> row, string column)
    {
        return row.TryGetValue(column, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n)
            ? n
            : null;
    }

    public static Guid? Guid(this IReadOnlyDictionary<string, JsonElement> row, string column)
    {
        return System.Guid.TryParse(row.Str(column), out var g) ? g : null;
    }

    public static bool Bool(this IReadOnlyDictionary<string, JsonElement> row, string column)
    {
        return row.TryGetValue(column, out var v) && v.ValueKind == JsonValueKind.True;
    }
}