using System.IO.Compression;
using System.Text.Json;

namespace OSCPReportWriter;

/// <summary>
/// A report file (.oscpr) is a zip: report.json + docs/&lt;key&gt;.xamlpackage for every section.
/// </summary>
public static class ReportStore
{
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>Where an untitled report is autosaved until it gets a real file name.</summary>
    public static string RecoveryPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "OSCPReportWriter", "recovery", "untitled.oscpr");

    public static void Save(Report report, string path)
    {
        var valid = Sections.AllKeys(report.Info).ToHashSet();
        var tmp = path + ".tmp";
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);

        using (var fs = File.Create(tmp))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            var info = zip.CreateEntry("report.json");
            using (var s = info.Open())
                JsonSerializer.Serialize(s, report.Info, Json);

            foreach (var (key, data) in report.Docs)
            {
                if (!valid.Contains(key)) continue; // section that was deleted
                var e = zip.CreateEntry($"docs/{key}.xamlpackage", CompressionLevel.Fastest);
                using var s = e.Open();
                s.Write(data);
            }

            if (report.Logo is { Length: > 0 })
            {
                var e = zip.CreateEntry("logo.png", CompressionLevel.Fastest);
                using var s = e.Open();
                s.Write(report.Logo);
            }
        }

        if (File.Exists(path))
            File.Copy(path, path + ".bak", overwrite: true);
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>Copies of the report taken each time a PDF is exported (newest <see cref="MaxExportCopies"/> kept).</summary>
    public static string ExportCopiesFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "OSCPReportWriter", "export-copies");

    public const int MaxExportCopies = 15;

    /// <summary>
    /// Saves a quiet copy of the report as it was when the PDF was exported, so text deleted by mistake
    /// (and then autosaved over) can still be found. Never throws.
    /// </summary>
    public static string? SaveExportCopy(Report report, string? reportPath, string? folder = null)
    {
        try
        {
            var dir = folder ?? ExportCopiesFolder;
            Directory.CreateDirectory(dir);
            var name = reportPath == null ? "untitled" : Path.GetFileNameWithoutExtension(reportPath);
            var path = Path.Combine(dir, $"{name}-{DateTime.Now:yyyyMMdd-HHmmss}.oscpr");
            Save(report, path);
            File.Delete(path + ".bak"); // only one export per second can exist anyway

            foreach (var old in new DirectoryInfo(dir).GetFiles("*.oscpr")
                         .OrderByDescending(f => f.LastWriteTimeUtc).Skip(MaxExportCopies))
                old.Delete();
            return path;
        }
        catch
        {
            return null; // a missing copy must never stop the export
        }
    }

    public static Report Load(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        var entry = zip.GetEntry("report.json") ?? throw new InvalidDataException("Not an OSCP report file.");

        var report = new Report();
        using (var s = entry.Open())
            report.Info = JsonSerializer.Deserialize<ReportInfo>(s, Json) ?? new ReportInfo();
        Sections.Upgrade(report.Info);

        if (zip.GetEntry("logo.png") is { } logo)
        {
            using var s = logo.Open();
            report.Logo = ReadAll(s);
        }

        foreach (var e in zip.Entries)
        {
            if (!e.FullName.StartsWith("docs/") || !e.FullName.EndsWith(".xamlpackage")) continue;
            var key = e.FullName["docs/".Length..^".xamlpackage".Length];
            using var s = e.Open();
            report.Docs[key] = ReadAll(s);
        }
        return report;
    }

    /// <summary>All bytes of a stream.</summary>
    internal static byte[] ReadAll(Stream s)
    {
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }

    /// <summary>Deep copy of the exam details, so a background PDF export never sees half-made edits.</summary>
    public static ReportInfo Clone(ReportInfo info) =>
        JsonSerializer.Deserialize<ReportInfo>(JsonSerializer.Serialize(info, Json), Json)!;

    public static void DeleteRecovery()
    {
        try
        {
            var p = RecoveryPath;
            foreach (var f in new[] { p, p + ".bak", p + ".tmp" })
                if (File.Exists(f)) File.Delete(f);
        }
        catch { }
    }
}
