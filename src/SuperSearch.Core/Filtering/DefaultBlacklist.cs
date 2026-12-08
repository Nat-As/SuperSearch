namespace SuperSearch.Core.Filtering;

/// <summary>Rules offered on first run. Users can switch each off, edit, or clear them all.</summary>
public static class DefaultBlacklist
{
    /// <summary>
    /// Outlook's own mail stores (added in settings version 2). They hold the mailbox cache (.ost) and data
    /// files, which are huge, usually locked by Outlook, and not searchable in this version; emails saved as
    /// .msg/.eml anywhere else are searched. %LOCALAPPDATA% expands to the folder of the user running
    /// SuperSearch (C:\Users\&lt;name&gt;\AppData\Local).
    /// </summary>
    public static IReadOnlyList<string> OutlookStores { get; } =
    [
        @"%LOCALAPPDATA%\Microsoft\Outlook",
        @"%LOCALAPPDATA%\Microsoft\Olk",
    ];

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
        .. OutlookStores,
    ];
}
