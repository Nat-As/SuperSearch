using System.Buffers.Binary;
using System.Text;

namespace SuperSearch.Core.Mail;

/// <summary>Decompresses Outlook's compressed RTF (PR_RTF_COMPRESSED, [MS-OXRTFCP] "LZFu"/"MELA").</summary>
public static class CompressedRtf
{
    private const uint Compressed = 0x75465A4C;   // "LZFu"
    private const uint Uncompressed = 0x414C454D; // "MELA"

    private static readonly byte[] Prebuffer = Encoding.ASCII.GetBytes(
        @"{\rtf1\ansi\mac\deff0\deftab720{\fonttbl;}{\f0\fnil \froman \fswiss \fmodern \fscript \fdecor MS Sans SerifSymbolArialTimes New RomanCourier{\colortbl\red0\green0\blue0" +
        "\r\n" + @"\par \pard\plain\f0\fs20\b\i\u\tab\tx");

    public static byte[] Decompress(byte[] data)
    {
        if (data.Length < 16)
        {
            throw new InvalidDataException("compressed RTF header is too short");
        }

        var compressedSize = BinaryPrimitives.ReadInt32LittleEndian(data);
        var rawSize = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(4));
        var type = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(8));
        var end = Math.Min(data.Length, compressedSize + 4);
        if (type == Uncompressed)
        {
            return data.AsSpan(16, Math.Max(0, Math.Min(rawSize, data.Length - 16))).ToArray();
        }

        if (type != Compressed)
        {
            throw new InvalidDataException("unknown compressed RTF type");
        }

        var dictionary = new byte[4096];
        Prebuffer.CopyTo(dictionary, 0);
        var write = Prebuffer.Length;
        var output = new List<byte>(Math.Max(0, rawSize));
        var pos = 16;
        while (pos < end)
        {
            var control = data[pos++];
            for (var bit = 0; bit < 8 && pos < end; bit++)
            {
                if ((control & (1 << bit)) == 0)
                {
                    var literal = data[pos++];
                    output.Add(literal);
                    dictionary[write] = literal;
                    write = (write + 1) % 4096;
                    continue;
                }

                if (pos + 1 >= end)
                {
                    return [.. output];
                }

                var reference = (data[pos] << 8) | data[pos + 1];
                pos += 2;
                var offset = reference >> 4;
                var length = (reference & 0xF) + 2;
                if (offset == write)
                {
                    return [.. output]; // end marker
                }

                for (var i = 0; i < length; i++)
                {
                    var b = dictionary[(offset + i) % 4096];
                    output.Add(b);
                    dictionary[write] = b;
                    write = (write + 1) % 4096;
                }
            }
        }

        return [.. output];
    }
}

/// <summary>
/// Extracts readable text from RTF: skips font/colour/style tables, pictures and ignorable destinations
/// (including the HTML tags of Outlook's HTML-in-RTF bodies), decodes \'hh and \uN characters.
/// </summary>
public static class RtfText
{
    private static readonly HashSet<string> SkippedDestinations = new(StringComparer.Ordinal)
    {
        "fonttbl", "colortbl", "stylesheet", "info", "pict", "object", "themedata", "colorschememapping",
        "latentstyles", "datastore", "xmlnstbl", "listtable", "listoverridetable", "rsidtbl", "generator",
        "mmathPr", "filetbl", "revtbl", "pgdsctbl", "fldinst", "bkmkstart", "bkmkend", "objdata",
    };

    public static string ToText(byte[] rtf)
    {
        var text = new StringBuilder();
        var pending = new List<byte>(); // single bytes waiting to be decoded with the document code page
        var encoding = OutlookMessage.GetEncoding(1252);
        var stack = new Stack<(bool Skip, int UnicodeSkip)>();
        var skip = false;
        var unicodeSkip = 1;
        var skipChars = 0;

        void Flush()
        {
            if (pending.Count > 0)
            {
                text.Append(encoding.GetString(pending.ToArray()));
                pending.Clear();
            }
        }

        void Emit(string s)
        {
            Flush();
            if (!skip)
            {
                text.Append(s);
            }
        }

        for (var i = 0; i < rtf.Length; i++)
        {
            var c = rtf[i];
            switch (c)
            {
                case (byte)'{':
                    Flush();
                    stack.Push((skip, unicodeSkip));
                    break;
                case (byte)'}':
                    Flush();
                    if (stack.Count > 0)
                    {
                        (skip, unicodeSkip) = stack.Pop();
                    }

                    break;
                case (byte)'\r' or (byte)'\n':
                    break;
                case (byte)'\\' when i + 1 < rtf.Length:
                    var next = rtf[++i];
                    if (next == '\'' && i + 2 < rtf.Length)
                    {
                        var hex = Encoding.ASCII.GetString(rtf, i + 1, 2);
                        i += 2;
                        if (skipChars > 0)
                        {
                            skipChars--;
                        }
                        else if (!skip && byte.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out var b))
                        {
                            pending.Add(b);
                        }
                    }
                    else if (next == '*')
                    {
                        skip = true; // ignorable destination (includes \*\htmltag in HTML-in-RTF bodies)
                    }
                    else if (char.IsAsciiLetter((char)next))
                    {
                        var start = i;
                        while (i < rtf.Length && char.IsAsciiLetter((char)rtf[i]))
                        {
                            i++;
                        }

                        var word = Encoding.ASCII.GetString(rtf, start, i - start);
                        var paramStart = i;
                        if (i < rtf.Length && (rtf[i] == '-' || char.IsAsciiDigit((char)rtf[i])))
                        {
                            i++;
                            while (i < rtf.Length && char.IsAsciiDigit((char)rtf[i]))
                            {
                                i++;
                            }
                        }

                        int? param = i > paramStart && int.TryParse(Encoding.ASCII.GetString(rtf, paramStart, i - paramStart), out var p) ? p : null;
                        if (i >= rtf.Length || rtf[i] != ' ')
                        {
                            i--; // the delimiter is not part of the control word
                        }

                        switch (word)
                        {
                            case "par" or "line" or "row" or "sect" or "page":
                                Emit("\n");
                                break;
                            case "cell" or "tab":
                                Emit("\t");
                                break;
                            case "ansicpg" when param is { } codepage:
                                Flush();
                                encoding = OutlookMessage.GetEncoding(codepage);
                                break;
                            case "uc" when param is { } n:
                                unicodeSkip = n;
                                break;
                            case "u" when param is { } code:
                                Emit(((char)(code < 0 ? code + 65536 : code)).ToString());
                                skipChars = unicodeSkip;
                                break;
                            case "emdash":
                                Emit("—");
                                break;
                            case "endash":
                                Emit("–");
                                break;
                            case "bullet":
                                Emit("•");
                                break;
                            case "lquote" or "rquote":
                                Emit("'");
                                break;
                            case "ldblquote" or "rdblquote":
                                Emit("\"");
                                break;
                            default:
                                if (SkippedDestinations.Contains(word))
                                {
                                    skip = true;
                                }

                                break;
                        }
                    }
                    else
                    {
                        switch (next)
                        {
                            case (byte)'\\' or (byte)'{' or (byte)'}':
                                Emit(((char)next).ToString());
                                break;
                            case (byte)'~':
                                Emit(" ");
                                break;
                        }
                    }

                    break;
                default:
                    if (skipChars > 0)
                    {
                        skipChars--;
                    }
                    else if (!skip)
                    {
                        pending.Add(c);
                    }

                    break;
            }
        }

        Flush();
        return text.ToString();
    }
}
