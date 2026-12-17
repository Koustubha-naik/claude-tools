using System.Windows;
using System.Windows.Controls;

namespace OSCPReportWriter;

/// <summary>Small dialogs built in code.</summary>
public static class Dialogs
{
    static Window MakeWindow(Window? owner, string title, double width) => new()
    {
        Title = title,
        Owner = owner,
        Width = width,
        SizeToContent = SizeToContent.Height,
        ResizeMode = ResizeMode.NoResize,
        WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
        ShowInTaskbar = false,
    };

    static Button MakeButton(string text, bool primary = false) => new()
    {
        Content = text,
        MinWidth = 90,
        Padding = new Thickness(14, 5, 14, 5),
        Margin = new Thickness(8, 0, 0, 0),
        IsDefault = primary,
        FontWeight = primary ? FontWeights.SemiBold : FontWeights.Normal,
    };

    /// <summary>Asks for one line of text. Returns null when cancelled.</summary>
    public static string? Ask(Window? owner, string title, string prompt, string initial = "")
    {
        var w = MakeWindow(owner, title, 440);
        var box = new TextBox { Text = initial, Margin = new Thickness(0, 6, 0, 16) };
        var ok = MakeButton("OK", primary: true);
        var cancel = MakeButton("Cancel");
        cancel.IsCancel = true;
        ok.Click += (_, _) => w.DialogResult = true;

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var panel = new StackPanel { Margin = new Thickness(20) };
        panel.Children.Add(new TextBlock { Text = prompt, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(box);
        panel.Children.Add(buttons);
        w.Content = panel;
        w.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };

        return w.ShowDialog() == true && box.Text.Trim().Length > 0 ? box.Text.Trim() : null;
    }

    /// <summary>Asks for the size of a new table. Returns null when cancelled.</summary>
    public static (int Rows, int Cols, bool Header)? AskTable(Window owner)
    {
        var w = MakeWindow(owner, "Insert table", 360);
        TextBox Num(string v) => new() { Text = v, Width = 70, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 12) };
        var rows = Num("3");
        var cols = Num("3");
        var header = new CheckBox { Content = "First row is a header (bold, repeated on each page)", IsChecked = true, Margin = new Thickness(0, 0, 0, 16) };
        var ok = MakeButton("Insert", primary: true);
        var cancel = MakeButton("Cancel");
        cancel.IsCancel = true;
        ok.Click += (_, _) => w.DialogResult = true;

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        var panel = new StackPanel { Margin = new Thickness(20) };
        panel.Children.Add(new TextBlock { Text = "Rows" });
        panel.Children.Add(rows);
        panel.Children.Add(new TextBlock { Text = "Columns" });
        panel.Children.Add(cols);
        panel.Children.Add(header);
        panel.Children.Add(buttons);
        w.Content = panel;
        w.Loaded += (_, _) => { rows.Focus(); rows.SelectAll(); };

        if (w.ShowDialog() != true) return null;
        if (!int.TryParse(rows.Text.Trim(), out int r) || !int.TryParse(cols.Text.Trim(), out int c)) return null;
        return (Math.Clamp(r, 1, 100), Math.Clamp(c, 1, 12), header.IsChecked == true);
    }

    /// <summary>
    /// Asks which template to start a new report from. Returns a style id (see <see cref="ReportStyles.All"/>),
    /// "open" to open an existing report instead, or null when cancelled.
    /// </summary>
    public static string? ChooseTemplate(Window? owner, bool offerOpen)
    {
        var w = MakeWindow(owner, "New report", 620);
        string? result = null;

        var grid = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2, Margin = new Thickness(0, 12, 0, 12) };
        foreach (var style in ReportStyles.All)
        {
            var colour = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(style.Accent);
            var text = new StackPanel { Margin = new Thickness(12, 2, 4, 2) };
            text.Children.Add(new TextBlock { Text = style.Name, FontSize = 16, FontWeight = FontWeights.SemiBold });
            text.Children.Add(new TextBlock { Text = style.Description, TextWrapping = TextWrapping.Wrap, Opacity = 0.7, Margin = new Thickness(0, 4, 0, 0) });
            var content = new DockPanel { LastChildFill = true };
            var strip = new Border { Width = 6, CornerRadius = new CornerRadius(3), Background = new System.Windows.Media.SolidColorBrush(colour) };
            DockPanel.SetDock(strip, Dock.Left);
            content.Children.Add(strip);
            content.Children.Add(text);

            var card = new Button
            {
                Content = content,
                Margin = new Thickness(6),
                Padding = new Thickness(10),
                MinHeight = 96,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Top,
                ToolTip = style.Description,
            };
            System.Windows.Automation.AutomationProperties.SetName(card, style.Name);
            var id = style.Id;
            card.Click += (_, _) => { result = id; w.DialogResult = true; };
            grid.Children.Add(card);
        }

        var buttons = new DockPanel { LastChildFill = false };
        if (offerOpen)
        {
            var open = MakeButton("Open an existing report…");
            open.Margin = new Thickness(6, 0, 0, 0);
            open.Click += (_, _) => { result = "open"; w.DialogResult = true; };
            DockPanel.SetDock(open, Dock.Left);
            buttons.Children.Add(open);
        }
        var cancel = MakeButton("Cancel");
        cancel.IsCancel = true;
        DockPanel.SetDock(cancel, Dock.Right);
        buttons.Children.Add(cancel);

        var panel = new StackPanel { Margin = new Thickness(18) };
        panel.Children.Add(new TextBlock { Text = "Start a new report", FontSize = 20, FontWeight = FontWeights.SemiBold, Margin = new Thickness(6, 0, 0, 0) });
        panel.Children.Add(new TextBlock
        {
            Text = "Pick a starting structure. Everything can be renamed, added or deleted later, and the colour can be changed on the Exam Details page.",
            TextWrapping = TextWrapping.Wrap, Opacity = 0.7, Margin = new Thickness(6, 4, 0, 0),
        });
        panel.Children.Add(grid);
        panel.Children.Add(buttons);
        w.Content = panel;

        return w.ShowDialog() == true ? result : null;
    }

    public static void Info(Window owner, string title, string text) =>
        MessageBox.Show(owner, text, title, MessageBoxButton.OK, MessageBoxImage.Information);

    public static bool Confirm(Window owner, string title, string text) =>
        MessageBox.Show(owner, text, title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No)
        == MessageBoxResult.Yes;
}
