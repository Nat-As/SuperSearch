using System.Drawing;
using System.Drawing.Imaging;
using SuperSearch.Core.Extraction;
using SuperSearch.Core.Matching;
using SuperSearch.Core.Ocr;
using SuperSearch.Core.Scanning;

#pragma warning disable CA1416

namespace SuperSearch.Core.Tests;

/// <summary>
/// OCR tests use the OCR engine built into Windows. On a PC without an OCR language they pass
/// without checking anything, unless SUPERSEARCH_REQUIRE_OCR=1 (set in CI once OCR is installed).
/// </summary>
public class OcrTests
{
    private const string Sentence = "The quarterly lorem ipsum report covers dolor and consectetur items.";

    private static OcrService? Engine(bool thorough = true)
    {
        var service = OcrService.TryCreate(new OcrSettings { Thorough = thorough }, out var status);
        if (service is null && Environment.GetEnvironmentVariable("SUPERSEARCH_REQUIRE_OCR") == "1")
        {
            Assert.Fail("OCR is required in this environment but not available: " + status);
        }

        return service;
    }

    private static SearchContext Context(OcrService ocr, bool allHits = false, params string[] terms) =>
        new(new TermSet((terms.Length == 0 ? ["lorem ipsum", "consectetur"] : terms).Select(t => new SearchTerm(t))), allHits, CancellationToken.None) { Ocr = ocr };

    [Fact]
    public void Reads_text_in_a_picture()
    {
        if (Engine() is not { } ocr)
        {
            return;
        }

        var ctx = Context(ocr, allHits: true);
        Assert.Equal(OcrOutcome.Read, ocr.Search(OcrFixtures.TextPicture(Sentence), ctx, "Picture"));
        Assert.Contains(ctx.Hits, h => h.Term.Text == "lorem ipsum" && h.Location == "Picture (OCR)");
        Assert.Contains(ctx.Hits, h => h.Term.Text == "consectetur");
    }

    [Theory]
    [InlineData("png")]
    [InlineData("jpeg")]
    [InlineData("bmp")]
    [InlineData("gif")]
    [InlineData("tiff")]
    public void Reads_common_picture_formats(string format)
    {
        if (Engine() is not { } ocr)
        {
            return;
        }

        var imageFormat = format switch { "jpeg" => ImageFormat.Jpeg, "bmp" => ImageFormat.Bmp, "gif" => ImageFormat.Gif, "tiff" => ImageFormat.Tiff, _ => ImageFormat.Png };
        var ctx = Context(ocr);
        ocr.Search(OcrFixtures.TextPicture(Sentence, format: imageFormat), ctx, "Picture");
        Assert.Single(ctx.Hits);
    }

    [Fact]
    public void Dark_text_on_a_transparent_background_is_read()
    {
        if (Engine() is not { } ocr)
        {
            return;
        }

        var ctx = Context(ocr);
        ocr.Search(OcrFixtures.TextPicture(Sentence, transparent: true), ctx, "Picture");
        Assert.Single(ctx.Hits);
    }

    [Fact]
    public void Thorough_mode_reads_sideways_pictures()
    {
        if (Engine() is not { } ocr)
        {
            return;
        }

        var sideways = OcrFixtures.TextPicture(Sentence + "\n" + Sentence + "\n" + Sentence, height: 400, rotate: 90);
        var ctx = Context(ocr);
        ocr.Search(sideways, ctx, "Picture");
        Assert.Single(ctx.Hits);
    }

    [Fact]
    public void Thorough_mode_reads_faint_text()
    {
        if (Engine() is not { } ocr)
        {
            return;
        }

        var faint = OcrFixtures.TextPicture(Sentence, fontPx: 16, ink: Color.FromArgb(180, 180, 180), width: 900, height: 120);
        var ctx = Context(ocr);
        ocr.Search(faint, ctx, "Picture");
        Assert.Single(ctx.Hits);
    }

    [Fact]
    public void Tiny_pictures_and_garbage_are_reported_not_thrown()
    {
        if (Engine() is not { } ocr)
        {
            return;
        }

        var ctx = Context(ocr);
        Assert.Equal(OcrOutcome.TooSmall, ocr.Search(OcrFixtures.TextPicture("x", 8, width: 16, height: 16), ctx, "Icon"));
        Assert.Equal(OcrOutcome.Unsupported, ocr.Search([0x89, 0x50, 0x4E, 0x47, 1, 2, 3, 4, 5], ctx, "Broken"));
        Assert.Empty(ctx.Hits);
    }

    [Fact]
    public void Scanned_pdf_pages_are_rendered_and_read()
    {
        if (Engine() is not { } ocr)
        {
            return;
        }

        var pdf = OcrFixtures.ScannedPdf(OcrFixtures.TextPicture("nothing on this page"), OcrFixtures.TextPicture(Sentence));
        var ctx = Context(ocr);
        using var ms = new MemoryStream(pdf);
        PdfExtractor.Extract(ms, ctx);
        Assert.Equal("Page 2 (OCR)", Assert.Single(ctx.Hits).Location);
        Assert.Empty(ctx.Notes);
    }

    [Fact]
    public void Pictures_on_pdf_pages_with_text_are_read_too()
    {
        if (Engine() is not { } ocr)
        {
            return;
        }

        var pdf = OcrFixtures.PdfWithTextAndPicture("An ordinary text layer line.", OcrFixtures.TextPicture(Sentence));
        var ctx = Context(ocr);
        using var ms = new MemoryStream(pdf);
        PdfExtractor.Extract(ms, ctx);
        Assert.Equal("Page 1 (OCR)", Assert.Single(ctx.Hits).Location);
    }

    [Fact]
    public void Pictures_in_powerpoint_are_read_and_located_by_slide()
    {
        if (Engine() is not { } ocr)
        {
            return;
        }

        var pptx = OcrFixtures.PptxWithPicture(slides: 4, pictureSlide: 3, OcrFixtures.TextPicture(Sentence));
        var ctx = Context(ocr);
        using var ms = new MemoryStream(pptx);
        PackageExtractor.Extract(ms, ctx);
        Assert.Equal("Slide 3 picture (OCR)", Assert.Single(ctx.Hits).Location);
        Assert.Empty(ctx.Notes); // the 16 px icon is skipped silently
    }

    [Fact]
    public void Pictures_in_word_are_read_after_the_text()
    {
        if (Engine() is not { } ocr)
        {
            return;
        }

        var docx = OcrFixtures.DocxWithPicture("Body text without the terms.", OcrFixtures.TextPicture(Sentence));
        var ctx = Context(ocr);
        using var ms = new MemoryStream(docx);
        PackageExtractor.Extract(ms, ctx);
        Assert.Equal("Picture image1.png (OCR)", Assert.Single(ctx.Hits).Location);
    }

    [Fact]
    public void Without_ocr_pictures_are_reported_as_not_read()
    {
        var ctx = new SearchContext(new TermSet([new SearchTerm("lorem ipsum")]), false, CancellationToken.None) { OcrUnavailableReason = "text recognition (OCR) is switched off" };
        using var ms = new MemoryStream(OcrFixtures.PptxWithPicture(2, 2, OcrFixtures.TextPicture(Sentence)));
        PackageExtractor.Extract(ms, ctx);
        Assert.Empty(ctx.Hits);
        Assert.Contains(ctx.Notes, n => n.Contains("not read", StringComparison.Ordinal) && n.Contains("switched off", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Scanner_reads_picture_files_and_counts_them()
    {
        if (Engine() is null)
        {
            return;
        }

        using var t = new TempTree();
        using var outDir = new TempTree();
        t.Bytes(@"photos\whiteboard.png", OcrFixtures.TextPicture(Sentence));
        t.Bytes(@"photos\blank.jpg", OcrFixtures.TextPicture("", format: ImageFormat.Jpeg));
        t.Bytes(@"photos\broken.png", [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 9, 9, 9]);
        t.Bytes(@"docs\scan.pdf", OcrFixtures.ScannedPdf(OcrFixtures.TextPicture(Sentence)));
        t.Bytes(@"docs\deck.pptx", OcrFixtures.PptxWithPicture(2, 2, OcrFixtures.TextPicture(Sentence)));

        var s = await new Scanner(new ScanOptions
        {
            Roots = [t.Root],
            Terms = [new SearchTerm("lorem ipsum")],
            OutputFolder = outDir.Root,
            Ocr = new OcrSettings(),
        }).RunAsync();

        Assert.Equal(ScanPhase.Finished, s.Phase);
        var results = File.ReadAllText(s.ResultsPath);
        Assert.Contains("whiteboard.png", results, StringComparison.Ordinal);
        Assert.Contains("Picture (OCR)", results, StringComparison.Ordinal);
        Assert.Contains("Page 1 (OCR)", results, StringComparison.Ordinal);
        Assert.Contains("Slide 2 picture (OCR)", results, StringComparison.Ordinal);
        Assert.Equal(3, s.FilesWithHits);
        Assert.True(s.PicturesRead >= 4, $"PicturesRead = {s.PicturesRead}");
        Assert.Contains("broken.png", File.ReadAllText(s.SkippedPath), StringComparison.Ordinal);
        Assert.Contains("Windows OCR", File.ReadAllText(s.SummaryPath), StringComparison.Ordinal);
    }
}
