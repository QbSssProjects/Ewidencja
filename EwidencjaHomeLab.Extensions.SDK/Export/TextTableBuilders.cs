/*using System.Text;
using EwidencjaHomeLab.Extensions.Contracts;

namespace EwidencjaHomeLab.Extensions.SDK.Export;

/// <summary>Tabela Markdown (GitHub): znaki | i nowe linie w komórkach są zabezpieczone, liczby wyrównane do prawej.</summary>
public sealed class MarkdownTableBuilder
{
    private readonly ExportTable _table;
    private string? _title;

    public MarkdownTableBuilder(ExportTable table) => _table = table;

    public static MarkdownTableBuilder From(ExportTable table) => new(table);

    public MarkdownTableBuilder Title(string? title)
    {
        _title = title;
        return this;
    }

    public ExportFile Build(string fileName)
    {
        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(_title)) sb.Append("# ").Append(Escape(_title)).Append("\n\n");

        sb.Append("| ").Append(string.Join(" | ", _table.Columns.Select(c => Escape(c.Header)))).Append(" |\n");
        sb.Append("| ").Append(string.Join(" | ", _table.Columns.Select(c => IsNumeric(c) ? "---:" : "---"))).Append(" |\n");

        foreach (var row in _table.Rows)
            sb.Append("| ").Append(string.Join(" | ", row.Select(v => Escape(v ?? "")))).Append(" |\n");

        return new ExportFile(ExportFileName.WithExtension(fileName, ".md"), ExportFileExtensions.Utf8(sb.ToString(), false), "text/markdown");
    }

    private static bool IsNumeric(ExportColumn c) => c.Type is DatasetColumnType.Integer or DatasetColumnType.Number;

    private static string Escape(string text) =>
        text.Replace("\0", "").Replace("\\", "\\\\").Replace("|", "\\|").Replace("\r\n", "<br>").Replace("\n", "<br>").Replace("\r", "<br>");
}

/// <summary>Tabela tekstowa wyrównana do czcionki o stałej szerokości (plik .txt). Długie komórki są skracane do maxWidth znaków.</summary>
public sealed class TextTableBuilder
{
    private readonly ExportTable _table;
    private int _maxWidth = 60;

    public TextTableBuilder(ExportTable table) => _table = table;

    public static TextTableBuilder From(ExportTable table) => new(table);

    public TextTableBuilder MaxColumnWidth(int maxWidth)
    {
        _maxWidth = Math.Clamp(maxWidth, 8, 200);
        return this;
    }

    public ExportFile Build(string fileName)
    {
        string Cell(string? v)
        {
            var one = (v ?? "").Replace("\0", "").Replace("\r", " ").Replace("\n", " ").Replace("\t", " ");
            return one.Length > _maxWidth ? one[..(_maxWidth - 1)] + "…" : one;
        }

        var headers = _table.Columns.Select(c => Cell(c.Header)).ToArray();
        var rows = _table.Rows.Select(r => r.Select(Cell).ToArray()).ToList();

        var widths = headers.Select((h, i) => Math.Max(h.Length, rows.Count == 0 ? 0 : rows.Max(r => r[i].Length))).ToArray();
        var right = _table.Columns.Select(c => c.Type is DatasetColumnType.Integer or DatasetColumnType.Number).ToArray();

        string Line(IReadOnlyList<string> cells) => string.Join("  ", cells.Select((c, i) => right[i] ? c.PadLeft(widths[i]) : c.PadRight(widths[i]))).TrimEnd();

        var sb = new StringBuilder();
        sb.Append(Line(headers)).Append('\n');
        sb.Append(string.Join("  ", widths.Select(w => new string('-', w)))).Append('\n');
        foreach (var row in rows) sb.Append(Line(row)).Append('\n');

        return new ExportFile(ExportFileName.WithExtension(fileName, ".txt"), ExportFileExtensions.Utf8(sb.ToString(), false), "text/plain");
    }
}*/