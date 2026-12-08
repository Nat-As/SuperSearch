namespace SuperSearch.Core.Filtering;

/// <summary>Rules offered on first run. Users can switch each off, edit, or clear them all.</summary>
public static class DefaultBlacklist
{
    public static IReadOnlyList<string> Rules { get; } =
    [
        "%SystemRoot%",
        "%ProgramFiles%",
        "%ProgramFiles(x86)%",
        "%ProgramData%",
        "$RECYCLE.BIN",
        "System Volume Information",
        ".git",
        "node_modules",
    ];
}
