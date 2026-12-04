using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;

namespace EwidencjaHomeLab.Extensions.SDK;

public interface IExtensionLocalizer
{
    string T(string key, string? language = null);
    string T(string key, string? language, params object?[] args);
}

/// <summary>
/// Tłumaczenia z pakietu: i18n/{kod}.json (płaskie klucz → tekst, jak Assets/Lang hosta).
/// Kolejność: żądany język → język domyślny z manifestu → „!klucz”.
/// </summary>
public sealed class ExtensionLocalizer : IExtensionLocalizer
{
    private static readonly JsonSerializerOptions Options = new()
        { ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    private readonly string _directory;
    private readonly string _default;
    private readonly ConcurrentDictionary<string, Dictionary<string, string>?> _files = new();

    public ExtensionLocalizer(string directory, string defaultLanguage)
    {
        _directory = directory;
        _default = defaultLanguage;
    }

    /// <summary>Język domyślny czytany z localization.default w manifest.json obok DLL-a (brak = „en”).</summary>
    public static ExtensionLocalizer FromDirectory(string directory)
    {
        var language = "en";
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "manifest.json")),
                new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (doc.RootElement.TryGetProperty("localization", out var l) && l.TryGetProperty("default", out var d) &&
                d.GetString() is { } s)
                language = s;
        }
        catch
        {
            // brak lub uszkodzony manifest: domyślnie en
        }

        return new ExtensionLocalizer(directory, language);
    }

    public string T(string key, string? language = null)
    {
        return Load(language)?.GetValueOrDefault(key) ?? Load(_default)?.GetValueOrDefault(key) ?? "!" + key;
    }

    public string T(string key, string? language, params object?[] args)
    {
        var pattern = T(key, language);
        try
        {
            return string.Format(CultureInfo.CurrentCulture, pattern, args);
        }
        catch (FormatException)
        {
            return pattern;
        }
    }

    private Dictionary<string, string>? Load(string? language)
    {
        return string.IsNullOrWhiteSpace(language)
            ? null
            : _files.GetOrAdd(Path.GetFileName(language), code =>
            {
                try
                {
                    return JsonSerializer.Deserialize<Dictionary<string, string>>(
                        File.ReadAllText(Path.Combine(_directory, "i18n", code + ".json")), Options);
                }
                catch
                {
                    return null;
                }
            });
    }
}