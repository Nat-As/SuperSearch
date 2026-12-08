using SuperSearch.Core.Extraction;
using SuperSearch.Core.Matching;
using SuperSearch.Core.Ocr;
using SuperSearch.Core.Scanning;

namespace SuperSearch.Core.Tests;

/// <summary>
/// The optional Tesseract engine. Runs only where Tesseract is installed (for example
/// `winget install UB-Mannheim.TesseractOCR`); passes without checking elsewhere unless
/// SUPERSEARCH_REQUIRE_TESSERACT=1.
/// </summary>
public class TesseractTests
{
    private const string Sentence = "The quarterly lorem ipsum report covers dolor and consectetur items.";

    private static OcrService? TesseractOnly()
    {
        var service = OcrService.TryCreate(new OcrSettings { UseWindowsOcr = false }, out var status);
        if (service is null && Environment.GetEnvironmentVariable("SUPERSEARCH_REQUIRE_TESSERACT") == "1")
        {
            Assert.Fail("Tesseract is required in this environment but not usable: " + status);
        }

        return service;
    }

    private static SearchContext Context(OcrService ocr, bool allHits = false) =>
        new(new TermSet(new[] { "lorem ipsum", "consectetur" }.Select(t => new SearchTerm(t))), allHits, CancellationToken.None) { Ocr = ocr };

    [Fact]
    public void Standard_install_folders_are_searched_first()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var candidates = TesseractEngine.Candidates(null).ToList();
        Assert.Equal(Path.Combine(local, "Programs", "Tesseract-OCR", "tesseract.exe"), candidates[0]);
        Assert.Contains(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Tesseract-OCR", "tesseract.exe"), candidates);
    }

    [Fact]
    public void A_configured_path_that_does_not_exist_is_reported()
    {
        var engine = TesseractEngine.TryFind(@"C:\does\not\exist\tesseract.exe", null, 1, 30, out var status);
        Assert.Null(engine);
        Assert.Contains("not installed", status, StringComparison.Ordinal);
    }

    [Fact]
    public void Reads_a_picture_and_labels_the_engine()
    {
        if (TesseractOnly() is not { } ocr)
        {
            return;
        }

        Assert.True(ocr.UsesTesseract);
        Assert.False(ocr.UsesWindowsOcr);
        var ctx = Context(ocr, allHits: true);
        Assert.Equal(OcrOutcome.Read, ocr.Search(OcrFixtures.TextPicture(Sentence), ctx, "Picture"));
        Assert.Contains(ctx.Hits, h => h.Term.Text == "lorem ipsum" && h.Location == "Picture (Tesseract OCR)");
        Assert.Contains(ctx.Hits, h => h.Term.Text == "consectetur");
    }

    [Fact]
    public void Reads_scanned_pdf_pages()
    {
        if (TesseractOnly() is not { } ocr)
        {
            return;
        }

        var ctx = Context(ocr);
        using var ms = new MemoryStream(OcrFixtures.ScannedPdf(OcrFixtures.TextPicture("cover page"), OcrFixtures.TextPicture(Sentence)));
        PdfExtractor.Extract(ms, ctx);
        Assert.Equal("Page 2 (Tesseract OCR)", Assert.Single(ctx.Hits).Location);
    }

    [Fact]
    public void Language_that_is_not_installed_is_reported()
    {
        if (TesseractOnly() is null)
        {
            return;
        }

        Assert.Null(OcrService.TryCreate(new OcrSettings { UseWindowsOcr = false, TesseractLanguages = "xyz" }, out var status));
        Assert.Contains("xyz", status, StringComparison.Ordinal);
    }

    [Fact]
    public void Both_engines_are_described_when_installed()
    {
        var both = OcrService.TryCreate(new OcrSettings(), out var status);
        if (both is null || !both.UsesTesseract || !both.UsesWindowsOcr)
        {
            return;
        }

        Assert.Contains("Windows OCR", status, StringComparison.Ordinal);
        Assert.Contains("Tesseract", status, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Stopping_a_search_stops_tesseract()
    {
        if (TesseractOnly() is null)
        {
            return;
        }

        using var t = new TempTree();
        using var outDir = new TempTree();
        for (var i = 0; i < 40; i++)
        {
            t.Bytes($@"scans\page{i}.png", OcrFixtures.TextPicture(Sentence.Replace("lorem ipsum", "nothing", StringComparison.Ordinal), width: 2400, height: 1600));
        }

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        var s = await new Scanner(new ScanOptions
        {
            Roots = [t.Root],
            Terms = [new SearchTerm("lorem ipsum")],
            OutputFolder = outDir.Root,
            Ocr = new OcrSettings { UseWindowsOcr = false },
        }).RunAsync(cts.Token);
        Assert.Equal(ScanPhase.Stopped, s.Phase);
        await Task.Delay(500);
        Assert.DoesNotContain(System.Diagnostics.Process.GetProcessesByName("tesseract"), p => p.StartTime > DateTime.Now.AddMinutes(-2));
    }
}
