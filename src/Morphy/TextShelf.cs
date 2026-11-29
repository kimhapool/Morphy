using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace Morphy;

internal sealed class TextShelf : IDisposable
{
    private const int HotkeyId = 0x4D57;
    private static readonly Brush Ink = View.Brush("#F2F5FB");
    private static readonly Brush Dim = View.Brush("#A9B4C7");
    private static readonly Brush Sky = View.Brush("#90BAFF");
    private static readonly Brush Rim = View.Brush("#404955");
    private static readonly Brush CardRim = View.Brush("#354359");
    private static readonly Brush Island = IslandSurface();
    private readonly Window target;
    private readonly Window shelf;
    private readonly StackPanel entries = new() { Orientation = Orientation.Horizontal };
    private readonly TextBlock targetLabel;
    private readonly Border targetFrame;
    private readonly TextBlock count = new() { Foreground = Dim, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
    private readonly ScrollViewer scroll = new()
    {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
        VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
    };
    private StackPanel? navigation;
    private readonly List<string> saved;
    private readonly string storePath;
    private readonly DispatcherTimer timer;
    private readonly HwndSource hotkeySource;
    private NativeDrag.Point origin;
    private bool pressed;
    private bool candidate;
    private bool shortcutRegistered;
    private bool outgoingDrag;
    private bool stopped;
    private long releasedAt;
    private long confirmationUntil;

    public TextShelf(string folder)
    {
        storePath = Path.Combine(folder, "text-shelf.json");
        saved = Read();
        target = CreateWindow("Morphy 텍스트 저장", 276, 57, false);
        targetLabel = new TextBlock
        {
            Text = "여기에 놓아 텍스트 보관",
            Foreground = Ink, FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        var targetContent = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        var glyph = FormatVisuals.Glyph("PlusIcon", Sky, 15);
        glyph.Margin = new Thickness(0, 0, 8, 0);
        targetContent.Children.Add(glyph);
        targetContent.Children.Add(targetLabel);
        targetFrame = Frame(targetContent, 22, new Thickness(5, 2, 5, 10));
        target.Content = targetFrame;
        target.AllowDrop = true;
        target.PreviewDragEnter += PreviewTarget;
        target.PreviewDragOver += PreviewTarget;
        target.PreviewDrop += SaveDrop;
        target.PreviewDragLeave += (_, _) => SetTargetState(false);

        shelf = CreateWindow("Morphy 텍스트 보관함", 516, 132, true);
        shelf.Content = Frame(BuildShelf(), 35, new Thickness(6, 2, 6, 11));
        shelf.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { shelf.Hide(); e.Handled = true; }
        };
        hotkeySource = HwndSource.FromHwnd(new WindowInteropHelper(shelf).EnsureHandle())!;
        hotkeySource.AddHook(HandleMessage);
        timer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(20) };
        timer.Tick += (_, _) => Poll();
        Redraw();
    }

    public bool SetEnabled(bool enabled)
    {
        if (stopped) return false;
        if (enabled)
        {
            shortcutRegistered = shortcutRegistered || RegisterHotKey(hotkeySource.Handle, HotkeyId, 0x4002, 0x57);
            pressed = NativeDrag.KeyDown(0x01);
            candidate = false;
            timer.Start();
        }
        else
        {
            timer.Stop();
            target.Hide();
            if (shortcutRegistered) UnregisterHotKey(hotkeySource.Handle, HotkeyId);
            shortcutRegistered = false;
        }
        return shortcutRegistered;
    }

    public void Toggle()
    {
        if (stopped || outgoingDrag) return;
        if (shelf.IsVisible) { shelf.Hide(); return; }
        if (!NativeDrag.GetCursorPos(out var cursor)) return;
        var area = NativeDrag.WorkArea(cursor, out var scale);
        shelf.Width = saved.Count switch { 0 or 1 => 340, 2 => 386, _ => 516 };
        PlaceAtTop(shelf, area, scale, 7);
        shelf.Activate();
    }

    private nint HandleMessage(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == 0x0312 && wParam == HotkeyId)
        {
            shelf.Dispatcher.BeginInvoke(Toggle);
            handled = true;
        }
        return 0;
    }

    private void Poll()
    {
        var left = NativeDrag.KeyDown(0x01);
        if (!left)
        {
            if (pressed) releasedAt = Environment.TickCount64;
            pressed = false;
            // OLE may dispatch the final Drop immediately after the button is released.
            var now = Environment.TickCount64;
            if (target.IsVisible && now >= confirmationUntil && now - releasedAt >= 150) target.Hide();
            return;
        }
        if (!NativeDrag.GetCursorPos(out var cursor)) return;
        var area = NativeDrag.WorkArea(cursor, out var scale);
        var center = area.Left + (area.Right - area.Left) / 2;
        var nearTop = Math.Abs(cursor.X - center) <= 135 * scale
            && cursor.Y >= area.Top && cursor.Y <= area.Top + 95 * scale;
        if (!pressed)
        {
            origin = cursor;
            candidate = !nearTop && !NativeDrag.IsExplorer(cursor) && !outgoingDrag;
            if (confirmationUntil != 0)
            {
                confirmationUntil = 0;
                SetTargetState(false);
            }
        }
        pressed = true;
        var moved = Math.Abs(cursor.X - origin.X) >= NativeDrag.DragThreshold
            || Math.Abs(cursor.Y - origin.Y) >= NativeDrag.DragThreshold;
        if (candidate && moved && nearTop && NativeDrag.KeyDown(0x11))
        {
            if (!target.IsVisible)
            {
                SetTargetState(false);
                PlaceAtTop(target, area, scale, 7);
            }
        }
        else if (target.IsVisible)
        {
            target.Hide();
        }
    }

    private static Window CreateWindow(string title, double width, double height, bool activate) => new()
    {
        Title = title, Width = width, Height = height, WindowStyle = WindowStyle.None,
        ResizeMode = ResizeMode.NoResize, AllowsTransparency = true, Background = Brushes.Transparent,
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI, Malgun Gothic"),
        Topmost = true, ShowInTaskbar = false, ShowActivated = activate, UseLayoutRounding = true
    };

    private static void PlaceAtTop(Window window, NativeDrag.Rect area, double scale, int margin)
    {
        var width = (int)Math.Round(window.Width * scale);
        var height = (int)Math.Round(window.Height * scale);
        var x = area.Left + (area.Right - area.Left - width) / 2;
        var y = area.Top + (int)Math.Round(margin * scale);
        var handle = new WindowInteropHelper(window).EnsureHandle();
        NativeDrag.Place(handle, x, y, width, height);
        window.Show();
    }

    private static Border Frame(UIElement content, double radius, Thickness margin) => new()
    {
        Background = Island,
        BorderBrush = Rim, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(radius),
        Child = content, Margin = margin,
        Effect = new DropShadowEffect { Color = Colors.Black, BlurRadius = 17, ShadowDepth = 5, Opacity = .62, Direction = 270 }
    };

    private static Brush IslandSurface()
    {
        var brush = new LinearGradientBrush { StartPoint = new Point(.14, 0), EndPoint = new Point(.72, 1) };
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(31, 40, 55), 0));
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(20, 24, 32), .45));
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(9, 11, 16), 1));
        brush.Freeze();
        return brush;
    }

    private static bool HasText(IDataObject data) => !data.GetDataPresent(DataFormats.FileDrop, false)
        && (data.GetDataPresent(DataFormats.UnicodeText) || data.GetDataPresent(DataFormats.Text));

    private void PreviewTarget(object sender, DragEventArgs e)
    {
        e.Handled = true;
        try
        {
            e.Effects = e.AllowedEffects.HasFlag(DragDropEffects.Copy) && HasText(e.Data)
                ? DragDropEffects.Copy : DragDropEffects.None;
        }
        catch (Exception error) when (error is COMException or InvalidOperationException) { e.Effects = DragDropEffects.None; }
        SetTargetState(e.Effects == DragDropEffects.Copy);
    }

    private void SetTargetState(bool ready)
    {
        if (confirmationUntil > Environment.TickCount64) return;
        targetLabel.Text = "여기에 놓아 텍스트 보관";
        targetLabel.Foreground = ready ? Sky : Ink;
        targetFrame.BorderBrush = ready ? Sky : Rim;
    }

    private void SaveDrop(object sender, DragEventArgs e)
    {
        PreviewTarget(sender, e);
        if (e.Effects != DragDropEffects.Copy) return;
        try
        {
            var text = e.Data.GetData(DataFormats.UnicodeText) as string ?? e.Data.GetData(DataFormats.Text) as string;
            if (string.IsNullOrEmpty(text)) { e.Effects = DragDropEffects.None; return; }
            var updated = saved.Where(item => item != text).Prepend(text).ToArray();
            if (!Save(updated)) { e.Effects = DragDropEffects.None; return; }
            candidate = false;
            confirmationUntil = Environment.TickCount64 + 620;
            targetLabel.Text = "텍스트 보관됨";
            targetLabel.Foreground = Sky;
            targetFrame.BorderBrush = Sky;
            shelf.Dispatcher.BeginInvoke(Redraw);
        }
        catch (Exception error) when (error is COMException or InvalidOperationException) { e.Effects = DragDropEffects.None; }
    }

    private Grid BuildShelf()
    {
        var layout = new Grid { Margin = new Thickness(19, 11, 19, 13) };
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition());
        var header = new DockPanel { LastChildFill = false, Margin = new Thickness(1, 0, 1, 8) };
        var stack = FormatVisuals.Glyph("StackIcon", Sky, 15);
        stack.Margin = new Thickness(0, 0, 8, 0);
        header.Children.Add(stack);
        header.Children.Add(new TextBlock { Text = "텍스트 보관함", Foreground = Ink, FontSize = 14, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        count.Margin = new Thickness(8, 0, 0, 0);
        header.Children.Add(count);
        var close = Control("×", "보관함 닫기", shelf.Hide);
        DockPanel.SetDock(close, Dock.Right);
        header.Children.Add(close);
        navigation = new StackPanel { Orientation = Orientation.Horizontal };
        navigation.Children.Add(Control("‹", "이전 텍스트", () => scroll.ScrollToHorizontalOffset(scroll.HorizontalOffset - 148)));
        navigation.Children.Add(Control("›", "다음 텍스트", () => scroll.ScrollToHorizontalOffset(scroll.HorizontalOffset + 148)));
        DockPanel.SetDock(navigation, Dock.Right);
        header.Children.Add(navigation);
        layout.Children.Add(header);
        scroll.Content = entries;
        scroll.PreviewMouseWheel += (_, e) =>
        {
            if (scroll.ScrollableWidth <= 0) return;
            scroll.ScrollToHorizontalOffset(scroll.HorizontalOffset - Math.Sign(e.Delta) * 148);
            e.Handled = true;
        };
        Grid.SetRow(scroll, 1);
        layout.Children.Add(scroll);
        return layout;
    }

    private static Button Control(string icon, string name, Action action)
    {
        var button = View.Button(icon, action);
        button.Width = 26;
        button.Height = button.MinHeight = 25;
        button.Padding = new Thickness(0);
        button.Content = new TextBlock { Text = icon, FontSize = 15, Foreground = Dim };
        button.Background = View.Brush("#232B37");
        button.BorderBrush = View.Brush("#384252");
        button.Foreground = Ink;
        button.Margin = new Thickness(3, 0, 0, 0);
        AutomationProperties.SetName(button, name);
        return button;
    }

    private void Redraw()
    {
        entries.Children.Clear();
        count.Text = saved.Count.ToString();
        if (navigation is not null) navigation.Visibility = saved.Count > 3 ? Visibility.Visible : Visibility.Collapsed;
        if (saved.Count == 0)
            entries.Children.Add(new TextBlock { Text = "보관한 텍스트가 없습니다.", Foreground = Dim, VerticalAlignment = VerticalAlignment.Center, FontSize = 13 });
        foreach (var text in saved)
        {
            var row = new Grid { Width = saved.Count == 1 ? 277 : 143, Height = 57, Margin = new Thickness(0, 0, 7, 0) };
            var preview = text.Length > 240 ? text[..240] + "…" : text;
            var card = new Border
            {
                Background = View.Brush("#1D2635"), BorderBrush = CardRim, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(14), Padding = new Thickness(10, 8, 28, 8), Cursor = Cursors.Hand,
                ToolTip = preview,
                Child = new TextBlock { Text = preview, Foreground = Ink, FontSize = 12, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, MaxHeight = 36, VerticalAlignment = VerticalAlignment.Center }
            };
            card.MouseEnter += (_, _) => card.BorderBrush = Sky;
            card.MouseLeave += (_, _) => card.BorderBrush = CardRim;
            WireDrag(card, text);
            row.Children.Add(card);
            var remove = Control("×", "텍스트 삭제", () =>
            {
                if (Save(saved.Where(item => item != text).ToArray())) Redraw();
            });
            remove.Width = 21;
            remove.Height = remove.MinHeight = 21;
            remove.HorizontalAlignment = HorizontalAlignment.Right;
            remove.VerticalAlignment = VerticalAlignment.Center;
            remove.Margin = new Thickness(0, 0, 6, 0);
            row.Children.Add(remove);
            entries.Children.Add(row);
        }
    }

    private void WireDrag(Border card, string text)
    {
        Point? start = null;
        card.MouseLeftButtonDown += (_, e) => { start = e.GetPosition(card); card.CaptureMouse(); };
        card.MouseLeftButtonUp += (_, _) => { start = null; card.ReleaseMouseCapture(); };
        card.MouseMove += (_, e) =>
        {
            if (start is not { } point || e.LeftButton != MouseButtonState.Pressed) return;
            var position = e.GetPosition(card);
            if (Math.Abs(position.X - point.X) < SystemParameters.MinimumHorizontalDragDistance
                && Math.Abs(position.Y - point.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            start = null;
            card.ReleaseMouseCapture();
            var data = new DataObject(DataFormats.UnicodeText, text);
            outgoingDrag = true;
            try { DragDrop.DoDragDrop(card, data, DragDropEffects.Copy); }
            finally { outgoingDrag = false; }
        };
    }

    private List<string> Read()
    {
        try
        {
            return File.Exists(storePath)
                ? (JsonSerializer.Deserialize<List<string>>(File.ReadAllText(storePath)) ?? []).Where(text => !string.IsNullOrEmpty(text)).ToList()
                : [];
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return []; }
    }

    private bool Save(string[] updated)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(storePath)!);
            var temp = storePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(updated));
            File.Move(temp, storePath, overwrite: true);
            saved.Clear();
            saved.AddRange(updated);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    public void Dispose()
    {
        SetEnabled(false);
        stopped = true;
        hotkeySource.RemoveHook(HandleMessage);
        target.Close();
        shelf.Close();
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(nint window, int id);
}
