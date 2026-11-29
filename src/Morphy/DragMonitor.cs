using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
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

    public DragMonitor(Engines engines, Action<string[], string> drop)
    {
        panel = new DropPanel(engines, (files, format) =>
        {
            dismissed = true;
            drop(files, format);
        }, dragAllowed: () => !dismissed && ModifierHeld);
        timer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(16) };
        timer.Tick += (_, _) => Poll();
    }

    public bool RequireAlt { get; set; }
    private bool ModifierHeld => NativeDrag.KeyDown(0x11) && (!RequireAlt || NativeDrag.KeyDown(0x12));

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
        if (!ModifierHeld)
        {
            if (panel.HasFiles) dismissed = true;
            if (panel.IsVisible) panel.Reset();
            probeStarted = 0;
            return;
        }
        if (panel.HasFiles) return;
        var threshold = Math.Max(10, NativeDrag.DragThreshold);
        if (Math.Abs(cursor.X - origin.X) < threshold && Math.Abs(cursor.Y - origin.Y) < threshold) return;
        if (probeStarted == 0) probeStarted = now;
        if (now - probeStarted > 1250)
        {
            panel.Reset();
            dismissed = true;
            return;
        }
        panel.ProbeAt(cursor, origin);
    }

    public void Dispose()
    {
        timer.Stop();
        panel.Close();
    }
}

internal sealed class DropPanel : Window
{
    private readonly Action<string[], string> onDrop;
    private readonly Engines engines;
    private readonly Func<bool>? dragAllowed;
    private readonly Grid surface = new() { Background = View.Brush("#02000000") };
    private readonly nint handle;
    private QuickConvertView? view;
    private string[] files = [];
    private int movementThreshold;
    private NativeDrag.Point anchor;
    private NativeDrag.Point source;
    private NativeDrag.Point lastProbe;
    private bool moved;
    private int stateVersion;
    private Format[] targets = [];
    private int keyboardIndex = -1;

    public bool HasFiles => files.Length > 0;

    public DropPanel(Engines engines, Action<string[], string> onDrop, bool clickable = false, Func<bool>? dragAllowed = null)
    {
        this.engines = engines;
        this.onDrop = onDrop;
        this.dragAllowed = dragAllowed;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI, Malgun Gothic");
        ShowInTaskbar = false;
        ShowActivated = clickable;
        Topmost = true;
        Width = 84;
        Height = 84;
        AllowDrop = !clickable;
        UseLayoutRounding = true;
        Content = surface;
        PreviewDragEnter += Track;
        PreviewDragOver += Track;
        PreviewDragLeave += (_, _) => view?.Highlight(null);
        PreviewDrop += Accept;
        handle = new WindowInteropHelper(this).EnsureHandle();
        if (clickable)
        {
            Title = "Morphy 파일 변환";
            Deactivated += (_, _) => Reset();
            PreviewKeyDown += HandleContextKey;
            MouseMove += (_, e) =>
            {
                if (view is not { } current) return;
                var key = current.TargetAt(e.GetPosition(current));
                keyboardIndex = Array.FindIndex(targets, target => target.Key == key);
                current.Highlight(key);
            };
            MouseLeave += (_, _) =>
            {
                keyboardIndex = -1;
                view?.Highlight(null);
            };
            PreviewMouseLeftButtonUp += (_, e) =>
            {
                if (view is null || view.TargetAt(e.GetPosition(view)) is not { } format) return;
                ConvertSelected(format);
            };
        }
        else HwndSource.FromHwnd(handle)?.AddHook(NoActivate);
    }

    private void HandleContextKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Reset();
            e.Handled = true;
            return;
        }
        if (targets.Length == 0) return;
        var step = e.Key switch
        {
            Key.Right or Key.Down => 1,
            Key.Left or Key.Up => -1,
            Key.Tab => Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? -1 : 1,
            _ => 0
        };
        if (step != 0)
        {
            keyboardIndex = keyboardIndex < 0 ? (step > 0 ? 0 : targets.Length - 1)
                : (keyboardIndex + step + targets.Length) % targets.Length;
            view?.Highlight(targets[keyboardIndex].Key);
            e.Handled = true;
        }
        else if ((e.Key is Key.Enter or Key.Space) && keyboardIndex >= 0)
        {
            ConvertSelected(targets[keyboardIndex].Key);
            e.Handled = true;
        }
    }

    private void ConvertSelected(string format)
    {
        var paths = files;
        Reset();
        onDrop(paths, format);
    }

    public void SelectFile(string path)
    {
        if (!NativeDrag.GetCursorPos(out var cursor)) return;
        Reset();
        files = [path];
        source = anchor = cursor;
        Present();
        if (!HasFiles) return;
        Show();
        Activate();
        Focus();
    }

    private static nint NoActivate(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message != 0x0021) return 0;
        handled = true;
        return 3;
    }

    public void ProbeAt(NativeDrag.Point cursor, NativeDrag.Point source)
    {
        if (HasFiles) return;
        this.source = source;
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
        targets = [];
        keyboardIndex = -1;
        view = null;
        moved = false;
    }

    private void Track(object sender, DragEventArgs e)
    {
        e.Effects = DragDropEffects.None;
        e.Handled = true;
        if (!CanAcceptDrag(e)) return;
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
        view?.Highlight(target);
        if (target is not null && e.AllowedEffects.HasFlag(DragDropEffects.Copy)) e.Effects = DragDropEffects.Copy;
    }

    private void Accept(object sender, DragEventArgs e)
    {
        var target = CanAcceptDrag(e) ? GetTarget(e) : null;
        var paths = files;
        e.Handled = true;
        e.Effects = target is not null && e.AllowedEffects.HasFlag(DragDropEffects.Copy) ? DragDropEffects.Copy : DragDropEffects.None;
        Reset();
        if (e.Effects == DragDropEffects.Copy && target is not null)
            Dispatcher.BeginInvoke(DispatcherPriority.Normal, () => onDrop(paths, target));
    }

    private bool CanAcceptDrag(DragEventArgs args) =>
        args.KeyStates.HasFlag(DragDropKeyStates.ControlKey) && (dragAllowed?.Invoke() ?? true)
        && !NativeDrag.KeyDown(0x1B);

    private string? GetTarget(DragEventArgs args)
    {
        if (view is null || !NativeDrag.GetCursorPos(out var cursor)) return null;
        var target = view.TargetAt(args.GetPosition(view));
        if (!moved)
        {
            var distance = Math.Max(Math.Abs(cursor.X - anchor.X), Math.Abs(cursor.Y - anchor.Y));
            moved = distance >= movementThreshold;
        }
        return moved ? target : null;
    }

    private void Present()
    {
        var formats = Formats.Common(files, engines);
        targets = formats;
        var engineMissing = formats.Length == 0 && Formats.Common(files, engines, onlyReady: false).Length > 0;
        var area = NativeDrag.WorkArea(anchor, out var displayScale);
        var naturalSize = QuickConvertView.NaturalSize(formats.Length);
        var nearby = Math.Abs(source.X - anchor.X) <= 138 * displayScale && Math.Abs(source.Y - anchor.Y) <= 86 * displayScale;
        // Keep the drop targets beyond both the drag image and the source item when they are close.
        var gap = (int)Math.Min(62 * displayScale, (area.Right - area.Left) / 8.0);
        var rightStart = Math.Clamp((nearby ? Math.Max(anchor.X, source.X) : anchor.X) + gap, area.Left, area.Right);
        var leftEnd = Math.Clamp((nearby ? Math.Min(anchor.X, source.X) : anchor.X) - gap, area.Left, area.Right);
        var rightSpace = area.Right - rightStart;
        var leftSpace = leftEnd - area.Left;
        var opensRight = rightSpace >= naturalSize.Width * displayScale || rightSpace >= leftSpace;
        var sideSpace = opensRight ? rightSpace : leftSpace;
        var fit = Math.Min(1, Math.Min(sideSpace / (naturalSize.Width * displayScale),
            (area.Bottom - area.Top) / (naturalSize.Height * displayScale)));
        if (fit <= 0)
        {
            Reset();
            return;
        }
        view = new QuickConvertView(files, formats, engineMissing, opensRight);
        surface.Children.Clear();
        surface.Children.Add(view);
        view.HorizontalAlignment = HorizontalAlignment.Left;
        view.VerticalAlignment = VerticalAlignment.Top;
        if (fit < 1) view.LayoutTransform = new ScaleTransform(fit, fit);
        Width = view.Width * fit;
        Height = view.Height * fit;
        var scale = displayScale * fit;
        var widthPx = Math.Min(sideSpace, (int)Math.Ceiling(view.Width * scale));
        var heightPx = Math.Min(area.Bottom - area.Top, (int)Math.Ceiling(view.Height * scale));
        var left = opensRight ? rightStart : leftEnd - widthPx;
        var top = Math.Clamp(anchor.Y - (int)Math.Round(view.AnchorY * scale), area.Top, area.Bottom - heightPx);
        NativeDrag.Place(handle, left, top, widthPx, heightPx);
        movementThreshold = Math.Max(10, (int)Math.Round(12 * displayScale));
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
