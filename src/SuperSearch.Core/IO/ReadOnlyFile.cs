namespace SuperSearch.Core.IO;

/// <summary>
/// The one sanctioned way to open a file that is being searched (CLAUDE.md R1).
/// Read access only; shares read, write and delete so that SuperSearch never blocks
/// another program that has the file open, and never takes a lock that could make
/// that program fail.
/// </summary>
public static class ReadOnlyFile
{
    public const FileShare Share = FileShare.ReadWrite | FileShare.Delete;

    /// <summary>Windows: data lives in the cloud and reading it would download (hydrate) the file.</summary>
    public const FileAttributes RecallOnDataAccess = (FileAttributes)0x00400000;

    /// <summary>Windows: opening the file at all triggers a recall from remote storage.</summary>
    public const FileAttributes RecallOnOpen = (FileAttributes)0x00040000;

    public static Stream Open(string path, bool sequential = true)
    {
#pragma warning disable RS0030 // R1: this is the single reviewed place that constructs a FileStream for a scanned file.
        return new FileStream(path, new FileStreamOptions
        {
            Mode = FileMode.Open,
            Access = FileAccess.Read,
            Share = Share,
            BufferSize = 1 << 16,
            Options = sequential ? FileOptions.SequentialScan : FileOptions.RandomAccess,
        });
#pragma warning restore RS0030
    }

    /// <summary>True when merely opening or reading the file would make Windows download it from the cloud.</summary>
    public static bool IsCloudOnly(FileAttributes attributes) =>
        (attributes & (RecallOnDataAccess | RecallOnOpen | FileAttributes.Offline)) != 0;
}
