using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace OSTROVOK;

public partial class MainWindow
{
    internal bool HasAvailableRelease => availableRelease != null;
}

internal sealed partial class SettingsWindow
{
    private readonly TextBox query = new() { Height = 32, Padding = new Thickness(6, 3, 6, 3) };
    private readonly System.Windows.Shapes.Ellipse updateDot = new() { Width = 6, Height = 6, Margin = new Thickness(8,0,0,0) };
    private readonly System.Windows.Shapes.Ellipse updatePageDot = new() { Width = 6, Height = 6, Margin = new Thickness(8,0,0,0) };
    private readonly List<(int Page, string Label)> searchIndex = [];
    private bool clearing;

    private void BuildSidebar(StackPanel brand)
    {
        brand.Margin = new Thickness(16, 16, 16, 10);
        var field = new Grid { Margin = new Thickness(0,12,0,0) };
        var prompt = new TextBlock { Text = "Поиск настроек", IsHitTestVisible = false, Margin = new Thickness(8,0,0,0), VerticalAlignment = VerticalAlignment.Center };
        prompt.SetResourceReference(ForegroundProperty,"Muted");
        System.Windows.Automation.AutomationProperties.SetName(query, prompt.Text);
        field.Children.Add(query);
        field.Children.Add(prompt);
        brand.Children.Add(field);
        DockPanel.SetDock(brand, Dock.Top);
        sidebar.Children.Add(brand);
        var version = new TextBlock { Text = "Версия " + typeof(App).Assembly.GetName().Version!.ToString(3), FontSize = 12, Margin = new Thickness(20,8,0,12) };
        version.SetResourceReference(ForegroundProperty,"Muted");
        DockPanel.SetDock(version, Dock.Bottom);
        sidebar.Children.Add(version);
        updateDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty,"Accent");
        updatePageDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty,"Accent");
        RefreshUpdateDot();
        foreach (var entry in SettingsCategories)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new TextBlock { Text = entry.Title });
            if (entry.Pages.Contains(11)) row.Children.Add(updateDot);
            var item = new ListBoxItem { Content = row, Padding = new Thickness(10,8,4,8),
                Margin = new Thickness(0,0,0,1) };
            System.Windows.Automation.AutomationProperties.SetName(item,entry.Title);
            item.PreviewMouseLeftButtonDown += (_, _) => { if (item.IsSelected && query.Text.Length > 0) SelectPage(selectedPageId); };
            navigation.Items.Add(item);
        }
        query.TextChanged += (_, _) =>
        {
            prompt.Visibility = query.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (!clearing) ShowMatches();
        };
        query.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { query.Clear(); e.Handled = true; }
            if (e.Key == Key.Enter && query.Text.Trim().Length > 0 && page.Content is StackPanel results &&
                results.Children.OfType<Button>().FirstOrDefault() is Button first)
            { e.Handled = true; first.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); }
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
            { query.Focus(); query.SelectAll(); e.Handled = true; }
        };
    }

    private void RefreshUpdateDot() => updateDot.Visibility = updatePageDot.Visibility =
        island.HasAvailableRelease ? Visibility.Visible : Visibility.Collapsed;

    private void BuildCategoryPages()
    {
        if (updatePageDot.Parent is StackPanel updateRow) updateRow.Children.Remove(updatePageDot);
        categoryPages.Children.Clear();
        int[] ids = SettingsCategories[navigation.SelectedIndex].Pages;
        categoryPages.Visibility = ids.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
        if (ids.Length == 1) return;

        foreach (int id in ids)
        {
            string title = SettingsPages.First(entry => entry.Id == id).Title;
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new TextBlock { Text = title, FontWeight = id == selectedPageId ? FontWeights.SemiBold : FontWeights.Normal });
            if (id == 11) row.Children.Add(updatePageDot);
            var button = new Button { Content = row, Margin = new Thickness(0,0,6,6), Padding = new Thickness(9,5,9,5) };
            System.Windows.Automation.AutomationProperties.SetName(button, title);
            System.Windows.Automation.AutomationProperties.SetItemStatus(button, id == selectedPageId ? "Открыт" : "");
            if (id == selectedPageId) button.SetResourceReference(BorderBrushProperty, "Accent");
            button.Click += (_, _) =>
            {
                if (id == selectedPageId) return;
                bool focused = button.IsKeyboardFocused;
                SelectPage(id);
                if (focused) categoryPages.Children.OfType<Button>().First(item =>
                    System.Windows.Automation.AutomationProperties.GetName(item) == title).Focus();
            };
            categoryPages.Children.Add(button);
        }
    }

    private void ClearQuery()
    {
        clearing = true;
        try { query.Clear(); } finally { clearing = false; }
    }

    private static void BindDependents(StackPanel parent, int start, bool inverse)
    {
        var toggle = (CheckBox)parent.Children[start - 1];
        var children = parent.Children.Cast<FrameworkElement>().Skip(start).ToArray();
        void Refresh()
        {
            foreach (var child in children)
            {
                child.Visibility = (toggle.IsChecked == true) != inverse ? Visibility.Visible : Visibility.Collapsed;
                child.Tag = toggle;
            }
        }
        toggle.Click += (_, _) => Refresh();
        Refresh();
    }

    private static string? LabelOf(FrameworkElement child) => child switch
    {
        TextBlock text when text.FontSize > 12 && text.TextWrapping == TextWrapping.NoWrap => text.Text,
        ContentControl { Content: string label } => label,
        DockPanel row => row.Children.OfType<TextBlock>().FirstOrDefault()?.Text,
        _ => System.Windows.Automation.AutomationProperties.GetName(child)
    };

    internal void RevealSetting(string label)
    {
        if (page.Content is not StackPanel panel) return;
        var target = panel.Children.OfType<FrameworkElement>().FirstOrDefault(c => LabelOf(c) == label);
        if (target?.Visibility == Visibility.Collapsed && target.Tag is CheckBox owner) target = owner;
        if (target == null) return;
        panel.UpdateLayout();
        pageScroll?.ScrollToVerticalOffset(Math.Max(0,target.TranslatePoint(new Point(),panel).Y-20));
        if (target.Focusable) target.Focus();
    }

    private static string NormalizeQuery(string s) => s.ToLowerInvariant().Replace('ё','е').Replace("ютуб","youtube").Replace("дискорд","discord").Replace("стим","steam").Replace("рид алонг","read along");

    private void ShowMatches()
    {
        var terms = NormalizeQuery(query.Text).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (terms.Length == 0) { BuildPage(); return; }
        categoryPages.Visibility = Visibility.Collapsed;
        if (searchIndex.Count == 0)
        {
            foreach (var entry in SettingsPages)
            {

                var panel = CreateSection(entry.Id, indexing:true);
                foreach (var child in panel.Children.OfType<FrameworkElement>())
                    if (LabelOf(child) is string label && !string.IsNullOrWhiteSpace(label))
                        searchIndex.Add((entry.Id,label));
            }
            weatherCitiesPanel = null;
            discordStatus = null;
        }
        var results = new StackPanel();
        foreach (var entry in SettingsPages)
        {
            var matches = searchIndex.Where(x => x.Page == entry.Id && terms.All(NormalizeQuery(entry.Title + " " + x.Label).Contains))
                .Distinct().OrderByDescending(x => terms.All(NormalizeQuery(x.Label).Contains)).ToList();
            if (matches.Count == 0) continue;
            Section(results,entry.Title);
            foreach (var match in matches)
                Action(results,match.Label,() => { SelectPage(entry.Id); RevealSetting(match.Label); });
        }
        if (results.Children.Count == 0) Hint(results,"Ничего не найдено. Попробуйте другое слово.");
        PolishedMotion.CancelSwap(page);
        page.Content = results;
        pageScroll?.ScrollToTop();
    }
}
