using System.IO.Compression;
using System.Text;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace SuperSearch.Core.Tests;

/// <summary>A throw-away folder for one test.</summary>
public sealed class TempTree : IDisposable
{
    public TempTree()
    {
        Root = Path.Combine(Path.GetTempPath(), "SuperSearchTests", Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(Root);
    }

    public string Root { get; }

    public string Dir(string relative)
    {
        var path = Path.Combine(Root, relative);
        Directory.CreateDirectory(path);
        return path;
    }

    public string Text(string relative, string content, Encoding? encoding = null)
    {
        var path = Prepare(relative);
        File.WriteAllText(path, content, encoding ?? new UTF8Encoding(false));
        return path;
    }

    public string Bytes(string relative, byte[] content)
    {
        var path = Prepare(relative);
        File.WriteAllBytes(path, content);
        return path;
    }

    public string Zip(string relative, IDictionary<string, string> parts) => Bytes(relative, Fixtures.Zip(parts));

    private string Prepare(string relative)
    {
        var path = Path.Combine(Root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return path;
    }

    public void Dispose()
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(f, FileAttributes.Normal);
            }

            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}

public static class Fixtures
{
    private const string W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private const string A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private const string P = "http://schemas.openxmlformats.org/presentationml/2006/main";
    private const string S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private const string Rels = "http://schemas.openxmlformats.org/package/2006/relationships";
    private const string ContentTypes = "<?xml version=\"1.0\"?><Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"/>";

    public static byte[] Zip(IDictionary<string, string> parts)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in parts)
            {
                using var w = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
                w.Write(content);
            }
        }

        return ms.ToArray();
    }

    /// <summary>A .docx whose paragraphs are given as lists of runs (a word can be split across runs).</summary>
    public static Dictionary<string, string> Docx(string[][] paragraphs, string? header = null)
    {
        var body = string.Concat(paragraphs.Select(runs =>
            "<w:p>" + string.Concat(runs.Select(r => $"<w:r><w:rPr><w:b/></w:rPr><w:t xml:space=\"preserve\">{r}</w:t></w:r>")) + "</w:p>"));
        var parts = new Dictionary<string, string>
        {
            ["[Content_Types].xml"] = ContentTypes,
            ["word/document.xml"] = $"<?xml version=\"1.0\"?><w:document xmlns:w=\"{W}\"><w:body>{body}</w:body></w:document>",
            ["word/styles.xml"] = $"<w:styles xmlns:w=\"{W}\"><w:style><w:name w:val=\"Lorem Ipsum\"/></w:style></w:styles>",
        };
        if (header is not null)
        {
            parts["word/header1.xml"] = $"<w:hdr xmlns:w=\"{W}\"><w:p><w:r><w:t>{header}</w:t></w:r></w:p></w:hdr>";
        }

        return parts;
    }

    /// <summary>An .xlsx with one sheet "Data": A1 shared string, B2 number, C3 formula.</summary>
    public static Dictionary<string, string> Xlsx(string sharedString, string formula = "SUM(1,2)") => new()
    {
        ["[Content_Types].xml"] = ContentTypes,
        ["xl/workbook.xml"] = $"<workbook xmlns=\"{S}\" xmlns:r=\"{R}\"><sheets><sheet name=\"Data\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>",
        ["xl/_rels/workbook.xml.rels"] = $"<Relationships xmlns=\"{Rels}\"><Relationship Id=\"rId1\" Type=\"x\" Target=\"worksheets/sheet1.xml\"/></Relationships>",
        ["xl/sharedStrings.xml"] = $"<sst xmlns=\"{S}\"><si><t>unrelated</t></si><si><r><t>Lo</t></r><r><t>{sharedString}</t></r></si></sst>",
        ["xl/worksheets/sheet1.xml"] = $"<worksheet xmlns=\"{S}\"><sheetData>" +
            "<row r=\"1\"><c r=\"A1\" t=\"s\"><v>0</v></c></row>" +
            "<row r=\"7\"><c r=\"B7\" t=\"s\"><v>1</v></c></row>" +
            $"<row r=\"9\"><c r=\"C9\"><f>{formula}</f><v>3</v></c></row>" +
            "</sheetData></worksheet>",
    };

    /// <summary>A .pptx with slides listed in the given order; slide files are numbered in reverse to prove order comes from presentation.xml.</summary>
    public static Dictionary<string, string> Pptx(string[] slideTexts, string? notesForLastSlide = null)
    {
        var parts = new Dictionary<string, string> { ["[Content_Types].xml"] = ContentTypes };
        var ids = new StringBuilder();
        var rels = new StringBuilder();
        for (var i = 0; i < slideTexts.Length; i++)
        {
            var file = slideTexts.Length - i; // reverse numbering
            ids.Append($"<p:sldId id=\"{256 + i}\" r:id=\"rId{i + 1}\"/>");
            rels.Append($"<Relationship Id=\"rId{i + 1}\" Type=\"x\" Target=\"slides/slide{file}.xml\"/>");
            parts[$"ppt/slides/slide{file}.xml"] = $"<p:sld xmlns:p=\"{P}\" xmlns:a=\"{A}\"><p:cSld><p:spTree><p:sp><p:txBody><a:p><a:r><a:t>{slideTexts[i]}</a:t></a:r></a:p></p:txBody></p:sp></p:spTree></p:cSld></p:sld>";
            if (i == slideTexts.Length - 1 && notesForLastSlide is not null)
            {
                parts[$"ppt/slides/_rels/slide{file}.xml.rels"] = $"<Relationships xmlns=\"{Rels}\"><Relationship Id=\"rId9\" Type=\"x\" Target=\"../notesSlides/notesSlide1.xml\"/></Relationships>";
                parts["ppt/notesSlides/notesSlide1.xml"] = $"<p:notes xmlns:p=\"{P}\" xmlns:a=\"{A}\"><a:p><a:r><a:t>{notesForLastSlide}</a:t></a:r></a:p></p:notes>";
            }
        }

        parts["ppt/presentation.xml"] = $"<p:presentation xmlns:p=\"{P}\" xmlns:r=\"{R}\"><p:sldIdLst>{ids}</p:sldIdLst></p:presentation>";
        parts["ppt/_rels/presentation.xml.rels"] = $"<Relationships xmlns=\"{Rels}\">{rels}</Relationships>";
        return parts;
    }

    /// <summary>A PDF with one line of text per page (null = a page with no text).</summary>
    public static byte[] Pdf(params string?[] pages)
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        foreach (var text in pages)
        {
            var page = builder.AddPage(PageSize.A4);
            if (text is not null)
            {
                page.AddText(text, 12, new PdfPoint(40, 700), font);
            }
        }

        return builder.Build();
    }

    public static byte[] PngHeader() => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0x0D, 0x49, 0x48, 0x44, 0x52];
}
