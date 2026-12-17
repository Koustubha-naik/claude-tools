using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Automation;
using Microsoft.Win32;

namespace OSCPReportWriter;

/// <summary>Main window: new / open / save, templates, colour, cover logo and PDF export.</summary>
public partial class MainWindow
{
    // ================= files =================

    void New_Click(object sender, RoutedEventArgs e) => ChooseNewReport(startup: false);
    void Open_Click(object sender, RoutedEventArgs e) => OpenDialog();
    void Save_Click(object sender, RoutedEventArgs e) => Save(false);
    void SaveAs_Click(object sender, RoutedEventArgs e) => Save(true);

    void OpenDialog()
    {
        if (!ConfirmDiscard()) return;
        var dlg = new OpenFileDialog { Filter = FileFilter };
        if (dlg.ShowDialog(this) == true) OpenFile(dlg.FileName);
    }

    bool Save(bool saveAs)
    {
        var path = filePath;
        if (saveAs || path == null)
        {
            var dlg = new SaveFileDialog { Filter = FileFilter, FileName = BaseFileName(pdf: false) + ".oscpr" };
            if (dlg.ShowDialog(this) != true) return false;
            path = dlg.FileName;
        }
        return TrySave(path, silent: false);
    }

    bool TrySave(string path, bool silent)
    {
        try
        {
            CommitEditors();
            ReportStore.Save(report, path);
            bool wasUntitled = filePath == null;
            filePath = path;
            dirty = false;
            UpdateTitle();
            if (wasUntitled) ReportStore.DeleteRecovery();
            Status((silent ? "Autosaved " : "Saved ") + DateTime.Now.ToString("HH:mm:ss"));
            return true;
        }
        catch (Exception ex)
        {
            if (!silent)
                MessageBox.Show(this, "Could not save:\n\n" + ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
            Status("Save failed: " + ex.Message);
            return false;
        }
    }

    void Autosave()
    {
        if (!dirty) return;
        if (filePath != null)
        {
            TrySave(filePath, silent: true);
            return;
        }
        // untitled: keep a recovery copy so nothing is lost if the app or PC crashes
        if (changes == recoveryChanges) return;
        try
        {
            CommitEditors();
            ReportStore.Save(report, ReportStore.RecoveryPath);
            recoveryChanges = changes;
            Status("Unsaved report kept in recovery " + DateTime.Now.ToString("HH:mm:ss") + " – press Ctrl+S to save it to a file");
        }
        catch (Exception ex)
        {
            Status("Recovery save failed: " + ex.Message);
        }
    }

    bool ConfirmDiscard()
    {
        if (!dirty) return true;
        var r = MessageBox.Show(this, "Save changes to this report?", "OSCP Report Writer",
            MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        switch (r)
        {
            case MessageBoxResult.Yes:
                return Save(false);
            case MessageBoxResult.No:
                ReportStore.DeleteRecovery();
                return true;
            default:
                return false;
        }
    }

    string OsidOrDefault()
    {
        var id = report.Info.Osid.Trim();
        if (id.Length == 0) return "OS-XXXXX";
        return id.StartsWith("OS-", StringComparison.OrdinalIgnoreCase) ? "OS-" + id[3..] : "OS-" + id;
    }

    /// <summary>
    /// Suggested file name without extension: OffSec's required OSCP-OS-XXXXX-Exam-Report for the PDF,
    /// otherwise the report title (plus the ID when there is one).
    /// </summary>
    string BaseFileName(bool pdf)
    {
        if (report.Info.Style == "offsec")
            return pdf ? $"OSCP-{OsidOrDefault()}-Exam-Report" : $"OSCP-{OsidOrDefault()}-Report";
        var name = string.IsNullOrWhiteSpace(report.Info.Title) ? "Report" : report.Info.Title.Trim();
        if (!string.IsNullOrWhiteSpace(report.Info.Osid)) name += " " + report.Info.Osid.Trim();
        foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '-');
        return name.Replace(' ', '-');
    }

    // ================= new report / colour =================

    /// <summary>Shows the template chooser and starts the chosen report (or opens one).</summary>
    void ChooseNewReport(bool startup)
    {
        if (!startup && !ConfirmDiscard()) return;
        switch (Dialogs.ChooseTemplate(this, offerOpen: true))
        {
            case null:
                return; // at startup the empty report stays
            case "open":
                OpenDialog();
                return;
            case var style:
                NewReport(style);
                if (startup) Status($"New {ReportStyles.Get(style).Name} report – press Ctrl+S to choose where to save it");
                return;
        }
    }

    // ----- cover logo -----

    /// <summary>Shows the report's logo (or "No logo") on the Exam Details page.</summary>
    void ShowLogo()
    {
        LogoPreview.Source = report.Logo is { Length: > 0 } ? DocHelper.ToBitmap(report.Logo) : null;
        bool has = LogoPreview.Source != null;
        LogoEmpty.Visibility = has ? Visibility.Collapsed : Visibility.Visible;
        LogoRemoveButton.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
        LogoChooseText.Text = has ? "Change…" : "Choose image…";
    }

    void LogoBox_Click(object sender, MouseButtonEventArgs e) => ChooseLogo_Click(sender, e);

    void ChooseLogo_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Choose a logo",
            Filter = "Images (*.png;*.jpg;*.jpeg;*.bmp;*.gif)|*.png;*.jpg;*.jpeg;*.bmp;*.gif",
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            report.Logo = DocHelper.LogoPng(File.ReadAllBytes(dlg.FileName));
            MarkDirty();
            ShowLogo();
            Status("Logo added to the cover page");
        }
        catch (Exception ex)
        {
            Dialogs.Info(this, "Logo", "Could not read that image:\n\n" + ex.Message);
        }
    }

    void RemoveLogo_Click(object sender, RoutedEventArgs e)
    {
        report.Logo = null;
        MarkDirty();
        ShowLogo();
        Status("Logo removed");
    }

    /// <summary>The colour swatches on the Exam Details page.</summary>
    void BuildColours()
    {
        ColourPanel.Children.Clear();
        var chosen = ReportStyles.ValidAccent(report.Info.Accent);
        foreach (var c in ReportStyles.Colours)
        {
            bool selected = string.Equals(c.Hex, chosen, StringComparison.OrdinalIgnoreCase);
            var swatch = new Border
            {
                Width = 26, Height = 26, CornerRadius = new CornerRadius(13),
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(c.Hex)),
                BorderBrush = selected ? Brushes.Black : Brushes.Transparent,
                BorderThickness = new Thickness(selected ? 2 : 0),
                Child = selected ? new TextBlock
                {
                    Text = "✓", Foreground = Brushes.White, FontWeight = FontWeights.Bold, FontSize = 12,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                } : null,
            };
            var button = new Button
            {
                Content = swatch, ToolTip = c.Name, Padding = new Thickness(0), Margin = new Thickness(0, 0, 10, 0),
                Background = Brushes.Transparent, BorderThickness = new Thickness(0), Cursor = Cursors.Hand,
            };
            AutomationProperties.SetName(button, c.Name);
            var hex = c.Hex;
            button.Click += (_, _) =>
            {
                report.Info.Accent = hex;
                MarkDirty();
                BuildColours();
                Status($"Colour: {ReportStyles.Colours.First(x => x.Hex == hex).Name} (used in the next PDF export)");
            };
            ColourPanel.Children.Add(button);
        }
    }

    // ================= export =================

    async void Export_Click(object sender, RoutedEventArgs e) => await ExportPdf();

    bool busy;

    async Task ExportPdf()
    {
        if (busy) return;
        var dlg = new SaveFileDialog
        {
            Filter = "PDF (*.pdf)|*.pdf",
            FileName = BaseFileName(pdf: true) + ".pdf",
        };
        if (filePath != null) dlg.InitialDirectory = Path.GetDirectoryName(filePath);
        if (dlg.ShowDialog(this) != true) return;

        var target = dlg.FileName;
        if (await RenderPdf(target))
        {
            Status("PDF exported " + DateTime.Now.ToString("HH:mm:ss"));
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }
    }

    async Task<bool> RenderPdf(string target)
    {
        busy = true;
        try
        {
            Mouse.OverrideCursor = Cursors.Wait;
            Status("Exporting PDF…");
            CommitEditors();
            var model = ModelBuilder.Build(report);
            ReportStore.SaveExportCopy(report, filePath);
            await Task.Run(() => PdfRenderer.Render(model, target));
            return true;
        }
        catch (Exception ex)
        {
            Status("PDF export failed");
            MessageBox.Show(this, "PDF export failed:\n\n" + ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
        finally
        {
            Mouse.OverrideCursor = null;
            busy = false;
        }
    }
}
