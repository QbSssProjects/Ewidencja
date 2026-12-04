using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using EwidencjaHomeLab.Extensions.Contracts;
using EwidencjaHomeLab.Localization;

namespace EwidencjaHomeLab.Extensions.Manager;

public sealed record ExtensionLocSource(string Directory, string Version, ExtensionLocalizationManifest? Localization);

/// <summary>Tłumaczenia rozszerzeń: język aplikacji → język domyślny rozszerzenia → „!klucz” (jak Loc).</summary>
public sealed class ExtensionLoc
{
    public static ExtensionLoc Instance { get; } = new();

    private static readonly Regex KeyRegex = new("^@([a-z0-9][a-z0-9._-]{0,80})$", RegexOptions.Compiled);

    private static readonly JsonSerializerOptions Options = new()
        { ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    private readonly ConcurrentDictionary<string, Dictionary<string, string>?> _cache = new();

    /// <summary>Ustawia menedżer: katalog, wersja i sekcja localization rozszerzenia.</summary>
    public Func<string, ExtensionLocSource?>? Source { get; set; }

    public string Resolve(string extId, string text)
    {
        var match = KeyRegex.Match(text ?? "");
        return match.Success ? Translate(extId, match.Groups[1].Value) : text ?? "";
    }

    public string Translate(string extId, string key)
    {
        if (Source?.Invoke(extId) is not { Localization: { } loc } src) return "!" + key;
        return Load(extId, src, loc, Loc.Instance.Kod)?.GetValueOrDefault(key)
               ?? Load(extId, src, loc, loc.Default)?.GetValueOrDefault(key)
               ?? "!" + key;
    }

    public ExtensionFormDefinition Localize(string extId, ExtensionFormDefinition form)
    {
        return form with
        {
            Title = Resolve(extId, form.Title),
            SubmitLabel = form.SubmitLabel is null ? null : Resolve(extId, form.SubmitLabel),
            Fields = form.Fields.Select(f => f with
            {
                Label = Resolve(extId, f.Label),
                Help = f.Help is null ? null : Resolve(extId, f.Help),
                Options = f.Options?.Select(o => o with { Label = Resolve(extId, o.Label) }).ToList()
            }).ToList()
        };
    }

    private Dictionary<string, string>? Load(string extId, ExtensionLocSource src, ExtensionLocalizationManifest loc,
        string language)
    {
        if (!loc.Languages.Contains(language)) return null;
        return _cache.GetOrAdd($"{extId}|{src.Version}|{language}", _ =>
        {
            try
            {
                var path = Path.Combine(src.Directory, "i18n", Path.GetFileName(language) + ".json");
                var info = new FileInfo(path);
                if (!info.Exists || info.Length > 512 * 1024) return null;
                return JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path), Options);
            }
            catch
            {
                return null; // uszkodzony plik nie może wywrócić aplikacji
            }
        });
    }
}