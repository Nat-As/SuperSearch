namespace SuperSearch.Core.Extraction;

public enum FileKind
{
    Text,
    ZipPackage,
    Pdf,
    Image,
    OleCompound,
    Archive,
    Binary,
}

/// <summary>
/// Decides how to read a file from its first bytes first and its extension second, so mis-named
/// files (a PDF saved as .dat, a .docx renamed .zip, a text file with an odd extension) are still
/// searched properly.
/// </summary>
public static class FileClassifier
{
    public const int HeadSize = 8192;

    public static readonly IReadOnlySet<string> TextExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".csv", ".tsv", ".log", ".ini", ".cfg", ".conf", ".config", ".json", ".xml", ".yaml", ".yml",
        ".md", ".rst", ".html", ".htm", ".xhtml", ".css", ".js", ".ts", ".py", ".cs", ".cpp", ".c", ".h", ".hpp",
        ".java", ".sh", ".bat", ".cmd", ".ps1", ".psm1", ".sql", ".properties", ".svg", ".sln", ".csproj", ".vb",
        ".vbs", ".rtf", ".eml", ".mht", ".mhtml", ".tex", ".srt", ".vtt", ".reg", ".inf",
    };

    public static readonly IReadOnlySet<string> ImageExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".jpe", ".jfif", ".bmp", ".dib", ".gif", ".tif", ".tiff", ".webp", ".jp2",
        ".heic", ".heif", ".ico", ".pbm", ".pgm", ".ppm", ".emf", ".wmf",
    };

    public static FileKind Classify(string extension, ReadOnlySpan<byte> head)
    {
        if (head.StartsWith("PK\x03\x04"u8) || head.StartsWith("PK\x05\x06"u8))
        {
            return FileKind.ZipPackage; // Office Open XML, OpenDocument, or a plain archive: the extractor decides.
        }

        if (head[..Math.Min(head.Length, 1024)].IndexOf("%PDF-"u8) >= 0)
        {
            return FileKind.Pdf;
        }

        if (head.StartsWith((ReadOnlySpan<byte>)[0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1]))
        {
            return FileKind.OleCompound;
        }

        if (IsImage(head))
        {
            return FileKind.Image;
        }

        if (IsArchive(head))
        {
            return FileKind.Archive;
        }

        if (TextDecoding.LooksLikeText(head))
        {
            return FileKind.Text;
        }

        // Known text types with an odd byte here and there (for example .rtf with embedded binary) are still read as text.
        if (TextExtensions.Contains(extension))
        {
            return FileKind.Text;
        }

        return ImageExtensions.Contains(extension) ? FileKind.Image : FileKind.Binary;
    }

    private static bool IsImage(ReadOnlySpan<byte> h) =>
        h.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47]) ||                       // PNG
        h.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]) ||                             // JPEG
        h.StartsWith("GIF8"u8) ||                                       // GIF
        h.StartsWith("BM"u8) && h.Length > 14 && h[6] == 0 && h[7] == 0 && h[8] == 0 && h[9] == 0 || // BMP (reserved bytes are zero)
        h.StartsWith((ReadOnlySpan<byte>)[0x49, 0x49, 0x2A, 0x00]) || h.StartsWith((ReadOnlySpan<byte>)[0x4D, 0x4D, 0x00, 0x2A]) || // TIFF
        h.Length >= 12 && h.StartsWith("RIFF"u8) && h[8..12].SequenceEqual("WEBP"u8) ||
        h.StartsWith((ReadOnlySpan<byte>)[0x00, 0x00, 0x00, 0x0C, 0x6A, 0x50, 0x20, 0x20]) || // JPEG 2000
        h.Length >= 12 && h[4..8].SequenceEqual("ftyp"u8) && (h[8..12].SequenceEqual("heic"u8) || h[8..12].SequenceEqual("heix"u8) || h[8..12].SequenceEqual("mif1"u8));

    private static bool IsArchive(ReadOnlySpan<byte> h) =>
        h.StartsWith((ReadOnlySpan<byte>)[0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C]) || // 7z
        h.StartsWith("Rar!"u8) ||
        h.StartsWith((ReadOnlySpan<byte>)[0x1F, 0x8B]) ||                         // gzip
        h.StartsWith("BZh"u8) ||
        h.StartsWith((ReadOnlySpan<byte>)[0xFD, 0x37, 0x7A, 0x58, 0x5A, 0x00]) || // xz
        h.StartsWith("MSCF"u8) ||                             // cab
        h.Length > 262 && h[257..262].SequenceEqual("ustar"u8);
}
