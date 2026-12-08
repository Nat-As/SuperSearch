using System.Buffers.Binary;
using System.Text;
using OpenMcdf;
using SuperSearch.Core.Extraction;
using SuperSearch.Core.Mail;
using SuperSearch.Core.Matching;

namespace SuperSearch.Core.Tests;

/// <summary>SuperSearch's own .msg/.eml readers, compressed RTF and RTF text.</summary>
public class MailReaderTests
{
    private static SearchContext Search(byte[] content, string name, bool allHits = false)
    {
        var ctx = new SearchContext(new TermSet(new[] { "lorem ipsum", "consectetur", "été" }.Select(t => new SearchTerm(t))), allHits, CancellationToken.None);
        Assert.Null(ContentSearcher.Search(content, name, ctx, 0));
        return ctx;
    }

    // ------------------------------------------------------------------ compressed RTF ([MS-OXRTFCP] examples)

    [Fact]
    public void Decompresses_the_specification_example_1()
    {
        byte[] compressed = [0x2d, 0x00, 0x00, 0x00, 0x2b, 0x00, 0x00, 0x00, 0x4c, 0x5a, 0x46, 0x75, 0xf1, 0xc5, 0xc7, 0xa7,
            0x03, 0x00, 0x0a, 0x00, 0x72, 0x63, 0x70, 0x67, 0x31, 0x32, 0x35, 0x42, 0x32, 0x0a, 0xf3, 0x20, 0x68, 0x65, 0x6c,
            0x09, 0x00, 0x20, 0x62, 0x77, 0x05, 0xb0, 0x6c, 0x64, 0x7d, 0x0a, 0x80, 0x0f, 0xa0];
        Assert.Equal("{\\rtf1\\ansi\\ansicpg1252\\pard hello world}\r\n", Encoding.ASCII.GetString(CompressedRtf.Decompress(compressed)));
    }

    [Fact]
    public void Decompresses_the_specification_example_2_with_overlapping_references()
    {
        byte[] compressed = [0x1a, 0x00, 0x00, 0x00, 0x1c, 0x00, 0x00, 0x00, 0x4c, 0x5a, 0x46, 0x75, 0xe2, 0xd4, 0x4b, 0x51,
            0x41, 0x00, 0x04, 0x20, 0x57, 0x58, 0x59, 0x5a, 0x0d, 0x6e, 0x7d, 0x01, 0x0e, 0xb0];
        Assert.Equal("{\\rtf1 WXYZWXYZWXYZWXYZWXYZ}", Encoding.ASCII.GetString(CompressedRtf.Decompress(compressed)));
    }

    [Fact]
    public void Rtf_text_decodes_characters_and_skips_tables()
    {
        var rtf = Encoding.ASCII.GetBytes(@"{\rtf1\ansi\ansicpg1252{\fonttbl{\f0 Arial;}}{\colortbl;\red0\green0\blue0;}\pard Caf\'e9 \u8364? lorem\par ipsum\tab x}");
        var text = RtfText.ToText(rtf);
        Assert.Contains("Café €", text, StringComparison.Ordinal);
        Assert.Contains("lorem\nipsum\tx", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Arial", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Rtf_text_of_html_in_rtf_bodies_drops_the_tags()
    {
        var rtf = Encoding.ASCII.GetBytes(@"{\rtf1\ansi\fromhtml1 {\*\htmltag19 <html>}{\*\htmltag50 <body>}Lorem ipsum here{\*\htmltag58 </body>}}");
        var text = RtfText.ToText(rtf);
        Assert.Contains("Lorem ipsum here", text, StringComparison.Ordinal);
        Assert.DoesNotContain("<body>", text, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------ .msg

    [Fact]
    public void Msg_with_only_a_compressed_rtf_body_is_searched()
    {
        using var email = new MsgKit.Email(new MsgKit.Sender("a@example.com", "A"), "Status");
        email.Recipients.AddTo("b@example.com", "B");
        email.BodyRtf = @"{\rtf1\ansi\ansicpg1252\deff0{\fonttbl{\f0 Calibri;}}\pard The consectetur numbers are in.\par}";
        email.BodyRtfCompressed = true;
        using var ms = new MemoryStream();
        email.Save(ms);

        var message = OutlookMessage.Read(new MemoryStream(ms.ToArray()));
        Assert.True(string.IsNullOrEmpty(message.BodyText));
        Assert.NotNull(message.BodyRtfCompressed);
        Assert.Equal("Email body", Assert.Single(Search(ms.ToArray(), "status.msg").Hits).Location);
    }

    [Fact]
    public void Msg_ansi_strings_use_the_message_code_page()
    {
        var msg = MsgBuilder.Build(subjectAnsi: TextDecodingHelper.Cp1252("Résumé: été plans"), codepage: 1252);
        Assert.Equal("Email subject", Assert.Single(Search(msg, "plans.msg").Hits).Location);
    }

    [Fact]
    public void Msg_embedded_messages_are_searched_with_their_subject_in_the_location()
    {
        var msg = MsgBuilder.Build(subject: "FW: plans", body: "see below", embedded: ("Original plans", "the lorem ipsum timeline"));
        Assert.Equal("Attached email 'Original plans' > Email body", Assert.Single(Search(msg, "fw.msg").Hits).Location);
    }

    [Fact]
    public void Msg_packaged_ole_attachments_are_unpacked()
    {
        var inner = Encoding.UTF8.GetBytes("notes with consectetur inside");
        var msg = MsgBuilder.Build(subject: "notes", body: "see object", olePackage: ("notes.txt", inner));
        Assert.Equal("Attachment 'notes.txt' > Line 1", Assert.Single(Search(msg, "obj.msg").Hits).Location);
    }

    [Fact]
    public void Damaged_msg_is_reported_not_thrown()
    {
        var damaged = MsgBuilder.Build(subject: "x", body: "y")[..1024];
        var ctx = new SearchContext(new TermSet([new SearchTerm("x")]), false, CancellationToken.None);
        Assert.ThrowsAny<ExtractionException>(() => ContentSearcher.Search(damaged, "bad.msg", ctx, 0));
    }

    // ------------------------------------------------------------------ .eml

    private static byte[] Eml(string text) => Encoding.UTF8.GetBytes(text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\n", "\r\n", StringComparison.Ordinal));

    [Fact]
    public void Eml_quoted_printable_body_in_latin1()
    {
        var eml = TextDecodingHelper.Latin1("From: a@example.com\r\nSubject: hi\r\nMIME-Version: 1.0\r\nContent-Type: text/plain; charset=iso-8859-1\r\n" +
            "Content-Transfer-Encoding: quoted-printable\r\n\r\nLe plan d'=E9t=E9 est lor=\r\nem ipsum.\r\n");
        var ctx = Search(eml, "qp.eml", allHits: true);
        Assert.Contains(ctx.Hits, h => h.Term.Text == "été" && h.Location == "Email body");
        Assert.Contains(ctx.Hits, h => h.Term.Text == "lorem ipsum"); // soft line break joined "lor=\r\nem"
    }

    [Fact]
    public void Eml_encoded_word_subject_and_rfc2231_file_name()
    {
        var subject = "=?UTF-8?B?" + Convert.ToBase64String(Encoding.UTF8.GetBytes("Rapport d'été")) + "?=";
        var pdf = Fixtures.Pdf("consectetur");
        var eml = Eml($"""
            From: a@example.com
            Subject: {subject}
            MIME-Version: 1.0
            Content-Type: multipart/mixed; boundary="b1"

            --b1
            Content-Type: text/plain; charset=utf-8

            Hello
            --b1
            Content-Type: application/pdf
            Content-Disposition: attachment; filename*=UTF-8''r%C3%A9sum%C3%A9%20final.pdf
            Content-Transfer-Encoding: base64

            {Convert.ToBase64String(pdf, Base64FormattingOptions.InsertLineBreaks)}
            --b1--
            """);
        var ctx = Search(eml, "mail.eml", allHits: true);
        Assert.Contains(ctx.Hits, h => h.Term.Text == "été" && h.Location == "Email subject");
        Assert.Contains(ctx.Hits, h => h.Location == "Attachment 'résumé final.pdf' > Page 1");
    }

    [Fact]
    public void Eml_nested_multiparts_inline_pictures_and_attached_messages()
    {
        var nested = "From: c@example.com\nSubject: original consectetur notes\nMIME-Version: 1.0\nContent-Type: text/plain\n\nbody\n"; // Eml() turns \n into \r\n
        var eml = Eml($"""
            From: a@example.com
            Subject: FW
            MIME-Version: 1.0
            Content-Type: multipart/mixed; boundary="outer"

            --outer
            Content-Type: multipart/alternative; boundary="alt"

            --alt
            Content-Type: text/plain

            plain version
            --alt
            Content-Type: text/html

            <p>html version</p>
            --alt--
            --outer
            Content-Type: message/rfc822

            {nested}
            --outer--
            """);
        var message = MimeMessage.Parse(eml);
        Assert.Equal(["plain version"], message.BodyTexts.Select(b => b.Trim()));
        var ctx = Search(eml, "fw.eml");
        Assert.Equal("Attachment 'attached email.eml' > Email subject", Assert.Single(ctx.Hits).Location);
    }

    [Fact]
    public void Eml_with_doubled_carriage_returns_keeps_its_headers()
    {
        var eml = Encoding.UTF8.GetBytes("From: a@example.com\r\r\nSubject: the consectetur plan\r\r\nMIME-Version: 1.0\r\r\n\r\r\nbody\r\r\n");
        Assert.Equal("Email subject", Assert.Single(Search(eml, "double.eml").Hits).Location);
    }

    [Fact]
    public void Eml_with_bare_line_feeds_and_unpadded_base64()
    {
        var body = Convert.ToBase64String(Encoding.UTF8.GetBytes("the lorem ipsum part")).TrimEnd('=');
        var eml = Encoding.UTF8.GetBytes($"From: a@example.com\nSubject: x\nMIME-Version: 1.0\nContent-Type: text/plain\nContent-Transfer-Encoding: base64\n\n{body}\n");
        Assert.Equal("Email body", Assert.Single(Search(eml, "lf.eml").Hits).Location);
    }
}

internal static class TextDecodingHelper
{
    public static byte[] Cp1252(string s) => SuperSearch.Core.Extraction.TextDecoding.Windows1252.GetBytes(s);

    public static byte[] Latin1(string s) => Encoding.Latin1.GetBytes(s);
}

/// <summary>Builds minimal Outlook .msg files ([MS-OXMSG]) for tests, with OpenMcdf.</summary>
internal static class MsgBuilder
{
    public static byte[] Build(string? subject = null, string? body = null, byte[]? subjectAnsi = null, int? codepage = null,
        (string Subject, string Body)? embedded = null, (string Name, byte[] Data)? olePackage = null)
    {
        using var ms = new MemoryStream();
        using (var root = RootStorage.Create(ms, OpenMcdf.Version.V3, StorageModeFlags.LeaveOpen))
        {
            WriteMessage(root, headerSize: 32, subject, body, subjectAnsi, codepage);
            if (embedded is { } e)
            {
                var attach = root.CreateStorage("__attach_version1.0_#00000000");
                WriteProperties(attach, 8, (0x3705, 5));
                WriteString(attach, 0x3707, "Original.msg");
                var obj = attach.CreateStorage("__substg1.0_3701000D");
                WriteMessage(obj, headerSize: 24, e.Subject, e.Body, null, null);
            }

            if (olePackage is { } p)
            {
                var attach = root.CreateStorage("__attach_version1.0_#00000001");
                WriteProperties(attach, 8, (0x3705, 6));
                var obj = attach.CreateStorage("__substg1.0_3701000D");
                WriteStream(obj, "\u0001Ole10Native", Ole10Native(p.Name, p.Data));
            }
        }

        return ms.ToArray();
    }

    private static void WriteMessage(Storage storage, int headerSize, string? subject, string? body, byte[]? subjectAnsi, int? codepage)
    {
        WriteProperties(storage, headerSize, codepage is { } cp ? [(0x3FFD, cp)] : []);
        if (subject is not null)
        {
            WriteString(storage, 0x0037, subject);
        }

        if (subjectAnsi is not null)
        {
            WriteStream(storage, "__substg1.0_0037001E", [.. subjectAnsi, 0]);
        }

        if (body is not null)
        {
            WriteString(storage, 0x1000, body);
        }
    }

    private static void WriteProperties(Storage storage, int headerSize, params (int Id, int Value)[] longs)
    {
        var bytes = new byte[headerSize + 16 * longs.Length];
        for (var i = 0; i < longs.Length; i++)
        {
            var pos = headerSize + 16 * i;
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(pos), ((uint)longs[i].Id << 16) | 0x0003);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(pos + 8), longs[i].Value);
        }

        WriteStream(storage, "__properties_version1.0", bytes);
    }

    private static void WriteString(Storage storage, int id, string value) =>
        WriteStream(storage, $"__substg1.0_{id:X4}001F", [.. Encoding.Unicode.GetBytes(value), 0, 0]);

    private static void WriteStream(Storage storage, string name, byte[] data)
    {
        using var s = storage.CreateStream(name);
        s.Write(data, 0, data.Length);
    }

    private static byte[] Ole10Native(string name, byte[] data)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write(0); // total size (not checked)
        w.Write((short)2);
        w.Write(Encoding.Latin1.GetBytes(name + "\0"));
        w.Write(Encoding.Latin1.GetBytes(@"C:\source\" + name + "\0"));
        w.Write(0x00030000);
        var temp = Encoding.Latin1.GetBytes(@"C:\temp\" + name + "\0");
        w.Write(temp.Length);
        w.Write(temp);
        w.Write(data.Length);
        w.Write(data);
        w.Flush();
        return ms.ToArray();
    }
}
