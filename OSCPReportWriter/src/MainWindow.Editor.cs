using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using WpfImage = System.Windows.Controls.Image;

namespace OSCPReportWriter;

/// <summary>Main window: the section editor (paste / drop, screenshots, formatting toolbar, tables).</summary>
public partial class MainWindow
{
    // ================= editor: paste / drop =================

    void Editor_PreviewCanExecute(object sender, CanExecuteRoutedEventArgs e)
    {
        if (e.Command != ApplicationCommands.Paste) return;
        try
        {
            e.CanExecute = Clipboard.ContainsText() || Clipboard.ContainsImage()
                || Clipboard.ContainsData("PNG") || Clipboard.ContainsFileDropList();
        }
        catch
        {
            e.CanExecute = false;
        }
        e.Handled = true;
    }

    void Editor_PreviewExecuted(object sender, ExecutedRoutedEventArgs e)
    {
        if (e.Command != ApplicationCommands.Paste) return;

        IDataObject? data;
        try { data = Clipboard.GetDataObject(); }
        catch { return; }
        if (data == null) return;

        // Content copied inside this editor keeps its formatting and images.
        if (data.GetDataPresent(DataFormats.XamlPackage) || data.GetDataPresent(DataFormats.Xaml))
            return;

        e.Handled = true;

        var text = data.GetDataPresent(DataFormats.UnicodeText) ? data.GetData(DataFormats.UnicodeText) as string : null;
        if (!string.IsNullOrEmpty(text))
        {
            PastePlainText(text);
            return;
        }

        if (DocHelper.ImageFromData(data) is { } image)
            InsertImage(image);
    }

    /// <summary>Pastes text without outside formatting, so it takes the style where the cursor is.</summary>
    void PastePlainText(string text)
    {
        if (Editor is not { } box) return;
        // terminal output: drop colour codes, control characters and trailing spaces
        text = DocSearch.CleanPastedText(text).Replace("\n", "\r\n");
        if (text.Length == 0) return;
        var sel = box.Selection;
        sel.Text = text;
        AutoLinkRange(box, sel.Start, sel.End);
        box.Selection.Select(sel.End, sel.End);
    }

    void Editor_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Any(DocHelper.IsImageFile))
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }
    }

    void Editor_Drop(object sender, DragEventArgs e)
    {
        if (sender is not RichTextBox box || e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
        var images = files.Where(DocHelper.IsImageFile).ToList();
        if (images.Count == 0) return;
        e.Handled = true;
        if (box.GetPositionFromPoint(e.GetPosition(box), true) is { } pos) box.CaretPosition = pos;
        InsertImageFiles(images);
    }

    void InsertImage(BitmapSource src)
    {
        if (Editor is not { } box) return;
        src = DocHelper.PrepareImage(src);
        var imgPara = DocHelper.CreateImageParagraph(src);
        var caretPara = box.CaretPosition.Paragraph;

        if (caretPara == null)
        {
            box.Document.Blocks.Add(imgPara);
            var after = DocHelper.NewParagraph("", BlockStyle.Normal);
            box.Document.Blocks.Add(after);
            box.CaretPosition = after.ContentStart;
        }
        else if (DocHelper.IsEmpty(caretPara))
        {
            // empty line: image goes here, cursor stays on the empty line below it
            caretPara.SiblingBlocks.InsertBefore(caretPara, imgPara);
            box.CaretPosition = caretPara.ContentStart;
        }
        else
        {
            caretPara.SiblingBlocks.InsertAfter(caretPara, imgPara);
            var after = DocHelper.NewParagraph("", BlockStyle.Normal);
            imgPara.SiblingBlocks.InsertAfter(imgPara, after);
            box.CaretPosition = after.ContentStart;
        }

        Edited();
        box.Focus();
    }

    void InsertImageFiles(IEnumerable<string> files)
    {
        foreach (var f in files)
        {
            try { InsertImage(DocHelper.FromBytes(File.ReadAllBytes(f))); }
            catch (Exception ex) { MessageBox.Show(this, $"Could not load {Path.GetFileName(f)}:\n\n{ex.Message}", Title); }
        }
    }

    // ================= editor: screenshots =================

    void Editor_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not RichTextBox box) return;
        if (Keyboard.Modifiers == ModifierKeys.Control && DocHelper.LinkAt(box.GetPositionFromPoint(e.GetPosition(box), true)) is { NavigateUri: { } uri })
        {
            OpenLink(uri);
            e.Handled = true;
            return;
        }
        if (e.ClickCount != 2) return;
        foreach (var img in DocHelper.Images(box.Document))
        {
            if (!img.IsVisible) continue;
            var p = e.GetPosition(img);
            if (p.X >= 0 && p.Y >= 0 && p.X <= img.ActualWidth && p.Y <= img.ActualHeight)
            {
                e.Handled = true;
                EditImage(img);
                return;
            }
        }
    }

    void EditImage_Click(object sender, RoutedEventArgs e) => EditImageAtCaret();

    void EditImageAtCaret()
    {
        if (Editor is not { } box) return;
        var img = DocHelper.ImageAt(box.Selection.Start) ?? DocHelper.ImageAt(box.Selection.End) ?? DocHelper.ImageAt(box.CaretPosition);
        if (img == null)
        {
            Dialogs.Info(this, "Edit Screenshot", "Click on a screenshot first (or just double-click it).");
            return;
        }
        EditImage(img);
    }

    void EditImage(WpfImage img)
    {
        if (img.Source is not BitmapSource bs) return;
        double width = double.IsNaN(img.Width) || img.Width <= 0 ? DocHelper.DefaultWidth(bs) : img.Width;
        if (!ImageEditorWindow.Edit(this, bs, width, out var result, out var newWidth) || result == null) return;
        img.Source = result;
        img.Width = newWidth;
        Edited();
        Status("Screenshot updated");
    }


    // ================= editor: links =================

    /// <summary>After a space or Enter, a web address just written becomes a link.</summary>
    void Editor_KeyUp(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Space or Key.Enter or Key.Tab) || sender is not RichTextBox box) return;
        var here = box.CaretPosition.Paragraph;
        if (here != null) DocHelper.AutoLink(here);
        // Enter: the address is at the end of the paragraph before
        if (e.Key == Key.Enter && here?.PreviousBlock is Paragraph before) DocHelper.AutoLink(before);
    }

    static void AutoLinkRange(RichTextBox box, TextPointer start, TextPointer end)
    {
        foreach (var p in DocHelper.AllParagraphs(box.Document.Blocks).ToList())
            if (p.ContentEnd.CompareTo(start) >= 0 && p.ContentStart.CompareTo(end) <= 0)
                DocHelper.AutoLink(p);
    }

    void Link_Click(object sender, RoutedEventArgs e) => EditLink();

    /// <summary>
    /// Ctrl+K: makes the selected words a link, changes the link the cursor is in (empty = remove it), or inserts
    /// an address as a link when nothing is selected.
    /// </summary>
    void EditLink()
    {
        if (Editor is not { } box) return;
        var sel = box.Selection;
        var existing = DocHelper.LinkAt(sel.Start) ?? DocHelper.LinkAt(sel.End);

        if (existing != null)
        {
            var answer = Dialogs.Ask(this, "Edit link", "Web address (leave empty to remove the link):", existing.NavigateUri?.OriginalString ?? "");
            if (answer == null) return;
            if (answer.Trim().Length == 0)
            {
                DocHelper.Unlink(existing);
                Status("Link removed");
                return;
            }
            if (DocHelper.NormalizeUrl(answer) is not { } changed) { BadUrl(answer); return; }
            existing.NavigateUri = new Uri(changed);
            Edited();
            Status("Link changed");
            return;
        }

        if (sel.Start.Paragraph != sel.End.Paragraph)
        {
            Dialogs.Info(this, "Link", "Select words inside one paragraph to make them a link.");
            return;
        }
        if (sel.Start.Paragraph is { } para && DocHelper.Classify(para) == BlockStyle.Code)
        {
            Dialogs.Info(this, "Link", "Code blocks cannot hold links. Addresses in code are clickable in the PDF anyway.");
            return;
        }

        var selected = sel.Text.Trim();
        var initial = DocHelper.NormalizeUrl(selected) != null ? selected : "https://";
        var url = Dialogs.Ask(this, "Add link", selected.Length > 0 ? $"Web address for \"{Shorten(selected)}\":" : "Web address to insert:", initial);
        if (url == null) return;
        if (DocHelper.NormalizeUrl(url) is not { } address) { BadUrl(url); return; }

        if (sel.IsEmpty) DocHelper.InsertLink(sel.Start, address);
        else DocHelper.MakeLink(sel.Start, sel.End, address);
        box.Selection.Select(sel.End, sel.End);
        box.Focus();
        Status("Link added – Ctrl+click it to open");
    }

    static string Shorten(string s) => s.Length > 40 ? s[..40] + "…" : s;

    void BadUrl(string text) =>
        Dialogs.Info(this, "Link", $"\"{Shorten(text)}\" is not a web address.\n\nUse something like https://example.com, example.com or name@example.com.");

    void OpenLink(Uri uri)
    {
        try { Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }); }
        catch (Exception ex) { Dialogs.Info(this, "Link", "Could not open the link:\n\n" + ex.Message); }
    }
    // ================= editor: toolbar =================

    List<Paragraph> SelectedParagraphs()
    {
        if (Editor is not { } box) return new();
        var all = DocHelper.AllParagraphs(box.Document.Blocks).ToList();
        int i = box.Selection.Start.Paragraph is { } s ? all.IndexOf(s) : -1;
        int j = box.Selection.End.Paragraph is { } en ? all.IndexOf(en) : -1;
        if (i < 0 && j < 0) return new();
        if (i < 0) i = j;
        if (j < 0) j = i;
        return all.GetRange(Math.Min(i, j), Math.Abs(j - i) + 1);
    }

    void ApplyBlockStyle(BlockStyle style)
    {
        if (EditorPanel.Visibility != Visibility.Visible || Editor is not { } box) return;
        var paras = SelectedParagraphs();
        if (paras.Count == 0)
        {
            var p = DocHelper.NewParagraph("", style);
            box.Document.Blocks.Add(p);
            box.CaretPosition = p.ContentStart;
        }
        foreach (var p in paras) DocHelper.ApplyStyle(p, style);
        Edited();
        box.Focus();
    }

    void Heading_Click(object sender, RoutedEventArgs e) => ApplyBlockStyle(BlockStyle.Heading);
    void Subheading_Click(object sender, RoutedEventArgs e) => ApplyBlockStyle(BlockStyle.Subheading);
    void Normal_Click(object sender, RoutedEventArgs e) => ApplyBlockStyle(BlockStyle.Normal);
    void Code_Click(object sender, RoutedEventArgs e) => ApplyBlockStyle(BlockStyle.Code);
    void Caption_Click(object sender, RoutedEventArgs e) => ApplyBlockStyle(BlockStyle.Caption);

    void RunEditing(RoutedUICommand cmd)
    {
        if (Editor is not { } box) return;
        cmd.Execute(null, box);
        Edited();
        box.Focus();
    }

    void Bold_Click(object sender, RoutedEventArgs e) => RunEditing(EditingCommands.ToggleBold);
    void Italic_Click(object sender, RoutedEventArgs e) => RunEditing(EditingCommands.ToggleItalic);
    void Underline_Click(object sender, RoutedEventArgs e) => RunEditing(EditingCommands.ToggleUnderline);
    void Bullets_Click(object sender, RoutedEventArgs e) => RunEditing(EditingCommands.ToggleBullets);
    void Numbers_Click(object sender, RoutedEventArgs e) => RunEditing(EditingCommands.ToggleNumbering);

    void InlineCode_Click(object sender, RoutedEventArgs e) => ToggleInlineCode();

    void ToggleInlineCode()
    {
        if (Editor is not { } box) return;
        var sel = box.Selection;
        if (sel.IsEmpty) return;
        bool isMono = sel.GetPropertyValue(TextElement.FontFamilyProperty) is FontFamily f && DocHelper.IsMono(f);
        if (isMono)
        {
            sel.ApplyPropertyValue(TextElement.FontFamilyProperty, DocHelper.BodyFont);
            sel.ApplyPropertyValue(TextElement.BackgroundProperty, Brushes.Transparent);
            sel.ApplyPropertyValue(FrameworkElement.LanguageProperty, box.Document.Language);
        }
        else
        {
            sel.ApplyPropertyValue(TextElement.FontFamilyProperty, DocHelper.MonoFont);
            sel.ApplyPropertyValue(TextElement.BackgroundProperty, DocHelper.CodeBackground);
            sel.ApplyPropertyValue(FrameworkElement.LanguageProperty, DocHelper.NoSpellLanguage);
        }
        Edited();
        box.Focus();
    }

    // ================= tables =================

    void Table_Click(object sender, RoutedEventArgs e)
    {
        if (Editor is not { } box || sender is not Button button) return;
        var at = TableHelper.At(box.CaretPosition);
        bool inTable = at != null;

        var menu = new ContextMenu { PlacementTarget = button, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        void Item(string header, Action action, bool enabled = true, bool? check = null)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled };
            if (check != null) { mi.IsCheckable = true; mi.IsChecked = check.Value; }
            mi.Click += (_, _) => action();
            menu.Items.Add(mi);
        }

        Item("Insert table…", InsertTable);
        menu.Items.Add(new Separator());
        Item("Add row above", () => TableEdit(t => AddRow(t, false)), inTable);
        Item("Add row below", () => TableEdit(t => AddRow(t, true)), inTable);
        Item("Add column left", () => TableEdit(t => AddColumn(t, false)), inTable);
        Item("Add column right", () => TableEdit(t => AddColumn(t, true)), inTable);
        menu.Items.Add(new Separator());
        Item("Delete row", () => TableEdit(DeleteRow), inTable);
        Item("Delete column", () => TableEdit(DeleteColumn), inTable);
        Item("Header row", () => TableEdit(x => { TableHelper.SetHeader(x.Table, !TableHelper.HasHeader(x.Table)); return null; }),
             inTable, inTable && TableHelper.HasHeader(at!.Value.Table));
        menu.Items.Add(new Separator());
        Item("Delete table", () => TableEdit(DeleteTable), inTable);
        if (!inTable)
            menu.Items.Add(new MenuItem { Header = "(put the cursor in a table to change it)", IsEnabled = false });
        menu.IsOpen = true;
    }

    /// <summary>Runs a change on the table at the cursor; the change returns where the cursor should go.</summary>
    void TableEdit(Func<(Table Table, TableRow Row, TableCell Cell), TextPointer?> change)
    {
        if (Editor is not { } box || TableHelper.At(box.CaretPosition) is not { } at) return;
        var caret = change(at);
        if (caret != null) box.CaretPosition = caret;
        Edited();
        box.Focus();
    }

    static TextPointer CellStart(TableCell cell) =>
        cell.Blocks.FirstBlock is Paragraph p ? p.ContentStart : cell.ContentStart;

    static TextPointer? Start(TableCell? cell) => cell == null ? null : CellStart(cell);

    TextPointer? AddRow((Table Table, TableRow Row, TableCell Cell) at, bool below) =>
        Start(TableHelper.AddRow(at.Table, at.Row, at.Cell, below));

    TextPointer? AddColumn((Table Table, TableRow Row, TableCell Cell) at, bool right) =>
        Start(TableHelper.AddColumn(at.Table, at.Row, at.Cell, right));

    TextPointer? DeleteRow((Table Table, TableRow Row, TableCell Cell) at) =>
        TableHelper.Rows(at.Table).Count() <= 1 ? DeleteTable(at) : Start(TableHelper.DeleteRow(at.Table, at.Row, at.Cell));

    TextPointer? DeleteColumn((Table Table, TableRow Row, TableCell Cell) at) =>
        TableHelper.ColumnCount(at.Table) <= 1 ? DeleteTable(at) : Start(TableHelper.DeleteColumn(at.Table, at.Row, at.Cell));

    TextPointer? DeleteTable((Table Table, TableRow Row, TableCell Cell) at)
    {
        if (!Dialogs.Confirm(this, "Delete table", "Delete this table and everything in it?")) return null;
        var t = at.Table;
        var siblings = t.SiblingBlocks;
        var next = t.NextBlock ?? t.PreviousBlock;
        siblings!.Remove(t);
        if (next == null)
        {
            next = DocHelper.NewParagraph("", BlockStyle.Normal);
            siblings.Add(next);
        }
        return next.ContentStart;
    }

    void InsertTable()
    {
        if (Editor is not { } box || Dialogs.AskTable(this) is not { } size) return;
        var table = TableHelper.Create(size.Rows, size.Cols, size.Header);

        // insert next to the top-level block the cursor is in (never inside another table)
        Block? anchor = TableHelper.At(box.CaretPosition)?.Table ?? (Block?)box.CaretPosition.Paragraph;

        if (anchor == null)
        {
            box.Document.Blocks.Add(table);
            box.Document.Blocks.Add(DocHelper.NewParagraph("", BlockStyle.Normal));
        }
        else if (anchor is Paragraph p && DocHelper.IsEmpty(p))
        {
            // empty line: the table goes here and the empty line stays below it for the next text
            p.SiblingBlocks.InsertBefore(p, table);
        }
        else
        {
            anchor.SiblingBlocks.InsertAfter(anchor, table);
            if (table.NextBlock == null || table.NextBlock is Table)
                table.SiblingBlocks.InsertAfter(table, DocHelper.NewParagraph("", BlockStyle.Normal));
        }

        if (TableHelper.CellAt(table, 0, 0) is { } first) box.CaretPosition = CellStart(first);
        Edited();
        box.Focus();
    }

    void InsertImage_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "Images|*.png;*.jpg;*.jpeg;*.bmp;*.gif", Multiselect = true };
        if (dlg.ShowDialog(this) != true) return;
        InsertImageFiles(dlg.FileNames);
    }

    void Spell_Changed(object sender, RoutedEventArgs e)
    {
        bool on = SpellBox.IsChecked == true;
        foreach (var st in editors.Values) SpellCheck.SetIsEnabled(st.Box, on);
    }
}
