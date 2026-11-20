/*using System.Globalization;
using System.Text;
using EwidencjaHomeLab.Extensions.Contracts;

namespace EwidencjaHomeLab.Extensions.SDK.Export;

/// <summary>Zestaw ustawień CSV. Gotowe: <see cref="Rfc4180"/>, <see cref="ExcelPolish"/>, <see cref="Tsv"/>.</summary>
public sealed record CsvDialect(char Delimiter, CultureInfo Culture, bool Bom, string NewLine)
{
    /// <summary>Przecinek, kropka dziesiętna, CRLF, UTF-8 bez BOM: do wymiany między systemami.</summary>
    public static CsvDialect Rfc4180 { get; } = new(',', CultureInfo.InvariantCulture, false, "\r\n");

    /// <summary>Średnik, przecinek dziesiętny, UTF-8 z BOM: Excel z polskimi ustawieniami otwiera plik poprawnie jednym kliknięciem.</summary>
    public static CsvDialect ExcelPolish { get; } = new(';', PolishCulture(), true, "\r\n");

    /// <summary>Tabulator (plik .tsv), kropka dziesiętna.</summary>
    public static CsvDialect Tsv { get; } = new('\t', CultureInfo.InvariantCulture, false, "\r\n");

    // zbudowane z kultury niezmiennej, żeby działało także przy InvariantGlobalization
    private static CultureInfo PolishCulture()
    {
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.NumberFormat.NumberDecimalSeparator = ",";
        culture.NumberFormat.NumberGroupSeparator = " ";
        return culture;
    }
}

/// <summary>
/// CSV odporny na typowe pułapki:
/// • wstrzykiwanie formuł (komórka tekstowa zaczynająca się od = + - @ tabulatora lub CR dostaje apostrof, więc Excel nie wykona jej jak formuły;
///   wartości LICZBOWE, np. -5, są zapisywane jako liczby, bez apostrofu),
/// • poprawne cytowanie (separator, cudzysłów, nowe linie, spacje na brzegach), cudzysłów podwajany,
/// • liczby zapisywane zgodnie z kulturą dialektu (przecinek dziesiętny dla Excela PL), niezależnie od postaci kanonicznej w tabeli,
/// • usuwanie znaków NUL.
/// </summary>
public sealed class CsvBuilder
{
    private readonly ExportTable _table;
    private CsvDialect _dialect = CsvDialect.Rfc4180;
    private bool _header = true;
    private bool _formulaProtection = true;
    private bool _quoteAll;

    public CsvBuilder(ExportTable table) => _table = table;

    public static CsvBuilder From(ExportTable table) => new(table);

    public CsvBuilder Dialect(CsvDialect dialect)
    {
        _dialect = dialect;
        return this;
    }

    public CsvBuilder Delimiter(char delimiter)
    {
        _dialect = _dialect with { Delimiter = delimiter };
        return this;
    }

    public CsvBuilder Culture(CultureInfo culture)
    {
        _dialect = _dialect with { Culture = culture };
        return this;
    }

    public CsvBuilder Bom(bool bom = true)
    {
        _dialect = _dialect with { Bom = bom };
        return this;
    }

    public CsvBuilder NewLine(string newLine)
    {
        _dialect = _dialect with { NewLine = newLine };
        return this;
    }

    public CsvBuilder IncludeHeader(bool include = true)
    {
        _header = include;
        return this;
    }

    /// <summary>Domyślnie włączone. Wyłączaj tylko, gdy plik czyta program, a nie Excel, i apostrof byłby przeszkodą.</summary>
    public CsvBuilder FormulaProtection(bool enabled = true)
    {
        _formulaProtection = enabled;
        return this;
    }

    public CsvBuilder QuoteAll(bool quoteAll = true)
    {
        _quoteAll = quoteAll;
        return this;
    }

    public string BuildString()
    {
        var sb = new StringBuilder();
        var delimiter = _dialect.Delimiter.ToString();

        if (_header)
            sb.Append(string.Join(delimiter, _table.Columns.Select(c => Field(c.Header, DatasetColumnType.Text)))).Append(_dialect.NewLine);

        foreach (var row in _table.Rows)
        {
            for (var i = 0; i < row.Length; i++)
            {
                if (i > 0) sb.Append(_dialect.Delimiter);
                sb.Append(Field(row[i], _table.Columns[i].Type));
            }

            sb.Append(_dialect.NewLine);
        }

        return sb.ToString();
    }

    /// <summary>Gotowy plik. Brak rozszerzenia w nazwie = .csv (.tsv dla tabulatora).</summary>
    public ExportFile Build(string fileName) => new(
        ExportFileName.WithExtension(fileName, _dialect.Delimiter == '\t' ? ".tsv" : ".csv"),
        ExportFileExtensions.Utf8(BuildString(), _dialect.Bom),
        _dialect.Delimiter == '\t' ? "text/tab-separated-values" : "text/csv");

    private string Field(string? value, DatasetColumnType type)
    {
        if (value is null) return "";

        var text = value.Replace("\0", "");

        // liczby: zapis wg kultury dialektu, bez ochrony przed formułą (minus jest tu częścią liczby)
        if (type == DatasetColumnType.Integer && long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var l))
            return Quote(l.ToString(_dialect.Culture), false);

        if (type == DatasetColumnType.Number && decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
            return Quote(d.ToString(_dialect.Culture), false);

        if (_formulaProtection && text.Length > 0 && text[0] is '=' or '+' or '-' or '@' or '\t' or '\r' or '\n')
            text = "'" + text;

        return Quote(text, true);
    }

    private string Quote(string text, bool allowQuoteAll)
    {
        var must = (allowQuoteAll && _quoteAll)
                   || text.Contains(_dialect.Delimiter) || text.Contains('"') || text.Contains('\r') || text.Contains('\n')
                   || (text.Length > 0 && (text[0] == ' ' || text[^1] == ' '));

        return must ? "\"" + text.Replace("\"", "\"\"") + "\"" : text;
    }
}*/