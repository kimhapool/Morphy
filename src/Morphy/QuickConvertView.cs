using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using Shape = System.Windows.Shapes.Path;

namespace Morphy;

internal sealed class QuickConvertView : Canvas
{
    public const string OpenQueue = "#queue";
    private const double Padding = 17;
    private const double FooterWidth = 132;
    private const double FooterHeight = 44;
    private const double FooterGap = 9;
    private const double HubHeight = 112;
    private const double CompactTargetHeight = 46;
    private static readonly Brush Face = View.Brush("#FDFEFF");
    private static readonly Brush Facet = View.Brush("#EFF4FF");

    private sealed record Target(Geometry Area, Shape Surface, Shape Glyph, TextBlock Label, Brush IconInk);
    private readonly Dictionary<string, Target> targets = [];
    private readonly TextBlock sourceLabel;
    private readonly Border sourceBadge;
    private readonly Border queue;
    private readonly Rect queueBounds;
    private readonly string extension;
    private string? active;

    public double AnchorY { get; }

    public static Size NaturalSize(int count)
    {
        if (count < 3)
        {
            var choices = count == 0 ? 0 : 9 + count * (CompactTargetHeight + 5) - 5;
            return new Size(201, Padding * 2 + HubHeight + choices + FooterGap + FooterHeight);
        }
        var diameter = 2 * Radius(count);
        return new Size(diameter + 2 * Padding, diameter + 2 * Padding + FooterGap + FooterHeight);
    }

    private static double Radius(int count)
    {
        var halfStep = Math.PI / count;
        // Preserve room for a four-letter format in tight facets and for the file preview in wide ones.
        return Math.Ceiling(Math.Max(140, Math.Max(112 / Math.Cos(halfStep), 54 / (1.45 * Math.Sin(halfStep)))));
    }

    public QuickConvertView(IReadOnlyList<string> files, IReadOnlyList<Format> formats, bool engineMissing, bool opensRight)
    {
        var named = files.Count == 1;
        var count = formats.Count;
        var size = NaturalSize(count);
        Width = size.Width;
        Height = size.Height;
        SnapsToDevicePixels = true;
        extension = SourceExtension(files);
        var radius = count >= 3 ? Radius(count) : 0;
        AnchorY = count >= 3 ? Padding + radius : Padding + HubHeight / 2;
        var center = new Point(Width / 2, AnchorY);
        var hubWidth = count >= 3 ? 112.0 : 167.0;
        var hubHeight = HubHeight;
        var hubCorner = count >= 3 ? HubHeight / 2 : 21;

        if (count >= 3)
        {
            AddPolygon(center, radius, formats, opensRight);
            var innerRadius = InnerRadius(radius, count);
            hubWidth = hubHeight = 2 * (innerRadius - 4);
            hubCorner = hubWidth / 2;
        }
        else
        {
            for (var index = 0; index < count; index++)
            {
                var bounds = new Rect(Padding + 2, Padding + HubHeight + 9 + index * (CompactTargetHeight + 5),
                    Width - 2 * (Padding + 2), CompactTargetHeight);
                var area = new RectangleGeometry(bounds, 11, 11);
                area.Freeze();
                AddTarget(formats[index], area, new Point(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2));
            }
        }

        var hub = Panel(hubWidth, hubHeight, View.Resource("OrbitSurface"), hubCorner, count < 3);
        var hubContent = new Grid
        {
            Margin = new Thickness(10, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Height = 94
        };
        foreach (var height in new[] { 35, 27, 17, 15 })
            hubContent.RowDefinitions.Add(new RowDefinition { Height = new GridLength(height) });

        sourceBadge = named
            ? FormatVisuals.Badge(Formats.Extension(files[0]), 34)
            : new Border
            {
                Width = 34, Height = 34, CornerRadius = new CornerRadius(11), Background = View.Resource("AccentSurface"),
                Child = FormatVisuals.Glyph("StackIcon", View.Resource("AccentInk"), 19)
            };
        sourceBadge.HorizontalAlignment = HorizontalAlignment.Center;
        sourceBadge.VerticalAlignment = VerticalAlignment.Center;
        hubContent.Children.Add(sourceBadge);
        sourceLabel = FormatVisuals.Text(extension, 19, FontWeights.Bold, View.Resource("Ink"));
        sourceLabel.VerticalAlignment = VerticalAlignment.Center;
        sourceLabel.HorizontalAlignment = HorizontalAlignment.Center;
        Grid.SetRow(sourceLabel, 1);
        hubContent.Children.Add(sourceLabel);
        var fileText = FormatVisuals.Text(count == 0 ? engineMissing ? "변환 엔진 필요" : "공통 형식 없음"
                : named ? System.IO.Path.GetFileNameWithoutExtension(files[0]) : $"{files.Count}개 파일",
            10.5, FontWeights.Medium, View.Resource("Muted"));
        fileText.TextAlignment = TextAlignment.Center;
        AutomationProperties.SetName(fileText, named ? System.IO.Path.GetFileName(files[0]) : $"{files.Count}개 파일");
        Grid.SetRow(fileText, 2);
        hubContent.Children.Add(fileText);
        var escape = FormatVisuals.Text("Esc 닫기", 9.5, FontWeights.SemiBold, View.Resource("Muted"));
        escape.HorizontalAlignment = HorizontalAlignment.Center;
        Grid.SetRow(escape, 3);
        hubContent.Children.Add(escape);
        hub.Child = hubContent;
        Place(hub, center.X - hubWidth / 2, center.Y - hubHeight / 2);

        var bottom = count >= 3 ? Math.Max(center.Y + hubHeight / 2, PolygonBottom(center, radius, count, opensRight))
            : Height - Padding - FooterHeight - FooterGap;
        queueBounds = new Rect(center.X - FooterWidth / 2, bottom + FooterGap, FooterWidth, FooterHeight);
        queue = CreateQueue();
        Place(queue, queueBounds.X, queueBounds.Y);
        if (named && Formats.Kind(files[0]) == Family.Image) _ = LoadPreview(files[0]);
    }

    private void AddPolygon(Point center, double radius, IReadOnlyList<Format> formats, bool opensRight)
    {
        var count = formats.Count;
        var step = 2 * Math.PI / count;
        var start = opensRight ? Math.PI : 0;
        var inner = InnerRadius(radius, count);
        var shell = Polygon(Enumerable.Range(0, count).Select(index => Polar(center, radius, start + (index - .5) * step)).ToArray());
        Children.Add(new Shape
        {
            Data = shell, Fill = Face, Stroke = View.Resource("Line"), StrokeThickness = 1.2,
            StrokeLineJoin = PenLineJoin.Round, Effect = Shadow(22, 6, .24), IsHitTestVisible = false
        });
        var labelRadius = inner + (radius * Math.Cos(step / 2) - inner) * (count >= 12 ? .60 : .53);
        for (var index = 0; index < count; index++)
        {
            // Put the first format on the edge facing the source and alternate outward from it.
            var offset = index % 2 == 0 ? index / 2 : -(index + 1) / 2;
            var angle = start + offset * step;
            var side = FacetGeometry(center, radius, inner, angle, step);
            AddTarget(formats[index], side, Polar(center, labelRadius, angle), new Vector(Math.Cos(angle), Math.Sin(angle)));
        }
    }

    private static double InnerRadius(double radius, int count) =>
        Math.Clamp(radius * Math.Cos(Math.PI / count) * .53, 60, 103);

    private static double PolygonBottom(Point center, double radius, int count, bool opensRight)
    {
        var start = opensRight ? Math.PI : 0;
        return Enumerable.Range(0, count).Max(index => Polar(center, radius, start + (index - .5) * 2 * Math.PI / count).Y);
    }

    private static Geometry FacetGeometry(Point center, double radius, double inner, double angle, double step)
    {
        var start = angle - step / 2;
        var end = angle + step / 2;
        var cornerA = Polar(center, radius - 4.5, start);
        var cornerB = Polar(center, radius - 4.5, end);
        var edge = cornerB - cornerA;
        edge.Normalize();
        var innerGap = 2.2 / inner;
        var innerA = Polar(center, inner, start + innerGap);
        var innerB = Polar(center, inner, end - innerGap);
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            context.BeginFigure(cornerA + 2.2 * edge, true, true);
            context.LineTo(cornerB - 2.2 * edge, true, true);
            context.LineTo(innerB, true, true);
            context.ArcTo(innerA, new Size(inner, inner), 0, false, SweepDirection.Counterclockwise, true, true);
        }
        geometry.Freeze();
        return geometry;
    }

    private static StreamGeometry Polygon(Point[] points)
    {
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            context.BeginFigure(points[0], true, true);
            context.PolyLineTo(points[1..], true, true);
        }
        geometry.Freeze();
        return geometry;
    }

    private static Point Polar(Point center, double radius, double angle) =>
        new(center.X + radius * Math.Cos(angle), center.Y + radius * Math.Sin(angle));

    public string? TargetAt(Point position)
    {
        foreach (var (key, target) in targets)
        {
            if (target.Area.FillContains(position)) return key;
        }
        return queueBounds.Contains(position) ? OpenQueue : null;
    }

    public void Highlight(string? key)
    {
        if (active == key) return;
        SetSelected(active, false);
        active = key;
        SetSelected(active, true);
        var showingResult = key is not null && key != OpenQueue;
        sourceLabel.Text = showingResult ? $"{extension} → {key!.ToUpperInvariant()}" : extension;
        sourceLabel.FontSize = showingResult ? 12.5 : 19;
        sourceLabel.Foreground = View.Resource(showingResult ? "AccentInk" : "Ink");
    }

    private void SetSelected(string? key, bool selected)
    {
        if (key == OpenQueue)
        {
            queue.Background = View.Resource(selected ? "AccentSurface" : "Surface");
            queue.BorderBrush = View.Resource(selected ? "Accent" : "Line");
        }
        else if (key is not null && targets.TryGetValue(key, out var target))
        {
            target.Surface.Fill = selected ? View.Resource("ActionSurface") : Facet;
            target.Surface.Stroke = selected ? View.Resource("Accent") : View.Resource("Line");
            target.Label.Foreground = View.Resource(selected ? "OnAccent" : "Ink");
            target.Glyph.Stroke = selected ? View.Resource("OnAccent") : target.IconInk;
        }
    }

    private void AddTarget(Format format, Geometry area, Point center, Vector? direction = null)
    {
        var compact = direction is null;
        var tone = FormatVisuals.For(format.Key);
        var path = new Shape
        {
            Data = area, Fill = Facet, Stroke = View.Resource("Line"), StrokeThickness = 1,
            StrokeLineJoin = PenLineJoin.Round, ToolTip = format.Name
        };
        var glyph = FormatVisuals.Glyph(tone.Glyph, tone.Ink, 17, 1.5);
        var label = FormatVisuals.Text(format.Label, 13.5, FontWeights.Bold, View.Resource("Ink"));
        label.HorizontalAlignment = HorizontalAlignment.Center;
        label.VerticalAlignment = VerticalAlignment.Center;
        label.Margin = compact ? new Thickness(7, 0, 0, 0) : new Thickness(0, 4, 0, 0);
        var content = new StackPanel
        {
            Orientation = compact ? Orientation.Horizontal : Orientation.Vertical,
            IsHitTestVisible = false
        };
        content.Children.Add(glyph);
        content.Children.Add(label);
        content.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        if (direction is { } radial)
            center = FitLabel(area, center, radial, glyph.DesiredSize, label.DesiredSize, label.Margin.Top);
        targets.Add(format.Key, new Target(area, path, glyph, label, tone.Ink));
        Children.Add(path);
        Place(content, center.X - content.DesiredSize.Width / 2, center.Y - content.DesiredSize.Height / 2);
        AutomationProperties.SetName(content, format.Name);
    }

    private static Point FitLabel(Geometry area, Point center, Vector radial, Size icon, Size text, double textMargin)
    {
        var top = -(icon.Height + text.Height) / 2;
        var iconBounds = new Rect(-icon.Width / 2, top, icon.Width, icon.Height);
        var textBounds = new Rect(-text.Width / 2, top + icon.Height + textMargin, text.Width, text.Height - textMargin);
        var tangent = new Vector(-radial.Y, radial.X);
        for (var attempt = 0; attempt <= 16; attempt++)
        {
            var offset = (attempt % 2 == 0 ? -attempt / 2 : (attempt + 1) / 2) * 2;
            foreach (var sideways in new[] { 0, -3, 3 })
            {
                var candidate = center + offset * radial + sideways * tangent;
                if (Fits(iconBounds, candidate) && Fits(textBounds, candidate)) return candidate;
            }
        }
        return center;

        bool Fits(Rect bounds, Point location)
        {
            var offset = (Vector)location;
            return area.FillContains(bounds.TopLeft + offset) && area.FillContains(bounds.TopRight + offset)
                && area.FillContains(bounds.BottomLeft + offset) && area.FillContains(bounds.BottomRight + offset);
        }
    }

    private Border CreateQueue()
    {
        var panel = Panel(FooterWidth, FooterHeight, View.Resource("Surface"), 14, shadow: true);
        var content = new Grid { Margin = new Thickness(12, 4, 10, 4) };
        content.ColumnDefinitions.Add(new ColumnDefinition());
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        content.RowDefinitions.Add(new RowDefinition());
        content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(12) });
        var label = FormatVisuals.Text("작업 목록", 11.5, FontWeights.SemiBold, View.Resource("Ink"));
        label.VerticalAlignment = VerticalAlignment.Center;
        var arrow = FormatVisuals.Glyph("ArrowIcon", View.Resource("AccentInk"), 12);
        Grid.SetColumn(arrow, 1);
        var byline = FormatVisuals.Text("Powered By Kixha", 8.5, FontWeights.Medium, View.Resource("Muted"));
        Grid.SetColumnSpan(byline, 2);
        Grid.SetRow(byline, 1);
        content.Children.Add(label);
        content.Children.Add(arrow);
        content.Children.Add(byline);
        panel.Child = content;
        AutomationProperties.SetName(panel, "작업 목록으로");
        return panel;
    }

    private static Border Panel(double width, double height, Brush background, double corners, bool shadow) => new()
    {
        Width = width, Height = height, Background = background, BorderBrush = View.Resource("Line"),
        BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(corners),
        Effect = shadow ? Shadow(14, 4, .19) : null
    };

    private static DropShadowEffect Shadow(double blur, double depth, double opacity) => new()
    {
        Color = Color.FromRgb(38, 56, 106), Opacity = opacity, BlurRadius = blur, ShadowDepth = depth,
        Direction = 270, RenderingBias = RenderingBias.Performance
    };

    private static string SourceExtension(IReadOnlyList<string> files)
    {
        var first = Formats.Extension(files[0]);
        return first.Length is > 0 and <= 5 && files.All(file => Formats.Extension(file) == first)
            ? first.ToUpperInvariant() : "파일";
    }

    private async Task LoadPreview(string path)
    {
        if (Formats.Extension(path) is not ("png" or "jpg" or "jpeg" or "bmp" or "gif")) return;
        try
        {
            var preview = await Task.Run(() =>
            {
                using var input = File.OpenRead(path);
                if (input.Length > 20 * 1024 * 1024) return null;
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.StreamSource = input;
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.DecodePixelWidth = 76;
                bitmap.EndInit();
                bitmap.Freeze();
                return bitmap;
            });
            if (!IsLoaded || preview is null) return;
            sourceBadge.Background = new ImageBrush(preview) { Stretch = Stretch.UniformToFill };
            sourceBadge.Child = null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException
            or FormatException or System.Runtime.InteropServices.COMException) { }
    }

    private void Place(UIElement item, double x, double y)
    {
        SetLeft(item, x);
        SetTop(item, y);
        Children.Add(item);
    }
}
