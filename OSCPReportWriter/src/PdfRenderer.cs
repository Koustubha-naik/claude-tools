using QuestPDF.Drawing;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace OSCPReportWriter;

/// <summary>Renders the report model to PDF. One fixed style.</summary>
public static class PdfRenderer
{
    /// <summary>Main colour of the PDF being made (from <see cref="ReportInfo.Accent"/>).</summary>
    static string Accent = ReportStyles.DefaultAccent;
    const string InnerHeading = "#2B2B2B";
    const string BodyFont = "Segoe UI";
    const string MonoFont = "Consolas";

    /// <summary>Font lists: the first font that has a character is used for it.</summary>
    static readonly string[] Fallbacks = { "Segoe UI Symbol", "Malgun Gothic", "Microsoft YaHei", "Segoe UI Emoji", "Nirmala UI" };
    static readonly string[] BodyFonts = [BodyFont, .. Fallbacks];
    static readonly string[] MonoFonts = [MonoFont, .. Fallbacks];
    const string CodeBg = "#F5F5F5";
    const string Line = "#C8C8C8";

    // A4 width minus 2 cm margins, in points
    const float ContentWidth = 481f;
    const float MaxImageHeight = 600f;

    /// <summary>A heading needs at least this much room under it on the page, otherwise it starts on the next page.</summary>
    const float KeepWithNext = 90f;
    const string CodeText = "#1A1A1A";

    /// <summary>Self-test only: fail when a character has no font, to prove the fallback fonts cover it.</summary>
    public static bool StrictGlyphs { get; set; }

    static readonly object FontLock = new();
    static bool fontsRegistered;

    sealed class Counter { public int Figure; }

    /// <summary>Registers Segoe UI and Consolas from the Windows font folder (QuestPDF ignores system fonts by default).</summary>
    static void RegisterFonts()
    {
        lock (FontLock)
        {
            if (fontsRegistered) return;
            var dir = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
            string[] files =
            {
                "segoeui.ttf", "segoeuib.ttf", "segoeuii.ttf", "segoeuiz.ttf", "seguisb.ttf", "seguisbi.ttf",
                "consola.ttf", "consolab.ttf", "consolai.ttf", "consolaz.ttf",
                // fallbacks for characters Segoe UI / Consolas lack (Kali prompt ㉿, symbols, emoji, Asian text)
                "seguisym.ttf", "seguiemj.ttf", "malgun.ttf", "msyh.ttc", "Nirmala.ttc",
            };
            foreach (var f in files)
            {
                var p = Path.Combine(dir, f);
                if (!File.Exists(p)) continue;
                using var s = File.OpenRead(p);
                FontManager.RegisterFontFromStream(s);
            }
            QuestPDF.Settings.ThrowOnMissingFontFamilies = false; // fall back to Lato instead of failing
            fontsRegistered = true;
        }
    }

    public static void Render(PdfModel model, string path) => Create(model).GeneratePdf(path);

    public static IDocument Create(PdfModel model)
    {
        QuestPDF.Settings.License = LicenseType.Community;
        RegisterFonts();
        // a character no font has must never stop the export (it prints as an empty box); the self-test is strict
        QuestPDF.Settings.ThrowOnMissingTextGlyphs = StrictGlyphs;
        var info = model.Info;
        Accent = ReportStyles.ValidAccent(info.Accent);

        return Document.Create(doc =>
        {
            doc.Page(page =>
            {
                Setup(page);
                page.Content().Element(c => Cover(c, info, model.Logo));
                page.Footer().AlignCenter().Text("CONFIDENTIAL").FontSize(8).FontColor(Colors.Grey.Darken1).LetterSpacing(0.2f);
            });

            doc.Page(page =>
            {
                Setup(page);

                page.Header().PaddingBottom(4).BorderBottom(0.5f).BorderColor(Line).Row(r =>
                {
                    r.RelativeItem().Text(TitleOf(info)).FontSize(8).FontColor(Colors.Grey.Darken1);
                    r.RelativeItem().AlignRight().Text(IdOf(info)).FontSize(8).FontColor(Colors.Grey.Darken1);
                });

                page.Footer().AlignCenter().Text(t =>
                {
                    t.DefaultTextStyle(s => s.FontSize(8).FontColor(Colors.Grey.Darken1));
                    t.Span("Page ");
                    t.CurrentPageNumber();
                    t.Span(" of ");
                    t.TotalPages();
                });

                var counter = new Counter();
                page.Content().PaddingTop(12).Column(col =>
                {
                    col.Spacing(6);
                    Toc(col, model);
                    foreach (var ch in model.Chapters)
                        Chapter(col, ch, model, counter);
                });
            });
        });
    }

    /// <summary>The colour mixed with white: amount 0.9 = 90 % white (for light table shading).</summary>
    static string Tint(string hex, double amount)
    {
        int Mix(int i) => (int)Math.Round(Convert.ToInt32(hex.Substring(i, 2), 16) * (1 - amount) + 255 * amount);
        return $"#{Mix(1):X2}{Mix(3):X2}{Mix(5):X2}";
    }

    static bool IsOffSec(ReportInfo i) => i.Style == "offsec";

    /// <summary>The ID shown on the cover and in the header: the OSID for OffSec (OS-XXXXX when empty), otherwise as typed.</summary>
    static string IdOf(ReportInfo i) =>
        !string.IsNullOrWhiteSpace(i.Osid) ? i.Osid.Trim() : IsOffSec(i) ? "OS-XXXXX" : "";

    static string TitleOf(ReportInfo i) => string.IsNullOrWhiteSpace(i.Title) ? "Penetration Test Report" : i.Title.Trim();

    static void Setup(PageDescriptor page)
    {
        page.Size(PageSizes.A4);
        page.Margin(2, Unit.Centimetre);
        page.PageColor(Colors.White);
        page.DefaultTextStyle(s => s.FontFamily(BodyFonts).FontSize(10).LineHeight(1.3f).FontColor("#1A1A1A"));
    }

    // ---------- cover ----------

    /// <summary>Logo box on the cover: the logo keeps its shape and fits inside it, left-aligned.</summary>
    const float LogoWidth = 200, LogoHeight = 64;

    static void Cover(IContainer c, ReportInfo i, byte[]? logo)
    {
        c.Column(outer =>
        {
            if (logo is { Length: > 0 })
                outer.Item().Height(LogoHeight).AlignLeft().AlignMiddle().MaxWidth(LogoWidth).Image(logo).FitArea();
            outer.Item().PaddingTop(logo is { Length: > 0 } ? 160 - LogoHeight : 160).Column(col =>
        {
            if (!string.IsNullOrWhiteSpace(i.Subtitle))
                col.Item().Text(i.Subtitle.Trim()).FontSize(14).FontColor(Colors.Grey.Darken2);
            col.Item().Text(TitleOf(i)).FontSize(32).Bold().FontColor(Accent);
            col.Item().PaddingVertical(18).LineHorizontal(2).LineColor(Accent);

            var rows = new List<(string, string)>
            {
                (IsOffSec(i) ? "Student" : "Name", i.StudentName),
                (IsOffSec(i) ? "OSID" : "ID", IdOf(i)),
                ("Email", i.Email),
                ("Exam date", i.ExamDate),
                ("Report date", DateTime.Now.ToString("dd MMMM yyyy")),
            };

            col.Item().Table(t =>
            {
                t.ColumnsDefinition(cd => { cd.ConstantColumn(110); cd.RelativeColumn(); });
                foreach (var (k, v) in rows.Where(r => !string.IsNullOrWhiteSpace(r.Item2)))
                {
                    t.Cell().PaddingVertical(4).Text(k).FontColor(Colors.Grey.Darken2);
                    t.Cell().PaddingVertical(4).Text(v).SemiBold();
                }
            });
        });
        });
    }

    // ---------- table of contents ----------

    static void Toc(ColumnDescriptor col, PdfModel model)
    {
        col.Item().PaddingBottom(8).Text("Table of Contents").FontSize(18).Bold().FontColor(Accent);

        foreach (var ch in model.Chapters.Where(c => c.Level <= 2))
        {
            var id = ch.Id;
            col.Item().SectionLink(id).PaddingLeft((ch.Level - 1) * 16).Row(r =>
            {
                var text = r.RelativeItem().Text($"{ch.Number}   {ch.Title}");
                if (ch.Level == 1) text.SemiBold();
                r.ConstantItem(36).AlignRight().Text(t => t.BeginPageNumberOfSection(id));
            });
        }
    }

    // ---------- chapters ----------

    // Chapter titles get smaller with depth, and the headings the user writes inside a chapter
    // are always smaller than that chapter's own title.
    static float TitleSize(int level) => level switch { 1 => 18, 2 => 14, _ => 12 };
    static float HeadingSize(int chapterLevel) => chapterLevel switch { 1 => 13, 2 => 12, _ => 11 };
    static float SubheadingSize(int chapterLevel) => chapterLevel switch { 1 => 11.5f, 2 => 11, _ => 10.5f };

    static void Chapter(ColumnDescriptor col, PChapter ch, PdfModel model, Counter counter)
    {
        // a main chapter starts a new page unless it was set to follow on (the first one always does: TOC before it)
        bool newPage = ch.Level == 1 && (ch.NewPage || ch == model.Chapters[0]);
        if (newPage)
            col.Item().PageBreak();

        var title = col.Item();
        if (!newPage) title = title.EnsureSpace(KeepWithNext + 30); // title + its first lines stay together
        title
            .Section(ch.Id)
            .PaddingTop(newPage ? 0 : ch.Level == 1 ? 18 : 10)
            .PaddingBottom(2)
            .Text($"{ch.Number}   {ch.Title}")
            .FontSize(TitleSize(ch.Level)).Bold().FontColor(Accent);

        if (ch.Extra == ChapterExtra.MachineDetails && ch.Machine != null)
            MachineTable(col, ch.Machine);

        Blocks(col, ch.Body, ch.Level, counter);

        if (ch.Extra == ChapterExtra.Overview && model.Info.Machines.Count > 0)
            OverviewTable(col, model.Info.Machines);
    }

    static void Blocks(ColumnDescriptor col, List<PBlock> blocks, int chapterLevel, Counter counter, bool inCell = false)
    {
        for (int idx = 0; idx < blocks.Count; idx++)
        {
            switch (blocks[idx])
            {
                case PPara p:
                {
                    // keep with next: a heading, or a line ending in ':' that introduces a code block /
                    // image / table, moves to the next page when it would be left alone at the bottom
                    var item = col.Item();
                    bool hasNext = idx + 1 < blocks.Count;
                    if (!inCell && hasNext && p.Level > 0)
                        item = item.EnsureSpace(KeepWithNext);
                    else if (!inCell && hasNext && blocks[idx + 1] is PCode or PImage or PTable
                             && string.Concat(p.Spans.Select(s => s.Text)).TrimEnd().EndsWith(':'))
                        item = item.EnsureSpace(KeepWithNext);

                    item.PaddingTop(p.Level > 0 ? 6 : 0).Text(t =>
                    {
                        if (p.Level > 0)
                            t.DefaultTextStyle(s => s
                                .FontSize(p.Level == 1 ? HeadingSize(chapterLevel) : SubheadingSize(chapterLevel))
                                .Bold().FontColor(InnerHeading));
                        Spans(t, p.Spans);
                    });
                    break;
                }

                case PCode c:
                    col.Item()
                        .Background(CodeBg).Border(0.5f).BorderColor("#DADADA")
                        .PaddingVertical(6).PaddingHorizontal(8)
                        .Text(t =>
                        {
                            t.DefaultTextStyle(s => s.FontFamily(MonoFonts).FontSize(8.5f).LineHeight(1.2f).FontColor(CodeText));
                            CodeSpans(t, c.Text);
                        });
                    break;

                case PImage i:
                    // an image directly followed by a caption is kept on the same page as it
                    if (idx + 1 < blocks.Count && blocks[idx + 1] is PCaption cap)
                    {
                        idx++;
                        col.Item().ShowEntire().Column(inner =>
                        {
                            inner.Item().Element(e => Image(e, i, inCell));
                            inner.Item().Element(e => Caption(e, cap, counter));
                        });
                    }
                    else
                    {
                        col.Item().Element(e => Image(e, i, inCell));
                    }
                    break;

                case PTable tb:
                    col.Item().PaddingVertical(2).Table(t =>
                    {
                        t.ColumnsDefinition(cd => { for (int c = 0; c < tb.Columns; c++) cd.RelativeColumn(); });
                        void Row(Func<IContainer> cell, List<List<PBlock>> row, bool head)
                        {
                            for (int c = 0; c < tb.Columns; c++)
                            {
                                var content = c < row.Count ? row[c] : new List<PBlock>();
                                cell().Element(head ? (Func<IContainer, IContainer>)TableHeadCell : TableBodyCell)
                                    .DefaultTextStyle(s => head ? s.FontSize(9).Bold() : s.FontSize(9))
                                    .Column(inner => { inner.Spacing(3); Blocks(inner, content, chapterLevel, counter, true); });
                            }
                        }
                        int start = 0;
                        if (tb.Header)
                        {
                            t.Header(h => Row(() => h.Cell(), tb.Rows[0], true));
                            start = 1;
                        }
                        for (int r = start; r < tb.Rows.Count; r++) Row(() => t.Cell(), tb.Rows[r], false);
                    });
                    break;

                case PCaption lone:
                    col.Item().Element(e => Caption(e, lone, counter));
                    break;

                case PList l:
                    int n = 0;
                    foreach (var item in l.Items)
                    {
                        n++;
                        var marker = l.Numbered ? $"{n}." : "•";
                        var content = item;
                        col.Item().PaddingLeft(6).Row(r =>
                        {
                            r.ConstantItem(18).Text(marker);
                            r.RelativeItem().Column(inner => { inner.Spacing(4); Blocks(inner, content, chapterLevel, counter, inCell); });
                        });
                    }
                    break;
            }
        }
    }

    /// <summary>Colour-coded code text (see <see cref="CodeHighlight"/>).</summary>
    static void CodeSpans(TextDescriptor t, string text)
    {
        var lines = CodeHighlight.Lines(text);
        for (int i = 0; i < lines.Count; i++)
        {
            if (i > 0) t.Span("\n");
            foreach (var piece in lines[i])
            {
                if (piece.Text.Length == 0) continue;
                // addresses in code are clickable too
                var s = piece.Kind == CodeKind.Url && DocHelper.FindUrls(piece.Text).Any() ? t.Hyperlink(piece.Text, piece.Text) : t.Span(piece.Text);
                switch (piece.Kind)
                {
                    case CodeKind.Prompt: s.FontColor("#8A8A8A"); break;
                    case CodeKind.Command: s.FontColor("#0B4F9C").SemiBold(); break;
                    case CodeKind.Comment: s.FontColor("#6A737D").Italic(); break;
                    case CodeKind.Ip: s.FontColor("#B35C00"); break;
                    case CodeKind.Url: s.FontColor("#1565C0"); break;
                    case CodeKind.String: s.FontColor("#2E7D32"); break;
                    case CodeKind.Hash: s.FontColor("#8E24AA"); break;
                    case CodeKind.Open: s.FontColor("#2E7D32").SemiBold(); break;
                }
            }
        }
    }

    static void Spans(TextDescriptor t, List<PSpan> spans)
    {
        foreach (var sp in spans)
        {
            if (sp.Link != null)
            {
                Style(Link(t, sp.Text, sp.Link), sp);
                continue;
            }

            // web addresses written as plain text are made clickable too (not inside inline code)
            int at = 0;
            if (!sp.Mono)
            {
                foreach (var (start, length) in DocHelper.FindUrls(sp.Text))
                {
                    if (start > at) Style(t.Span(sp.Text[at..start]), sp);
                    var url = sp.Text.Substring(start, length);
                    Style(Link(t, url, url), sp);
                    at = start + length;
                }
            }
            if (at < sp.Text.Length) Style(t.Span(sp.Text[at..]), sp);
        }

        static void Style(TextSpanDescriptor d, PSpan sp)
        {
            if (sp.Bold) d.Bold();
            if (sp.Italic) d.Italic();
            if (sp.Underline) d.Underline();
            if (sp.Mono) d.FontFamily(MonoFonts).FontSize(9).BackgroundColor("#EFEFEF");
        }
    }

    /// <summary>A clickable link: blue and underlined.</summary>
    static TextSpanDescriptor Link(TextDescriptor t, string text, string url) =>
        t.Hyperlink(text, url).FontColor(DocHelper.LinkColor).Underline();

    static void Image(IContainer c, PImage i, bool inCell = false)
    {
        // the editor's full image width (DocHelper.MaxImageWidth) maps to the full text width of the page
        float w = Math.Min(ContentWidth, (float)(i.Width / DocHelper.MaxImageWidth) * ContentWidth);
        float h = w * (float)(i.Height / i.Width);
        if (h > MaxImageHeight) { w *= MaxImageHeight / h; h = MaxImageHeight; }
        if (inCell)
        {
            // a cell is narrower than the page: let the image shrink to the cell width
            c.PaddingVertical(2).MaxWidth(w).MaxHeight(Math.Min(h, 250)).Image(i.Png).FitArea();
            return;
        }
        c.PaddingVertical(4).AlignCenter().Width(w).Height(h).Image(i.Png).FitArea();
    }

    static void Caption(IContainer c, PCaption cap, Counter counter)
    {
        counter.Figure++;
        int number = counter.Figure;
        c.PaddingBottom(6).AlignCenter().Text(t =>
        {
            t.AlignCenter();
            t.DefaultTextStyle(s => s.FontSize(9).Italic().FontColor("#555555"));
            t.Span($"Figure {number}: ").SemiBold();
            Spans(t, cap.Spans);
        });
    }

    // ---------- tables ----------

    static IContainer Cell(IContainer c) => c.Border(0.5f).BorderColor(Line).PaddingVertical(3).PaddingHorizontal(5);
    static IContainer HeadCell(IContainer c) => c.Background(Accent).Border(0.5f).BorderColor(Accent).PaddingVertical(3).PaddingHorizontal(5);
    static IContainer TableHeadCell(IContainer c) => c.Background(Tint(Accent, 0.87)).Border(0.5f).BorderColor("#BFBFBF").PaddingVertical(3).PaddingHorizontal(5);
    static IContainer TableBodyCell(IContainer c) => c.Border(0.5f).BorderColor("#BFBFBF").PaddingVertical(3).PaddingHorizontal(5);

    static void OverviewTable(ColumnDescriptor col, List<Machine> machines)
    {
        col.Item().PaddingTop(8).Table(t =>
        {
            t.ColumnsDefinition(cd =>
            {
                cd.RelativeColumn(2.2f);
                cd.RelativeColumn(2.2f);
                cd.RelativeColumn(5);
                cd.RelativeColumn(5);
            });
            t.Header(h =>
            {
                foreach (var title in new[] { "Machine", "IP", "local.txt", "proof.txt" })
                    h.Cell().Element(HeadCell).Text(title).Bold().FontColor(Colors.White).FontSize(9);
            });
            foreach (var m in machines)
            {
                t.Cell().Element(Cell).Text(m.Name).FontSize(9);
                t.Cell().Element(Cell).Text(m.Ip).FontSize(9);
                t.Cell().Element(Cell).Text(Flag(m.LocalFlag)).FontFamily(MonoFonts).FontSize(8);
                t.Cell().Element(Cell).Text(Flag(m.ProofFlag)).FontFamily(MonoFonts).FontSize(8);
            }
        });
    }

    static void MachineTable(ColumnDescriptor col, Machine m)
    {
        col.Item().PaddingBottom(6).Table(t =>
        {
            t.ColumnsDefinition(cd => { cd.ConstantColumn(90); cd.RelativeColumn(); });
            void Row(string k, string v, bool mono = false)
            {
                t.Cell().Background(Tint(Accent, 0.92)).Element(Cell).Text(k).SemiBold().FontSize(9);
                var d = t.Cell().Element(Cell).Text(v).FontSize(mono ? 8.5f : 9);
                if (mono) d.FontFamily(MonoFonts);
            }
            Row("IP address", m.Ip);
            Row("Type", m.Category);
            Row("local.txt", Flag(m.LocalFlag), true);
            Row("proof.txt", Flag(m.ProofFlag), true);
            foreach (var x in m.Extras)
                if (!string.IsNullOrWhiteSpace(x.Name) || !string.IsNullOrWhiteSpace(x.Value))
                    Row(x.Name.Trim(), x.Value.Trim());
        });
    }

    static string Flag(string f) => string.IsNullOrWhiteSpace(f) ? "—" : f.Trim();
}
