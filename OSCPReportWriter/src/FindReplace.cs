using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace OSCPReportWriter;

/// <summary>Small floating Find / Replace window. The main window does the searching (it owns the editors).</summary>
public sealed class FindReplaceWindow : Window
{
    readonly TextBox findBox = new() { Margin = new Thickness(0, 4, 0, 10) };
    readonly TextBox replaceBox = new() { Margin = new Thickness(0, 4, 0, 10) };
    readonly CheckBox matchCase = new() { Content = "Match case", Margin = new Thickness(0, 0, 0, 12) };
    readonly TextBlock status = new() { Opacity = 0.7, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0), MinHeight = 18 };

    public event Action? FindNextRequested;
    public event Action? ReplaceRequested;
    public event Action? ReplaceAllRequested;

    public string FindText => findBox.Text;
    public string ReplaceText => replaceBox.Text;
    public bool MatchCase => matchCase.IsChecked == true;

    public FindReplaceWindow()
    {
        Title = "Find and Replace";
        Width = 420;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        Button Make(string text, Action? click, bool primary = false)
        {
            var b = new Button
            {
                Content = text, Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 0, 8, 0),
                FontWeight = primary ? FontWeights.SemiBold : FontWeights.Normal,
            };
            b.Click += (_, _) => click?.Invoke();
            return b;
        }

        var buttons = new WrapPanel();
        buttons.Children.Add(Make("Find next (Enter)", () => FindNextRequested?.Invoke(), primary: true));
        buttons.Children.Add(Make("Replace", () => ReplaceRequested?.Invoke()));
        buttons.Children.Add(Make("Replace all", () => ReplaceAllRequested?.Invoke()));
        buttons.Children.Add(Make("Close", Close));

        var panel = new StackPanel { Margin = new Thickness(18) };
        panel.Children.Add(new TextBlock { Text = "Find" });
        panel.Children.Add(findBox);
        panel.Children.Add(new TextBlock { Text = "Replace with" });
        panel.Children.Add(replaceBox);
        panel.Children.Add(matchCase);
        panel.Children.Add(buttons);
        panel.Children.Add(status);
        panel.Children.Add(new TextBlock
        {
            Text = "Searches every section of the report. Replace all also changes machine names, IPs and extra details.",
            Opacity = 0.55, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0),
        });
        Content = panel;

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { FindNextRequested?.Invoke(); e.Handled = true; }
            else if (e.Key == Key.Escape) { Close(); e.Handled = true; }
            else if (e.Key == Key.F3) { FindNextRequested?.Invoke(); e.Handled = true; }
        };
        findBox.TextChanged += (_, _) => SetStatus("");
    }

    /// <summary>Opens with <paramref name="initial"/> as the search text; focuses the replace box when asked.</summary>
    public void Prepare(string? initial, bool focusReplace)
    {
        if (!string.IsNullOrEmpty(initial)) findBox.Text = initial;
        var box = focusReplace && findBox.Text.Length > 0 ? replaceBox : findBox;
        Dispatcher.BeginInvoke(() => { box.Focus(); box.SelectAll(); }, System.Windows.Threading.DispatcherPriority.Input);
    }

    public void SetStatus(string text) => status.Text = text;
}
