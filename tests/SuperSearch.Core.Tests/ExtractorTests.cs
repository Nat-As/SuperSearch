using System.Text;
using SuperSearch.Core.Extraction;
using SuperSearch.Core.Matching;

namespace SuperSearch.Core.Tests;

public class ExtractorTests
{
    private static SearchContext Context(bool allHits = false, params string[] terms) =>
        new(new TermSet((terms.Length == 0 ? ["Dolor", "Lorem Ipsum"] : terms).Select(t => new SearchTerm(t))), allHits, CancellationToken.None);

    private static SearchContext SearchText(byte[] bytes, bool allHits = false)
    {
        var ctx = Context(allHits);
        using var ms = new MemoryStream(bytes);
        TextExtractor.Extract(ms, bytes.AsSpan(0, Math.Min(bytes.Length, FileClassifier.HeadSize)), ctx);
        return ctx;
    }

    private static SearchContext SearchPackage(Dictionary<string, string> parts, bool allHits = false)
    {
        var ctx = Context(allHits);
        using var ms = new MemoryStream(Fixtures.Zip(parts));
        Assert.Equal(PackageExtractor.Result.Searched, PackageExtractor.Extract(ms, ctx));
        return ctx;
    }

    [Fact]
    public void Text_reports_line_numbers()
    {
        var ctx = SearchText(Encoding.UTF8.GetBytes("one\ntwo\nthree Dolor\nfour"));
        Assert.Equal("Line 3", Assert.Single(ctx.Hits).Location);
    }

    [Fact]
    public void Text_finds_terms_across_block_boundaries_with_correct_line()
    {
        // Put "Lorem\nIpsum" straddling the 1M-char block boundary, after 50,000 lines.
        var sb = new StringBuilder();
        for (var i = 0; i < 50_000; i++)
        {
            sb.Append("line\n");
        }

        sb.Append('x', (1 << 20) - sb.Length - 5).Append(" Lorem\nIpsum\n");
        var ctx = SearchText(Encoding.UTF8.GetBytes(sb.ToString()));
        Assert.Equal("Line 50001", Assert.Single(ctx.Hits).Location);
    }

    [Fact]
    public void Text_in_utf16_without_bom_is_decoded()
    {
        var bytes = Encoding.Unicode.GetBytes("some words here and then Dolor appears in the text");
        Assert.Equal(FileKind.Text, FileClassifier.Classify(".dat", bytes));
        Assert.Single(SearchText(bytes).Hits);
    }

    [Fact]
    public void Text_in_windows_1252_is_decoded()
    {
        var bytes = TextDecoding.Windows1252.GetBytes("CafÃ© rÃ©sumÃ© Dolor Â©");
        Assert.Single(SearchText(bytes).Hits);
    }

    [Fact]
    public void Classifier_uses_content_before_extension()
    {
        Assert.Equal(FileKind.Pdf, FileClassifier.Classify(".txt", Fixtures.Pdf("x")));
        Assert.Equal(FileKind.Image, FileClassifier.Classify(".dat", Fixtures.PngHeader()));
        Assert.Equal(FileKind.ZipPackage, FileClassifier.Classify(".bin", Fixtures.Zip(new Dictionary<string, string> { ["a"] = "b" })));
        Assert.Equal(FileKind.Binary, FileClassifier.Classify(".exe", [0x4D, 0x5A, 0x90, 0x00, 0x03, 0x00, 0x00, 0x00]));
        Assert.Equal(FileKind.Text, FileClassifier.Classify(".weird", "hello world"u8));
    }

    [Fact]
    public void Docx_joins_split_runs_and_reports_paragraph()
    {
        var ctx = SearchPackage(Fixtures.Docx([["intro"], ["We met the Lo", "rem ", "Ipsum today"]]));
        var hit = Assert.Single(ctx.Hits);
        Assert.Equal("Lorem Ipsum", hit.Term.Text);
        Assert.Equal("Body, paragraph 2", hit.Location);
    }

    [Fact]
    public void Docx_searches_headers_but_not_style_names()
    {
        var ctx = SearchPackage(Fixtures.Docx([["nothing here"]], header: "Dolor banner"), allHits: true);
        var hit = Assert.Single(ctx.Hits); // styles.xml also contains "Lorem Ipsum" and must be ignored
        Assert.StartsWith("Header", hit.Location);
    }

    [Fact]
    public void Xlsx_attributes_shared_strings_to_cells_and_searches_formulas()
    {
        var ctx = SearchPackage(Fixtures.Xlsx("rem Ipsum", formula: "VLOOKUP(\"Dolor\",A:B,2)"), allHits: true);
        Assert.Contains(ctx.Hits, h => h.Term.Text == "Lorem Ipsum" && h.Location == "Sheet 'Data'!B7");
        Assert.Contains(ctx.Hits, h => h.Term.Text == "Dolor" && h.Location == "Sheet 'Data'!C9 (formula)");
    }

    [Fact]
    public void Pptx_numbers_slides_in_presentation_order_and_maps_notes()
    {
        var ctx = SearchPackage(Fixtures.Pptx(["first", "second Dolor", "third"], notesForLastSlide: "Lorem Ipsum"), allHits: true);
        Assert.Contains(ctx.Hits, h => h.Term.Text == "Dolor" && h.Location == "Slide 2");
        Assert.Contains(ctx.Hits, h => h.Term.Text == "Lorem Ipsum" && h.Location == "Slide 3 notes");
    }

    [Fact]
    public void Embedded_documents_are_searched()
    {
        var inner = Fixtures.Zip(Fixtures.Docx([["hidden Dolor inside"]]));
        var outer = Fixtures.Docx([["outer"]]);
        using var ms = new MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in outer)
            {
                using var w = new StreamWriter(zip.CreateEntry(name).Open());
                w.Write(content);
            }

            using var e = zip.CreateEntry("word/embeddings/Document1.docx").Open();
            e.Write(inner);
        }

        ms.Position = 0;
        var ctx = Context();
        PackageExtractor.Extract(ms, ctx);
        Assert.Equal("Embedded Document1.docx > Body, paragraph 1", Assert.Single(ctx.Hits).Location);
    }

    [Fact]
    public void OpenDocument_text_joins_spans_and_reports_paragraph()
    {
        const string ns = "urn:oasis:names:tc:opendocument:xmlns:text:1.0";
        var ctx = SearchPackage(new Dictionary<string, string>
        {
            ["mimetype"] = "application/vnd.oasis.opendocument.text",
            ["content.xml"] = $"<office:document-content xmlns:office=\"urn:oasis:names:tc:opendocument:xmlns:office:1.0\" xmlns:text=\"{ns}\"><office:body><office:text>" +
                "<text:p>first</text:p><text:p>The <text:span>Lo</text:span>rem<text:s/>Ipsum arrives</text:p></office:text></office:body></office:document-content>",
            ["styles.xml"] = $"<office:document-styles xmlns:office=\"urn:oasis:names:tc:opendocument:xmlns:office:1.0\" xmlns:text=\"{ns}\"><text:p>Dolor footer</text:p></office:document-styles>",
        }, allHits: true);
        Assert.Contains(ctx.Hits, h => h.Term.Text == "Lorem Ipsum" && h.Location == "Body, paragraph 2");
        Assert.Contains(ctx.Hits, h => h.Term.Text == "Dolor" && h.Location.StartsWith("Header/footer", StringComparison.Ordinal));
    }

    [Fact]
    public void Plain_zip_is_not_a_document()
    {
        using var ms = new MemoryStream(Fixtures.Zip(new Dictionary<string, string> { ["notes.txt"] = "Dolor" }));
        Assert.Equal(PackageExtractor.Result.NotADocument, PackageExtractor.Extract(ms, Context()));
    }

    [Fact]
    public void Pdf_reports_page_and_notes_pages_without_text()
    {
        var ctx = Context(allHits: true);
        using var ms = new MemoryStream(Fixtures.Pdf("cover", null, "the Lorem Ipsum section"));
        PdfExtractor.Extract(ms, ctx);
        Assert.Equal("Page 3", Assert.Single(ctx.Hits).Location);
        Assert.Contains(ctx.Notes, n => n.Contains("no text layer", StringComparison.Ordinal) && n.Contains("pages 2", StringComparison.Ordinal));
    }
}
