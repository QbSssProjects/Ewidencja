/*using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using EwidencjaHomeLab.Extensions.Contracts;

namespace EwidencjaHomeLab.Extensions.SDK.Export;

public enum JsonKeyMode { ColumnId, Header }

/// <summary>
/// JSON z tabeli: tablica obiektów albo (Envelope) obiekt z metadanymi kolumn. Typy są zachowane: liczby jako liczby,
/// wartości logiczne jako true/false, puste jako null, reszta jako tekst. Znaki Unicode zostają czytelne (bez \uXXXX).
/// </summary>
public sealed class JsonExportBuilder
{
    private readonly ExportTable _table;
    private bool _indented = true;
    private bool _envelope;
    private DateTimeOffset? _generatedAt;
    private JsonKeyMode _keys = JsonKeyMode.ColumnId;

    public JsonExportBuilder(ExportTable table) => _table = table;

    public static JsonExportBuilder From(ExportTable table) => new(table);

    public JsonExportBuilder Indented(bool indented = true)
    {
        _indented = indented;
        return this;
    }

    /// <summary>ColumnId (domyślnie): stabilne klucze niezależne od języka. Header: czytelne nagłówki (duplikaty dostają sufiks).</summary>
    public JsonExportBuilder KeyedBy(JsonKeyMode keys)
    {
        _keys = keys;
        return this;
    }

    /// <summary>{ "generatedAt": ..., "columns": [{id, header, type}], "rows": [...] } zamiast samej tablicy wierszy.</summary>
    public JsonExportBuilder Envelope(bool include = true, DateTimeOffset? generatedAt = null)
    {
        _envelope = include;
        _generatedAt = generatedAt;
        return this;
    }

    public ExportFile Build(string fileName)
    {
        using var stream = new MemoryStream();

        using (var w = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = _indented, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            if (_envelope)
            {
                w.WriteStartObject();
                w.WriteString("generatedAt", _generatedAt ?? DateTimeOffset.Now);

                w.WriteStartArray("columns");
                foreach (var c in _table.Columns)
                {
                    w.WriteStartObject();
                    w.WriteString("id", c.Id);
                    w.WriteString("header", c.Header);
                    w.WriteString("type", c.Type.ToString());
                    w.WriteEndObject();
                }

                w.WriteEndArray();

                w.WritePropertyName("rows");
                WriteRows(w);
                w.WriteEndObject();
            }
            else
            {
                WriteRows(w);
            }
        }

        return new ExportFile(ExportFileName.WithExtension(fileName, ".json"), stream.ToArray(), "application/json");
    }

    private void WriteRows(Utf8JsonWriter w)
    {
        var keys = Keys();

        w.WriteStartArray();
        foreach (var row in _table.Rows)
        {
            w.WriteStartObject();
            for (var i = 0; i < row.Length; i++)
            {
                w.WritePropertyName(keys[i]);
                WriteValue(w, _table.Columns[i].Type, row[i]);
            }

            w.WriteEndObject();
        }

        w.WriteEndArray();
    }

    private string[] Keys()
    {
        if (_keys == JsonKeyMode.ColumnId) return _table.Columns.Select(c => c.Id).ToArray();

        var used = new HashSet<string>(StringComparer.Ordinal);
        return _table.Columns.Select(c =>
        {
            var key = c.Header;
            for (var n = 2; !used.Add(key); n++) key = $"{c.Header} ({n})";
            return key;
        }).ToArray();
    }

    private static void WriteValue(Utf8JsonWriter w, DatasetColumnType type, string? value)
    {
        if (value is null)
        {
            w.WriteNullValue();
            return;
        }

        switch (type)
        {
            case DatasetColumnType.Integer when long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var l):
                w.WriteNumberValue(l);
                break;
            case DatasetColumnType.Number when decimal.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var d):
                w.WriteNumberValue(d);
                break;
            case DatasetColumnType.Boolean when bool.TryParse(value, out var b):
                w.WriteBooleanValue(b);
                break;
            default:
                w.WriteStringValue(value);
                break;
        }
    }
}*/