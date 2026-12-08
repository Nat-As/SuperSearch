using System.Buffers.Binary;
using System.Text;
using OpenMcdf;
using SuperSearch.Core.Extraction;

namespace SuperSearch.Core.Mail;

/// <summary>An attachment of an Outlook message: file data, an attached email, or a reason it can't be read.</summary>
public sealed record OutlookAttachment(string Name, byte[]? Data, OutlookMessage? Message, string? Problem);

/// <summary>
/// Reads the parts of an Outlook <c>.msg</c> file that searching needs ([MS-OXMSG]): subject, bodies (plain,
/// HTML, compressed RTF) and attachments (files, attached emails, packaged OLE objects). The compound-file
/// container is read with OpenMcdf, read-only; nothing is ever written.
/// </summary>
public sealed class OutlookMessage
{
    private const long MaxPartBytes = 256L * 1024 * 1024;

    // Property ids ([MS-OXPROPS]).
    private const int PropSubject = 0x0037, PropBody = 0x1000, PropRtfCompressed = 0x1009, PropHtml = 0x1013;
    private const int MessageCodepage = 0x3FFD, InternetCodepage = 0x3FDE;
    private const int AttachData = 0x3701, AttachFileName = 0x3704, AttachLongFileName = 0x3707, AttachMethod = 0x3705, DisplayName = 0x3001;
    private const int MethodEmbeddedMessage = 5, MethodOle = 6; // [MS-OXCMSG] PidTagAttachMethod

    private OutlookMessage()
    {
    }

    public string? Subject { get; private set; }

    public string? BodyText { get; private set; }

    public string? BodyHtml { get; private set; }

    /// <summary>Compressed RTF body (PR_RTF_COMPRESSED), when present.</summary>
    public byte[]? BodyRtfCompressed { get; private set; }

    public IReadOnlyList<OutlookAttachment> Attachments { get; private set; } = [];

    /// <summary>Reads a .msg from a seekable, readable stream; the stream is left open.</summary>
    public static OutlookMessage Read(Stream stream)
    {
        stream.Position = 0;
        using var root = RootStorage.Open(stream, StorageModeFlags.LeaveOpen);
        return Read(root, propertyHeaderSize: 32, depth: 0);
    }

    private static OutlookMessage Read(Storage storage, int propertyHeaderSize, int depth)
    {
        var properties = ReadFixedProperties(storage, propertyHeaderSize);
        var codepage = properties.TryGetValue(MessageCodepage, out var cp) ? cp : properties.TryGetValue(InternetCodepage, out var icp) ? icp : 1252;
        var htmlCodepage = properties.TryGetValue(InternetCodepage, out var hcp) ? hcp : 0;
        var message = new OutlookMessage
        {
            Subject = ReadString(storage, PropSubject, codepage),
            BodyText = ReadString(storage, PropBody, codepage),
            BodyHtml = ReadString(storage, PropHtml, codepage) ?? DecodeHtml(ReadBinary(storage, PropHtml), htmlCodepage),
            BodyRtfCompressed = ReadBinary(storage, PropRtfCompressed),
        };

        var attachments = new List<OutlookAttachment>();
        foreach (var entry in storage.EnumerateEntries()
                     .Where(e => e.Type == EntryType.Storage && e.Name.StartsWith("__attach_version1.0_#", StringComparison.Ordinal))
                     .OrderBy(e => e.Name, StringComparer.Ordinal))
        {
            attachments.Add(ReadAttachment(storage.OpenStorage(entry.Name), codepage, depth));
        }

        message.Attachments = attachments;
        return message;
    }

    private static OutlookAttachment ReadAttachment(Storage attachment, int codepage, int depth)
    {
        var properties = ReadFixedProperties(attachment, headerSize: 8);
        var name = ReadString(attachment, AttachLongFileName, codepage)
                   ?? ReadString(attachment, AttachFileName, codepage)
                   ?? ReadString(attachment, DisplayName, codepage)
                   ?? "attachment";
        var method = properties.TryGetValue(AttachMethod, out var m) ? m : 1;

        if (attachment.TryOpenStorage($"__substg1.0_{AttachData:X4}000D", out var objectStorage) && objectStorage is not null)
        {
            if (method == MethodEmbeddedMessage || objectStorage.ContainsEntry("__properties_version1.0"))
            {
                return depth >= ContentSearcher.MaxDepth
                    ? new OutlookAttachment(name, null, null, "attached email nested too deeply")
                    : new OutlookAttachment(name, null, Read(objectStorage, propertyHeaderSize: 24, depth + 1), null);
            }

            // Attach method 6 (OLE), and any other object storage: a packaged file or raw contents.
            return ReadOleObject(objectStorage, name);
        }

        var data = ReadBinary(attachment, AttachData);
        return data is null
            ? new OutlookAttachment(name, null, null, method == MethodOle ? "embedded object without data" : null)
            : new OutlookAttachment(name, data, null, null);
    }

    /// <summary>Embedded OLE objects: a packaged file ("Package" or OLE1 "\x01Ole10Native"), or raw "CONTENTS".</summary>
    private static OutlookAttachment ReadOleObject(Storage ole, string name)
    {
        if (TryReadStream(ole, "Package", out var package))
        {
            return new OutlookAttachment(name, package, null, null);
        }

        if (TryReadStream(ole, "\u0001Ole10Native", out var native) && ParseOle10Native(native) is { } packaged)
        {
            return new OutlookAttachment(packaged.FileName ?? name, packaged.Data, null, null);
        }

        if (TryReadStream(ole, "CONTENTS", out var contents))
        {
            return new OutlookAttachment(name, contents, null, null);
        }

        return new OutlookAttachment(name, null, null, "embedded OLE object of a type that is not supported");
    }

    /// <summary>OLE1 packager format: size, 0x0002, label\0, source path\0, reserved, temp path, data size, data.</summary>
    internal static (string? FileName, byte[] Data)? ParseOle10Native(byte[] native)
    {
        try
        {
            var span = native.AsSpan();
            var pos = 4 + 2; // total size, packager signature
            var label = ReadCString(span, ref pos);
            ReadCString(span, ref pos); // original path
            pos += 4; // reserved (0x00030000)
            var tempLength = BinaryPrimitives.ReadInt32LittleEndian(span[pos..]);
            pos += 4 + tempLength;
            var dataLength = BinaryPrimitives.ReadInt32LittleEndian(span[pos..]);
            pos += 4;
            if (dataLength < 0 || pos + dataLength > span.Length)
            {
                return null;
            }

            return (string.IsNullOrWhiteSpace(label) ? null : label, span.Slice(pos, dataLength).ToArray());
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    private static string ReadCString(ReadOnlySpan<byte> span, ref int pos)
    {
        var end = span[pos..].IndexOf((byte)0);
        if (end < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(span));
        }

        var value = Encoding.Latin1.GetString(span.Slice(pos, end));
        pos += end + 1;
        return value;
    }

    /// <summary>Integer properties from the "__properties_version1.0" stream (16-byte entries after the header).</summary>
    private static Dictionary<int, int> ReadFixedProperties(Storage storage, int headerSize)
    {
        var result = new Dictionary<int, int>();
        if (!TryReadStream(storage, "__properties_version1.0", out var bytes))
        {
            return result;
        }

        for (var pos = headerSize; pos + 16 <= bytes.Length; pos += 16)
        {
            var tag = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(pos));
            var type = (int)(tag & 0xFFFF);
            var id = (int)(tag >> 16);
            if (type is 0x0003 or 0x000B) // PT_LONG, PT_BOOLEAN
            {
                result[id] = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(pos + 8));
            }
        }

        return result;
    }

    private static string? ReadString(Storage storage, int id, int codepage)
    {
        if (TryReadStream(storage, $"__substg1.0_{id:X4}001F", out var unicode))
        {
            return Encoding.Unicode.GetString(unicode).TrimEnd('\0');
        }

        if (TryReadStream(storage, $"__substg1.0_{id:X4}001E", out var ansi))
        {
            return GetEncoding(codepage).GetString(ansi).TrimEnd('\0');
        }

        return null;
    }

    private static byte[]? ReadBinary(Storage storage, int id) =>
        TryReadStream(storage, $"__substg1.0_{id:X4}0102", out var bytes) ? bytes : null;

    private static string? DecodeHtml(byte[]? html, int codepage)
    {
        if (html is null)
        {
            return null;
        }

        if (codepage == 0)
        {
            codepage = System.Text.Unicode.Utf8.IsValid(html) ? 65001 : 1252;
        }

        return GetEncoding(codepage).GetString(html);
    }

    internal static Encoding GetEncoding(int codepage)
    {
        _ = TextDecoding.Windows1252; // registers the code-page provider
        try
        {
            return codepage == 65001 ? new UTF8Encoding(false) : Encoding.GetEncoding(codepage);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException)
        {
            return TextDecoding.Windows1252;
        }
    }

    private static bool TryReadStream(Storage storage, string name, out byte[] bytes)
    {
        bytes = [];
        if (!storage.TryOpenStream(name, out var stream) || stream is null)
        {
            return false;
        }

        using (stream)
        {
            if (stream.Length > MaxPartBytes)
            {
                throw new ExtractionException($"a part of the email is larger than {MaxPartBytes / (1024 * 1024)} MB");
            }

            bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
            return true;
        }
    }
}
