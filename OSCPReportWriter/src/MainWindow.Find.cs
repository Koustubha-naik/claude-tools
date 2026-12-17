using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Automation;
using System.Windows.Threading;
using WpfImage = System.Windows.Controls.Image;

namespace OSCPReportWriter;

/// <summary>Main window: find and replace across the whole report.</summary>
public partial class MainWindow
{
    // ================= find / replace =================

    FindReplaceWindow? findWindow;

    void Find_Click(object sender, RoutedEventArgs e) => ShowFind(true);

    void ShowFind(bool replace)
    {
        if (findWindow == null)
        {
            findWindow = new FindReplaceWindow { Owner = this };
            findWindow.FindNextRequested += () => FindNext();
            findWindow.ReplaceRequested += ReplaceOne;
            findWindow.ReplaceAllRequested += ReplaceAll;
            findWindow.Closed += (_, _) => findWindow = null;
        }

        // a short, single-line selection becomes the search text
        string? initial = null;
        if (Editor is { } box && !box.Selection.IsEmpty)
        {
            var sel = box.Selection.Text.Trim();
            if (sel.Length is > 0 and <= 100 && !sel.Contains('\n')) initial = sel;
        }
        findWindow.Prepare(initial, replace);
        findWindow.Show();
        findWindow.Activate();
    }

    StringComparison FindComparison =>
        findWindow?.MatchCase == true ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

    /// <summary>Every chapter / section, in the order of the left list.</summary>
    List<NavItem> DocumentItems() => nav.Where(n => n.HasDocument).ToList();

    /// <summary>Selects the next match after the cursor, moving on to the next sections and wrapping around.</summary>
    bool FindNext()
    {
        if (findWindow is not { } fw || fw.FindText.Length == 0) return false;
        var find = fw.FindText;
        var items = DocumentItems();
        if (items.Count == 0) return false;
        int cur = current != null ? items.IndexOf(current) : -1;

        if (cur >= 0 && Editor is { } box &&
            DocSearch.FindFrom(box.Document, box.Selection.End, find, FindComparison) is { } here)
        {
            ShowMatch(items[cur], here);
            return true;
        }

        int startIdx = cur < 0 ? 0 : cur + 1;
        for (int k = 0; k < items.Count; k++)
        {
            var it = items[(startIdx + k) % items.Count];
            var st = GetEditor(it.Key!, it.Template);
            if (DocSearch.FindFrom(st.Box.Document, null, find, FindComparison) is { } m)
            {
                ShowMatch(it, m);
                return true;
            }
        }
        fw.SetStatus($"\"{find}\" was not found.");
        return false;
    }

    void ShowMatch(NavItem item, TextRange match)
    {
        if (current != item) SelectNav(item.Id);
        if (Editor is not { } box) return;
        box.Selection.Select(match.Start, match.End);
        var title = item.Machine != null ? $"{item.Machine.Name} › {item.Title}" : item.Title;
        findWindow?.SetStatus("Found in " + title);
        Dispatcher.BeginInvoke(() =>
        {
            (match.Start.Parent as FrameworkContentElement)?.BringIntoView();
            findWindow?.Activate(); // keep typing in the Find window, not in the editor
        }, DispatcherPriority.Background);
    }

    void ReplaceOne()
    {
        if (findWindow is not { } fw || fw.FindText.Length == 0) return;
        if (Editor is { } box && DocSearch.Same(box.Selection.Text, fw.FindText, fw.MatchCase))
        {
            box.Selection.Text = fw.ReplaceText;
            box.Selection.Select(box.Selection.End, box.Selection.End);
            Edited();
        }
        FindNext();
    }

    void ReplaceAll()
    {
        if (findWindow is not { } fw || fw.FindText.Length == 0) return;
        var find = fw.FindText;
        var repl = fw.ReplaceText;
        var cmp = FindComparison;

        // count first, so the user knows what will change
        var items = DocumentItems();
        int inDocs = 0, sections = 0;
        foreach (var it in items)
        {
            int n = DocSearch.FindAll(GetEditor(it.Key!, it.Template).Box.Document, find, cmp).Count;
            inDocs += n;
            if (n > 0) sections++;
        }
        int inFields = report.Info.Machines.Sum(m =>
            Count(m.Name, find, cmp) + Count(m.Ip, find, cmp) +
            m.Extras.Sum(x => Count(x.Name, find, cmp) + Count(x.Value, find, cmp)));

        if (inDocs + inFields == 0)
        {
            fw.SetStatus($"\"{find}\" was not found.");
            return;
        }
        var where = $"{inDocs} in {sections} section(s)" + (inFields > 0 ? $" and {inFields} in machine details" : "");
        if (!Dialogs.Confirm(fw, "Replace all", $"Replace \"{find}\" with \"{repl}\"?\n\n{where}.\n\n" +
                                               "(Ctrl+Z in a section undoes the change in that section.)"))
            return;

        foreach (var it in items)
        {
            var st = GetEditor(it.Key!, it.Template);
            if (DocSearch.ReplaceAll(st.Box.Document, find, repl, cmp) > 0) st.Changed = true;
        }
        foreach (var m in report.Info.Machines)
        {
            m.Name = m.Name.Replace(find, repl, cmp);
            m.Ip = m.Ip.Replace(find, repl, cmp);
            foreach (var x in m.Extras)
            {
                x.Name = x.Name.Replace(find, repl, cmp);
                x.Value = x.Value.Replace(find, repl, cmp);
            }
        }

        MarkDirty();
        if (inFields > 0) RebuildNav(current?.Id); // machine titles in the list changed
        fw.SetStatus($"Replaced {inDocs + inFields}: {where}.");
    }

    static int Count(string text, string find, StringComparison cmp)
    {
        int n = 0, at = 0;
        while (find.Length > 0 && (at = text.IndexOf(find, at, cmp)) >= 0) { n++; at += find.Length; }
        return n;
    }
}
