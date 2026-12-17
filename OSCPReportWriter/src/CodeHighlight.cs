using System.Text.RegularExpressions;

namespace OSCPReportWriter;

public enum CodeKind { Plain, Prompt, Command, Comment, Ip, Url, String, Hash, Open }

public sealed record CodePiece(string Text, CodeKind Kind);

/// <summary>
/// Colour-codes terminal and code text for the PDF: shell prompts and the commands typed after them,
/// comments, IP addresses, URLs, quoted strings, 32-hex values (flags / NTLM hashes) and "open" ports.
/// Kept simple on purpose: it never changes the text, only splits it into coloured pieces.
/// </summary>
public static partial class CodeHighlight
{
    // Prompts: the part before the command. Order matters: the longer / more specific ones first.
    [GeneratedRegex(@"^(?:" +
        @"└─[$#]\s?" +                                   // Kali two-line prompt, 2nd line
        @"|\*Evil-WinRM\*\s+PS\s[^>]*>\s?" +             // evil-winrm
        @"|PS\s[^>]*>\s?" +                              // PowerShell
        @"|[A-Za-z]:\\[^>]*>" +                          // cmd.exe
        @"|[\w.-]+@[\w.-]+:[^$#\n]*[$#]\s?" +            // user@host:~$
        @"|(?:meterpreter|msf\d?(?:\s[^>]*)?|mysql|MariaDB \[[^\]]*\]|SQL(?:\s\([^)]*\))?|ftp|smb:\s[^>]*)\s?>\s?" +
        @"|\$\s" +                                       // bare "$ "
        @")")]
    private static partial Regex PromptRegex();

    // First line of the Kali two-line prompt, e.g. ┌──(kali㉿kali)-[~/htb]
    [GeneratedRegex(@"^┌──\(.*$")]
    private static partial Regex KaliTopRegex();

    [GeneratedRegex(@"^\s*(?:#(?!!)|//)")]
    private static partial Regex CommentRegex();

    [GeneratedRegex(
        @"(?<url>https?://[^\s'""<>]+)" +
        @"|(?<ip>\b(?:\d{1,3}\.){3}\d{1,3}(?:/\d{1,2})?(?::\d{1,5})?\b)" +
        @"|(?<hash>\b[0-9a-fA-F]{32}\b)" +
        @"|(?<str>""(?:[^""\\\n]|\\.)*""|'[^'\n]*')" +
        @"|(?<open>\bopen\b)")]
    private static partial Regex TokenRegex();

    public static List<List<CodePiece>> Lines(string text) =>
        text.Split('\n').Select(Line).ToList();

    public static List<CodePiece> Line(string line)
    {
        var res = new List<CodePiece>();
        if (KaliTopRegex().IsMatch(line))
        {
            res.Add(new(line, CodeKind.Prompt));
            return res;
        }

        var prompt = PromptRegex().Match(line);
        if (prompt.Success && prompt.Length > 0)
        {
            res.Add(new(prompt.Value, CodeKind.Prompt));
            Tokens(line[prompt.Length..], CodeKind.Command, res);
            return res;
        }

        if (CommentRegex().IsMatch(line))
        {
            res.Add(new(line, CodeKind.Comment));
            return res;
        }

        Tokens(line, CodeKind.Plain, res);
        return res;
    }

    /// <summary>Splits text into tokens; the text between tokens gets <paramref name="baseKind"/>.</summary>
    static void Tokens(string text, CodeKind baseKind, List<CodePiece> res)
    {
        int pos = 0;
        foreach (Match m in TokenRegex().Matches(text))
        {
            var kind = m.Groups["url"].Success ? CodeKind.Url
                : m.Groups["ip"].Success ? CodeKind.Ip
                : m.Groups["hash"].Success ? CodeKind.Hash
                : m.Groups["str"].Success ? CodeKind.String
                : CodeKind.Open;
            if (kind == CodeKind.Open && baseKind == CodeKind.Command) continue; // "open" in a command is just a word
            if (m.Index > pos) res.Add(new(text[pos..m.Index], baseKind));
            res.Add(new(m.Value, kind));
            pos = m.Index + m.Length;
        }
        if (pos < text.Length || res.Count == 0) res.Add(new(text[pos..], baseKind));
    }
}
