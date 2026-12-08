using System.IO.Compression;
using System.Text;
using System.Xml;
using SuperSearch.Core.Matching;
using SuperSearch.Core.Ocr;

namespace SuperSearch.Core.Extraction;

/// <summary>
/// Searches zip-based documents without extracting anything to disk: Office Open XML
/// (Word, Excel, PowerPoint, Visio, ...) and OpenDocument. Every XML part with real content is
/// streamed, including headers/footers, notes, comments, text boxes, charts, SmartArt, tracked
/// deletions, cell formulas and document properties. Embedded Office documents are searched
/// recursively. A zip that is not a document is reported as an archive.
/// </summary>
public static class PackageExtractor
{
    private const long MaxPartBytes = 512L * 1024 * 1024;
    private const long MaxEmbeddedBytes = 256L * 1024 * 1024;
    private const int MaxDepth = 3;

    private static readonly string[] EmbeddedDocumentExtensions = [".docx", ".docm", ".xlsx", ".xlsm", ".pptx", ".pptm", ".odt", ".ods", ".odp", ".vsdx"];

    private static readonly XmlReaderSettings ReaderSettings = new()
    {
        DtdProcessing = DtdProcessing.Ignore,
        XmlResolver = null,
        IgnoreComments = true,
        IgnoreProcessingInstructions = true,
        IgnoreWhitespace = false,
        CloseInput = false,
        CheckCharacters = false,
    };

    private const string OdfTextNs = "urn:oasis:names:tc:opendocument:xmlns:text:1.0";

    public enum Result
    {
        Searched,
        NotADocument,
    }

    /// <summary>Searches the package. Returns <see cref="Result.NotADocument"/> for a plain zip archive.</summary>
    public static Result Extract(Stream stream, SearchContext ctx) => Extract(stream, ctx, "", 0);

    private static Result Extract(Stream stream, SearchContext ctx, string prefix, int depth)
    {
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        var entries = zip.Entries.ToDictionary(e => e.FullName.Replace('\\', '/'), StringComparer.OrdinalIgnoreCase);

        PackageType type;
        if (entries.ContainsKey("word/document.xml"))
        {
            type = PackageType.Word;
        }
        else if (entries.ContainsKey("xl/workbook.xml"))
        {
            type = PackageType.Excel;
        }
        else if (entries.ContainsKey("xl/workbook.bin"))
        {
            throw new ExtractionException("Excel binary workbook (.xlsb) is not supported in this version");
        }
        else if (entries.ContainsKey("ppt/presentation.xml"))
        {
            type = PackageType.PowerPoint;
        }
        else if (entries.ContainsKey("content.xml") && entries.ContainsKey("mimetype"))
        {
            type = PackageType.OpenDocument;
        }
        else if (entries.ContainsKey("[Content_Types].xml"))
        {
            type = PackageType.OtherOffice;
        }
        else
        {
            return Result.NotADocument;
        }

        var names = new PartNames(type, entries);
        var parts = entries.Values
            .Where(e => e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) && !IsNoise(e.FullName, type))
            .OrderBy(e => Priority(e.FullName, type))
            .ThenBy(e => e.FullName, NaturalComparer.Instance)
            .ToList();

        var sharedStringHits = type == PackageType.Excel ? FindSharedStringHits(entries, ctx) : null;

        foreach (var part in parts)
        {
            ctx.CancellationToken.ThrowIfCancellationRequested();
            if (part.Length > MaxPartBytes)
            {
                ctx.Note($"{prefix}{part.FullName} is too large to search ({part.Length / (1024 * 1024)} MB uncompressed)");
                continue;
            }

            var name = prefix + names.Describe(part.FullName);
            try
            {
                using var partStream = part.Open();
                if (type == PackageType.Excel && names.IsWorksheet(part.FullName))
                {
                    SearchWorksheet(partStream, ctx, name, sharedStringHits!);
                }
                else if (type is PackageType.Excel && part.FullName.Equals("xl/sharedStrings.xml", StringComparison.OrdinalIgnoreCase))
                {
                    continue; // already searched; hits are attributed to cells
                }
                else
                {
                    SearchXmlPart(partStream, ctx, name, numberParagraphs: type is PackageType.Word or PackageType.OpenDocument && names.IsMainText(part.FullName));
                }
            }
            catch (Exception e) when (e is XmlException or InvalidDataException or IOException)
            {
                ctx.Note($"{name} could not be read ({e.Message})");
            }

            if (ctx.Done)
            {
                return Result.Searched;
            }
        }

        if (sharedStringHits is { Count: > 0 } && !ctx.Done)
        {
            // A matching string exists but no cell uses it (deleted or hidden content): still a real hit.
            foreach (var term in sharedStringHits.Values.Distinct())
            {
                ctx.Add(term, prefix + "Workbook text (cell not identified)");
            }
        }

        if (!ctx.Done)
        {
            SearchPictures(entries.Values, names, ctx, prefix);
        }

        if (!ctx.Done)
        {
            SearchEmbedded(entries.Values, ctx, prefix, depth);
        }

        return Result.Searched;
    }

    private const long MaxPictureBytes = 128L * 1024 * 1024;
    private static readonly HashSet<string> VectorPictureExtensions = new(StringComparer.OrdinalIgnoreCase) { ".emf", ".wmf", ".emz", ".wmz" };

    private static bool IsPicture(string path) =>
        path.Contains("/media/", StringComparison.OrdinalIgnoreCase) || path.StartsWith("Pictures/", StringComparison.OrdinalIgnoreCase);

    /// <summary>Reads text in pictures (slides, documents, sheets) with OCR, in slide order.</summary>
    private static void SearchPictures(IEnumerable<ZipArchiveEntry> entries, PartNames names, SearchContext ctx, string prefix)
    {
        var pictures = entries
            .Where(e => IsPicture(e.FullName.Replace('\\', '/')) && e.Length > 0)
            .Select(e => (Entry: e, Path: e.FullName.Replace('\\', '/'), Ext: Path.GetExtension(e.FullName)))
            .Where(p => FileClassifier.ImageExtensions.Contains(p.Ext))
            .OrderBy(p => names.MediaOrder(p.Path))
            .ThenBy(p => p.Path, NaturalComparer.Instance)
            .ToList();
        if (pictures.Count == 0)
        {
            return;
        }

        var vector = pictures.Count(p => VectorPictureExtensions.Contains(p.Ext));
        if (vector > 0)
        {
            ctx.Note($"{prefix}{vector} vector picture(s) (EMF/WMF) were not read");
        }

        var raster = pictures.Where(p => !VectorPictureExtensions.Contains(p.Ext)).ToList();
        if (raster.Count == 0)
        {
            return;
        }

        if (ctx.Ocr is null)
        {
            ctx.Note($"{prefix}{raster.Count} picture(s) were not read: {ctx.OcrUnavailableReason}");
            return;
        }

        int unreadable = 0;
        foreach (var (entry, path, _) in raster)
        {
            ctx.CancellationToken.ThrowIfCancellationRequested();
            if (entry.Length > MaxPictureBytes)
            {
                unreadable++;
                continue;
            }

            byte[] bytes;
            try
            {
                using var source = entry.Open();
                using var copy = new MemoryStream((int)entry.Length);
                source.CopyTo(copy);
                bytes = copy.ToArray();
            }
            catch (Exception e) when (e is InvalidDataException or IOException)
            {
                unreadable++;
                continue;
            }

            if (ctx.Ocr.Search(bytes, ctx, prefix + names.DescribeMedia(path)) is OcrOutcome.Failed or OcrOutcome.Unsupported)
            {
                unreadable++;
            }

            if (ctx.Done)
            {
                return;
            }
        }

        if (unreadable > 0)
        {
            ctx.Note($"{prefix}{unreadable} picture(s) could not be read by OCR");
        }
    }

    private static void SearchEmbedded(IEnumerable<ZipArchiveEntry> entries, SearchContext ctx, string prefix, int depth)
    {
        var objects = 0;
        foreach (var entry in entries)
        {
            var path = entry.FullName.Replace('\\', '/');
            var ext = Path.GetExtension(path);
            if (IsPicture(path))
            {
                continue;
            }

            if (!path.Contains("embeddings/", StringComparison.OrdinalIgnoreCase) && !path.StartsWith("Object ", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!EmbeddedDocumentExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase))
            {
                if (ext.Equals(".bin", StringComparison.OrdinalIgnoreCase) || ext.Equals(".pdf", StringComparison.OrdinalIgnoreCase))
                {
                    objects++;
                }

                continue;
            }

            if (depth + 1 >= MaxDepth || entry.Length > MaxEmbeddedBytes)
            {
                ctx.Note($"{prefix}embedded file {Path.GetFileName(path)} was not searched (too deep or too large)");
                continue;
            }

            var inner = $"{prefix}Embedded {Path.GetFileName(path)} > ";
            try
            {
                using var source = entry.Open();
                using var copy = new MemoryStream((int)entry.Length);
                source.CopyTo(copy);
                copy.Position = 0;
                Extract(copy, ctx, inner, depth + 1);
            }
            catch (Exception e) when (e is InvalidDataException or XmlException or IOException or ExtractionException)
            {
                ctx.Note($"{inner}could not be read ({e.Message})");
            }

            if (ctx.Done)
            {
                return;
            }
        }

        if (objects > 0)
        {
            ctx.Note($"{prefix}{objects} embedded object(s) of an unsupported type were not searched");
        }
    }

    // ------------------------------------------------------------------ generic XML text

    private static readonly HashSet<string> BlockElements = new(StringComparer.Ordinal)
    {
        "p", "h", "tc", "tr", "row", "si", "txBody", "table-cell", "list-item", "comment", "note",
    };

    /// <summary>Elements that hold part of a word (runs); a word can be split across several of them.</summary>
    private static readonly HashSet<string> InlineElements = new(StringComparer.Ordinal)
    {
        "t", "delText", "instrText", "span", "a", "r", "fldSimple", "ins", "del",
    };

    private static void SearchXmlPart(Stream xml, SearchContext ctx, string name, bool numberParagraphs)
    {
        var text = new StringBuilder();
        var paragraphStarts = new List<int> { 0 };
        var textDepth = -1;

        using (var reader = XmlReader.Create(xml, ReaderSettings))
        {
            while (reader.Read())
            {
                switch (reader.NodeType)
                {
                    case XmlNodeType.Element:
                        if (reader.IsEmptyElement)
                        {
                            switch (reader.LocalName)
                            {
                                case "tab":
                                    text.Append('\t');
                                    break;
                                case "br" or "cr" or "line-break":
                                    text.Append('\n');
                                    break;
                                case "s" when reader.NamespaceURI == OdfTextNs:
                                    text.Append(' ');
                                    break;
                            }
                        }

                        break;
                    case XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.SignificantWhitespace:
                        text.Append(reader.Value);
                        textDepth = reader.Depth - 1;
                        break;
                    case XmlNodeType.EndElement:
                        if (BlockElements.Contains(reader.LocalName))
                        {
                            text.Append('\n');
                            paragraphStarts.Add(text.Length);
                        }
                        else if (reader.Depth == textDepth && !InlineElements.Contains(reader.LocalName))
                        {
                            // A leaf value such as a chart label or a property: keep it apart from the next one.
                            text.Append(' ');
                        }

                        textDepth = -1;
                        break;
                }

                if (text.Length > 1 << 20 && !numberParagraphs)
                {
                    // Large part: search what we have so far and keep an overlap.
                    if (FlushBlock(text, ctx, name))
                    {
                        return;
                    }
                }
            }
        }

        var all = text.ToString();
        if (numberParagraphs)
        {
            ctx.Search(all, i => $"{name}, paragraph {ParagraphAt(paragraphStarts, i)}");
        }
        else
        {
            ctx.Search(all, name);
        }
    }

    private static bool FlushBlock(StringBuilder text, SearchContext ctx, string name)
    {
        var block = text.ToString();
        if (ctx.Search(block, name))
        {
            return true;
        }

        var keep = Math.Min(ctx.Terms.Overlap, block.Length);
        text.Clear().Append(block, block.Length - keep, keep);
        return false;
    }

    private static int ParagraphAt(List<int> starts, int index)
    {
        var i = starts.BinarySearch(index);
        return (i >= 0 ? i : ~i - 1) + 1;
    }

    // ------------------------------------------------------------------ Excel

    private static Dictionary<int, SearchTerm> FindSharedStringHits(Dictionary<string, ZipArchiveEntry> entries, SearchContext ctx)
    {
        var hits = new Dictionary<int, SearchTerm>();
        if (!entries.TryGetValue("xl/sharedStrings.xml", out var entry) || entry.Length > MaxPartBytes)
        {
            return hits;
        }

        using var stream = entry.Open();
        using var reader = XmlReader.Create(stream, ReaderSettings);
        var index = -1;
        var current = new StringBuilder();
        var inPhonetic = false;
        while (reader.Read())
        {
            switch (reader.NodeType)
            {
                case XmlNodeType.Element when reader.LocalName == "si":
                    index++;
                    current.Clear();
                    if (reader.IsEmptyElement)
                    {
                        continue;
                    }

                    break;
                case XmlNodeType.Element when reader.LocalName == "rPh":
                    inPhonetic = !reader.IsEmptyElement;
                    break;
                case XmlNodeType.EndElement when reader.LocalName == "rPh":
                    inPhonetic = false;
                    break;
                case XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.SignificantWhitespace when !inPhonetic:
                    current.Append(reader.Value);
                    break;
                case XmlNodeType.EndElement when reader.LocalName == "si":
                    if (current.Length > 0 && ctx.Terms.FindFirst(current.ToString()) is { } m)
                    {
                        hits[index] = m.Term;
                    }

                    break;
            }
        }

        return hits;
    }

    private static void SearchWorksheet(Stream xml, SearchContext ctx, string sheet, Dictionary<int, SearchTerm> sharedHits)
    {
        using var reader = XmlReader.Create(xml, ReaderSettings);
        string? cell = null, cellType = null, child = null;
        var inline = new StringBuilder();
        while (reader.Read())
        {
            switch (reader.NodeType)
            {
                case XmlNodeType.Element:
                    switch (reader.LocalName)
                    {
                        case "c":
                            cell = reader.GetAttribute("r");
                            cellType = reader.GetAttribute("t");
                            inline.Clear();
                            break;
                        case "f" or "v" or "is" when !reader.IsEmptyElement:
                            child = reader.LocalName;
                            break;
                    }

                    break;
                case XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.SignificantWhitespace when child is not null:
                    var location = $"{sheet}!{cell ?? "?"}";
                    switch (child)
                    {
                        case "f":
                            if (ctx.Search(reader.Value, location + " (formula)"))
                            {
                                return;
                            }

                            break;
                        case "v" when cellType == "s":
                            if (int.TryParse(reader.Value, out var index) && sharedHits.TryGetValue(index, out var term))
                            {
                                ctx.Add(term, location);
                                if (ctx.Done)
                                {
                                    return;
                                }
                            }

                            break;
                        case "v":
                            if (ctx.Search(reader.Value, location))
                            {
                                return;
                            }

                            break;
                        case "is":
                            inline.Append(reader.Value);
                            break;
                    }

                    break;
                case XmlNodeType.EndElement:
                    switch (reader.LocalName)
                    {
                        case "is":
                            child = null;
                            if (ctx.Search(inline.ToString(), $"{sheet}!{cell ?? "?"}"))
                            {
                                return;
                            }

                            break;
                        case "f" or "v":
                            child = null;
                            break;
                    }

                    break;
            }
        }
    }

    // ------------------------------------------------------------------ part selection and naming

    private enum PackageType
    {
        Word,
        Excel,
        PowerPoint,
        OpenDocument,
        OtherOffice,
    }

    private static bool IsNoise(string path, PackageType type)
    {
        var p = path.Replace('\\', '/');
        var file = Path.GetFileName(p);
        if (p.Equals("[Content_Types].xml", StringComparison.OrdinalIgnoreCase) || p.Contains("/theme/", StringComparison.OrdinalIgnoreCase) || p.StartsWith("theme/", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (type == PackageType.OpenDocument)
        {
            // styles.xml holds ODF headers and footers, so it stays; settings and the manifest are noise.
            return file.Equals("settings.xml", StringComparison.OrdinalIgnoreCase) || p.StartsWith("META-INF/", StringComparison.OrdinalIgnoreCase);
        }

        return file.ToLowerInvariant() is "styles.xml" or "styleswitheffects.xml" or "settings.xml" or "websettings.xml" or "fonttable.xml"
            or "numbering.xml" or "presprops.xml" or "viewprops.xml" or "tablestyles.xml" or "calcchain.xml" or "people.xml"
            or "commentauthors.xml" or "authors.xml" or "fonts.xml" or "printersettings.xml";
    }

    /// <summary>Most likely places first, so first-hit searches stop early.</summary>
    private static int Priority(string path, PackageType type)
    {
        var p = path.Replace('\\', '/').ToLowerInvariant();
        return type switch
        {
            PackageType.Word => p switch
            {
                "word/document.xml" => 0,
                _ when p.StartsWith("word/header", StringComparison.Ordinal) || p.StartsWith("word/footer", StringComparison.Ordinal) => 1,
                _ when p.StartsWith("word/", StringComparison.Ordinal) => 2,
                _ when p.StartsWith("docprops/", StringComparison.Ordinal) => 4,
                _ => 3,
            },
            PackageType.Excel => p switch
            {
                _ when p.StartsWith("xl/worksheets/", StringComparison.Ordinal) => 0,
                "xl/sharedstrings.xml" => 9,
                _ when p.StartsWith("xl/", StringComparison.Ordinal) => 1,
                _ when p.StartsWith("docprops/", StringComparison.Ordinal) => 3,
                _ => 2,
            },
            PackageType.PowerPoint => p switch
            {
                _ when p.StartsWith("ppt/slides/", StringComparison.Ordinal) => 0,
                _ when p.StartsWith("ppt/notesslides/", StringComparison.Ordinal) => 1,
                _ when p.StartsWith("ppt/slidemasters/", StringComparison.Ordinal) || p.StartsWith("ppt/slidelayouts/", StringComparison.Ordinal) || p.StartsWith("ppt/notesmasters/", StringComparison.Ordinal) || p.StartsWith("ppt/handoutmasters/", StringComparison.Ordinal) => 3,
                _ when p.StartsWith("ppt/", StringComparison.Ordinal) => 2,
                _ when p.StartsWith("docprops/", StringComparison.Ordinal) => 5,
                _ => 4,
            },
            PackageType.OpenDocument => p switch
            {
                "content.xml" => 0,
                "styles.xml" => 1,
                "meta.xml" => 3,
                _ => 2,
            },
            _ => p.StartsWith("docprops/", StringComparison.Ordinal) ? 1 : 0,
        };
    }

    /// <summary>Turns part paths into names a user understands: "Slide 3 notes", "Sheet 'Budget'", "Header".</summary>
    private sealed class PartNames
    {
        private readonly PackageType _type;
        private readonly Dictionary<string, string> _names = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _worksheets = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, int> _mediaOrder = new(StringComparer.OrdinalIgnoreCase);

        public PartNames(PackageType type, Dictionary<string, ZipArchiveEntry> entries)
        {
            _type = type;
            try
            {
                if (type == PackageType.PowerPoint)
                {
                    MapSlides(entries);
                }
                else if (type == PackageType.Excel)
                {
                    MapSheets(entries);
                }
            }
            catch (Exception e) when (e is XmlException or InvalidDataException or IOException)
            {
                // Naming is best effort; part paths are used instead.
            }
        }

        public bool IsWorksheet(string path) => _worksheets.Contains(path);

        /// <summary>Sort key so pictures are read in slide order (pictures not on a slide come last).</summary>
        public int MediaOrder(string path) => _mediaOrder.TryGetValue(path, out var n) ? n : int.MaxValue;

        public string DescribeMedia(string path) =>
            _names.TryGetValue(path, out var name) ? name : $"Picture {Path.GetFileName(path)}";

        public bool IsMainText(string path) =>
            _type == PackageType.Word ? path.StartsWith("word/", StringComparison.OrdinalIgnoreCase) : path.Equals("content.xml", StringComparison.OrdinalIgnoreCase);

        public string Describe(string path)
        {
            if (_names.TryGetValue(path, out var name))
            {
                return name;
            }

            var p = path.Replace('\\', '/');
            var file = Path.GetFileNameWithoutExtension(p);
            var folder = Path.GetDirectoryName(p)?.Replace('\\', '/') ?? "";
            if (p.StartsWith("docProps/", StringComparison.OrdinalIgnoreCase) || p.Equals("meta.xml", StringComparison.OrdinalIgnoreCase))
            {
                return "Document properties";
            }

            return (_type, folder.ToLowerInvariant(), file.ToLowerInvariant()) switch
            {
                (PackageType.Word, "word", "document") => "Body",
                (PackageType.Word, "word", var f) when f.StartsWith("header", StringComparison.Ordinal) => "Header",
                (PackageType.Word, "word", var f) when f.StartsWith("footer", StringComparison.Ordinal) => "Footer",
                (PackageType.Word, "word", "footnotes") => "Footnotes",
                (PackageType.Word, "word", "endnotes") => "Endnotes",
                (PackageType.Word, "word", var f) when f.StartsWith("comments", StringComparison.Ordinal) => "Comments",
                (PackageType.Word, "word/glossary", _) => "Building blocks",
                (PackageType.OpenDocument, "", "content") => "Body",
                (PackageType.OpenDocument, "", "styles") => "Header/footer",
                (_, var d, _) when d.EndsWith("charts", StringComparison.Ordinal) => "Chart",
                (_, var d, _) when d.EndsWith("diagrams", StringComparison.Ordinal) => "SmartArt",
                (_, var d, _) when d.EndsWith("comments", StringComparison.Ordinal) => "Comments",
                (_, var d, _) when d.EndsWith("drawings", StringComparison.Ordinal) => "Drawing/text box",
                (PackageType.PowerPoint, var d, _) when d.Contains("master", StringComparison.Ordinal) => "Slide master",
                (PackageType.PowerPoint, var d, _) when d.Contains("layout", StringComparison.Ordinal) => "Slide layout",
                (PackageType.Excel, "xl", "workbook") => "Workbook (names)",
                _ => p,
            };
        }

        private void MapSlides(Dictionary<string, ZipArchiveEntry> entries)
        {
            var rels = ReadRelationships(entries, "ppt/presentation.xml");
            var number = 0;
            foreach (var id in ReadAttributeValues(entries["ppt/presentation.xml"], "sldId", "id", "http://schemas.openxmlformats.org/officeDocument/2006/relationships"))
            {
                if (!rels.TryGetValue(id, out var slide))
                {
                    continue;
                }

                number++;
                _names[slide] = $"Slide {number}";
                foreach (var target in ReadRelationships(entries, slide).Values)
                {
                    var folder = Path.GetDirectoryName(target)?.Replace('\\', '/').ToLowerInvariant() ?? "";
                    var label = folder switch
                    {
                        _ when folder.EndsWith("notesslides", StringComparison.Ordinal) => "notes",
                        _ when folder.EndsWith("charts", StringComparison.Ordinal) => "chart",
                        _ when folder.EndsWith("diagrams", StringComparison.Ordinal) => "SmartArt",
                        _ when folder.EndsWith("comments", StringComparison.Ordinal) => "comments",
                        _ when folder.EndsWith("media", StringComparison.Ordinal) => "picture",
                        _ => null,
                    };
                    if (label is not null && _names.TryAdd(target, $"Slide {number} {label}") && label == "picture")
                    {
                        _mediaOrder[target] = number;
                    }
                }
            }
        }

        private void MapSheets(Dictionary<string, ZipArchiveEntry> entries)
        {
            var rels = ReadRelationships(entries, "xl/workbook.xml");
            using var stream = entries["xl/workbook.xml"].Open();
            using var reader = XmlReader.Create(stream, ReaderSettings);
            while (reader.Read())
            {
                if (reader.NodeType != XmlNodeType.Element || reader.LocalName != "sheet")
                {
                    continue;
                }

                var name = reader.GetAttribute("name") ?? "?";
                var id = reader.GetAttribute("id", "http://schemas.openxmlformats.org/officeDocument/2006/relationships");
                if (id is not null && rels.TryGetValue(id, out var target))
                {
                    _names[target] = $"Sheet '{name}'";
                    _worksheets.Add(target);
                }
            }

            // Worksheets not listed in the workbook (rare) are still searched as sheets.
            foreach (var path in entries.Keys.Where(k => k.StartsWith("xl/worksheets/", StringComparison.OrdinalIgnoreCase) && k.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)))
            {
                if (_worksheets.Add(path))
                {
                    _names[path] = $"Sheet ({Path.GetFileNameWithoutExtension(path)})";
                }
            }
        }

        private static IEnumerable<string> ReadAttributeValues(ZipArchiveEntry entry, string element, string attribute, string ns)
        {
            using var stream = entry.Open();
            using var reader = XmlReader.Create(stream, ReaderSettings);
            var values = new List<string>();
            while (reader.Read())
            {
                if (reader.NodeType == XmlNodeType.Element && reader.LocalName == element && reader.GetAttribute(attribute, ns) is { } value)
                {
                    values.Add(value);
                }
            }

            return values;
        }

        /// <summary>Relationship id → absolute part path for the given part.</summary>
        private static Dictionary<string, string> ReadRelationships(Dictionary<string, ZipArchiveEntry> entries, string part)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            var folder = Path.GetDirectoryName(part)?.Replace('\\', '/') ?? "";
            var relsPath = (folder.Length > 0 ? folder + "/" : "") + "_rels/" + Path.GetFileName(part) + ".rels";
            if (!entries.TryGetValue(relsPath, out var rels))
            {
                return result;
            }

            using var stream = rels.Open();
            using var reader = XmlReader.Create(stream, ReaderSettings);
            while (reader.Read())
            {
                if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "Relationship"
                    && reader.GetAttribute("Id") is { } id && reader.GetAttribute("Target") is { } target
                    && reader.GetAttribute("TargetMode") != "External")
                {
                    result[id] = Resolve(folder, target);
                }
            }

            return result;
        }

        private static string Resolve(string folder, string target)
        {
            if (target.StartsWith('/'))
            {
                return target.TrimStart('/');
            }

            var parts = new List<string>(folder.Split('/', StringSplitOptions.RemoveEmptyEntries));
            foreach (var segment in target.Split('/'))
            {
                if (segment == "..")
                {
                    if (parts.Count > 0)
                    {
                        parts.RemoveAt(parts.Count - 1);
                    }
                }
                else if (segment is not ("." or ""))
                {
                    parts.Add(segment);
                }
            }

            return string.Join('/', parts);
        }
    }
}

/// <summary>Orders "slide2" before "slide10".</summary>
internal sealed class NaturalComparer : IComparer<string>
{
    public static NaturalComparer Instance { get; } = new();

    public int Compare(string? x, string? y)
    {
        if (x is null || y is null)
        {
            return string.Compare(x, y, StringComparison.OrdinalIgnoreCase);
        }

        int i = 0, j = 0;
        while (i < x.Length && j < y.Length)
        {
            if (char.IsDigit(x[i]) && char.IsDigit(y[j]))
            {
                var si = i;
                var sj = j;
                while (i < x.Length && char.IsDigit(x[i]))
                {
                    i++;
                }

                while (j < y.Length && char.IsDigit(y[j]))
                {
                    j++;
                }

                var a = x[si..i].TrimStart('0');
                var b = y[sj..j].TrimStart('0');
                var c = a.Length != b.Length ? a.Length.CompareTo(b.Length) : string.CompareOrdinal(a, b);
                if (c != 0)
                {
                    return c;
                }
            }
            else
            {
                var c = char.ToUpperInvariant(x[i]).CompareTo(char.ToUpperInvariant(y[j]));
                if (c != 0)
                {
                    return c;
                }

                i++;
                j++;
            }
        }

        return (x.Length - i).CompareTo(y.Length - j);
    }
}
