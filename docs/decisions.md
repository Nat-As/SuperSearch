# Design decisions

Short records of decisions that are easy to get wrong later. Newest first.

## 2026-12-08: Own email reader instead of MsgReader (v0.4.0)

**Decision.** `.msg` and `.eml` are read by SuperSearch's own code in `src/SuperSearch.Core/Mail/`:
- `OutlookMessage`: reads [MS-OXMSG] on top of OpenMcdf (MPL-2.0), read-only. It takes the subject, the plain,
  HTML and compressed-RTF bodies, ANSI strings in the message code page, and attachments by value, embedded
  messages (method 5) and packaged OLE objects (`Package`, `\x01Ole10Native`, `CONTENTS`).
- `CompressedRtf`: [MS-OXRTFCP] LZFu/MELA. Tested against the specification's two worked examples.
- `RtfText`: RTF to text. It skips tables, pictures and ignorable destinations, which also drops the HTML tags
  of HTML-in-RTF bodies.
- `MimeMessage`: a forgiving MIME reader covering folded and RFC 2047 headers, RFC 2231 parameters, multipart,
  base64, quoted-printable, charsets and message/rfc822.

**Why.** MsgReader pulled in Microsoft.Maui.Graphics, which dragged the whole Windows App SDK (WinUI,
WebView2, Win2D, ML, MSIX tooling) into the build. That broke single-file publishing and needed a pinned
14-package exclusion list. It also brought UTF.Unknown (MPL-1.1) and RtfPipe. The own reader needs only
OpenMcdf, reads only what searching needs, and has no write paths. OpenMcdf's create and delete methods are
banned in `BannedSymbols.txt`.

**Not covered** (reported, not silently skipped): S/MIME-encrypted content, TNEF (`winmail.dat`) internals,
uuencoded attachments in plain-text bodies, and `.pst`/`.ost` (issue #1).
## 2026-12-08: Tesseract as an optional second OCR engine (v0.3.0)

**Decision.** If Tesseract is installed (per user via `winget install UB-Mannheim.TesseractOCR`, or for all
users), SuperSearch finds it automatically and runs it on every picture where Windows OCR, including its extra
passes, found nothing. Windows OCR stays the default and runs first. Tesseract is never bundled or downloaded by
SuperSearch.

**Why this is fine for licensing.** We don't redistribute Tesseract or its GPL `libjbig` dependency; the user
installs it, and SuperSearch only starts the installed program as a separate process. The MIT release stays
clean, and R6 holds because SuperSearch works fully without it.

**Measured** on the same synthetic cases as the Windows OCR spike (terms found out of 4; Tesseract 5.4.0, `eng`,
including process start):

| Picture | Windows OCR first pass | Windows best extra pass | Tesseract |
|---|---|---|---|
| 300 DPI document | 4/4 | — | 4/4 (354 ms) |
| 12 px screenshot text | 4/4 | — | 4/4 (167 ms) |
| White text on dark blue | 4/4 | — | 3/4 (194 ms) |
| Coloured slide | 4/4 | — | 4/4 (218 ms) |
| Low-contrast grey text | 1/4 | 4/4 | 4/4 (169 ms) |
| JPEG quality 20 | 2/4 | 4/4 | 4/4 (172 ms) |
| 4% noise + 1.5° rotation | 2/4 | 2/4 | **3/4** (362 ms) |
| 8 px text | 0/4 | 0/4 | 0/4 |

The engines complement each other, so "Windows first, then Tesseract on misses" finds the most. The noisy scan
is the case only Tesseract improves.

**How.** Decoded pictures (the same grayscale image Windows OCR reads) are sent to `tesseract stdin stdout` as
PGM on stdin. The stdin encoding must have **no byte-order mark**, or Tesseract treats the input as a list of
file names. One single-threaded process per picture (`OMP_THREAD_LIMIT=1`) at below-normal priority, limited to
one per logical processor, killed on timeout or when the search stops. Page segmentation mode 3: mode 1
(orientation detection) took 20.2 s instead of 15.4 s on the demo tree and isn't needed, because the Windows
rotation passes run first. Search order for `tesseract.exe`: the configured path, `%LOCALAPPDATA%\Programs\Tesseract-OCR`,
`%ProgramFiles%\Tesseract-OCR`, `%ProgramFiles(x86)%\Tesseract-OCR`, then PATH (winget doesn't add it to PATH).

**Cost.** On the 20,000-file demo tree with 205 pictures without matches: 6.4 s with Windows OCR only, 15.4 s
with Tesseract as well. Users can switch it off (More options; CLI `--no-tesseract`).

## 2026-12-08: OCR uses the engines built into Windows (v0.1.0)

**Decision.** Text in pictures is read with `Windows.Media.Ocr`. Scanned PDF pages and pictures on PDF pages are
rendered with `Windows.Data.Pdf` and then read the same way. Pictures are decoded with the Windows Imaging
Component (`Windows.Graphics.Imaging`). No OCR or PDF-rendering binaries are bundled. OCR sits behind
`OcrService`, so another engine can be added later.

**Why not Tesseract (the original plan, and what the Python prototype used)?**
- *Licensing (R5).* The usual Windows build (UB Mannheim, Tesseract 5.4.0) cannot be redistributed in this MIT
  project as-is. Walking the import tables of `tesseract.exe` shows that `libtiff-6.dll` imports `libjbig-0.dll`,
  and JBIG-KIT is GPL. A clean build means building Tesseract and Leptonica from source (for example vcpkg,
  static, without JBIG) in CI, which is substantial work and adds ~30 MB.
- *Speed.* Windows OCR read the spike's pictures in 6–150 ms each. (Assumed at the time: Tesseract takes seconds
  per page. Measured later: 170–360 ms per picture including process start, so speed alone was not a reason.)
- *Standalone (R6).* Windows OCR is already on every Windows 10/11 PC that has an OCR language. It needs no
  install, no admin rights and no extra files.
- *Accuracy comparison:* measured later, with a user-installed Tesseract (see the v0.3.0 entry above).

**Spike results** (synthetic images, terms found out of 4; "x2+stretch" = enlarged 2× after a contrast stretch):

| Picture | First pass | Best extra pass |
|---|---|---|
| 300 DPI document | 4/4 | — |
| 12 px screenshot text | 4/4 | — |
| White text on dark blue | 4/4 | — |
| Coloured slide | 4/4 | — |
| Low-contrast grey text | 1/4 | 4/4 (stretch or x2) |
| JPEG quality 20 | 2/4 | 4/4 (stretch or x2) |
| 4% salt-and-pepper noise + 1.5° rotation | 2/4 | 2/4 (no pass helped) |
| 8 px text | 0/4 | 0/4 (not readable) |
| Sideways (90°) | 0/4 | 4/4 (rotation) |

From these results, thorough mode (on by default) runs the extra passes only on pictures where the first pass
found nothing:
1. rotations (270°, 90°, 180°), when the first pass found fewer than 3 real words;
2. a contrast stretch;
3. a 2× enlargement, for pictures up to 2,500 px.

On the 20,000-file demo tree (205 pictures), OCR adds about 1.7 s (single pass) or 2.2 s (thorough) to a 4.2 s
search.

**Known limits.**
- One recognition language at a time: the user's Windows language, or the first OCR language installed.
- No EMF/WMF (vector) pictures. These are reported, not silently skipped.
- Pictures larger than 10,000 px are scaled down. Pictures smaller than 24 px are ignored as icons.
- Machines without an OCR language: the window says how to add one, and pictures are reported as not read.

**Process-exit workaround.** After rendering a PDF with `Windows.Data.Pdf`, the WPF app intermittently hung
*during process exit*: one thread was left deadlocked while system DLLs unloaded. It reproduced 6/6 with a
scanned PDF and never with pictures only or with the CLI. Releasing the renderer objects explicitly did not
help. `App.OnExit` therefore calls `TerminateProcess` after the window has closed. This is safe because settings
are saved on closing, and `results.csv` is flushed row by row (the skipped list and summary are written when
the search stops). Verified 0/12 hangs afterwards. Do not remove it without re-running that test.

**Cost.** The Windows API projection (`Microsoft.Windows.SDK.NET.dll`, 24 MB) is part of both exes, which took
the zip from 101 MB to 136 MB. A possible later saving: generate a projection limited to the five Windows
namespaces we use.

**Revisit when:** users need languages Windows OCR doesn't offer, accuracy on noisy scans becomes a problem, or
a license-clean static Tesseract build is available. Then add it as a second engine; don't replace this one.
