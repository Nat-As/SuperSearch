using System.Text;
using SuperSearch.Core.Extraction;
using SuperSearch.Core.Filtering;
using SuperSearch.Core.Matching;
using SuperSearch.Core.Ocr;
using SuperSearch.Core.Output;
using SuperSearch.Core.Scanning;

namespace SuperSearch.Core.Tests;

public static class EmailFixtures
{
    /// <summary>An Outlook .msg with the given subject, plain-text body and attachments.</summary>
    public static byte[] Msg(string subject, string body, params (string Name, byte[] Content)[] attachments)
    {
        using var email = new MsgKit.Email(new MsgKit.Sender("alice.lorem@example.com", "Alice Lorem Ipsum"), subject);
        email.Recipients.AddTo("bob@example.com", "Bob Dolor");
        email.BodyText = body;
        var streams = new List<MemoryStream>();
        try
        {
            foreach (var (name, content) in attachments)
            {
                var s = new MemoryStream(content);
                streams.Add(s);
                email.Attachments.Add(s, name);
            }

            using var ms = new MemoryStream();
            email.Save(ms);
            return ms.ToArray();
        }
        finally
        {
            streams.ForEach(s => s.Dispose());
        }
    }

    /// <summary>An internet mail (.eml) message; <paramref name="html"/> makes the body HTML-only.</summary>
    public static byte[] Eml(string subject, string body, bool html = false, params (string Name, string ContentType, byte[] Content)[] attachments)
    {
        const string boundary = "=_boundary_42";
        var sb = new StringBuilder();
        sb.Append("From: Alice Lorem Ipsum <alice.lorem@example.com>\r\nTo: Bob <bob@example.com>\r\n");
        sb.Append($"Subject: {subject}\r\nDate: Tue, 8 Dec 2026 10:00:00 +0000\r\nMessage-ID: <1@example.com>\r\nMIME-Version: 1.0\r\n");
        sb.Append($"Content-Type: multipart/mixed; boundary=\"{boundary}\"\r\n\r\n");
        sb.Append($"--{boundary}\r\nContent-Type: {(html ? "text/html" : "text/plain")}; charset=utf-8\r\nContent-Transfer-Encoding: 8bit\r\n\r\n{body}\r\n");
        foreach (var (name, type, content) in attachments)
        {
            sb.Append($"--{boundary}\r\nContent-Type: {type}; name=\"{name}\"\r\nContent-Disposition: attachment; filename=\"{name}\"\r\n");
            sb.Append("Content-Transfer-Encoding: base64\r\n\r\n");
            sb.Append(Convert.ToBase64String(content, Base64FormattingOptions.InsertLineBreaks)).Append("\r\n");
        }

        sb.Append($"--{boundary}--\r\n");
        return Encoding.UTF8.GetBytes(sb.ToString());
    }
}

public class EmailTests
{
    private static SearchContext Context(OcrService? ocr = null, bool allHits = false) =>
        new(new TermSet(new[] { "lorem ipsum", "consectetur" }.Select(t => new SearchTerm(t))), allHits, CancellationToken.None) { Ocr = ocr };

    private static SearchContext Search(byte[] content, string name, OcrService? ocr = null, bool allHits = false)
    {
        var ctx = Context(ocr, allHits);
        Assert.Null(ContentSearcher.Search(content, name, ctx, 0));
        return ctx;
    }

    [Fact]
    public void Msg_subject_and_body_are_searched()
    {
        var ctx = Search(EmailFixtures.Msg("Re: consectetur schedule", "The lorem ipsum draft is attached."), "mail.msg", allHits: true);
        Assert.Contains(ctx.Hits, h => h.Term.Text == "consectetur" && h.Location == "Email subject");
        Assert.Contains(ctx.Hits, h => h.Term.Text == "lorem ipsum" && h.Location == "Email body");
    }

    [Fact]
    public void Msg_sender_and_recipient_names_are_not_searched()
    {
        // The sender is "Alice Lorem Ipsum": that alone must not make every email of hers a match.
        var ctx = Search(EmailFixtures.Msg("Weekly status", "Nothing to report."), "mail.msg");
        Assert.Empty(ctx.Hits);
    }

    [Fact]
    public void Msg_attachments_are_searched_with_their_location()
    {
        var docx = Fixtures.Zip(Fixtures.Docx([["Minutes"], ["Next consectetur review"]]));
        var ctx = Search(EmailFixtures.Msg("Minutes", "See attached.", ("minutes.docx", docx)), "mail.msg");
        Assert.Equal("Attachment 'minutes.docx' > Body, paragraph 2", Assert.Single(ctx.Hits).Location);
    }

    [Fact]
    public void Msg_without_extension_is_recognised()
    {
        var ctx = Search(EmailFixtures.Msg("consectetur", "body"), "exported-item");
        Assert.Equal("Email subject", Assert.Single(ctx.Hits).Location);
    }

    [Fact]
    public void Attached_emails_are_searched_recursively()
    {
        var pdf = Fixtures.Pdf("Page one", "The consectetur clause");
        var inner = EmailFixtures.Msg("Original contract", "See the PDF.", ("contract.pdf", pdf));
        var outer = EmailFixtures.Msg("FW: Original contract", "Forwarding.", ("Original contract.msg", inner));
        var ctx = Search(outer, "forward.msg");
        Assert.Equal("Attachment 'Original contract.msg' > Attachment 'contract.pdf' > Page 2", Assert.Single(ctx.Hits).Location);
    }

    [Fact]
    public void Picture_attachments_are_read_with_ocr()
    {
        var ocr = OcrService.TryCreate(new OcrSettings(), out _);
        if (ocr is null)
        {
            Assert.NotEqual("1", Environment.GetEnvironmentVariable("SUPERSEARCH_REQUIRE_OCR"));
            return;
        }

        var png = OcrFixtures.TextPicture("Whiteboard: lorem ipsum milestones for March.");
        var ctx = Search(EmailFixtures.Msg("Photo from the meeting", "See photo.", ("IMG_0042.png", png)), "mail.msg", ocr);
        Assert.Equal("Attachment 'IMG_0042.png' > Picture (OCR)", Assert.Single(ctx.Hits).Location);
    }

    [Fact]
    public void Picture_attachments_without_ocr_are_reported()
    {
        var png = OcrFixtures.TextPicture("lorem ipsum");
        var ctx = Search(EmailFixtures.Msg("Photo", "See photo.", ("IMG_0042.png", png)), "mail.msg");
        Assert.Empty(ctx.Hits);
        Assert.Contains(ctx.Notes, n => n.StartsWith("Attachment 'IMG_0042.png' > attachment not searched: picture not read", StringComparison.Ordinal));
    }

    [Fact]
    public void Eml_html_only_body_is_converted_to_text()
    {
        var html = "<html><head><style>p{color:red}</style></head><body><p>Our <b>lorem</b> <i>ipsum</i> plan</p></body></html>";
        var ctx = Search(EmailFixtures.Eml("Plans", html, html: true), "plans.eml");
        Assert.Equal("Email body", Assert.Single(ctx.Hits).Location);
    }

    [Fact]
    public void Eml_attachments_are_decoded_and_searched()
    {
        var pdf = Fixtures.Pdf("consectetur terms");
        var ctx = Search(EmailFixtures.Eml("Terms", "See attached.", false, ("terms.pdf", "application/pdf", pdf)), "terms.eml");
        Assert.Equal("Attachment 'terms.pdf' > Page 1", Assert.Single(ctx.Hits).Location);
    }

    [Fact]
    public void Extensionless_internet_mail_is_recognised_but_text_files_stay_text()
    {
        var eml = EmailFixtures.Eml("consectetur", "body");
        Assert.True(EmailExtractor.IsEmail("", eml));
        Assert.False(EmailExtractor.IsEmail(".txt", eml));
        Assert.Equal("Email subject", Assert.Single(Search(eml, "message").Hits).Location);
    }

    [Fact]
    public async Task Scanner_searches_emails_and_reports_outlook_data_files()
    {
        using var t = new TempTree();
        using var outDir = new TempTree();
        t.Bytes(@"Mail\minutes.msg", EmailFixtures.Msg("Minutes", "the lorem ipsum item"));
        t.Bytes(@"Mail\terms.eml", EmailFixtures.Eml("consectetur", "body"));
        t.Bytes(@"Mail\archive.pst", [.. "!BDN"u8, .. new byte[600]]);
        var s = await new Scanner(new ScanOptions { Roots = [t.Root], Terms = [new SearchTerm("lorem ipsum"), new SearchTerm("consectetur")], OutputFolder = outDir.Root, Ocr = null }).RunAsync();
        Assert.Equal(2, s.FilesWithHits);
        Assert.Contains("Outlook data file", File.ReadAllText(s.SkippedPath), StringComparison.Ordinal);
    }

    [Fact]
    public void Outlook_stores_are_blacklisted_for_the_current_user()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var filter = new PathFilter(DefaultBlacklist.Rules.Select(BlacklistRule.Parse));
        Assert.True(filter.IsBlocked(Path.Combine(local, "Microsoft", "Outlook", "user@example.com.ost"), out var why));
        Assert.Contains(@"%LOCALAPPDATA%\Microsoft\Outlook", why, StringComparison.Ordinal);
        Assert.True(filter.IsBlocked(Path.Combine(local, "Microsoft", "Olk", "Attachments"), out _));
        Assert.False(filter.IsBlocked(Path.Combine(local, "Microsoft", "OneNote"), out _));
    }

    [Fact]
    public void Settings_from_version_1_gain_the_outlook_rules_once()
    {
        var v1 = """{ "Version": 1, "Blacklist": [ { "Text": "node_modules", "Enabled": true } ] }""";
        var upgraded = AppSettings.FromJson(v1);
        Assert.Equal(AppSettings.CurrentVersion, upgraded.Version);
        Assert.Contains(upgraded.Blacklist, b => b.Text == @"%LOCALAPPDATA%\Microsoft\Outlook" && b.Enabled);

        // A user who later removes the rule keeps it removed.
        upgraded.Blacklist.RemoveAll(b => b.Text.Contains("Outlook", StringComparison.Ordinal));
        var again = AppSettings.FromJson(upgraded.ToJson());
        Assert.DoesNotContain(again.Blacklist, b => b.Text.Contains("Outlook", StringComparison.Ordinal));
    }
}
