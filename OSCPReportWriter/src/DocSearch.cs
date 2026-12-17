using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Documents;

namespace OSCPReportWriter;

/// <summary>
/// Find / replace inside FlowDocuments. A match may cross formatting (several runs) but not a paragraph,
/// line break or image.
/// </summary>
public static partial class DocSearch
{
    sealed record Piece(Run Run, int Start);

    /// <summary>The paragraph's text, with a separator for line breaks and images, plus where each run starts.</summary>
    static (string Text, List<Piece> Map) ParagraphText(Paragraph p)
    {
        var sb = new StringBuilder();
        var map = new List<Piece>();
        DocHelper.WalkInlines(p.Inlines, i =>
        {
            if (i is Run r)
            {
                map.Add(new Piece(r, sb.Length));
                sb.Append(r.Text);
            }
            else if (i is LineBreak or InlineUIContainer)
            {
                sb.Append('\u0001');
            }
        });
        return (sb.ToString(), map);
    }

    static TextPointer? Pos(List<Piece> map, int offset, bool isEnd)
    {
        foreach (var piece in map)
        {
            int len = piece.Run.Text.Length;
            bool inside = isEnd
                ? offset > piece.Start && offset <= piece.Start + len
                : offset >= piece.Start && offset < piece.Start + len;
            if (inside) return piece.Run.ContentStart.GetPositionAtOffset(offset - piece.Start);
        }
        return null;
    }

    static IEnumerable<TextRange> Matches(Paragraph p, string find, StringComparison cmp)
    {
        if (find.Length == 0) yield break;
        var (text, map) = ParagraphText(p);
        int at = 0;
        while ((at = text.IndexOf(find, at, cmp)) >= 0)
        {
            var start = Pos(map, at, false);
            var end = Pos(map, at + find.Length, true);
            if (start != null && end != null) yield return new TextRange(start, end);
            at += find.Length;
        }
    }

    public static List<TextRange> FindAll(FlowDocument doc, string find, StringComparison cmp) =>
        DocHelper.AllParagraphs(doc.Blocks).SelectMany(p => Matches(p, find, cmp).ToList()).ToList();

    /// <summary>The first match that starts at or after <paramref name="from"/> (null = from the start).</summary>
    public static TextRange? FindFrom(FlowDocument doc, TextPointer? from, string find, StringComparison cmp)
    {
        foreach (var p in DocHelper.AllParagraphs(doc.Blocks))
        {
            if (from != null && p.ContentEnd.CompareTo(from) < 0) continue;
            foreach (var m in Matches(p, find, cmp))
                if (from == null || m.Start.CompareTo(from) >= 0) return m;
        }
        return null;
    }

    /// <summary>Replaces every match; returns how many were replaced.</summary>
    public static int ReplaceAll(FlowDocument doc, string find, string replace, StringComparison cmp)
    {
        int count = 0;
        foreach (var p in DocHelper.AllParagraphs(doc.Blocks).ToList())
        {
            // last match first, so the earlier positions stay valid
            var matches = Matches(p, find, cmp).ToList();
            for (int i = matches.Count - 1; i >= 0; i--)
            {
                matches[i].Text = replace;
                count++;
            }
        }
        return count;
    }

    public static bool Same(string a, string b, bool matchCase) =>
        string.Equals(a, b, matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);

    // ---------- pasted text ----------

    [GeneratedRegex(@"\x1B(?:\[[0-?]*[ -/]*[@-~]|\][^\x07\x1B]*(?:\x07|\x1B\\)|[@-Z\\-_])")]
    private static partial Regex AnsiRegex();

    [GeneratedRegex(@"[\x00-\x08\x0B\x0C\x0E-\x1F\x7F]")]
    private static partial Regex ControlRegex();

    /// <summary>
    /// Cleans text copied from a terminal: removes colour / escape codes and other control characters,
    /// and trailing spaces at the end of each line. Tabs and line breaks are kept.
    /// </summary>
    public static string CleanPastedText(string text)
    {
        text = text.Replace("\r\n", "\n").Replace('\r', '\n');
        text = AnsiRegex().Replace(text, "");
        text = ControlRegex().Replace(text, "");
        var lines = text.Split('\n').Select(l => l.TrimEnd(' ', '\t', '\u00A0'));
        return string.Join("\n", lines).TrimEnd('\n');
    }
}
