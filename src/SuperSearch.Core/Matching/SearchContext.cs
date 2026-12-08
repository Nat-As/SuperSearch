namespace SuperSearch.Core.Matching;

public sealed record Hit(SearchTerm Term, string Location);

/// <summary>
/// Collects hits for one file. Extractors push text into it; it tells them when to stop
/// (first-hit mode stops at the first match; all-hits mode records each term once per location).
/// Also collects notes about anything that could not be searched inside the file.
/// </summary>
public sealed class SearchContext
{
    private readonly HashSet<(SearchTerm, string)> _seen = [];
    private readonly List<Hit> _hits = [];
    private readonly List<string> _notes = [];

    public SearchContext(TermSet terms, bool allHits, CancellationToken cancellationToken)
    {
        Terms = terms;
        AllHits = allHits;
        CancellationToken = cancellationToken;
    }

    public TermSet Terms { get; }

    /// <summary>Reads text in pictures; null when OCR is switched off or not available.</summary>
    public global::SuperSearch.Core.Ocr.OcrService? Ocr { get; init; }

    /// <summary>Why OCR is not available, for notes ("switched off", "no OCR language", ...).</summary>
    public string OcrUnavailableReason { get; init; } = "text recognition (OCR) is switched off";

    public bool AllHits { get; }

    public CancellationToken CancellationToken { get; }

    public IReadOnlyList<Hit> Hits => _hits;

    /// <summary>Things inside the file that were not searched (for example images awaiting OCR).</summary>
    public IReadOnlyList<string> Notes => _notes;

    /// <summary>True once the file needs no more searching.</summary>
    public bool Done => !AllHits && _hits.Count > 0;

    /// <summary>Searches <paramref name="text"/>; returns true when the caller should stop extracting.</summary>
    public bool Search(string? text, string location) => Search(text, _ => location);

    /// <summary>Searches <paramref name="text"/>, asking <paramref name="locationAt"/> for the location of a match at a given index.</summary>
    public bool Search(string? text, Func<int, string> locationAt)
    {
        CancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrEmpty(text) || Done)
        {
            return Done;
        }

        if (!AllHits)
        {
            if (Terms.FindFirst(text) is { } first)
            {
                Add(first.Term, locationAt(first.Index));
            }

            return Done;
        }

        foreach (var m in Terms.FindAll(text))
        {
            Add(m.Term, locationAt(m.Index));
        }

        return false;
    }

    /// <summary>Text put in front of every location and note, for content inside a container
    /// (for example "Attachment 'report.pdf' > ").</summary>
    public string Prefix { get; private set; } = "";

    /// <summary>Adds <paramref name="prefix"/> to locations until the returned scope is disposed.</summary>
    public IDisposable WithPrefix(string prefix)
    {
        var previous = Prefix;
        Prefix = previous + prefix;
        return new PrefixScope(this, previous);
    }

    /// <summary>Records a hit found by other means (for example a pre-computed shared-string match).</summary>
    public void Add(SearchTerm term, string location)
    {
        location = Prefix + location;
        if (_seen.Add((term, location)))
        {
            _hits.Add(new Hit(term, location));
        }
    }

    public void Note(string note)
    {
        note = Prefix + note;
        if (!_notes.Contains(note))
        {
            _notes.Add(note);
        }
    }

    private sealed class PrefixScope(SearchContext owner, string previous) : IDisposable
    {
        public void Dispose() => owner.Prefix = previous;
    }
}
