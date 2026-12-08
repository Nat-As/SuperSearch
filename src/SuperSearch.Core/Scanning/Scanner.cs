using System.Threading.Channels;
using SuperSearch.Core.Extraction;
using SuperSearch.Core.Filtering;
using SuperSearch.Core.IO;
using SuperSearch.Core.Matching;
using SuperSearch.Core.Ocr;
using SuperSearch.Core.Output;

namespace SuperSearch.Core.Scanning;

/// <summary>
/// Runs one search: plans the progress units, enumerates folders (pruning blacklisted ones before
/// descending), and searches files on parallel workers. Never writes anywhere except the run folder.
/// </summary>
public sealed class Scanner
{
    private static readonly EnumerationOptions Enumeration = new()
    {
        RecurseSubdirectories = false,
        IgnoreInaccessible = false,
        AttributesToSkip = 0, // hidden and system files are searched too
        ReturnSpecialDirectories = false,
        MatchType = MatchType.Win32,
    };

    private readonly ScanOptions _options;
    private readonly TermSet _terms;
    private readonly PathFilter _filter;
    private readonly IReadOnlyList<string> _roots;
    private readonly OcrService? _ocr;
    private readonly string _ocrStatus;
    private readonly string _ocrUnavailableReason;
    private CsvLog? _results;
    private CsvLog? _skipped;

    /// <summary>Validates everything up front; throws <see cref="ScanSetupException"/> with a user-facing message.</summary>
    public Scanner(ScanOptions options)
    {
        _options = options;
        try
        {
            _terms = new TermSet(options.Terms);
        }
        catch (ArgumentException e)
        {
            throw new ScanSetupException(e.Message);
        }

        var rules = options.ParseBlacklist();
        if (string.IsNullOrWhiteSpace(options.OutputFolder))
        {
            throw new ScanSetupException("Choose a folder for the results.");
        }

        string output;
        try
        {
            output = PathNormalizer.Normalize(options.OutputFolder);
        }
        catch (ArgumentException e)
        {
            throw new ScanSetupException("Results folder: " + e.Message);
        }

        var always = new List<(string, string)> { (output, "SuperSearch results folder") };
        always.AddRange(options.AlsoExclude.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => (p, "SuperSearch settings folder")));
        _filter = new PathFilter(rules, always);
        _roots = ResolveRoots(options.Roots, _filter);
        OutputParent = output;
        if (options.Ocr is null)
        {
            _ocrStatus = "off";
            _ocrUnavailableReason = "text recognition (OCR) is switched off";
        }
        else
        {
            _ocr = OcrService.TryCreate(options.Ocr, out _ocrStatus);
            _ocrUnavailableReason = "OCR is not available on this PC";
        }

        Session = NewSession("");
    }

    public ScanSession Session { get; private set; }

    /// <summary>Whether text in pictures will be read, in words for the user.</summary>
    public string OcrStatus => _ocrStatus;

    private ScanSession NewSession(string runFolder) =>
        new(_terms.Terms, _options.EffectiveWorkers(_ocr is not null), runFolder) { Ocr = _ocr, OcrStatus = _ocrStatus };

    internal string OutputParent { get; }

    /// <summary>Test hook: called for every folder the enumerator opens.</summary>
    internal Action<string>? OnDirectoryOpened { get; set; }

    public async Task<ScanSession> RunAsync(CancellationToken cancellationToken = default)
    {
        var runFolder = OutputFiles.CreateRunFolder(OutputParent, DateTime.Now);
        Session = NewSession(runFolder);
        var session = Session;
        session.StartClock();
        using var summaryTimer = new Timer(_ => SaveSummary(), null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
        try
        {
            _results = new CsvLog(session.ResultsPath, flushEachRow: true, "Folder", "File", "Term", "Location", "Type", "Size (bytes)", "Modified", "Full path");
            _skipped = new CsvLog(session.SkippedPath, flushEachRow: false, "Folder", "File", "Status", "Reason", "Size (bytes)", "Full path");

            session.Phase = ScanPhase.Planning;
            await Task.Run(() => Plan(session, cancellationToken), cancellationToken).ConfigureAwait(false);

            session.Phase = ScanPhase.Searching;
            var channel = Channel.CreateBounded<FileJob>(new BoundedChannelOptions(4096) { SingleWriter = true, FullMode = BoundedChannelFullMode.Wait });
            // Dedicated threads: OCR waits synchronously, and blocking pool threads could starve the
            // asynchronous completions that OCR itself relies on.
            var workers = Enumerable.Range(0, session.ActiveFiles.Length)
                .Select(i => Task.Factory.StartNew(() => Worker(i, channel.Reader, session, cancellationToken), cancellationToken, TaskCreationOptions.LongRunning, TaskScheduler.Default))
                .ToArray();
            try
            {
                await Task.Run(() => ProduceAsync(channel.Writer, session, cancellationToken), cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                channel.Writer.TryComplete();
            }

            await Task.WhenAll(workers).ConfigureAwait(false);
            session.Phase = ScanPhase.Finished;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            session.Phase = ScanPhase.Stopped;
        }
        catch (Exception e)
        {
            session.FailureMessage = e.Message;
            session.Phase = ScanPhase.Failed;
            throw;
        }
        finally
        {
            session.StopClock();
            session.CurrentDirectory = null;
            Array.Clear(session.ActiveFiles);
            await summaryTimer.DisposeAsync().ConfigureAwait(false);
            _results?.Dispose();
            _skipped?.Dispose();
            SaveSummary();
        }

        return session;
    }

    private void SaveSummary()
    {
        try
        {
            _results?.Flush();
            _skipped?.Flush();
        }
        catch (ObjectDisposedException)
        {
            // Finished between the timer firing and the flush.
        }

        if (Session.RunFolder.Length > 0)
        {
            OutputFiles.WriteAtomic(Session.SummaryPath, SummaryWriter.Render(Session, _options));
        }
    }

    // ------------------------------------------------------------------ setup

    private static List<string> ResolveRoots(IReadOnlyList<string> raw, PathFilter filter)
    {
        var roots = new List<string>();
        foreach (var item in raw.Where(r => !string.IsNullOrWhiteSpace(r)))
        {
            string root;
            try
            {
                root = PathNormalizer.Normalize(item);
            }
            catch (ArgumentException e)
            {
                throw new ScanSetupException(e.Message);
            }

            if (!new DirectoryInfo(root).Exists)
            {
                throw new ScanSetupException($"The folder \"{item}\" does not exist or cannot be opened.");
            }

            if (filter.IsBlockedNormalized(root, out var reason))
            {
                throw new ScanSetupException($"The folder \"{root}\" is excluded by {reason}. Remove or switch off that rule to search it.");
            }

            roots.Add(root);
        }

        if (roots.Count == 0)
        {
            throw new ScanSetupException("Add at least one folder to search.");
        }

        // Drop duplicates and folders inside another chosen folder: each file is searched once.
        var distinct = roots.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return distinct.Where(r => !distinct.Any(o => !o.Equals(r, StringComparison.OrdinalIgnoreCase) && PathNormalizer.IsSameOrInside(r, o))).ToList();
    }

    // ------------------------------------------------------------------ planning

    private void Plan(ScanSession session, CancellationToken ct)
    {
        var tree = new List<TreeNode>();
        var units = new List<WorkUnit>();
        foreach (var root in _roots)
        {
            var rootNode = new TreeNode(root, root, 0) { Unit = new WorkUnit(root, recursive: false) };
            units.Add(rootNode.Unit);
            tree.Add(rootNode);
            foreach (var level1 in ListSubdirectories(rootNode, session, ct))
            {
                if (level1.ExcludedReason is not null || level1.Unreadable)
                {
                    continue;
                }

                level1.Unit = new WorkUnit(level1.Path, recursive: false);
                units.Add(level1.Unit);
                foreach (var level2 in ListSubdirectories(level1, session, ct))
                {
                    if (level2.ExcludedReason is null && !level2.Unreadable)
                    {
                        level2.Unit = new WorkUnit(level2.Path, recursive: true);
                        units.Add(level2.Unit);
                    }
                }
            }
        }

        session.Tree = tree;
        session.Units = units;
    }

    private List<TreeNode> ListSubdirectories(TreeNode parent, ScanSession session, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var children = new List<TreeNode>();
        try
        {
            foreach (var dir in new DirectoryInfo(parent.Path).EnumerateDirectories("*", Enumeration))
            {
                var path = dir.FullName;
                if (IsLink(dir))
                {
                    RecordFolder(session, path, SkipStatus.ExcludedFolder, "link or junction (not followed)");
                    continue;
                }

                var node = new TreeNode(dir.Name, path, parent.Depth + 1);
                if (_filter.IsBlockedNormalized(path, out var reason))
                {
                    node.ExcludedReason = reason;
                    RecordFolder(session, path, SkipStatus.ExcludedFolder, reason);
                }

                children.Add(node);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            parent.Unreadable = parent.Depth > 0;
            RecordFolder(session, parent.Path, SkipStatus.UnreadableFolder, e.Message);
        }

        children.Sort((a, b) => NaturalComparer.Instance.Compare(a.Name, b.Name));
        foreach (var child in children)
        {
            parent.Add(child);
        }

        return children;
    }

    private static bool IsLink(FileSystemInfo info) =>
        (info.Attributes & FileAttributes.ReparsePoint) != 0 && info.LinkTarget is not null;

    // ------------------------------------------------------------------ enumeration (producer)

    private readonly record struct FileJob(FileInfo File, WorkUnit Unit);

    private async Task ProduceAsync(ChannelWriter<FileJob> writer, ScanSession session, CancellationToken ct)
    {
        foreach (var unit in session.Units)
        {
            ct.ThrowIfCancellationRequested();
            unit.Start();
            var pending = new Stack<string>();
            pending.Push(unit.Path);
            while (pending.Count > 0)
            {
                var dir = pending.Pop();
                session.CurrentDirectory = dir;
                session.CountDirectory();
                OnDirectoryOpened?.Invoke(dir);
                var files = new List<FileInfo>();
                try
                {
                    foreach (var entry in new DirectoryInfo(dir).EnumerateFileSystemInfos("*", Enumeration))
                    {
                        if (entry is FileInfo file)
                        {
                            files.Add(file);
                        }
                        else if (unit.Recursive && entry is DirectoryInfo sub)
                        {
                            if (IsLink(sub))
                            {
                                RecordFolder(session, sub.FullName, SkipStatus.ExcludedFolder, "link or junction (not followed)");
                            }
                            else if (_filter.IsBlockedNormalized(sub.FullName, out var reason))
                            {
                                RecordFolder(session, sub.FullName, SkipStatus.ExcludedFolder, reason);
                            }
                            else
                            {
                                pending.Push(sub.FullName);
                            }
                        }
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                {
                    RecordFolder(session, dir, SkipStatus.UnreadableFolder, e.Message);
                }

                foreach (var file in files)
                {
                    unit.FileQueued();
                    session.CountFound();
                    await writer.WriteAsync(new FileJob(file, unit), ct).ConfigureAwait(false);
                }
            }

            unit.EnumerationFinished();
        }
    }

    // ------------------------------------------------------------------ searching (consumers)

    private void Worker(int slot, ChannelReader<FileJob> reader, ScanSession session, CancellationToken ct)
    {
        foreach (var job in reader.ReadAllAsync(ct).ToBlockingEnumerable(ct))
        {
            session.ActiveFiles[slot] = job.File.FullName;
            try
            {
                SearchFile(job.File, session, ct);
            }
            finally
            {
                session.ActiveFiles[slot] = null;
                job.Unit.FileFinished();
            }
        }
    }

    internal void SearchFile(FileInfo file, ScanSession session, CancellationToken ct)
    {
        var path = file.FullName;
        long size;
        FileAttributes attributes;
        DateTime modified;
        try
        {
            size = file.Length;
            attributes = file.Attributes;
            modified = file.LastWriteTimeUtc;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Skip(session, path, SkipStatus.Error, "could not read file details", e.Message, null);
            return;
        }

        if (ReadOnlyFile.IsCloudOnly(attributes))
        {
            Skip(session, path, SkipStatus.Skipped, "online-only cloud file (opening it would download it)", null, size);
            return;
        }

        var ctx = new SearchContext(_terms, _options.AllHits, ct) { Ocr = _ocr, OcrUnavailableReason = _ocrUnavailableReason };
        var ext = Path.GetExtension(path).ToLowerInvariant();
        var type = ext.Length > 1 ? ext[1..] : "(none)";
        if (_options.MatchFileNames)
        {
            ctx.Search(Path.GetFileName(path).Replace('_', ' '), "File name");
        }

        if (!ctx.Done)
        {
            if (size > _options.MaxFileBytes)
            {
                Finish(session, path, ctx, type, size, modified, skipReason: $"larger than the {_options.MaxFileBytes / (1024 * 1024):N0} MB limit");
                return;
            }

            try
            {
                var outcome = SearchContent(path, ext, ctx);
                if (outcome is not null)
                {
                    Finish(session, path, ctx, type, size, modified, skipReason: outcome);
                    return;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (ExtractionException e)
            {
                FinishWithError(session, path, ctx, type, size, modified, e.Message, e.Message);
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                FinishWithError(session, path, ctx, type, size, modified, "could not open the file", e.Message);
                return;
            }
            catch (Exception e)
            {
                // Damaged or unusual content: report it, never stop the search.
                FinishWithError(session, path, ctx, type, size, modified, "could not read the content (damaged or unsupported)", e.Message);
                return;
            }
        }

        session.CountSearched(size);
        Finish(session, path, ctx, type, size, modified, skipReason: null);
    }

    /// <summary>Searches the file's content. Returns null when searched, or the reason it was not.</summary>
    private static string? SearchContent(string path, string ext, SearchContext ctx)
    {
        using var stream = ReadOnlyFile.Open(path);
        var headBuffer = new byte[FileClassifier.HeadSize];
        var headLength = stream.ReadAtLeast(headBuffer, headBuffer.Length, throwOnEndOfStream: false);
        var head = headBuffer.AsSpan(0, headLength);
        var kind = FileClassifier.Classify(ext, head);
        if (kind is FileKind.Text or FileKind.ZipPackage or FileKind.Pdf)
        {
            stream.Position = 0;
        }

        switch (kind)
        {
            case FileKind.Text:
                if (ext is ".eml" or ".mht" or ".mhtml")
                {
                    ctx.Note("email/web archive searched as raw text: encoded parts and attachments are not decoded in this version");
                }

                TextExtractor.Extract(stream, head, ctx);
                return null;
            case FileKind.ZipPackage:
                return PackageExtractor.Extract(stream, ctx) == PackageExtractor.Result.NotADocument
                    ? "zip archive (contents not searched in this version)"
                    : null;
            case FileKind.Pdf:
                PdfExtractor.Extract(stream, ctx);
                return null;
            case FileKind.Image:
                return SearchPicture(stream, ext, ctx);
            case FileKind.OleCompound:
                return ext switch
                {
                    ".doc" or ".dot" => "legacy Word .doc (not supported in this version)",
                    ".xls" or ".xlt" => "legacy Excel .xls (not supported in this version)",
                    ".ppt" or ".pps" or ".pot" => "legacy PowerPoint .ppt (not supported in this version)",
                    ".msg" or ".oft" => "Outlook message (not supported in this version)",
                    ".docx" or ".xlsx" or ".pptx" or ".docm" or ".xlsm" or ".pptm" => "password-protected Office file",
                    _ => "legacy Office/compound file (not supported in this version)",
                };
            case FileKind.Archive:
                return "compressed archive (contents not searched in this version)";
            default:
                return $"binary file type not supported ({(ext.Length > 0 ? ext : "no extension")})";
        }
    }

    private const long MaxPictureFileBytes = 512L * 1024 * 1024;

    /// <summary>Reads a picture file with OCR. Returns null when read, or why it was not.</summary>
    private static string? SearchPicture(Stream stream, string ext, SearchContext ctx)
    {
        if (ctx.Ocr is null)
        {
            return "picture not read: " + ctx.OcrUnavailableReason;
        }

        if (stream.Length > MaxPictureFileBytes)
        {
            return "picture too large to read with OCR";
        }

        stream.Position = 0;
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return ctx.Ocr.Search(bytes, ctx, "Picture") switch
        {
            OcrOutcome.Unsupported => $"picture format Windows cannot decode ({(ext.Length > 0 ? ext : "no extension")})",
            OcrOutcome.Failed => throw new ExtractionException("OCR failed or took too long"),
            _ => null,
        };
    }

    private void Finish(ScanSession session, string path, SearchContext ctx, string type, long size, DateTime modified, string? skipReason)
    {
        if (ctx.Hits.Count > 0)
        {
            session.CountHits(ctx.Hits.Count);
            foreach (var hit in ctx.Hits)
            {
                var row = new ResultRow(path, hit.Term.Text, hit.Location, type, size, modified);
                _results!.WriteRow(row.Folder, row.FileName, row.Term, row.Location, row.FileType, size.ToString(System.Globalization.CultureInfo.InvariantCulture), modified.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture), path);
                session.NewResults.Enqueue(row);
            }
        }

        // A file with a hit in first-hit mode needs nothing more; otherwise report what was not searched.
        if (skipReason is not null && !ctx.Done)
        {
            Skip(session, path, SkipStatus.Skipped, skipReason, null, size);
        }
        else if (ctx.Notes.Count > 0 && !ctx.Done)
        {
            Skip(session, path, SkipStatus.PartlySearched, Generalize(ctx.Notes[0]), string.Join("; ", ctx.Notes), size);
        }
    }

    private void FinishWithError(ScanSession session, string path, SearchContext ctx, string type, long size, DateTime modified, string reasonKey, string detail)
    {
        Finish(session, path, ctx, type, size, modified, skipReason: null);
        if (!ctx.Done)
        {
            Skip(session, path, SkipStatus.Error, reasonKey, detail, size);
        }
    }

    private void Skip(ScanSession session, string path, SkipStatus status, string reasonKey, string? detail, long? size)
    {
        var row = new SkipRow(path, status, detail ?? reasonKey, size);
        session.CountSkip(row, reasonKey);
        _skipped!.WriteRow(row.Folder, row.FileName, row.StatusText, row.Reason, size?.ToString(System.Globalization.CultureInfo.InvariantCulture), path);
        session.NewSkips.Enqueue(row);
    }

    private void RecordFolder(ScanSession session, string path, SkipStatus status, string reason)
    {
        var key = status == SkipStatus.ExcludedFolder ? "folder excluded: " + reason : "folder could not be opened";
        Skip(session, path, status, key, reason, null);
    }

    /// <summary>Groups detailed notes into a few reasons for the summary.</summary>
    private static string Generalize(string note) => note switch
    {
        _ when note.Contains("no text layer", StringComparison.Ordinal) => "PDF pages without text not read (OCR off or unavailable)",
        _ when note.Contains("whose text was not read", StringComparison.Ordinal) || note.Contains("picture(s) were not read", StringComparison.Ordinal) => "pictures inside the document not read (OCR off or unavailable)",
        _ when note.Contains("vector picture", StringComparison.Ordinal) => "vector pictures (EMF/WMF) not read",
        _ when note.Contains("could not be read by OCR", StringComparison.Ordinal) || note.Contains("OCR could not read", StringComparison.Ordinal) => "pictures or pages OCR could not read",
        _ when note.Contains("could not be rendered", StringComparison.Ordinal) => "PDF pages that could not be rendered for OCR",
        _ when note.Contains("raw text", StringComparison.Ordinal) => "email searched as raw text",
        _ => "part of the document could not be read",
    };
}
