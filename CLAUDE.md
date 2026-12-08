# SuperSearch — project guide for Claude

SuperSearch is a portable, open-source Windows tool that searches a directory tree for keywords inside
files: text, Office documents, PDFs, emails, **and the text inside pictures** (OCR). It is a C# rewrite and
merge of two prototype Python scripts. Users download a zip from GitHub Releases, unzip, and run
`SuperSearch.exe`. No Python, no .NET install, no admin rights.

Repo: `github.com/Nat-As/SuperSearch` · License: **MIT** (see `LICENSE`).

## Priorities (in this order; resolve every trade-off with them)

1. **Thorough and fast.** Find every keyword that is findable, as fast as possible. Full multi-core use is
   mandatory. GPU is *not* required.
2. **Ease of use.** A person who has never seen the tool must get a correct search running in under a minute
   with defaults. Settings exist, but sensible defaults come first.
3. Everything else (polish, extra formats, extra engines).

Never trade away thoroughness silently. If a file cannot be fully searched (encrypted, corrupt, OCR failed,
unsupported), it must be **reported** in the skipped/problems output, never dropped quietly.

## Hard rules

### R1. Read-only, always
SuperSearch never modifies, creates, deletes, renames, locks, or changes attributes/timestamps on anything
inside a searched tree. No exceptions, no "temporary" files in searched folders.

- All access to scanned files goes through **one** helper (`ReadOnlyFile.Open`) that uses
  `FileMode.Open`, `FileAccess.Read`, `FileShare.ReadWrite | FileShare.Delete` (so locked/in-use files can be
  read and we never block other programs). No other code may open a scanned path.
- Enforce mechanically: `Microsoft.CodeAnalysis.BannedApiAnalyzers` bans `File.Write*`, `File.Delete`,
  `File.Move`, `File.Copy`, `FileMode.Create/Append/Truncate/OpenOrCreate`, `FileAccess.Write/ReadWrite`,
  `Directory.Delete/Move`, etc. Only the `Output` namespace (writes to the user's output folder and the app's
  own settings/temp folders) may suppress the ban, via a narrow, reviewed `[SuppressMessage]`.
- Archives/containers (docx, pptx, xlsx, eml, msg, pdf) are read **in memory or by streaming**, never
  extracted to disk. External tools (Tesseract) receive image bytes through stdin/pipes or the app's private
  temp folder, never a path inside the searched tree.
- The output folder and the app's own folders are **excluded from the search** automatically.
- Do not follow symlinks/junctions/reparse points (prevents loops and escaping the chosen root).
- A test (`ReadOnlyInvariantTests`) snapshots size + last-write time + attributes + SHA-256 of a fixture tree
  before and after a full scan (all file types, OCR on) and fails on any difference.
- Known limit, to document honestly: Windows may update *last-access* time on read depending on OS settings;
  we cannot prevent that and never claim to.

### R2. Blacklist is enforced at one choke point
Directory blacklisting lives in `PathFilter` and is consulted by the enumerator **before descending** (prune,
don't filter afterwards). No other code makes its own exclusion decisions. See "Blacklist" below.

### R3. Privacy and publishing hygiene
- Public repo. Never commit real documents, scan results, `summary.txt`/`output.csv`/progress files, internal
  hostnames, internal paths (the prototype scripts contain organisation-specific paths and names:
  never copy those into this repo), real project/program terms, emails, or secrets.
- Commit only with the repo-local git identity the user configured (`Nat-As`), never a work email. Check
  `git config user.email` before committing; if it is not the one the user set up for this repo, stop and ask.
- Do not publish, push, tag, create releases, or change GitHub settings without the user asking in that turn.
- Never run any work outside this directory (`c:\temp\SuperSearch`) unless the user says so. The prototypes
  in `..\OCR_Search` and `..\FileContentSearch` are read-only references, not part of this repo.

### R4. README is for users only
`README.md` contains **download, install, and usage instructions with screenshots**, and nothing about how
the tool works internally. Design/internals belong here in `CLAUDE.md` and in `docs/`. Keep it short and
task-oriented. Screenshots live in `docs/screenshots/` and must not show real company data or paths. Layout (user decision): logo + title, then the build/downloads/latest-version badges (shields.io, `style=flat`), then **Download** (direct link to the latest zip), then the rest.

### R5. Licensing
MIT (decided by the user; this supersedes an earlier GPL-3.0 plan). Only add dependencies that can be
redistributed inside an MIT-licensed project: MIT, BSD, Apache-2.0, MPL-2.0, ISC, and LGPL only if
dynamically linked and unmodified. Do **not** add GPL/AGPL-licensed or proprietary/commercial-only
dependencies (MuPDF, extract-msg, etc.). Keep `THIRD-PARTY-NOTICES.md` current, and ship it in
the release zip. Bundled binaries (Tesseract, PDFium, trained data) are fetched in CI from pinned URLs and
verified by SHA-256; never commit binaries.

### R6. Standalone: no install, no admin, no prerequisites (user requirement)
SuperSearch must run by unzipping and double-clicking, as a standard user, on a clean Windows 10/11 x64 PC.
- Self-contained single-file exes (no .NET or VC++ install); both exes use `src/app.manifest` with
  `asInvoker`. Never `requireAdministrator`/`highestAvailable`, never an installer, never registry writes,
  services, scheduled tasks, shell extensions or file associations.
- Settings: portable `SuperSearch.settings\` next to the exe when writable, else `%APPDATA%\SuperSearch`.
  Nothing may write next to the exe except that folder.
- No bundled tools. Optional external tools the user installed themselves (Tesseract) may be detected and used,
  but SuperSearch must work fully without them and never install or download anything.
- Enforced by `StandaloneTests` (manifest, shared manifest, self-contained publish flags, settings fallback).

### R7. Version numbers (user requirement)
Bump `<Version>` in `Directory.Build.props` in the same commit as **any** change to the software (code,
XAML, manifest, build/publish settings, bundled dependencies): patch for fixes and small changes, minor for
new features (pre-1.0). Docs-only, test-only or CI-only changes do not need a bump. Each bump gets a matching
`docs/release-notes/vX.Y.Z.md` (create or extend it). The version shows in the window title and CLI output.
One-time exception (decided by the user): the unreleased 0.0.2 was renumbered back to 0.0.1 for the first public release, and history was squashed. From v0.0.1 on, R7 applies without exceptions.

## Technology decisions

| Concern | Decision |
|---|---|
| Runtime | **.NET 10 (LTS)**, `net10.0-windows10.0.19041.0` (Windows APIs for OCR/PDF rendering; `SupportedOSPlatformVersion` 10.0.17763 = Windows 10 1809+), `win-x64`, self-contained. SDK pinned loosely by `global.json` (10.0.x). |
| GUI | **WPF** with the built-in Fluent theme (`ThemeMode.System`, follows light/dark; `WPF0001` suppressed in `App.xaml.cs`). Plain code-behind + small view models (`ViewModels.cs`); no MVVM library. The window polls `ScanSession` every 250 ms; the engine raises no UI events. |
| Packaging | `build/publish.ps1 -Version x.y.z` (used by CI and locally): single-file, self-contained, compressed, **ReadyToRun kept** (≈ +12 MB, but ≈150 ms faster start and ≈0.8 s faster on a 20k-file run). Zip = `SuperSearch.exe` (GUI) + `SuperSearch.Cli.exe` + `SuperSearch.settings\` (enables portable settings) + `LICENSE.txt` + `THIRD-PARTY-NOTICES.md`. Release asset name is **stable** (`SuperSearch-win-x64.zip`, no version) so README can link `releases/latest/download/SuperSearch-win-x64.zip`; never rename it. Zip ≈ 136 MB since v0.1.0 (the 24 MB Windows API projection is in both exes; a trimmed projection is a possible saving). No trimming (WPF). No OCR binaries: OCR is built into Windows. |
| Local tooling | .NET SDK only (`winget install Microsoft.DotNet.SDK.10`). **Visual Studio is not required.** VS Code or any editor works. |
| CLI | Separate console exe `SuperSearch.Cli.exe` (a WinExe cannot block a console properly). Accepts relative paths; `--profile` loads the GUI's settings JSON. |
| Tests | xUnit; `tests/SuperSearch.Core.Tests/Fixtures.cs` builds docx/xlsx/pptx/odt/pdf/png fixtures at test time. |
| Repo quirk: SHA-256 | The GitHub repo uses **SHA-256 object ids**. Consequences: `actions/checkout` cannot fetch it (workflows check out with plain `git init --object-format=sha256` + fetch); SourceLink is disabled in `Directory.Build.props` (it rejects 64-char ids); local clones need Git ≥ 2.42. |

### Engine / format handling (project `SuperSearch.Core`, no UI dependencies)

Design the engine as a library so the GUI and CLI are thin. Per-file pipeline:
**classify → cheap text extraction → (if no hit and OCR enabled) OCR of images/scanned pages.**

- **Classify** by extension, then confirm by header bytes (the Python OCR script's `DETECT_BY_SIGNATURE`):
  catches mis-named images/PDFs/OOXML.
- **Text / source files**: stream-decode (UTF-8 BOM, UTF-16 BOM, else detect, else cp1252).
- **OOXML (docx/xlsx/pptx and macro/template variants)**: `System.IO.Compression.ZipArchive` + `XmlReader`
  streaming (no DOM, no Open XML SDK object model; fastest and trivially read-only). Search body, headers/
  footers, notes, comments, text boxes, charts, SmartArt/diagrams, sheet cell values *and* formulas.
  Embedded media (`word/media`, `ppt/media`, `xl/media`) go to OCR. (The prototype only OCR'd pptx media;
  doing all three is part of "thorough".)
- **PDF**: text layer via **PdfPig** (Apache-2.0) for every page first; then pages with no letters (scans,
  text drawn as shapes) or with pictures are rendered at 300 DPI by **Windows.Data.Pdf** (built into Windows)
  and read with OCR. Never use MuPDF (AGPL).
- **Legacy Office**: `.xls` via ExcelDataReader (MIT); `.xlsb` own minimal reader; `.doc`/`.ppt` via OpenMcdf
  (MPL-2.0) text-stream extraction, with optional LibreOffice conversion (on a temp *copy* in our private temp
  folder) when installed. Anything unsupported is reported, not skipped silently.
- **Email** (`Extraction/EmailExtractor.cs` + **own readers in `Mail/`** since v0.4.0; decision record): `.msg`/`.oft`
  via `OutlookMessage` (MS-OXMSG on OpenMcdf, read-only; OpenMcdf write APIs banned), `.eml` via `MimeMessage`.
  Order: subject, body (plain; else HTML via `HtmlText`; else compressed RTF via `CompressedRtf` + `RtfText`),
  then attachments. Each attachment goes through `ContentSearcher` (same dispatch as files on disk), in memory,
  depth ≤ 4; embedded messages are located as "Attached email '<subject>' > ...", files as
  "Attachment '<name>' > ..." (`SearchContext.WithPrefix`). Sender/recipient names and addresses are deliberately
  **not** searched (user's original design). `.pst`/`.ost` (signature `!BDN`) reported as not supported (issue #1).
  Not covered: S/MIME-encrypted content, TNEF internals, uuencode.
- **Outlook stores blacklisted by default** (user decision, settings version 2): `%LOCALAPPDATA%\Microsoft\Outlook`
  and `%LOCALAPPDATA%\Microsoft\Olk`. `%LOCALAPPDATA%` expands to the current user. `AppSettings.Upgrade()` adds
  them (on) to version-1 settings once; a user who removes them keeps them removed.
- **Images and OCR** (decision record: `docs/decisions.md`): decode with **Windows.Graphics.Imaging** (WIC: png,
  jpeg, gif, bmp, tiff incl. multi-page up to 100 frames, ico, jxr, webp/heif where the codec is installed),
  convert to gray compositing over white (transparent PNGs!), recognise with **Windows.Media.Ocr** (built in,
  no binaries). `Ocr/OcrService.cs`: engine pool + concurrency gate, per-picture timeout, < 24 px skipped as
  icons, > 10,000 px scaled down. Thorough mode (default on) runs extra passes only when the first pass found
  nothing: rotations 270/90/180 when < 3 real words were read, contrast stretch, 2x enlargement (≤ 2,500 px).
  Office pictures (`*/media/*`, ODF `Pictures/`) are read after the text parts, in slide order, located as
  "Slide N picture (OCR)" or "Picture <name> (OCR)". EMF/WMF are reported, not read. OCR engines are created on
  MTA threads only. **Tesseract** (v0.3.0) is an optional second engine (`Ocr/TesseractEngine.cs`): used
  automatically when the user has installed it, on pictures where Windows OCR found nothing; never bundled (GPL
  libjbig in the Windows build). PGM via stdin (UTF-8 **without BOM**), psm 3, `OMP_THREAD_LIMIT=1`,
  below-normal priority, killed on timeout or stop. Hits are labelled "(Tesseract OCR)". Engines live behind
  `OcrService` (`WindowsOcrEngine`, `TesseractEngine`); `OcrSettings.UseWindowsOcr=false` = Tesseract only.
- **WPF exit hang workaround**: after `Windows.Data.Pdf` was used, the WPF process could deadlock while
  system DLLs unloaded. `App.OnExit` calls `TerminateProcess`. Everything must therefore be on disk before the
  window closes: settings are saved in `OnClosing`, `results.csv` is flushed row by row, and the skipped list
  and summary are written when the search stops. Don't remove this without re-running the 12-run exit test
  (see the decision record).
- **Matching**: single `TermSet` compiled once; each term has `Label`, `WholeWord`, `CaseSensitive`.
  Text is matched both raw and punctuation/whitespace-normalised (OCR output has stray punctuation and line
  breaks; the prototype's `normalize()`), so "Lorem\nIpsum" matches "Lorem Ipsum". Use span-based search
  (or Aho-Corasick for large term lists). Default: first hit per file ends that file; option for all hits.

### Concurrency model

- Producer: parallel directory enumeration (bounded) → `System.Threading.Channels` → consumers.
- Two worker classes so cheap work never waits behind OCR: **extraction workers** (text/Office/PDF text,
  I/O-bound, ~2×cores) and **OCR workers** (CPU-bound, = logical cores − 1, user adjustable).
- **Fast-first ordering**: text-layer pass completes quickly and reports hits early; OCR work is queued behind
  it. The user sees results within seconds on big trees.
- Hard per-file/per-image timeouts and size caps; one bad file can never hang or crash a scan (isolate
  failures per file, record them, continue). Cancel is prompt and always saves resume state.
- Network shares/UNC: detect, and raise I/O parallelism automatically (user override in settings).
- Long paths: enable `longPathAware` in the app manifest and use extended-length paths where needed.

### Progress and live status (same model as the Python script)

Units of work, as in `ocr_search.py`:
- The root's own files = 1 unit; each depth-1 directory's own files = 1 unit; each depth-2 directory = 1 unit
  covering its whole subtree (recursive).
- **Progress = completed units / total units**, shown as a progress bar, `done/total directories (xx.x%)`,
  and a tree of units with `[pending] / [scanning] / [complete]` (parent status is derived from children).
- Additionally show: current directory (live), files scanned, files skipped, directories traversed, hits,
  unreadable directories, OCR failures, elapsed time, files/second and a rough ETA. Updates are throttled
  (~4–10 Hz) and marshalled to the UI thread; the UI never blocks on the engine.
- Known weakness to improve (unit counts, not bytes): a single huge depth-2 subtree makes the bar jump.
  Mitigation: weight units by file count/bytes from a quick enumeration pass when cheap, and always show the
  live "current directory" so the user sees activity.
- Resume: state is keyed by a fingerprint of (root, terms, blacklist, relevant options). Re-running an
  unfinished search with the same fingerprint resumes at unit granularity; Stop/Ctrl+C/window-close saves
  state atomically (write temp + replace). Offer "Resume" vs "Start over".

### Outputs (written only to the user's output folder)

- `results.csv`: one row per hit file (or per hit, if all-hits is on): path, file name, label, matched term,
  location (page / slide / sheet+cell / line / email part / attachment name), file type, timestamp.
  UTF-8 with BOM (so Excel opens it correctly); neutralise cells beginning with `= + - @` (CSV injection).
- `skipped.csv`: every file not (fully) searched and why.
- `summary.txt`: the final tree + tallies + skip reasons, like the prototype.
- `resume.json`: machine-readable state.
- Default output folder: `Documents\SuperSearch\<timestamp>\`, user-changeable.

### Settings and profiles

- One versioned JSON schema (`profile.json`): roots, terms (label/whole-word/case), blacklist, file-type
  toggles, OCR options (language, DPI, thorough, workers, timeouts, size caps), output folder.
- Portable by default: if a writable `SuperSearch.settings\` exists next to the exe (or the file
  `portable.txt` does), use it; otherwise `%APPDATA%\SuperSearch`.
- Replaces the prototypes' header constants (`ROOT_DIR`, `KEYWORDS`, `CONFIG`, ...). Example profile for
  testing and docs: generic lorem-ipsum terms such as `Lorem ipsum`, `dolor`, `consectetur` (the tool searches for anything, in any directory; never hard-code). Do not use real project/program terms in the repo (README, screenshots, tests, demo data).

### GUI (ease of use)

Single main window, three obvious steps: **1 Where** (folders; drag-and-drop, Browse), **2 What** (terms box,
one per line or comma-separated; per-term options hidden under "Advanced"), **3 Search** (big Start button).
Tabs/panes for Blacklist, File types, OCR/Performance, Output. Live pane: progress bar, tree, current directory,
tallies; results table updates live (double-click opens the file; context menu "Open folder"/"Copy path"). Stop,
Pause/Resume. First run shows sensible defaults and a one-line explanation of each setting. Keyboard accessible,
DPI-aware, dark/light follow system. Errors are human sentences with a next step, not stack traces (full
detail goes to a log file in the app folder).

## Blacklist (the first feature)

Goal: let users say "never traverse `C:\Windows\System32`" (and similar) without editing code, with exact,
predictable semantics.

**Rule types** (each entry is one of):
1. **Folder** (absolute path): excludes that directory and everything under it.
2. **Folder name** (no separators, e.g. `node_modules`, `.git`): excludes any directory with that name,
   anywhere.
3. **Glob pattern** (`**\Temp\*`, `*\$RECYCLE.BIN`, `D:\Backups\202?-*`): `*` within a segment, `**` across
   segments, `?` single char.

**Semantics**
- Case-insensitive (Windows), compared on **whole path components** — `C:\Windows` must not exclude
  `C:\Windows2`; `C:\Win` must not exclude `C:\Windows`.
- Normalise before comparing: expand `%ENV%` vars, `/` → `\`, strip trailing `\`, strip `\\?\` prefixes,
  resolve `.`/`..`, expand 8.3 short names (`PROGRA~1`), treat mapped-drive/UNC forms consistently. Do not
  resolve symlinks (we don't follow them anyway).
- Applied in `PathFilter.IsBlocked(path, out reason)` — the **only** decision point — called by the enumerator
  before descending, and for the depth-1/depth-2 unit discovery so blacklisted dirs never become units.
- If a search root itself is blacklisted: refuse to start with a clear message that names the matching rule.
  If a root is *inside* a blacklisted folder: same.
- The blacklist is part of the resume fingerprint (changing it starts a new run or prompts).
- Visible in output: blocked directories appear in the tree/summary as `[excluded]` with the rule that matched
  (counted in a tally, listed up to a cap) — never silently vanishing.
- **Defaults** (editable, resettable, individually switchable): `%SystemRoot%` (C:\Windows),
  `%ProgramFiles%`, `%ProgramFiles(x86)%`, `%ProgramData%`, `*\$RECYCLE.BIN`, `*\System Volume Information`,
  `%WinDir%\WinSxS` (covered by the first), `node_modules`, `.git`. Confirm the final default list with the
  user; the user can clear it entirely (an empty blacklist must work).
- **UI**: list with Add folder (browse), Add name/pattern, Remove, Import/Export (`.txt`, one rule per line,
  `#` comments), Reset to defaults, and a **"Test a path"** box that shows whether a path is excluded and which
  rule matched. Warn (don't block) if the user blacklists a drive root.
- Also expose in CLI: `--exclude <rule>` (repeatable) and the profile field `blacklist`.
- Tests: component-boundary cases, case-insensitivity, env vars, short names, UNC, trailing slashes, globs,
  root-blacklisted refusal, pruning (assert blocked subtree is never enumerated: use a counting file-system
  abstraction), resume fingerprint changes, empty-blacklist run.

## Repository layout

```
SuperSearch/
  CLAUDE.md  README.md  LICENSE  THIRD-PARTY-NOTICES.md  .gitignore  global.json
  Directory.Build.props        (version, nullable, warnings-as-errors, banned-API analyzer when EnforceReadOnly=true)
  BannedSymbols.txt            (R1 write APIs; suppress only in SuperSearch.Core.Output or ReadOnlyFile)
  SuperSearch.slnx
  src/
    app.manifest               (asInvoker, longPathAware, PerMonitorV2 DPI) shared by both exes
    SuperSearch.Core/          IO/ (ReadOnlyFile)  Filtering/ (blacklist)  Matching/  Extraction/  Scanning/  Output/
    SuperSearch.App/           WPF window -> SuperSearch.exe
    SuperSearch.Cli/           console -> SuperSearch.Cli.exe
  tests/SuperSearch.Core.Tests/
  build/publish.ps1            release zip + SHA256SUMS.txt into artifacts/
  tools/make-demo.cs           synthetic demo/benchmark tree (dotnet run tools/make-demo.cs -- demo 20000)
  tools/make-icon.cs           src/icon.png (source art, 1024 px) -> src/SuperSearch.App/Assets/SuperSearch.ico (16-256 px;
                               DIB below 256, PNG at 256), Assets/logo.png (window header) and docs/logo.png (README)
  docs/screenshots/            README images (generated, see below)
  docs/release-notes/vX.Y.Z.md read by release.yml; must exist before tagging
  .github/workflows/           ci.yml, release.yml
```

Planned additions: `src/SuperSearch.Core/Ocr/`, `tests/SuperSearch.Benchmarks/`, `tools/fetch-tools.ps1`
(pinned, hash-verified Tesseract download), `.github/ISSUE_TEMPLATE/`.

## Quality gates

- **Parity oracle**: before the engine is considered done, run the Python prototypes
  (`..\OCR_Search\ocr_search.py`, `..\FileContentSearch\FileContentSearchv2.py`) and SuperSearch over the same
  synthetic corpus and diff the hit sets. SuperSearch must find a superset (anything it misses is a bug;
  anything extra must be explainable, e.g. OCR on docx media).
- **Benchmarks** on a generated corpus (mixed text/Office/PDF/scanned PDF/images, many small files plus a few
  huge ones): record files/sec and MB/sec, CPU utilisation (should be near 100% on all cores during OCR), and
  peak memory. Regressions are bugs.
- Warnings are errors; nullable on. `dotnet test` must pass; read-only invariant test must pass.
- OCR tests (`OcrTests`) pass vacuously on a PC without a Windows OCR language unless `SUPERSEARCH_REQUIRE_OCR=1`;
  run them with it set locally (`$env:SUPERSEARCH_REQUIRE_OCR=1`). CI sets it once it has made sure OCR exists.
- Same for `TesseractTests` with `SUPERSEARCH_REQUIRE_TESSERACT=1` (CI installs Tesseract with choco, tests only).
- Never "fix" a failing test by weakening it; investigate.

## Build, test, run

In a shell opened before the SDK was installed, refresh PATH first:
`$env:Path = [Environment]::GetEnvironmentVariable('Path','Machine') + ';' + [Environment]::GetEnvironmentVariable('Path','User')`

```powershell
dotnet build SuperSearch.slnx
dotnet test SuperSearch.slnx
dotnet run --project src/SuperSearch.App
dotnet run --project src/SuperSearch.Cli -- --folder demo --term dolor --term "lorem ipsum" --out demo-output
dotnet run tools/make-demo.cs -- demo 20000          # synthetic corpus (git-ignored), contains no real data
./build/publish.ps1 -Version 0.0.1                   # artifacts/SuperSearch-0.0.1-win-x64.zip + SHA256SUMS.txt
```

Regenerate README screenshots (light theme forced, synthetic data only, never real paths/data):
```powershell
artifacts\SuperSearch-<v>-win-x64\SuperSearch.exe --screenshots docs\screenshots --folder C:\temp\SuperSearch\demo --out C:\temp\SuperSearch\demo-output
```

Baseline (v0.0.1, 20 logical cores, SSD): 20,010 files / 253 MB in ≈4.4 s (≈4,500 files/s).

## Release process (GitHub Actions on `windows-latest`)

1. Make sure `<Version>` in `Directory.Build.props` was bumped (R7), add/finish `docs/release-notes/vX.Y.Z.md`, regenerate screenshots if
   the UI changed, run `dotnet test` and `build/publish.ps1` locally.
2. Commit and push `main` (only when the user asks), wait for CI to pass.
3. Tag `vX.Y.Z` and push the tag (only when the user asks). `release.yml` tests, builds the zip with
   `build/publish.ps1`, and runs `gh release create` with the zip + `SHA256SUMS.txt` (permissions: `contents: write`
   only; uses the built-in token, no secrets). Not marked pre-release, so README's `releases/latest` links and the shields.io badges (build, downloads, latest version) work.

- Pin third-party actions by commit SHA (currently only `actions/setup-dotnet` v6.1.0).
- Releases are unsigned until code signing is arranged; README's install section tells users how to handle the
  Windows SmartScreen prompt and how to verify the SHA-256.

## Plan / milestones

Do these in order. Each milestone ends green (build + tests) and is committed only when the user asks.

### Releases

- v0.0.1 (2026-12-08): first public release.
- v0.0.2 (2026-12-08): app icon in both exes, window and header; stable asset name; README badges and Download section at the top.
- v0.4.1 (2026-12-08): own .msg/.eml reader replaces MsgReader (and its Windows App SDK chain); compressed-RTF bodies, embedded messages, OLE packages, code pages; "\r\r\n" line breaks in .eml. 159 tests. User to test with real emails.
- v0.4.0: tagged but **not released** (2 tests failed in CI because the test file had CRLF endings; fixing them exposed the "\r\r\n" parser bug). Lesson: CI checks out with CRLF; test fixtures must not depend on their own source line endings.
- v0.3.0 (2026-12-08, released): optional Tesseract engine (auto-detected; README "Optional dependency"); CI installs Tesseract via choco for tests (`SUPERSEARCH_REQUIRE_TESSERACT=1`). 145 tests.
- v0.2.0 (2026-12-08, released): email search (.msg/.eml + attachments incl. OCR), Outlook stores blacklisted by default, settings v2 upgrade, `ContentSearcher` refactor. 138 tests.
- v0.1.0 (2026-12-08, pushed, never released separately; shipped in v0.2.0): OCR of pictures, scanned/picture PDF pages and Office pictures (Windows OCR); More options expander; results.csv flushed per row; exit-hang workaround; CI installs Windows OCR and requires OCR tests (`SUPERSEARCH_REQUIRE_OCR=1`).

### Status at v0.0.1 (2026-12-08, first public release)

v0.0.1 is a usable "walking skeleton" through every layer, so the release pipeline is proven early:
- **Done:** M0 (scaffold, analyzers, CI). M1 (blacklist: all three rule types, defaults, pruning before descent,
  root refusal, `[excluded]` reporting, CLI `--exclude`, GUI editor with Test-a-path/import/export). M2 except
  legacy `.xls` (text with encoding detection and line numbers; OOXML streaming incl. headers/footers/notes/
  comments/charts/SmartArt/tracked deletions/formulas/shared strings mapped to cells/embedded documents;
  OpenDocument; CSVs; read-only invariant test). PDF *text layer* part of M3 (PdfPig; pages without text and
  pictures reported as partly searched). Basic M4 (single enumerator + N workers over a bounded channel, unit
  progress with partial credit, ETA, cancellation, summary every 5 s). M6 basics (window, live tree, results,
  not-searched list, blacklist editor, portable settings). M7 basics (publish script, release workflow,
  README with screenshots).
- **Since v0.1.0:** M3 OCR done (Windows OCR + Windows.Data.Pdf; thorough passes; Office/PDF pictures;
  multi-frame TIFF; OCR tests gated on availability, required in CI). Benchmark: 20,000-file demo with 205
  pictures in 6.4 s (thorough), 5.9 s (single pass), 4.2 s (no OCR).
- **Not yet:** resume, two-class worker pools/fast-first ordering, per-unit weighting,
  per-file timeouts/watchdog, PST/OST, legacy Office, archives,
  parity run against the Python prototypes, benchmark project, Pause button, per-term options in the GUI.
- **Since v0.2.0/v0.4.0:** M5 email part done (.msg/.eml with attachments; own reader since v0.4.0). Remaining M5: legacy `.doc`/`.ppt`/`.xls`, `.xlsb`, PST.
- **Next:** resume and the parity run against the Python prototypes (M4); legacy `.ppt`/`.doc` (M5);
  EMF/WMF pictures; trimmed Windows projection to shrink the zip.

**M0. Scaffold** — install .NET SDK; `dotnet new sln`; projects per layout; `Directory.Build.props` (nullable,
warnings-as-errors, banned-API analyzer wired to R1); `ReadOnlyFile` helper; CI skeleton; `THIRD-PARTY-NOTICES.md`
stub; empty README with section headings only.

**M1. Blacklist + enumeration (the first feature)** — `PathFilter` + rule parser/normaliser + defaults;
unit-discovery (root / depth-1 / depth-2 units) that honours it; Output tallies for `[excluded]`; all tests listed
under "Blacklist"; CLI `--exclude`. This is usable and testable with no GUI and no OCR.

**M2. Matching + text/Office extractors** — `TermSet`; text, OOXML streaming, legacy xls; location reporting;
read-only invariant test; results/skipped CSVs. Port the prototype test ideas (case, whole-word, location-only).

**M3. PDF + OCR** — PDFium render, PdfPig text, Tesseract spike → decision recorded in `docs/decisions.md`;
OCR worker pool, timeouts, thorough mode, signature sniffing, embedded Office media, multi-frame images.

**M4. Scheduler, progress, resume** — two-class worker pools, fast-first ordering, unit/tree progress model with
weights, throttled events, atomic resume state, cancellation. Parity run against the Python prototypes;
benchmark baseline recorded.

**M5. Email + legacy formats** — eml/msg (+ attachments), `.doc`/`.ppt`, `.xlsb`, optional LibreOffice path.

**M6. GUI** — main window, blacklist editor ("Test a path"), live progress tree, results table, profiles,
portable settings. Usability pass with someone who hasn't seen it.

**M7. Packaging and release** — fetch-tools with pinned hashes, single-file publish, zip layout,
`release.yml`, SHA256SUMS, screenshots, README (users only), first tag `v0.1.0` (user-initiated).

**M8. Polish (optional)** — code signing (SignPath Foundation for OSS), `.pst`, extra OCR languages download,
alternative OCR engine, winget manifest.

## Open decisions (ask the user; do not guess)

1. Final default blacklist entries. v0.0.1 ships: `%SystemRoot%`, `%ProgramFiles%`, `%ProgramFiles(x86)%`,
   `%ProgramData%`, `$RECYCLE.BIN`, `System Volume Information`, `.git`, `node_modules`
   (`Filtering/DefaultBlacklist.cs`). Confirmed by the user; v0.2.0 added the Outlook stores (user request).
2. ~~Image decoding library~~: resolved, WIC (built into Windows).
6. Whether to search inside `.zip` archives (read-only, in memory). v0.0.1 reports them as not searched.
3. ~~OCR integration~~: resolved. Windows OCR default + optional user-installed Tesseract (v0.3.0, docs/decisions.md).
4. `.pst`/`.ost` search: deferred by the user, tracked in GitHub issue #1.
5. App name capitalisation and icon.

## GitHub-side tasks (the user does these; Claude must not, unless asked)

Done by the user: public repo `Nat-As/SuperSearch` created with an MIT `LICENSE` and an initial commit;
repo-local git identity set; Actions workflow permissions set to read/write; private vulnerability reporting
enabled.

Still open (user): add topics, enable Issues, optionally branch protection and Dependabot (check it works with
a SHA-256 repository), and apply for SignPath Foundation signing. Releases are created by pushing a `v*` tag.

## Reference: prototype behaviour worth preserving

(From `..\OCR_Search\ocr_search.py` and `..\FileContentSearch\FileContentSearchv2.py`; reference only.)

- First hit per file ends the file; one result row per file by default.
- Whole-word, case-insensitive default; OCR text normalised for punctuation and line breaks.
- OCR tuning knobs: DPI 300 for PDF pages, max OCR edge 8000 px, min image edge 24 px, max 50 frames,
  180 s OCR timeout, 1 GB file cap, thorough mode (~3× slower: extra grayscale/sparse + inverted passes).
- Windows specifics: extended-length paths, junction detection, worker cap of 61 handled by design (we use
  threads/Channels, not a process pool), exclude the output directory, atomic summary writes, locked-file
  tolerant saves.
- PPTX text parts: slides, notesSlides, charts, diagrams; embedded images per slide in natural order.
- Email: subject + body + attachments; sender/recipient headers are not searched.
- Skipped (reported, not opened): archives (`.zip .7z .rar .tar .gz .bz2 .xz .cab .iso`) in the prototype.
  SuperSearch should decide whether to search inside `.zip` (read-only, in memory) as a thoroughness upgrade:
  open question for the user.
- Prototype gap: no GPU code exists in either script; OCR speed came from `cpu_count - 1` worker processes.
