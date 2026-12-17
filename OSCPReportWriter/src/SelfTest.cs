using System.IO.Compression;
using System.Text;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace OSCPReportWriter;

/// <summary>
/// Run with: OSCPReportWriter.exe --selftest &lt;folder&gt;.
/// Writes selftest.log, test.oscpr, test.pdf, page01.png… and annotated.png.
/// </summary>
public static class SelfTest
{
    static void Assert(bool ok, string what)
    {
        if (!ok) throw new Exception("check failed: " + what);
    }

    public static int Run(string outDir)
    {
        Directory.CreateDirectory(outDir);
        var log = new StringBuilder();
        try
        {
            // ---------- build a report ----------
            var r = Report.CreateNew();
            r.Info.StudentName = "Test Student";
            r.Info.Osid = "OS-12345";
            r.Info.Email = "student@example.com";
            r.Info.ExamDate = "17 December 2026";
            var web = Sections.NewMachine("WEB01");
            web.Ip = "192.168.50.20";
            web.LocalFlag = "11112222333344445555666677778888";
            web.ProofFlag = "99990000aaaabbbbccccddddeeeeffff";
            var dc = Sections.NewMachine("DC01");
            dc.Ip = "192.168.50.10";
            dc.Category = Categories.ActiveDirectory;
            dc.ProofFlag = "7f3c0e2d9a1b4c5d6e7f8a9b0c1d2e3f";
            dc.Extras.Add(new MachineField { Name = "OS", Value = "Windows Server 2022" });
            dc.Extras.Add(new MachineField { Name = "Credentials", Value = "svc_sql : Summer2026!" });
            dc.Extras.Add(new MachineField()); // empty row is skipped in the PDF
            r.Info.Machines.Add(web);
            r.Info.Machines.Add(dc);
            Assert(web.Sections.Count == 5, "new machine has 5 sections");

            // structure edits: add a section, delete a section, add an appendix chapter
            var lateral = new SectionInfo { Title = "Lateral Movement" };
            web.Sections.Insert(3, lateral);
            dc.Sections.RemoveAll(s => s.Template == "post");
            var appendix = new Chapter { Title = "Appendix – Tools Used", AfterMachines = true };
            appendix.Sections.Add(new SectionInfo { Title = "Wordlists" });
            r.Info.Chapters.Add(appendix);

            var enumKey = web.Sections[0].Key;
            r.Docs[enumKey] = DocHelper.Serialize(EnumDoc());
            r.Docs[lateral.Key] = DocHelper.Serialize(TableDoc());
            r.Docs[appendix.Key] = DocHelper.Serialize(LinkDoc());

            // screenshot editor: draw every kind of mark, crop, and put the result in DC01's proof section
            var annotated = AnnotateTest();
            File.WriteAllBytes(Path.Combine(outDir, "annotated.png"), DocHelper.ToPng(annotated));
            ImageEditorWindow.CreateForTest(annotated).Close();
            log.AppendLine("image editor window: builds OK");
            // screenshot editor extras: pixelate, trim, and a picture of the window itself
            {
                // pixelate changes the area into flat blocks
                var px = Annotation.Render(annotated, new[] { new Annotation { Kind = AnnKind.Pixelate, A = new Point(0, 0), B = new Point(300, 200) } }, null);
                var conv = new System.Windows.Media.Imaging.FormatConvertedBitmap(px, System.Windows.Media.PixelFormats.Bgra32, null, 0);
                var row = new byte[300 * 4];
                conv.CopyPixels(new Int32Rect(0, 5, 300, 1), row, 300 * 4, 0);
                int distinct = Enumerable.Range(0, 300).Select(i => BitConverter.ToInt32(row, i * 4)).Distinct().Count();
                Assert(distinct <= 300 / 10 + 2, $"pixelate makes blocks ({distinct} colours in a 300 px row)");

                // trim: a small picture in the middle of a big plain black area is cut out with a small margin
                var dv = new System.Windows.Media.DrawingVisual();
                using (var draw = dv.RenderOpen())
                {
                    draw.DrawRectangle(System.Windows.Media.Brushes.Black, null, new Rect(0, 0, 1000, 800));
                    draw.DrawRectangle(System.Windows.Media.Brushes.LimeGreen, null, new Rect(100, 80, 400, 200));
                }
                var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(1000, 800, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                rtb.Render(dv);
                var trimmed = Annotation.TrimArea(rtb, new Rect(0, 0, 1000, 800));
                Assert(trimmed is { } tr && Math.Abs(tr.X - 88) <= 2 && Math.Abs(tr.Y - 68) <= 2 && Math.Abs(tr.Width - 424) <= 3 && Math.Abs(tr.Height - 224) <= 3,
                       $"trim finds the content ({trimmed})");
                _ = Annotation.TrimArea(annotated, new Rect(0, 0, annotated.PixelWidth, annotated.PixelHeight)); // a busy image must not throw

                log.AppendLine("screenshot editor: pixelate, trim OK");
            }

            var proofDoc = DocHelper.Create();
            proofDoc.Blocks.Add(DocHelper.NewParagraph("proof.txt with ipconfig:", BlockStyle.Normal));
            proofDoc.Blocks.Add(DocHelper.CreateImageParagraph(annotated, DocHelper.MaxImageWidth * 0.6));
            proofDoc.Blocks.Add(DocHelper.NewParagraph("proof.txt on DC01 with ipconfig", BlockStyle.Caption));
            r.Docs[dc.Sections.First(s => s.Template == "proof").Key] = DocHelper.Serialize(proofDoc);
            log.AppendLine($"serialized enum section: {r.Docs[enumKey].Length} bytes");

            // ---------- save / load ----------
            var path = Path.Combine(outDir, "test.oscpr");
            foreach (var old in new[] { path, path + ".bak" }) if (File.Exists(old)) File.Delete(old);
            ReportStore.Save(r, path);
            ReportStore.Save(r, path); // second save exercises the .bak path
            Assert(File.Exists(path + ".bak"), ".bak written");

            var r2 = ReportStore.Load(path);
            log.AppendLine($"reloaded: chapters={r2.Info.Chapters.Count} machines={r2.Info.Machines.Count} docs={r2.Docs.Count} osid={r2.Info.Osid}");
            Assert(r2.Info.Chapters.Count == 3, "3 chapters after reload");
            Assert(r2.Info.Chapters[2].AfterMachines, "appendix after machines");
            Assert(r2.Info.Machines[0].Sections.Count == 6 && r2.Info.Machines[0].Sections[3].Title == "Lateral Movement", "added section kept");
            Assert(r2.Info.Machines[1].Sections.Count == 4, "deleted section stays deleted");
            Assert(r2.Info.Machines[1].Extras.Count == 3 && r2.Info.Machines[1].Extras[1].Value == "svc_sql : Summer2026!", "extra details kept");

            var d2 = DocHelper.Load(r2, enumKey, null);
            var images = DocHelper.Images(d2);
            log.AppendLine($"images after reload: {images.Count}");            Assert(images.Count == 1, "image survived save/load");

            // ---------- format 1 files still open ----------
            var v1 = Path.Combine(outDir, "v1.oscpr");
            WriteV1File(v1);
            var old1 = ReportStore.Load(v1);
            Assert(old1.Info.Chapters.Count == 2 && old1.Info.Chapters[0].Sections.Count == 1, "v1 chapters rebuilt");
            Assert(old1.Info.Machines[0].Sections.Count == 5 && old1.Info.Machines[0].Sections[0].Key == "mabc_enum", "v1 machine keys kept");
            Assert(DocHelper.Text(DocHelper.Load(old1, "mabc_enum", "enum")).Contains("old enum text"), "v1 text kept");
            log.AppendLine("format 1 upgrade: OK");

            // ---------- table editing (same calls as the editor's Table menu) ----------
            {
                var box = new System.Windows.Controls.RichTextBox { Document = TableDoc() };
                var t0 = box.Document.Blocks.OfType<Table>().Single();
                box.CaretPosition = ((Paragraph)TableHelper.CellAt(t0, 1, 1)!.Blocks.FirstBlock).ContentStart;
                var at = TableHelper.At(box.CaretPosition);
                Assert(at != null && at.Value.Table == t0, "cursor found inside the table");
                var (tb, row, cell) = at!.Value;
                TableHelper.AddColumn(tb, row, cell, right: true);
                Assert(TableHelper.ColumnCount(tb) == 4 && TableHelper.Rows(tb).All(x => x.Cells.Count == 4) && tb.Columns.Count == 4, "add column");
                Assert(TableHelper.HasHeader(tb), "header kept after add column");
                var head = TableHelper.Rows(tb).First();
                TableHelper.AddRow(tb, head, head.Cells[0], below: false);
                Assert(TableHelper.Rows(tb).Count() == 4 && TableHelper.HasHeader(tb) && TableHelper.Rows(tb).ElementAt(1).Background == null,
                       "row added above the header takes the header look");
                var first = TableHelper.Rows(tb).First();
                TableHelper.DeleteRow(tb, first, first.Cells[0]);
                Assert(TableHelper.Rows(tb).Count() == 3 && TableHelper.HasHeader(tb), "delete first row keeps a header");
                var r1 = TableHelper.Rows(tb).ElementAt(1);
                TableHelper.DeleteColumn(tb, r1, r1.Cells[2]);
                Assert(TableHelper.ColumnCount(tb) == 3 && tb.Columns.Count == 3, "delete column");
                TableHelper.SetHeader(tb, false);
                Assert(!TableHelper.HasHeader(tb), "header off");
                var tmp = new Report();
                tmp.Docs["t"] = DocHelper.Serialize(box.Document);
                var again = DocHelper.Load(tmp, "t", null);
                var t2 = again.Blocks.OfType<Table>().Single();
                Assert(TableHelper.ColumnCount(t2) == 3 && TableHelper.Rows(t2).Count() == 3 && !TableHelper.HasHeader(t2), "edited table survives save/load");
                log.AppendLine("table editing: OK");
            }

            // ---------- code colours, paste cleaning, find / replace, spell check, export copy ----------
            {
                var kali = CodeHighlight.Line("└─$ nmap -p- 10.10.10.5");
                Assert(kali.Select(p => p.Kind).SequenceEqual(new[] { CodeKind.Prompt, CodeKind.Command, CodeKind.Ip }), "kali prompt + command + IP");
                Assert(CodeHighlight.Line("┌──(kali㉿kali)-[~]").Single().Kind == CodeKind.Prompt, "kali top line");
                Assert(CodeHighlight.Line("PS C:\\Users\\bob> whoami")[1] is { Kind: CodeKind.Command, Text: "whoami" }, "PowerShell prompt");
                Assert(CodeHighlight.Line("bob@web01:~$ curl http://10.0.0.1/x").Select(p => p.Kind)
                    .SequenceEqual(new[] { CodeKind.Prompt, CodeKind.Command, CodeKind.Url }), "user@host prompt + URL");
                Assert(CodeHighlight.Line("22/tcp open  ssh").Any(p => p.Kind == CodeKind.Open), "open port");
                Assert(CodeHighlight.Line("# Nmap 7.94 scan").Single().Kind == CodeKind.Comment, "comment");
                Assert(CodeHighlight.Line("31d6cfe0d16ae931b73c59d7e0c089c0").Single().Kind == CodeKind.Hash, "hash");
                Assert(string.Concat(CodeHighlight.Line("x = \"a b\" 'c'").Select(p => p.Text)) == "x = \"a b\" 'c'", "highlight keeps the text");

                Assert(DocSearch.CleanPastedText("\u001b[1;32mroot\u001b[0m   \r\nline2\t \r\n\r\n") == "root\nline2", "paste cleaning");

                var fd = DocHelper.Create();
                var para = new Paragraph();
                para.Inlines.Add(new Run("Target "));
                para.Inlines.Add(new Bold(new Run("10.10.")));
                para.Inlines.Add(new Run("10.5 is up"));
                fd.Blocks.Add(para);
                var ft = TableHelper.Create(1, 1, header: false);
                ((Paragraph)TableHelper.CellAt(ft, 0, 0)!.Blocks.FirstBlock).Inlines.Add(new Run("ip 10.10.10.5"));
                fd.Blocks.Add(ft);
                var fbox = new System.Windows.Controls.RichTextBox { Document = fd };
                Assert(DocSearch.FindAll(fd, "10.10.10.5", StringComparison.OrdinalIgnoreCase).Count == 2, "find across formatting and in tables");
                Assert(DocSearch.FindFrom(fd, para.ContentEnd, "10.10.10.5", StringComparison.Ordinal) != null, "find after a position");
                Assert(DocSearch.ReplaceAll(fd, "10.10.10.5", "192.168.1.5", StringComparison.Ordinal) == 2, "replace all");
                var replaced = DocHelper.Text(fd);
                Assert(replaced.Contains("Target 192.168.1.5 is up") && replaced.Contains("ip 192.168.1.5") && !replaced.Contains("10.10.10.5"), "replace result");

                var code = DocHelper.NewParagraph("nmap -sV", BlockStyle.Code);
                Assert(code.Language.IetfLanguageTag == "zxx", "code block is not spell-checked");
                DocHelper.ApplyStyle(code, BlockStyle.Normal);
                Assert(code.Language.IetfLanguageTag != "zxx", "normal text is spell-checked again");
                fbox.Selection.Select(para.ContentStart, para.ContentEnd);
                fbox.Selection.ApplyPropertyValue(FrameworkElement.LanguageProperty, DocHelper.NoSpellLanguage); // inline code does this
                Assert(DocHelper.AllParagraphs(fd.Blocks).First().Inlines.OfType<Run>().All(x => x.Language.IetfLanguageTag == "zxx"), "inline code is not spell-checked");

                var copies = Path.Combine(outDir, "export-copies");
                if (Directory.Exists(copies)) Directory.Delete(copies, true);
                var copy = ReportStore.SaveExportCopy(r, Path.Combine(outDir, "test.oscpr"), copies);
                Assert(copy != null && File.Exists(copy) && ReportStore.Load(copy).Info.Machines.Count == 2, "export copy written");
                log.AppendLine("code colours, paste cleaning, find/replace, spell-check marking, export copy: OK");
            }

            // ---------- links ----------
            {
                var urls = DocHelper.FindUrls("see https://example.com/a(b), and http://10.10.10.5:8080/admin. (https://x.org/y)")
                    .Select(u => "see https://example.com/a(b), and http://10.10.10.5:8080/admin. (https://x.org/y)".Substring(u.Start, u.Length)).ToList();
                Assert(urls.SequenceEqual(new[] { "https://example.com/a(b)", "http://10.10.10.5:8080/admin", "https://x.org/y" }),
                       "web addresses found without trailing punctuation: " + string.Join(" | ", urls));
                Assert(DocHelper.NormalizeUrl("example.com") == "https://example.com"
                       && DocHelper.NormalizeUrl("bob@example.com") == "mailto:bob@example.com"
                       && DocHelper.NormalizeUrl("http://10.10.10.5/x") == "http://10.10.10.5/x"
                       && DocHelper.NormalizeUrl("not a link") == null
                       && DocHelper.NormalizeUrl("javascript:alert(1)") == null, "link addresses checked");

                var ld = LinkDoc();
                var linked = ld.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines.OfType<Hyperlink>()).ToList();
                Assert(linked.Count == 2 && linked.Any(h => h.NavigateUri!.OriginalString == "https://github.com/nicocha30/ligolo-ng"),
                       $"auto-link + Ctrl+K link ({linked.Count} links)");
                Assert(!ld.Blocks.OfType<Paragraph>().Where(p => DocHelper.Classify(p) == BlockStyle.Code).SelectMany(p => p.Inlines.OfType<Hyperlink>()).Any(),
                       "no links made inside code");
                Assert(DocHelper.AutoLinkAll(ld) == 0, "auto-link does not link twice");

                // links survive save / load, and removing one keeps its text
                var back = DocHelper.Load(new Report { Docs = { ["l"] = DocHelper.Serialize(ld) } }, "l", null);
                var backLinks = DocHelper.AllParagraphs(back.Blocks).SelectMany(p => p.Inlines.OfType<Hyperlink>()).ToList();
                Assert(backLinks.Count == 2, "links kept after save / load");
                var cve = backLinks.First(h => h.NavigateUri!.OriginalString.Contains("nvd.nist.gov"));
                var para = (Paragraph)cve.Parent;
                DocHelper.Unlink(cve);
                Assert(!para.Inlines.OfType<Hyperlink>().Any(h => h.NavigateUri!.OriginalString.Contains("nvd")) &&
                       new TextRange(para.ContentStart, para.ContentEnd).Text.Contains("CVE-2021-41773"), "link removed, text kept");
                log.AppendLine("links: OK");
            }

            // ---------- templates: empty / OffSec / HTB / TCM, each rendered to its own PDF ----------
            {
                Assert(old1.Info.Style == "offsec" && old1.Info.Title == "OSCP Exam Report", "old files keep the OSCP look");
                foreach (var style in ReportStyles.All)
                {
                    var tr = Report.CreateNew(style.Id);
                    Assert(tr.Info.Style == style.Id && tr.Info.Accent == style.Accent, $"{style.Id}: style and colour set");
                    if (style.Id == "empty") Assert(tr.Info.Chapters.Count == 0 && tr.Info.Machines.Count == 0, "empty has no chapters");
                    else Assert(tr.Info.Chapters.Count >= 2, $"{style.Id}: has chapters");
                    Assert((tr.Logo != null) == (style.Id != "empty"), $"{style.Id}: default logo {(tr.Logo == null ? "missing" : "set")}");
                    tr.Info.StudentName = "Test Student";
                    if (style.Id == "htb") tr.Info.Machines.Add(Sections.NewMachine("DC01")); // flags table in the appendices
                    var tpdf = Path.Combine(outDir, $"template-{style.Id}.pdf");
                    PdfRenderer.StrictGlyphs = true;
                    PdfRenderer.Render(ModelBuilder.Build(tr), tpdf);
                    log.AppendLine($"template {style.Id}: {tr.Info.Chapters.Count} chapters, pdf {new FileInfo(tpdf).Length} bytes");
                    QuestPDF.Fluent.GenerateExtensions.GenerateImages(PdfRenderer.Create(ModelBuilder.Build(tr)),
                        i => i == 0 ? Path.Combine(outDir, $"cover-{style.Id}.png") : Path.Combine(Path.GetTempPath(), "oscp-ignore.png"),
                        new QuestPDF.Infrastructure.ImageGenerationSettings { RasterDpi = 70 });
                }
                var tcm = Report.CreateNew("tcm");
                var sev = tcm.Info.Chapters.First(c => c.Title == "Finding Severity Ratings");
                var sevDoc = DocHelper.Load(tcm, sev.Key, sev.Template);
                var sevTable = sevDoc.Blocks.OfType<Table>().SingleOrDefault();
                Assert(sevTable != null && TableHelper.Rows(sevTable).Count() == 6 && TableHelper.ColumnCount(sevTable) == 3 && TableHelper.HasHeader(sevTable),
                       "starter text table (severity ratings)");
                Assert(ReportStyles.ValidAccent("#b71c1c") == "#B71C1C" && ReportStyles.ValidAccent("red") == ReportStyles.DefaultAccent, "colour check");

                // cover logo: a wide sample logo with a transparent background, kept through save / load
                {
                    var dv = new System.Windows.Media.DrawingVisual();
                    using (var draw = dv.RenderOpen())
                    {
                        draw.DrawRoundedRectangle(new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xB7, 0x1C, 0x1C)), null,
                            new System.Windows.Rect(0, 10, 100, 100), 18, 18);
                        draw.DrawText(new System.Windows.Media.FormattedText("ACME Security", System.Globalization.CultureInfo.InvariantCulture,
                            System.Windows.FlowDirection.LeftToRight, new System.Windows.Media.Typeface("Segoe UI Semibold"), 56,
                            System.Windows.Media.Brushes.Black, 1.0), new System.Windows.Point(120, 22));
                    }
                    var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(2400, 120, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                    rtb.Render(dv);
                    tcm.Logo = DocHelper.LogoPng(DocHelper.ToPng(rtb));
                    var logoBmp = DocHelper.FromBytes(tcm.Logo);
                    Assert(logoBmp.PixelWidth < 800 && logoBmp.PixelHeight <= 101, $"logo trimmed ({logoBmp.PixelWidth}x{logoBmp.PixelHeight})");
                    log.AppendLine($"logo: {logoBmp.PixelWidth}x{logoBmp.PixelHeight} after trimming");
                    var logoFile = Path.Combine(outDir, "logo-test.oscpr");
                    ReportStore.Save(tcm, logoFile);
                    var back = ReportStore.Load(logoFile);
                    Assert(back.Logo != null && back.Logo.SequenceEqual(tcm.Logo), "logo kept after save / load");
                    ReportStore.Save(back, Path.Combine(outDir, "logo-demo.oscpr")); // to look at in the app
                    back.Logo = null;
                    ReportStore.Save(back, logoFile);
                    Assert(ReportStore.Load(logoFile).Logo == null, "logo removed after save / load");
                    log.AppendLine("cover logo: OK");
                    tcm.Logo = ReportStyles.DefaultLogo("tcm");
                }

                // the TCM preview in red, to look at
                QuestPDF.Fluent.GenerateExtensions.GenerateImages(PdfRenderer.Create(ModelBuilder.Build(tcm)),
                    i => Path.Combine(outDir, $"tcm{i + 1:00}.png"),
                    new QuestPDF.Infrastructure.ImageGenerationSettings { RasterDpi = 70 });
            }

            // ---------- PDF model ----------
            var model = ModelBuilder.Build(r2);
            int webAt = model.Chapters.FindIndex(c => c.Title.StartsWith("WEB01"));
            var ch = model.Chapters[webAt + 1];
            Assert(ch.Title == "Service Enumeration", "WEB01 starts with Service Enumeration");
            log.AppendLine("chapters: " + model.Chapters.Count);
            log.AppendLine("enum blocks: " + string.Join(", ", ch.Body.Select(b => b.GetType().Name)));
            Assert(ch.Body.OfType<PCode>().Count() == 2, "two code blocks (inline code stays inline)");
            Assert(ch.Body.OfType<PCaption>().Count() == 1, "caption detected");
            Assert(model.Chapters.Last().Title == "Wordlists" && model.Chapters[^2].Title.StartsWith("Appendix"), "appendix printed last");
            Assert(model.Chapters.Any(c => c.Title == "Lateral Movement" && c.Level == 3), "custom machine section in PDF");
            var lat = model.Chapters.First(c => c.Title == "Lateral Movement");
            var tbl = lat.Body.OfType<PTable>().SingleOrDefault();
            Assert(tbl != null && tbl.Header && tbl.Columns == 3 && tbl.Rows.Count == 3, "table kept after save/load (3x3, header)");
            log.AppendLine("table: " + tbl!.Columns + " columns, " + tbl.Rows.Count + " rows, header " + tbl.Header);

            PdfRenderer.StrictGlyphs = true; // the Kali prompt ㉿ and symbols must print, not become boxes
            var pdf = Path.Combine(outDir, "test.pdf");
            PdfRenderer.Render(model, pdf);
            log.AppendLine($"pdf: {new FileInfo(pdf).Length} bytes");
            var appendixSpans = model.Chapters.First(c => c.Title.StartsWith("Appendix")).Body.OfType<PPara>().SelectMany(p => p.Spans).ToList();
            Assert(appendixSpans.Count(s => s.Link != null) == 2, "links reach the PDF model");
            var pdfText = System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(pdf));
            Assert(pdfText.Contains("github.com/nicocha30/ligolo-ng") && pdfText.Contains("nvd.nist.gov") && pdfText.Contains("/URI"), "PDF has clickable links");
            foreach (var png in Directory.GetFiles(outDir, "page*.png")) File.Delete(png);
            QuestPDF.Fluent.GenerateExtensions.GenerateImages(PdfRenderer.Create(model),
                i => Path.Combine(outDir, $"page{i + 1:00}.png"),
                new QuestPDF.Infrastructure.ImageGenerationSettings { RasterDpi = 110 });

            log.AppendLine("OK");
            return 0;
        }
        catch (Exception ex)
        {
            log.AppendLine("FAIL: " + ex);
            return 1;
        }
        finally
        {
            File.WriteAllText(Path.Combine(outDir, "selftest.log"), log.ToString());
        }
    }

    /// <summary>Text plus a 3x3 table with a header row, built and edited the same way the editor does.</summary>
    static FlowDocument TableDoc()
    {
        var d = DocHelper.Create();
        d.Blocks.Add(DocHelper.NewParagraph("Pivoted with ligolo-ng to the internal network. Credentials found:", BlockStyle.Normal));
        var t = TableHelper.Create(3, 2, header: true);
        TableHelper.InsertColumn(t, 2);                       // now 3 columns
        string[][] text =
        {
            new[] { "User", "Password / hash", "Where found" },
            new[] { "svc_sql", "Summer2026!", "web.config" },
            new[] { "administrator", "aad3b435b51404eeaad3b435b51404ee:31d6cfe0d16ae931b73c59d7e0c089c0", "secretsdump" },
        };
        var rows = TableHelper.Rows(t).ToList();
        for (int r = 0; r < 3; r++)
            for (int c = 0; c < 3; c++)
                ((Paragraph)rows[r].Cells[c].Blocks.FirstBlock).Inlines.Add(new Run(text[r][c]));
        d.Blocks.Add(t);
        d.Blocks.Add(DocHelper.NewParagraph("", BlockStyle.Normal));
        return d;
    }

    /// <summary>A section with links: one written as an address (auto-linked), one made with Ctrl+K, one inside code.</summary>
    static FlowDocument LinkDoc()
    {
        var d = DocHelper.Create();
        d.Blocks.Add(DocHelper.NewParagraph("Tools used during the exam.", BlockStyle.Normal));
        d.Blocks.Add(DocHelper.NewParagraph("Pivoting: ligolo-ng from https://github.com/nicocha30/ligolo-ng, see its README.", BlockStyle.Normal));
        var cvePara = DocHelper.NewParagraph("Apache 2.4.49 is affected by CVE-2021-41773 (path traversal).", BlockStyle.Normal);
        d.Blocks.Add(cvePara);
        d.Blocks.Add(DocHelper.NewParagraph("curl http://10.10.10.5/cgi-bin/.%2e/.%2e/etc/passwd", BlockStyle.Code));
        DocHelper.AutoLinkAll(d);
        var cve = DocSearch.FindFrom(d, d.ContentStart, "CVE-2021-41773", StringComparison.Ordinal)!;
        DocHelper.MakeLink(cve.Start, cve.End, "https://nvd.nist.gov/vuln/detail/CVE-2021-41773");
        return d;
    }

    static FlowDocument TextDoc(string text)
    {
        var d = DocHelper.Create();
        d.Blocks.Add(DocHelper.NewParagraph(text, BlockStyle.Normal));
        return d;
    }

    static FlowDocument EnumDoc()
    {
        var doc = DocHelper.Create();
        doc.Blocks.Add(DocHelper.NewParagraph("Port scan", BlockStyle.Heading));
        doc.Blocks.Add(DocHelper.NewParagraph("A full TCP scan showed the following open ports.", BlockStyle.Normal));
        doc.Blocks.Add(DocHelper.NewParagraph("┌──(kali㉿kali)-[~/exam]", BlockStyle.Code));
        doc.Blocks.Add(DocHelper.NewParagraph("└─$ nmap -p- -sC -sV -oN full.txt 192.168.50.20", BlockStyle.Code));
        doc.Blocks.Add(DocHelper.NewParagraph("# Nmap 7.94 scan initiated", BlockStyle.Code));
        doc.Blocks.Add(DocHelper.NewParagraph("[+] Found → admin ✅ ✔ ★ ⚠ – “quoted”", BlockStyle.Code));
        doc.Blocks.Add(DocHelper.NewParagraph("PORT   STATE SERVICE VERSION", BlockStyle.Code));
        doc.Blocks.Add(DocHelper.NewParagraph("22/tcp open  ssh     OpenSSH 8.9p1", BlockStyle.Code));
        doc.Blocks.Add(DocHelper.NewParagraph("80/tcp open  http    Apache httpd 2.4.52 (\"Ubuntu\")", BlockStyle.Code));
        doc.Blocks.Add(DocHelper.NewParagraph("Web server", BlockStyle.Subheading));

        var p = new Paragraph();
        p.Inlines.Add(new Run("Severity: "));
        p.Inlines.Add(new Bold(new Run("Critical")));
        p.Inlines.Add(new Run(" – the "));
        p.Inlines.Add(new Run("/admin") { FontFamily = DocHelper.MonoFont });
        p.Inlines.Add(new Run(" page used "));
        p.Inlines.Add(new Underline(new Run("default credentials")));
        doc.Blocks.Add(p);

        // a normal paragraph whose only text is inline code must not become a code block
        var inlineOnly = DocHelper.NewParagraph("", BlockStyle.Normal);
        inlineOnly.Inlines.Add(new Run("cat /etc/passwd") { FontFamily = DocHelper.MonoFont, Background = DocHelper.CodeBackground });
        doc.Blocks.Add(inlineOnly);

        doc.Blocks.Add(DocHelper.CreateImageParagraph(DocHelper.PrepareImage(DocHelper.FromBytes(DocHelper.ToPng(TestBitmap(2800, 1400))))));
        doc.Blocks.Add(DocHelper.NewParagraph("The admin login page", BlockStyle.Caption));

        var list = new List { MarkerStyle = TextMarkerStyle.Decimal };
        list.ListItems.Add(new ListItem(DocHelper.NewParagraph("Browse to the login page", BlockStyle.Normal)));
        list.ListItems.Add(new ListItem(DocHelper.NewParagraph("Log in as admin:admin", BlockStyle.Normal)));
        doc.Blocks.Add(list);

        doc.Blocks.Add(DocHelper.NewParagraph("Long hash line:", BlockStyle.Normal));
        doc.Blocks.Add(DocHelper.NewParagraph("$krb5tgs$23$*svc_sql$CORP.LOCAL$corp.local/svc_sql*$" + new string('a', 40) + "$" + string.Concat(Enumerable.Repeat("0123456789abcdef", 12)), BlockStyle.Code));
        return doc;
    }

    static BitmapSource AnnotateTest()
    {
        var src = TestBitmap(1200, 800);
        var red = Color.FromRgb(0xE5, 0x39, 0x35);
        var anns = new List<Annotation>
        {
            new() { Kind = AnnKind.Rectangle, A = new Point(150, 150), B = new Point(500, 300), Color = red, Thickness = 6 },
            new() { Kind = AnnKind.Arrow, A = new Point(800, 600), B = new Point(520, 320), Color = red, Thickness = 6 },
            new() { Kind = AnnKind.Ellipse, A = new Point(600, 150), B = new Point(900, 300), Color = Colors.Blue, Thickness = 4 },
            new() { Kind = AnnKind.Highlight, A = new Point(150, 400), B = new Point(600, 450) },
            new() { Kind = AnnKind.Redact, A = new Point(150, 500), B = new Point(400, 540) },
            new() { Kind = AnnKind.Pixelate, A = new Point(430, 490), B = new Point(700, 560) },
            new() { Kind = AnnKind.Text, A = new Point(620, 420), Color = red, Thickness = 6, Text = "Admin password here" },
            new() { Kind = AnnKind.Step, A = new Point(120, 120), Color = red, Thickness = 6, Number = 1 },
            new() { Kind = AnnKind.Step, A = new Point(860, 640), Color = Colors.Orange, Thickness = 6, Number = 2 },
        };
        var crop = new Rect(100, 100, 1000, 600);
        var result = Annotation.Render(src, anns, crop);
        Assert(result.PixelWidth == 1000 && result.PixelHeight == 600, "crop size");

        // the box's top edge (y=150 in the original = 50 after the crop) must be red
        var px = new byte[4];
        new FormatConvertedBitmap(result, PixelFormats.Bgra32, null, 0).CopyPixels(new Int32Rect(200, 50, 1, 1), px, 4, 0);
        Assert(px[2] > 200 && px[1] < 100 && px[0] < 100, $"red box drawn (got r={px[2]} g={px[1]} b={px[0]})");
        // the redact box must be black
        new FormatConvertedBitmap(result, PixelFormats.Bgra32, null, 0).CopyPixels(new Int32Rect(150, 420, 1, 1), px, 4, 0);
        Assert(px[0] < 10 && px[1] < 10 && px[2] < 10, "redact box is black");
        return result;
    }

    /// <summary>A report file the way version 1 of the app wrote it.</summary>
    static void WriteV1File(string path)
    {
        if (File.Exists(path)) File.Delete(path);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        using (var w = new StreamWriter(zip.CreateEntry("report.json").Open()))
            w.Write("""
                {"FormatVersion":1,"StudentName":"Old","Osid":"OS-1","Email":"","ExamDate":"",
                 "Machines":[{"Id":"abc","Name":"OLD01","Ip":"10.0.0.1","Category":"Standalone","LocalFlag":"","ProofFlag":""}]}
                """);
        using (var s = zip.CreateEntry("docs/mabc_enum.xamlpackage").Open())
            s.Write(DocHelper.Serialize(TextDoc("old enum text")));
    }

    static BitmapSource TestBitmap(int w, int h)
    {
        var wb = new WriteableBitmap(w, h, 96, 96, PixelFormats.Bgr32, null);
        var px = new int[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                px[y * w + x] = (x * 255 / w) << 16 | (y * 255 / h) << 8 | 0x40;
        wb.WritePixels(new Int32Rect(0, 0, w, h), px, w * 4, 0);
        wb.Freeze();
        return wb;
    }
}
