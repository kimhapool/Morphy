using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Morphy;

internal static class HwpxHtml
{
    private const long MaxPartBytes = 32L * 1024 * 1024;

    public static void Write(string input, string output, bool embedImages, CancellationToken token)
    {
        using var archive = ZipFile.OpenRead(input);
        var manifest = Read(archive.GetEntry("Contents/content.hpf"));
        var header = Read(archive.GetEntry("Contents/header.xml"));
        var items = Index(manifest?.Descendants().Where(node => Is(node, "item")));
        var characters = Index(header?.Descendants().Where(node => Is(node, "charPr")));
        var paragraphs = Index(header?.Descendants().Where(node => Is(node, "paraPr")));
        var sections = manifest?.Descendants().Where(node => Is(node, "itemref"))
            .Select(node => items.GetValueOrDefault(Attr(node, "idref")))
            .Where(node => node is not null)
            .Select(node => Resolve(archive, Attr(node!, "href")))
            .OfType<ZipArchiveEntry>().Where(IsSection).Distinct().ToArray() ?? [];
        if (sections.Length == 0)
            sections = archive.Entries.Where(IsSection).OrderBy(entry => SectionNumber(entry.Name)).ToArray();
        if (sections.Length == 0) throw new IOException("HWPX에서 본문 구역을 찾을 수 없습니다.");

        using var writer = new StreamWriter(output, append: false, new UTF8Encoding(false));
        var document = new HtmlDocument(archive, writer, items, characters, paragraphs, output, embedImages, token);
        writer.Write("""
            <!doctype html><html lang="ko"><head><meta charset="utf-8">
            <title>Morphy</title>
            <style>body{font-family:'Malgun Gothic',sans-serif;font-size:10pt;line-height:1.45}p{margin:0 0 5pt;white-space:pre-wrap}table{border-collapse:collapse;margin:0 0 8pt}td,th{border:1px solid #808080;padding:4pt;vertical-align:top}img{max-width:100%;height:auto}</style>
            </head><body>
            """);
        foreach (var section in sections)
        {
            token.ThrowIfCancellationRequested();
            var root = Read(section)?.Root ?? throw new IOException("한글 문서의 본문 구역을 읽을 수 없습니다.");
            writer.Write("<section>");
            document.Blocks(root, 0);
            writer.Write("</section>");
        }
        writer.Write("</body></html>");
    }

    private sealed class HtmlDocument(ZipArchive archive, TextWriter writer, Dictionary<string, XElement> manifest,
        Dictionary<string, XElement> characters, Dictionary<string, XElement> paragraphs, string output, bool embedImages,
        CancellationToken token)
    {
        private readonly Dictionary<string, string> images = new(StringComparer.Ordinal);
        private long imageBytes;

        public void Blocks(XElement block, int depth)
        {
            if (depth >= 64) throw new IOException("문서의 표 또는 도형 중첩이 너무 깊습니다.");
            foreach (var element in block.Elements())
            {
                token.ThrowIfCancellationRequested();
                if (Is(element, "p")) Paragraph(element, depth + 1);
                else if (Is(element, "tbl")) Table(element, depth + 1);
            }
        }

        private void Paragraph(XElement element, int depth)
        {
            if (depth >= 64) throw new IOException("문서의 표 또는 도형 중첩이 너무 깊습니다.");
            var property = paragraphs.GetValueOrDefault(Attr(element, "paraPrIDRef"));
            var alignment = Attr(property?.Elements().FirstOrDefault(node => Is(node, "align")), "horizontal") switch
            {
                "CENTER" => "center", "RIGHT" => "right", "JUSTIFY" or "DISTRIBUTE" => "justify", _ => "left"
            };
            var pageBreak = Attr(element, "pageBreak") == "1";
            var open = false;
            var written = false;
            void Open()
            {
                if (open) return;
                writer.Write($"<p style=\"text-align:{alignment}{(pageBreak ? ";page-break-before:always" : "")}\">");
                pageBreak = false;
                open = written = true;
            }
            void Close()
            {
                if (open) writer.Write("</p>");
                open = false;
            }
            foreach (var run in element.Elements().Where(node => Is(node, "run")))
            {
                var style = CharacterStyle(characters.GetValueOrDefault(Attr(run, "charPrIDRef")));
                foreach (var item in run.Elements())
                {
                    if (Is(item, "t"))
                    {
                        Open();
                        writer.Write($"<span style=\"{style}\">");
                        foreach (var inline in item.Nodes())
                        {
                            if (inline is XText text) writer.Write(WebUtility.HtmlEncode(text.Value));
                            else if (inline is XElement tag && Is(tag, "lineBreak")) writer.Write("<br>");
                            else if (inline is XElement space && Is(space, "tab")) writer.Write("&#9;");
                        }
                        writer.Write("</span>");
                    }
                    else if (Is(item, "tbl"))
                    {
                        if (pageBreak) { Open(); writer.Write("<br>"); }
                        Close();
                        Table(item, depth + 1);
                        written = true;
                    }
                    else if (Is(item, "pic"))
                    {
                        Open();
                        Image(item);
                    }
                    else if (item.Name.LocalName is "rect" or "ellipse" or "container" or "polygon" or "ole" or "ctrl")
                    {
                        var inner = item.Descendants().Where(node => Is(node, "subList") &&
                            !node.Ancestors().TakeWhile(ancestor => ancestor != item).Any(ancestor => Is(ancestor, "subList"))).ToArray();
                        if (inner.Length == 0) continue;
                        Close();
                        foreach (var list in inner) Blocks(list, depth + 1);
                        written = true;
                    }
                }
            }
            if (!written) { Open(); writer.Write("<br>"); }
            Close();
        }

        private void Table(XElement element, int depth)
        {
            writer.Write("<table>");
            foreach (var row in element.Elements().Where(node => Is(node, "tr")))
            {
                token.ThrowIfCancellationRequested();
                writer.Write("<tr>");
                foreach (var cell in row.Elements().Where(node => Is(node, "tc")))
                {
                    var span = cell.Elements().FirstOrDefault(node => Is(node, "cellSpan"));
                    var tag = Attr(cell, "header") == "1" ? "th" : "td";
                    writer.Write($"<{tag} colspan=\"{Int(span, "colSpan", 1, 1000, 1)}\" rowspan=\"{Int(span, "rowSpan", 1, 1000, 1)}\">");
                    foreach (var list in cell.Elements().Where(node => Is(node, "subList"))) Blocks(list, depth + 1);
                    writer.Write($"</{tag}>");
                }
                writer.Write("</tr>");
            }
            writer.Write("</table>");
        }

        private void Image(XElement picture)
        {
            var reference = picture.Descendants().FirstOrDefault(node => Is(node, "img"));
            var id = Attr(reference, "binaryItemIDRef");
            if (id.Length == 0) return;
            if (!images.TryGetValue(id, out var location))
            {
                var entry = Resolve(archive, Attr(manifest.GetValueOrDefault(id), "href"));
                if (entry is null) return;
                var suffix = Path.GetExtension(entry.Name).ToLowerInvariant();
                var mime = suffix switch
                {
                    ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg", ".gif" => "image/gif", ".bmp" => "image/bmp",
                    ".webp" => "image/webp", _ => null
                };
                if (mime is null) return;
                imageBytes += entry.Length;
                if (entry.Length > MaxPartBytes || imageBytes > 128L * 1024 * 1024)
                    throw new IOException("문서 안 이미지 크기가 변환 한도를 초과합니다.");
                if (embedImages)
                {
                    using var input = entry.Open();
                    using var buffer = new MemoryStream();
                    input.CopyTo(buffer);
                    location = "data:" + mime + ";base64," + Convert.ToBase64String(buffer.GetBuffer(), 0, (int)buffer.Length);
                }
                else
                {
                    location = $"asset-{images.Count + 1:0000}{suffix}";
                    using var destination = File.Create(Path.Combine(Path.GetDirectoryName(output)!, location));
                    using var input = entry.Open();
                    input.CopyTo(destination);
                }
                images.Add(id, location);
            }
            var size = picture.Descendants().FirstOrDefault(node => Is(node, "curSz") || Is(node, "sz"));
            var width = Int(size, "width", 75, 150000, 0);
            var css = width == 0 ? "" : $" style=\"width:{(width / 100.0).ToString("0.##", CultureInfo.InvariantCulture)}pt\"";
            writer.Write($"<img src=\"{location}\" alt=\"\"{css}>");
        }
    }

    private static string CharacterStyle(XElement? property)
    {
        var size = Int(property, "height", 100, 20000, 1000) / 100.0;
        var color = Attr(property, "textColor");
        if (color.Length != 7 || color[0] != '#' || !color.Skip(1).All(Uri.IsHexDigit)) color = "#000000";
        var css = $"font-size:{size.ToString("0.##", CultureInfo.InvariantCulture)}pt;color:{color}";
        if (property?.Elements().Any(node => Is(node, "bold")) == true) css += ";font-weight:bold";
        if (property?.Elements().Any(node => Is(node, "italic")) == true) css += ";font-style:italic";
        if (property?.Elements().Any(node => Is(node, "underline") && Attr(node, "type") is not ("" or "NONE")) == true)
            css += ";text-decoration:underline";
        return css;
    }

    private static XDocument? Read(ZipArchiveEntry? entry)
    {
        if (entry is null) return null;
        if (entry.Length > MaxPartBytes) throw new IOException("한글 문서의 구성 파일이 너무 큽니다.");
        using var stream = entry.Open();
        using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, MaxCharactersInDocument = MaxPartBytes });
        return XDocument.Load(reader, LoadOptions.PreserveWhitespace);
    }

    private static ZipArchiveEntry? Resolve(ZipArchive archive, string name)
    {
        if (name.Length == 0) return null;
        if (archive.GetEntry(name) is { } direct) return direct;
        var parent = new Uri("https://hwpx.invalid/Contents/");
        return Uri.TryCreate(parent, name, out var entry) && entry.Scheme == parent.Scheme && entry.Host == parent.Host
            ? archive.GetEntry(Uri.UnescapeDataString(entry.AbsolutePath.TrimStart('/'))) : null;
    }

    private static Dictionary<string, XElement> Index(IEnumerable<XElement>? elements) =>
        (elements ?? []).Where(node => Attr(node, "id").Length > 0)
            .GroupBy(node => Attr(node, "id"), StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);

    private static bool IsSection(ZipArchiveEntry entry) =>
        entry.FullName.StartsWith("Contents/", StringComparison.OrdinalIgnoreCase) && SectionNumber(entry.Name) >= 0;

    private static int SectionNumber(string name) =>
        name.StartsWith("section", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)
        && int.TryParse(name.AsSpan(7, name.Length - 11), NumberStyles.None, CultureInfo.InvariantCulture, out var index) ? index : -1;

    private static bool Is(XElement node, string name) => node.Name.LocalName == name;
    private static string Attr(XElement? node, string name) => (string?)node?.Attribute(name) ?? "";

    private static int Int(XElement? node, string name, int min, int max, int fallback) =>
        int.TryParse(Attr(node, name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? Math.Clamp(value, min, max) : fallback;
}
