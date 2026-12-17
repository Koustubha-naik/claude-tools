using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Automation;
using System.Windows.Threading;
using WpfImage = System.Windows.Controls.Image;

namespace OSCPReportWriter;

public partial class MainWindow : Window
{
    const string FileFilter = "OSCP Report (*.oscpr)|*.oscpr";

    Report report = Report.CreateNew();
    string? filePath;
    bool dirty;
    bool loading;
    long changes, recoveryChanges;
    NavItem? current;

    /// <summary>One editor per opened section, kept alive so each section keeps its own undo history.</summary>
    sealed class EditorState
    {
        public required RichTextBox Box { get; init; }
        public required string Key { get; init; }
        public bool Changed { get; set; }
    }

    readonly Dictionary<string, EditorState> editors = new();
    EditorState? active;

    readonly ObservableCollection<NavItem> nav = new();
    readonly DispatcherTimer autosave = new() { Interval = TimeSpan.FromSeconds(60) };

    public MainWindow(string? openPath)
    {
        InitializeComponent();

        Nav.ItemsSource = nav;
        MCategoryBox.ItemsSource = Categories.All;

        autosave.Tick += (_, _) => Autosave();
        autosave.Start();

        if (openPath != null) OpenFile(openPath);
        else if (!TryRecover())
        {
            NewReport("empty");
            Loaded += (_, _) => Dispatcher.BeginInvoke(() => ChooseNewReport(startup: true), DispatcherPriority.ApplicationIdle);
        }
    }

    RichTextBox? Editor => active?.Box;

    // ================= report state =================

    void ResetEditors()
    {
        editors.Clear();
        active = null;
        EditorHost.Child = null;
    }

    void NewReport(string style)
    {
        report = Report.CreateNew(style);
        filePath = null;
        ResetEditors();
        dirty = false;
        RebuildNav("cover");
        UpdateTitle();
        Status("New report – press Ctrl+S to choose where to save it");
    }

    void OpenFile(string path)
    {
        try
        {
            var loaded = ReportStore.Load(path);
            report = loaded;
            filePath = path;
            ResetEditors();
            dirty = false;
            RebuildNav("cover");
            UpdateTitle();
            Status("Opened " + Path.GetFileName(path));
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Could not open the file:\n\n" + ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
            if (nav.Count == 0) NewReport("empty");
        }
    }

    /// <summary>Offers to restore an untitled report that was autosaved but never saved to a file.</summary>
    bool TryRecover()
    {
        var path = ReportStore.RecoveryPath;
        if (!File.Exists(path)) return false;
        var when = File.GetLastWriteTime(path);
        var answer = MessageBox.Show(
            $"An unsaved report from {when:dd MMM yyyy HH:mm} was found (the app was closed before it was saved).\n\nRecover it?",
            "OSCP Report Writer", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.Yes);
        if (answer != MessageBoxResult.Yes)
        {
            ReportStore.DeleteRecovery();
            return false;
        }
        try
        {
            report = ReportStore.Load(path);
            filePath = null;
            ResetEditors();
            dirty = true;
            RebuildNav("cover");
            UpdateTitle();
            Status("Recovered – press Ctrl+S to save it to a file");
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show("Could not recover it:\n\n" + ex.Message, "OSCP Report Writer");
            return false;
        }
    }

    void MarkDirty()
    {
        changes++;
        if (dirty) return;
        dirty = true;
        UpdateTitle();
    }

    /// <summary>Call after any change made to the open document from code.</summary>
    void Edited()
    {
        if (active != null) active.Changed = true;
        MarkDirty();
    }

    void UpdateTitle()
    {
        var name = filePath == null ? "Untitled" : Path.GetFileName(filePath);
        Title = $"{name}{(dirty ? " •" : "")} — OSCP Report Writer";
    }

    void Status(string text) => StatusText.Text = text;

    /// <summary>Stores every changed editor's document into the report.</summary>
    void CommitEditors()
    {
        foreach (var st in editors.Values.Where(s => s.Changed))
        {
            report.Docs[st.Key] = DocHelper.Serialize(st.Box.Document);
            st.Changed = false;
        }
    }

    EditorState GetEditor(string key, string? template)
    {
        if (editors.TryGetValue(key, out var st)) return st;

        var box = new RichTextBox
        {
            MaxWidth = 900,
            Margin = new Thickness(24, 18, 24, 0),
            Padding = new Thickness(44, 32, 44, 32),
            Background = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.FromRgb(0xE6, 0xE6, 0xE8)),
            BorderThickness = new Thickness(1),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            AcceptsTab = true,
            AllowDrop = true,
            IsInactiveSelectionHighlightEnabled = true, // Find keeps the match visible while its window has focus
        };
        SpellCheck.SetIsEnabled(box, SpellBox.IsChecked == true);
        var paraStyle = new Style(typeof(Paragraph));
        paraStyle.Setters.Add(new Setter(Block.MarginProperty, new Thickness(0, 0, 0, 8)));
        box.Resources.Add(typeof(Paragraph), paraStyle);
        box.Document = DocHelper.Load(report, key, template);
        DocHelper.MarkCodeNoSpell(box.Document);
        DocHelper.AutoLinkAll(box.Document); // addresses written before links existed show as links too

        st = new EditorState { Box = box, Key = key };
        var state = st;
        box.TextChanged += (_, _) => { state.Changed = true; MarkDirty(); };
        CommandManager.AddPreviewCanExecuteHandler(box, Editor_PreviewCanExecute);
        CommandManager.AddPreviewExecutedHandler(box, Editor_PreviewExecuted);
        box.PreviewMouseLeftButtonDown += Editor_PreviewMouseLeftButtonDown;
        box.PreviewDragOver += Editor_DragOver;
        box.PreviewDrop += Editor_Drop;
        box.KeyUp += Editor_KeyUp;

        editors[key] = st;
        return st;
    }

    void DropEditor(string key)
    {
        if (!editors.Remove(key, out var st)) return;
        if (active == st) { active = null; EditorHost.Child = null; }
    }

    // ================= navigation =================

    void RebuildNav(string? selectId)
    {
        nav.Clear();
        nav.Add(new NavItem { Id = "cover", Kind = NavKind.Cover, Title = "Exam Details" });

        foreach (var c in report.Info.Chapters.Where(c => !c.AfterMachines))
            AddChapterItems(c);

        nav.Add(new NavItem { Id = "g_machines", Kind = NavKind.Group, Title = "MACHINES" });
        foreach (var m in report.Info.Machines)
        {
            nav.Add(new NavItem { Id = "machine:" + m.Id, Kind = NavKind.Machine, Machine = m, Level = 0, Title = NavItem.MachineTitle(m) });
            foreach (var s in m.Sections)
                nav.Add(new NavItem
                {
                    Id = s.Key, Kind = NavKind.Section, Key = s.Key, Template = s.Template,
                    Machine = m, Section = s, Level = 1, Title = s.Title,
                });
        }

        var after = report.Info.Chapters.Where(c => c.AfterMachines).ToList();
        if (after.Count > 0)
        {
            nav.Add(new NavItem { Id = "g_after", Kind = NavKind.Group, Title = "AFTER THE MACHINES" });
            foreach (var c in after) AddChapterItems(c);
        }

        current = null;
        Nav.SelectedItem = FindSelectable(selectId);
    }

    void AddChapterItems(Chapter c)
    {
        nav.Add(new NavItem { Id = c.Key, Kind = NavKind.Chapter, Key = c.Key, Template = c.Template, Chapter = c, Level = 0, Title = c.Title });
        foreach (var s in c.Sections)
            nav.Add(new NavItem
            {
                Id = s.Key, Kind = NavKind.Section, Key = s.Key, Template = s.Template,
                Chapter = c, Section = s, Level = 1, Title = s.Title,
            });
    }

    /// <summary>The item with this id; for a group label, the first real item after it.</summary>
    NavItem FindSelectable(string? id)
    {
        int i = nav.ToList().FindIndex(n => n.Id == id);
        if (i < 0) return nav[0];
        for (int j = i; j < nav.Count; j++)
            if (nav[j].Selectable) return nav[j];
        for (int j = i; j >= 0; j--)
            if (nav[j].Selectable) return nav[j];
        return nav[0];
    }

    void SelectNav(string id)
    {
        var item = FindSelectable(id);
        Nav.SelectedItem = item;
        Nav.ScrollIntoView(item);
    }

    void Nav_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Nav.SelectedItem is not NavItem item || item == current) return;
        current = item;

        CoverPanel.Visibility = item.Kind == NavKind.Cover ? Visibility.Visible : Visibility.Collapsed;
        MachinePanel.Visibility = item.Kind == NavKind.Machine ? Visibility.Visible : Visibility.Collapsed;
        EditorPanel.Visibility = item.HasDocument ? Visibility.Visible : Visibility.Collapsed;

        loading = true;
        try
        {
            switch (item.Kind)
            {
                case NavKind.Cover:
                    StudentBox.Text = report.Info.StudentName;
                    OsidBox.Text = report.Info.Osid;
                    ReportTitleBox.Text = report.Info.Title;
                    SubtitleBox.Text = report.Info.Subtitle;
                    OsidLabel.Text = report.Info.Style == "offsec"
                        ? "OSID (e.g. OS-12345)"
                        : "Candidate / exam ID (optional)";
                    BuildColours();
                    ShowLogo();
                    EmailBox.Text = report.Info.Email;
                    DateBox.Text = report.Info.ExamDate;
                    break;

                case NavKind.Machine:
                    var m = item.Machine!;
                    MNameBox.Text = m.Name;
                    MIpBox.Text = m.Ip;
                    MCategoryBox.SelectedItem = m.Category;
                    MLocalBox.Text = m.LocalFlag;
                    MProofBox.Text = m.ProofFlag;
                    BuildExtras(m);
                    break;

                case NavKind.Chapter:
                case NavKind.Section:
                    active = GetEditor(item.Key!, item.Template);
                    EditorHost.Child = active.Box;
                    UpdateEditorHeader(item);
                    break;
            }
        }
        finally
        {
            loading = false;
        }

        if (item.HasDocument)
            Dispatcher.BeginInvoke(() => Editor?.Focus(), DispatcherPriority.Input);
    }

    void UpdateEditorHeader(NavItem item)
    {
        SectionTitle.Text = item.Kind switch
        {
            NavKind.Chapter => item.Title,
            _ when item.Machine != null => $"{item.Machine.Name} — {item.Title}",
            _ => $"{item.Chapter?.Title} — {item.Title}",
        };
        bool isChapter = item.Kind == NavKind.Chapter;
        ChapterOptions.Visibility = isChapter ? Visibility.Visible : Visibility.Collapsed;
        DeleteButton.ToolTip = isChapter ? "Delete chapter" : "Delete section";
        if (isChapter)
        {
            OverviewBox.IsChecked = item.Chapter!.ShowOverview;
            AfterBox.IsChecked = item.Chapter.AfterMachines;
            NewPageBox.IsChecked = item.Chapter.NewPage;
        }
    }

    // ---------- right-click menu ----------

    void Nav_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        for (var d = e.OriginalSource as DependencyObject; d != null;
             d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
        {
            if (d is ListBoxItem { DataContext: NavItem n } && n.Selectable)
            {
                Nav.SelectedItem = n;
                return;
            }
        }
    }

    void Nav_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        var menu = Nav.ContextMenu!;
        menu.Items.Clear();
        var item = current;

        void Add(string header, Action action, string? gesture = null)
        {
            var mi = new MenuItem { Header = header, InputGestureText = gesture ?? "" };
            mi.Click += (_, _) => action();
            menu.Items.Add(mi);
        }
        void Check(string header, bool value, Action<bool> set)
        {
            var mi = new MenuItem { Header = header, IsCheckable = true, IsChecked = value };
            mi.Click += (_, _) => set(mi.IsChecked);
            menu.Items.Add(mi);
        }
        void Sep() => menu.Items.Add(new Separator());

        switch (item?.Kind)
        {
            case NavKind.Chapter:
                var c = item.Chapter!;
                Add("Add section", () => AddSection(item));
                Add("Rename chapter…", () => Rename(item), "F2");
                Add("Move up", () => Move(item, -1));
                Add("Move down", () => Move(item, +1));
                Sep();
                Check("Show the machines / flags table here", c.ShowOverview, v => SetChapterOption(c, v, c.AfterMachines));
                Check("Print after the machines", c.AfterMachines, v => SetChapterOption(c, c.ShowOverview, v));
                Sep();
                Add("Add chapter", AddChapter);
                Add("Delete chapter…", () => Delete(item));
                break;

            case NavKind.Section:
                Add("Add section below", () => AddSection(item));
                Add("Rename section…", () => Rename(item), "F2");
                Add("Move up", () => Move(item, -1));
                Add("Move down", () => Move(item, +1));
                Sep();
                Add("Delete section…", () => Delete(item));
                break;

            case NavKind.Machine:
                Add("Add section", () => AddSection(item));
                Add("Move up", () => Move(item, -1));
                Add("Move down", () => Move(item, +1));
                Sep();
                Add("Add machine", AddMachine);
                Add("Remove machine…", () => Delete(item));
                break;

            default:
                Add("Add chapter", AddChapter);
                Add("Add machine", AddMachine);
                break;
        }
    }

    // ================= forms =================

    void Cover_Changed(object sender, TextChangedEventArgs e)
    {
        if (loading) return;
        report.Info.StudentName = StudentBox.Text;
        report.Info.Osid = OsidBox.Text;
        report.Info.Title = ReportTitleBox.Text;
        report.Info.Subtitle = SubtitleBox.Text;
        report.Info.Email = EmailBox.Text;
        report.Info.ExamDate = DateBox.Text;
        MarkDirty();
    }

    void Machine_Changed(object sender, RoutedEventArgs e)
    {
        if (loading || current?.Kind != NavKind.Machine || current.Machine is not { } m) return;
        m.Name = MNameBox.Text;
        m.Ip = MIpBox.Text.Trim();
        m.Category = MCategoryBox.SelectedItem as string ?? Categories.Standalone;
        m.LocalFlag = MLocalBox.Text.Trim();
        m.ProofFlag = MProofBox.Text.Trim();
        current.Title = NavItem.MachineTitle(m);
        MarkDirty();
    }

    // ----- machine extra details (user-defined rows in the PDF details table) -----

    void BuildExtras(Machine m, int focusIndex = -1)
    {
        ExtrasPanel.Children.Clear();
        for (int i = 0; i < m.Extras.Count; i++)
        {
            var field = m.Extras[i];
            var grid = new Grid { Margin = new Thickness(0, 6, 0, 0) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var name = new TextBox { Text = field.Name, Margin = new Thickness(0, 0, 6, 0), ToolTip = "Label, e.g. OS or Credentials" };
            var value = new TextBox
            {
                Text = field.Value, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
                ToolTip = "Value (Enter adds a new line)",
            };
            name.TextChanged += (_, _) => { if (loading) return; field.Name = name.Text; MarkDirty(); };
            value.TextChanged += (_, _) => { if (loading) return; field.Value = value.Text; MarkDirty(); };

            var remove = new Button
            {
                Style = (Style)FindResource("FlatButton"), Margin = new Thickness(4, 3, 0, 0), VerticalAlignment = VerticalAlignment.Top,
                ToolTip = "Remove this detail", Foreground = (Brush)FindResource("Muted"),
                Content = new TextBlock { Text = "\uE711", Style = (Style)FindResource("Icon"), FontSize = 11 },
            };
            remove.Click += (_, _) => { m.Extras.Remove(field); MarkDirty(); BuildExtras(m); };

            Grid.SetColumn(value, 1);
            Grid.SetColumn(remove, 2);
            grid.Children.Add(name);
            grid.Children.Add(value);
            grid.Children.Add(remove);
            ExtrasPanel.Children.Add(grid);
            if (i == focusIndex) Dispatcher.BeginInvoke(() => name.Focus(), DispatcherPriority.Input);
        }
    }

    void AddExtra_Click(object sender, RoutedEventArgs e)
    {
        if (current?.Kind != NavKind.Machine || current.Machine is not { } m) return;
        m.Extras.Add(new MachineField());
        MarkDirty();
        BuildExtras(m, m.Extras.Count - 1);
    }

    // ================= keyboard / closing =================

    void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var mods = Keyboard.Modifiers;
        bool inEditor = EditorPanel.Visibility == Visibility.Visible && Editor?.IsKeyboardFocusWithin == true;

        if (mods == ModifierKeys.Control)
        {
            switch (e.Key)
            {
                case Key.S: Save(false); e.Handled = true; break;
                case Key.O: OpenDialog(); e.Handled = true; break;
                case Key.N: ChooseNewReport(startup: false); e.Handled = true; break;
                case Key.P: _ = ExportPdf(); e.Handled = true; break;
                case Key.F: ShowFind(false); e.Handled = true; break;
                case Key.H: ShowFind(true); e.Handled = true; break;
                case Key.D1 when inEditor: ApplyBlockStyle(BlockStyle.Heading); e.Handled = true; break;
                case Key.D2 when inEditor: ApplyBlockStyle(BlockStyle.Subheading); e.Handled = true; break;
                case Key.D3 when inEditor: ApplyBlockStyle(BlockStyle.Caption); e.Handled = true; break;
                case Key.D0 when inEditor: ApplyBlockStyle(BlockStyle.Normal); e.Handled = true; break;
                case Key.E when inEditor: EditImageAtCaret(); e.Handled = true; break;
                case Key.Oem3 when inEditor: ToggleInlineCode(); e.Handled = true; break;
                case Key.K when inEditor: EditLink(); e.Handled = true; break;
            }
        }
        else if (mods == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            switch (e.Key)
            {
                case Key.S: Save(true); e.Handled = true; break;
                case Key.C when inEditor: ApplyBlockStyle(BlockStyle.Code); e.Handled = true; break;
            }
        }
        else if (mods == ModifierKeys.None && e.Key == Key.F3 && findWindow != null)
        {
            FindNext();
            e.Handled = true;
        }
        else if (mods == ModifierKeys.None && e.Key == Key.F2 && current != null && Nav.IsKeyboardFocusWithin)
        {
            Rename(current);
            e.Handled = true;
        }
    }

    void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (!ConfirmDiscard()) { e.Cancel = true; return; }
        if (filePath != null || !dirty) ReportStore.DeleteRecovery();
    }
}
