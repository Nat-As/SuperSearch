using SuperSearch.Core.Matching;

namespace SuperSearch.Core.Extraction;

/// <summary>Searches a plain-text file in overlapping blocks, reporting the line number of each hit.</summary>
public static class TextExtractor
{
    private const int BlockChars = 1 << 20;

    public static void Extract(Stream stream, ReadOnlySpan<byte> head, SearchContext ctx)
    {
        var encoding = TextDecoding.Detect(head);
        using var reader = new StreamReader(stream, encoding, detectEncodingFromByteOrderMarks: true, bufferSize: 1 << 16, leaveOpen: true);
        var buffer = new char[BlockChars];
        var carry = string.Empty;
        long lineAtStart = 1; // line number of the first character of the current search window

        while (true)
        {
            var read = reader.ReadBlock(buffer, 0, buffer.Length);
            if (read == 0)
            {
                return;
            }

            var window = string.Concat(carry, new string(buffer, 0, read));
            var startLine = lineAtStart;
            if (ctx.Search(window, i => $"Line {startLine + window.AsSpan(0, i).Count('\n')}"))
            {
                return;
            }

            var keep = Math.Min(ctx.Terms.Overlap, window.Length);
            carry = window[^keep..];
            lineAtStart += window.AsSpan(0, window.Length - keep).Count('\n');
        }
    }
}
