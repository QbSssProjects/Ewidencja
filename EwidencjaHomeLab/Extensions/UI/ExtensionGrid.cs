using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.RegularExpressions;
using Avalonia.Threading;
using EwidencjaHomeLab.Extensions.Contracts;
using EwidencjaHomeLab.Localization;
using EwidencjaHomeLab.Models;

namespace EwidencjaHomeLab.Extensions.UI;

/// <summary>Niezmienny wiersz siatki (migawka urządzenia). Klucze pól są wewnętrzne; rozszerzenia widzą nazwy z DTO.</summary>
public sealed record GridRow(string Id, IReadOnlyDictionary<string, object?> Pola)
{
    public string Tekst(string klucz)
    {
        return Pola.TryGetValue(klucz, out var v) ? Convert.ToString(v, CultureInfo.InvariantCulture) ?? "" : "";
    }

    internal static GridRow FromDevice(Urzadzenie u)
    {
        return new GridRow(u.Id, new ReadOnlyDictionary<string, object?>(
            new Dictionary<string, object?>
            {
                ["id"] = u.Id,
                ["nazwa"] = u.Nazwa,
                ["producent"] = u.Producent,
                ["model"] = u.Model,
                ["numer_seryjny"] = u.NumerSeryjny,
                ["zestaw_id"] = u.ZestawId,
                ["rodzaj_nazwa"] = u.RodzajNazwa
            }));
    }
}

/// <summary>Kolumna siatki: aplikacji (Owner = null) albo rozszerzenia (deklaratywna, bez kodu rozszerzenia).</summary>
public sealed class GridColumn
{
    public required string Id { get; init; }
    public required Func<string> Header { get; init; }
    public required Func<GridRow, string> TextOf { get; init; }
    public double Width { get; init; } = 150;
    public int Position { get; init; }
    public string? Owner { get; init; }
    public CellRenderer Renderer { get; init; } = CellRenderer.Text;
    public int BarcodeHeight { get; init; } = 48;
    public bool ShowText { get; init; }
}

/// <summary>
/// Abstrakcja tabeli ExtensionGrid: kolumny (aplikacji i rozszerzeń), kolejność, szerokości, dozwolone renderery.
/// Interfejs rysuje to, co jest w modelu. Rozszerzenia nie dostają kontrolek, tylko wąskie operacje przez bramę.
/// Model jest bezpieczny wątkowo (migawki), a powiadomienia idą w wątku UI.
/// </summary>
public sealed class ExtensionGrid
{
    private const double MinWidth = 40, MaxWidth = 600;
    private const int MinBarcodeHeight = 16, MaxBarcodeHeight = 120;

    private static readonly Regex IdRegex = new("^[a-z0-9][a-z0-9-]{1,39}$", RegexOptions.Compiled);

    // nazwy z DTO -> klucze pól wiersza (to jedyne źródła, jakie rozszerzenie może wskazać)
    private static readonly IReadOnlyDictionary<string, string> Sources =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Id"] = "id", ["Name"] = "nazwa", ["Manufacturer"] = "producent", ["Model"] = "model",
            ["SerialNumber"] = "numer_seryjny", ["SetId"] = "zestaw_id", ["KindName"] = "rodzaj_nazwa"
        };

    private readonly object _lock = new();
    private IReadOnlyList<GridColumn> _columns = Array.Empty<GridColumn>();
    private volatile IReadOnlyList<GridRow> _rows = Array.Empty<GridRow>();

    internal ExtensionGrid(string id)
    {
        Id = id;
    }

    public string Id { get; }
    public IReadOnlyList<GridColumn> Columns => _columns;
    internal IReadOnlyList<GridRow> Rows => _rows;

    /// <summary>Zmiana kolumn; zgłaszana w wątku UI.</summary>
    public event Action? ColumnsChanged;

    internal void SetRows(IReadOnlyList<GridRow> rows)
    {
        _rows = rows;
    }

    internal void AddAppColumn(string id, string headerKey, double width, int position, Func<GridRow, string> text)
    {
        Change(list => list.Add(new GridColumn
        {
            Id = id, Header = () => Loc.T(headerKey), TextOf = text, Width = width, Position = position
        }));
    }

    /// <returns>Komunikat błędu albo null, gdy kolumna została zarejestrowana.</returns>
    internal string? Register(string ownerId, GridColumnDefinition def, int maxPerOwner)
    {
        if (def is null || def.Source is null || def.Renderer is null) return "Incomplete column definition.";
        if (!IdRegex.IsMatch(def.Id ?? "")) return "Invalid column id.";

        if (string.IsNullOrWhiteSpace(def.Header) || def.Header.Length > 40 || def.Header.Any(char.IsControl))
            return "Invalid header (1-40 characters, no control characters).";

        if (def.Width < MinWidth || def.Width > MaxWidth) return $"Width must be between {MinWidth} and {MaxWidth}.";

        int position;
        switch (def.Position?.ToLowerInvariant())
        {
            case "first": position = 0; break; // kolumny aplikacji mają pozycje od 1000
            case "last": position = 100_000; break;
            default: return "Position must be \"first\" or \"last\".";
        }

        if (!string.Equals(def.Source.Type, "property", StringComparison.OrdinalIgnoreCase)
            || !Sources.TryGetValue(def.Source.Name ?? "", out var key))
            return "Unknown column source.";

        var height = def.Renderer.Height ?? 48;
        switch (def.Renderer.Type)
        {
            case CellRenderer.Barcode:
                if (def.Renderer.Format is not null &&
                    !def.Renderer.Format.Equals("CODE_128", StringComparison.OrdinalIgnoreCase))
                    return "Only CODE_128 is supported.";
                if (height < MinBarcodeHeight || height > MaxBarcodeHeight) return "Invalid barcode height.";
                break;
            case CellRenderer.Text or CellRenderer.Number or CellRenderer.Date or CellRenderer.Boolean:
                break;
            default:
                return "Renderer is not supported yet.";
        }

        string? error = null;
        Change(list =>
        {
            if (list.Any(c => c.Id == def.Id)) error = "Column id already exists.";
            else if (list.Count(c => c.Owner == ownerId) >= maxPerOwner) error = "Column limit reached.";
            else
                list.Add(new GridColumn
                {
                    Id = def.Id, Header = () => def.Header, TextOf = r => r.Tekst(key), Width = def.Width,
                    Position = position,
                    Owner = ownerId, Renderer = def.Renderer.Type, BarcodeHeight = height,
                    ShowText = def.Renderer.ShowText
                });
        });

        return error;
    }

    internal bool Unregister(string ownerId, string columnId)
    {
        var removed = false;
        Change(list => removed = list.RemoveAll(c => c.Id == columnId && c.Owner == ownerId) > 0);
        return removed;
    }

    internal void RemoveOwner(string ownerId)
    {
        Change(list => list.RemoveAll(c => c.Owner == ownerId));
    }

    internal GridSnapshot Snapshot()
    {
        return new GridSnapshot(
            Id,
            Columns.Select(c => new GridColumnInfo(c.Id, c.Header(), c.Width, c.Position, c.Owner)).ToList(),
            Rows.Select(r => new GridRowDto(
                r.Id,
                Sources.ToDictionary(s => s.Key, s => (string?)r.Tekst(s.Value)))).ToList());
    }

    /// <summary>Tekst komórki; błąd obliczenia daje napis zamiast wyjątku w interfejsie.</summary>
    public string CellText(GridColumn column, GridRow row)
    {
        try
        {
            var text = column.TextOf(row) ?? "";
            return text.Length > 500 ? text[..500] : text;
        }
        catch
        {
            return Loc.T("ext_cell_error");
        }
    }

    private void Change(Action<List<GridColumn>> change)
    {
        lock (_lock)
        {
            var copy = _columns.ToList();
            change(copy);
            _columns = copy.OrderBy(c => c.Position)
                .ToList(); // stabilne: równe pozycje zostają w kolejności rejestracji
        }

        Dispatcher.UIThread.Post(() => ColumnsChanged?.Invoke());
    }
}