using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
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
    private const double CapsuleWidth = 276;
    private const double CapsuleHeight = 57;
    private static readonly Brush Ink = View.Brush("#F2F2F2");
    private static readonly Brush Dim = View.Brush("#A0A0A0");
    private static readonly Brush Island = IslandSurface();
    private readonly Window target;
    private readonly Window shelf;
    private readonly Grid targetGlyphs;
    private readonly Grid shelfContent = new();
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
    private int selected;

    public TextShelf(string folder)
    {
        storePath = Path.Combine(folder, "text-shelf.json");
        saved = Read();
        target = CreateWindow("Morphy 텍스트 저장", false);
        targetGlyphs = new Grid { Background = Brushes.Transparent };
        targetGlyphs.Children.Add(CenteredGlyph("PlusIcon", Dim));
        targetGlyphs.Children.Add(CenteredGlyph("CheckIcon", Ink));
        targetGlyphs.Children[1].Visibility = Visibility.Collapsed;
        target.Content = Frame(targetGlyphs);
        target.AllowDrop = true;
        target.PreviewDragEnter += PreviewTarget;
        target.PreviewDragOver += PreviewTarget;
        target.PreviewDrop += SaveDrop;
        target.PreviewDragLeave += (_, _) => SetTargetState(false);

        shelf = CreateWindow("Morphy 텍스트 보관함", true);
        shelf.Content = Frame(shelfContent);
        shelf.PreviewKeyDown += (_, e) =>
        {
            switch (e.Key)
            {
                case Key.Escape: shelf.Hide(); break;
                case Key.Left: Navigate(-1); break;
                case Key.Right: Navigate(1); break;
                default: return;
            }
            e.Handled = true;
        };
        shelf.PreviewMouseWheel += (_, e) =>
        {
            if (saved.Count < 2 || e.Delta == 0) return;
            Navigate(-Math.Sign(e.Delta));
            e.Handled = true;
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
        target.Hide();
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

    private static Window CreateWindow(string title, bool activate) => new()
    {
        Title = title, Width = CapsuleWidth, Height = CapsuleHeight, WindowStyle = WindowStyle.None,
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

    private static Border Frame(UIElement content) => new()
    {
        Background = Island,
        CornerRadius = new CornerRadius(22.5),
        Child = content, Margin = new Thickness(5, 2, 5, 10),
        Effect = new DropShadowEffect { Color = Colors.Black, BlurRadius = 13, ShadowDepth = 4, Opacity = .36, Direction = 270 }
    };

    private static Brush IslandSurface()
    {
        var brush = new LinearGradientBrush { StartPoint = new Point(.5, 0), EndPoint = new Point(.5, 1) };
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(39, 39, 39), 0));
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(21, 21, 21), 1));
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
        targetGlyphs.Children[0].Visibility = Visibility.Visible;
        targetGlyphs.Children[0].Opacity = ready ? 1 : .65;
        targetGlyphs.Children[1].Visibility = Visibility.Collapsed;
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
            confirmationUntil = Environment.TickCount64 + 450;
            targetGlyphs.Children[0].Visibility = Visibility.Collapsed;
            targetGlyphs.Children[1].Visibility = Visibility.Visible;
            shelf.Dispatcher.BeginInvoke(() => { selected = 0; Redraw(); });
        }
        catch (Exception error) when (error is COMException or InvalidOperationException) { e.Effects = DragDropEffects.None; }
    }

    private static System.Windows.Shapes.Path CenteredGlyph(string key, Brush brush)
    {
        var glyph = FormatVisuals.Glyph(key, brush, 15);
        glyph.HorizontalAlignment = HorizontalAlignment.Center;
        glyph.VerticalAlignment = VerticalAlignment.Center;
        return glyph;
    }

    private void Navigate(int steps)
    {
        var next = Math.Clamp(selected + steps, 0, Math.Max(0, saved.Count - 1));
        if (next == selected) return;
        selected = next;
        Redraw();
    }

    private void Redraw()
    {
        shelfContent.Children.Clear();
        if (saved.Count == 0)
        {
            shelfContent.Children.Add(CenteredGlyph("StackIcon", Dim));
            return;
        }

        selected = Math.Clamp(selected, 0, saved.Count - 1);
        var text = saved[selected];
        var preview = text.Trim().ReplaceLineEndings(" ");
        var dock = new DockPanel { Margin = new Thickness(15, 0, 15, 0) };
        if (saved.Count > 1)
        {
            AddArrow(dock, Dock.Left, "M 7,1 L 2,6 L 7,11", "이전 텍스트", -1, selected > 0);
            AddArrow(dock, Dock.Right, "M 2,1 L 7,6 L 2,11", "다음 텍스트", 1, selected < saved.Count - 1);
        }
        var item = new Border
        {
            Background = Brushes.Transparent, Cursor = Cursors.Hand, Padding = new Thickness(5, 0, 5, 0),
            Child = new TextBlock
            {
                Text = preview, Foreground = Ink, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center
            }
        };
        var remove = new MenuItem { Header = "삭제" };
        remove.Click += (_, _) =>
        {
            if (Save(saved.Where(value => value != text).ToArray())) Redraw();
        };
        item.ContextMenu = new ContextMenu();
        item.ContextMenu.Items.Add(remove);
        WireDrag(item, text);
        dock.Children.Add(item);
        shelfContent.Children.Add(dock);
    }

    private void AddArrow(DockPanel panel, Dock dock, string path, string name, int step, bool enabled)
    {
        var arrow = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse(path), Stroke = Dim, StrokeThickness = 1.5,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round
        };
        var button = new Button
        {
            Content = arrow, Width = 24, Padding = new Thickness(0), MinHeight = 0,
            Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            ToolTip = name, IsEnabled = enabled, Opacity = enabled ? 1 : .26
        };
        System.Windows.Automation.AutomationProperties.SetName(button, name);
        button.Click += (_, _) => Navigate(step);
        DockPanel.SetDock(button, dock);
        panel.Children.Add(button);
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
