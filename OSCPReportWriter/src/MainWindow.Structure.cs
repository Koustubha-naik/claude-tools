using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Automation;
using System.Windows.Threading;
using WpfImage = System.Windows.Controls.Image;

namespace OSCPReportWriter;

/// <summary>Main window: adding, renaming, moving and deleting chapters, sections and machines.</summary>
public partial class MainWindow
{
    // ================= structure: add / rename / move / delete =================

    void AddMachine_Click(object sender, RoutedEventArgs e) => AddMachine();
    void AddChapter_Click(object sender, RoutedEventArgs e) => AddChapter();
    void AddSection_Click(object sender, RoutedEventArgs e) { if (current != null) AddSection(current); }
    void Rename_Click(object sender, RoutedEventArgs e) { if (current != null) Rename(current); }
    void MoveUp_Click(object sender, RoutedEventArgs e) { if (current != null) Move(current, -1); }
    void MoveDown_Click(object sender, RoutedEventArgs e) { if (current != null) Move(current, +1); }
    void Delete_Click(object sender, RoutedEventArgs e) { if (current != null) Delete(current); }

    void AddMachine()
    {
        var m = Sections.NewMachine($"Machine {report.Info.Machines.Count + 1}");
        report.Info.Machines.Add(m);
        MarkDirty();
        RebuildNav("machine:" + m.Id);
        Dispatcher.BeginInvoke(() => { MNameBox.Focus(); MNameBox.SelectAll(); }, DispatcherPriority.Input);
    }

    void AddChapter()
    {
        var title = Dialogs.Ask(this, "Add chapter", "Name of the new chapter:", "Appendix");
        if (title == null) return;
        var c = new Chapter { Title = title };

        // put it right after the selected chapter, otherwise before the machines
        var list = report.Info.Chapters;
        var near = current?.Chapter;
        if (near != null)
        {
            c.AfterMachines = near.AfterMachines;
            list.Insert(list.IndexOf(near) + 1, c);
        }
        else
        {
            int lastBefore = list.FindLastIndex(x => !x.AfterMachines);
            list.Insert(lastBefore + 1, c);
        }
        MarkDirty();
        RebuildNav(c.Key);
    }

    void AddSection(NavItem item)
    {
        var list = item.Kind switch
        {
            NavKind.Chapter => item.Chapter!.Sections,
            NavKind.Machine => item.Machine!.Sections,
            NavKind.Section => item.ParentSections,
            _ => null,
        };
        if (list == null) return;

        var title = Dialogs.Ask(this, "Add section", "Name of the new section:", "New Section");
        if (title == null) return;
        var s = new SectionInfo { Title = title };
        int at = item.Kind == NavKind.Section ? list.IndexOf(item.Section!) + 1 : list.Count;
        list.Insert(at, s);
        MarkDirty();
        RebuildNav(s.Key);
    }

    void Rename(NavItem item)
    {
        switch (item.Kind)
        {
            case NavKind.Chapter:
                var ct = Dialogs.Ask(this, "Rename chapter", "Chapter name:", item.Chapter!.Title);
                if (ct == null) return;
                item.Chapter.Title = ct;
                item.Title = ct;
                break;
            case NavKind.Section:
                var st = Dialogs.Ask(this, "Rename section", "Section name:", item.Section!.Title);
                if (st == null) return;
                item.Section.Title = st;
                item.Title = st;
                break;
            case NavKind.Machine:
                MNameBox.Focus();
                MNameBox.SelectAll();
                return;
            default:
                return;
        }
        MarkDirty();
        if (item == current && item.HasDocument) UpdateEditorHeader(item);
    }

    static bool Swap<T>(List<T> list, T value, int delta, Func<T, bool>? sameGroup = null)
    {
        int i = list.IndexOf(value);
        if (i < 0) return false;
        int j = i + delta;
        // skip over items of another group (chapters printed before vs. after the machines)
        while (j >= 0 && j < list.Count && sameGroup != null && !sameGroup(list[j])) j += delta;
        if (j < 0 || j >= list.Count) return false;
        (list[i], list[j]) = (list[j], list[i]);
        return true;
    }

    void Move(NavItem item, int delta)
    {
        bool moved = item.Kind switch
        {
            NavKind.Chapter => Swap(report.Info.Chapters, item.Chapter!, delta, c => c.AfterMachines == item.Chapter!.AfterMachines),
            NavKind.Section => Swap(item.ParentSections!, item.Section!, delta),
            NavKind.Machine => Swap(report.Info.Machines, item.Machine!, delta),
            _ => false,
        };
        if (!moved) return;
        MarkDirty();
        RebuildNav(item.Id);
    }

    void Delete(NavItem item)
    {
        int index = nav.IndexOf(item);
        string fallback = index > 0 ? nav[index - 1].Id : "cover";
        const string note = "\n\nThis cannot be undone.";

        switch (item.Kind)
        {
            case NavKind.Chapter:
                var c = item.Chapter!;
                var parts = c.Sections.Count == 0 ? "" : $" and its {c.Sections.Count} section(s)";
                if (!Dialogs.Confirm(this, "Delete chapter", $"Delete the chapter \"{c.Title}\"{parts}, with everything written in it?" + note)) return;
                report.Info.Chapters.Remove(c);
                foreach (var key in c.Sections.Select(x => x.Key).Append(c.Key)) RemoveDoc(key);
                break;

            case NavKind.Section:
                var s = item.Section!;
                if (!Dialogs.Confirm(this, "Delete section", $"Delete the section \"{s.Title}\" and everything written in it?" + note)) return;
                item.ParentSections!.Remove(s);
                RemoveDoc(s.Key);
                break;

            case NavKind.Machine:
                var m = item.Machine!;
                if (!Dialogs.Confirm(this, "Remove machine", $"Remove \"{m.Name}\" and everything written for it?" + note)) return;
                report.Info.Machines.Remove(m);
                foreach (var sec in m.Sections) RemoveDoc(sec.Key);
                fallback = "g_machines";
                break;

            default:
                return;
        }
        MarkDirty();
        RebuildNav(fallback);
    }

    void RemoveDoc(string key)
    {
        DropEditor(key);
        report.Docs.Remove(key);
    }

    void ChapterOption_Changed(object sender, RoutedEventArgs e)
    {
        if (loading || current?.Kind != NavKind.Chapter) return;
        if (current.Chapter!.NewPage != (NewPageBox.IsChecked == true))
        {
            current.Chapter.NewPage = NewPageBox.IsChecked == true;
            MarkDirty();
        }
        SetChapterOption(current.Chapter, OverviewBox.IsChecked == true, AfterBox.IsChecked == true);
    }

    void SetChapterOption(Chapter c, bool overview, bool after)
    {
        bool moved = c.AfterMachines != after;
        c.ShowOverview = overview;
        c.AfterMachines = after;
        MarkDirty();
        if (moved)
        {
            // keep the "after" chapters at the end of the list, in the order they were added
            report.Info.Chapters.Remove(c);
            if (after) report.Info.Chapters.Add(c);
            else report.Info.Chapters.Insert(report.Info.Chapters.FindLastIndex(x => !x.AfterMachines) + 1, c);
            RebuildNav(c.Key);
        }
        else if (current?.Chapter == c && current.Kind == NavKind.Chapter)
        {
            loading = true;
            OverviewBox.IsChecked = overview;
            loading = false;
        }
    }
}
