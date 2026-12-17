using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace OSCPReportWriter;

public enum BlockStyle { Normal, Heading, Subheading, Code, Caption }

public static class DocHelper
{
    public static readonly FontFamily BodyFont = new("Segoe UI");
    public static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas");
    public static readonly Brush CodeBackground = FrozenBrush(Color.FromRgb(0xF2, 0xF2, 0xF2));
    public static readonly Brush CaptionBrush = FrozenBrush(Color.FromRgb(0x55, 0x55, 0x55));

    public const double BodySize = 14, HeadingSize = 22, SubheadingSize = 17, CodeSize = 13, CaptionSize = 12;

    /// <summary>Widest an image is shown in the editor; this width = the full text width of the PDF page.</summary>
    public const double MaxImageWidth = 760;

    /// <summary>Wider screenshots are scaled down to this many pixels when inserted (keeps files and the PDF small).</summary>
    public const int MaxStoredImageWidth = 1920;

    /// <summary>A read-only (frozen) brush, safe to share between documents.</summary>
    public static SolidColorBrush FrozenBrush(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    /// <summary>
    /// Language given to code (code blocks and inline code) so the spell checker skips it: "zxx" means
    /// "no linguistic content" and has no dictionary.
    /// </summary>
    public static readonly XmlLanguage NoSpellLanguage = XmlLanguage.GetLanguage("zxx");

    /// <summary>Marks the code in a document as not to be spell-checked (for documents saved before this existed).</summary>
    public static void MarkCodeNoSpell(FlowDocument doc)
    {
        foreach (var p in AllParagraphs(doc.Blocks))
        {
            if (Classify(p) == BlockStyle.Code) p.Language = NoSpellLanguage;
            WalkInlines(p.Inlines, i =>
            {
                if (i is Run r && r.ReadLocalValue(TextElement.FontFamilyProperty) is FontFamily f && IsMono(f))
                    r.Language = NoSpellLanguage;
            });
        }
    }

    // ---------- documents ----------

    public static FlowDocument Create() => new()
    {
        FontFamily = BodyFont,
        FontSize = BodySize,
        PagePadding = new Thickness(0),
        TextAlignment = TextAlignment.Left,
    };

    public static byte[] Serialize(FlowDocument doc)
    {
        using var ms = new MemoryStream();
        new TextRange(doc.ContentStart, doc.ContentEnd).Save(ms, DataFormats.XamlPackage);
        return ms.ToArray();
    }

    /// <summary>The saved document for <paramref name="key"/>, or the starter text of <paramref name="template"/>.</summary>
    public static FlowDocument Load(Report report, string key, string? template)
    {
        var doc = Create();
        if (report.Docs.TryGetValue(key, out var data))
        {
            using var ms = new MemoryStream(data);
            new TextRange(doc.ContentStart, doc.ContentEnd).Load(ms, DataFormats.XamlPackage);
        }
        else
        {
            var tableRows = new List<string[]>();
            void FlushTable()
            {
                if (tableRows.Count == 0) return;
                int cols = tableRows.Max(r => r.Length);
                var t = TableHelper.Create(tableRows.Count, cols, header: true);
                var rows = TableHelper.Rows(t).ToList();
                for (int r = 0; r < tableRows.Count; r++)
                    for (int c = 0; c < tableRows[r].Length; c++)
                        ((Paragraph)rows[r].Cells[c].Blocks.FirstBlock).Inlines.Add(new Run(tableRows[r][c]));
                doc.Blocks.Add(t);
                tableRows.Clear();
            }

            foreach (var line in Sections.DefaultText(template).Split('\n'))
            {
                // "| a | b |" lines make a table; the first row is its header
                if (line.StartsWith('|'))
                {
                    tableRows.Add(line.Trim().Trim('|').Split('|').Select(x => x.Trim()).ToArray());
                    continue;
                }
                FlushTable();
                if (line.StartsWith("## ")) doc.Blocks.Add(NewParagraph(line[3..], BlockStyle.Subheading));
                else if (line.StartsWith("# ")) doc.Blocks.Add(NewParagraph(line[2..], BlockStyle.Heading));
                else if (line.StartsWith('`')) doc.Blocks.Add(NewParagraph(line[1..], BlockStyle.Code));
                else doc.Blocks.Add(NewParagraph(line, BlockStyle.Normal));
            }
            FlushTable();
            if (doc.Blocks.LastBlock is Table) doc.Blocks.Add(NewParagraph("", BlockStyle.Normal));
        }
        return doc;
    }

    public static Paragraph NewParagraph(string text, BlockStyle style)
    {
        var p = new Paragraph();
        if (text.Length > 0) p.Inlines.Add(new Run(text));
        ApplyStyle(p, style);
        return p;
    }

    /// <summary>Sets a paragraph's block style and resets character formatting inside it.</summary>
    public static void ApplyStyle(Paragraph p, BlockStyle style)
    {
        bool hasImage = false;
        WalkInlines(p.Inlines, i =>
        {
            if (i is InlineUIContainer) hasImage = true;
            i.ClearValue(TextElement.FontFamilyProperty);
            i.ClearValue(TextElement.FontSizeProperty);
            i.ClearValue(TextElement.FontWeightProperty);
            i.ClearValue(TextElement.BackgroundProperty);
            i.ClearValue(FrameworkContentElement.LanguageProperty);
        });

        p.ClearValue(TextElement.FontStyleProperty);
        p.ClearValue(TextElement.ForegroundProperty);
        if (!hasImage) p.ClearValue(Block.TextAlignmentProperty);
        p.Padding = new Thickness(0);
        if (style == BlockStyle.Code) p.Language = NoSpellLanguage;
        else p.ClearValue(FrameworkContentElement.LanguageProperty);

        switch (style)
        {
            case BlockStyle.Heading:
                Set(p, BodyFont, HeadingSize, FontWeights.Bold, null, new Thickness(0, 14, 0, 6));
                break;
            case BlockStyle.Subheading:
                Set(p, BodyFont, SubheadingSize, FontWeights.SemiBold, null, new Thickness(0, 10, 0, 4));
                break;
            case BlockStyle.Code:
                Set(p, MonoFont, CodeSize, FontWeights.Normal, CodeBackground, new Thickness(0));
                p.Padding = new Thickness(10, 1, 10, 1);
                break;
            case BlockStyle.Caption:
                Set(p, BodyFont, CaptionSize, FontWeights.Normal, null, new Thickness(0, 0, 0, 12));
                p.FontStyle = FontStyles.Italic;
                p.Foreground = CaptionBrush;
                p.TextAlignment = TextAlignment.Center;
                break;
            default:
                Set(p, BodyFont, BodySize, FontWeights.Normal, null, new Thickness(0, 0, 0, 8));
                break;
        }
    }

    static void Set(Paragraph p, FontFamily f, double size, FontWeight w, Brush? bg, Thickness margin)
    {
        p.FontFamily = f;
        p.FontSize = size;
        p.FontWeight = w;
        p.Background = bg;
        p.Margin = margin;
    }

    /// <summary>
    /// Works out a paragraph's style from its formatting. A code block is a paragraph whose own font is
    /// monospace; a monospace word inside a normal paragraph (inline code) does not count.
    /// </summary>
    public static BlockStyle Classify(Paragraph p)
    {
        var runs = new List<Run>();
        bool hasImage = false;
        WalkInlines(p.Inlines, i =>
        {
            if (i is Run r && r.Text.Trim().Length > 0) runs.Add(r);
            if (i is InlineUIContainer) hasImage = true;
        });

        if (!hasImage && IsMono(p.FontFamily)) return BlockStyle.Code;
        if (runs.Count == 0) return BlockStyle.Normal;

        var max = runs.Max(r => r.FontSize);
        if (max >= 20) return BlockStyle.Heading;
        if (max >= 16) return BlockStyle.Subheading;
        if (Math.Abs(max - CaptionSize) < 0.5 && p.FontStyle == FontStyles.Italic) return BlockStyle.Caption;
        return BlockStyle.Normal;
    }

    public static void WalkInlines(InlineCollection inlines, Action<Inline> action)
    {
        foreach (var i in inlines.ToList())
        {
            action(i);
            if (i is Span s) WalkInlines(s.Inlines, action);
        }
    }

    // ---------- links ----------

    /// <summary>Colour of links, in the editor and in the PDF.</summary>
    public const string LinkColor = "#1565C0";
    static readonly Brush LinkBrush = FrozenBrush(Color.FromRgb(0x15, 0x65, 0xC0));

    static readonly System.Text.RegularExpressions.Regex UrlRegex =
        new(@"\bhttps?://[^\s<>""'`]+", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>
    /// Web addresses (http / https) in a text, as (start, length). Punctuation that ends the sentence is not part
    /// of the address ("see https://x.com/a." → "https://x.com/a"); a closing bracket only when it has an opening one.
    /// </summary>
    public static IEnumerable<(int Start, int Length)> FindUrls(string text)
    {
        foreach (System.Text.RegularExpressions.Match m in UrlRegex.Matches(text))
        {
            var url = m.Value;
            while (url.Length > 0)
            {
                char last = url[^1];
                if (".,;:!?".Contains(last)) { url = url[..^1]; continue; }
                char open = last switch { ')' => '(', ']' => '[', '}' => '{', _ => '\0' };
                if (open != '\0' && url.Count(ch => ch == open) < url.Count(ch => ch == last)) { url = url[..^1]; continue; }
                break;
            }
            if (url.Length > "https://".Length) yield return (m.Index, url.Length);
        }
    }

    /// <summary>
    /// Turns what the user typed into a link address: adds https:// to "example.com" or "www.x.com", keeps
    /// http / https / mailto. Null when it is not a usable address.
    /// </summary>
    public static string? NormalizeUrl(string? text)
    {
        var s = text?.Trim() ?? "";
        if (s.Length == 0 || s.Any(char.IsWhiteSpace)) return null;
        if (!s.Contains("://") && !s.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
            s = (s.Contains('@') && !s.Contains('/') ? "mailto:" : "https://") + s;
        return Uri.TryCreate(s, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" or "mailto" ? s : null;
    }

    /// <summary>Makes the text between two positions a link (blue, underlined, not spell-checked).</summary>
    public static Hyperlink MakeLink(TextPointer start, TextPointer end, string url)
    {
        var h = new Hyperlink(start, end);
        StyleLink(h, url);
        return h;
    }

    /// <summary>Inserts the address itself as a link at a position.</summary>
    public static Hyperlink InsertLink(TextPointer at, string url)
    {
        var h = new Hyperlink(new Run(url), at);
        StyleLink(h, url);
        return h;
    }

    static void StyleLink(Hyperlink h, string url)
    {
        h.NavigateUri = new Uri(url);
        h.Foreground = LinkBrush;
        h.TextDecorations = TextDecorations.Underline;
        h.Language = NoSpellLanguage;
    }

    /// <summary>The link a position is in, or null.</summary>
    public static Hyperlink? LinkAt(TextPointer? p)
    {
        for (DependencyObject? d = p?.Parent; d != null; d = (d as TextElement)?.Parent)
            if (d is Hyperlink h) return h;
        return null;
    }

    /// <summary>Removes a link but keeps its text.</summary>
    public static void Unlink(Hyperlink h)
    {
        var siblings = h.SiblingInlines;
        if (siblings == null) return;
        foreach (var inline in h.Inlines.ToList())
        {
            h.Inlines.Remove(inline);
            if (inline is TextElement te)
            {
                te.ClearValue(TextElement.ForegroundProperty);
                te.ClearValue(FrameworkContentElement.LanguageProperty);
            }
            siblings.InsertBefore(h, inline);
        }
        siblings.Remove(h);
    }

    /// <summary>
    /// Turns the web addresses written as plain text in a paragraph into links. Code blocks, inline code and
    /// existing links are left alone. Returns how many links were made.
    /// </summary>
    public static int AutoLink(Paragraph p)
    {
        if (Classify(p) == BlockStyle.Code) return 0;
        var found = new List<(TextPointer Start, TextPointer End, string Url)>();
        WalkInlines(p.Inlines, i =>
        {
            if (i is not Run r || IsMono(r.FontFamily) || LinkAt(r.ContentStart) != null) return;
            foreach (var (start, length) in FindUrls(r.Text))
                found.Add((r.ContentStart.GetPositionAtOffset(start), r.ContentStart.GetPositionAtOffset(start + length), r.Text.Substring(start, length)));
        });
        // text pointers follow the content, so the earlier ones stay right while later ones are wrapped first
        for (int k = found.Count - 1; k >= 0; k--)
            MakeLink(found[k].Start, found[k].End, found[k].Url);
        return found.Count;
    }

    /// <summary>Auto-links every paragraph of a document (table cells and lists included).</summary>
    public static int AutoLinkAll(FlowDocument doc) => AllParagraphs(doc.Blocks).ToList().Sum(AutoLink);

    public static IEnumerable<Paragraph> AllParagraphs(BlockCollection blocks)
    {
        foreach (var b in blocks)
        {
            switch (b)
            {
                case Paragraph p:
                    yield return p;
                    break;
                case List l:
                    foreach (var li in l.ListItems)
                        foreach (var p in AllParagraphs(li.Blocks)) yield return p;
                    break;
                case Section s:
                    foreach (var p in AllParagraphs(s.Blocks)) yield return p;
                    break;
                case Table t:
                    foreach (var rg in t.RowGroups)
                        foreach (var row in rg.Rows)
                            foreach (var cell in row.Cells)
                                foreach (var p in AllParagraphs(cell.Blocks)) yield return p;
                    break;
            }
        }
    }

    public static bool IsMono(FontFamily? f)
    {
        var s = f?.Source ?? "";
        return s.Contains("Consolas", StringComparison.OrdinalIgnoreCase)
            || s.Contains("Cascadia", StringComparison.OrdinalIgnoreCase)
            || s.Contains("Courier", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsEmpty(Paragraph p)
    {
        bool hasUi = false;
        WalkInlines(p.Inlines, i => { if (i is InlineUIContainer) hasUi = true; });
        return !hasUi && new TextRange(p.ContentStart, p.ContentEnd).Text.Trim().Length == 0;
    }

    public static string Text(FlowDocument doc) => new TextRange(doc.ContentStart, doc.ContentEnd).Text;

    public static List<Image> Images(FlowDocument doc)
    {
        var list = new List<Image>();
        foreach (var p in AllParagraphs(doc.Blocks))
            WalkInlines(p.Inlines, i => { if (i is InlineUIContainer { Child: Image img }) list.Add(img); });
        return list;
    }

    // ---------- images ----------

    static readonly string[] ImageExt = { ".png", ".jpg", ".jpeg", ".bmp", ".gif" };

    public static bool IsImageFile(string path) =>
        ImageExt.Contains(Path.GetExtension(path).ToLowerInvariant());

    /// <summary>Reads a screenshot from clipboard data (PNG, bitmap or an image file).</summary>
    public static BitmapSource? ImageFromData(IDataObject data)
    {
        try
        {
            if (data.GetDataPresent("PNG") && data.GetData("PNG") is MemoryStream ms)
                return FromBytes(ms.ToArray());

            if (data.GetDataPresent(DataFormats.FileDrop) && data.GetData(DataFormats.FileDrop) is string[] files)
            {
                var f = files.FirstOrDefault(IsImageFile);
                if (f != null) return FromBytes(File.ReadAllBytes(f));
            }

            if (data.GetDataPresent(DataFormats.Bitmap) && data.GetData(DataFormats.Bitmap) is BitmapSource bs)
                // Bgr32 drops the broken alpha channel that DIB clipboard images often have
                return FromBytes(ToPng(new FormatConvertedBitmap(bs, PixelFormats.Bgr32, null, 0)));
        }
        catch
        {
            // unreadable clipboard data: treat as no image
        }
        return null;
    }

    public static BitmapImage FromBytes(byte[] bytes)
    {
        var bi = new BitmapImage();
        bi.BeginInit();
        bi.CacheOption = BitmapCacheOption.OnLoad;
        bi.StreamSource = new MemoryStream(bytes);
        bi.EndInit();
        bi.Freeze();
        return bi;
    }

    public static byte[] ToPng(BitmapSource src)
    {
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(src));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    /// <summary>Cuts away fully transparent rows and columns around the picture, so the logo fills its box.</summary>
    static BitmapSource TrimTransparent(BitmapSource src)
    {
        var bgra = new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
        int w = bgra.PixelWidth, h = bgra.PixelHeight, stride = w * 4;
        var px = new byte[stride * h];
        bgra.CopyPixels(px, stride, 0);
        int left = w, right = -1, top = h, bottom = -1;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                if (px[y * stride + x * 4 + 3] > 8)
                {
                    if (x < left) left = x;
                    if (x > right) right = x;
                    if (y < top) top = y;
                    if (y > bottom) bottom = y;
                }
        if (right < 0) return src; // fully transparent: leave it
        if (left == 0 && top == 0 && right == w - 1 && bottom == h - 1) return src;
        return new CroppedBitmap(bgra, new System.Windows.Int32Rect(left, top, right - left + 1, bottom - top + 1));
    }

    /// <summary>
    /// Turns any picked image into the PNG kept as the cover logo: the first frame, at most 1200 px on its longest
    /// side (plenty for a 200 × 64 pt box at print quality), transparency kept, empty transparent edges cut off.
    /// </summary>
    public static byte[] LogoPng(byte[] imageBytes)
    {
        BitmapSource src = TrimTransparent(FromBytes(imageBytes));
        const int max = 1200;
        int longest = Math.Max(src.PixelWidth, src.PixelHeight);
        if (longest > max)
        {
            double f = (double)max / longest;
            src = new TransformedBitmap(src, new ScaleTransform(f, f));
        }
        return ToPng(src);
    }

    /// <summary>Bitmap for showing stored image bytes, or null when they are not a readable image.</summary>
    public static BitmapImage? ToBitmap(byte[] bytes)
    {
        try { return FromBytes(bytes); }
        catch { return null; }
    }

    /// <summary>Scales very wide images (4K screenshots) down before they go into the report.</summary>
    public static BitmapSource PrepareImage(BitmapSource src)
    {
        if (src.PixelWidth <= MaxStoredImageWidth) return src;
        double f = (double)MaxStoredImageWidth / src.PixelWidth;
        var scaled = new TransformedBitmap(src, new ScaleTransform(f, f));
        return FromBytes(ToPng(scaled));
    }

    /// <summary>Default width of an image in the editor: its pixel size, but never wider than the page.</summary>
    public static double DefaultWidth(BitmapSource src) => Math.Min(src.PixelWidth, MaxImageWidth);

    public static Paragraph CreateImageParagraph(BitmapSource src, double? width = null)
    {
        var img = new Image
        {
            Source = src,
            Stretch = Stretch.Uniform,
            Width = width ?? DefaultWidth(src),
        };
        return new Paragraph(new InlineUIContainer(img))
        {
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 4, 0, 8),
        };
    }

    /// <summary>The image in the paragraph at <paramref name="pos"/>, if there is one.</summary>
    public static Image? ImageAt(TextPointer? pos)
    {
        if (pos == null) return null;
        if (pos.Parent is InlineUIContainer { Child: Image direct }) return direct;
        var para = pos.Paragraph;
        if (para == null) return null;
        Image? found = null;
        WalkInlines(para.Inlines, i => { if (found == null && i is InlineUIContainer { Child: Image img }) found = img; });
        return found;
    }
}
