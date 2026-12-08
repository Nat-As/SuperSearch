using SuperSearch.Core.Matching;
using SuperSearch.Core.Ocr;

namespace SuperSearch.Core.Extraction;

/// <summary>
/// Decides how to read some content (a file on disk, or an email attachment in memory) and searches it.
/// Classification is by content first and name second.
/// </summary>
public static class ContentSearcher
{
    /// <summary>Containers inside containers (attachments of attached emails, ...) are followed this deep.</summary>
    public const int MaxDepth = 4;

    private const long MaxPictureBytes = 512L * 1024 * 1024;

    /// <summary>Searches a seekable, readable stream. Returns null when the content was searched, or the reason it was not.</summary>
    public static string? Search(Stream stream, string name, SearchContext ctx, int depth = 0)
    {
        var ext = Path.GetExtension(name).ToLowerInvariant();
        var headBuffer = new byte[FileClassifier.HeadSize];
        stream.Position = 0;
        var headLength = stream.ReadAtLeast(headBuffer, headBuffer.Length, throwOnEndOfStream: false);
        var head = headBuffer.AsSpan(0, headLength);
        stream.Position = 0;

        if (head.StartsWith("!BDN"u8))
        {
            return "Outlook data file (.pst/.ost) is not supported in this version";
        }

        var kind = FileClassifier.Classify(ext, head);
        switch (kind)
        {
            case FileKind.Text when EmailExtractor.IsEmail(ext, head):
                EmailExtractor.SearchEml(stream, ctx, depth);
                return null;
            case FileKind.Text:
                if (ext is ".mht" or ".mhtml")
                {
                    ctx.Note("web archive searched as raw text: encoded parts are not decoded");
                }

                TextExtractor.Extract(stream, head, ctx);
                return null;
            case FileKind.ZipPackage:
                return PackageExtractor.Extract(stream, ctx) == PackageExtractor.Result.NotADocument
                    ? "zip archive (contents not searched in this version)"
                    : null;
            case FileKind.Pdf:
                PdfExtractor.Extract(stream, ctx);
                return null;
            case FileKind.Image:
                return SearchPicture(stream, ext, ctx);
            case FileKind.OleCompound when ext is ".msg" or ".oft" || EmailExtractor.IsOutlookMessage(stream):
                EmailExtractor.SearchMsg(stream, ctx, depth);
                return null;
            case FileKind.OleCompound:
                return ext switch
                {
                    ".doc" or ".dot" => "legacy Word .doc (not supported in this version)",
                    ".xls" or ".xlt" => "legacy Excel .xls (not supported in this version)",
                    ".ppt" or ".pps" or ".pot" => "legacy PowerPoint .ppt (not supported in this version)",
                    ".docx" or ".xlsx" or ".pptx" or ".docm" or ".xlsm" or ".pptm" => "password-protected Office file",
                    _ => "legacy Office/compound file (not supported in this version)",
                };
            case FileKind.Archive:
                return "compressed archive (contents not searched in this version)";
            default:
                return $"binary file type not supported ({(ext.Length > 0 ? ext : "no extension")})";
        }
    }

    /// <summary>Searches content that is already in memory, such as an email attachment.</summary>
    public static string? Search(byte[] content, string name, SearchContext ctx, int depth)
    {
        if (depth > MaxDepth)
        {
            return "nested too deeply to search";
        }

        using var stream = new MemoryStream(content, writable: false);
        return Search(stream, name, ctx, depth);
    }

    /// <summary>Reads a picture with OCR. Returns null when read, or why it was not.</summary>
    private static string? SearchPicture(Stream stream, string ext, SearchContext ctx)
    {
        if (ctx.Ocr is null)
        {
            return "picture not read: " + ctx.OcrUnavailableReason;
        }

        if (stream.Length > MaxPictureBytes)
        {
            return "picture too large to read with OCR";
        }

        stream.Position = 0;
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return ctx.Ocr.Search(bytes, ctx, "Picture") switch
        {
            OcrOutcome.Unsupported => $"picture format Windows cannot decode ({(ext.Length > 0 ? ext : "no extension")})",
            OcrOutcome.Failed => throw new ExtractionException("OCR failed or took too long"),
            _ => null,
        };
    }
}
