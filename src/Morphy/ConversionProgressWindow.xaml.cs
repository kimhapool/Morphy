using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Morphy;

internal partial class ConversionProgressWindow : Window
{
    private readonly WorkQueue queue;
    private readonly DispatcherTimer delay = new() { Interval = TimeSpan.FromMilliseconds(180) };
    private readonly DispatcherTimer dismiss = new() { Interval = TimeSpan.FromMilliseconds(650) };
    private WorkItem? item;

    internal ConversionProgressWindow(WorkQueue queue)
    {
        InitializeComponent();
        this.queue = queue;
        queue.Changed += Update;
        queue.ProgressChanged += ShowPercent;
        delay.Tick += ShowWithoutActivation;
        dismiss.Tick += (_, _) =>
        {
            dismiss.Stop();
            Hide();
        };
        Closed += (_, _) =>
        {
            delay.Stop();
            dismiss.Stop();
            queue.Changed -= Update;
            queue.ProgressChanged -= ShowPercent;
        };
    }

    private void ShowWithoutActivation(object? sender, EventArgs e)
    {
        delay.Stop();
        if (item is null || !NativeDrag.GetCursorPos(out var pointer)) return;
        var area = NativeDrag.WorkArea(pointer, out var scale);
        var width = (int)Math.Round(Width * scale);
        var height = (int)Math.Round(Height * scale);
        var gap = (int)Math.Round(12 * scale);
        var handle = new WindowInteropHelper(this).EnsureHandle();
        NativeDrag.Place(handle, area.Right - width - gap, area.Bottom - height - gap, width, height);
        Show();
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (!App.Instance.Exiting && IsVisible)
        {
            e.Cancel = true;
            Hide();
        }
        base.OnClosing(e);
    }

    private void Update()
    {
        var current = queue.FromOverlay ? queue.Current : null;
        if (current is null)
        {
            if (item is not null && (!queue.IsBusy || !queue.FromOverlay))
            {
                delay.Stop();
                if (IsVisible && item.Status == WorkStatus.Complete)
                {
                    ShowPercent();
                    CancelButton.IsEnabled = false;
                    dismiss.Start();
                }
                else if (IsVisible) Hide();
                item = null;
            }
            return;
        }
        if (item == current) return;
        dismiss.Stop();
        item = current;
        SourceName.Text = System.IO.Path.GetFileName(current.Path);
        SourceName.ToolTip = current.Path;
        Target.Text = "→ " + current.Format?.ToUpperInvariant();
        Badge.Content = FormatVisuals.FileBadge(Formats.Extension(current.Path));
        CancelButton.IsEnabled = true;
        ShowPercent();
        if (!IsVisible) delay.Start();
    }

    private void ShowPercent()
    {
        if (item is null) return;
        Amount.Text = $"{item.Percent}%";
        Fill.ScaleX = item.Percent / 100d;
    }

    private void Cancel(object sender, RoutedEventArgs e)
    {
        if (item is null) return;
        CancelButton.IsEnabled = false;
        queue.Cancel(item);
    }
}
