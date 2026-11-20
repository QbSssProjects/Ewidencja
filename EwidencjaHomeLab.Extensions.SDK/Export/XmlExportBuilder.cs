/*using System.Text;
using System.Xml;

namespace EwidencjaHomeLab.Extensions.SDK.Export;

/// <summary>
/// XML z tabeli: &lt;export&gt;&lt;row&gt;&lt;Kolumna&gt;wartość&lt;/Kolumna&gt;...&lt;/row&gt;&lt;/export&gt;. Nazwy elementów pochodzą z Id kolumn
/// (niedozwolone znaki są kodowane wg XML), znaki niedozwolone w XML są usuwane z wartości, puste komórki są pomijane.
/// </summary>
public sealed class XmlExportBuilder
{
    private readonly ExportTable _table;
    private string _root = "export";
    private string _row = "row";
    private bool _indented = true;

    public XmlExportBuilder(ExportTable table) => _table = table;

    public static XmlExportBuilder From(ExportTable table) => new(table);

    public XmlExportBuilder Names(string root, string row)
    {
        _root = root;
        _row = row;
        return this;
    }

    public XmlExportBuilder Indented(bool indented = true)
    {
        _indented = indented;
        return this;
    }

    public ExportFile Build(string fileName)
    {
        using var stream = new MemoryStream();
        var settings = new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = _indented, IndentChars = "  " };

        using (var w = XmlWriter.Create(stream, settings))
        {
            var names = _table.Columns.Select(c => XmlConvert.EncodeLocalName(c.Id)).ToArray();

            w.WriteStartDocument();
            w.WriteStartElement(XmlConvert.EncodeLocalName(_root));

            foreach (var row in _table.Rows)
            {
                w.WriteStartElement(XmlConvert.EncodeLocalName(_row));

                for (var i = 0; i < row.Length; i++)
                {
                    if (row[i] is null) continue;
                    w.WriteElementString(names[i], new string(row[i]!.Where(XmlConvert.IsXmlChar).ToArray()));
                }

                w.WriteEndElement();
            }

            w.WriteEndElement();
            w.WriteEndDocument();
        }

        return new ExportFile(ExportFileName.WithExtension(fileName, ".xml"), stream.ToArray(), "application/xml");
    }
}*/