using System.Diagnostics;
using System.Text;

namespace SuperSearch.Core.Ocr;

/// <summary>
/// Optional second OCR engine: Tesseract, when the user has installed it (for example
/// <c>winget install UB-Mannheim.TesseractOCR</c>, per user, no admin rights). It is never bundled
/// (see docs/decisions.md), so SuperSearch stays standalone and MIT-clean; we only start the installed
/// program. Each picture is sent as an in-memory grayscale image on stdin: Tesseract never receives the
/// path of a searched file (R1). One single-threaded process per picture, below-normal priority,
/// killed on timeout or when the search is stopped.
/// </summary>
internal sealed class TesseractEngine
{
    private readonly SemaphoreSlim _gate;
    private readonly int _timeoutSeconds;
    private long _failures;

    private TesseractEngine(string exe, string tessdata, string version, string languages, int concurrency, int timeoutSeconds)
    {
        ExePath = exe;
        TessdataFolder = tessdata;
        Version = version;
        Languages = languages;
        _gate = new SemaphoreSlim(concurrency, concurrency);
        _timeoutSeconds = timeoutSeconds;
    }

    public string ExePath { get; }

    public string TessdataFolder { get; }

    public string Version { get; }

    /// <summary>Tesseract language string, for example "eng" or "eng+deu".</summary>
    public string Languages { get; }

    public long Failures => Interlocked.Read(ref _failures);

    /// <summary>Places Tesseract is installed by its Windows installer (per user or for all users), then PATH.</summary>
    internal static IEnumerable<string> Candidates(string? configured)
    {
        if (!string.IsNullOrWhiteSpace(configured))
        {
            var c = Environment.ExpandEnvironmentVariables(configured.Trim().Trim('"'));
            yield return new DirectoryInfo(c).Exists ? Path.Combine(c, "tesseract.exe") : c;
            yield break; // an explicit choice is not second-guessed
        }

        foreach (var root in new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) is { Length: > 0 } local ? Path.Combine(local, "Programs") : null,
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
        })
        {
            if (!string.IsNullOrEmpty(root))
            {
                yield return Path.Combine(root, "Tesseract-OCR", "tesseract.exe");
            }
        }

        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            yield return Path.Combine(dir, "tesseract.exe");
        }
    }

    /// <summary>Finds an installed Tesseract. Null with a user-facing reason when there is none (or it does not work).</summary>
    public static TesseractEngine? TryFind(string? configuredPath, string? languages, int concurrency, int timeoutSeconds, out string status)
    {
        foreach (var exe in Candidates(configuredPath))
        {
            if (!new FileInfo(exe).Exists)
            {
                continue;
            }

            var tessdata = Path.Combine(Path.GetDirectoryName(exe)!, "tessdata");
            var installed = new DirectoryInfo(tessdata).Exists
                ? new DirectoryInfo(tessdata).EnumerateFiles("*.traineddata").Select(f => Path.GetFileNameWithoutExtension(f.Name)).ToHashSet(StringComparer.OrdinalIgnoreCase)
                : [];
            var usable = installed.Where(l => l is not ("osd" or "equ")).Order().ToList();
            if (usable.Count == 0)
            {
                status = $"Tesseract at {exe} has no language data (tessdata folder).";
                continue;
            }

            string langs;
            if (!string.IsNullOrWhiteSpace(languages))
            {
                var wanted = languages.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                var missing = wanted.Where(l => !installed.Contains(l)).ToList();
                if (missing.Count > 0)
                {
                    status = $"Tesseract language(s) not installed: {string.Join(", ", missing)}.";
                    return null;
                }

                langs = string.Join('+', wanted);
            }
            else
            {
                langs = installed.Contains("eng") ? "eng" : usable[0];
            }

            var version = ReadVersion(exe);
            if (version is null)
            {
                status = $"Tesseract at {exe} did not start.";
                continue;
            }

            var engine = new TesseractEngine(exe, tessdata, version, langs, Math.Max(1, concurrency), timeoutSeconds);
            status = $"Tesseract {version} ({langs})";
            return engine;
        }

        status = "Tesseract is not installed (optional).";
        return null;
    }

    /// <summary>One recognition pass. Null on failure or timeout; throws only when the search is cancelled.</summary>
    public string? Recognize(GrayImage image, CancellationToken cancellationToken)
    {
        _gate.Wait(cancellationToken);
        Process? process = null;
        try
        {
            var psi = new ProcessStartInfo(ExePath)
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardInputEncoding = new UTF8Encoding(false), // a byte-order mark would make Tesseract read stdin as a list of file names
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                WorkingDirectory = Path.GetDirectoryName(ExePath)!,
            };
            foreach (var arg in new[] { "stdin", "stdout", "--tessdata-dir", TessdataFolder, "-l", Languages, "--psm", "3" }) // automatic layout; sideways pictures are handled by the Windows OCR rotation passes
            {
                psi.ArgumentList.Add(arg);
            }

            psi.Environment["OMP_THREAD_LIMIT"] = "1"; // parallelism comes from running several pictures at once
            process = Process.Start(psi);
            if (process is null)
            {
                Interlocked.Increment(ref _failures);
                return null;
            }

            try
            {
                process.PriorityClass = ProcessPriorityClass.BelowNormal;
            }
            catch (InvalidOperationException)
            {
                // Already exited.
            }

            var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
            _ = process.StandardError.ReadToEndAsync(cancellationToken);
            var input = process.StandardInput.BaseStream;
            input.Write(Encoding.ASCII.GetBytes($"P5\n{image.Width} {image.Height}\n255\n"));
            input.Write(image.Pixels);
            input.Flush();
            process.StandardInput.Close();

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(Math.Max(5, _timeoutSeconds)));
            process.WaitForExitAsync(timeout.Token).GetAwaiter().GetResult();
            if (process.ExitCode != 0)
            {
                Interlocked.Increment(ref _failures);
                return null;
            }

            return output.GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            Kill(process);
            if (cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            Interlocked.Increment(ref _failures); // timed out
            return null;
        }
        catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Kill(process);
            Interlocked.Increment(ref _failures);
            return null;
        }
        finally
        {
            process?.Dispose();
            _gate.Release();
        }
    }

    private static void Kill(Process? process)
    {
        try
        {
            if (process is { HasExited: false })
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // Gone already.
        }
    }

    private static string? ReadVersion(string exe)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(exe, "--version")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            if (p is null)
            {
                return null;
            }

            var stdout = p.StandardOutput.ReadToEndAsync();
            var stderr = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(10_000))
            {
                p.Kill(entireProcessTree: true);
                return null;
            }

            var first = (stdout.Result + "\n" + stderr.Result).Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("tesseract", StringComparison.OrdinalIgnoreCase));
            return first is null ? "?" : first["tesseract".Length..].Trim().TrimStart('v', 'V');
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return null;
        }
    }
}
