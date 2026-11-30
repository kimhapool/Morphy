using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using ExcelDataReader;
using ExcelNumberFormat;

namespace Morphy;

internal sealed partial class Conversion
{
    private const long OfficeInputLimit = 64L * 1024 * 1024;
    private const long ExpandedOfficeLimit = 256L * 1024 * 1024;
    private const long WorkbookCellLimit = 10_000_000;
    private sealed class OfficeTextLimitException(string message) : IOException(message);

    private static string[] ConvertOfficeText(string input, string output, string target, bool allSheets, CancellationToken token)
    {
        using var source = File.OpenRead(input);
        if (source.Length > OfficeInputLimit) throw new OfficeTextLimitException("내장 Office 텍스트 변환은 원본 파일이 64 MiB 이하여야 사용할 수 있습니다.");

        var zipBased = Formats.Extension(input) != "xls" || source.ReadByte() == 'P' && source.ReadByte() == 'K';
        source.Position = 0;
        if (zipBased)
        {
            using var zip = new ZipArchive(source, ZipArchiveMode.Read, leaveOpen: true);
            if (zip.Entries.Count > 4096 || zip.Entries.Sum(entry => entry.Length) > ExpandedOfficeLimit)
                throw new OfficeTextLimitException("Office 문서의 압축 해제 크기가 내장 변환 한도를 초과했습니다.");
            if (target == "txt")
            {
                ExtractDocxText(zip, output, token);
                return [output];
            }
        }

        source.Position = 0;
        return ExportWorkbookSheets(source, output, target, allSheets, token);
    }

    private static string[] ExportWorkbookSheets(Stream source, string output, string target, bool allSheets, CancellationToken token)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        using var book = ExcelReaderFactory.CreateReader(source);
        if (allSheets && book.ResultsCount > 500)
            throw new OfficeTextLimitException("최대 500개 시트까지 내보낼 수 있습니다.");
        var formats = new Dictionary<string, NumberFormat>(StringComparer.Ordinal);
        var results = new List<string>();
        var separator = target == "tsv" ? '\t' : ',';
        long cells = 0;
        do
        {
            token.ThrowIfCancellationRequested();
            cells += (long)book.RowCount * book.FieldCount;
            if (cells > WorkbookCellLimit)
                throw new OfficeTextLimitException("내보낼 시트의 총 셀 수가 내장 변환 한도를 초과했습니다.");
            var path = results.Count == 0 ? output : Path.Combine(Path.GetDirectoryName(output)!, $"sheet-{results.Count + 1:000}.{target}");
            using var stream = File.Create(path);
            // An empty sheet still has a valid UTF-8 BOM and keeps its position in the workbook.
            stream.Write(Encoding.UTF8.GetPreamble());
            using var writer = new StreamWriter(stream, new UTF8Encoding(false));
            while (book.Read())
            {
                token.ThrowIfCancellationRequested();
                WriteRow(writer, Enumerable.Range(0, book.FieldCount).Select(column => FormattedSpreadsheetCell(book, column, formats)), separator);
            }
            results.Add(path);
        } while (allSheets && book.NextResult());
        return results.ToArray();
    }

    internal static string FormattedSpreadsheetCell(IExcelDataReader book, int column, Dictionary<string, NumberFormat> formats)
    {
        var value = book.GetValue(column);
        if (value is null or DBNull) return "";
        if (value is string text) return text;
        var pattern = book.GetNumberFormatString(column);
        if (!string.IsNullOrEmpty(pattern) && !pattern.Equals("General", StringComparison.OrdinalIgnoreCase))
        {
            if (!formats.TryGetValue(pattern, out var format)) formats[pattern] = format = new NumberFormat(pattern);
            if (format.IsValid) return format.Format(value, CultureInfo.InvariantCulture);
        }
        return Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
    }

    private static void ExtractDocxText(ZipArchive zip, string output, CancellationToken token)
    {
        var relationship = ReadXml(zip.GetEntry("_rels/.rels")).Root!.Elements().FirstOrDefault(item =>
            ((string?)item.Attribute("Type"))?.EndsWith("/officeDocument", StringComparison.Ordinal) == true
            && !string.Equals((string?)item.Attribute("TargetMode"), "External", StringComparison.OrdinalIgnoreCase));
        var target = (string?)relationship?.Attribute("Target") ?? throw new IOException("DOCX 본문 위치를 찾지 못했습니다.");
        var path = Uri.UnescapeDataString(target).TrimStart('/');
        var document = ReadXml(zip.GetEntry(path));
        if (document.Root is not { } root || root.Name.LocalName != "document")
            throw new IOException("DOCX 본문을 찾지 못했습니다.");
        var word = root.Name.Namespace;
        var body = root.Element(word + "body") ?? throw new IOException("DOCX 본문을 찾지 못했습니다.");
        using var writer = new StreamWriter(output, false, new UTF8Encoding(true));
        foreach (var paragraph in body.Descendants(word + "p").Where(item => !item.Ancestors(word + "p").Any()))
        {
            token.ThrowIfCancellationRequested();
            foreach (var element in paragraph.Descendants().Where(item => item.Name.Namespace == word && !item.Ancestors(word + "del").Any()))
            {
                switch (element.Name.LocalName)
                {
                    case "t": writer.Write(element.Value); break;
                    case "tab": writer.Write('\t'); break;
                    case "br" or "cr": writer.WriteLine(); break;
                    case "noBreakHyphen": writer.Write('\u2011'); break;
                }
            }
            writer.WriteLine();
        }
    }

    private static XDocument ReadXml(ZipArchiveEntry? entry)
    {
        if (entry is null) throw new IOException("Office 문서에서 필요한 내장 파일을 찾지 못했습니다.");
        if (entry.Length > OfficeInputLimit) throw new OfficeTextLimitException("DOCX 본문이 내장 텍스트 변환 한도를 초과했습니다.");
        using var stream = entry.Open();
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = OfficeInputLimit
        });
        return XDocument.Load(reader, LoadOptions.PreserveWhitespace);
    }
}
