using System.Text;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media.Imaging;
using WpfImage = System.Windows.Controls.Image;

namespace OSCPReportWriter;

// Plain data model of the report, built on the UI thread from the WPF documents
// and then rendered to PDF on a background thread.

public abstract record PBlock;
public sealed record PSpan(string Text, bool Bold, bool Italic, bool Underline, bool Mono, string? Link = null); // Link = address of a link
public sealed record PPara(List<PSpan> Spans, int Level) : PBlock;       // Level 0 = text, 1 = heading, 2 = subheading
public sealed record PCode(string Text) : PBlock;
public sealed record PCaption(List<PSpan> Spans) : PBlock;               // printed as "Figure N: ..."
public sealed record PImage(byte[] Png, double Width, double Height) : PBlock; // size in editor pixels
public sealed record PList(bool Numbered, List<List<PBlock>> Items) : PBlock;
public sealed record PTable(int Columns, bool Header, List<List<List<PBlock>>> Rows) : PBlock; // row -> cell -> blocks

public enum ChapterExtra { None, Overview, MachineDetails }

public sealed class PChapter
{
    public required string Id { get; init; }
    public required string Number { get; init; }
    public required string Title { get; init; }
    public required int Level { get; init; }
    public List<PBlock> Body { get; init; } = new();
    public ChapterExtra Extra { get; init; }
    public Machine? Machine { get; init; }
    public bool NewPage { get; init; } = true;
}

public sealed class PdfModel
{
    public required ReportInfo Info { get; init; }
    public byte[]? Logo { get; init; }
    public List<PChapter> Chapters { get; } = new();
}

public static class ModelBuilder
{
    public static PdfModel Build(Report report)
    {
        // work on a copy, so edits made while the PDF renders cannot change it half-way
        var info = ReportStore.Clone(report.Info);
        var model = new PdfModel { Info = info, Logo = report.Logo };
        int n = 0, chapter = 0;

        void Add(string number, string title, int level, string? key, string? template,
                 ChapterExtra extra = ChapterExtra.None, Machine? machine = null, bool newPage = true)
        {
            model.Chapters.Add(new PChapter
            {
                Id = $"h{n++}",
                Number = number,
                Title = title,
                Level = level,
                Body = key == null ? new() : Convert(DocHelper.Load(report, key, template).Blocks),
                Extra = extra,
                Machine = machine,
                NewPage = newPage,
            });
        }

        void AddChapter(Chapter c)
        {
            chapter++;
            Add($"{chapter}", c.Title, 1, c.Key, c.Template, c.ShowOverview ? ChapterExtra.Overview : ChapterExtra.None, newPage: c.NewPage);
            for (int i = 0; i < c.Sections.Count; i++)
                Add($"{chapter}.{i + 1}", c.Sections[i].Title, 2, c.Sections[i].Key, c.Sections[i].Template);
        }

        foreach (var c in info.Chapters.Where(c => !c.AfterMachines))
            AddChapter(c);

        var categories = Categories.All
            .Concat(info.Machines.Select(m => m.Category))
            .Distinct()
            .Where(c => info.Machines.Any(m => m.Category == c));

        foreach (var cat in categories)
        {
            chapter++;
            Add($"{chapter}", cat == Categories.ActiveDirectory ? "Active Directory Set" : $"{cat} Machines", 1, null, null);
            int k = 0;
            foreach (var m in info.Machines.Where(m => m.Category == cat))
            {
                k++;
                var title = string.IsNullOrWhiteSpace(m.Ip) ? m.Name : $"{m.Name} – {m.Ip}";
                Add($"{chapter}.{k}", title, 2, null, null, ChapterExtra.MachineDetails, m);
                for (int s = 0; s < m.Sections.Count; s++)
                    Add($"{chapter}.{k}.{s + 1}", m.Sections[s].Title, 3, m.Sections[s].Key, m.Sections[s].Template);
            }
        }

        foreach (var c in info.Chapters.Where(c => c.AfterMachines))
            AddChapter(c);

        return model;
    }

    // ---------- FlowDocument -> blocks ----------

    static List<PBlock> Convert(IEnumerable<Block> blocks)
    {
        var res = new List<PBlock>();
        StringBuilder? code = null;

        void FlushCode()
        {
            if (code == null) return;
            var text = code.ToString().TrimEnd('\n');
            if (text.Trim().Length > 0) res.Add(new PCode(text));
            code = null;
        }

        foreach (var b in blocks)
        {
            switch (b)
            {
                case Paragraph p:
                    var style = DocHelper.Classify(p);
                    if (style == BlockStyle.Code)
                    {
                        code ??= new StringBuilder();
                        code.Append(PlainText(p)).Append('\n');
                        break;
                    }
                    FlushCode();
                    ConvertParagraph(p, style, res);
                    break;

                case List l:
                    FlushCode();
                    var items = l.ListItems.Select(li => Convert(li.Blocks)).ToList();
                    bool numbered = l.MarkerStyle is TextMarkerStyle.Decimal or TextMarkerStyle.LowerLatin
                        or TextMarkerStyle.UpperLatin or TextMarkerStyle.LowerRoman or TextMarkerStyle.UpperRoman;
                    res.Add(new PList(numbered, items));
                    break;

                case Section s:
                    FlushCode();
                    res.AddRange(Convert(s.Blocks));
                    break;

                case BlockUIContainer c when c.Child is WpfImage img:
                    FlushCode();
                    if (ToImage(img) is { } pi) res.Add(pi);
                    break;

                case Table t:
                    FlushCode();
                    var rows = TableHelper.Rows(t)
                        .Select(row => row.Cells.Select(cell => Convert(cell.Blocks)).ToList())
                        .Where(row => row.Count > 0)
                        .ToList();
                    if (rows.Count > 0)
                        res.Add(new PTable(TableHelper.ColumnCount(t), TableHelper.HasHeader(t), rows));
                    break;
            }
        }
        FlushCode();
        return res;
    }

    static string PlainText(Paragraph p)
    {
        var sb = new StringBuilder();
        DocHelper.WalkInlines(p.Inlines, i =>
        {
            if (i is Run r) sb.Append(r.Text);
            else if (i is LineBreak) sb.Append('\n');
        });
        return sb.ToString().Replace("\t", "    ");
    }

    static void ConvertParagraph(Paragraph p, BlockStyle style, List<PBlock> res)
    {
        int level = style switch { BlockStyle.Heading => 1, BlockStyle.Subheading => 2, _ => 0 };
        var spans = new List<PSpan>();

        void Emit()
        {
            if (spans.Any(s => s.Text.Trim().Length > 0))
                res.Add(style == BlockStyle.Caption
                    ? new PCaption(new List<PSpan>(spans))
                    : new PPara(new List<PSpan>(spans), level));
            spans.Clear();
        }

        void Walk(InlineCollection inlines, string? link)
        {
            foreach (var i in inlines)
            {
                switch (i)
                {
                    case Run r:
                        spans.Add(new PSpan(
                            r.Text.Replace("\t", "    "),
                            r.FontWeight.ToOpenTypeWeight() >= 600,
                            r.FontStyle == FontStyles.Italic && style != BlockStyle.Caption,
                            HasUnderline(r),
                            DocHelper.IsMono(r.FontFamily),
                            link));
                        break;
                    case LineBreak:
                        spans.Add(new PSpan("\n", false, false, false, false));
                        break;
                    case InlineUIContainer c when c.Child is WpfImage img:
                        Emit();
                        if (ToImage(img) is { } pi) res.Add(pi);
                        break;
                    case Hyperlink h:
                        Walk(h.Inlines, h.NavigateUri?.OriginalString ?? link);
                        break;
                    case Span s:
                        Walk(s.Inlines, link);
                        break;
                }
            }
        }

        Walk(p.Inlines, null);
        Emit();
    }

    static bool HasUnderline(Inline i)
    {
        for (DependencyObject? d = i; d is Inline inl; d = inl.Parent)
            if (inl.TextDecorations?.Any(t => t.Location == TextDecorationLocation.Underline) == true)
                return true;
        return false;
    }

    static PImage? ToImage(WpfImage img)
    {
        if (img.Source is not BitmapSource bs || bs.PixelWidth == 0) return null;
        double w = double.IsNaN(img.Width) || img.Width <= 0 ? DocHelper.DefaultWidth(bs) : img.Width;
        double h = w * bs.PixelHeight / bs.PixelWidth;
        return new PImage(DocHelper.ToPng(bs), w, h);
    }
}
