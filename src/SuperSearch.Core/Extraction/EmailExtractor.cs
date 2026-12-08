using System.Text;
using SuperSearch.Core.Mail;
using SuperSearch.Core.Matching;

namespace SuperSearch.Core.Extraction;

/// <summary>
/// Searches emails: Outlook <c>.msg</c> (and <c>.oft</c> templates) and internet mail <c>.eml</c>, with
/// SuperSearch's own readers (<see cref="OutlookMessage"/>, <see cref="MimeMessage"/>).
/// Order: subject, body (plain text; else HTML converted to text; else compressed RTF converted to text),
/// then every attachment through the normal pipeline (documents, PDFs, text, pictures with OCR, attached
/// emails, ...), all in memory. Sender and recipient addresses are not searched (they are not content, and
/// would match everything sent by or to a person whose name is a search term).
/// </summary>
public static class EmailExtractor
{
    private static readonly string[] MimeHeaders = ["MIME-Version:", "Received:", "Return-Path:", "Message-ID:", "Content-Type:", "From:", "Subject:"];

    /// <summary>True for <c>.eml</c> files, and for text that starts like an internet mail message.</summary>
    public static bool IsEmail(string ext, ReadOnlySpan<byte> head)
    {
        if (ext is ".eml")
        {
            return true;
        }

        if (ext.Length > 0 && FileClassifier.TextExtensions.Contains(ext))
        {
            return false; // a .txt that happens to start with "From:" is still a text file
        }

        var start = Encoding.ASCII.GetString(head[..Math.Min(head.Length, 2048)]);
        var headers = MimeHeaders.Count(h => start.Contains(h, StringComparison.OrdinalIgnoreCase));
        return headers >= 3 && start.Contains("MIME-Version:", StringComparison.OrdinalIgnoreCase)
               || headers >= 1 && start.Contains("Content-Type: multipart/signed", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>True when an OLE compound file contains the property streams of an Outlook message.</summary>
    public static bool IsOutlookMessage(Stream stream)
    {
        var head = new byte[Math.Min(stream.Length, 64 * 1024)];
        stream.Position = 0;
        stream.ReadExactly(head);
        stream.Position = 0;
        return Encoding.Unicode.GetString(head).Contains("__substg1.0_", StringComparison.Ordinal);
    }

    public static void SearchMsg(Stream stream, SearchContext ctx, int depth)
    {
        OutlookMessage message;
        try
        {
            message = OutlookMessage.Read(stream);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or FormatException or ArgumentException or KeyNotFoundException)
        {
            throw new ExtractionException("Outlook message could not be read (damaged or not a message)");
        }

        SearchMsg(message, ctx, depth);
    }

    private static void SearchMsg(OutlookMessage message, SearchContext ctx, int depth)
    {
        if (ctx.Search(message.Subject, "Email subject"))
        {
            return;
        }

        var body = message.BodyText;
        if (string.IsNullOrWhiteSpace(body))
        {
            body = HtmlText.ToText(message.BodyHtml);
        }

        if (string.IsNullOrWhiteSpace(body) && message.BodyRtfCompressed is { } rtf)
        {
            try
            {
                body = RtfText.ToText(CompressedRtf.Decompress(rtf));
            }
            catch (InvalidDataException)
            {
                ctx.Note("the message's rich-text body could not be read");
            }
        }

        if (ctx.Search(body, "Email body"))
        {
            return;
        }

        foreach (var attachment in message.Attachments)
        {
            ctx.CancellationToken.ThrowIfCancellationRequested();
            if (attachment.Message is { } attached)
            {
                using (ctx.WithPrefix($"Attached email '{Shorten(attached.Subject)}' > "))
                {
                    SearchMsg(attached, ctx, depth + 1);
                }
            }
            else if (attachment.Problem is { } problem)
            {
                using (ctx.WithPrefix($"Attachment '{attachment.Name}' > "))
                {
                    ctx.Note("attachment not searched: " + problem);
                }
            }
            else
            {
                SearchAttachment(attachment.Data, attachment.Name, ctx, depth);
            }

            if (ctx.Done)
            {
                return;
            }
        }
    }

    public static void SearchEml(Stream stream, SearchContext ctx, int depth)
    {
        stream.Position = 0;
        var data = new byte[stream.Length];
        stream.ReadExactly(data);
        var message = MimeMessage.Parse(data);
        if (ctx.Search(message.Subject, "Email subject"))
        {
            return;
        }

        foreach (var body in message.BodyTexts)
        {
            if (ctx.Search(body, "Email body"))
            {
                return;
            }
        }

        foreach (var attachment in message.Attachments)
        {
            ctx.CancellationToken.ThrowIfCancellationRequested();
            SearchAttachment(attachment.Data, attachment.Name, ctx, depth);
            if (ctx.Done)
            {
                return;
            }
        }
    }

    private static void SearchAttachment(byte[]? content, string? fileName, SearchContext ctx, int depth)
    {
        var name = string.IsNullOrWhiteSpace(fileName) ? "attachment" : fileName.Trim();
        using (ctx.WithPrefix($"Attachment '{name}' > "))
        {
            if (content is null || content.Length == 0)
            {
                return;
            }

            if (ctx.Search(name.Replace('_', ' '), "File name"))
            {
                return;
            }

            try
            {
                var notSearched = ContentSearcher.Search(content, name, ctx, depth + 1);
                if (notSearched is not null)
                {
                    ctx.Note("attachment not searched: " + notSearched);
                }
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                ctx.Note($"attachment could not be read ({e.Message})");
            }
        }
    }

    private static string Shorten(string? subject)
    {
        var s = string.IsNullOrWhiteSpace(subject) ? "(no subject)" : subject.Trim();
        return s.Length <= 60 ? s : s[..57] + "...";
    }
}
