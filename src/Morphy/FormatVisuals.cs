using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Morphy;

internal static class FormatVisuals
{
    internal sealed record Tone(string Glyph, Brush Fill, Brush Ink);

    private static readonly Tone Image = new("ImageIcon", View.Brush("#244661"), View.Brush("#97DEFF"));
    private static readonly Tone Video = new("VideoIcon", View.Brush("#423857"), View.Brush("#D4B3FF"));
    private static readonly Tone Audio = new("AudioIcon", View.Brush("#224347"), View.Brush("#89E3DC"));
    private static readonly Tone Document = new("DocumentIcon", View.Brush("#463D58"), View.Brush("#D5C4FF"));
    private static readonly Tone Sheet = new("TableIcon", View.Brush("#244744"), View.Brush("#8CEBC6"));
    private static readonly Tone Generic = new("FileIcon", View.Brush("#334461"), View.Brush("#CDDCF3"));

    public static Tone For(string extension) => Formats.Kind("file." + extension.ToLowerInvariant()) switch
    {
        Family.Image => Image,
        Family.Video => Video,
        Family.Audio => Audio,
        Family.Pdf or Family.Hangul or Family.Document or Family.Slides => Document,
        Family.Sheet or Family.Data => Sheet,
        _ => Generic
    };

    public static System.Windows.Shapes.Path Glyph(string key, Brush stroke, double size, double weight = 1.55) => new()
    {
        Data = (Geometry)App.Instance.FindResource(key),
        Stroke = stroke,
        StrokeThickness = weight,
        StrokeStartLineCap = PenLineCap.Round,
        StrokeEndLineCap = PenLineCap.Round,
        StrokeLineJoin = PenLineJoin.Round,
        Width = size,
        Height = size,
        Stretch = Stretch.Uniform,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center
    };

    public static Grid FileBadge(string extension)
    {
        var (top, bottom) = extension switch
        {
            "hwp" or "hwpx" => ("#8ADFFF", "#3373EE"),
            "pdf" => ("#FF997B", "#CB395A"),
            "xlsx" or "xls" or "csv" or "tsv" or "ods" => ("#6DE2C7", "#058265"),
            "pptx" or "ppt" or "odp" => ("#FFB785", "#D55529"),
            "docx" or "doc" or "odt" => ("#95A9FF", "#4052C8"),
            _ => ("#A8A3FF", "#6953CA")
        };
        var panel = new Grid { Width = 34, Height = 41, VerticalAlignment = VerticalAlignment.Center };
        panel.Children.Add(new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M6 0H22L34 12V35Q34 41 28 41H6Q0 41 0 35V6Q0 0 6 0Z"),
            Fill = new LinearGradientBrush((Color)ColorConverter.ConvertFromString(top),
                (Color)ColorConverter.ConvertFromString(bottom), 70)
        });
        panel.Children.Add(new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M22 0L34 12H26Q22 12 22 8Z"), Fill = View.Brush("#ABFFFFFF")
        });
        var text = Text(extension.ToUpperInvariant(), extension.Length > 3 ? 9 : 10, FontWeights.Bold, Brushes.White);
        text.HorizontalAlignment = HorizontalAlignment.Center;
        text.VerticalAlignment = VerticalAlignment.Bottom;
        text.Margin = new Thickness(0, 0, 0, 6);
        panel.Children.Add(text);
        return panel;
    }

    public static Border Badge(string extension, double size)
    {
        var tone = For(extension);
        return new Border
        {
            Width = size, Height = size, CornerRadius = new CornerRadius(size / 3.6),
            Background = tone.Fill, Child = Glyph(tone.Glyph, tone.Ink, size * .51),
            VerticalAlignment = VerticalAlignment.Center
        };
    }

    public static TextBlock Text(string content, double size, FontWeight weight, Brush brush) => new()
    {
        Text = content, FontSize = size, FontWeight = weight, Foreground = brush,
        TextTrimming = TextTrimming.CharacterEllipsis
    };
}
