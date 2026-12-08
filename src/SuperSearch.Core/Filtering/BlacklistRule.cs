using System.Text;
using System.Text.RegularExpressions;

namespace SuperSearch.Core.Filtering;

public enum BlacklistRuleKind
{
    /// <summary>An absolute folder: that folder and everything below it.</summary>
    Folder,

    /// <summary>A folder name with no separators: every folder with that name, anywhere.</summary>
    Name,

    /// <summary>A wildcard pattern (* within a folder name, ** across folders, ? one character), or a relative path matched anywhere.</summary>
    Pattern,
}

/// <summary>
/// One parsed blacklist entry. Matching is case-insensitive and on whole path components,
/// so <c>C:\Windows</c> excludes <c>C:\Windows\System32</c> but not <c>C:\Windows2</c>.
/// A rule that matches a folder also excludes everything inside it.
/// </summary>
public sealed class BlacklistRule
{
    private readonly string? _folder;
    private readonly string? _name;
    private readonly Regex? _pattern;

    private BlacklistRule(string text, BlacklistRuleKind kind, string? folder, string? name, Regex? pattern, string? error)
    {
        Text = text;
        Kind = kind;
        _folder = folder;
        _name = name;
        _pattern = pattern;
        Error = error;
    }

    /// <summary>The rule as the user wrote it (environment variables are kept, so profiles move between PCs).</summary>
    public string Text { get; }

    public BlacklistRuleKind Kind { get; }

    /// <summary>Why the rule cannot be used (for example an unknown %VARIABLE%), or null when it is valid.</summary>
    public string? Error { get; }

    public bool IsValid => Error is null;

    /// <summary>For folder rules, the resolved folder; otherwise null.</summary>
    public string? ResolvedFolder => _folder;

    /// <summary>True when this folder rule covers an entire drive or share root, which is almost always a mistake.</summary>
    public bool CoversWholeDrive => _folder is not null && (_folder.Length == 3 && _folder.EndsWith(@":\", StringComparison.Ordinal) || IsShareRoot(_folder));

    public static BlacklistRule Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var raw = text.Trim();
        if (raw.Length == 0)
        {
            return Invalid(text, BlacklistRuleKind.Name, "The rule is empty.");
        }

        var expanded = PathNormalizer.Expand(raw);
        var unresolved = Regex.Match(expanded, "%[^%\\\\]+%");
        if (unresolved.Success)
        {
            return Invalid(text, BlacklistRuleKind.Folder, $"{unresolved.Value} is not defined on this PC.");
        }

        if (expanded.IndexOfAny(['*', '?']) >= 0)
        {
            return CreatePattern(text, expanded);
        }

        if (Path.IsPathFullyQualified(expanded))
        {
            try
            {
                return new BlacklistRule(text, BlacklistRuleKind.Folder, PathNormalizer.Normalize(expanded), null, null, null);
            }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return Invalid(text, BlacklistRuleKind.Folder, e.Message);
            }
        }

        var trimmed = expanded.Trim('\\');
        if (trimmed.Contains('\\', StringComparison.Ordinal))
        {
            // A relative path such as AppData\Local\Temp: match it wherever it appears.
            return CreatePattern(text, @"**\" + trimmed);
        }

        if (trimmed.Length == 0 || trimmed.Contains(':', StringComparison.Ordinal))
        {
            return Invalid(text, BlacklistRuleKind.Name, "Write a full folder path (C:\\Folder), a folder name (node_modules) or a pattern (**\\Temp).");
        }

        return new BlacklistRule(text, BlacklistRuleKind.Name, null, trimmed, null, null);
    }

    /// <summary>Tests a path that is already normalised (see <see cref="PathNormalizer.Normalize"/>).</summary>
    public bool Matches(string normalizedPath)
    {
        if (!IsValid)
        {
            return false;
        }

        return Kind switch
        {
            BlacklistRuleKind.Folder => PathNormalizer.IsSameOrInside(normalizedPath, _folder!),
            BlacklistRuleKind.Name => ContainsComponent(normalizedPath, _name!),
            _ => _pattern!.IsMatch(normalizedPath),
        };
    }

    public override string ToString() => Text;

    private static bool ContainsComponent(string path, string name)
    {
        foreach (var range in path.AsSpan().Split('\\'))
        {
            if (path.AsSpan()[range].Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsShareRoot(string folder)
    {
        // \\server\share has exactly two components after the leading \\.
        return folder.StartsWith(@"\\", StringComparison.Ordinal) && folder[2..].Split('\\', StringSplitOptions.RemoveEmptyEntries).Length <= 2;
    }

    private static BlacklistRule CreatePattern(string text, string glob)
    {
        var rooted = glob.StartsWith(@"\\", StringComparison.Ordinal) || (glob.Length >= 2 && glob[1] == ':') || glob.StartsWith("**", StringComparison.Ordinal);
        var full = rooted ? glob : @"**\" + glob.TrimStart('\\');
        try
        {
            var regex = new Regex(GlobToRegex(full), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, TimeSpan.FromSeconds(1));
            return new BlacklistRule(text, BlacklistRuleKind.Pattern, null, null, regex, null);
        }
        catch (ArgumentException e)
        {
            return Invalid(text, BlacklistRuleKind.Pattern, e.Message);
        }
    }

    internal static string GlobToRegex(string glob)
    {
        var parts = glob.TrimEnd('\\').Split('\\');
        var sb = new StringBuilder("^");
        for (var i = 0; i < parts.Length; i++)
        {
            var part = parts[i];
            var last = i == parts.Length - 1;
            if (part == "**")
            {
                // Zero or more whole folders.
                sb.Append(last ? ".*" : @"(?:[^\\]*\\)*");
                continue;
            }

            if (i == 0 && part.Length == 0 && glob.StartsWith(@"\\", StringComparison.Ordinal))
            {
                // UNC prefix: the split produced two empty parts for the leading \\.
                sb.Append(@"\\\\");
                i++;
                continue;
            }

            foreach (var c in part)
            {
                sb.Append(c switch
                {
                    '*' => @"[^\\]*",
                    '?' => @"[^\\]",
                    _ => Regex.Escape(c.ToString()),
                });
            }

            if (!last)
            {
                sb.Append(@"\\");
            }
        }

        // A matching folder also excludes its whole subtree.
        sb.Append(@"(?:\\.*)?$");
        return sb.ToString();
    }

    private static BlacklistRule Invalid(string text, BlacklistRuleKind kind, string error) => new(text, kind, null, null, null, error);
}
