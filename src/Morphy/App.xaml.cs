using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace Morphy;

public partial class App : Application
{
    private Mutex? instance;
    private EventWaitHandle? activation;
    private RegisteredWaitHandle? activationRegistration;
    private Forms.NotifyIcon? tray;
    private Forms.ToolStripMenuItem? trayGesture;
    private Forms.ToolStripMenuItem? trayShelf;
    private MainWindow? main;
    private ConversionProgressWindow? progressWindow;
    private DragMonitor? monitor;
    private DropPanel? contextConverter;
    private ShellRequests? shellRequests;
    private TextShelf? textShelf;
    private bool exiting;
    private bool trayHintShown;

    internal Store State { get; } = new();
    internal Engines Engines { get; } = new();
    internal WorkQueue Queue { get; private set; } = null!;
    internal static App Instance => (App)Current;
    internal bool Exiting => exiting;
    internal bool ShelfShortcutRegistered { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args.FirstOrDefault() == MicrosoftOffice.WorkerCommand)
        {
            Shutdown(MicrosoftOffice.RunWorker(e.Args));
            return;
        }
        var convertPath = ShellRequests.Parse(e.Args);
        instance = new Mutex(true, "Local\\Kixha.Morphy.App.1", out var firstInstance);
        activation = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\Kixha.Morphy.Activate.1");
        if (!firstInstance)
        {
            if (convertPath is null) activation.Set();
            else if (!ShellRequests.Send(convertPath))
                MessageBox.Show("실행 중인 Morphy에 파일을 전달하지 못했습니다.", "Morphy");
            Shutdown();
            return;
        }
        State.Read();
        Engines.Refresh();
        Engines.PreferMicrosoftOffice = State.PreferMicrosoftOffice;
        Queue = new WorkQueue(State, Engines);
        Queue.BatchFinished += ShowBatchResult;
        main = new MainWindow();
        MainWindow = main;
        progressWindow = new ConversionProgressWindow(Queue);
        monitor = new DragMonitor(Engines, OnOverlayDrop) { RequireAlt = State.FileGestureAlt, Enabled = State.GestureEnabled };
        contextConverter = new DropPanel(Engines, OnOverlayDrop, clickable: true);
        shellRequests = new ShellRequests(path => Dispatcher.BeginInvoke(() => OpenContextConverter(path)));
        _ = shellRequests.Listen();
        textShelf = new TextShelf(Store.Folder);
        textShelf.SaveFailed += message => Notify("텍스트 보관함", message, Forms.ToolTipIcon.Warning);
        SetTray();
        ApplyShelfSetting();
        activationRegistration = ThreadPool.RegisterWaitForSingleObject(activation,
            (_, _) => Dispatcher.BeginInvoke(ShowMain), null, Timeout.Infinite, executeOnlyOnce: false);
        if (convertPath is not null) OpenContextConverter(convertPath);
        else if (!e.Args.Contains("--background") && !e.Args.Contains("--convert"))
        {
            if (e.Args.Length > 0) Queue.Add(e.Args.Where(File.Exists));
            ShowMain();
        }
    }

    private void OpenContextConverter(string path)
    {
        if (!exiting && File.Exists(path)) contextConverter?.SelectFile(path);
    }

    internal void ToggleTextShelf()
    {
        State.TextShelfEnabled = !State.TextShelfEnabled;
        State.Save();
        ApplyShelfSetting();
    }

    internal bool SetShelfShortcut(ShelfBinding binding)
    {
        if (!binding.IsValid || textShelf?.SetEnabled(State.TextShelfEnabled, binding) != true) return false;
        State.ShelfBinding = binding;
        ShelfShortcutRegistered = State.TextShelfEnabled && !binding.IsDisabled;
        State.Save();
        return true;
    }

    internal void SetFileGestureAlt(bool useAlt)
    {
        State.FileGestureAlt = useAlt;
        if (monitor is not null) monitor.RequireAlt = useAlt;
        main?.UpdateGesture();
        State.Save();
        ApplyShelfSetting();
    }

    internal bool ClearTextShelf() => textShelf?.Clear() == true;

    private void ApplyShelfSetting()
    {
        var binding = State.ShelfBinding;
        var applied = textShelf?.SetEnabled(State.TextShelfEnabled, binding) == true;
        ShelfShortcutRegistered = applied && State.TextShelfEnabled && !binding.IsDisabled;
        if (trayShelf is not null) trayShelf.Checked = State.TextShelfEnabled;
        if (State.TextShelfEnabled && !binding.IsDisabled && !ShelfShortcutRegistered)
            Notify("텍스트 보관함", $"{binding.Label}를 등록할 수 없습니다. 설정에서 다른 키를 선택하세요.", Forms.ToolTipIcon.Warning);
    }

    internal void ShowMain()
    {
        if (main is null || exiting) return;
        main.Show();
        if (main.WindowState == WindowState.Minimized) main.WindowState = WindowState.Normal;
        main.Activate();
    }

    internal void OnMainHidden()
    {
        if (trayHintShown) return;
        trayHintShown = true;
        Notify("Morphy", "알림 영역에서 실행 중입니다.", Forms.ToolTipIcon.Info);
    }

    internal void ToggleGesture()
    {
        State.GestureEnabled = !State.GestureEnabled;
        State.Save();
        if (monitor is not null) monitor.Enabled = State.GestureEnabled;
        if (trayGesture is not null) trayGesture.Checked = State.GestureEnabled;
        main?.UpdateGesture();
    }

    internal static bool RunsOnLogin()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
            var value = key?.GetValue("Morphy") as string;
            return string.Equals(value, StartupCommand(), StringComparison.OrdinalIgnoreCase);
        }
        catch (System.Security.SecurityException) { return false; }
    }

    internal static void SetLogin(bool start)
    {
        using var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
        if (start) key.SetValue("Morphy", StartupCommand());
        else key.DeleteValue("Morphy", false);
    }

    private static string StartupCommand() => $"\"{Environment.ProcessPath}\" --background";

    private void SetTray()
    {
        var resources = GetResourceStream(new Uri("Morphy.ico", UriKind.Relative));
        using var stream = resources!.Stream;
        using var icon = new System.Drawing.Icon(stream, Forms.SystemInformation.SmallIconSize);
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Morphy 열기", null, (_, _) => ShowMain());
        trayGesture = new Forms.ToolStripMenuItem("파일 변환 제스처", null, (_, _) => ToggleGesture()) { Checked = State.GestureEnabled };
        menu.Items.Add(trayGesture);
        menu.Items.Add("텍스트 보관함 열기", null, (_, _) => textShelf?.Toggle());
        trayShelf = new Forms.ToolStripMenuItem("텍스트 보관 제스처", null, (_, _) => ToggleTextShelf());
        menu.Items.Add(trayShelf);
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("종료", null, (_, _) => RequestExit());
        tray = new Forms.NotifyIcon { Icon = (System.Drawing.Icon)icon.Clone(), ContextMenuStrip = menu, Text = "Morphy", Visible = true };
        tray.DoubleClick += (_, _) => ShowMain();
    }

    private void OnOverlayDrop(string[] files, string target) =>
        Queue.StartOverlay(files, target, State.OutputFolder);

    private void ShowBatchResult(BatchResult result)
    {
        if (!result.FromOverlay && main?.IsActive == true) return;
        var message = result.Failed > 0
            ? $"완료 {result.Completed}개 · 실패 {result.Failed}개"
            : result.Canceled > 0 ? $"완료 {result.Completed}개 · 취소 {result.Canceled}개"
            : $"{result.Completed}개 파일을 {result.Format.ToUpperInvariant()} 형식으로 변환했습니다.";
        if (result.Warning is not null) message += "\n" + result.Warning;
        Notify("Morphy", message, result.Failed > 0 || result.Warning is not null ? Forms.ToolTipIcon.Warning : Forms.ToolTipIcon.Info);
    }

    private void Notify(string title, string message, Forms.ToolTipIcon icon)
    {
        if (tray is null) return;
        tray.BalloonTipTitle = title;
        tray.BalloonTipText = message;
        tray.BalloonTipIcon = icon;
        tray.BalloonTipClicked -= OpenFromNotification;
        tray.BalloonTipClicked += OpenFromNotification;
        tray.ShowBalloonTip(4000);
    }

    private void OpenFromNotification(object? sender, EventArgs e) => ShowMain();

    internal async void RequestExit()
    {
        if (exiting) return;
        if (Queue.IsBusy)
        {
            var answer = MessageBox.Show("변환을 취소하고 Morphy를 종료할까요?", "Morphy",
                MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes) return;
        }
        exiting = true;
        if (monitor is not null) monitor.Enabled = false;
        Queue.Cancel();
        await Queue.Idle;
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        monitor?.Dispose();
        textShelf?.Dispose();
        contextConverter?.Close();
        progressWindow?.Close();
        shellRequests?.Dispose();
        if (tray is not null)
        {
            tray.Visible = false;
            tray.Icon?.Dispose();
            tray.ContextMenuStrip?.Dispose();
            tray.Dispose();
        }
        activationRegistration?.Unregister(null);
        activation?.Dispose();
        instance?.Dispose();
        base.OnExit(e);
    }
}

internal sealed record HistoryItem(string Input, string Format, string[] Outputs, DateTimeOffset Time);

internal sealed class Store
{
    internal static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Kixha", "Morphy");
    private sealed class Saved
    {
        public bool GestureEnabled { get; set; } = true;
        public bool FileGestureAlt { get; set; }
        public bool AllSheets { get; set; }
        public bool PreferMicrosoftOffice { get; set; } = true;
        public bool TextShelfEnabled { get; set; } = true;
        public ShelfShortcut TextShelfShortcut { get; set; }
        public ShelfBinding? CustomShelfBinding { get; set; }
        public string? OutputFolder { get; set; }
        public List<HistoryItem> History { get; set; } = [];
    }
    private Saved saved = new();
    public bool GestureEnabled { get => saved.GestureEnabled; set => saved.GestureEnabled = value; }
    public bool FileGestureAlt { get => saved.FileGestureAlt; set => saved.FileGestureAlt = value; }
    public bool AllSheets { get => saved.AllSheets; set => saved.AllSheets = value; }
    public bool PreferMicrosoftOffice { get => saved.PreferMicrosoftOffice; set => saved.PreferMicrosoftOffice = value; }
    public bool TextShelfEnabled { get => saved.TextShelfEnabled; set => saved.TextShelfEnabled = value; }
    public ShelfBinding ShelfBinding
    {
        get => saved.CustomShelfBinding is { IsValid: true } binding ? binding : saved.TextShelfShortcut switch
        {
            ShelfShortcut.CtrlAltW => ShelfBinding.Alternate,
            ShelfShortcut.Off => ShelfBinding.Disabled,
            _ => ShelfBinding.Default
        };
        set => saved.CustomShelfBinding = value;
    }
    public string? OutputFolder { get => saved.OutputFolder; set => saved.OutputFolder = value; }
    public List<HistoryItem> History => saved.History;

    public void Read()
    {
        try
        {
            var path = Path.Combine(Folder, "settings.json");
            if (File.Exists(path)) saved = JsonSerializer.Deserialize<Saved>(File.ReadAllText(path)) ?? new Saved();
            if (saved.OutputFolder is not null && !Path.IsPathFullyQualified(saved.OutputFolder)) saved.OutputFolder = null;
            if (!Enum.IsDefined(saved.TextShelfShortcut)) saved.TextShelfShortcut = ShelfShortcut.CtrlW;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }
    }

    public void Remember(HistoryItem item)
    {
        History.Insert(0, item);
        if (History.Count > 60) History.RemoveRange(60, History.Count - 60);
        Save();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            var temp = Path.Combine(Folder, "settings.tmp");
            File.WriteAllText(temp, JsonSerializer.Serialize(saved));
            File.Move(temp, Path.Combine(Folder, "settings.json"), overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}
