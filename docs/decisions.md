# Design decisions

Short records of decisions that are easy to get wrong later. Newest first.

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
- *Speed.* Windows OCR read the spike's pictures in 6–150 ms each. Tesseract takes seconds per page at 300 DPI,
  plus starting a process for each picture.
- *Standalone (R6).* Windows OCR is already on every Windows 10/11 PC that has an OCR language. It needs no
  install, no admin rights and no extra files.
- *Not measured:* a head-to-head accuracy comparison with Tesseract. Running the downloaded Tesseract binary was
  not permitted in the development session, so the decision rests on licensing, speed and the results below.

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
