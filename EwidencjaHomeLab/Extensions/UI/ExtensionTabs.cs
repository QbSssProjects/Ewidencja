using System.Text.RegularExpressions;
using EwidencjaHomeLab.Extensions.Contracts;

namespace EwidencjaHomeLab.Extensions.UI;

/// <summary>Zakładka zarejestrowana przez rozszerzenie (host trzyma definicję, rozszerzenie nie ma dostępu do kontrolek).</summary>
public sealed record ExtensionTabRegistration(
    string OwnerId,
    string OwnerName,
    ExtensionTabDefinition Definition,
    string Table,
    IReadOnlyList<ExtensionActionDefinition> Actions,
    IReadOnlyList<QueryOrder>? OrderBy = null,
    IReadOnlyList<ExtensionTabColumn>? Columns = null);

/// <summary>
/// Rejestr zakładek rozszerzeń. Host waliduje definicję (tylko zakładki zadeklarowane w manifeście, tylko widok
/// „data-table” na własnej tabeli rozszerzenia, limity) i sam buduje kontrolki. Wyłączenie, awaria albo odinstalowanie
/// rozszerzenia usuwa jego zakładki bez wpływu na resztę okna.
/// </summary>
public sealed partial class ExtensionTabRegistry
{
    public const int MaxTabsPerExtension = 10;

    public static readonly IReadOnlyDictionary<string, string> Icons = new Dictionary<string, string>
    {
        ["puzzle"] = "✦", ["barcode"] = "▥", ["printer"] = "⎙", ["table"] = "▦", ["chart"] = "◔", ["list"] = "☰",
        ["tag"] = "◈"
    };

    private readonly object _lock = new();
    private readonly List<ExtensionTabRegistration> _tabs = new();

    /// <summary>Lista zakładek się zmieniła (może być zgłoszone z dowolnego wątku).</summary>
    public event Action? Changed;

    public IReadOnlyList<ExtensionTabRegistration> Snapshot()
    {
        lock (_lock)
        {
            return _tabs.OrderBy(t => t.Definition.Order).ThenBy(t => t.Definition.Id, StringComparer.Ordinal).ToList();
        }
    }

    [GeneratedRegex("^[a-z0-9][a-z0-9._-]{1,63}$")]
    private static partial Regex IdRegex();

    /// <summary>table:&lt;nazwa&gt; z opcjonalnym sortowaniem: table:&lt;nazwa&gt;;sort=[-]kolumna.</summary>
    [GeneratedRegex("^table:([a-z_][a-z0-9_]{0,62})(?:;sort=(-?)([a-z_][a-z0-9_]{0,62}))?$")]
    private static partial Regex SourceRegex();

    /// <summary>Waliduje i rejestruje zakładkę. Zwraca opis błędu albo null.</summary>
    public string? Register(string ownerId, string ownerName, ExtensionManifest manifest, ExtensionTabDefinition? tab)
    {
        if (tab is null) return "Missing tab definition.";
        if (!IdRegex().IsMatch(tab.Id ?? "")) return "Invalid tab id.";

        var declared = manifest.Ui?.Tabs?.FirstOrDefault(t => t.Id == tab.Id);
        if (declared is null) return "The tab is not declared in the manifest (ui.tabs).";
        if (tab.ViewType != "data-table") return "Unsupported view type. Supported: data-table.";

        var src = SourceRegex().Match(tab.DataSourceId ?? "");
        if (!src.Success)
            return "Invalid data source. Expected table:<name>[;sort=[-]column] from the extension's own schema.";
        if (manifest.Database is null) return "Data-table tabs require an extension database schema.";

        var title = (tab.Title ?? "").Trim();
        if (title.Length is 0 or > 40) return "Title must have 1–40 characters.";

        var normalized = tab with
        {
            Title = title,
            Icon = Icons.ContainsKey(tab.Icon ?? "") ? tab.Icon! : "puzzle",
            Order = Math.Clamp(tab.Order, 0, 1000)
        };

        var actions = manifest.Ui?.Actions?.Where(a => a.TabId == tab.Id).ToList() ??
                      new List<ExtensionActionDefinition>();
        var order = src.Groups[3].Success
            ? new[] { new QueryOrder(src.Groups[3].Value, src.Groups[2].Value == "-") }
            : null;

        lock (_lock)
        {
            _tabs.RemoveAll(t => t.OwnerId == ownerId && t.Definition.Id == tab.Id);
            if (_tabs.Count(t => t.OwnerId == ownerId) >= MaxTabsPerExtension)
                return $"Limit of {MaxTabsPerExtension} tabs per extension.";
            _tabs.Add(new ExtensionTabRegistration(ownerId, ownerName, normalized, src.Groups[1].Value, actions, order,
                manifest.Ui?.Tabs?.FirstOrDefault(t => t.Id == tab.Id)?.Columns));
        }

        Changed?.Invoke();
        return null;
    }

    public bool Unregister(string ownerId, string tabId)
    {
        int removed;
        lock (_lock)
        {
            removed = _tabs.RemoveAll(t => t.OwnerId == ownerId && t.Definition.Id == tabId);
        }

        if (removed > 0) Changed?.Invoke();
        return removed > 0;
    }

    public void RemoveOwner(string ownerId)
    {
        int removed;
        lock (_lock)
        {
            removed = _tabs.RemoveAll(t => t.OwnerId == ownerId);
        }

        if (removed > 0) Changed?.Invoke();
    }
}