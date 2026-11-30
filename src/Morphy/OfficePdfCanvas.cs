using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PdfSharp.Drawing;
using PdfSharp.Pdf;

namespace Morphy;

internal sealed class OfficePdfCanvas(CancellationToken token) : IDisposable
{
    internal sealed record Text(string Value, double Size = 11, bool Bold = false, bool Italic = false, XColor? Color = null);
    internal sealed record Line(IReadOnlyList<Run> Runs, double Width, double Height);
    internal sealed record Run(string Value, XFont Font, XColor Color, double Width);

    private readonly PdfDocument document = new();
    private readonly Dictionary<(double Size, XFontStyleEx Style), XFont> fonts = [];
    private readonly Dictionary<XFontStyleEx, GlyphTypeface> glyphs = [];
    private XGraphics? graphics;

    public PdfPage Page { get; private set; } = null!;
    public double Y { get; set; }
    public double Left { get; private set; }
    public double ContentWidth => Page.Width.Point - Left - right;
    private double top, right, bottom;

    public void NewPage(double width, double height, double left = 0, double marginTop = 0, double marginRight = 0, double marginBottom = 0)
    {
        token.ThrowIfCancellationRequested();
        if (document.PageCount >= 200) throw new OfficeLayoutException("내장 엔진은 최대 200페이지까지 저장합니다.");
        if (!double.IsFinite(width + height + left + marginTop + marginRight + marginBottom) ||
            width is < 72 or > 3000 || height is < 72 or > 3000 || width - left - marginRight < 60 ||
            height - marginTop - marginBottom < 50)
            throw new OfficeLayoutException("지원 범위를 벗어난 용지 또는 슬라이드 크기입니다.");
        graphics?.Dispose();
        Page = document.AddPage();
        Page.Width = XUnit.FromPoint(width);
        Page.Height = XUnit.FromPoint(height);
        graphics = XGraphics.FromPdfPage(Page);
        Left = left;
        right = marginRight;
        Y = top = marginTop;
        bottom = marginBottom;
    }

    public void EnsureHeight(double height)
    {
        if (height > Page.Height.Point - top - bottom)
            throw new OfficeLayoutException("한 페이지에 배치할 수 없는 표 행이 있습니다.");
        if (Y + height > Page.Height.Point - bottom)
            NewPage(Page.Width.Point, Page.Height.Point, Left, top, right, bottom);
    }

    public IReadOnlyList<Line> Wrap(IEnumerable<Text> spans, double width, double defaultSize = 11)
    {
        var lines = new List<Line>();
        var runs = new List<Run>();
        var lineWidth = 0.0;
        var height = defaultSize * 1.28;
        foreach (var span in spans)
        {
            token.ThrowIfCancellationRequested();
            var style = (span.Bold ? XFontStyleEx.Bold : XFontStyleEx.Regular) |
                (span.Italic ? XFontStyleEx.Italic : XFontStyleEx.Regular);
            var font = Font(Math.Clamp(span.Size, 5, 100), style);
            var color = span.Color ?? XColors.Black;
            var text = span.Value.ReplaceLineEndings("\n").Replace("\t", "    ");
            foreach (var word in System.Text.RegularExpressions.Regex.Matches(text, @"\n|[^\S\n]+|[^\s]+")
                .Select(match => match.Value))
            {
                if (word == "\n") { EndLine(); continue; }
                if (word.Length > 8192) throw new OfficeLayoutException("너무 긴 단어가 포함되어 있습니다.");
                foreach (var rune in word.EnumerateRunes())
                    if (!glyphs[style].CharacterToGlyphMap.ContainsKey(rune.Value) || RequiresShaping(rune))
                        throw new OfficeLayoutException("내장 글꼴에서 조판할 수 없는 문자가 포함되어 있습니다.");
                var wordWidth = graphics!.MeasureString(word, font).Width;
                if (lineWidth + wordWidth > width && runs.Count > 0)
                {
                    EndLine();
                    if (string.IsNullOrWhiteSpace(word)) continue;
                }
                if (wordWidth <= width) Append(word, wordWidth);
                else
                {
                    var elements = System.Globalization.StringInfo.GetTextElementEnumerator(word);
                    while (elements.MoveNext())
                    {
                        var element = elements.GetTextElement();
                        var elementWidth = graphics.MeasureString(element, font).Width;
                        if (elementWidth > width) throw new OfficeLayoutException("글자보다 좁은 텍스트 상자가 있습니다.");
                        if (lineWidth + elementWidth > width && runs.Count > 0) EndLine();
                        Append(element, elementWidth);
                    }
                }
            }

            void Append(string value, double length)
            {
                height = Math.Max(height, font.Size * 1.28);
                runs.Add(new Run(value, font, color, length));
                lineWidth += length;
            }
        }
        EndLine();
        return lines;

        void EndLine()
        {
            lines.Add(new Line(runs.ToArray(), lineWidth, height));
            runs.Clear();
            lineWidth = 0;
            height = defaultSize * 1.28;
        }
    }

    private XFont Font(double size, XFontStyleEx style)
    {
        if (fonts.TryGetValue((size, style), out var found)) return found;
        const string family = "Malgun Gothic";
        if (!glyphs.ContainsKey(style))
        {
            var type = new Typeface(new FontFamily(family), style.HasFlag(XFontStyleEx.Italic) ? System.Windows.FontStyles.Italic : System.Windows.FontStyles.Normal,
                style.HasFlag(XFontStyleEx.Bold) ? System.Windows.FontWeights.Bold : System.Windows.FontWeights.Normal,
                System.Windows.FontStretches.Normal);
            if (!type.TryGetGlyphTypeface(out var glyph)) throw new OfficeLayoutException("맑은 고딕 글꼴을 사용할 수 없습니다.");
            glyphs.Add(style, glyph);
        }
        return fonts[(size, style)] = new XFont(family, size, style, new XPdfFontOptions(PdfFontEncoding.Unicode));
    }

    private static bool RequiresShaping(Rune rune) => rune.Value is >= 0x0590 and <= 0x109f or >= 0x1780 and <= 0x18af
        or >= 0x200b and <= 0x200f or >= 0x202a and <= 0x202e or >= 0x2066 and <= 0x2069;

    public void Draw(Line line, double x, double y, double width, string? alignment = null)
    {
        if (alignment is "center" or "ctr") x += (width - line.Width) / 2;
        else if (alignment is "right" or "r") x += width - line.Width;
        foreach (var run in line.Runs)
        {
            graphics!.DrawString(run.Value, run.Font, new XSolidBrush(run.Color), new XPoint(x, y + line.Height / 1.28));
            x += run.Width;
        }
    }

    public void Paragraph(IEnumerable<Text> spans, string? alignment = null, double size = 11, double spaceAfter = 4)
    {
        foreach (var line in Wrap(spans, ContentWidth, size))
        {
            EnsureHeight(line.Height);
            Draw(line, Left, Y, ContentWidth, alignment);
            Y += line.Height;
        }
        Y += spaceAfter;
    }

    public void Row(IReadOnlyList<string> cells, IReadOnlyList<double> columns)
    {
        var lines = cells.Select((cell, index) => Wrap([new Text(cell, 10)], columns[index] - 12, 10)).ToArray();
        var height = Math.Max(21, lines.Max(column => column.Sum(line => line.Height)) + 10);
        EnsureHeight(height);
        var x = Left;
        for (var index = 0; index < cells.Count; index++)
        {
            graphics!.DrawRectangle(new XPen(XColor.FromArgb(167, 177, 189), .45), x, Y, columns[index], height);
            var top = Y + 4;
            foreach (var line in lines[index])
            {
                Draw(line, x + 6, top, columns[index] - 12);
                top += line.Height;
            }
            x += columns[index];
        }
        Y += height;
    }

    public void SlideText(IEnumerable<Text> spans, XRect box, double top, string? alignment, double size)
    {
        if (box.Width <= 0 || box.Height <= 0 || box.X < -.05 || box.Y < -.05 ||
            box.Right > Page.Width.Point + .05 || box.Bottom > Page.Height.Point + .05)
            throw new OfficeLayoutException("슬라이드 밖으로 나간 텍스트 상자가 있습니다.");
        foreach (var line in Wrap(spans, box.Width, size))
        {
            if (top + line.Height > box.Bottom + .05)
                throw new OfficeLayoutException("텍스트 상자에 글자가 모두 들어가지 않습니다.");
            Draw(line, box.X, top, box.Width, alignment);
            top += line.Height;
        }
        Y = top;
    }

    public void DrawImage(Stream stream, XRect box)
    {
        if (box.Width <= 0 || box.Height <= 0 || box.X < 0 || box.Y < 0 ||
            box.Right > Page.Width.Point + .05 || box.Bottom > Page.Height.Point + .05)
            throw new OfficeLayoutException("슬라이드 밖으로 나간 이미지가 있습니다.");
        var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
        if ((long)frame.PixelWidth * frame.PixelHeight > 40_000_000)
            throw new OfficeLayoutException("슬라이드 그림은 4천만 픽셀까지 처리할 수 있습니다.");
        stream.Position = 0;
        using var image = XImage.FromStream(stream);
        graphics!.DrawImage(image, box);
    }

    public void Save(string path)
    {
        token.ThrowIfCancellationRequested();
        graphics?.Dispose();
        graphics = null;
        document.Info.Creator = "Morphy";
        document.Save(path);
    }

    public void Dispose()
    {
        graphics?.Dispose();
        document.Dispose();
    }
}

internal sealed class OfficeLayoutException(string message) : IOException(message);
