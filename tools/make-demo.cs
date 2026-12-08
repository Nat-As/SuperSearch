#:package PdfPig@0.1.16
#:package System.Drawing.Common@10.0.0
#:package MsgKit@3.1.0
#pragma warning disable CA1416 // Windows-only tool
// Builds a synthetic folder tree for demos, screenshots and benchmarks. Contains no real data.
// Usage: dotnet run tools/make-demo.cs -- <target folder> [filler files, default 2000]
using System.Drawing;
using System.Drawing.Imaging;
using System.IO.Compression;
using System.Text;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

var target = Path.GetFullPath(args.Length > 0 ? args[0] : "demo");
var filler = args.Length > 1 ? int.Parse(args[1]) : 2000;
if (Directory.Exists(target))
{
    Directory.Delete(target, recursive: true);
}

var rng = new Random(42);
string[] words = ["schedule", "budget", "antenna", "review", "payload", "ground", "station", "flight", "test", "plan", "sensor", "link", "range", "data", "report", "meeting", "vendor", "update", "status", "design"];
string Sentence(int n) => string.Join(' ', Enumerable.Range(0, n).Select(_ => words[rng.Next(words.Length)])) + ".";

void Text(string rel, string content)
{
    var path = Path.Combine(target, rel);
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    File.WriteAllText(path, content);
}

void Zip(string rel, Dictionary<string, string> parts)
{
    var path = Path.Combine(target, rel);
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
    foreach (var (name, content) in parts)
    {
        using var w = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
        w.Write(content);
    }
}

const string W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
const string A = "http://schemas.openxmlformats.org/drawingml/2006/main";
const string P = "http://schemas.openxmlformats.org/presentationml/2006/main";
const string S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
const string R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
const string Rels = "http://schemas.openxmlformats.org/package/2006/relationships";
const string Types = "<?xml version=\"1.0\"?><Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"/>";

void Docx(string rel, params string[] paragraphs) => Zip(rel, new()
{
    ["[Content_Types].xml"] = Types,
    ["word/document.xml"] = $"<w:document xmlns:w=\"{W}\"><w:body>{string.Concat(paragraphs.Select(p => $"<w:p><w:r><w:t xml:space=\"preserve\">{p}</w:t></w:r></w:p>"))}</w:body></w:document>",
});

void Pptx(string rel, params string[] slides)
{
    var parts = new Dictionary<string, string> { ["[Content_Types].xml"] = Types };
    var ids = new StringBuilder();
    var rels = new StringBuilder();
    for (var i = 0; i < slides.Length; i++)
    {
        ids.Append($"<p:sldId id=\"{256 + i}\" r:id=\"rId{i + 1}\"/>");
        rels.Append($"<Relationship Id=\"rId{i + 1}\" Type=\"x\" Target=\"slides/slide{i + 1}.xml\"/>");
        parts[$"ppt/slides/slide{i + 1}.xml"] = $"<p:sld xmlns:p=\"{P}\" xmlns:a=\"{A}\"><p:cSld><p:spTree><p:sp><p:txBody><a:p><a:r><a:t>{slides[i]}</a:t></a:r></a:p></p:txBody></p:sp></p:spTree></p:cSld></p:sld>";
    }

    parts["ppt/presentation.xml"] = $"<p:presentation xmlns:p=\"{P}\" xmlns:r=\"{R}\"><p:sldIdLst>{ids}</p:sldIdLst></p:presentation>";
    parts["ppt/_rels/presentation.xml.rels"] = $"<Relationships xmlns=\"{Rels}\">{rels}</Relationships>";
    Zip(rel, parts);
}

void Xlsx(string rel, string[,] cells)
{
    var rows = new StringBuilder();
    for (var r = 0; r < cells.GetLength(0); r++)
    {
        rows.Append($"<row r=\"{r + 1}\">");
        for (var c = 0; c < cells.GetLength(1); c++)
        {
            rows.Append($"<c r=\"{(char)('A' + c)}{r + 1}\" t=\"inlineStr\"><is><t>{cells[r, c]}</t></is></c>");
        }

        rows.Append("</row>");
    }

    Zip(rel, new()
    {
        ["[Content_Types].xml"] = Types,
        ["xl/workbook.xml"] = $"<workbook xmlns=\"{S}\" xmlns:r=\"{R}\"><sheets><sheet name=\"Tracker\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>",
        ["xl/_rels/workbook.xml.rels"] = $"<Relationships xmlns=\"{Rels}\"><Relationship Id=\"rId1\" Type=\"x\" Target=\"worksheets/sheet1.xml\"/></Relationships>",
        ["xl/worksheets/sheet1.xml"] = $"<worksheet xmlns=\"{S}\"><sheetData>{rows}</sheetData></worksheet>",
    });
}

void Pdf(string rel, params string?[] pages)
{
    var builder = new PdfDocumentBuilder();
    var font = builder.AddStandard14Font(Standard14Font.Helvetica);
    foreach (var text in pages)
    {
        var page = builder.AddPage(PageSize.Letter);
        if (text is not null)
        {
            page.AddText(text, 12, new PdfPoint(50, 700), font);
        }
    }

    var path = Path.Combine(target, rel);
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    File.WriteAllBytes(path, builder.Build());
}

// Files with hits.
Docx(@"Projects\Atlas\Design\Design Notes.docx", Sentence(12), "Section 4: dolor sit amet for every interface.", Sentence(9));
Pptx(@"Projects\Atlas\Reviews\PDR Briefing.pptx", "Preliminary Design Review", Sentence(8), "Lorem ipsum walkthrough", "Questions");
Xlsx(@"Projects\Atlas\Schedules\Tracker.xlsx", new[,] { { "Item", "Owner", "Status" }, { "Antenna test", "Ops", "Open" }, { "Consectetur update", "Systems", "Closed" } });
Pdf(@"Projects\Beacon\Specs\Interface Spec.pdf", Sentence(10), "Frame format: lorem ipsum, agreed by all teams.");
// Text that only OCR can find.
ScannedPdf(@"Projects\Beacon\Specs\Scanned Memo.pdf", PictureBytes("MEMO  " + Sentence(10)), PictureBytes("Please return the signed consectetur form by Friday. " + Sentence(8)));
Picture(@"Shared\Images\whiteboard.png", "Action items: dolor review on Friday; " + Sentence(6));
PptxWithPicture(@"Projects\Atlas\Reviews\Kickoff.pptx", ["Kickoff", Sentence(6), "Roadmap"], 3, PictureBytes("Roadmap: lorem ipsum milestones for next year"));
Photo(@"Shared\Images\team-photo.jpg");

// Emails: matches in an attachment, in a photo attached to an email (OCR), and in an HTML-only body.
Msg(@"Shared\Mail\Budget question.msg", "Budget question", "Hi, see the attached notes. " + Sentence(12),
    ("notes.docx", DocxBytes(Sentence(10), "The consectetur figures are on page two.")));
Msg(@"Shared\Mail\Site photos.msg", "Site photos", "Photos from today's visit. " + Sentence(8),
    ("IMG_2041.png", PictureBytes("Whiteboard: dolor checklist for the site visit")));
Text(@"Shared\Mail\Newsletter.eml", "From: News <news@example.com>\r\nTo: team@example.com\r\nSubject: Monthly newsletter\r\nMessage-ID: <42@example.com>\r\nMIME-Version: 1.0\r\nContent-Type: text/html; charset=utf-8\r\n\r\n<html><body><h1>This month</h1><p>Our <b>lorem</b> ipsum project shipped.</p></body></html>\r\n");
Text(@"Projects\Beacon\Notes\standup.txt", $"{Sentence(10)}\n{Sentence(7)}\nAction: send the DOLOR list to the vendor.\n");
Text(@"Shared\Meeting Notes\2026-11-14.md", $"# Weekly\n\n{Sentence(14)}\n\n- Lorem\n  ipsum will attend (the phrase is split over two lines)\n");
Text(@"Shared\Templates\dolor_template.txt", Sentence(20));

// Whole-word matching: these words contain the terms but are not matches.
Text(@"Shared\Notes\latin.txt", "dolorem doloribus loremipsum consecteturs\n");

// Files that are reported rather than searched.
Zip(@"Shared\Archive\old-drafts.zip", new() { ["draft.txt"] = "lorem ipsum dolor" });

// A folder the default blacklist excludes.
Text(@"Projects\Atlas\tools\node_modules\left-pad\index.js", "// dolor would match here, but node_modules is blacklisted\n");

// Filler for volume and benchmarks.
for (var i = 0; i < filler; i++)
{
    var dir = $@"Archive\{2015 + i % 10}\Batch {i % 37:00}";
    switch (i % 10)
    {
        case 0:
            Docx($@"{dir}\memo {i:00000}.docx", Sentence(20), Sentence(30), Sentence(25));
            break;
        case 1:
            Pptx($@"{dir}\deck {i:00000}.pptx", Sentence(6), Sentence(12), Sentence(9));
            break;
        case 3 when i % 100 == 3:
            Picture($@"{dir}\scan {i:00000}.png", Sentence(14) + " " + Sentence(10));
            break;
        case 2 when i % 50 == 2:
            Pdf($@"{dir}\form {i:00000}.pdf", Sentence(30), Sentence(30));
            break;
        default:
            Text($@"{dir}\log {i:00000}.txt", string.Join('\n', Enumerable.Range(0, 200).Select(_ => Sentence(12))));
            break;
    }
}

void Picture(string rel, string text) => Write(rel, PictureBytes(text));

void Msg(string rel, string subject, string body, params (string Name, byte[] Content)[] attachments)
{
    using var email = new MsgKit.Email(new MsgKit.Sender("sender@example.com", "Sender"), subject);
    email.Recipients.AddTo("team@example.com", "Team");
    email.BodyText = body;
    foreach (var (name, content) in attachments)
    {
        email.Attachments.Add(new MemoryStream(content), name);
    }

    using var ms = new MemoryStream();
    email.Save(ms);
    Write(rel, ms.ToArray());
}

byte[] DocxBytes(params string[] paragraphs)
{
    using var ms = new MemoryStream();
    using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
    {
        foreach (var (name, content) in new Dictionary<string, string>
        {
            ["[Content_Types].xml"] = Types,
            ["word/document.xml"] = $"<w:document xmlns:w=\"{W}\"><w:body>{string.Concat(paragraphs.Select(p => $"<w:p><w:r><w:t xml:space=\"preserve\">{p}</w:t></w:r></w:p>"))}</w:body></w:document>",
        })
        {
            using var w = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
            w.Write(content);
        }
    }

    return ms.ToArray();
}

// ---- pictures (only used for files with text that OCR must find) ----
byte[] PictureBytes(string text)
{
    using var bmp = new Bitmap(1600, 260);
    using (var g = Graphics.FromImage(bmp))
    {
        g.Clear(Color.White);
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        g.DrawString(text, new Font("Segoe UI", 34, GraphicsUnit.Pixel), Brushes.Black, new RectangleF(30, 30, 1540, 200));
    }

    using var ms = new MemoryStream();
    bmp.Save(ms, ImageFormat.Png);
    return ms.ToArray();
}

void Write(string rel, byte[] bytes)
{
    var path = Path.Combine(target, rel);
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    File.WriteAllBytes(path, bytes);
}

void Photo(string rel)
{
    using var bmp = new Bitmap(1200, 800);
    using (var g = Graphics.FromImage(bmp))
    {
        using var brush = new System.Drawing.Drawing2D.LinearGradientBrush(new Rectangle(0, 0, 1200, 800), Color.SkyBlue, Color.ForestGreen, 70f);
        g.FillRectangle(brush, 0, 0, 1200, 800);
        g.FillEllipse(Brushes.Gold, 900, 80, 160, 160);
    }

    using var ms = new MemoryStream();
    bmp.Save(ms, ImageFormat.Jpeg);
    Write(rel, ms.ToArray());
}

void ScannedPdf(string rel, params byte[][] pages)
{
    var builder = new PdfDocumentBuilder();
    foreach (var png in pages)
    {
        builder.AddPage(PageSize.Letter).AddPng(png, new PdfRectangle(40, 560, 572, 646));
    }

    Write(rel, builder.Build());
}

void PptxWithPicture(string rel, string[] slides, int pictureSlide, byte[] png)
{
    var parts = new Dictionary<string, string> { ["[Content_Types].xml"] = Types };
    var ids = new StringBuilder();
    var rels = new StringBuilder();
    for (var i = 0; i < slides.Length; i++)
    {
        ids.Append($"<p:sldId id=\"{256 + i}\" r:id=\"rId{i + 1}\"/>");
        rels.Append($"<Relationship Id=\"rId{i + 1}\" Type=\"x\" Target=\"slides/slide{i + 1}.xml\"/>");
        parts[$"ppt/slides/slide{i + 1}.xml"] = $"<p:sld xmlns:p=\"{P}\" xmlns:a=\"{A}\"><p:cSld><p:spTree><p:sp><p:txBody><a:p><a:r><a:t>{slides[i]}</a:t></a:r></a:p></p:txBody></p:sp></p:spTree></p:cSld></p:sld>";
    }

    parts[$"ppt/slides/_rels/slide{pictureSlide}.xml.rels"] = $"<Relationships xmlns=\"{Rels}\"><Relationship Id=\"rId9\" Type=\"x\" Target=\"../media/image1.png\"/></Relationships>";
    parts["ppt/presentation.xml"] = $"<p:presentation xmlns:p=\"{P}\" xmlns:r=\"{R}\"><p:sldIdLst>{ids}</p:sldIdLst></p:presentation>";
    parts["ppt/_rels/presentation.xml.rels"] = $"<Relationships xmlns=\"{Rels}\">{rels}</Relationships>";
    var path = Path.Combine(target, rel);
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
    foreach (var (name, content) in parts)
    {
        using var w = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
        w.Write(content);
    }

    using var media = zip.CreateEntry("ppt/media/image1.png").Open();
    media.Write(png);
}

Console.WriteLine($"Demo tree written to {target} ({filler} filler files).");
