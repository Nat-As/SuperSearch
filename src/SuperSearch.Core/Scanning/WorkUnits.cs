namespace SuperSearch.Core.Scanning;

public enum UnitStatus
{
    Pending,
    Scanning,
    Complete,
    Excluded,
    Unreadable,
}

/// <summary>
/// A piece of work in the progress tree (same model as the original Python tool): a folder's own
/// files (root and depth-1 folders), or a depth-2 folder's whole subtree. Progress is the share of
/// units complete, refined by the files done inside units that are being scanned.
/// </summary>
public sealed class WorkUnit
{
    private int _status;
    private int _pending;
    private int _enumerated;
    private long _filesFound;
    private long _filesDone;

    internal WorkUnit(string path, bool recursive)
    {
        Path = path;
        Recursive = recursive;
    }

    public string Path { get; }

    public bool Recursive { get; }

    public UnitStatus Status => (UnitStatus)Volatile.Read(ref _status);

    public long FilesFound => Interlocked.Read(ref _filesFound);

    public long FilesDone => Interlocked.Read(ref _filesDone);

    /// <summary>0..1 progress of this unit.</summary>
    public double Fraction => Status switch
    {
        UnitStatus.Complete or UnitStatus.Excluded or UnitStatus.Unreadable => 1,
        UnitStatus.Scanning when FilesFound > 0 => Math.Min(0.99, (double)FilesDone / FilesFound),
        _ => 0,
    };

    internal void Start() => Interlocked.CompareExchange(ref _status, (int)UnitStatus.Scanning, (int)UnitStatus.Pending);

    internal void FileQueued()
    {
        Interlocked.Increment(ref _pending);
        Interlocked.Increment(ref _filesFound);
    }

    internal void FileFinished()
    {
        Interlocked.Increment(ref _filesDone);
        if (Interlocked.Decrement(ref _pending) == 0)
        {
            TryComplete();
        }
    }

    internal void EnumerationFinished()
    {
        Volatile.Write(ref _enumerated, 1);
        TryComplete();
    }

    private void TryComplete()
    {
        if (Volatile.Read(ref _enumerated) == 1 && Volatile.Read(ref _pending) == 0)
        {
            Interlocked.CompareExchange(ref _status, (int)UnitStatus.Complete, (int)UnitStatus.Scanning);
        }
    }
}

/// <summary>A folder shown in the progress tree (roots, depth 1 and depth 2).</summary>
public sealed class TreeNode
{
    private readonly List<TreeNode> _children = [];

    internal TreeNode(string name, string path, int depth)
    {
        Name = name;
        Path = path;
        Depth = depth;
    }

    public string Name { get; }

    public string Path { get; }

    public int Depth { get; }

    /// <summary>The unit for this folder's own files (depth 0 and 1) or its whole subtree (depth 2).</summary>
    public WorkUnit? Unit { get; internal set; }

    /// <summary>Set when the folder is blacklisted or otherwise not searched.</summary>
    public string? ExcludedReason { get; internal set; }

    public bool Unreadable { get; internal set; }

    public IReadOnlyList<TreeNode> Children => _children;

    public UnitStatus Status
    {
        get
        {
            if (ExcludedReason is not null)
            {
                return UnitStatus.Excluded;
            }

            if (Unreadable)
            {
                return UnitStatus.Unreadable;
            }

            var all = new List<UnitStatus>();
            if (Unit is not null)
            {
                all.Add(Unit.Status);
            }

            foreach (var child in _children)
            {
                if (child.Status is not (UnitStatus.Excluded or UnitStatus.Unreadable))
                {
                    all.Add(child.Status);
                }
            }

            if (all.Count == 0 || all.All(s => s == UnitStatus.Complete))
            {
                return all.Count == 0 && Unit is null ? UnitStatus.Pending : UnitStatus.Complete;
            }

            return all.All(s => s == UnitStatus.Pending) ? UnitStatus.Pending : UnitStatus.Scanning;
        }
    }

    internal void Add(TreeNode child) => _children.Add(child);
}
