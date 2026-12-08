# <img src="docs/logo.png" width="40" alt=""> SuperSearch

[![Build](https://img.shields.io/github/actions/workflow/status/Nat-As/SuperSearch/ci.yml?branch=main&style=flat&label=build)](https://github.com/Nat-As/SuperSearch/actions/workflows/ci.yml)
[![Downloads](https://img.shields.io/github/downloads/Nat-As/SuperSearch/total?style=flat&label=downloads)](https://github.com/Nat-As/SuperSearch/releases)
[![Latest version](https://img.shields.io/github/v/release/Nat-As/SuperSearch?style=flat&label=latest)](https://github.com/Nat-As/SuperSearch/releases/latest)

## Download

**[⬇ Download SuperSearch for Windows (64-bit)](https://github.com/Nat-As/SuperSearch/releases/latest/download/SuperSearch-win-x64.zip)**:
always the latest version. See [what's new](https://github.com/Nat-As/SuperSearch/releases/latest)
or [all versions](https://github.com/Nat-As/SuperSearch/releases).

Requirements: Windows 10 or 11 (64-bit). SuperSearch is standalone: there is no installer, nothing else to
install, and it never needs administrator rights.

### Optional dependency: Tesseract OCR

SuperSearch reads text in pictures with the OCR built into Windows. If you also install
[Tesseract OCR](https://github.com/UB-Mannheim/tesseract/wiki), SuperSearch finds it automatically and uses it
as a second reader for pictures where Windows OCR found nothing. Tesseract is better at faint, noisy or badly
compressed scans. To install it for your user account (no administrator rights needed), run this in a terminal,
then restart SuperSearch:

```powershell
winget install UB-Mannheim.TesseractOCR
```

SuperSearch works without it. Searches that include many pictures take a little longer with it. You can switch
it off under **More options**.

## What it does

Find every file that contains a word or phrase: in Word, Excel, PowerPoint, PDF, text and
OpenDocument files, saved emails and their attachments, and the text in pictures and scans, across whole
folders and drives. SuperSearch only reads your files; it never
changes, moves or deletes anything.

![SuperSearch showing search results](docs/screenshots/2-results.png)

## Install

1. Right-click the downloaded zip and choose **Extract All…**. Extract it anywhere: your Documents,
   the desktop, or a USB stick.
2. Open the extracted folder and double-click **SuperSearch.exe**.
3. The first time, Windows may show **"Windows protected your PC"**, because SuperSearch is new and not yet
   code-signed. Click **More info**, then **Run anyway**.

To check that your download is genuine, compare its SHA-256 with `SHA256SUMS.txt` on the release page:

```powershell
Get-FileHash .\SuperSearch-win-x64.zip -Algorithm SHA256
```

To uninstall, delete the folder. SuperSearch keeps its settings in the `SuperSearch.settings`
folder next to the program, so they move with it (if that folder can't be written to, for example
under `C:\Program Files`, settings go to `%APPDATA%\SuperSearch` instead).

## Use

![The SuperSearch window before a search](docs/screenshots/1-start.png)

1. **Where to search**: click **Add folder…** (or drag folders from File Explorer into the list).
   Sub-folders are searched too.
2. **What to search for**: type one word or phrase per line, for example:
   ```
   Lorem ipsum
   dolor
   consectetur
   ```
   A file is listed if it contains *any* of the lines. Options under the box change how terms match:

   | Term | Setting | Matches | Does not match |
   |---|---|---|---|
   | `dolor` | **Whole words only** (on, default) | `dolor`, `Dolor sit`, `(dolor)`, `dolor-amet` | `dolorem`, `doloribus`, `my_dolor_file` |
   | `dolor` | Whole words only off | `dolor`, `dolorem`, `doloribus` | |
   | `Lorem` | **Match upper/lower case** off (default) | `Lorem`, `lorem`, `LOREM` | |
   | `Lorem` | Match upper/lower case on | `Lorem` | `lorem`, `LOREM` |
   | `lorem ipsum` | (any) | `lorem ipsum`, `Lorem  Ipsum`, `lorem-ipsum`, `lorem` at the end of a line and `ipsum` at the start of the next | `loremipsum` |

   - **Read text in pictures and scanned PDFs (OCR)** (on by default): see [Text in pictures](#text-in-pictures-ocr).
   - **More options**:
     - **Also look in file names** (on): also lists files whose *name* contains a term, such as `dolor_template.txt`.
     - **List every match** (off): normally each file is listed once, at its first match. Turn this on to
       list every term in every place it appears.
     - **Try harder on faint, small or sideways text** (on): see below.
3. **Search**: choose where to save results (default: `Documents\SuperSearch`) and click
   **Start search**. You can keep working while it runs, or click **Stop** at any time.

### Results

Matches appear in the **Results** tab as they are found. **Where in the file** tells you where to look:
for example *Page 4*, *Slide 3 notes*, *Sheet 'Budget'!B7*, *Body, paragraph 12*, *Header* or *Line 210*.
Matches found by reading pictures end in **(OCR)**, for example *Picture (OCR)*, *Page 2 (OCR)* or
*Slide 3 picture (OCR)*.
Double-click a row to open the file, or right-click it for **Show in folder** and **Copy full path**.

Every search also saves a folder of results (click **Open results folder**):

| File | Contents |
|---|---|
| `results.csv` | Every match: folder, file, term, where in the file, type, size, date. Opens in Excel. |
| `skipped.csv` | Every file or folder that could not be fully searched, and why. |
| `summary.txt` | The folder tree with what was completed, and the totals. |

### Progress

![The Progress tab](docs/screenshots/3-progress.png)

The bar at the bottom shows how far the search has got, with an estimate of the time left. The
**Progress** tab shows the folder tree (grey = waiting, amber = searching, green = done, purple = excluded),
the totals so far, and the files being searched right now.

### Not searched

![The Not searched tab](docs/screenshots/4-not-searched.png)

Nothing is skipped silently. The **Not searched** tab (and `skipped.csv`) lists every file that could
not be fully searched, with the reason: for example zip archives, password-protected files, picture
formats Windows cannot open, or folders you could not open.

### Text in pictures (OCR)

SuperSearch reads the text in:

- pictures: `.png`, `.jpg`/`.jpeg`, `.gif`, `.bmp`, `.tif`/`.tiff` (up to 100 pages), and `.webp`/`.heic` where Windows can open them;
- PDF pages that are scanned, and pictures placed on PDF pages;
- pictures inside PowerPoint, Word and Excel files (and OpenDocument).

It uses the text recognition built into Windows, so there is nothing extra to install. The line under the
**Read text in pictures** box shows the language it reads (normally your Windows language). If it says no
OCR language is installed, open **Settings > Time & language > Language & region**, add or open your language
and choose **Optical character recognition**, then restart SuperSearch.

If [Tesseract](#optional-dependency-tesseract-ocr) is installed, pictures where Windows OCR found nothing are
also read by Tesseract. Its matches end in **(Tesseract OCR)**.

**Try harder on faint, small or sideways text** reads a picture again (turned, with more contrast, and
enlarged) when nothing was found in it the first time. This finds more, but searching many photos takes longer.
Untick it in **More options** for speed.

Limits: very small text (about 8 pixels high) can't be read, and pictures stored as drawings (EMF/WMF, often
found in older Office files) are listed under **Not searched**.

### Emails

Saved Outlook emails (`.msg`) and internet mail (`.eml`) are searched: the subject, the message, and every
attachment: documents, PDFs, pictures (with OCR) and emails attached to emails. A match in an attachment says
where it is, for example *Attachment 'site-photo.jpg' > Picture (OCR)*. Sender and recipient names and
addresses are not searched.

Outlook's own mailbox files (`.pst`, `.ost`) can't be searched yet. To search mail, save or drag the emails
out of Outlook into a folder. Outlook's mail folder on this PC is blacklisted by default (see below).

### Blacklist: folders to never search

![The Blacklist tab](docs/screenshots/5-blacklist.png)

The **Blacklist** tab lists folders SuperSearch will never open. By default it skips Windows and
program folders, the recycle bin, Outlook's mailbox folders (`%LOCALAPPDATA%\Microsoft\Outlook` and
`%LOCALAPPDATA%\Microsoft\Olk`, which is your own `C:\Users\<you>\AppData\Local\...`) and a few others. Untick a rule to switch it off. You can add:

| Rule | Example | Skips |
|---|---|---|
| A folder | `D:\Backups` | That folder and everything in it |
| A folder name | `node_modules` | Every folder with that name, wherever it is |
| A pattern | `**\Temp` or `C:\Users\*\AppData` | Folders matching the pattern: `*` is any part of a name, `**` is any number of folders |

Rules can use environment variables such as `%USERPROFILE%`. Type a folder into **Test a path** to see
whether it would be searched, and which rule excludes it. **Export…** and **Import…** let you share a
blacklist with colleagues.

## What it searches

| Searched | Listed under "Not searched" for now |
|---|---|
| Word, Excel, PowerPoint (`.docx` `.xlsx` `.pptx` and macro/template versions), including headers, footers, notes, comments, charts, the pictures in them, and documents embedded inside them | Old Office formats (`.doc` `.xls` `.ppt`) |
| Emails (`.msg` `.eml`): subject, message and attachments | Outlook mailbox files (`.pst` `.ost`) |
| PDF text, scanned pages, pictures on pages, page comments and document properties | Inside `.zip`, `.7z` and other archives |
| Pictures (`.png` `.jpg` `.gif` `.bmp` `.tif` and more), read with OCR | Password-protected files |
| OpenDocument (`.odt` `.ods` `.odp`) | Drawings stored as EMF/WMF pictures |
| Text and code files of any kind, in any common encoding, and file names | Online-only OneDrive/SharePoint files (opening them would download them) |

## Command line

The zip also contains `SuperSearch.Cli.exe` for scripts and scheduled tasks:

```powershell
.\SuperSearch.Cli.exe --folder "D:\Projects" --term dolor --term "lorem ipsum" --exclude "**\Archive" --out "D:\Results"
```

Run `.\SuperSearch.Cli.exe --help` for all options. It uses the same blacklist defaults as the window, and reads
text in pictures unless you add `--no-ocr` (or `--fast-ocr` for a single Windows OCR pass per picture). Use
`--no-tesseract` to leave Tesseract out, `--tesseract <path>` to point at a particular `tesseract.exe`, and
`--tesseract-lang eng+deu` for other installed Tesseract languages.

## Problems and ideas

Please [open an issue](https://github.com/Nat-As/SuperSearch/issues). To report a security problem,
use [private vulnerability reporting](https://github.com/Nat-As/SuperSearch/security/advisories/new).

SuperSearch is free and open source under the [MIT License](LICENSE).
