using System.Text;
using System.Text.Unicode;

namespace SuperSearch.Core.Extraction;

/// <summary>Guesses the encoding of a text file: BOM, then UTF-16 without BOM, then UTF-8, then Windows-1252.</summary>
public static class TextDecoding
{
    static TextDecoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public static Encoding Windows1252 { get; } = GetWindows1252();

    public static Encoding Detect(ReadOnlySpan<byte> head)
    {
        if (head.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
        {
            return Encoding.UTF8;
        }

        if (head.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE, 0x00, 0x00]))
        {
            return Encoding.UTF32;
        }

        if (head.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE]))
        {
            return Encoding.Unicode;
        }

        if (head.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF]))
        {
            return Encoding.BigEndianUnicode;
        }

        var utf16 = DetectUtf16WithoutBom(head);
        if (utf16 is not null)
        {
            return utf16;
        }

        return IsValidUtf8Prefix(head) ? Encoding.UTF8 : Windows1252;
    }

    /// <summary>True when the bytes look like text in some encoding we can decode (no stray NULs or control bytes).</summary>
    public static bool LooksLikeText(ReadOnlySpan<byte> head)
    {
        if (head.IsEmpty)
        {
            return true;
        }

        if (head.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]) || head.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE]) || head.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF]))
        {
            return true;
        }

        if (DetectUtf16WithoutBom(head) is not null)
        {
            return true;
        }

        var control = 0;
        foreach (var b in head)
        {
            if (b == 0)
            {
                return false;
            }

            if (b < 0x20 && b is not ((byte)'\t' or (byte)'\n' or (byte)'\r' or 0x0C or 0x1A or 0x1B))
            {
                control++;
            }
        }

        return control <= head.Length / 100;
    }

    private static Encoding? DetectUtf16WithoutBom(ReadOnlySpan<byte> head)
    {
        if (head.Length < 16)
        {
            return null;
        }

        int evenZeros = 0, oddZeros = 0;
        var n = head.Length & ~1;
        for (var i = 0; i < n; i += 2)
        {
            if (head[i] == 0)
            {
                evenZeros++;
            }

            if (head[i + 1] == 0)
            {
                oddZeros++;
            }
        }

        var pairs = n / 2;
        if (oddZeros > pairs * 0.4 && evenZeros < pairs * 0.05)
        {
            return Encoding.Unicode;
        }

        if (evenZeros > pairs * 0.4 && oddZeros < pairs * 0.05)
        {
            return Encoding.BigEndianUnicode;
        }

        return null;
    }

    private static bool IsValidUtf8Prefix(ReadOnlySpan<byte> head)
    {
        if (Utf8.IsValid(head))
        {
            return true;
        }

        // The sample may end in the middle of a multi-byte character: allow up to 3 trailing bytes to be cut off.
        for (var cut = 1; cut <= 3 && cut < head.Length; cut++)
        {
            if (Utf8.IsValid(head[..^cut]))
            {
                return true;
            }
        }

        return false;
    }

    private static Encoding GetWindows1252()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(1252);
    }
}
