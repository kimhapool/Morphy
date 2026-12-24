using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Morphy;

internal class UtilityWindow : Window
{
    private readonly Grid layout;
    protected Grid Footer { get; } = new() { Margin = new Thickness(0, 12, 0, 0) };

    public UtilityWindow(Window? owner, string title, double width, double height)
    {
        Owner = owner;
        Title = title;
        WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        WindowStyle = WindowStyle.SingleBorderWindow;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Width = width;
        Height = height;
        Background = View.Resource("WindowSurface");
        Resources.Add(typeof(System.Windows.Controls.Primitives.ScrollBar), App.Instance.FindResource("CompactScrollBar"));
        FontFamily = new FontFamily("Segoe UI Variable Text, Noto Sans KR, Malgun Gothic");
        UseLayoutRounding = true;
        layout = new Grid { Margin = new Thickness(23, 16, 23, 15) };
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition());
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Content = layout;
        layout.Children.Add(new TextBlock { Text = title, FontSize = 24, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 16) });
        var footer = Footer;
        var close = View.Button("닫기", Close);
        close.IsCancel = true;
        close.HorizontalAlignment = HorizontalAlignment.Right;
        footer.Children.Add(close);
        Grid.SetRow(footer, 2);
        layout.Children.Add(footer);
    }

    protected internal void SetBody(UIElement body)
    {
        Grid.SetRow(body, 1);
        layout.Children.Add(body);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        View.UseWindowFrame(this);
    }
}

internal sealed class SettingsWindow : UtilityWindow
{
    private readonly App app = App.Instance;
    private readonly StackPanel body = new();
    private string? installationMessage;
    private bool installing;
    private CancellationTokenSource? officePreparation;

    public SettingsWindow(Window owner) : base(owner, "설정", 535, 530)
    {
        Footer.Children.Add(new TextBlock
        {
            Text = "Powered By Kixha's R.Q.H", FontSize = 11, VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Left, Foreground = View.Resource("Muted")
        });
        SetBody(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Closed += (_, _) => officePreparation?.Cancel();
        app.Engines.Refresh();
        Render();
    }

    private void Render()
    {
        body.Children.Clear();
        AddSetting("파일 변환 제스처", app.State.GestureEnabled ? "켜짐" : "꺼짐", () =>
        {
            app.ToggleGesture();
            Render();
        });
        AddSetting("파일 드래그 키", app.State.FileGestureAlt ? "Ctrl+Alt" : "Ctrl", () =>
        {
            app.SetFileGestureAlt(!app.State.FileGestureAlt);
            Render();
        });
        var startup = App.RunsOnLogin();
        AddSetting("Windows 로그인 시 실행", startup ? "켜짐" : "꺼짐", () =>
        {
            try { App.SetLogin(!startup); }
            catch (Exception error) when (error is UnauthorizedAccessException or System.Security.SecurityException)
            {
                View.ShowMessage(error.Message, "시작 설정을 저장할 수 없음", this);
            }
            Render();
        });
        AddSetting("엑셀 시트 내보내기", app.State.AllSheets ? "모든 시트" : "첫 시트", () =>
        {
            app.State.AllSheets = !app.State.AllSheets;
            app.State.Save();
            (app.MainWindow as MainWindow)?.UpdateSheetHint();
            Render();
        });
        AddSetting("텍스트 보관 제스처", app.State.TextShelfEnabled ? "켜짐" : "꺼짐", () =>
        {
            app.ToggleTextShelf();
            Render();
        });
        AddShortcut();
        AddRight(CreateRow("보관함", "현재 Windows 계정으로 암호화"),
            View.Button("전체 삭제", () =>
            {
                if (MessageBox.Show(this, "보관한 텍스트를 모두 삭제할까요?", "Morphy", MessageBoxButton.YesNo,
                    MessageBoxImage.Question) == MessageBoxResult.Yes && !app.ClearTextShelf())
                    View.ShowMessage("보관함 파일을 갱신하지 못했습니다.", "삭제 실패", this);
            }, "Quiet"));
        AddEngine("FFmpeg", "동영상 · 오디오", Engine.Ffmpeg, "Gyan.FFmpeg", "https://ffmpeg.org/download.html");
        AddOfficeEngine();
        var licenses = View.Button("오픈소스 라이선스", ShowLicenses, "Quiet");
        licenses.HorizontalAlignment = HorizontalAlignment.Left;
        licenses.FontSize = 12;
        licenses.MinHeight = 31;
        body.Children.Add(licenses);
        if (installationMessage is not null)
        {
            body.Children.Add(new TextBlock
            {
                Text = installationMessage, TextWrapping = TextWrapping.Wrap, Foreground = View.Resource("Muted"),
                FontSize = 12, Margin = new Thickness(0, 2, 0, 0), ToolTip = installationMessage
            });
        }
    }

    private void AddShortcut()
    {
        var binding = app.State.ShelfBinding;
        var hasConflict = app.State.TextShelfEnabled && !app.ShelfShortcutRegistered && !binding.IsDisabled;
        var row = CreateRow("보관함 단축키", null);
        var labels = (StackPanel)row.Children[0];
        var status = new TextBlock { FontSize = 11, Margin = new Thickness(0, 3, 0, 0), TextWrapping = TextWrapping.Wrap };
        System.Windows.Automation.AutomationProperties.SetLiveSetting(status, System.Windows.Automation.AutomationLiveSetting.Polite);
        labels.Children.Add(status);
        var capture = false;
        var keys = View.Button(binding.Label, () =>
        {
            capture = true;
            SetStatus("Ctrl 또는 Alt와 문자·숫자·F1–F11을 누르세요", false);
        });
        System.Windows.Automation.AutomationProperties.SetName(keys, "보관함 단축키 변경 " + binding.Label);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        actions.Children.Add(keys);
        if (!binding.IsDisabled)
            actions.Children.Add(View.Button("끄기", () => Apply(ShelfBinding.Disabled), "Quiet"));
        AddRight(row, actions);
        SetStatus(hasConflict ? "이 단축키를 등록할 수 없습니다." : "", hasConflict);

        keys.LostKeyboardFocus += (_, _) =>
        {
            if (!capture) return;
            capture = false;
            SetStatus(hasConflict ? "이 단축키를 등록할 수 없습니다." : "", hasConflict);
        };
        keys.PreviewKeyDown += (_, e) =>
        {
            if (!capture) return;
            var key = e.Key == System.Windows.Input.Key.System ? e.SystemKey : e.Key;
            if (key is System.Windows.Input.Key.Tab) return;
            e.Handled = true;
            switch (key)
            {
                case System.Windows.Input.Key.Escape:
                    capture = false;
                    SetStatus(hasConflict ? "이 단축키를 등록할 수 없습니다." : "", hasConflict);
                    return;
                case System.Windows.Input.Key.LeftCtrl or System.Windows.Input.Key.RightCtrl
                    or System.Windows.Input.Key.LeftAlt or System.Windows.Input.Key.RightAlt
                    or System.Windows.Input.Key.LeftShift or System.Windows.Input.Key.RightShift:
                    return;
            }
            var replacement = ShelfBinding.FromKey(key, System.Windows.Input.Keyboard.Modifiers);
            if (!replacement.IsValid || replacement.IsDisabled)
                SetStatus("Ctrl 또는 Alt가 포함된 조합을 선택하세요.", true);
            else Apply(replacement);
        };

        void Apply(ShelfBinding replacement)
        {
            if (!app.SetShelfShortcut(replacement))
            {
                SetStatus($"{replacement.Label}를 등록할 수 없습니다. 다른 조합을 선택하세요.", true);
                return;
            }
            capture = false;
            Render();
        }

        void SetStatus(string message, bool error)
        {
            status.Text = message;
            status.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            status.Foreground = View.Resource(error ? "ErrorInk" : "Muted");
        }
    }

    private void AddOfficeEngine()
    {
        if (app.Engines.InstalledOffice.Count > 0)
        {
            var office = CreateRow("Office PDF 처리", string.Join(" · ", app.Engines.InstalledOffice.Select(item => item.DisplayName)));
            AddRight(office, View.Button(app.State.PreferMicrosoftOffice ? "Microsoft Office 우선" : "Morphy 내장 우선", () =>
            {
                app.State.PreferMicrosoftOffice = !app.State.PreferMicrosoftOffice;
                app.Engines.PreferMicrosoftOffice = app.State.PreferMicrosoftOffice;
                app.State.Save();
                Render();
            }));
        }
        var executable = app.Engines.LibreOffice;
        var detail = executable is null ? "구형·복잡한 문서 / 공식 패키지 약 376 MB"
            : FileVersionInfo.GetVersionInfo(executable).ProductVersion;
        var row = CreateRow("LibreOffice · 선택 사항", detail);
        row.ToolTip = executable ?? OfficeEngine.SourcePage;
        if (executable is not null)
        {
            AddRight(row, new TextBlock { Text = "사용 가능", Foreground = View.Resource("AccentInk"),
                FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
            return;
        }
        var button = officePreparation is null
            ? View.Button("엔진 받기", PrepareOffice)
            : View.Button("취소", () => officePreparation?.Cancel(), "Quiet");
        button.IsEnabled = !installing || officePreparation is not null;
        AddRight(row, button);
    }

    private async void PrepareOffice()
    {
        if (installing) return;
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMinutes(15));
        officePreparation = cancellation;
        installing = true;
        installationMessage = "Office 엔진 다운로드 준비 중…";
        Render();
        try
        {
            var progress = new Progress<string>(message =>
            {
                if (officePreparation != cancellation || !IsVisible) return;
                installationMessage = message;
                if (body.Children[^1] is TextBlock status) { status.Text = message; status.ToolTip = message; }
            });
            await OfficeEngine.PrepareAsync(OfficeEngine.Root, null, progress, cancellation.Token);
            installationMessage = "Office 엔진을 사용할 수 있습니다.";
        }
        catch (OperationCanceledException) { installationMessage = "Office 엔진 준비가 중단됐습니다."; }
        catch (Exception error)
        {
            installationMessage = "Office 엔진을 준비하지 못했습니다. 다시 시도할 수 있습니다.";
            if (IsVisible) View.ShowMessage(error.Message, "Office 엔진 준비 실패", this);
        }
        finally
        {
            officePreparation = null;
            installing = false;
            app.Engines.Refresh();
            if (IsVisible) Render();
        }
    }

    private void AddSetting(string name, string state, Action change)
    {
        var row = CreateRow(name, null);
        var button = View.Button(state, change);
        System.Windows.Automation.AutomationProperties.SetName(button, name + " " + state);
        AddRight(row, button);
    }

    private void AddEngine(string name, string category, Engine engine, string package, string link)
    {
        var row = CreateRow(name, category);
        if (app.Engines.IsReady(engine))
        {
            AddRight(row, new TextBlock
            {
                Text = "사용 가능", Foreground = View.Resource("AccentInk"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center
            });
            return;
        }
        var button = View.Button(installing ? "설치 중…" : "설치", () => Install(name, package, link));
        button.IsEnabled = !installing;
        System.Windows.Automation.AutomationProperties.SetName(button, name + " " + button.Content);
        AddRight(row, button);
    }

    private Grid CreateRow(string title, string? subtitle)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        text.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold });
        if (subtitle is not null)
            text.Children.Add(new TextBlock { Text = subtitle, FontSize = 11, Foreground = View.Resource("Muted"), Margin = new Thickness(0, 3, 0, 0) });
        grid.Children.Add(text);
        body.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(13), BorderThickness = new Thickness(1), BorderBrush = View.Resource("Line"),
            Background = View.Resource("Glass"), Padding = new Thickness(11, 4, 7, 4),
            Margin = new Thickness(0, 0, 6, 6), MinHeight = 53, Child = grid
        });
        return grid;
    }

    private static void AddRight(Grid row, FrameworkElement action)
    {
        Grid.SetColumn(action, 1);
        row.Children.Add(action);
    }

    private async void Install(string name, string package, string link)
    {
        var winget = Engines.WinGet();
        if (winget is null)
        {
            OpenDownload(link);
            return;
        }
        installing = true;
        installationMessage = $"{name} 설치 중…";
        Render();
        try
        {
            await Engines.RunAsync(winget, ["install", "--id", package, "--exact", "--source", "winget",
                "--accept-source-agreements", "--accept-package-agreements", "--disable-interactivity", "--no-upgrade"],
                CancellationToken.None);
            installationMessage = $"{name} 설치 완료";
        }
        catch (Exception error)
        {
            installationMessage = $"{name} 설치를 완료하지 못했습니다.";
            if (IsVisible)
            {
                View.ShowMessage(error.Message, "엔진 설치 실패", this);
                OpenDownload(link);
            }
        }
        finally
        {
            installing = false;
            app.Engines.Refresh();
            Render();
        }
    }

    private void OpenDownload(string link)
    {
        try { Process.Start(new ProcessStartInfo(link) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception error) { View.ShowMessage(error.Message, "다운로드 페이지를 열 수 없음", this); }
    }

    private void ShowLicenses()
    {
        var resource = Application.GetResourceStream(new Uri("THIRD-PARTY-NOTICES.txt", UriKind.Relative));
        if (resource is null) return;
        using var reader = new StreamReader(resource.Stream);
        View.ShowMessage(reader.ReadToEnd(), "오픈소스 라이선스", this);
    }
}

internal sealed class HistoryWindow : UtilityWindow
{
    private readonly StackPanel rows = new();
    private readonly Store settings = App.Instance.State;

    public HistoryWindow(Window owner) : base(owner, "변환 기록", 655, 500)
    {
        var body = new DockPanel();
        var header = new Grid { Margin = new Thickness(0, 0, 0, 9) };
        var clear = View.Button("기록 지우기", Clear, "Quiet");
        clear.HorizontalAlignment = HorizontalAlignment.Right;
        header.Children.Add(clear);
        DockPanel.SetDock(header, Dock.Top);
        body.Children.Add(header);
        body.Children.Add(new ScrollViewer { Content = rows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        SetBody(body);
        Render();
    }

    private void Render()
    {
        rows.Children.Clear();
        if (settings.History.Count == 0)
        {
            rows.Children.Add(new TextBlock
            {
                Text = "아직 완료된 변환이 없습니다", Foreground = View.Resource("Muted"), HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 65, 0, 0)
            });
            return;
        }
        foreach (var item in settings.History)
        {
            var row = new DockPanel { LastChildFill = true };
            if (item.Outputs.FirstOrDefault() is { } output)
            {
                var reveal = View.IconButton("FolderIcon", "변환 파일 위치 열기", () => View.Reveal(output, this));
                DockPanel.SetDock(reveal, Dock.Right);
                row.Children.Add(reveal);
            }
            var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
            names.Children.Add(new TextBlock { Text = Path.GetFileName(item.Input), FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            names.Children.Add(new TextBlock
            {
                Text = $"{item.Format.ToUpperInvariant()} · {item.Outputs.Length}개 · {item.Time.LocalDateTime:yyyy.MM.dd HH:mm}",
                FontSize = 12, Foreground = View.Resource("Muted")
            });
            row.Children.Add(names);
            rows.Children.Add(new Border
            {
                Child = row, Padding = new Thickness(11, 5, 6, 5), CornerRadius = new CornerRadius(13),
                BorderThickness = new Thickness(1), BorderBrush = View.Resource("Line"), Background = View.Resource("Glass"),
                Margin = new Thickness(0, 0, 6, 6)
            });
        }
    }

    private void Clear()
    {
        if (settings.History.Count == 0) return;
        settings.History.Clear();
        settings.Save();
        Render();
    }
}
