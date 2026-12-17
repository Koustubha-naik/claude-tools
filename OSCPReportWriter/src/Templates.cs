namespace OSCPReportWriter;

/// <summary>
/// The report templates offered for a new report (structure, starter texts, title and colour) and the
/// small set of colours the user can pick. The structures follow the usual layout of each exam's report;
/// all wording is our own placeholder text for the user to replace.
/// </summary>
public static class ReportStyles
{
    public const string DefaultAccent = "#1F3864";

    public sealed record Colour(string Name, string Hex);

    /// <summary>The only colours offered (kept short on purpose).</summary>
    public static readonly Colour[] Colours =
    {
        new("Navy", "#1F3864"),
        new("Teal", "#00796B"),
        new("Green", "#2E7D32"),
        new("Red", "#B71C1C"),
        new("Purple", "#5E35B1"),
        new("Charcoal", "#37474F"),
    };

    public sealed record Style(string Id, string Name, string Description, string Title, string Subtitle, string Accent);

    public static readonly Style[] All =
    {
        new("empty", "Empty", "Only the cover page. Add your own chapters, sections and machines.",
            "Penetration Test Report", "", "#37474F"),
        new("offsec", "OffSec – OSCP", "Summary, methodology, then each machine with its flags (AD set and standalone).",
            "OSCP Exam Report", "OffSec Certified Professional", "#1F3864"),
        new("htb", "HTB – CPTS", "Executive summary, compromise walkthrough, remediation, technical findings and appendices.",
            "Penetration Test Report", "HTB Certified Penetration Testing Specialist – Exam Report", "#2E7D32"),
        new("tcm", "TCM Security – PNPT", "Assessment overview, scope, executive summary, technical findings (external and internal).",
            "Penetration Test Report", "Practical Network Penetration Tester – Exam Report", "#B71C1C"),
    };

    public static Style Get(string? id) => All.FirstOrDefault(s => s.Id == id) ?? All[1];

    /// <summary>A valid #RRGGBB colour, or the default navy.</summary>
    public static string ValidAccent(string? hex) =>
        hex is { Length: 7 } && hex[0] == '#' && hex.Skip(1).All(Uri.IsHexDigit) ? hex.ToUpperInvariant() : DefaultAccent;

    public static Report Create(string styleId)
    {
        var style = Get(styleId);
        var r = new Report();
        r.Info.Style = style.Id;
        r.Info.Title = style.Title;
        r.Info.Subtitle = style.Subtitle;
        r.Info.Accent = style.Accent;
        r.Logo = DefaultLogo(style.Id);
        r.Info.Chapters = style.Id switch
        {
            "empty" => new List<Chapter>(),
            "htb" => Htb(),
            "tcm" => Tcm(),
            _ => Sections.DefaultChapters(),
        };
        return r;
    }

    /// <summary>
    /// The vendor's logo for a template's cover (Assets/logos/&lt;id&gt;.png, recoloured for a white page), or null.
    /// The user can change or remove it on the Exam Details page.
    /// </summary>
    public static byte[]? DefaultLogo(string styleId)
    {
        if (styleId is not ("offsec" or "htb" or "tcm")) return null;
        try
        {
            var res = System.Windows.Application.GetResourceStream(new Uri($"pack://application:,,,/Assets/logos/{styleId}.png"));
            if (res == null) return null;
            using var s = res.Stream;
            return DocHelper.LogoPng(ReportStore.ReadAll(s));
        }
        catch
        {
            return null; // a missing logo must never stop a new report
        }
    }

    // ---------- structures ----------

    static Chapter C(string title, string? template, params (string Title, string? Template)[] sections) => new()
    {
        Title = title,
        Template = template,
        Sections = sections.Select(s => new SectionInfo { Title = s.Title, Template = s.Template }).ToList(),
    };

    /// <summary>Lets short chapters follow on the same page instead of each taking a page.</summary>
    static List<Chapter> FollowOn(List<Chapter> chapters, params string[] titles)
    {
        foreach (var c in chapters.Where(c => titles.Contains(c.Title))) c.NewPage = false;
        return chapters;
    }

    static List<Chapter> Htb()
    {
        var appendices = C("Appendices", "appendices",
            ("Finding Severities", "severities"),
            ("Host & Service Discovery", "hosts"),
            ("Subdomain Discovery", null),
            ("Exploited Hosts", "exploited"),
            ("Compromised Users", "users"),
            ("Changes / Host Cleanup", "cleanup"),
            ("Flags Discovered", "flags"));
        appendices.AfterMachines = true;
        appendices.ShowOverview = true; // the machines / flags table

        return FollowOn(new()
        {
            C("Statement of Confidentiality", "confidential"),
            C("Engagement Contacts", "contacts"),
            C("Executive Summary", "exec",
                ("Approach", "approach"),
                ("Scope", "scope"),
                ("Assessment Overview and Recommendations", "overview")),
            C("Network Penetration Test Assessment Summary", null,
                ("Summary of Findings", "findings_summary")),
            C("Internal Network Compromise Walkthrough", "walkthrough_intro",
                ("Detailed Walkthrough", "walkthrough")),
            C("Remediation Summary", null,
                ("Short Term", "remed_short"),
                ("Medium Term", "remed_medium"),
                ("Long Term", "remed_long")),
            C("Technical Findings Details", null,
                ("Finding 1 – Title of the finding", "finding")),
            appendices,
        }, "Engagement Contacts", "Remediation Summary");
    }

    static List<Chapter> Tcm()
    {
        var extra = C("Additional Reports and Scans", "scans");
        extra.AfterMachines = true;

        return FollowOn(new()
        {
            C("Confidentiality Statement", "confidential"),
            C("Disclaimer", "disclaimer"),
            C("Contact Information", "contacts"),
            C("Assessment Overview", "assess_overview"),
            C("Assessment Components", null,
                ("External Penetration Test", "ext_test"),
                ("Internal Penetration Test", "int_test")),
            C("Finding Severity Ratings", "severities"),
            C("Scope", "scope",
                ("Scope Exclusions", "exclusions"),
                ("Client Allowances", "allowances")),
            C("Executive Summary", "exec",
                ("Attack Summary", "attack_summary"),
                ("Security Strengths", "strengths"),
                ("Security Weaknesses", "weaknesses"),
                ("Vulnerabilities by Impact", "by_impact")),
            C("External Penetration Test Findings", null,
                ("EPT-001: Title of the finding", "finding")),
            C("Internal Penetration Test Findings", null,
                ("IPT-001: Title of the finding", "finding")),
            extra,
        }, "Disclaimer", "Contact Information", "Assessment Components", "Finding Severity Ratings", "Scope");
    }

    // ---------- starter texts ("## " subheading, "# " heading, "`" code, "|" table row) ----------

    const string Finding =
        "| Severity | CVSS score | Affected hosts |\n" +
        "| High | 8.8 | 10.10.10.10 |\n" +
        "## Description\n\n" +
        "## Impact\n\n" +
        "## Steps to Reproduce\n\n" +
        "## Remediation\n\n" +
        "## References\n";

    const string Severities =
        "| Severity | CVSS v3 score | Meaning |\n" +
        "| Critical | 9.0 – 10.0 | Easy to exploit and leads to full compromise of systems or data. Fix immediately. |\n" +
        "| High | 7.0 – 8.9 | Exploitable with little effort; leads to significant access or data exposure. Fix as soon as possible. |\n" +
        "| Medium | 4.0 – 6.9 | Needs specific conditions or gives limited access. Plan a fix. |\n" +
        "| Low | 0.1 – 3.9 | Small impact on its own; worth fixing as part of normal hardening. |\n" +
        "| Informational | – | No direct risk; noted as good practice. |";

    public static string Text(string? template) => template switch
    {
        "confidential" =>
            "This document contains confidential information about the security of the assessed environment. " +
            "It is intended only for the client named in this report and must not be shared without written permission.",
        "disclaimer" =>
            "This assessment covers only the systems in scope during the testing window. A penetration test is a " +
            "point-in-time check; it cannot guarantee that every vulnerability has been found.",
        "contacts" =>
            "| Name | Role | Email |\n" +
            "|  | Client contact |  |\n" +
            "|  | Penetration tester |  |",
        "exec" =>
            "Summarise the engagement for a non-technical reader: what was tested, the most important results and what should happen next.",
        "approach" =>
            "Describe the type of test (e.g. black box / grey box), the starting point and how testing was carried out.",
        "scope" =>
            "| Host / URL / Range | Description |\n" +
            "|  |  |",
        "overview" =>
            "Give the overall result and the main recommendations, in plain language.",
        "findings_summary" =>
            "| # | Severity | Finding | Page |\n" +
            "| 1 |  |  |  |",
        "walkthrough_intro" =>
            "A step-by-step account of how access was gained and expanded, from the first foothold to full compromise.",
        "walkthrough" =>
            "## Initial Foothold\n\n" +
            "## Lateral Movement\n\n" +
            "## Privilege Escalation\n\n" +
            "## Domain Compromise\n",
        "finding" => Finding,
        "severities" => Severities,
        "appendices" =>
            "Supporting detail for the findings above. The table below lists every machine and the flags collected.",
        "hosts" =>
            "| Host | Open ports / services |\n" +
            "|  |  |",
        "exploited" =>
            "| Host | Scope | Method |\n" +
            "|  |  |  |",
        "users" =>
            "| Username | Type | Method / where found |\n" +
            "|  |  |  |",
        "cleanup" =>
            "List anything created or changed during testing (files, accounts, services) and whether it was removed.",
        "flags" =>
            "| # | Host | Flag | Method |\n" +
            "| 1 |  |  |  |",
        "assess_overview" =>
            "Testing followed four phases: planning (scope and rules of engagement), discovery (scanning and enumeration), " +
            "attack (confirming and exploiting vulnerabilities) and reporting.",
        "ext_test" =>
            "Testing of the internet-facing hosts and services in scope.",
        "int_test" =>
            "Testing from inside the network, as an attacker who has gained an initial foothold would.",
        "exclusions" =>
            "List anything that was explicitly out of scope.",
        "allowances" =>
            "List anything the client provided or allowed (credentials, access, exceptions).",
        "attack_summary" =>
            "| Step | Action | Recommendation |\n" +
            "| 1 |  |  |",
        "strengths" =>
            "List controls that worked well during testing.",
        "weaknesses" =>
            "List the main weaknesses found.",
        "by_impact" =>
            "| Critical | High | Medium | Low | Informational |\n" +
            "| 0 | 0 | 0 | 0 | 0 |",
        "scans" =>
            "Attach or summarise any extra scan output that supports the findings.",
        _ => "",
    };
}
