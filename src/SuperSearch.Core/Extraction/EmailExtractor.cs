using System.Text;
using SuperSearch.Core.Matching;
using MimeMessage = MsgReader.Mime.Message;
using OutlookMessage = MsgReader.Outlook.Storage.Message;

namespace SuperSearch.Core.Extraction;

/// <summary>
/// Searches emails: Outlook <c>.msg</c> (and <c>.oft</c> templates) and internet mail <c>.eml</c>.
/// Order: subject, body (plain text, or HTML converted to text), then every attachment through the
/// normal pipeline (documents, PDFs, text, pictures with OCR, attached emails, ...), all in memory.
/// Sender and recipient addresses are not searched (they are not content, and would match everything
/// sent by or to a person whose name is a search term).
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
        return headers >= 3 && start.Contains("MIME-Version:", StringComparison.OrdinalIgnoreCase);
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
        stream.Position = 0;
        using var message = new OutlookMessage(stream, FileAccess.Read, true);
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

        if (ctx.Search(body, "Email body"))
        {
            return;
        }

        foreach (var item in message.Attachments)
        {
            ctx.CancellationToken.ThrowIfCancellationRequested();
            switch (item)
            {
                case MsgReader.Outlook.Storage.Attachment attachment when !attachment.IsContactPhoto:
                    SearchAttachment(attachment.Data, attachment.FileName, ctx, depth);
                    break;
                case OutlookMessage attached:
                    using (ctx.WithPrefix($"Attached email '{Shorten(attached.Subject)}' > "))
                    {
                        if (depth + 1 > ContentSearcher.MaxDepth)
                        {
                            ctx.Note("not searched (nested too deeply)");
                        }
                        else
                        {
                            SearchMsg(attached, ctx, depth + 1);
                        }
                    }

                    break;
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
        var message = MimeMessage.Load(stream);
        if (ctx.Search(message.Headers?.Subject, "Email subject"))
        {
            return;
        }

        var body = message.TextBody?.GetBodyAsText();
        if (string.IsNullOrWhiteSpace(body))
        {
            body = HtmlText.ToText(message.HtmlBody?.GetBodyAsText());
        }

        if (ctx.Search(body, "Email body"))
        {
            return;
        }

        foreach (var part in message.Attachments ?? [])
        {
            ctx.CancellationToken.ThrowIfCancellationRequested();
            if (part.Body is { Length: > 0 } content)
            {
                SearchAttachment(content, part.FileName, ctx, depth);
            }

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
