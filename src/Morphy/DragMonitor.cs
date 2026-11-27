using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Morphy;

internal static class DropFiles
{
    public static string[] Get(IDataObject data)
    {
        try
        {
            if (data.GetDataPresent(DataFormats.FileDrop, false) &&
                data.GetData(DataFormats.FileDrop, false) is string[] files)
                return files.Where(Path.IsPathFullyQualified).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }
        catch (Exception error) when (error is COMException or InvalidOperationException) { }
        return [];
    }
}

internal sealed class DragMonitor : IDisposable
{
    private readonly DropPanel panel;
    private readonly DispatcherTimer timer;
    private bool enabled;
    private bool buttonWasDown;
    private bool fromExplorer;
    private bool dismissed;
    private NativeDrag.Point origin;
    private long probeStarted;
    private long releasedAt;

    public DragMonitor(Engines engines, Action<string[], string?> drop)
    {
        panel = new DropPanel(engines, (files, format) =>
        {
            dismissed = true;
            drop(files, format);
        });
        timer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(16) };
        timer.Tick += (_, _) => Poll();
    }

    public bool Enabled
    {
        get => enabled;
        set
        {
            if (enabled == value) return;
            enabled = value;
            if (value)
            {
                buttonWasDown = NativeDrag.KeyDown(0x01);
                fromExplorer = false;
                timer.Start();
            }
            else
            {
                timer.Stop();
                panel.Reset();
            }
        }
    }

    private void Poll()
    {
        var now = Environment.TickCount64;
        var left = NativeDrag.KeyDown(0x01);
        if (!left)
        {
            if (buttonWasDown)
            {
                releasedAt = now;
                buttonWasDown = false;
                fromExplorer = false;
            }
            if (panel.IsVisible && now - releasedAt >= 125) panel.Reset();
            return;
        }
        if (!NativeDrag.GetCursorPos(out var cursor)) return;
        if (!buttonWasDown)
        {
            panel.Reset();
            buttonWasDown = true;
            origin = cursor;
            fromExplorer = NativeDrag.IsExplorer(cursor);
            dismissed = false;
            probeStarted = 0;
        }
        if (!fromExplorer || dismissed) return;
        if (NativeDrag.KeyDown(0x1B))
        {
            panel.Reset();
            dismissed = true;
            return;
        }
        if (panel.HasFiles) return;
        if (!NativeDrag.KeyDown(0x11))
        {
            if (panel.IsVisible) panel.Reset();
            probeStarted = 0;
            return;
        }
        var threshold = Math.Max(10, NativeDrag.DragThreshold);
        if (Math.Abs(cursor.X - origin.X) < threshold && Math.Abs(cursor.Y - origin.Y) < threshold) return;
        if (probeStarted == 0) probeStarted = now;
        if (now - probeStarted > 1250)
        {
            panel.Reset();
            dismissed = true;
            return;
        }
        panel.ProbeAt(cursor);
    }

    public void Dispose()
    {
        timer.Stop();
        panel.Close();
    }
}

internal sealed class DropPanel : Window
{
    private const double PanelWidth = 320;
    private const string OpenQueue = "#queue";
    private readonly Action<string[], string?> onDrop;
    private readonly Engines engines;
    private readonly Grid surface = new() { Background = View.Brush("#02000000") };
    private readonly nint handle;
    private readonly Dictionary<string, Border> targets = new();
    private string[] files = [];
    private string? highlighted;
    private NativeDrag.Point anchor;
    private NativeDrag.Point lastProbe;
    private bool moved;
    private int stateVersion;

    public bool HasFiles => files.Length > 0;

    public DropPanel(Engines engines, Action<string[], string?> onDrop)
    {
        this.engines = engines;
        this.onDrop = onDrop;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI, Malgun Gothic");
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Width = 84;
        Height = 84;
        AllowDrop = true;
        UseLayoutRounding = true;
        Content = surface;
        PreviewDragEnter += Track;
        PreviewDragOver += Track;
        PreviewDragLeave += (_, _) => Highlight(null);
        PreviewDrop += Accept;
        handle = new WindowInteropHelper(this).EnsureHandle();
        HwndSource.FromHwnd(handle)?.AddHook(NoActivate);
    }

    private static nint NoActivate(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message != 0x0021) return 0;
        handled = true;
        return 3;
    }

    public void ProbeAt(NativeDrag.Point cursor)
    {
        if (HasFiles) return;
        if (IsVisible && Math.Abs(cursor.X - lastProbe.X) < 20 && Math.Abs(cursor.Y - lastProbe.Y) < 20) return;
        lastProbe = cursor;
        if (!IsVisible)
        {
            Width = Height = 84;
            NativeDrag.Place(handle, cursor.X - 42, cursor.Y - 42, 84, 84);
            Show();
        }
        NativeDrag.Place(handle, cursor.X - 42, cursor.Y - 42, 84, 84);
    }

    public void Reset()
    {
        stateVersion++;
        if (IsVisible) Hide();
        surface.Children.Clear();
        files = [];
        targets.Clear();
        Highlight(null);
        moved = false;
    }

    private void Track(object sender, DragEventArgs e)
    {
        e.Effects = DragDropEffects.None;
        e.Handled = true;
        if (!HasFiles)
        {
            var paths = DropFiles.Get(e.Data);
            if (paths.Length == 0 || !NativeDrag.GetCursorPos(out anchor)) return;
            files = paths;
            var version = stateVersion;
            Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
            {
                if (version == stateVersion && HasFiles && IsVisible) Present();
            });
            return;
        }
        var target = GetTarget(e);
        Highlight(target);
        if (target is not null && e.AllowedEffects.HasFlag(DragDropEffects.Copy)) e.Effects = DragDropEffects.Copy;
    }

    private void Accept(object sender, DragEventArgs e)
    {
        var target = GetTarget(e);
        var paths = files;
        e.Handled = true;
        e.Effects = target is not null && e.AllowedEffects.HasFlag(DragDropEffects.Copy) ? DragDropEffects.Copy : DragDropEffects.None;
        Reset();
        if (e.Effects == DragDropEffects.Copy)
            Dispatcher.BeginInvoke(DispatcherPriority.Normal, () => onDrop(paths, target == OpenQueue ? null : target));
    }

    private string? GetTarget(DragEventArgs args)
    {
        if (!moved && NativeDrag.GetCursorPos(out var cursor))
            moved = Math.Abs(cursor.X - anchor.X) >= 13 || Math.Abs(cursor.Y - anchor.Y) >= 13;
        if (!moved) return null;
        DependencyObject? hit = surface.InputHitTest(args.GetPosition(surface)) as DependencyObject;
        while (hit is FrameworkElement element)
        {
            if (element.Tag is string key && targets.ContainsKey(key)) return key;
            hit = VisualTreeHelper.GetParent(element);
        }
        return null;
    }

    private void Present()
    {
        var formats = Formats.Common(files, engines);
        var header = new Grid { Height = 43, Margin = new Thickness(0, 0, 0, 9) };
        var headerText = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(44, 0, 0, 0) };
        headerText.Children.Add(new TextBlock
        {
            Text = "빠른 변환", FontSize = 14, FontWeight = FontWeights.Bold, Foreground = View.Resource("NightText")
        });
        headerText.Children.Add(new TextBlock
        {
            Text = files.Length == 1 ? Path.GetFileName(files[0]) : $"{files.Length}개 파일", FontSize = 11,
            Foreground = View.Resource("NightMuted"), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 3, 0, 0)
        });
        header.Children.Add(headerText);
        var icon = new System.Windows.Shapes.Path
        {
            Data = (Geometry)App.Instance.FindResource("SwitchIcon"), Stroke = View.Resource("OnAccent"), StrokeThickness = 1.65,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            Width = 17, Height = 17, Stretch = Stretch.Uniform
        };
        header.Children.Add(new Border
        {
            Width = 33, Height = 33, CornerRadius = new CornerRadius(8), Background = View.Resource("Accent"),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Child = icon
        });

        var stack = new StackPanel();
        stack.Children.Add(header);
        if (formats.Length > 0)
        {
            var cells = new UniformGrid { Columns = 4, Margin = new Thickness(-2, 0, -2, 7) };
            foreach (var format in formats)
                cells.Children.Add(CreateTarget(format.Key, format.Label, format.Name, isFormat: true));
            stack.Children.Add(cells);
        }
        else
        {
            stack.Children.Add(new TextBlock
            {
                Text = Formats.Common(files, engines, onlyReady: false).Length > 0 ? "변환 엔진이 필요합니다" : "공통 변환 형식이 없습니다",
                Foreground = View.Resource("NightMuted"), FontSize = 12, Margin = new Thickness(1, 0, 0, 10)
            });
        }
        var footer = new Grid { Height = 36 };
        var queueTarget = CreateTarget(OpenQueue, "작업 목록으로", null, isFormat: false);
        queueTarget.Width = 132;
        queueTarget.HorizontalAlignment = HorizontalAlignment.Left;
        footer.Children.Add(queueTarget);
        footer.Children.Add(new TextBlock
        {
            Text = "Powered By Kixha", Foreground = View.Resource("NightMuted"), FontSize = 10,
            Margin = new Thickness(0, 0, 1, 3), HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom
        });
        stack.Children.Add(footer);
        surface.Children.Clear();
        surface.Children.Add(new Border
        {
            Background = View.Resource("Night"), BorderBrush = View.Resource("NightLine"),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14), Padding = new Thickness(13, 10, 13, 10),
            Child = stack
        });
        var rows = (formats.Length + 3) / 4;
        var height = 10 + 43 + 9 + (rows == 0 ? 27 : rows * 44 + 7) + 36 + 10 + 2;
        Width = PanelWidth;
        Height = height;
        var area = NativeDrag.WorkArea(anchor, out var scale);
        var widthPx = (int)Math.Ceiling(PanelWidth * scale);
        var heightPx = (int)Math.Ceiling(height * scale);
        var left = Math.Clamp(anchor.X - (int)(33 * scale), area.Left, Math.Max(area.Left, area.Right - widthPx));
        var preferredTop = anchor.Y - (int)(25 * scale);
        if (preferredTop + heightPx > area.Bottom && anchor.Y - heightPx + (int)(23 * scale) >= area.Top)
            preferredTop = anchor.Y - heightPx + (int)(23 * scale);
        var top = Math.Clamp(preferredTop, area.Top, Math.Max(area.Top, area.Bottom - heightPx));
        NativeDrag.Place(handle, left, top, widthPx, heightPx);
    }

    private Border CreateTarget(string key, string label, string? tooltip, bool isFormat)
    {
        var text = new TextBlock
        {
            Text = label, FontSize = isFormat ? 13 : 12, FontWeight = FontWeights.SemiBold,
            Foreground = View.Resource("NightText"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };
        var tile = new Border
        {
            Tag = key, CornerRadius = new CornerRadius(7), Height = isFormat ? 40 : 36,
            Margin = isFormat ? new Thickness(2) : new Thickness(0),
            Background = View.Resource(isFormat ? "Raised" : "Night"), BorderBrush = View.Resource("NightLine"),
            BorderThickness = new Thickness(1), ToolTip = tooltip
        };
        if (isFormat) tile.Child = text;
        else
        {
            var content = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            content.Children.Add(text);
            content.Children.Add(new System.Windows.Shapes.Path
            {
                Data = (Geometry)App.Instance.FindResource("ArrowIcon"), Stroke = View.Resource("NightMuted"),
                StrokeThickness = 1.5, Width = 12, Height = 12, Stretch = Stretch.Uniform,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(7, 0, 0, 0)
            });
            tile.Child = content;
        }
        System.Windows.Automation.AutomationProperties.SetName(tile, label);
        targets[key] = tile;
        return tile;
    }

    private void Highlight(string? key)
    {
        if (highlighted == key) return;
        if (highlighted is not null && targets.TryGetValue(highlighted, out var old))
        {
            PaintTarget(old, highlighted, false);
        }
        highlighted = key;
        if (key is null || !targets.TryGetValue(key, out var next)) return;
        PaintTarget(next, key, true);
    }

    private static void PaintTarget(Border target, string key, bool active)
    {
        target.Background = View.Resource(active ? "Accent" : key == OpenQueue ? "Night" : "Raised");
        target.BorderBrush = View.Resource(active ? "Accent" : "NightLine");
        var text = target.Child as TextBlock ?? (TextBlock)((StackPanel)target.Child).Children[0];
        text.Foreground = View.Resource(active ? "OnAccent" : "NightText");
        if (target.Child is StackPanel content && content.Children[1] is System.Windows.Shapes.Path arrow)
            arrow.Stroke = View.Resource(active ? "OnAccent" : "NightMuted");
    }
}

internal static class NativeDrag
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)]
    internal struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { public uint Size; public Rect Monitor, Work; public uint Flags; }

    [DllImport("user32.dll")]
    internal static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")]
    private static extern nint WindowFromPoint(Point point);
    [DllImport("user32.dll")]
    private static extern nint GetAncestor(nint window, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(nint window, StringBuilder name, int length);
    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")]
    private static extern nint MonitorFromPoint(Point point, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(nint monitor, int type, out uint x, out uint y);
    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);

    internal static bool KeyDown(int key) => (GetAsyncKeyState(key) & 0x8000) != 0;
    internal static int DragThreshold => Math.Max(GetSystemMetrics(68), GetSystemMetrics(69));
    internal static bool IsExplorer(Point cursor)
    {
        var window = GetAncestor(WindowFromPoint(cursor), 2);
        var name = new StringBuilder(64);
        GetClassName(window, name, name.Capacity);
        return name.ToString() is "CabinetWClass" or "ExploreWClass" or "Progman" or "WorkerW";
    }

    internal static Rect WorkArea(Point point, out double scale)
    {
        var monitor = MonitorFromPoint(point, 2);
        var info = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
        scale = GetDpiForMonitor(monitor, 0, out var x, out _) == 0 ? x / 96.0 : 1;
        if (!GetMonitorInfo(monitor, ref info))
            return new Rect { Left = point.X - 360, Top = point.Y - 300, Right = point.X + 360, Bottom = point.Y + 300 };
        return info.Work;
    }

    internal static void Place(nint window, int x, int y, int width, int height) =>
        SetWindowPos(window, new nint(-1), x, y, width, height, 0x0010 | 0x0200);

}
