using System.Text;
using System.Text.RegularExpressions;
using SuperSearch.Core.Extraction;

namespace SuperSearch.Core.Mail;

/// <summary>A decoded attachment (or attached email) of an internet mail message.</summary>
public sealed record MimeAttachment(string Name, byte[] Data);

/// <summary>
/// A small, forgiving MIME reader (RFC 5322/2045-2047/2231) for <c>.eml</c> files: headers (folded and
/// encoded-word), multipart nesting, base64 and quoted-printable, character sets, attached messages.
/// It extracts only what searching needs: subject, readable body text and attachments.
/// </summary>
public sealed partial class MimeMessage
{
    private const int MaxDepth = 20;

    public string? Subject { get; private set; }

    /// <summary>Plain-text bodies (and HTML bodies converted to text), in message order.</summary>
    public List<string> BodyTexts { get; } = [];

    public List<MimeAttachment> Attachments { get; } = [];

    public static MimeMessage Parse(byte[] data)
    {
        var message = new MimeMessage();
        var root = ParseEntity(data, 0, data.Length);
        message.Subject = root.Headers.TryGetValue("subject", out var subject) ? DecodeHeader(subject) : null;
        message.Collect(root, 0);
        if (message.BodyTexts.Count == 0)
        {
            // No text part found at all: keep any HTML that was skipped as an alternative.
            foreach (var html in message._htmlFallback)
            {
                message.BodyTexts.Add(html);
            }
        }

        return message;
    }

    private readonly List<string> _htmlFallback = [];

    private void Collect(Entity entity, int depth)
    {
        if (depth > MaxDepth)
        {
            return;
        }

        var (type, parameters) = entity.ContentType;
        if (type.StartsWith("multipart/", StringComparison.Ordinal) && parameters.TryGetValue("boundary", out var boundary))
        {
            var parts = SplitMultipart(entity.Data, entity.BodyStart, entity.End, boundary);
            if (type == "multipart/alternative")
            {
                // Same content in several formats: use plain text when there is one, else the richest.
                var plain = parts.FirstOrDefault(p => p.ContentType.Type == "text/plain" && !p.IsAttachment);
                if (plain is not null)
                {
                    Collect(plain, depth + 1);
                    foreach (var other in parts.Where(p => p != plain && p.ContentType.Type != "text/html"))
                    {
                        Collect(other, depth + 1); // e.g. multipart/related with inline pictures
                    }

                    return;
                }
            }

            foreach (var part in parts)
            {
                Collect(part, depth + 1);
            }

            return;
        }

        var name = entity.FileName;
        if (!entity.IsAttachment && type is "text/plain" or "text/html" or "text/enriched" or "")
        {
            var text = DecodeText(entity.DecodedBody(), parameters.GetValueOrDefault("charset"));
            BodyTexts.Add(type == "text/html" ? HtmlText.ToText(text) : text);
            return;
        }

        if (type == "message/rfc822")
        {
            Attachments.Add(new MimeAttachment(name ?? "attached email.eml", entity.DecodedBody()));
            return;
        }

        var body = entity.DecodedBody();
        if (body.Length > 0)
        {
            Attachments.Add(new MimeAttachment(name ?? DefaultName(type), body));
        }
    }

    private static string DefaultName(string type) => type switch
    {
        "image/png" => "picture.png",
        "image/jpeg" or "image/jpg" => "picture.jpg",
        "image/gif" => "picture.gif",
        "application/pdf" => "document.pdf",
        _ => "attachment",
    };

    // ------------------------------------------------------------------ entities

    private sealed class Entity
    {
        public required byte[] Data { get; init; }

        public required int BodyStart { get; init; }

        public required int End { get; init; }

        public required Dictionary<string, string> Headers { get; init; }

        public (string Type, Dictionary<string, string> Parameters) ContentType =>
            Headers.TryGetValue("content-type", out var value) ? ParseParameters(value) : ("text/plain", new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));

        public bool IsAttachment =>
            (Headers.TryGetValue("content-disposition", out var d) && d.TrimStart().StartsWith("attachment", StringComparison.OrdinalIgnoreCase))
            || FileName is not null;

        public string? FileName
        {
            get
            {
                var fromDisposition = Headers.TryGetValue("content-disposition", out var d) ? ParseParameters(d).Parameters.GetValueOrDefault("filename") : null;
                var fromType = ContentType.Parameters.GetValueOrDefault("name");
                var name = fromDisposition ?? fromType;
                return string.IsNullOrWhiteSpace(name) ? null : DecodeHeader(name).Trim();
            }
        }

        public byte[] DecodedBody()
        {
            var raw = Data.AsSpan(BodyStart, End - BodyStart);
            var encoding = Headers.GetValueOrDefault("content-transfer-encoding")?.Trim().ToLowerInvariant();
            return encoding switch
            {
                "base64" => DecodeBase64(raw),
                "quoted-printable" => DecodeQuotedPrintable(raw),
                _ => raw.ToArray(),
            };
        }
    }

    private static Entity ParseEntity(byte[] data, int start, int end)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var pos = start;
        string? lastName = null;
        while (pos < end)
        {
            var lineEnd = IndexOfLineEnd(data, pos, end);
            var line = DecodeHeaderBytes(data.AsSpan(pos, lineEnd - pos));
            pos = SkipLineEnd(data, lineEnd, end);
            if (line.Length == 0)
            {
                break; // blank line: end of headers
            }

            if ((line[0] == ' ' || line[0] == '\t') && lastName is not null)
            {
                headers[lastName] += " " + line.Trim(); // folded header
                continue;
            }

            var colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0)
            {
                continue;
            }

            lastName = line[..colon].Trim();
            if (!headers.ContainsKey(lastName))
            {
                headers[lastName] = line[(colon + 1)..].Trim();
            }
            else
            {
                lastName = null; // keep the first occurrence of repeated headers
            }
        }

        return new Entity { Data = data, BodyStart = Math.Min(pos, end), End = end, Headers = headers };
    }

    private static List<Entity> SplitMultipart(byte[] data, int start, int end, string boundary)
    {
        var delimiter = Encoding.ASCII.GetBytes("--" + boundary);
        var parts = new List<Entity>();
        var partStart = -1;
        var pos = start;
        while (pos < end)
        {
            var lineEnd = IndexOfLineEnd(data, pos, end);
            var line = data.AsSpan(pos, lineEnd - pos);
            if (line.StartsWith(delimiter))
            {
                if (partStart >= 0)
                {
                    // The line break before the delimiter belongs to the delimiter.
                    var partEnd = pos;
                    if (partEnd > partStart && data[partEnd - 1] == '\n')
                    {
                        partEnd--;
                    }

                    if (partEnd > partStart && data[partEnd - 1] == '\r')
                    {
                        partEnd--;
                    }

                    parts.Add(ParseEntity(data, partStart, partEnd));
                }

                var rest = line[delimiter.Length..];
                if (rest.StartsWith("--"u8))
                {
                    return parts; // closing delimiter
                }

                partStart = SkipLineEnd(data, lineEnd, end);
            }

            pos = SkipLineEnd(data, lineEnd, end);
        }

        if (partStart >= 0 && partStart < end)
        {
            parts.Add(ParseEntity(data, partStart, end)); // missing closing delimiter
        }

        return parts;
    }

    private static int IndexOfLineEnd(byte[] data, int pos, int end)
    {
        var i = data.AsSpan(pos, end - pos).IndexOfAny((byte)'\r', (byte)'\n');
        return i < 0 ? end : pos + i;
    }

    /// <summary>
    /// Skips one line break: CRLF, LF, a lone CR, or a run of CRs before a LF ("\r\r\n", found in mail that
    /// was converted twice), which must not be read as an empty line (it would end the headers early).
    /// </summary>
    private static int SkipLineEnd(byte[] data, int lineEnd, int end)
    {
        var i = lineEnd;
        while (i < end && data[i] == '\r')
        {
            i++;
        }

        if (i < end && data[i] == '\n')
        {
            return i + 1;
        }

        return i > lineEnd ? lineEnd + 1 : lineEnd; // CRs without a LF: each one is a line break
    }
    // ------------------------------------------------------------------ decoding

    /// <summary>Header bytes: UTF-8 when valid (RFC 6532), otherwise Latin-1.</summary>
    private static string DecodeHeaderBytes(ReadOnlySpan<byte> bytes) =>
        System.Text.Unicode.Utf8.IsValid(bytes) ? Encoding.UTF8.GetString(bytes) : Encoding.Latin1.GetString(bytes);

    private static (string Type, Dictionary<string, string> Parameters) ParseParameters(string value)
    {
        var parameters = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var pieces = SplitParameters(value);
        var type = pieces.Count > 0 ? pieces[0].Trim().ToLowerInvariant() : "";
        var continued = new SortedDictionary<int, (string Value, bool Encoded)>();
        string? continuedName = null;
        foreach (var piece in pieces.Skip(1))
        {
            var eq = piece.IndexOf('=', StringComparison.Ordinal);
            if (eq <= 0)
            {
                continue;
            }

            var name = piece[..eq].Trim();
            var val = piece[(eq + 1)..].Trim();
            if (val.Length >= 2 && val[0] == '"' && val[^1] == '"')
            {
                val = val[1..^1].Replace("\\\"", "\"", StringComparison.Ordinal);
            }

            // RFC 2231: a trailing * marks a charset'lang'%XX-encoded value; *0, *1, ... are continuations.
            var encoded = name.EndsWith('*');
            var core = encoded ? name[..^1] : name;
            var continuation = Rfc2231Continuation().Match(core);
            if (continuation.Success)
            {
                continuedName = continuation.Groups[1].Value;
                continued[int.Parse(continuation.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture)] = (val, encoded);
                continue;
            }

            if (encoded)
            {
                parameters[core] = DecodeRfc2231(val);
                continue;
            }
            parameters[name] = val;
        }

        if (continuedName is not null)
        {
            var joined = new StringBuilder();
            string? charset = null;
            foreach (var (index, (val, encoded)) in continued)
            {
                if (encoded)
                {
                    var v = val;
                    if (index == 0 && v.Count(ch => ch == '\'') >= 2)
                    {
                        var first = v.IndexOf('\'', StringComparison.Ordinal);
                        var second = v.IndexOf('\'', first + 1);
                        charset = v[..first];
                        v = v[(second + 1)..];
                    }

                    joined.Append(PercentDecode(v, charset));
                }
                else
                {
                    joined.Append(val);
                }
            }

            parameters[continuedName] = joined.ToString();
        }

        return (type, parameters);
    }

    [GeneratedRegex(@"^(.+)\*(\d+)$")]
    private static partial Regex Rfc2231Continuation();

    private static List<string> SplitParameters(string value)
    {
        var parts = new List<string>();
        var current = new StringBuilder();
        var quoted = false;
        foreach (var ch in value)
        {
            if (ch == '"')
            {
                quoted = !quoted;
            }

            if (ch == ';' && !quoted)
            {
                parts.Add(current.ToString());
                current.Clear();
            }
            else
            {
                current.Append(ch);
            }
        }

        parts.Add(current.ToString());
        return parts;
    }

    private static string DecodeRfc2231(string value)
    {
        var first = value.IndexOf('\'', StringComparison.Ordinal);
        var second = first < 0 ? -1 : value.IndexOf('\'', first + 1);
        return second < 0 ? PercentDecode(value, null) : PercentDecode(value[(second + 1)..], value[..first]);
    }

    private static string PercentDecode(string value, string? charset)
    {
        var bytes = new List<byte>();
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] == '%' && i + 2 < value.Length && byte.TryParse(value.AsSpan(i + 1, 2), System.Globalization.NumberStyles.HexNumber, null, out var b))
            {
                bytes.Add(b);
                i += 2;
            }
            else
            {
                bytes.AddRange(Encoding.UTF8.GetBytes(value[i].ToString()));
            }
        }

        return Charset(charset).GetString(bytes.ToArray());
    }

    /// <summary>Decodes RFC 2047 encoded words (=?charset?B|Q?text?=) in a header value.</summary>
    public static string DecodeHeader(string value)
    {
        var decoded = EncodedWord().Replace(value, m =>
        {
            var charset = m.Groups[1].Value;
            var text = m.Groups[3].Value;
            try
            {
                var bytes = m.Groups[2].Value.Equals("B", StringComparison.OrdinalIgnoreCase)
                    ? Convert.FromBase64String(text.PadRight(text.Length + ((4 - (text.Length % 4)) % 4), '='))
                    : DecodeQuotedPrintable(Encoding.ASCII.GetBytes(text.Replace('_', ' ')));
                return Charset(charset).GetString(bytes);
            }
            catch (FormatException)
            {
                return m.Value;
            }
        });

        // Whitespace between adjacent encoded words is not displayed (RFC 2047 section 6.2).
        return decoded;
    }

    [GeneratedRegex(@"=\?([^?]+)\?([BbQq])\?([^?]*)\?=(?:\s+(?==\?))?")]
    private static partial Regex EncodedWord();

    private static string DecodeText(byte[] bytes, string? charset)
    {
        if (charset is null)
        {
            return System.Text.Unicode.Utf8.IsValid(bytes) ? Encoding.UTF8.GetString(bytes) : TextDecoding.Windows1252.GetString(bytes);
        }

        return Charset(charset).GetString(bytes);
    }

    private static Encoding Charset(string? name)
    {
        _ = TextDecoding.Windows1252; // registers the code-page provider
        if (string.IsNullOrWhiteSpace(name))
        {
            return Encoding.UTF8;
        }

        try
        {
            return Encoding.GetEncoding(name.Trim().Trim('"'));
        }
        catch (ArgumentException)
        {
            return TextDecoding.Windows1252;
        }
    }

    private static byte[] DecodeBase64(ReadOnlySpan<byte> raw)
    {
        var clean = new byte[raw.Length];
        var n = 0;
        foreach (var b in raw)
        {
            if (b is (>= (byte)'A' and <= (byte)'Z') or (>= (byte)'a' and <= (byte)'z') or (>= (byte)'0' and <= (byte)'9') or (byte)'+' or (byte)'/')
            {
                clean[n++] = b;
            }
        }

        // Ignore stray characters and missing padding, as mail clients do.
        n -= n % 4 == 1 ? 1 : 0;
        var padded = new byte[n + ((4 - (n % 4)) % 4)];
        clean.AsSpan(0, n).CopyTo(padded);
        padded.AsSpan(n).Fill((byte)'=');
        var output = new byte[padded.Length / 4 * 3];
        return System.Buffers.Text.Base64.DecodeFromUtf8(padded, output, out _, out var written) == System.Buffers.OperationStatus.Done
            ? output[..written]
            : [];
    }

    private static byte[] DecodeQuotedPrintable(ReadOnlySpan<byte> raw)
    {
        var output = new List<byte>(raw.Length);
        for (var i = 0; i < raw.Length; i++)
        {
            var b = raw[i];
            if (b != '=')
            {
                output.Add(b);
                continue;
            }

            if (i + 1 < raw.Length && (raw[i + 1] == '\r' || raw[i + 1] == '\n'))
            {
                i += raw[i + 1] == '\r' && i + 2 < raw.Length && raw[i + 2] == '\n' ? 2 : 1; // soft line break
                continue;
            }

            if (i + 2 < raw.Length && byte.TryParse(Encoding.ASCII.GetString(raw.Slice(i + 1, 2)), System.Globalization.NumberStyles.HexNumber, null, out var value))
            {
                output.Add(value);
                i += 2;
                continue;
            }

            output.Add(b);
        }

        return [.. output];
    }
}
