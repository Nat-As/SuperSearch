using System.Diagnostics.CodeAnalysis;

namespace SuperSearch.Core.Filtering;

/// <summary>
/// The single decision point for "should this folder be traversed?" (CLAUDE.md R2).
/// Combines the user's enabled blacklist rules with folders SuperSearch always skips
/// (its own output and settings folders). The enumerator asks before descending, so a
/// blocked subtree is never enumerated at all.
/// </summary>
public sealed class PathFilter
{
    private readonly BlacklistRule[] _rules;
    private readonly (string Folder, string Reason)[] _always;

    public PathFilter(IEnumerable<BlacklistRule> rules, IEnumerable<(string Folder, string Reason)>? alwaysExcluded = null)
    {
        _rules = rules.Where(r => r.IsValid).ToArray();
        _always = (alwaysExcluded ?? [])
            .Where(a => !string.IsNullOrWhiteSpace(a.Folder))
            .Select(a => (PathNormalizer.Normalize(a.Folder), a.Reason))
            .ToArray();
    }

    public static PathFilter Empty { get; } = new([]);

    public IReadOnlyList<BlacklistRule> Rules => _rules;

    /// <summary>Normalises <paramref name="path"/> and tests it. Use for user input such as the "Test a path" box.</summary>
    public bool IsBlocked(string path, [NotNullWhen(true)] out string? reason)
    {
        return IsBlockedNormalized(PathNormalizer.Normalize(path), out reason);
    }

    /// <summary>Tests a path that is already in normalised form (paths produced by the enumerator are).</summary>
    public bool IsBlockedNormalized(string normalizedPath, [NotNullWhen(true)] out string? reason)
    {
        foreach (var (folder, why) in _always)
        {
            if (PathNormalizer.IsSameOrInside(normalizedPath, folder))
            {
                reason = why;
                return true;
            }
        }

        foreach (var rule in _rules)
        {
            if (rule.Matches(normalizedPath))
            {
                reason = $"blacklist rule \"{rule.Text}\"";
                return true;
            }
        }

        reason = null;
        return false;
    }
}
