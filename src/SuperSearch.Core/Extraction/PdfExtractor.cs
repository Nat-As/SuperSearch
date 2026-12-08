using SuperSearch.Core.Matching;
using SuperSearch.Core.Ocr;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;
using UglyToad.PdfPig.Exceptions;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace SuperSearch.Core.Extraction;

/// <summary>
/// Searches a PDF in two passes so cheap work comes first:
/// 1. the text layer of every page, plus page comments and document properties (PdfPig);
/// 2. OCR of pages that have no text layer (scans) or contain pictures: the page is rendered with
///    the PDF renderer built into Windows (Windows.Data.Pdf) at 300 DPI and read by OCR.
/// </summary>
public static class PdfExtractor
{
    private const double RenderDpi = 300;
    private const int MaxRenderPixels = 7000;

    public static void Extract(Stream stream, SearchContext ctx)
    {
        PdfDocument document;
        try
        {
            document = PdfDocument.Open(stream, new ParsingOptions { UseLenientParsing = true, SkipMissingFonts = true });
        }
        catch (PdfDocumentEncryptedException)
        {
            throw new ExtractionException("password-protected PDF");
        }

        var noText = new List<int>();
        var withPictures = new List<int>();
        using (document)
        {
            for (var n = 1; n <= document.NumberOfPages; n++)
            {
                ctx.CancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var page = document.GetPage(n);
                    var location = $"Page {n}";
                    if (ctx.Search(ContentOrderTextExtractor.GetText(page), location))
                    {
                        return;
                    }

                    // Some PDFs position every glyph individually; the raw letter stream can catch what layout analysis splits.
                    if (ctx.Search(page.Text, location))
                    {
                        return;
                    }

                    foreach (var annotation in page.GetAnnotations())
                    {
                        if (ctx.Search(annotation.Content, $"Page {n} comment"))
                        {
                            return;
                        }
                    }

                    if (page.Letters.Count == 0)
                    {
                        noText.Add(n); // scanned page, or text drawn as shapes
                    }
                    else if (page.GetImages().Any())
                    {
                        withPictures.Add(n);
                    }
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    ctx.Note($"page {n} could not be read ({e.Message})");
                }
            }

            var info = document.Information;
            var properties = string.Join('\n', new[] { info.Title, info.Subject, info.Keywords, info.Author }.Where(s => !string.IsNullOrEmpty(s)));
            if (ctx.Search(properties, "Document properties"))
            {
                return;
            }
        }

        var toRead = noText.Concat(withPictures).Order().ToList();
        if (toRead.Count == 0)
        {
            return;
        }

        if (ctx.Ocr is null)
        {
            if (noText.Count > 0)
            {
                ctx.Note($"{noText.Count} page(s) have no text layer and were not read: {ctx.OcrUnavailableReason} (pages {Abbreviate(noText)})");
            }

            if (withPictures.Count > 0)
            {
                ctx.Note($"{withPictures.Count} page(s) contain pictures whose text was not read: {ctx.OcrUnavailableReason}");
            }

            return;
        }

        ReadPagesWithOcr(stream, toRead, ctx);
    }

    private static void ReadPagesWithOcr(Stream stream, List<int> pages, SearchContext ctx)
    {
        Windows.Data.Pdf.PdfDocument pdf;
        try
        {
            stream.Position = 0;
            pdf = Windows.Data.Pdf.PdfDocument.LoadFromStreamAsync(stream.AsRandomAccessStream()).AsTask(ctx.CancellationToken).GetAwaiter().GetResult();
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            ctx.Note($"{pages.Count} page(s) needing OCR could not be rendered ({e.Message})");
            return;
        }

        var failed = new List<int>();
        foreach (var n in pages)
        {
            ctx.CancellationToken.ThrowIfCancellationRequested();
            try
            {
                using var page = pdf.GetPage((uint)(n - 1));
                var scale = RenderDpi / 96.0; // page.Size is in 1/96 inch
                scale = Math.Min(scale, Math.Min(MaxRenderPixels / page.Size.Width, MaxRenderPixels / page.Size.Height));
                using var image = new InMemoryRandomAccessStream();
                page.RenderToStreamAsync(image, new Windows.Data.Pdf.PdfPageRenderOptions
                {
                    DestinationWidth = (uint)Math.Max(1, page.Size.Width * scale),
                    DestinationHeight = (uint)Math.Max(1, page.Size.Height * scale),
                    BitmapEncoderId = BitmapEncoder.BmpEncoderId,
                }).AsTask(ctx.CancellationToken).GetAwaiter().GetResult();
                image.Seek(0);
                if (ctx.Ocr!.Search(image, ctx, $"Page {n}") is OcrOutcome.Failed or OcrOutcome.Unsupported)
                {
                    failed.Add(n);
                }
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                failed.Add(n);
            }

            if (ctx.Done)
            {
                return;
            }
        }

        if (failed.Count > 0)
        {
            ctx.Note($"OCR could not read {failed.Count} page(s) (pages {Abbreviate(failed)})");
        }
    }

    private static string Abbreviate(List<int> pages) =>
        pages.Count <= 10 ? string.Join(", ", pages) : string.Join(", ", pages.Take(10)) + $", … ({pages.Count - 10} more)";
}

/// <summary>A file could not be searched for a reason worth showing the user as-is.</summary>
public sealed class ExtractionException(string message) : Exception(message);
