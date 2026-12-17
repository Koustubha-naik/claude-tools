namespace OSCPReportWriter;

/// <summary>One editable section (a rich-text document stored under <see cref="Key"/>).</summary>
public class SectionInfo
{
    public string Key { get; set; } = NewKey();
    public string Title { get; set; } = "New Section";

    /// <summary>Starter text shown while the section has never been edited (see <see cref="Sections.DefaultText"/>).</summary>
    public string? Template { get; set; }

    public static string NewKey() => "s" + Guid.NewGuid().ToString("N");
}

/// <summary>A top-level chapter: its own text (body) plus any number of sections.</summary>
public class Chapter
{
    /// <summary>Document key of the chapter's own text, shown before its sections.</summary>
    public string Key { get; set; } = "c" + Guid.NewGuid().ToString("N");
    public string Title { get; set; } = "New Chapter";
    public string? Template { get; set; }

    /// <summary>Show the table of all machines and flags at the end of this chapter's text.</summary>
    public bool ShowOverview { get; set; }

    /// <summary>Start this chapter on a new page in the PDF (off = it follows the previous chapter).</summary>
    public bool NewPage { get; set; } = true;

    /// <summary>Print this chapter after the machines (e.g. an appendix).</summary>
    public bool AfterMachines { get; set; }

    public List<SectionInfo> Sections { get; set; } = new();
}

public class Machine
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "New Machine";
    public string Ip { get; set; } = "";
    public string Category { get; set; } = Categories.Standalone;
    public string LocalFlag { get; set; } = "";
    public string ProofFlag { get; set; } = "";

    /// <summary>User-defined rows for the machine's details table (e.g. OS, credentials).</summary>
    public List<MachineField> Extras { get; set; } = new();
    public List<SectionInfo> Sections { get; set; } = new();
}

public class MachineField
{
    public string Name { get; set; } = "";
    public string Value { get; set; } = "";
}

public static class Categories
{
    public const string ActiveDirectory = "Active Directory";
    public const string Standalone = "Standalone";
    public static readonly string[] All = { ActiveDirectory, Standalone };
}

public class ReportInfo
{
    public const int CurrentFormat = 2;

    public int FormatVersion { get; set; } = CurrentFormat;
    public string StudentName { get; set; } = "";
    public string Osid { get; set; } = "";
    public string Email { get; set; } = "";
    public string ExamDate { get; set; } = "";

    // Look of the report. The defaults are the OSCP ones, so files saved before these existed keep their look.
    /// <summary>Template the report was started from: empty, offsec, htb or tcm.</summary>
    public string Style { get; set; } = "offsec";
    public string Title { get; set; } = "OSCP Exam Report";
    public string Subtitle { get; set; } = "OffSec Certified Professional";
    /// <summary>Main colour of the PDF (titles, lines, table headers), as #RRGGBB.</summary>
    public string Accent { get; set; } = ReportStyles.DefaultAccent;
    public List<Chapter> Chapters { get; set; } = new();
    public List<Machine> Machines { get; set; } = new();
}

public class Report
{
    public ReportInfo Info { get; set; } = new();

    /// <summary>Section key -> FlowDocument saved as XamlPackage (text + images).</summary>
    public Dictionary<string, byte[]> Docs { get; } = new();

    /// <summary>Cover-page logo as PNG (saved as logo.png in the file), or null.</summary>
    public byte[]? Logo { get; set; }

    public static Report CreateNew(string style = "offsec") => ReportStyles.Create(style);
}

public static class Sections
{
    public record Def(string Key, string Title);

    static readonly Def[] MachineDefaults =
    {
        new("enum", "Service Enumeration"),
        new("initial", "Initial Access"),
        new("privesc", "Privilege Escalation"),
        new("post", "Post-Exploitation"),
        new("proof", "Proof Screenshots"),
    };

    /// <summary>Summary + Methodology. Keys match format 1 so old reports keep their text.</summary>
    public static List<Chapter> DefaultChapters() => new()
    {
        new Chapter
        {
            Key = "summary", Title = "High-Level Summary", Template = "summary", ShowOverview = true,
            Sections = { new SectionInfo { Key = "recommendations", Title = "Recommendations", Template = "recommendations" } },
        },
        new Chapter
        {
            Key = "meth", Title = "Methodology",
            Sections =
            {
                new SectionInfo { Key = "meth_info", Title = "Information Gathering", Template = "meth_info" },
                new SectionInfo { Key = "meth_pen", Title = "Penetration", Template = "meth_pen" },
                new SectionInfo { Key = "meth_access", Title = "Maintaining Access", Template = "meth_access" },
                new SectionInfo { Key = "meth_clean", Title = "House Cleaning", Template = "meth_clean" },
            },
        },
    };

    public static Machine NewMachine(string name)
    {
        var m = new Machine { Name = name };
        m.Sections = MachineDefaults.Select(d => new SectionInfo { Title = d.Title, Template = d.Key }).ToList();
        return m;
    }

    /// <summary>Brings a loaded report up to the current format.</summary>
    public static void Upgrade(ReportInfo info)
    {
        info.Chapters ??= new();
        info.Machines ??= new();
        foreach (var m in info.Machines)
        {
            m.Sections ??= new();
            m.Extras ??= new();
        }

        if (info.FormatVersion < 2)
        {
            // format 1 had a fixed structure; recreate it with the same document keys
            info.Chapters = DefaultChapters();
            foreach (var m in info.Machines)
                m.Sections = MachineDefaults
                    .Select(d => new SectionInfo { Key = $"m{m.Id}_{d.Key}", Title = d.Title, Template = d.Key })
                    .ToList();
        }
        info.FormatVersion = ReportInfo.CurrentFormat;
    }

    public static IEnumerable<string> AllKeys(ReportInfo info)
    {
        foreach (var c in info.Chapters)
        {
            yield return c.Key;
            foreach (var s in c.Sections) yield return s.Key;
        }
        foreach (var m in info.Machines)
            foreach (var s in m.Sections) yield return s.Key;
    }

    /// <summary>
    /// Starter text for a section that has never been edited. One paragraph per line:
    /// "# " heading, "## " subheading, "`" code line, anything else normal text.
    /// </summary>
    public static string DefaultText(string? template) => template switch
    {
        "summary" =>
            "I was tasked with performing a penetration test against the OffSec exam network. The goal was to find vulnerabilities, exploit them to gain access to the target systems, and document every step so it can be reproduced.\n" +
            "During the exam I compromised the machines listed in the table below.",
        "recommendations" =>
            "Apply the latest security patches to all systems, remove or harden the vulnerable services described in this report, enforce strong and unique passwords, and follow the principle of least privilege for user and service accounts.",
        "meth_info" =>
            "The information gathering phase focused on identifying the hosts in scope. For each target I enumerated open ports and running services to find possible attack vectors.",
        "meth_pen" =>
            "In the penetration phase I used the gathered information to exploit vulnerable services and gain an initial foothold, then escalated privileges to obtain administrative or root access.",
        "meth_access" =>
            "After gaining access I made sure I could regain it when needed, so the full impact of each vulnerability could be demonstrated.",
        "meth_clean" =>
            "After testing was finished, all tools, files and user accounts created during the exam were removed from the target systems.",
        "enum" =>
            "## Port Scan Results\n" +
            "\n" +
            "`nmap -p- -sC -sV -oN nmap.txt <IP>\n" +
            "## Service Details\n" +
            "",
        "initial" =>
            "## Vulnerability Explanation\n" +
            "\n" +
            "## Vulnerability Fix\n" +
            "\n" +
            "## Severity\n" +
            "\n" +
            "## Steps to Reproduce\n" +
            "\n" +
            "## Proof of Concept Code\n" +
            "",
        "privesc" =>
            "## Vulnerability Explanation\n" +
            "\n" +
            "## Vulnerability Fix\n" +
            "\n" +
            "## Severity\n" +
            "\n" +
            "## Steps to Reproduce\n" +
            "",
        "post" =>
            "",
        "proof" =>
            "local.txt, with ipconfig / ifconfig, from an interactive shell:\n" +
            "\n" +
            "proof.txt, with ipconfig / ifconfig, from an interactive shell:\n" +
            "",
        _ => ReportStyles.Text(template),
    };
}
