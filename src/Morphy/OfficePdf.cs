using System.Globalization;
using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;
using ExcelDataReader;
using ExcelNumberFormat;
using PdfSharp.Drawing;

namespace Morphy;

internal static class OfficePdf
{
    public static bool Supports(string path) => Formats.Extension(path) is "docx" or "xlsx" or "pptx";

    public static void Write(string input, string output, CancellationToken token)
    {
        using var source = File.OpenRead(input);
        if (source.Length > 64L * 1024 * 1024) throw Unsupported("64 MiB를 넘는 문서");
        using var package = new ZipArchive(source, ZipArchiveMode.Read, leaveOpen: true);
        if (package.Entries.Count > 4096 || package.Entries.Sum(entry => entry.Length) > 256L * 1024 * 1024)
            throw Unsupported("압축 해제 크기가 큰 문서");
        using var canvas = new OfficePdfCanvas(token);
        switch (Formats.Extension(input))
        {
            case "docx": Word(package, canvas, token); break;
            case "xlsx": Excel(package, input, canvas, token); break;
            case "pptx": PowerPoint(package, canvas, token); break;
            default: throw Unsupported("이 파일 형식");
        }
        canvas.Save(output);
    }

    private static void Word(ZipArchive package, OfficePdfCanvas canvas, CancellationToken token)
    {
        var document = ReadPart(package, "word/document.xml");
        var word = document.Name.Namespace;
        var body = document.Element(word + "body") ?? throw new InvalidDataException("DOCX 본문을 읽을 수 없습니다.");
        if (body.Elements().Any(element => element.Name.Namespace != word ||
                element.Name.LocalName is not ("p" or "tbl" or "sectPr")) ||
            body.Descendants().Any(element => element.Name.LocalName is "drawing" or "pict" or "object" or "numPr"
                or "footnoteReference" or "endnoteReference" or "fldChar" or "fldSimple" or "instrText"
                or "ins" or "del" or "moveFrom" or "moveTo" or "vMerge" or "gridSpan" or "altChunk"
                or "oMath" or "oMathPara" or "headerReference" or "footerReference" or "bidi" or "vanish" or "webHidden") ||
            body.Descendants(word + "br").Any(element => (string?)element.Attribute(word + "type") is "page" or "column") ||
            body.Descendants(word + "sectPr").Any(element => element.Parent != body) ||
            body.Descendants(word + "cols").Any(element => ((int?)element.Attribute(word + "num") ?? 1) > 1) ||
            package.Entries.Any(entry => entry.FullName.Equals("word/numbering.xml", StringComparison.OrdinalIgnoreCase)) &&
                body.Descendants(word + "pStyle").Any(style => ((string?)style.Attribute(word + "val"))?.Contains("List", StringComparison.OrdinalIgnoreCase) == true))
            throw Unsupported("Word의 그림·번호 목록·각주·수식·병합 표·머리말 또는 복합 구역");

        var section = body.Element(word + "sectPr");
        var size = section?.Element(word + "pgSz");
        var margins = section?.Element(word + "pgMar");
        var width = Twips(size, word + "w", 595.28);
        var height = Twips(size, word + "h", 841.89);
        var left = Twips(margins, word + "left", 54);
        var top = Twips(margins, word + "top", 54);
        var right = Twips(margins, word + "right", 54);
        var bottom = Twips(margins, word + "bottom", 54);
        NewPage();
        foreach (var block in body.Elements())
        {
            token.ThrowIfCancellationRequested();
            if (block.Name == word + "p")
            {
                var properties = block.Element(word + "pPr");
                if (properties?.Element(word + "pageBreakBefore") is { } pageBreak && IsOn(pageBreak, word)) NewPage();
                var style = (string?)properties?.Element(word + "pStyle")?.Attribute(word + "val") ?? "";
                var title = style.Equals("Title", StringComparison.OrdinalIgnoreCase);
                var heading = style.StartsWith("Heading", StringComparison.OrdinalIgnoreCase);
                var defaultSize = title ? 24 : heading ? 16 : 11;
                var alignment = (string?)properties?.Element(word + "jc")?.Attribute(word + "val");
                var spans = block.Descendants(word + "r").Select(run =>
                {
                    var format = run.Element(word + "rPr");
                    return new OfficePdfCanvas.Text(WordText(run, word),
                        ((double?)format?.Element(word + "sz")?.Attribute(word + "val") ?? defaultSize * 2) / 2,
                        title || heading || IsOn(format?.Element(word + "b"), word), IsOn(format?.Element(word + "i"), word),
                        Color((string?)format?.Element(word + "color")?.Attribute(word + "val")));
                });
                canvas.Paragraph(spans, alignment, defaultSize, heading || title ? 8 : 4);
            }
            else if (block.Name == word + "tbl")
            {
                if (block.Descendants(word + "tbl").Any()) throw Unsupported("중첩 표");
                var rows = block.Elements(word + "tr").ToArray();
                var cellCount = rows.FirstOrDefault()?.Elements(word + "tc").Count() ?? 0;
                if (cellCount is < 1 or > 12 || rows.Length > 1000) throw Unsupported("너비 또는 행 수 제한을 넘는 Word 표");
                var grid = block.Element(word + "tblGrid")?.Elements(word + "gridCol")
                    .Select(cell => Twips(cell, word + "w", 1)).ToArray();
                var columns = Columns(grid?.Length == cellCount ? grid : Enumerable.Repeat(1.0, cellCount).ToArray(), canvas.ContentWidth);
                foreach (var row in rows)
                {
                    token.ThrowIfCancellationRequested();
                    var cells = row.Elements(word + "tc").ToArray();
                    if (cells.Length != cellCount) throw Unsupported("행마다 열 수가 다른 Word 표");
                    canvas.Row(cells.Select(cell => string.Join('\n', cell.Elements(word + "p").Select(p => WordText(p, word)))).ToArray(), columns);
                }
                canvas.Y += 6;
            }
        }

        void NewPage() => canvas.NewPage(width, height, left, top, right, bottom);
    }

    private static string WordText(XElement source, XNamespace word) => string.Concat(
        source.Descendants().Where(element => element.Name.Namespace == word).Select(element => element.Name.LocalName switch
        {
            "t" => element.Value,
            "tab" => "\t",
            "br" or "cr" => "\n",
            "noBreakHyphen" => "\u2011",
            _ => ""
        }));

    private static void Excel(ZipArchive package, string input, OfficePdfCanvas canvas, CancellationToken token)
    {
        var workbook = ReadPart(package, "xl/workbook.xml");
        var ns = workbook.Name.Namespace;
        if (workbook.Descendants(ns + "sheet").Any(sheet => (string?)sheet.Attribute("state") is "hidden" or "veryHidden") ||
            workbook.Descendants(ns + "definedName").Any(name => ((string?)name.Attribute("name")) is "_xlnm.Print_Area" or "_xlnm.Print_Titles") ||
            package.Entries.Any(entry => entry.FullName.StartsWith("xl/externalLinks/", StringComparison.OrdinalIgnoreCase) ||
                entry.FullName.StartsWith("xl/drawings/", StringComparison.OrdinalIgnoreCase) ||
                entry.FullName.StartsWith("xl/pivotTables/", StringComparison.OrdinalIgnoreCase)))
            throw Unsupported("숨긴 시트·인쇄 영역·그래프·피벗 또는 외부 연결이 있는 Excel 문서");
        foreach (var part in package.Entries.Where(entry => entry.FullName.StartsWith("xl/worksheets/", StringComparison.Ordinal) &&
            entry.FullName.EndsWith(".xml", StringComparison.Ordinal)))
        {
            token.ThrowIfCancellationRequested();
            var sheet = ReadPart(package, part.FullName);
            if (sheet.Descendants().Any(element => element.Name.LocalName is "mergeCell" or "conditionalFormatting" or "autoFilter" or
                "rowBreaks" or "colBreaks" or "oddHeader" or "oddFooter") ||
                sheet.Descendants().Any(element => element.Name.LocalName is "row" or "col" &&
                    (string?)element.Attribute("hidden") is "1" or "true") ||
                sheet.Descendants(ns + "c").Any(cell => cell.Element(ns + "f") is not null && string.IsNullOrEmpty(cell.Element(ns + "v")?.Value)))
                throw Unsupported("병합 셀·숨긴 행과 열·인쇄 설정 또는 계산 결과가 없는 수식");
        }

        using var source = File.OpenRead(input);
        using var reader = ExcelReaderFactory.CreateReader(source);
        if (reader.ResultsCount > 30) throw Unsupported("시트 30개 초과");
        var formats = new Dictionary<string, NumberFormat>(StringComparer.Ordinal);
        do
        {
            token.ThrowIfCancellationRequested();
            if (reader.FieldCount > 12 || reader.RowCount > 5000) throw Unsupported("시트당 12열·5,000행 초과");
            canvas.NewPage(841.89, 595.28, 38, 44, 38, 42);
            canvas.Paragraph([new OfficePdfCanvas.Text(reader.Name, 17, Bold: true)], size: 17, spaceAfter: 12);
            var weights = Enumerable.Range(0, reader.FieldCount).Select(column => Math.Clamp(reader.GetColumnWidth(column), 6, 40)).ToArray();
            if (weights.Length == 0) continue;
            var columns = Columns(weights, canvas.ContentWidth);
            while (reader.Read())
            {
                token.ThrowIfCancellationRequested();
                canvas.Row(Enumerable.Range(0, reader.FieldCount).Select(column => Conversion.FormattedSpreadsheetCell(reader, column, formats)).ToArray(), columns);
            }
        } while (reader.NextResult());
    }

    private static void PowerPoint(ZipArchive package, OfficePdfCanvas canvas, CancellationToken token)
    {
        var presentation = ReadPart(package, "ppt/presentation.xml");
        var p = presentation.Name.Namespace;
        var dims = presentation.Element(p + "sldSz") ?? throw Unsupported("슬라이드 크기가 없는 프레젠테이션");
        var slides = presentation.Element(p + "sldIdLst")?.Elements(p + "sldId").ToArray() ?? [];
        if (slides.Length is < 1 or > 200) throw Unsupported("슬라이드 1–200장 범위를 벗어나는 프레젠테이션");
        var relationships = Relationships(package, "ppt/presentation.xml");
        foreach (var id in slides)
        {
            token.ThrowIfCancellationRequested();
            var part = Target(relationships, id.Attributes().Single(attribute => !attribute.IsNamespaceDeclaration &&
                attribute.Name.LocalName == "id" && attribute.Name.Namespace != XNamespace.None).Value);
            var slide = ReadPart(package, part);
            var content = slide.Element(p + "cSld") ?? throw Unsupported("슬라이드 본문이 없는 파일");
            var tree = content.Element(p + "spTree") ?? throw Unsupported("도형 정보가 없는 슬라이드");
            if (content.Element(p + "bg") is not null || (string?)slide.Attribute("show") is "0" or "false")
                throw Unsupported("슬라이드의 사용자 지정 배경 또는 숨긴 슬라이드");
            CheckInheritedGraphics(package, part, p);
            canvas.NewPage(Emu(dims, "cx"), Emu(dims, "cy"));
            foreach (var shape in tree.Elements())
            {
                if (shape.Name == p + "nvGrpSpPr" || shape.Name == p + "grpSpPr") continue;
                if (shape.Name != p + "sp" && shape.Name != p + "pic")
                    throw Unsupported("PowerPoint의 표·차트·그룹 또는 특수 개체");
                var properties = shape.Element(p + "spPr") ?? throw Unsupported("위치가 지정되지 않은 슬라이드 개체");
                var xfr = properties.Elements().FirstOrDefault(element => element.Name.LocalName == "xfrm")
                    ?? throw Unsupported("마스터에서 위치를 상속받는 PowerPoint 개체");
                var a = xfr.Name.Namespace;
                var offset = xfr.Element(a + "off") ?? throw Unsupported("좌표 없는 개체");
                var extent = xfr.Element(a + "ext") ?? throw Unsupported("크기 없는 개체");
                if (((long?)xfr.Attribute("rot") ?? 0) != 0 || xfr.Attribute("flipH") is not null || xfr.Attribute("flipV") is not null)
                    throw Unsupported("회전하거나 뒤집힌 PowerPoint 개체");
                var box = new XRect(Emu(offset, "x"), Emu(offset, "y"), Emu(extent, "cx"), Emu(extent, "cy"));
                if (shape.Name == p + "pic")
                {
                    var fill = shape.Element(p + "blipFill") ?? throw Unsupported("이미지 없는 그림");
                    var source = fill.Element(a + "blip")?.Attributes().FirstOrDefault(attribute => attribute.Name.LocalName == "embed")?.Value;
                    if (source is null || fill.Descendants(a + "srcRect").Any(rect => rect.Attributes().Any(attribute => attribute.Value != "0")))
                        throw Unsupported("잘린 이미지 또는 외부 이미지");
                    var imagePath = Target(Relationships(package, part), source);
                    var image = package.GetEntry(imagePath);
                    if (image is null || image.Length > 12L * 1024 * 1024 || Formats.Extension(imagePath) is not ("png" or "jpg" or "jpeg"))
                        throw Unsupported("12 MiB 초과 이미지 또는 PNG·JPG 이외의 그림");
                    using var imageFile = image.Open();
                    using var pixels = new MemoryStream();
                    imageFile.CopyTo(pixels);
                    pixels.Position = 0;
                    canvas.DrawImage(pixels, box);
                    continue;
                }

                var text = shape.Element(p + "txBody") ?? throw Unsupported("텍스트 상자 이외의 PowerPoint 도형");
                if (shape.Element(p + "style") is not null || properties.Elements().Any(element => element.Name.LocalName is
                    "solidFill" or "gradFill" or "pattFill" or "ln" or "effectLst") ||
                    text.Descendants().Any(element => element.Name.LocalName is "buChar" or "buAutoNum" or "fld" or "normAutofit"))
                    throw Unsupported("채우기·외곽선·목록·동적 필드가 있는 PowerPoint 도형");
                var body = text.Element(a + "bodyPr");
                if ((string?)body?.Attribute("vert") is not (null or "horz") || (string?)body?.Attribute("anchor") is not (null or "t"))
                    throw Unsupported("세로 쓰기 또는 별도 세로 정렬이 있는 텍스트 상자");
                var left = Emu(body, "lIns", 7.2);
                var top = Emu(body, "tIns", 3.6);
                var right = Emu(body, "rIns", 7.2);
                var bottom = Emu(body, "bIns", 3.6);
                var inner = new XRect(box.X + left, box.Y + top, box.Width - left - right, box.Height - top - bottom);
                canvas.Y = inner.Y;
                foreach (var para in text.Elements(a + "p"))
                {
                    var prop = para.Element(a + "pPr");
                    var defaultSize = (double?)prop?.Element(a + "defRPr")?.Attribute("sz") / 100 ?? 18;
                    var spans = para.Elements().Where(element => element.Name == a + "r" || element.Name == a + "br").Select(run =>
                    {
                        var props = run.Element(a + "rPr");
                        return new OfficePdfCanvas.Text((string?)run.Element(a + "t") ?? "\n",
                            (double?)props?.Attribute("sz") / 100 ?? defaultSize,
                            (string?)props?.Attribute("b") is "1" or "true", (string?)props?.Attribute("i") is "1" or "true",
                            Color((string?)props?.Element(a + "solidFill")?.Element(a + "srgbClr")?.Attribute("val")));
                    });
                    canvas.SlideText(spans, inner, canvas.Y, (string?)prop?.Attribute("algn"), defaultSize);
                }
            }
        }
    }

    private static void CheckInheritedGraphics(ZipArchive package, string part, XNamespace p)
    {
        foreach (var key in new[] { "/slideLayout", "/slideMaster" })
        {
            var rels = Relationships(package, part);
            var match = rels.Values.FirstOrDefault(relation => relation.Type.EndsWith(key, StringComparison.Ordinal));
            if (match.Path is null) break;
            part = match.Path;
            var content = ReadPart(package, part).Element(p + "cSld");
            if (content?.Element(p + "bg")?.Elements().Any(element => element.Name.LocalName != "bgRef") == true ||
                content?.Element(p + "spTree")?.Elements().Any(element =>
                    element.Name.LocalName is not ("nvGrpSpPr" or "grpSpPr") &&
                    !element.Descendants(p + "ph").Any()) == true)
                throw Unsupported("마스터에 별도 배경 또는 그래픽이 포함된 PowerPoint 문서");
        }
    }

    private static Dictionary<string, (string Path, string Type)> Relationships(ZipArchive package, string part)
    {
        var slash = part.LastIndexOf('/');
        var relPart = part[..(slash + 1)] + "_rels/" + part[(slash + 1)..] + ".rels";
        var result = new Dictionary<string, (string, string)>(StringComparer.Ordinal);
        if (package.GetEntry(relPart) is null) return result;
        foreach (var entry in ReadPart(package, relPart).Elements())
        {
            if ((string?)entry.Attribute("TargetMode") == "External" ||
                (string?)entry.Attribute("Id") is not { } id || (string?)entry.Attribute("Target") is not { } target) continue;
            var baseUri = new Uri("https://morphy.invalid/" + part);
            if (Uri.TryCreate(baseUri, target, out var path) && path.Host == baseUri.Host)
                result.Add(id, (Uri.UnescapeDataString(path.AbsolutePath).TrimStart('/'), (string?)entry.Attribute("Type") ?? ""));
        }
        return result;
    }

    private static string Target(Dictionary<string, (string Path, string Type)> relationships, string id) =>
        relationships.TryGetValue(id, out var target) ? target.Path : throw Unsupported("내부 참조가 끊긴 문서");

    private static XElement ReadPart(ZipArchive package, string name)
    {
        var entry = package.GetEntry(name) ?? throw new InvalidDataException("Office 문서의 구성 파일을 읽을 수 없습니다.");
        if (entry.Length > 12L * 1024 * 1024) throw Unsupported("XML 구성 파일이 큰 문서");
        using var stream = entry.Open();
        using var reader = XmlReader.Create(stream, new XmlReaderSettings { XmlResolver = null, MaxCharactersInDocument = 12 * 1024 * 1024 });
        return XDocument.Load(reader, LoadOptions.PreserveWhitespace).Root ?? throw new InvalidDataException("Office XML이 비어 있습니다.");
    }

    private static bool IsOn(XElement? value, XNamespace ns) => value is not null &&
        (string?)value.Attribute(ns + "val") is not ("0" or "false" or "off");
    private static double Twips(XElement? element, XName attribute, double fallback) =>
        Math.Max(0, (double?)element?.Attribute(attribute) / 20 ?? fallback);
    private static double Emu(XElement? element, string attribute, double fallback = 0) =>
        (double?)element?.Attribute(attribute) / 12700 ?? fallback;
    private static XColor? Color(string? hex) => hex?.Length == 6 && uint.TryParse(hex, NumberStyles.HexNumber,
        CultureInfo.InvariantCulture, out var rgb) ? XColor.FromArgb((int)(rgb >> 16), (int)((rgb >> 8) & 255), (int)(rgb & 255)) : null;

    private static double[] Columns(double[] weights, double width)
    {
        var total = weights.Sum();
        var columns = weights.Select(weight => weight / Math.Max(1, total) * width).ToArray();
        if (columns.Any(column => column < 22)) throw Unsupported("너무 좁은 열");
        return columns;
    }

    private static OfficeLayoutException Unsupported(string feature) =>
        new($"내장 PDF 엔진은 {feature}의 조판을 지원하지 않습니다.");
}
