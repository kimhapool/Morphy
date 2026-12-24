using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace Morphy;

public partial class MainWindow : Window
{
    private App Application => App.Instance;
    private WorkQueue Queue => Application.Queue;
    private string? selection;
    private string formatsInView = "";
    private bool completed;
    private readonly Dictionary<WorkItem, (Border Row, WorkStatus Status, string? Format)> renderedRows = [];

    public MainWindow()
    {
        InitializeComponent();
        Queue.Changed += Render;
        Queue.ProgressChanged += RenderProgress;
        StateChanged += (_, _) => Workspace.Margin = WindowState == WindowState.Maximized
            ? new Thickness(38, 8, 38, 34) : new Thickness(30, 0, 30, 26);
        CommandBindings.Add(new CommandBinding(ApplicationCommands.Open, (_, _) => PickFiles()));
        InputBindings.Add(new KeyBinding(ApplicationCommands.Open, Key.O, ModifierKeys.Control));
        UpdateGesture();
        Render();
    }

    internal void UpdateGesture()
    {
        var enabled = Application.State.GestureEnabled;
        FileGestureKey.Text = Application.State.FileGestureAlt ? "Ctrl+Alt" : "Ctrl";
        FileGestureHint.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        GestureDot.Fill = enabled ? View.Brush("#5BF4BC") : View.Resource("Muted");
        GestureText.Text = enabled ? Application.State.FileGestureAlt ? "Ctrl+Alt 드래그" : "Ctrl 드래그" : "파일 드래그 꺼짐";
        GestureText.Foreground = View.Resource(enabled ? "Ink" : "Muted");
        AutomationProperties.SetName(GestureButton, enabled ? GestureText.Text + " 켜짐" : GestureText.Text);
    }

    internal void UpdateSheetHint() => UpdateFormatSummary(PendingPaths());

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        View.UseWindowFrame(this);
        View.EnableBackdrop(this);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!Application.Exiting)
        {
            e.Cancel = true;
            Hide();
            Application.OnMainHidden();
        }
        base.OnClosing(e);
    }

    private void Render()
    {
        var items = Queue.Items;
        completed = !Queue.IsBusy && items.Count > 0 && items.All(item => item.Status == WorkStatus.Complete);
        Grid.SetColumnSpan(FilesPanel, items.Count == 0 ? 3 : 1);
        ControlPanel.Visibility = items.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        QueueCount.Text = items.Count == 0 ? "" : items.Count.ToString();
        ClearButton.IsEnabled = items.Any(item => !item.IsActive);
        EmptyDrop.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        RowsScroll.Visibility = items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        QueueMessage.Text = Queue.Message ?? "";
        QueueMessage.Visibility = string.IsNullOrWhiteSpace(Queue.Message) ? Visibility.Collapsed : Visibility.Visible;

        SyncRows(items);
        if (!Queue.IsBusy) RenderFormats();
        var output = Application.State.OutputFolder;
        OutputLabel.Text = output is null ? "원본 파일 옆" : Path.TrimEndingDirectorySeparator(output);
        OutputButton.ToolTip = output ?? "원본 파일 옆";
        Picker.Visibility = Queue.IsBusy || completed ? Visibility.Collapsed : Visibility.Visible;
        Meter.Visibility = Queue.IsBusy || completed ? Visibility.Visible : Visibility.Collapsed;
        RenderProgress();
        RenderRun();
    }

    private void RenderProgress()
    {
        if (!Queue.IsBusy && !completed) return;
        var percent = completed ? 100 : Queue.Percent;
        PercentValue.Text = percent.ToString();
        ProgressLabel.Text = completed ? "변환 완료" : "전체 진행률";
        WorkingCount.Text = completed ? $"{Queue.Items.Count} / {Queue.Items.Count}" : $"{Queue.Processed} / {Queue.Scheduled}";
        if (completed)
        {
            var formats = Queue.Items.Select(item => item.Format).Distinct().ToArray();
            WorkingFormat.Text = formats.Length == 1 ? formats[0]?.ToUpperInvariant() : $"{formats.Length}개 형식";
        }
        if (Queue.Current is { } current) WorkingFormat.Text = current.Format?.ToUpperInvariant();
        AutomationProperties.SetName(Meter, $"전체 진행률 {percent}%");
        var angle = Math.Min(percent, 99.999) * Math.PI / 50;
        var end = new Point(101 + 83 * Math.Sin(angle), 101 - 83 * Math.Cos(angle));
        var arc = new ArcSegment(end, new Size(83, 83), 0, percent > 50, SweepDirection.Clockwise, true);
        ProgressArc.Data = percent == 0 ? null : new PathGeometry([new PathFigure(new Point(101, 18), [arc], false)]);
        foreach (var (item, view) in renderedRows)
            if (item.Status == WorkStatus.Running && view.Row.Tag is TextBlock status)
                status.Text = $"{item.Percent}%";
    }

    private void SyncRows(IReadOnlyList<WorkItem> items)
    {
        if (items.Count != renderedRows.Count || items.Any(item => !renderedRows.ContainsKey(item)))
        {
            var active = items.ToHashSet();
            foreach (var removed in renderedRows.Keys.Where(item => !active.Contains(item)).ToArray())
                renderedRows.Remove(removed);
            Rows.Children.Clear();
            foreach (var item in items)
            {
                if (!renderedRows.TryGetValue(item, out var view) || view.Status != item.Status || view.Format != item.Format)
                    renderedRows[item] = view = (CreateRow(item), item.Status, item.Format);
                Rows.Children.Add(view.Row);
            }
            return;
        }
        for (var index = 0; index < items.Count; index++)
        {
            var item = items[index];
            var view = renderedRows[item];
            if (view.Status == item.Status && view.Format == item.Format) continue;
            var row = CreateRow(item);
            Rows.Children.RemoveAt(index);
            Rows.Children.Insert(index, row);
            renderedRows[item] = (row, item.Status, item.Format);
        }
    }

    private void RenderFormats()
    {
        var paths = PendingPaths();
        var ready = Formats.Common(paths, Application.Engines);
        var all = Formats.Common(paths, Application.Engines, onlyReady: false);
        var commonKeys = all.Select(format => format.Key).ToHashSet();
        var needed = paths.SelectMany(path => Formats.For(path)
                .Where(format => commonKeys.Contains(format.Key) && !Application.Engines.IsReady(format, path)))
            .Select(format => Engines.DisplayName(format.Engine)).Distinct().ToArray();
        var signature = string.Join('|', ready.Select(format => format.Key));
        if (signature != formatsInView)
        {
            formatsInView = signature;
            selection = ready.Any(format => format.Key == selection) ? selection : ready.FirstOrDefault()?.Key;
            FormatChoices.Children.Clear();
            foreach (var format in ready)
            {
                var choice = new RadioButton
                {
                    Content = FormatChoice(format), IsChecked = selection == format.Key, ToolTip = format.Name, GroupName = "OutputFormat",
                    Style = (Style)FindResource("FormatRadio")
                };
                AutomationProperties.SetName(choice, format.Label);
                choice.Checked += (_, _) =>
                {
                    selection = format.Key;
                    UpdateFormatSummary(PendingPaths());
                    RenderRun();
                };
                FormatChoices.Children.Add(choice);
            }
        }
        FormatEmpty.Visibility = ready.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        FormatEmpty.Text = paths.Length == 0
            ? Queue.IsBusy ? "변환 작업이 진행 중입니다" : "파일을 추가하면 표시됩니다"
            : all.Length == 0 ? "공통 변환 형식이 없습니다. 파일을 나누어 추가하세요."
            : $"필요한 엔진: {string.Join(" · ", needed)}";
        EngineAction.Visibility = needed.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        EngineAction.ToolTip = needed.Length > 0 ? string.Join(" · ", needed) : null;
        UpdateFormatSummary(paths);
    }

    private string[] PendingPaths() => Queue.Items.Where(item => item.CanConvert).Select(item => item.Path).ToArray();

    private static StackPanel FormatChoice(Format format)
    {
        var tone = FormatVisuals.For(format.Key);
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(FormatVisuals.Glyph(tone.Glyph, tone.Ink, 12));
        var label = FormatVisuals.Text(format.Label, 12.5, FontWeights.SemiBold, View.Resource("Ink"));
        label.Margin = new Thickness(4, 0, 0, 0);
        label.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(label);
        return row;
    }

    private void UpdateFormatSummary(IReadOnlyList<string> paths)
    {
        var types = paths.Select(Formats.Extension).Distinct().Take(2).ToArray();
        SourceFormat.Text = types.Length == 1 && types[0].Length <= 5
            ? types[0].ToUpperInvariant() : paths.Count > 0 ? $"{paths.Count}개 파일" : "원본";
        TargetFormat.Text = selection?.ToUpperInvariant() ?? "결과";
        var hint = selection switch
        {
            "gif" when paths.Any(path => Formats.Kind(path) == Family.Video) => "동영상의 처음 30초까지 GIF로 변환됩니다.",
            not null when (Formats.IsPageImage(selection) || selection == "svg") &&
                paths.Any(path => Formats.Kind(path) is Family.Pdf or Family.Hangul or Family.Document or Family.Sheet or Family.Slides or Family.Data)
                => "페이지마다 이미지 파일을 저장합니다.",
            "xlsx" or "csv" or "tsv" when paths.Any(path => Formats.Kind(path) is Family.Pdf or Family.Hangul) => "문서에서 인식한 표를 내보냅니다.",
            "hwp" or "hwpx" when paths.Any(path => Formats.Kind(path) is Family.Sheet or Family.Data)
                => "표를 편집 가능한 형태로 옮깁니다. 일부 표는 페이지 모양으로 저장될 수 있습니다.",
            "csv" or "tsv" when paths.All(path => Formats.Extension(path) is "xls" or "xlsx")
                => Application.State.AllSheets ? "모든 시트를 파일별로 저장합니다. 수식은 저장된 결과를 사용합니다."
                    : "첫 시트를 저장합니다. 수식은 저장된 결과를 사용합니다.",
            "csv" when paths.Any(path => Formats.Kind(path) == Family.Sheet) => "스프레드시트의 첫 시트가 저장됩니다.",
            _ => null
        };
        FormatNote.Text = hint ?? "";
        FormatNote.Visibility = hint is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void RenderRun()
    {
        RunButton.IsEnabled = Queue.IsBusy ? !Queue.IsCanceling : completed || selection is not null && Queue.Items.Any(item => item.CanConvert);
        RunLabel.Text = Queue.IsBusy ? Queue.IsCanceling ? "취소 중…" : "변환 취소" : completed ? "변환 기록 보기" : "변환 시작";
        RunButton.Background = View.Resource(Queue.IsBusy ? "Raised" : "ActionSurface");
        RunButton.Foreground = View.Resource(Queue.IsBusy ? "Ink" : "OnAccent");
        RunButton.BorderBrush = View.Resource(Queue.IsBusy ? "Line" : "Accent");
        ActionIcon.Data = Queue.IsBusy ? Geometry.Parse("M2 2H12V12H2Z") : (Geometry)FindResource(completed ? "HistoryIcon" : "ArrowIcon");
        AutomationProperties.SetName(RunButton, RunLabel.Text);
    }

    private Border CreateRow(WorkItem item)
    {
        var active = item.Status == WorkStatus.Running;
        var row = new Border
        {
            Background = active ? View.Resource("Raised") : Brushes.Transparent,
            BorderBrush = active ? View.Brush("#4990D8FA") : View.Resource("Line"),
            BorderThickness = active ? new Thickness(1) : new Thickness(0, 0, 0, 1),
            CornerRadius = new CornerRadius(active ? 15 : 0), Margin = new Thickness(0, 2, 0, 2),
            Padding = new Thickness(15, 9, 5, 9), MinHeight = 73
        };
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Child = grid;
        var badge = FormatVisuals.FileBadge(Formats.Extension(item.Path));
        badge.HorizontalAlignment = HorizontalAlignment.Left;
        grid.Children.Add(badge);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        text.Children.Add(new TextBlock
        {
            Text = Path.GetFileName(item.Path), FontWeight = FontWeights.SemiBold, FontSize = 15, TextTrimming = TextTrimming.CharacterEllipsis,
            ToolTip = item.Path
        });
        var status = item.Status switch
        {
            WorkStatus.Waiting => "대기 중",
            WorkStatus.Running => $"{item.Format!.ToUpperInvariant()} 변환 중",
            WorkStatus.Complete => item.Outputs.Length == 1 ? $"{item.Format!.ToUpperInvariant()} 저장됨" : $"{item.Outputs.Length}개 파일 저장됨",
            WorkStatus.Failed => "변환 실패 · 세부 정보",
            WorkStatus.Canceled => "취소됨",
            _ => View.FileSize(item.Path)
        };
        if (item.Status == WorkStatus.Failed)
        {
            var details = View.Button(status, () => View.ShowMessage(item.Error ?? "변환을 완료하지 못했습니다.",
                "변환 실패", this, () => Queue.Retry(item)), "Quiet");
            details.MinHeight = 24;
            details.Padding = new Thickness(0, 1, 0, 0);
            details.FontSize = 11;
            details.Foreground = View.Resource("ErrorInk");
            details.HorizontalAlignment = HorizontalAlignment.Left;
            details.ToolTip = item.Error;
            text.Children.Add(details);
        }
        else
        {
            text.Children.Add(new TextBlock
            {
                Text = item.Warning is not null ? status + " · 세부 안내" : status,
                ToolTip = item.Warning,
                FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = View.Resource(item.Status == WorkStatus.Complete ? "AccentInk" : "Muted"), Margin = new Thickness(0, 2, 0, 0)
            });
        }
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        if (active)
        {
            var value = FormatVisuals.Text($"{item.Percent}%", 14, FontWeights.SemiBold, View.Resource("AccentInk"));
            value.VerticalAlignment = VerticalAlignment.Center;
            row.Tag = value;
            Grid.SetColumn(value, 2);
            grid.Children.Add(value);
        }
        if (item.Outputs.FirstOrDefault() is { } output)
        {
            var reveal = View.IconButton("FolderIcon", "변환 파일 위치 열기", () => View.Reveal(output, this));
            Grid.SetColumn(reveal, 2);
            grid.Children.Add(reveal);
        }
        if (item.IsActive)
        {
            var cancel = View.IconButton("CloseIcon", Path.GetFileName(item.Path) + " 변환 취소", () => Queue.Cancel(item));
            Grid.SetColumn(cancel, 3);
            grid.Children.Add(cancel);
        }
        else
        {
            var remove = View.IconButton("CloseIcon", Path.GetFileName(item.Path) + " 제거", () => Queue.Remove(item));
            Grid.SetColumn(remove, 3);
            grid.Children.Add(remove);
        }
        return row;
    }

    private void PickFiles()
    {
        var dialog = new OpenFileDialog { Title = "변환할 파일 선택", Filter = "모든 파일|*.*", Multiselect = true, CheckFileExists = true };
        if (dialog.ShowDialog(this) == true) Queue.Add(dialog.FileNames);
    }

    private void ChooseFiles(object sender, RoutedEventArgs e) => PickFiles();
    private void ClearQueue(object sender, RoutedEventArgs e) => Queue.Clear();
    private void ToggleGesture(object sender, RoutedEventArgs e) => Application.ToggleGesture();
    private void Minimize(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);
    private void ToggleSize(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
        else SystemCommands.MaximizeWindow(this);
    }
    private void HideMain(object sender, RoutedEventArgs e) => Close();

    private void OnPreviewDragOver(object sender, DragEventArgs e)
    {
        var acceptsFiles = e.Data.GetDataPresent(DataFormats.FileDrop, false);
        QueueCard.BorderBrush = acceptsFiles ? View.Resource("Accent") : Brushes.Transparent;
        e.Effects = acceptsFiles ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnPreviewDragLeave(object sender, DragEventArgs e) =>
        QueueCard.BorderBrush = Brushes.Transparent;

    private void OnPreviewDrop(object sender, DragEventArgs e)
    {
        QueueCard.BorderBrush = Brushes.Transparent;
        if (DropFiles.Get(e.Data) is { Length: > 0 } files) Queue.Add(files);
        e.Effects = DragDropEffects.Copy;
        e.Handled = true;
    }

    private void RunOrCancel(object sender, RoutedEventArgs e)
    {
        if (Queue.IsBusy) Queue.Cancel();
        else if (completed) ShowHistory(sender, e);
        else if (selection is not null) Queue.StartMain(selection, Application.State.OutputFolder);
    }

    private void ChooseOutput(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = OutputButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        var original = new MenuItem { Header = "원본 파일 옆", IsCheckable = true, IsChecked = Application.State.OutputFolder is null };
        original.Click += (_, _) => SetOutput(null);
        menu.Items.Add(original);
        var folder = new MenuItem { Header = "폴더 선택…" };
        folder.Click += (_, _) =>
        {
            var dialog = new OpenFolderDialog { Title = "변환한 파일을 저장할 폴더 선택" };
            if (Application.State.OutputFolder is { } current && Directory.Exists(current)) dialog.InitialDirectory = current;
            if (dialog.ShowDialog(this) == true) SetOutput(dialog.FolderName);
        };
        menu.Items.Add(folder);
        menu.IsOpen = true;
    }

    private void SetOutput(string? path)
    {
        Application.State.OutputFolder = path;
        Application.State.Save();
        Render();
    }

    private void OpenSettings(object sender, RoutedEventArgs e)
    {
        var dialog = new SettingsWindow(this);
        dialog.ShowDialog();
        Render();
    }

    private void ShowHistory(object sender, RoutedEventArgs e) => new HistoryWindow(this).ShowDialog();
}

internal static class View
{
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint handle, int attribute, ref int value, int size);

    public static void UseWindowFrame(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        var dark = 1;
        if (DwmSetWindowAttribute(handle, 20, ref dark, sizeof(int)) != 0)
            DwmSetWindowAttribute(handle, 19, ref dark, sizeof(int));
        var caption = 0x00452A20;
        var border = 0x00645243;
        DwmSetWindowAttribute(handle, 35, ref caption, sizeof(int));
        DwmSetWindowAttribute(handle, 34, ref border, sizeof(int));
    }

    public static void EnableBackdrop(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        var acrylic = 3;
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621) && !SystemParameters.HighContrast &&
            DwmSetWindowAttribute(handle, 38, ref acrylic, sizeof(int)) == 0)
        {
            HwndSource.FromHwnd(handle)!.CompositionTarget!.BackgroundColor = Colors.Transparent;
        }
        else window.Background = Resource("Canvas");
    }

    public static Brush Resource(string key) => (Brush)App.Instance.FindResource(key);
    public static Brush Brush(string value)
    {
        var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(value)!;
        brush.Freeze();
        return brush;
    }

    public static Button Button(string text, Action action, string? style = null)
    {
        var button = new Button { Content = text, Margin = new Thickness(0), VerticalAlignment = VerticalAlignment.Center };
        if (style is not null) button.Style = (Style)App.Instance.FindResource(style);
        button.Click += (_, _) => action();
        return button;
    }

    public static Button IconButton(string icon, string label, Action action)
    {
        var button = Button(label, action, "Quiet");
        button.Content = new System.Windows.Shapes.Path
        {
            Data = (Geometry)App.Instance.FindResource(icon), Stroke = Resource("Muted"), StrokeThickness = 1.5,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
            Width = 14, Height = 14, Stretch = Stretch.Uniform
        };
        button.Width = 36;
        button.MinHeight = 37;
        button.ToolTip = label;
        AutomationProperties.SetName(button, label);
        return button;
    }

    public static string FileSize(string path)
    {
        try
        {
            var bytes = new FileInfo(path).Length;
            return bytes switch
            {
                >= 1073741824 => $"{bytes / 1073741824.0:0.##} GB",
                >= 1048576 => $"{bytes / 1048576.0:0.##} MB",
                >= 1024 => $"{bytes / 1024.0:0.##} KB",
                _ => $"{bytes} B"
            };
        }
        catch (IOException) { return "파일을 찾을 수 없음"; }
        catch (UnauthorizedAccessException) { return "접근할 수 없음"; }
    }

    public static void Reveal(string path, Window owner)
    {
        if (!File.Exists(path))
        {
            ShowMessage("이동되었거나 삭제된 파일입니다.", "파일을 찾을 수 없음", owner);
            return;
        }
        var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        try { Process.Start(new ProcessStartInfo(explorer, $"/select,\"{path}\"") { UseShellExecute = false }); }
        catch (Win32Exception error) { ShowMessage(error.Message, "폴더 열기 실패", owner); }
    }

    public static void ShowMessage(string text, string title, Window? owner = null, Action? retry = null)
    {
        var dialog = new UtilityWindow(owner, title, 510, 360);
        var details = new TextBox
        {
            Text = text, TextWrapping = TextWrapping.Wrap, IsReadOnly = true,
            BorderThickness = new Thickness(0), Background = Resource("Canvas"), Foreground = Resource("Ink"),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontSize = 14, Padding = new Thickness(4),
            Margin = new Thickness(0, 0, 0, 12)
        };
        if (retry is null) dialog.SetBody(details);
        else
        {
            var panel = new DockPanel();
            var button = Button("이 파일 다시 시도", () => { dialog.Close(); retry(); });
            button.HorizontalAlignment = HorizontalAlignment.Left;
            DockPanel.SetDock(button, Dock.Bottom);
            panel.Children.Add(button);
            panel.Children.Add(details);
            dialog.SetBody(panel);
        }
        dialog.ShowDialog();
    }
}
