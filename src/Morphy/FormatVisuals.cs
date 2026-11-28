using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Morphy;

internal static class FormatVisuals
{
    internal sealed record Tone(string Glyph, Brush Fill, Brush Ink);

    private static readonly Tone Image = new("ImageIcon", View.Brush("#E8EFFF"), View.Brush("#2546B6"));
    private static readonly Tone Video = new("VideoIcon", View.Brush("#F0ECFF"), View.Brush("#5D3BA4"));
    private static readonly Tone Audio = new("AudioIcon", View.Brush("#E3F4F2"), View.Brush("#056560"));
    private static readonly Tone Document = new("DocumentIcon", View.Brush("#FFEDE8"), View.Brush("#983927"));
    private static readonly Tone Sheet = new("TableIcon", View.Brush("#E7F3E9"), View.Brush("#226446"));
    private static readonly Tone Generic = new("FileIcon", View.Brush("#EDF0F6"), View.Brush("#4A5B7B"));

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
