using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;

namespace Morphy;

internal sealed class QuickConvertView : Canvas
{
    public const string OpenQueue = "#queue";
    private const double PlateWidth = 112;
    private const double SlotHeight = 46;
    private const double SlotGap = 4;
    private const double Inset = 7;
    private const double Gutter = 16;
    private const double HubWidth = 120;
    private const double HubHeight = 119;
    private const double QueueWidth = 120;
    private static readonly CornerRadius SurfaceCorners = new(20);
    private static readonly Brush RailFill = View.Brush("#FBFDFEFF");

    private sealed record Tile(Rect Bounds, Border Border, Border? Badge, TextBlock Label,
        System.Windows.Shapes.Path Arrow, Brush? IconColor);

    private readonly Dictionary<string, Tile> tiles = [];
    private readonly TextBlock sourceLabel;
    private readonly string extension;
    private readonly Border sourceBadge;
    private string? active;

    public static Size NaturalSize(int formatCount)
    {
        var rows = (formatCount + 1) / 2;
        return new Size(rows == 0 ? 202 : 388, Math.Max(224, RailHeight(rows) + 2 * Gutter));
    }

    private static double RailHeight(int rows) => rows > 0 ? Inset * 2 + rows * SlotHeight + (rows - 1) * SlotGap : 0;

    public QuickConvertView(IReadOnlyList<string> files, IReadOnlyList<Format> formats, bool engineMissing, bool opensRight)
    {
        var named = files.Count == 1;
        extension = SourceExtension(files);
        var rows = (formats.Count + 1) / 2;
        var railHeight = RailHeight(rows);
        var size = NaturalSize(formats.Count);
        Width = size.Width;
        Height = size.Height;
        SnapsToDevicePixels = true;
        var centerX = Width / 2;
        var centerY = Height / 2 - 9;
        var hubY = centerY - HubHeight / 2;

        if (rows > 0)
        {
            var railY = (Height - railHeight) / 2;
            var rightX = Width - Gutter - PlateWidth;
            AddRail(Gutter, railY, railHeight);
            AddRail(rightX, railY, railHeight);
            var order = Enumerable.Range(0, rows).OrderBy(row => Math.Abs(row - (rows - 1) / 2.0)).ToArray();
            for (var index = 0; index < formats.Count; index++)
            {
                var format = formats[index];
                var x = (index % 2 == 0) == opensRight ? Gutter : rightX;
                var rowY = railY + Inset + order[index / 2] * (SlotHeight + SlotGap);
                AddFormat(format, new Rect(x + Inset, rowY, PlateWidth - 2 * Inset, SlotHeight));
            }
        }

        var hubWidth = rows == 0 ? 164 : HubWidth;
        var hubX = centerX - hubWidth / 2;
        var hub = Plate(hubWidth, HubHeight, View.Resource("OrbitSurface"));
        var hubContent = new Grid { Margin = new Thickness(9, 10, 9, 8) };
        hubContent.RowDefinitions.Add(new RowDefinition { Height = new GridLength(39) });
        hubContent.RowDefinitions.Add(new RowDefinition { Height = new GridLength(28) });
        hubContent.RowDefinitions.Add(new RowDefinition { Height = new GridLength(17) });
        hubContent.RowDefinitions.Add(new RowDefinition { Height = new GridLength(14) });
        sourceBadge = named
            ? FormatVisuals.Badge(Formats.Extension(files[0]), 36)
            : new Border
            {
                Width = 36, Height = 36, CornerRadius = new CornerRadius(12), Background = View.Resource("AccentSurface"),
                Child = FormatVisuals.Glyph("StackIcon", View.Resource("AccentInk"), 19)
            };
        sourceBadge.HorizontalAlignment = HorizontalAlignment.Center;
        sourceBadge.VerticalAlignment = VerticalAlignment.Center;
        hubContent.Children.Add(sourceBadge);
        sourceLabel = FormatVisuals.Text(extension, 18, FontWeights.Bold, View.Resource("Ink"));
        sourceLabel.VerticalAlignment = VerticalAlignment.Center;
        sourceLabel.HorizontalAlignment = HorizontalAlignment.Center;
        Grid.SetRow(sourceLabel, 1);
        hubContent.Children.Add(sourceLabel);
        var fileText = FormatVisuals.Text(
            rows == 0 ? engineMissing ? "변환 엔진 필요" : "공통 형식 없음"
                : named ? Path.GetFileNameWithoutExtension(files[0]) : $"{files.Count}개 파일",
            10.5, FontWeights.Medium, View.Resource("Muted"));
        fileText.TextAlignment = TextAlignment.Center;
        AutomationProperties.SetName(fileText, named ? Path.GetFileName(files[0]) : $"{files.Count}개 파일");
        Grid.SetRow(fileText, 2);
        hubContent.Children.Add(fileText);
        var escape = FormatVisuals.Text("Esc 닫기", 9.5, FontWeights.SemiBold, View.Resource("Muted"));
        escape.HorizontalAlignment = HorizontalAlignment.Center;
        Grid.SetRow(escape, 3);
        hubContent.Children.Add(escape);
        hub.Child = hubContent;
        Place(hub, hubX, hubY);

        var queueBounds = new Rect(centerX - QueueWidth / 2, hubY + HubHeight + 7, QueueWidth, 44);
        AddQueue(queueBounds);
        if (named && Formats.Kind(files[0]) == Family.Image) _ = LoadPreview(files[0]);
    }

    public string? TargetAt(Point position)
    {
        foreach (var (key, tile) in tiles)
        {
            if (tile.Bounds.Contains(position)) return key;
        }
        return null;
    }

    public void Highlight(string? key)
    {
        if (active == key) return;
        if (active is not null) PaintTile(tiles[active], false);
        active = key;
        if (key is not null) PaintTile(tiles[key], true);
        var showingResult = key is not null && key != OpenQueue;
        sourceLabel.Text = showingResult ? $"{extension} → {key!.ToUpperInvariant()}" : extension;
        sourceLabel.FontSize = showingResult ? 12.5 : 18;
        sourceLabel.Foreground = View.Resource(showingResult ? "AccentInk" : "Ink");
    }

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

    private void AddRail(double x, double y, double height)
    {
        Place(Plate(PlateWidth, height, RailFill), x, y);
    }

    private void AddFormat(Format format, Rect bounds)
    {
        var tone = FormatVisuals.For(format.Key);
        var badge = FormatVisuals.Badge(format.Key, 26);
        var label = FormatVisuals.Text(format.Label, 13.5, FontWeights.SemiBold, View.Resource("Ink"));
        label.VerticalAlignment = VerticalAlignment.Center;
        var arrow = FormatVisuals.Glyph("ArrowIcon", View.Resource("OnAccent"), 11);
        arrow.Opacity = 0;
        var row = new Grid { Margin = new Thickness(5, 0, 3, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(11) });
        row.Children.Add(badge);
        Grid.SetColumn(label, 1);
        row.Children.Add(label);
        Grid.SetColumn(arrow, 2);
        row.Children.Add(arrow);
        var border = new Border
        {
            Width = bounds.Width, Height = bounds.Height, CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1), ToolTip = format.Name, Child = row
        };
        AutomationProperties.SetName(border, format.Name);
        var tile = new Tile(bounds, border, badge, label, arrow, tone.Ink);
        tiles.Add(format.Key, tile);
        PaintTile(tile, false);
        Place(border, bounds.X, bounds.Y);
    }

    private void AddQueue(Rect bounds)
    {
        var container = Plate(bounds.Width, bounds.Height, View.Resource("Surface"), small: true);
        var row = new Grid { Margin = new Thickness(11, 4, 9, 3) };
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(13) });
        row.RowDefinitions.Add(new RowDefinition());
        row.RowDefinitions.Add(new RowDefinition { Height = new GridLength(12) });
        var label = FormatVisuals.Text("작업 목록", 11.5, FontWeights.SemiBold, View.Resource("Ink"));
        label.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(label);
        var arrow = FormatVisuals.Glyph("ArrowIcon", View.Resource("AccentInk"), 12);
        Grid.SetColumn(arrow, 1);
        row.Children.Add(arrow);
        var byline = FormatVisuals.Text("Powered By Kixha", 8.5, FontWeights.Medium, View.Resource("Muted"));
        Grid.SetColumnSpan(byline, 2);
        Grid.SetRow(byline, 1);
        row.Children.Add(byline);
        container.Child = row;
        AutomationProperties.SetName(container, "작업 목록으로");
        var tile = new Tile(bounds, container, null, label, arrow, null);
        tiles.Add(OpenQueue, tile);
        Place(container, bounds.X, bounds.Y);
    }

    private static void PaintTile(Tile tile, bool selected)
    {
        if (tile.Badge is null)
        {
            tile.Border.Background = View.Resource(selected ? "AccentSurface" : "Surface");
            tile.Border.BorderBrush = View.Resource(selected ? "Accent" : "Line");
            return;
        }
        tile.Border.Background = View.Resource(selected ? "ActionSurface" : "Raised");
        tile.Border.BorderBrush = View.Resource(selected ? "Accent" : "Line");
        tile.Label.Foreground = View.Resource(selected ? "OnAccent" : "Ink");
        tile.Arrow.Opacity = selected && tile.Label.Text.Length <= 3 ? 1 : 0;
        var tone = FormatVisuals.For(tile.Label.Text);
        tile.Badge.Background = selected ? View.Brush("#30FFFFFF") : tone.Fill;
        ((System.Windows.Shapes.Path)tile.Badge.Child).Stroke = selected ? View.Resource("OnAccent") : tile.IconColor;
    }

    private static Border Plate(double width, double height, Brush background, bool small = false) => new()
    {
        Width = width, Height = height, Background = background, BorderBrush = View.Resource("Line"),
        BorderThickness = new Thickness(1), CornerRadius = small ? new CornerRadius(13) : SurfaceCorners,
        Effect = new DropShadowEffect
        {
            Color = Color.FromRgb(38, 56, 106), Opacity = small ? .20 : .22, BlurRadius = small ? 14 : 22,
            ShadowDepth = small ? 3 : 6, Direction = 270, RenderingBias = RenderingBias.Performance
        }
    };

    private void Place(UIElement item, double x, double y)
    {
        SetLeft(item, x);
        SetTop(item, y);
        Children.Add(item);
    }
}
