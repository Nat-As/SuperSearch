using SuperSearch.Core.Filtering;
using SuperSearch.Core.Matching;
using SuperSearch.Core.Ocr;

namespace SuperSearch.Core.Scanning;

public sealed record ScanOptions
{
    public required IReadOnlyList<string> Roots { get; init; }

    public required IReadOnlyList<SearchTerm> Terms { get; init; }

    /// <summary>Enabled blacklist rules (as typed by the user; invalid rules are rejected at start).</summary>
    public IReadOnlyList<string> Blacklist { get; init; } = [];

    /// <summary>Folder that receives a new timestamped run folder with the results.</summary>
    public required string OutputFolder { get; init; }

    /// <summary>Other folders that must never be searched (for example the settings folder).</summary>
    public IReadOnlyList<string> AlsoExclude { get; init; } = [];

    /// <summary>Record every term in every location instead of stopping at a file's first hit.</summary>
    public bool AllHits { get; init; }

    /// <summary>Also match terms against file names.</summary>
    public bool MatchFileNames { get; init; } = true;

    /// <summary>Files larger than this are reported and not opened.</summary>
    public long MaxFileBytes { get; init; } = 2L * 1024 * 1024 * 1024;

    /// <summary>Parallel file workers; 0 means one per logical processor.</summary>
    public int Workers { get; init; }

    /// <summary>Read text in pictures, scanned PDF pages and pictures inside documents. Null switches OCR off.</summary>
    public OcrSettings? Ocr { get; init; } = new();

    /// <summary>With OCR, twice as many workers as processors: while some wait for the OCR engine, others keep
    /// searching text files, so cheap files are not held up behind pictures.</summary>
    internal int EffectiveWorkers(bool ocr) => Workers > 0 ? Workers : Math.Max(2, Environment.ProcessorCount) * (ocr ? 2 : 1);

    /// <summary>Parses and checks the blacklist; throws <see cref="ScanSetupException"/> naming the first bad rule.</summary>
    internal IReadOnlyList<BlacklistRule> ParseBlacklist()
    {
        var rules = Blacklist.Where(t => !string.IsNullOrWhiteSpace(t)).Select(BlacklistRule.Parse).ToList();
        var bad = rules.FirstOrDefault(r => !r.IsValid);
        if (bad is not null)
        {
            throw new ScanSetupException($"Blacklist rule \"{bad.Text}\" cannot be used: {bad.Error}");
        }

        return rules;
    }
}

/// <summary>The search cannot start; the message is written for the user.</summary>
public sealed class ScanSetupException(string message) : Exception(message);
