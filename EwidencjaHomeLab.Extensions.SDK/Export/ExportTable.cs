/*using System.Globalization;
using EwidencjaHomeLab.Extensions.Contracts;

namespace EwidencjaHomeLab.Extensions.SDK.Export;

/// <summary>Kolumna tabeli eksportu. Id jest stabilne (nazwy kluczy w JSON/XML), Header to napis dla człowieka.</summary>
public sealed record ExportColumn(string Id, string Header, DatasetColumnType Type = DatasetColumnType.Text);

/// <summary>Wiersz tabeli eksportu (tylko do odczytu), dostępny w <see cref="ExportTable.Where"/>.</summary>
public sealed class ExportRow
{
    private readonly ExportTable _table;
    private readonly string?[] _cells;

    internal ExportRow(ExportTable table, string?[] cells)
    {
        _table = table;
        _cells = cells;
    }

    public string? this[string columnId] => _cells[_table.IndexOf(columnId)];

    public IReadOnlyList<string?> Cells => _cells;
}

/// <summary>
/// Wspólny model dla wszystkich builderów (CSV, JSON, XML, Markdown, tekst): kolumny z typami + wiersze w postaci kanonicznej
/// (liczby "12.5", logiczne "true"/"false", daty "yyyy-MM-dd", niezależnie od kultury). Formatowanie na wyjściu robi builder.
/// Operacje (<see cref="Select"/>, <see cref="Where"/>, <see cref="OrderBy"/>...) zwracają NOWĄ tabelę.
/// </summary>
public sealed class ExportTable
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private readonly Dictionary<string, int> _index = new(StringComparer.Ordinal);

    public ExportTable(IReadOnlyList<ExportColumn> columns, IEnumerable<string?[]> rows)
    {
        Columns = columns.ToList();

        for (var i = 0; i < Columns.Count; i++)
            if (!_index.TryAdd(Columns[i].Id, i))
                throw new ArgumentException($"Duplicate column id: {Columns[i].Id}.", nameof(columns));

        Rows = rows
            .Select(r => r.Length == Columns.Count ? r : throw new ArgumentException("Row length does not match the number of columns.", nameof(rows)))
            .ToList();
    }

    public IReadOnlyList<ExportColumn> Columns { get; }
    public IReadOnlyList<string?[]> Rows { get; }

    public int IndexOf(string columnId) =>
        _index.TryGetValue(columnId, out var i) ? i : throw new ArgumentException($"Unknown column: {columnId}.", nameof(columnId));

    public static TableBuilder Builder() => new();

    /// <summary>Tabela z dowolnych obiektów: <c>ExportTable.From(devices, m => m.Column("Id", "ID", d => d.Id)...)</c>. Typ kolumny wynika z typu wartości.</summary>
    public static ExportTable From<T>(IEnumerable<T> items, Action<TableMapping<T>> map)
    {
        var mapping = new TableMapping<T>();
        map(mapping);

        var rows = items.Select(item => mapping.Selectors.Select(s => Format(s(item))).ToArray());
        return new ExportTable(mapping.Columns, rows);
    }

    /// <summary>Podzbiór i kolejność kolumn.</summary>
    public ExportTable Select(params string[] columnIds)
    {
        var indexes = columnIds.Select(IndexOf).ToArray();
        return new ExportTable(
            indexes.Select(i => Columns[i]).ToList(),
            Rows.Select(r => indexes.Select(i => r[i]).ToArray()));
    }

    public ExportTable Rename(string columnId, string header)
    {
        var index = IndexOf(columnId);
        return new ExportTable(
            Columns.Select((c, i) => i == index ? c with { Header = header } : c).ToList(), Rows);
    }

    public ExportTable Where(Func<ExportRow, bool> predicate) =>
        new(Columns, Rows.Where(r => predicate(new ExportRow(this, r))));

    /// <summary>Sortowanie zależne od typu kolumny (liczby liczbowo, reszta bez rozróżniania wielkości liter); puste wartości na początku. Stabilne.</summary>
    public ExportTable OrderBy(string columnId, bool descending = false)
    {
        var index = IndexOf(columnId);
        var comparer = new CellComparer(Columns[index].Type is DatasetColumnType.Integer or DatasetColumnType.Number);

        return new ExportTable(Columns, descending
            ? Rows.OrderByDescending(r => r[index], comparer)
            : Rows.OrderBy(r => r[index], comparer));
    }

    /// <summary>Wartość do postaci kanonicznej (niezależnej od kultury).</summary>
    public static string? Format(object? value) => value switch
    {
        null => null,
        string s => s,
        bool b => b ? "true" : "false",
        DateOnly d => d.ToString("yyyy-MM-dd", Inv),
        DateTime dt => dt.ToString("yyyy-MM-dd HH:mm:ss", Inv),
        DateTimeOffset o => o.ToString("yyyy-MM-dd HH:mm:ss zzz", Inv),
        double x => x.ToString("R", Inv),
        float x => x.ToString("R", Inv),
        IFormattable f => f.ToString(null, Inv),
        _ => Convert.ToString(value, Inv)
    };

    internal static DatasetColumnType TypeOf(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;

        if (type == typeof(bool)) return DatasetColumnType.Boolean;
        if (type == typeof(DateOnly)) return DatasetColumnType.Date;
        if (type == typeof(DateTime) || type == typeof(DateTimeOffset)) return DatasetColumnType.DateTime;
        if (type == typeof(decimal) || type == typeof(double) || type == typeof(float)) return DatasetColumnType.Number;

        return type == typeof(int) || type == typeof(long) || type == typeof(short) || type == typeof(byte)
               || type == typeof(uint) || type == typeof(ulong) || type == typeof(ushort)
            ? DatasetColumnType.Integer
            : DatasetColumnType.Text;
    }

    private sealed class CellComparer : IComparer<string?>
    {
        private readonly bool _numeric;

        public CellComparer(bool numeric) => _numeric = numeric;

        public int Compare(string? a, string? b)
        {
            if (a is null || b is null) return (a is null ? 0 : 1) - (b is null ? 0 : 1);

            if (_numeric)
            {
                var okA = decimal.TryParse(a, NumberStyles.Float, Inv, out var x);
                var okB = decimal.TryParse(b, NumberStyles.Float, Inv, out var y);
                if (okA && okB) return x.CompareTo(y);
                if (okA != okB) return okA ? 1 : -1; // wartości niepoprawne jako najmniejsze
            }

            return string.Compare(a, b, StringComparison.OrdinalIgnoreCase);
        }
    }
}

/// <summary>Mapowanie obiektów na kolumny dla <see cref="ExportTable.From{T}"/>.</summary>
public sealed class TableMapping<T>
{
    internal List<ExportColumn> Columns { get; } = new();
    internal List<Func<T, object?>> Selectors { get; } = new();

    public TableMapping<T> Column<TValue>(string id, string header, Func<T, TValue> selector, DatasetColumnType? type = null)
    {
        Columns.Add(new ExportColumn(id, header, type ?? ExportTable.TypeOf(typeof(TValue))));
        Selectors.Add(x => selector(x));
        return this;
    }
}

/// <summary>Ręczne składanie tabeli: <c>ExportTable.Builder().Column("Id").Column("Ilość", type: Integer).Row("A", 5).Build()</c>.</summary>
public sealed class TableBuilder
{
    private readonly List<ExportColumn> _columns = new();
    private readonly List<string?[]> _rows = new();

    public TableBuilder Column(string id, string? header = null, DatasetColumnType type = DatasetColumnType.Text)
    {
        _columns.Add(new ExportColumn(id, header ?? id, type));
        return this;
    }

    /// <summary>Liczba wartości musi być równa liczbie kolumn. Wartości są zamieniane na postać kanoniczną.</summary>
    public TableBuilder Row(params object?[] values)
    {
        if (values.Length != _columns.Count)
            throw new ArgumentException($"Expected {_columns.Count} values but got {values.Length}.", nameof(values));

        _rows.Add(values.Select(ExportTable.Format).ToArray());
        return this;
    }

    public ExportTable Build() => new(_columns, _rows);
}*/