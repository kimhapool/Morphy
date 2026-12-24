using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace Morphy;

internal sealed class TextShelf : IDisposable
{
    private const int HotkeyId = 0x4D57;
    private const double CapsuleWidth = 276;
    private const double CapsuleHeight = 57;
    private static readonly Brush Ink = View.Brush("#F2F7FF");
    private static readonly Brush Dim = View.Brush("#B6C9E2");
    private static readonly Brush Island = IslandSurface();
    private static readonly Brush DropHitBrush = View.Brush("#02000000");
    private readonly Window target;
    private readonly Window shelf;
    private readonly CapsuleMotion targetMotion;
    private readonly CapsuleMotion shelfMotion;
    private readonly Border targetHitArea = new()
    {
        CornerRadius = new CornerRadius(22.5),
        Margin = new Thickness(5, 2, 5, 10),
        Background = DropHitBrush
    };
    private readonly Grid targetGlyphs;
    private readonly Grid shelfContent = new();
    private readonly Border shelfFrame;
    private readonly List<string> saved;
    private readonly string storePath;
    private readonly DispatcherTimer timer;
    private readonly HwndSource hotkeySource;
    private NativeDrag.Point origin;
    private bool pressed;
    private bool candidate;
    private int registeredHotkey;
    private ShelfBinding activeBinding;
    private ContextMenu? shelfMenu;
    private bool watchingShelfClicks;
    private bool shelfDialogOpen;
    private bool outgoingDrag;
    private bool stopped;
    private long releasedAt;
    private long confirmationUntil;
    private int selected;
    private bool storeUnreadable;
    private const int MaxItemLength = 100_000;
    private const int MaxItems = 100;
    private const int MaxStoredCharacters = 1_000_000;

    public TextShelf(string folder)
    {
        storePath = Path.Combine(folder, "text-shelf.json");
        saved = Read();
        target = CreateWindow("Morphy 텍스트 저장", false);
        targetGlyphs = new Grid { Background = Brushes.Transparent };
        targetGlyphs.Children.Add(CenteredGlyph("PlusIcon", Dim));
        targetGlyphs.Children.Add(CenteredGlyph("CheckIcon", Ink));
        targetGlyphs.Children[1].Visibility = Visibility.Collapsed;
        var targetFrame = Frame(targetGlyphs);
        var targetLayers = new Grid();
        targetLayers.Children.Add(targetHitArea);
        targetLayers.Children.Add(targetFrame);
        target.Content = targetLayers;
        targetMotion = new CapsuleMotion(target, targetFrame, interactive: false);
        target.AllowDrop = true;
        target.PreviewDragEnter += PreviewTarget;
        target.PreviewDragOver += PreviewTarget;
        target.PreviewDrop += SaveDrop;
        target.PreviewDragLeave += (_, _) => SetTargetState(false);

        shelf = CreateWindow("Morphy 텍스트 보관함", true);
        shelfFrame = Frame(shelfContent);
        shelf.Content = shelfFrame;
        shelfMotion = new CapsuleMotion(shelf, shelfFrame, interactive: true);
        shelf.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
            {
                FindText();
                e.Handled = true;
                return;
            }
            switch (e.Key)
            {
                case Key.Escape: CloseShelf(); break;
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
        shelf.Deactivated += (_, _) => shelf.Dispatcher.BeginInvoke(() =>
        {
            if (shelfMotion.IsOpen && !shelf.IsActive && !watchingShelfClicks &&
                !shelfDialogOpen && !outgoingDrag && shelfMenu?.IsOpen != true)
                CloseShelf();
        });
        hotkeySource = HwndSource.FromHwnd(new WindowInteropHelper(shelf).EnsureHandle())!;
        hotkeySource.AddHook(HandleMessage);
        timer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(20) };
        timer.Tick += (_, _) => Poll();
        Redraw();
    }

    public bool SetEnabled(bool enabled, ShelfBinding binding = default)
    {
        if (stopped) return false;
        if (!enabled)
        {
            timer.Stop();
            targetMotion.Close(immediate: true);
            return ChangeHotkey(ShelfBinding.Disabled);
        }
        if (!timer.IsEnabled)
        {
            pressed = NativeDrag.KeyDown(0x01);
            candidate = false;
            timer.Start();
        }
        return ChangeHotkey(binding);
    }

    private bool ChangeHotkey(ShelfBinding binding)
    {
        if (!binding.IsValid) return false;
        if (activeBinding == binding) return true;
        var next = 0;
        if (!binding.IsDisabled)
        {
            next = registeredHotkey == HotkeyId ? HotkeyId + 1 : HotkeyId;
            if (!RegisterHotKey(hotkeySource.Handle, next, binding.Modifiers | 0x4000, binding.Key)) return false;
        }
        if (registeredHotkey != 0) UnregisterHotKey(hotkeySource.Handle, registeredHotkey);
        registeredHotkey = next;
        activeBinding = binding;
        return true;
    }

    public bool Clear()
    {
        if (!Save([], allowUnreadable: true)) return false;
        selected = 0;
        Redraw();
        return true;
    }

    public void Toggle()
    {
        if (stopped || outgoingDrag || shelfDialogOpen) return;
        if (shelfMotion.IsOpen) { CloseShelf(); return; }
        if (!NativeDrag.GetCursorPos(out var cursor)) return;
        var area = NativeDrag.WorkArea(cursor, out var scale);
        targetMotion.Close(immediate: true);
        shelfMotion.Open(area, scale);
        watchingShelfClicks = ShelfPointerInput.Start(hotkeySource.Handle);
        shelf.Activate();
    }

    private void StopWatchingShelfClicks()
    {
        if (!watchingShelfClicks) return;
        ShelfPointerInput.Stop();
        watchingShelfClicks = false;
    }

    private void CloseShelf(bool immediate = false)
    {
        StopWatchingShelfClicks();
        shelfMotion.Close(immediate);
        if (shelfMenu is { IsOpen: true } menu) menu.IsOpen = false;
    }

    private nint HandleMessage(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == 0x0312 && registeredHotkey != 0 && wParam == registeredHotkey)
        {
            shelf.Dispatcher.BeginInvoke(Toggle);
            handled = true;
        }
        else if (message == ShelfPointerInput.Message && watchingShelfClicks && !outgoingDrag &&
            ShelfPointerInput.IsButtonDown(lParam) && NativeDrag.GetCursorPos(out var cursor))
        {
            HandleShelfPress(new Point(cursor.X, cursor.Y));
        }
        return 0;
    }

    private void HandleShelfPress(Point screenPoint)
    {
        if (ContainsPoint(shelfFrame, screenPoint) || ContainsPoint(shelfMenu, screenPoint)) return;
        CloseShelf();
    }

    private static bool ContainsPoint(FrameworkElement? element, Point screenPoint) =>
        element is { IsVisible: true } && PresentationSource.FromVisual(element) is not null &&
        element.InputHitTest(element.PointFromScreen(screenPoint)) is not null;

    private bool? ShowShelfDialog(Func<bool?> show)
    {
        shelfDialogOpen = true;
        StopWatchingShelfClicks();
        try { return show(); }
        finally
        {
            shelfDialogOpen = false;
            if (shelfMotion.IsOpen && !stopped) watchingShelfClicks = ShelfPointerInput.Start(hotkeySource.Handle);
        }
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
            if (targetMotion.IsOpen && now >= confirmationUntil && now - releasedAt >= 150) HideTarget();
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
        if (NativeDrag.KeyDown(0x1B))
        {
            candidate = false;
            if (targetMotion.IsOpen) HideTarget();
            return;
        }
        var moved = Math.Abs(cursor.X - origin.X) >= NativeDrag.DragThreshold
            || Math.Abs(cursor.Y - origin.Y) >= NativeDrag.DragThreshold;
        if (candidate && moved && nearTop && NativeDrag.KeyDown(0x11))
        {
            if (!targetMotion.IsOpen)
            {
                SetTargetState(false);
                targetHitArea.Background = DropHitBrush;
                targetMotion.Open(area, scale);
            }
        }
        else if (targetMotion.IsOpen)
        {
            HideTarget();
        }
    }

    private void HideTarget()
    {
        targetHitArea.Background = Brushes.Transparent;
        targetMotion.Close();
    }

    private static Window CreateWindow(string title, bool activate) => new()
    {
        Title = title, Width = CapsuleWidth, Height = CapsuleHeight, WindowStyle = WindowStyle.None,
        ResizeMode = ResizeMode.NoResize, AllowsTransparency = true, Background = Brushes.Transparent,
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI, Malgun Gothic"),
        Topmost = true, ShowInTaskbar = false, ShowActivated = activate, UseLayoutRounding = true
    };

    private static void PlaceAtTop(Window window, NativeDrag.Rect area, double scale)
    {
        var width = (int)Math.Round(window.Width * scale);
        var height = (int)Math.Round(window.Height * scale);
        var x = area.Left + (area.Right - area.Left - width) / 2;
        var y = area.Top + (int)Math.Round(7 * scale);
        var handle = new WindowInteropHelper(window).EnsureHandle();
        NativeDrag.Place(handle, x, y, width, height);
    }

    private sealed class CapsuleMotion(Window window, Border visual, bool interactive)
    {
        private const double Travel = 30;
        private readonly TranslateTransform offset = new();
        private int revision;

        public bool IsOpen { get; private set; }

        public void Open(NativeDrag.Rect area, double scale)
        {
            IsOpen = true;
            visual.IsHitTestVisible = interactive;
            if (!window.IsVisible)
            {
                visual.RenderTransform = offset;
                SetRestingState(-Travel, 0);
                PlaceAtTop(window, area, scale);
                window.Show();
            }
            else PlaceAtTop(window, area, scale);
            Move(0, 1, 185);
        }

        public void Close(bool immediate = false)
        {
            if (!IsOpen && !immediate) return;
            IsOpen = false;
            visual.IsHitTestVisible = false;
            if (immediate || !SystemParameters.ClientAreaAnimation)
            {
                revision++;
                SetRestingState(-Travel, 0);
                if (window.IsVisible) window.Hide();
                return;
            }
            Move(-Travel, 0, 145);
        }

        private void Move(double endY, double endOpacity, int milliseconds)
        {
            var version = ++revision;
            if (!SystemParameters.ClientAreaAnimation)
            {
                SetRestingState(endY, endOpacity);
                return;
            }
            var positionAnimation = SlideBetween(offset.Y, endY, milliseconds);
            positionAnimation.Completed += (_, _) =>
            {
                if (version != revision) return;
                SetRestingState(endY, endOpacity);
                if (!IsOpen) window.Hide();
            };
            visual.BeginAnimation(UIElement.OpacityProperty, SlideBetween(visual.Opacity, endOpacity, milliseconds));
            offset.BeginAnimation(TranslateTransform.YProperty, positionAnimation);
        }

        private void SetRestingState(double y, double opacity)
        {
            offset.BeginAnimation(TranslateTransform.YProperty, null);
            visual.BeginAnimation(UIElement.OpacityProperty, null);
            offset.Y = y;
            visual.Opacity = opacity;
        }

        private static DoubleAnimationUsingKeyFrames SlideBetween(double from, double to, int milliseconds)
        {
            var result = new DoubleAnimationUsingKeyFrames();
            result.KeyFrames.Add(new LinearDoubleKeyFrame(from, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            result.KeyFrames.Add(new SplineDoubleKeyFrame(to, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(milliseconds)),
                new KeySpline(.23, 1, .32, 1)));
            return result;
        }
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
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(248, 43, 54, 80), 0));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(250, 10, 14, 24), 1));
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
            e.Effects = targetMotion.IsOpen && e.KeyStates.HasFlag(DragDropKeyStates.ControlKey) &&
                e.AllowedEffects.HasFlag(DragDropEffects.Copy) && HasText(e.Data)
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
            if (text.Length > MaxItemLength || !Add(text))
            {
                e.Effects = DragDropEffects.None;
                var message = text.Length > MaxItemLength ? "텍스트는 10만 자까지 보관할 수 있습니다."
                    : "보관함에 저장하지 못했습니다. 저장 공간과 Windows 계정을 확인하세요.";
                shelf.Dispatcher.BeginInvoke(() => SaveFailed?.Invoke(message));
                return;
            }
            candidate = false;
            confirmationUntil = Environment.TickCount64 + 450;
            targetGlyphs.Children[0].Visibility = Visibility.Collapsed;
            targetGlyphs.Children[1].Visibility = Visibility.Visible;
            shelf.Dispatcher.BeginInvoke(() => { selected = 0; Redraw(); });
        }
        catch (Exception error) when (error is COMException or InvalidOperationException) { e.Effects = DragDropEffects.None; }
    }

    public event Action<string>? SaveFailed;

    private bool Add(string text)
    {
        var length = text.Length;
        var updated = new List<string> { text };
        foreach (var item in saved.Where(item => item != text))
        {
            if (updated.Count == MaxItems || length + item.Length > MaxStoredCharacters)
            {
                // Keep existing data until the user explicitly deletes an item.
                return false;
            }
            length += item.Length;
            updated.Add(item);
        }
        return Save(updated.ToArray());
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
        if (saved.Count > 1)
        {
            var position = new TextBlock
            {
                Text = $"{selected + 1} / {saved.Count}", FontSize = 11, Foreground = Dim,
                Margin = new Thickness(4, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center
            };
            DockPanel.SetDock(position, Dock.Right);
            dock.Children.Add(position);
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
        var menu = new ContextMenu();
        menu.Opened += (_, _) => shelfMenu = menu;
        menu.Closed += (_, _) => { if (shelfMenu == menu) shelfMenu = null; };
        item.ContextMenu = menu;
        var copy = new MenuItem { Header = "복사" };
        copy.Click += (_, _) =>
        {
            try { Clipboard.SetText(text); }
            catch (ExternalException) { SaveFailed?.Invoke("클립보드를 사용할 수 없습니다."); }
        };
        var export = new MenuItem { Header = "TXT로 저장…" };
        export.Click += (_, _) =>
        {
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                FileName = "Morphy", DefaultExt = ".txt", Filter = "텍스트 파일|*.txt", AddExtension = true
            };
            if (ShowShelfDialog(() => dialog.ShowDialog(shelf)) != true) return;
            try { File.WriteAllText(dialog.FileName, text); }
            catch (Exception error) when (StorageError(error)) { SaveFailed?.Invoke("텍스트 파일을 저장하지 못했습니다."); }
        };
        var find = new MenuItem { Header = "보관함 검색…", InputGestureText = "Ctrl+F" };
        find.Click += (_, _) => FindText();
        item.ContextMenu.Items.Add(copy);
        item.ContextMenu.Items.Add(export);
        item.ContextMenu.Items.Add(find);
        item.ContextMenu.Items.Add(new Separator());
        item.ContextMenu.Items.Add(remove);
        WireDrag(item, text);
        dock.Children.Add(item);
        shelfContent.Children.Add(dock);
    }

    private void FindText()
    {
        if (saved.Count == 0 || !shelf.IsVisible) return;
        var window = new ShelfSearchWindow(shelf, saved.ToArray());
        if (ShowShelfDialog(window.ShowDialog) != true || window.SelectedText is not { } text) return;
        selected = saved.IndexOf(text);
        Redraw();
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
            if (!File.Exists(storePath)) return [];
            var value = File.ReadAllText(storePath);
            var items = Decode(value).Where(text => !string.IsNullOrEmpty(text)).ToList();
            if (!value.StartsWith("dpapi:", StringComparison.Ordinal))
            {
                try { Persist(items); }
                catch (Exception error) when (StorageError(error)) { }
            }
            return items;
        }
        catch (Exception error) when (StorageError(error))
        {
            storeUnreadable = true;
            return [];
        }
    }

    private bool Save(string[] updated, bool allowUnreadable = false)
    {
        if (storeUnreadable && !allowUnreadable) return false;
        try
        {
            Persist(updated);
            saved.Clear();
            saved.AddRange(updated);
            storeUnreadable = false;
            return true;
        }
        catch (Exception error) when (StorageError(error)) { return false; }
    }

    private void Persist(IEnumerable<string> items)
    {
        var encrypted = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(items), null, DataProtectionScope.CurrentUser);
        Directory.CreateDirectory(Path.GetDirectoryName(storePath)!);
        var temp = storePath + ".tmp";
        File.WriteAllText(temp, "dpapi:" + Convert.ToBase64String(encrypted));
        File.Move(temp, storePath, overwrite: true);
    }

    private static List<string> Decode(string value) => value.StartsWith("dpapi:", StringComparison.Ordinal)
        ? JsonSerializer.Deserialize<List<string>>(ProtectedData.Unprotect(Convert.FromBase64String(value[6..]), null, DataProtectionScope.CurrentUser)) ?? []
        : JsonSerializer.Deserialize<List<string>>(value) ?? [];

    private static bool StorageError(Exception error) => error is IOException or UnauthorizedAccessException
        or JsonException or CryptographicException or FormatException;

    public void Dispose()
    {
        SetEnabled(false);
        stopped = true;
        CloseShelf(immediate: true);
        hotkeySource.RemoveHook(HandleMessage);
        target.Close();
        shelf.Close();
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(nint window, int id);
}
