using System.Collections.Concurrent;
using System.Diagnostics;
using SuperSearch.Core.Matching;

namespace SuperSearch.Core.Scanning;

public enum ScanPhase
{
    Starting,
    Planning,
    Searching,
    Finished,
    Stopped,
    Failed,
}

public sealed record ResultRow(string FullPath, string Term, string Location, string FileType, long Size, DateTime ModifiedUtc)
{
    public string FileName => Path.GetFileName(FullPath);

    public string Folder => Path.GetDirectoryName(FullPath) ?? "";
}

public enum SkipStatus
{
    Skipped,
    PartlySearched,
    Error,
    ExcludedFolder,
    UnreadableFolder,
}

public sealed record SkipRow(string FullPath, SkipStatus Status, string Reason, long? Size)
{
    public string FileName => Path.GetFileName(FullPath);

    public string Folder => Path.GetDirectoryName(FullPath) ?? "";

    public string StatusText => Status switch
    {
        SkipStatus.PartlySearched => "Partly searched",
        SkipStatus.ExcludedFolder => "Excluded folder",
        SkipStatus.UnreadableFolder => "Unreadable folder",
        _ => Status.ToString(),
    };
}

/// <summary>
/// Live, thread-safe state of one search. The engine updates it; a UI polls it a few times a
/// second (no events to marshal) and drains the result/skip queues.
/// </summary>
public sealed class ScanSession
{
    private readonly Stopwatch _clock = new();
    private readonly ConcurrentDictionary<string, int> _skipReasons = new();
    private volatile ScanPhase _phase = ScanPhase.Starting;
    private volatile IReadOnlyList<TreeNode> _tree = [];
    private volatile IReadOnlyList<WorkUnit> _units = [];
    private volatile string? _currentDirectory;
    private long _filesFound, _filesSearched, _filesWithHits, _hits, _filesSkipped, _filesPartial, _filesFailed;
    private long _dirsTraversed, _dirsExcluded, _dirsUnreadable, _bytesSearched;

    internal ScanSession(IReadOnlyList<SearchTerm> terms, int workers, string runFolder)
    {
        Terms = terms;
        ActiveFiles = new string?[workers];
        RunFolder = runFolder;
        StartedLocal = DateTime.Now;
    }

    public IReadOnlyList<SearchTerm> Terms { get; }

    internal global::SuperSearch.Core.Ocr.OcrService? Ocr { get; init; }

    /// <summary>"off", a description of the OCR engine, or why OCR is not available.</summary>
    public string OcrStatus { get; init; } = "off";

    public bool OcrEnabled => Ocr is not null;

    /// <summary>Pictures, frames and PDF pages read with OCR (each counted once, however many passes).</summary>
    public long PicturesRead => Ocr?.PicturesRead ?? 0;

    public long OcrFailures => Ocr?.Failures ?? 0;

    public DateTime StartedLocal { get; }

    public string RunFolder { get; }

    public string ResultsPath => Path.Combine(RunFolder, "results.csv");

    public string SkippedPath => Path.Combine(RunFolder, "skipped.csv");

    public string SummaryPath => Path.Combine(RunFolder, "summary.txt");

    public ScanPhase Phase { get => _phase; internal set => _phase = value; }

    public bool IsRunning => Phase is ScanPhase.Starting or ScanPhase.Planning or ScanPhase.Searching;

    public string? FailureMessage { get; internal set; }

    public TimeSpan Elapsed => _clock.Elapsed;

    public IReadOnlyList<TreeNode> Tree { get => _tree; internal set => _tree = value; }

    public IReadOnlyList<WorkUnit> Units { get => _units; internal set => _units = value; }

    public string? CurrentDirectory { get => _currentDirectory; internal set => _currentDirectory = value; }

    /// <summary>The file each worker is on right now (null when idle).</summary>
    public string?[] ActiveFiles { get; }

    public ConcurrentQueue<ResultRow> NewResults { get; } = new();

    public ConcurrentQueue<SkipRow> NewSkips { get; } = new();

    public long FilesFound => Interlocked.Read(ref _filesFound);

    public long FilesSearched => Interlocked.Read(ref _filesSearched);

    public long FilesWithHits => Interlocked.Read(ref _filesWithHits);

    public long Hits => Interlocked.Read(ref _hits);

    public long FilesSkipped => Interlocked.Read(ref _filesSkipped);

    public long FilesPartlySearched => Interlocked.Read(ref _filesPartial);

    public long FilesFailed => Interlocked.Read(ref _filesFailed);

    public long DirectoriesTraversed => Interlocked.Read(ref _dirsTraversed);

    public long DirectoriesExcluded => Interlocked.Read(ref _dirsExcluded);

    public long DirectoriesUnreadable => Interlocked.Read(ref _dirsUnreadable);

    public long BytesSearched => Interlocked.Read(ref _bytesSearched);

    public IReadOnlyDictionary<string, int> SkipReasons => _skipReasons;

    public int UnitsComplete => Units.Count(u => u.Status == UnitStatus.Complete);

    /// <summary>0..1: completed units plus partial credit for units in progress.</summary>
    public double Progress
    {
        get
        {
            var units = Units;
            if (Phase == ScanPhase.Finished)
            {
                return 1;
            }

            return units.Count == 0 ? 0 : units.Sum(u => u.Fraction) / units.Count;
        }
    }

    /// <summary>Rough time remaining, once enough progress has been made to estimate.</summary>
    public TimeSpan? EstimatedRemaining
    {
        get
        {
            var p = Progress;
            if (!IsRunning || p < 0.02 || Elapsed < TimeSpan.FromSeconds(5))
            {
                return null;
            }

            return TimeSpan.FromSeconds(Elapsed.TotalSeconds * (1 - p) / p);
        }
    }

    internal void StartClock() => _clock.Start();

    internal void StopClock() => _clock.Stop();

    internal void CountFound() => Interlocked.Increment(ref _filesFound);

    internal void CountSearched(long bytes)
    {
        Interlocked.Increment(ref _filesSearched);
        Interlocked.Add(ref _bytesSearched, bytes);
    }

    internal void CountHits(int hits)
    {
        Interlocked.Increment(ref _filesWithHits);
        Interlocked.Add(ref _hits, hits);
    }

    internal void CountDirectory() => Interlocked.Increment(ref _dirsTraversed);

    internal void CountSkip(SkipRow row, string reasonKey)
    {
        switch (row.Status)
        {
            case SkipStatus.Skipped:
                Interlocked.Increment(ref _filesSkipped);
                break;
            case SkipStatus.PartlySearched:
                Interlocked.Increment(ref _filesPartial);
                break;
            case SkipStatus.Error:
                Interlocked.Increment(ref _filesFailed);
                break;
            case SkipStatus.ExcludedFolder:
                Interlocked.Increment(ref _dirsExcluded);
                break;
            case SkipStatus.UnreadableFolder:
                Interlocked.Increment(ref _dirsUnreadable);
                break;
        }

        _skipReasons.AddOrUpdate(reasonKey, 1, (_, n) => n + 1);
    }
}
