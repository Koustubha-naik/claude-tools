# OSCP Report Writer

A native Windows 11 desktop app (WPF, .NET 10) for writing pentest exam reports (OSCP, plus HTB CPTS / TCM PNPT templates) in a Word-like
(WYSIWYG) editor and exporting it to PDF. Built for personal use only. One fixed theme (Fluent Light),
one PDF layout with a choice of six main colours. No LaTeX involved.

## What is installed / used

| Item | Where | Notes |
|---|---|---|
| .NET 10 SDK (10.0.405) | `C:\Program Files\dotnet` | Was already on the laptop. Nothing else was installed system-wide. |
| QuestPDF 2026.9.2 | NuGet package in `src/OSCPReportWriter.csproj` | Creates the PDF. Community license (free for individuals). |
| Git | `C:\Program Files\Git` | Repo root is `E:\4.OSCP\2.TOOLS` (this project is the `OSCPReportWriter/` folder), pushed to github.com/Koustubha-naik/claude-tools (public), branch `main`. `bin/`, `obj/` and `App/` are ignored. |
| LaTeX (MiKTeX / TeX Live) | **not installed** | Not needed; the app makes PDFs itself. |

## Folder layout

```
E:\4.OSCP\2.TOOLS\OSCPReportWriter\
├── CLAUDE.md                  ← this file
├── App\                       ← the finished app (what the user runs)
│   ├── OSCPReportWriter.exe   ← self-contained single-file exe (~67 MB, no .NET needed)
│   └── questpdf_fonts_lato.br ← must stay next to the exe
└── src\                       ← source code
    ├── OSCPReportWriter.csproj
    ├── App.xaml / App.xaml.cs        startup, ThemeMode="Light", --selftest switch
    ├── MainWindow.xaml / .xaml.cs    UI layout; core: report state, left nav (+ right-click menu), forms, machine extra details, keys
    ├── MainWindow.Structure.cs       add / rename / move / delete chapters, sections, machines
    ├── MainWindow.Editor.cs          section editor: paste / drop, screenshots, formatting toolbar, tables
    ├── MainWindow.Find.cs            find / replace across the report
    ├── MainWindow.Files.cs           new / open / save, template chooser, colour, cover logo, PDF export
    ├── NavItem.cs                    items in the left navigation list
    ├── Models.cs                     Report, ReportInfo, Chapter, SectionInfo, Machine, default structure, starter texts, format upgrade
    ├── ReportStore.cs                save/load .oscpr (+ .bak), recovery file for untitled reports
    ├── DocHelper.cs                  FlowDocument helpers: styles, Classify, (de)serialize, templates, clipboard images
    ├── ImageEditor.cs                screenshot editor window: box/arrow/circle/highlight/redact/text/step numbers/crop/resize
    ├── CodeHighlight.cs              colour-coding of code blocks in the PDF (prompts, commands, IPs, URLs, strings, hashes, comments)
    ├── DocSearch.cs                  find / replace inside documents, cleaning of pasted terminal text
    ├── FindReplace.cs                the floating Find and Replace window
    ├── Tables.cs                     editor tables: create, header row, add/delete rows and columns, find table at cursor
    ├── Assets\app.ico                app icon (exe + window), drawn by a script; all sizes 16–256 px
    ├── Assets\logos\*.png          default cover logos for the offsec / htb / tcm templates (from the vendors' sites,
    │                                 white text recoloured dark for a white page; TCM's is only 220×99 px)
    ├── Templates.cs                  ReportStyles: the 4 templates (empty / OffSec / HTB / TCM) with their starter texts, and the 6 colours
    ├── Dialogs.cs                    small code-built dialogs (template chooser, text prompt, insert table, info, confirm)
    ├── PdfModel.cs                   converts editor documents → plain data model (UI thread)
    ├── PdfRenderer.cs                QuestPDF layout: cover, TOC, chapters, tables, code, images, figure captions
    └── SelfTest.cs                   automated end-to-end test
```

## Commands (PowerShell)

Build (debug):
```powershell
dotnet build E:\4.OSCP\2.TOOLS\OSCPReportWriter\src -c Debug
```

Self-test (creates a sample report, saves, reloads, exports PDF + PNG previews of every page):
```powershell
$out = "$env:TEMP\oscp-selftest"
Start-Process E:\4.OSCP\2.TOOLS\OSCPReportWriter\src\bin\Debug\net10.0-windows\OSCPReportWriter.exe -ArgumentList '--selftest',"`"$out`"" -Wait -PassThru
Get-Content "$out\selftest.log"     # last line must be OK; look at page01.png… to check the layout
```

Publish the final exe into `App\` (close the app first, otherwise the exe is locked):
```powershell
dotnet publish E:\4.OSCP\2.TOOLS\OSCPReportWriter\src -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true -p:DebugType=none -o E:\4.OSCP\2.TOOLS\OSCPReportWriter\App
```

Always run the self-test after changes, and run it again on the published exe in `App\`.

## How the app works

- **Report file `.oscpr`** = zip with `report.json` (exam details, chapters, machines) and
  `docs/<key>.xamlpackage` (each chapter's / section's rich text, images included) and optional `logo.png`
  (`Report.Logo`, the cover logo: picked on Exam Details, `DocHelper.LogoPng` trims transparent edges and caps it at
  1200 px; the cover draws it top-left in a 200 × 64 pt box). New offsec / htb / tcm reports start with the vendor
  logo (`ReportStyles.DefaultLogo`); opened reports are never changed.
  Saving writes `.tmp` then replaces the file and keeps the previous version as `.bak` (timestamped backups,
  the pre-export check and the .7z submission export were removed on request, 2026-12-17).
  Autosave every 60 s once the file has a path; before that, autosave goes to
  `%LOCALAPPDATA%\OSCPReportWriter\recovery\untitled.oscpr` and the app offers to recover it at start.
- **Editable structure (format 2):** `ReportInfo.Chapters` (each: own text `Key`, `Sections`, `ShowOverview`
  = flag table, `AfterMachines` = appendix) and each `Machine.Sections`. Everything can be added, renamed,
  moved and deleted (right-click in the nav, header buttons, F2). New keys are `s<guid>` / `c<guid>`.
  `Machine.Extras` (`MachineField` Name/Value) = user-defined rows added to the machine details table in the PDF
  (empty rows skipped); edited on the machine page under "Extra details".
  Format-1 files (fixed structure) are upgraded on load with their old keys (`summary`, `recommendations`,
  `meth_*`, `m<id>_<enum|initial|privesc|post|proof>`), so old text is kept.
- **Templates:** at start (when nothing is recovered) and on New, a chooser offers Empty / OffSec – OSCP / HTB – CPTS /
  TCM – PNPT (`ReportStyles.Create`). `ReportInfo.Style`, `Title`, `Subtitle`, `Accent` drive the cover, page header and
  PDF colour; defaults are the OSCP ones so older files look the same. The OSID label, "Student/OSID" cover labels and
  the OSCP-OS-XXXXX file names are used only for the `offsec` style. Colour = one of 6 swatches on Exam Details
  (`ReportStyles.Colours`); table header shading is a pale tint of it. `Chapter.NewPage` (checkbox "Start on a new
  page") lets short chapters follow on; the HTB/TCM templates use it for their front matter.
- **Starter texts** come from `SectionInfo.Template` (`Sections.DefaultText`) while a section was never edited.
  Template keys not in `Sections.DefaultText` fall through to `ReportStyles.Text`. A line starting with `|` in a starter
  text makes a table row (first row = header).
  Machine sections start with OffSec-style subheadings and an empty line under each (no TODO lines; removed on request 2026-12-17).
- **UI look:** flat buttons with Segoe Fluent Icons (styles `FlatButton`, `FlatToggle`, `PrimaryButton`, `NavRow` in
  `MainWindow.xaml`); only Export PDF is a filled button. Chapter options (flags table / new page / appendix) are in the
  gear popup of the section header. Labels live in tooltips.
- **Editors:** one RichTextBox per opened section is kept alive (own undo history); only changed ones are
  serialized (`CommitEditors`). Call `Edited()` after changing a document from code.
- **Editor styles** are detected on export (`DocHelper.Classify`): Heading = 22 px, Subheading = 17 px,
  Caption = 12 px italic, Code = the *paragraph's own* font is monospace (inline code inside a normal paragraph
  stays inline). Consecutive code paragraphs are merged into one code box in the PDF.
- **Images:** pasted (Ctrl+V), inserted, or dragged in; wider than 1920 px are scaled down. The image's
  editor width maps to the PDF: 760 px (`DocHelper.MaxImageWidth`) = full text width.
  Double-click / Ctrl+E opens the screenshot editor; it flattens the marks into the image (no re-editing of
  old marks later) and can set the size (40/60/80/100 %).
- **Tables:** FlowDocument `Table` blocks, made with the toolbar "Table ▾" menu (`TableHelper`). The first row is a
  header when it has a background; the PDF (`PTable`) prints it bold and repeats it on each page. Images inside
  cells shrink to the cell width.
- **Paste:** text is pasted as plain text (takes the style at the cursor) after `DocSearch.CleanPastedText` removes
  terminal colour codes, control characters and trailing spaces; if the clipboard has no text,
  an image is inserted as its own paragraph. Content copied inside the editor keeps its formatting.
- **PDF:** A4, cover page, clickable table of contents (levels 1–2), each level-1 chapter on a new page,
  flag overview table in the chapter with `ShowOverview`, details table under each machine.
  Order: chapters, Active Directory Set, Standalone Machines, then "after machines" chapters.
  Headings written inside a section are always smaller than that section's title.
  A caption right under an image is printed as "Figure N: …" and kept on the same page as the image.
  Headings, section titles and a line ending in ":" before a code block / image / table are kept with what follows
  (`EnsureSpace`). Code blocks are colour-coded (`CodeHighlight`); the editor shows them uncoloured.
- **Links:** WPF `Hyperlink` inlines (blue, underlined, language zxx). http(s) addresses become links by themselves
  (`DocHelper.AutoLink`: when a section opens, on paste, after Space / Enter / Tab; not in code). Ctrl+K / toolbar link
  button adds, changes or removes (empty address) a link; Ctrl+click opens it. In the PDF links and plain addresses
  (also in code blocks) are clickable (`TextDescriptor.Hyperlink`), colour `DocHelper.LinkColor`.
- **Find / Replace** (Ctrl+F, Ctrl+H, F3, top-bar button): searches every section in list order and wraps around;
  Replace all also changes machine names, IPs and extra details, after a confirm showing the counts.
- **Spell check** skips code: code blocks and inline code get the language `zxx` (`DocHelper.NoSpellLanguage`);
  `MarkCodeNoSpell` marks older documents when a section is opened.
- **Export copies:** every PDF export also saves a copy of the report in
  `%LOCALAPPDATA%\OSCPReportWriter\export-copies\` (newest 15 kept), as a safety net since autosave overwrites the file.

## Shortcuts

Ctrl+S save · Ctrl+Shift+S save as · Ctrl+O open · Ctrl+N new · Ctrl+P export PDF ·
Ctrl+1 heading · Ctrl+2 subheading · Ctrl+0 normal text · Ctrl+Shift+C code block · Ctrl+` inline code ·
Ctrl+3 caption · Ctrl+K link · Ctrl+E edit screenshot · Ctrl+F find · Ctrl+H replace · F3 find next · F2 rename (in the nav) ·
Ctrl+B/I/U · Ctrl+V pastes screenshots.
Screenshot editor: V select · R box · A arrow · E circle · H highlight · B redact · T text · N step number ·
C crop · Ctrl+T trim plain borders · Shift = straight arrow / square · Ctrl+scroll, Ctrl+± zoom, Ctrl+0 fit, Ctrl+1 100% ·
Del delete mark · double-click a text label to change it · Ctrl+Z/Y · Ctrl+S or Enter save · Esc cancel.

## Gotchas learned while building

- Shared flat styles (`Flat*`, `PrimaryButton`, `Icon`, `Divider`, brushes) live in `App.xaml`. In `--selftest` mode a
  window using them cannot be laid out (NRE in `DeferredAppResourceReference`), so the self-test only builds the editor.
- WPF projects do not get `System.IO` as an implicit using; it is added as a global `<Using>` in the csproj.
- QuestPDF 2026.9+ does **not** use Windows system fonts by default and throws on missing fonts.
  `PdfRenderer.RegisterFonts()` registers Segoe UI and Consolas from `C:\Windows\Fonts`, and sets
  `ThrowOnMissingFontFamilies = false` so it falls back to Lato instead of failing.
- `FontManager` lives in `QuestPDF.Drawing`.
- `ThemeMode` (Fluent) is flagged experimental: warning `WPF0001` is suppressed in the csproj.
- All source files use CRLF line endings (checked 2026-12-17); string replacements that assume LF silently do nothing.
  Prefer the Edit tool.
- The `--selftest` mode runs with no window and writes `selftest.log`; exit code 0 = pass. WPF's generated `Main`
  ignores `Shutdown(code)`, so `App` sets `Environment.ExitCode` (before 2026-12-17 a failed self-test still exited 0).
- QuestPDF 2026.9+ **throws on any character no font has** (e.g. the Kali prompt `㉿`). `RegisterFonts` adds fallback
  fonts (Segoe UI Symbol, Malgun Gothic, Microsoft YaHei, Segoe UI Emoji, Nirmala UI) and `ThrowOnMissingTextGlyphs` is
  off in the app (missing characters print as boxes); the self-test sets `PdfRenderer.StrictGlyphs` to prove coverage.

## Not done yet / ideas

- Releases: the exe is shared as a zip (exe + questpdf_fonts_lato.br) on GitHub Releases (v1.0 = 2026-12-17), made via the GitHub API with the token Git saved (no `gh` CLI installed).
- Submission: OffSec wants OSCP-OS-XXXXX-Exam-Report.pdf inside a password-free .7z of the same name; pack it by hand with 7-Zip.
- Starter texts in Summary/Methodology are placeholders — the user should rewrite them.
- Clipboard screenshot paste was only tested in code (self-test), not by hand.
  The screenshot editor was tested by driving the real UI (double-click → draw → save).
- Marks in the screenshot editor are flattened on save; they cannot be moved again later.
- Header rows are bold only in the PDF, not in the editor. Merged cells are not supported.
- Possible next: image re-edit with original kept, duplicate section / machine.
