using System.Runtime.InteropServices;

namespace SuperSearch.Core.Filtering;

/// <summary>
/// Puts Windows paths into one canonical form so that blacklist rules and enumerated paths
/// compare reliably: environment variables expanded, forward slashes converted, extended-length
/// prefixes removed, "." and ".." resolved, 8.3 short names expanded, and no trailing separator
/// (except on a drive root such as <c>C:\</c>).
/// </summary>
public static partial class PathNormalizer
{
    /// <summary>Normalises a user-supplied absolute path. Throws <see cref="ArgumentException"/> if it is not absolute.</summary>
    public static string Normalize(string path)
    {
        var p = Expand(path);
        if (!Path.IsPathFullyQualified(p))
        {
            throw new ArgumentException($"\"{path}\" is not a full path (it must start with a drive letter such as C:\\ or a network share such as \\\\server\\share).");
        }

        p = Path.GetFullPath(p);
        if (p.Contains('~', StringComparison.Ordinal))
        {
            p = ExpandShortName(p);
        }

        return TrimSeparator(p);
    }

    /// <summary>Expands %VARIABLES%, trims quotes/whitespace, converts / to \ and strips \\?\ prefixes. Does not resolve.</summary>
    public static string Expand(string path)
    {
        var p = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"').Trim()).Replace('/', '\\');
        if (p.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
        {
            p = @"\\" + p[8..];
        }
        else if (p.StartsWith(@"\\?\", StringComparison.Ordinal) || p.StartsWith(@"\\.\", StringComparison.Ordinal))
        {
            p = p[4..];
        }

        return p;
    }

    /// <summary>Removes trailing separators, but keeps the one in a drive root ("C:\").</summary>
    public static string TrimSeparator(string p)
    {
        var trimmed = p.TrimEnd('\\');
        if (trimmed.Length == 2 && trimmed[1] == ':')
        {
            return trimmed + "\\";
        }

        return trimmed.Length == 0 ? p : trimmed;
    }

    /// <summary>True when <paramref name="path"/> is <paramref name="folder"/> or lies inside it (whole components, case-insensitive).</summary>
    public static bool IsSameOrInside(string path, string folder)
    {
        if (!path.StartsWith(folder, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return path.Length == folder.Length || folder.EndsWith('\\') || path[folder.Length] == '\\';
    }

    private static string ExpandShortName(string path)
    {
        var buffer = new char[32768];
        var length = GetLongPathNameW(path, buffer, (uint)buffer.Length);
        return length > 0 && length < buffer.Length ? new string(buffer, 0, (int)length) : path;
    }

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial uint GetLongPathNameW(string shortPath, [Out] char[] longPath, uint bufferLength);
}
