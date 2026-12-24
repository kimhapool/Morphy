using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace Morphy;

internal sealed class ShelfSearchWindow : UtilityWindow
{
    private readonly ListBox results;
    public string? SelectedText => (results.SelectedItem as Match)?.Text;

    private sealed record Match(string Text)
    {
        public string Preview
        {
            get
            {
                var preview = Text.Trim().ReplaceLineEndings(" ");
                return preview.Length <= 100 ? preview : preview[..100] + "…";
            }
        }
    }

    public ShelfSearchWindow(Window owner, IReadOnlyList<string> items) : base(owner, "보관함 검색", 440, 330)
    {
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var field = new TextBox { MinHeight = 34, Padding = new Thickness(7, 5, 7, 5), Margin = new Thickness(0, 0, 0, 8) };
        AutomationProperties.SetName(field, "검색어");
        var choose = View.Button("보관함에서 보기", () => DialogResult = true);
        choose.HorizontalAlignment = HorizontalAlignment.Left;
        choose.Margin = new Thickness(0, 8, 0, 0);
        results = new ListBox { DisplayMemberPath = nameof(Match.Preview) };
        ScrollViewer.SetVerticalScrollBarVisibility(results, ScrollBarVisibility.Auto);
        AutomationProperties.SetName(results, "검색 결과");
        ScrollViewer.SetHorizontalScrollBarVisibility(results, ScrollBarVisibility.Disabled);

        var panel = new DockPanel();
        DockPanel.SetDock(field, Dock.Top);
        DockPanel.SetDock(choose, Dock.Bottom);
        panel.Children.Add(field);
        panel.Children.Add(choose);
        panel.Children.Add(results);
        SetBody(panel);

        field.TextChanged += (_, _) => Refresh();
        results.SelectionChanged += (_, _) => choose.IsEnabled = SelectedText is not null;
        results.MouseDoubleClick += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject source &&
                ItemsControl.ContainerFromElement(results, source) is ListBoxItem) DialogResult = true;
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Down && field.IsKeyboardFocused && results.Items.Count > 0)
            {
                if (results.ItemContainerGenerator.ContainerFromIndex(results.SelectedIndex) is ListBoxItem item)
                {
                    item.Focus();
                    e.Handled = true;
                }
            }
            if (e.Key != Key.Enter || SelectedText is null) return;
            e.Handled = true;
            DialogResult = true;
        };
        Loaded += (_, _) => field.Focus();
        Refresh();

        void Refresh()
        {
            var query = field.Text.Trim();
            var matches = items.Where(text => text.Contains(query, StringComparison.OrdinalIgnoreCase))
                .Select(text => new Match(text)).ToArray();
            results.ItemsSource = matches;
            results.SelectedIndex = matches.Length > 0 ? 0 : -1;
            choose.IsEnabled = matches.Length > 0;
        }
    }
}
