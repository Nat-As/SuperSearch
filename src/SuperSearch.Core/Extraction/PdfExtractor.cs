using SuperSearch.Core.Matching;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;
using UglyToad.PdfPig.Exceptions;

namespace SuperSearch.Core.Extraction;

/// <summary>
/// Searches a PDF's text layer page by page, plus page comments and document properties.
/// Pages with no text (scans) and images on pages are reported as not searched until OCR arrives.
/// </summary>
public static class PdfExtractor
{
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

        using (document)
        {
            var noText = new List<int>();
            var withImages = 0;
            for (var n = 1; n <= document.NumberOfPages; n++)
            {
                ctx.CancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var page = document.GetPage(n);
                    var location = $"Page {n}";
                    var text = ContentOrderTextExtractor.GetText(page);
                    if (ctx.Search(text, location))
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
                        noText.Add(n);
                    }
                    else if (page.GetImages().Any())
                    {
                        withImages++;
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

            if (noText.Count > 0)
            {
                ctx.Note($"{noText.Count} page(s) have no text layer and need OCR, which is not in this version (pages {Abbreviate(noText)})");
            }

            if (withImages > 0)
            {
                ctx.Note($"{withImages} page(s) contain pictures whose text was not searched (OCR is not in this version)");
            }
        }
    }

    private static string Abbreviate(List<int> pages) =>
        pages.Count <= 10 ? string.Join(", ", pages) : string.Join(", ", pages.Take(10)) + $", … ({pages.Count - 10} more)";
}

/// <summary>A file could not be searched for a reason worth showing the user as-is.</summary>
public sealed class ExtractionException(string message) : Exception(message);
