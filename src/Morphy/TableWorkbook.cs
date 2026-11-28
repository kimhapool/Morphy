using System.Globalization;
using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Xml;
using Microsoft.VisualBasic.FileIO;

namespace Morphy;

internal static partial class TableWorkbook
{
    private const string Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string DocumentRelationships = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private const string PackageRelationships = "http://schemas.openxmlformats.org/package/2006/relationships";
    private const string ContentTypes = "http://schemas.openxmlformats.org/package/2006/content-types";

    public static void Write(string output, IReadOnlyList<string> tables, CancellationToken token)
    {
        using var archive = ZipFile.Open(output, ZipArchiveMode.Create);
        using (var xml = Entry(archive, "[Content_Types].xml"))
        {
            xml.WriteStartElement("Types", ContentTypes);
            Element(xml, ContentTypes, "Default", ("Extension", "rels"), ("ContentType", "application/vnd.openxmlformats-package.relationships+xml"));
            Element(xml, ContentTypes, "Default", ("Extension", "xml"), ("ContentType", "application/xml"));
            const string type = "application/vnd.openxmlformats-officedocument.spreadsheetml.";
            Element(xml, ContentTypes, "Override", ("PartName", "/xl/workbook.xml"), ("ContentType", type + "sheet.main+xml"));
            for (var index = 1; index <= tables.Count; index++)
                Element(xml, ContentTypes, "Override", ("PartName", $"/xl/worksheets/sheet{index}.xml"), ("ContentType", type + "worksheet+xml"));
        }
        using (var xml = Entry(archive, "_rels/.rels"))
        {
            xml.WriteStartElement("Relationships", PackageRelationships);
            Relationship(xml, 1, "officeDocument", "xl/workbook.xml");
        }
        using (var xml = Entry(archive, "xl/_rels/workbook.xml.rels"))
        {
            xml.WriteStartElement("Relationships", PackageRelationships);
            for (var index = 1; index <= tables.Count; index++)
                Relationship(xml, index, "worksheet", $"worksheets/sheet{index}.xml");
        }
        using (var xml = Entry(archive, "xl/workbook.xml"))
        {
            xml.WriteStartElement("workbook", Main);
            xml.WriteAttributeString("xmlns", "r", null, DocumentRelationships);
            xml.WriteStartElement("sheets", Main);
            for (var index = 1; index <= tables.Count; index++)
            {
                xml.WriteStartElement("sheet", Main);
                xml.WriteAttributeString("name", $"표 {index}");
                xml.WriteAttributeString("sheetId", index.ToString(CultureInfo.InvariantCulture));
                xml.WriteAttributeString("r", "id", DocumentRelationships, $"rId{index}");
                xml.WriteEndElement();
            }
        }
        for (var index = 0; index < tables.Count; index++)
            WriteSheet(archive, index + 1, tables[index], token);
    }

    private static void WriteSheet(ZipArchive archive, int index, string csv, CancellationToken token)
    {
        using var parser = new TextFieldParser(csv) { HasFieldsEnclosedInQuotes = true, TrimWhiteSpace = false };
        parser.SetDelimiters(",");
        using var xml = Entry(archive, $"xl/worksheets/sheet{index}.xml");
        xml.WriteStartElement("worksheet", Main);
        xml.WriteStartElement("sheetData", Main);
        for (var row = 1; !parser.EndOfData; row++)
        {
            token.ThrowIfCancellationRequested();
            var cells = parser.ReadFields() ?? [];
            if (row > 1048576 || cells.Length > 16384) throw new IOException("표의 크기가 엑셀의 한도를 초과합니다.");
            xml.WriteStartElement("row", Main);
            xml.WriteAttributeString("r", row.ToString(CultureInfo.InvariantCulture));
            for (var column = 0; column < cells.Length; column++)
                WriteCell(xml, Address(column + 1) + row, cells[column]);
            xml.WriteEndElement();
        }
    }

    private static void WriteCell(XmlWriter xml, string address, string value)
    {
        if (value.Length > 32767) throw new IOException("셀의 길이가 엑셀의 한도(32,767자)를 초과합니다.");
        xml.WriteStartElement("c", Main);
        xml.WriteAttributeString("r", address);
        if (value.Length <= 17 && NumericCell().IsMatch(value) && value.Count(char.IsAsciiDigit) <= 15)
            xml.WriteElementString("v", Main, value);
        else
        {
            xml.WriteAttributeString("t", "inlineStr");
            xml.WriteStartElement("is", Main);
            xml.WriteStartElement("t", Main);
            xml.WriteAttributeString("xml", "space", "http://www.w3.org/XML/1998/namespace", "preserve");
            xml.WriteString(new string(value.Where(character => XmlConvert.IsXmlChar(character) || char.IsSurrogate(character)).ToArray()));
            xml.WriteEndElement();
            xml.WriteEndElement();
        }
        xml.WriteEndElement();
    }

    [GeneratedRegex(@"^-?(?:0|[1-9][0-9]*)(?:\.[0-9]+)?\z", RegexOptions.CultureInvariant)]
    private static partial Regex NumericCell();

    private static string Address(int column)
    {
        var name = "";
        while (column > 0)
        {
            column--;
            name = (char)('A' + column % 26) + name;
            column /= 26;
        }
        return name;
    }

    private static XmlWriter Entry(ZipArchive archive, string name) =>
        XmlWriter.Create(archive.CreateEntry(name).Open(), new XmlWriterSettings { CloseOutput = true });

    private static void Relationship(XmlWriter xml, int id, string type, string target) =>
        Element(xml, PackageRelationships, "Relationship", ("Id", $"rId{id}"), ("Type", DocumentRelationships + "/" + type), ("Target", target));

    private static void Element(XmlWriter xml, string ns, string name, params (string Key, string Value)[] attributes)
    {
        xml.WriteStartElement(name, ns);
        foreach (var (key, value) in attributes) xml.WriteAttributeString(key, value);
        xml.WriteEndElement();
    }
}
