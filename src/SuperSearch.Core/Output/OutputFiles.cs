using System.Text;

#pragma warning disable RS0030 // R1: this namespace is the only place allowed to write, and only to SuperSearch's own output/settings folders.

namespace SuperSearch.Core.Output;

/// <summary>File-system writes SuperSearch is allowed to make: its own run folders, CSVs, summary and settings.</summary>
public static class OutputFiles
{
    public static void CreateFolder(string path) => Directory.CreateDirectory(path);

    /// <summary>Creates a new, uniquely named run folder inside <paramref name="parent"/>.</summary>
    public static string CreateRunFolder(string parent, DateTime started)
    {
        var baseName = Path.Combine(parent, $"SuperSearch {started:yyyy-MM-dd HHmmss}");
        var path = baseName;
        for (var i = 2; Directory.Exists(path); i++)
        {
            path = $"{baseName} ({i})";
        }

        Directory.CreateDirectory(path);
        return path;
    }

    /// <summary>Writes text via a temporary file and a rename, so readers never see a half-written file.
    /// Returns false (and leaves the old file) if the destination is locked by another program.</summary>
    public static bool WriteAtomic(string path, string text)
    {
        var temp = path + ".tmp";
        try
        {
            File.WriteAllText(temp, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            File.Move(temp, path, overwrite: true);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>True when the current user can create files in <paramref name="folder"/> (no elevation).</summary>
    public static bool CanWriteTo(string folder)
    {
        try
        {
            var probe = Path.Combine(folder, $".write-test-{Environment.ProcessId}.tmp");
            using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose))
            {
            }

            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static string? ReadText(string path) => File.Exists(path) ? File.ReadAllText(path) : null;

    /// <summary>Writes a file SuperSearch produced itself (for example a screenshot or an export).</summary>
    public static void WriteBytes(string path, byte[] bytes) => File.WriteAllBytes(path, bytes);

    internal static StreamWriter CreateText(string path) =>
        new(new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
}

/// <summary>An append-only CSV file (UTF-8 with BOM so Excel shows it correctly). Thread-safe.</summary>
public sealed class CsvLog : IDisposable
{
    private readonly StreamWriter _writer;
    private readonly Lock _lock = new();

    private readonly bool _flushEachRow;

    /// <param name="flushEachRow">Write every row to disk at once (for rare, important rows such as hits),
    /// so nothing is lost if the program is closed or ends abruptly.</param>
    public CsvLog(string path, bool flushEachRow, params string[] header)
    {
        _flushEachRow = flushEachRow;
        _writer = OutputFiles.CreateText(path);
        WriteRow(header);
        _writer.Flush();
    }

    public void WriteRow(params string?[] values)
    {
        lock (_lock)
        {
            for (var i = 0; i < values.Length; i++)
            {
                if (i > 0)
                {
                    _writer.Write(',');
                }

                _writer.Write(Escape(values[i]));
            }

            _writer.Write("\r\n");
            if (_flushEachRow)
            {
                _writer.Flush();
            }
        }
    }

    public void Flush()
    {
        lock (_lock)
        {
            _writer.Flush();
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _writer.Dispose();
        }
    }

    /// <summary>Quotes as needed and neutralises values Excel would run as formulas (CSV injection).</summary>
    internal static string Escape(string? value)
    {
        value ??= "";
        if (value.Length > 0 && value[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
        {
            value = "'" + value;
        }

        if (value.AsSpan().IndexOfAny(",\"\r\n") >= 0)
        {
            return "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
        }

        return value;
    }
}
