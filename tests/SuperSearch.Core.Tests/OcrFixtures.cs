using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO.Compression;
using System.Text;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

#pragma warning disable CA1416 // tests run on Windows only

namespace SuperSearch.Core.Tests;

/// <summary>Pictures that contain real text, and documents that embed them, for OCR tests.</summary>
public static class OcrFixtures
{
    public static byte[] TextPicture(string text, int fontPx = 40, Color? ink = null, Color? paper = null, int width = 1400, int height = 220,
        int rotate = 0, bool transparent = false, ImageFormat? format = null)
    {
        using var bmp = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(transparent ? Color.Transparent : paper ?? Color.White);
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            using var font = new Font("Arial", fontPx, GraphicsUnit.Pixel);
            using var brush = new SolidBrush(ink ?? Color.Black);
            g.DrawString(text, font, brush, new RectangleF(20, 20, width - 40, height - 40));
        }

        if (rotate != 0)
        {
            bmp.RotateFlip(rotate switch { 90 => RotateFlipType.Rotate90FlipNone, 180 => RotateFlipType.Rotate180FlipNone, _ => RotateFlipType.Rotate270FlipNone });
        }

        using var ms = new MemoryStream();
        bmp.Save(ms, format ?? ImageFormat.Png);
        return ms.ToArray();
    }

    /// <summary>A "scanned" PDF: each page is only a picture (no text layer).</summary>
    public static byte[] ScannedPdf(params byte[][] pagePngs)
    {
        var builder = new PdfDocumentBuilder();
        foreach (var png in pagePngs)
        {
            var page = builder.AddPage(PageSize.A4);
            page.AddPng(png, new PdfRectangle(40, 500, 555, 600));
        }

        return builder.Build();
    }

    /// <summary>A PDF page with a real text layer and, below it, a picture containing other text.</summary>
    public static byte[] PdfWithTextAndPicture(string text, byte[] png)
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        var page = builder.AddPage(PageSize.A4);
        page.AddText(text, 12, new PdfPoint(40, 780), font);
        page.AddPng(png, new PdfRectangle(40, 500, 555, 600));
        return builder.Build();
    }

    /// <summary>A .pptx with one picture on the given (1-based) slide, plus a tiny icon on slide 1.</summary>
    public static byte[] PptxWithPicture(int slides, int pictureSlide, byte[] png)
    {
        var parts = Fixtures.Pptx(Enumerable.Range(1, slides).Select(i => $"Slide text {i}").ToArray());
        // Fixtures.Pptx numbers slide files in reverse: slide i is file (slides - i + 1).
        var file = slides - pictureSlide + 1;
        var rels = "http://schemas.openxmlformats.org/package/2006/relationships";
        parts[$"ppt/slides/_rels/slide{file}.xml.rels"] = $"<Relationships xmlns=\"{rels}\"><Relationship Id=\"rId5\" Type=\"x\" Target=\"../media/image7.png\"/></Relationships>";
        parts[$"ppt/slides/_rels/slide{slides}.xml.rels"] = $"<Relationships xmlns=\"{rels}\"><Relationship Id=\"rId6\" Type=\"x\" Target=\"../media/image1.png\"/></Relationships>";
        return ZipWithBinaries(parts, new()
        {
            ["ppt/media/image7.png"] = png,
            ["ppt/media/image1.png"] = TextPicture("x", 8, width: 16, height: 16), // icon: too small to read
        });
    }

    public static byte[] DocxWithPicture(string bodyText, byte[] png) =>
        ZipWithBinaries(Fixtures.Docx([[bodyText]]), new() { ["word/media/image1.png"] = png });

    public static byte[] ZipWithBinaries(IDictionary<string, string> parts, Dictionary<string, byte[]> binaries)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in parts)
            {
                using var w = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
                w.Write(content);
            }

            foreach (var (name, bytes) in binaries)
            {
                using var s = zip.CreateEntry(name).Open();
                s.Write(bytes);
            }
        }

        return ms.ToArray();
    }
}
