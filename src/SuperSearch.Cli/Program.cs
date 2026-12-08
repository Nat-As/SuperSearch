using System.Globalization;
using SuperSearch.Core.Filtering;
using SuperSearch.Core.Matching;
using SuperSearch.Core.Ocr;
using SuperSearch.Core.Output;
using SuperSearch.Core.Scanning;

namespace SuperSearch.Cli;

internal static class Program
{
    private const string Usage = """
        SuperSearch command line

        Usage:
          SuperSearch.Cli --folder <path> --term <text> [options]
          SuperSearch.Cli --profile <settings.json> [options]

        Options:
          --folder <path>          Folder to search (repeatable).
          --term <text>            Text to find (repeatable). Whole word, any case by default.
          --exclude <rule>         Blacklist rule (repeatable): a folder (C:\Windows), a folder
                                   name (node_modules) or a pattern (**\Temp).
          --no-default-blacklist   Do not apply the built-in blacklist.
          --out <folder>           Where to put results (default: Documents\SuperSearch).
          --match-case             Terms are case-sensitive.
          --part-words             Match inside words too ("secret" finds "secretary").
          --all-hits               Record every term/location, not just each file's first hit.
          --no-file-names          Do not match terms against file names.
          --no-ocr                 Do not read text in pictures and scanned PDF pages.
          --fast-ocr               One OCR pass per picture (skip the extra passes for faint,
                                   small or sideways text).
          --no-tesseract           Do not use Tesseract OCR even if it is installed.
          --tesseract <path>       tesseract.exe (or its folder) to use instead of the one found.
          --tesseract-lang <l>     Tesseract languages, for example eng+deu (default: eng).
          --workers <n>            Parallel workers (default: one per logical processor).
          --profile <file>         Load settings saved by the SuperSearch window (or written by hand).
          --help                   Show this help.

        Exit codes: 0 finished, 1 invalid input, 2 stopped by Ctrl+C, 3 failed.
        """;

    private static async Task<int> Main(string[] args)
    {
        ScanOptions options;
        try
        {
            options = Parse(args);
        }
        catch (UsageException e)
        {
            if (e.Message.Length > 0)
            {
                Console.Error.WriteLine(e.Message);
                Console.Error.WriteLine();
            }

            Console.Error.WriteLine(Usage);
            return e.Message.Length > 0 ? 1 : 0;
        }

        Scanner scanner;
        try
        {
            scanner = new Scanner(options);
        }
        catch (ScanSetupException e)
        {
            Console.Error.WriteLine(e.Message);
            return 1;
        }

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            if (!cts.IsCancellationRequested)
            {
                e.Cancel = true;
                Console.Error.WriteLine();
                Console.Error.WriteLine("Stopping... (press Ctrl+C again to quit immediately)");
                cts.Cancel();
            }
        };

        Console.WriteLine("Text in pictures (OCR): " + scanner.OcrStatus);
        var run = scanner.RunAsync(cts.Token);
        var interactive = !Console.IsOutputRedirected;
        var lastPrint = DateTime.MinValue;
        while (!run.IsCompleted)
        {
            await Task.WhenAny(run, Task.Delay(interactive ? 250 : 1000)).ConfigureAwait(false);
            if (interactive)
            {
                WriteStatusLine(scanner.Session);
            }
            else if (DateTime.UtcNow - lastPrint > TimeSpan.FromSeconds(10))
            {
                Console.WriteLine(StatusText(scanner.Session));
                lastPrint = DateTime.UtcNow;
            }

            while (scanner.Session.NewResults.TryDequeue(out var hit))
            {
                if (interactive)
                {
                    Console.Write("\r" + new string(' ', Math.Max(0, SafeWidth() - 1)) + "\r");
                }

                Console.WriteLine($"HIT  {hit.FullPath}  [{hit.Term}]  {hit.Location}");
            }

            scanner.Session.NewSkips.Clear();
        }

        ScanSession session;
        try
        {
            session = await run.ConfigureAwait(false);
        }
        catch (Exception e)
        {
            Console.Error.WriteLine();
            Console.Error.WriteLine("The search failed: " + e.Message);
            return 3;
        }

        if (interactive)
        {
            Console.WriteLine();
        }

        Console.WriteLine(StatusText(session));
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Files with hits: {session.FilesWithHits:N0}   Not fully searched: {session.FilesSkipped + session.FilesPartlySearched + session.FilesFailed:N0}   Folders excluded: {session.DirectoriesExcluded:N0}"));
        Console.WriteLine($"Results:  {session.ResultsPath}");
        Console.WriteLine($"Skipped:  {session.SkippedPath}");
        Console.WriteLine($"Summary:  {session.SummaryPath}");
        return session.Phase switch
        {
            ScanPhase.Finished => 0,
            ScanPhase.Stopped => 2,
            _ => 3,
        };
    }

    private static string StatusText(ScanSession s) => string.Create(CultureInfo.InvariantCulture,
        $"[{s.Progress * 100,5:0.0}%] {s.Phase}  {s.UnitsComplete}/{s.Units.Count} folders  {s.FilesSearched:N0} files  {s.FilesWithHits:N0} with hits  {s.Elapsed:hh\\:mm\\:ss}");

    private static void WriteStatusLine(ScanSession s)
    {
        var width = SafeWidth();
        var line = StatusText(s) + "  " + (s.CurrentDirectory ?? "");
        if (line.Length >= width)
        {
            line = line[..Math.Max(0, width - 2)] + "…";
        }

        Console.Write("\r" + line.PadRight(Math.Max(0, width - 1)));
    }

    private static int SafeWidth()
    {
        try
        {
            return Math.Max(40, Console.WindowWidth);
        }
        catch (IOException)
        {
            return 120;
        }
    }

    private static ScanOptions Parse(string[] args)
    {
        if (args.Length == 0 || args.Any(a => a is "--help" or "-h" or "/?"))
        {
            throw new UsageException("");
        }

        var settings = new AppSettings { Folders = [], Terms = [] };
        var defaultsOff = false;
        var extraRules = new List<string>();
        for (var i = 0; i < args.Length; i++)
        {
            string Value()
            {
                if (i + 1 >= args.Length)
                {
                    throw new UsageException($"{args[i]} needs a value.");
                }

                return args[++i];
            }

            switch (args[i].ToLowerInvariant())
            {
                case "--folder":
                    settings.Folders.Add(Value());
                    break;
                case "--term":
                    settings.Terms.Add(Value());
                    break;
                case "--exclude":
                    extraRules.Add(Value());
                    break;
                case "--no-default-blacklist":
                    defaultsOff = true;
                    break;
                case "--out":
                    settings.OutputFolder = Value();
                    break;
                case "--match-case":
                    settings.MatchCase = true;
                    break;
                case "--part-words":
                    settings.WholeWords = false;
                    break;
                case "--all-hits":
                    settings.AllHits = true;
                    break;
                case "--no-ocr":
                    settings.OcrEnabled = false;
                    break;
                case "--no-tesseract":
                    settings.UseTesseract = false;
                    break;
                case "--tesseract":
                    settings.TesseractPath = Value();
                    break;
                case "--tesseract-lang":
                    settings.TesseractLanguages = Value();
                    break;
                case "--fast-ocr":
                    settings.OcrThorough = false;
                    break;
                case "--no-file-names":
                    settings.MatchFileNames = false;
                    break;
                case "--workers":
                    settings.Workers = int.TryParse(Value(), out var n) && n > 0 ? n : throw new UsageException("--workers needs a positive number.");
                    break;
                case "--profile":
                    var path = Value();
                    var json = OutputFiles.ReadText(path) ?? throw new UsageException($"Profile not found: {path}");
                    var profile = AppSettings.FromJson(json);
                    profile.Folders.AddRange(settings.Folders);
                    profile.Terms.AddRange(settings.Terms);
                    settings = profile;
                    break;
                default:
                    throw new UsageException($"Unknown option: {args[i]}");
            }
        }

        var rules = settings.Blacklist.Where(b => b.Enabled).Select(b => b.Text).ToList();
        if (defaultsOff)
        {
            rules.RemoveAll(r => DefaultBlacklist.Rules.Contains(r, StringComparer.OrdinalIgnoreCase));
        }

        rules.AddRange(extraRules);
        return new ScanOptions
        {
            Roots = settings.Folders.Select(Absolute).ToList(),
            Terms = settings.Terms.Select(t => new SearchTerm(t, settings.MatchCase, settings.WholeWords)).ToList(),
            Blacklist = rules,
            OutputFolder = Absolute(settings.OutputFolder),
            AlsoExclude = [SettingsStore.Folder],
            AllHits = settings.AllHits,
            MatchFileNames = settings.MatchFileNames,
            Ocr = settings.OcrEnabled ? settings.ToOcrSettings() : null,
            Workers = settings.Workers,
            MaxFileBytes = settings.MaxFileMegabytes * 1024L * 1024,
        };
    }

    /// <summary>On the command line, relative paths mean "relative to the current folder".</summary>
    private static string Absolute(string path)
    {
        var expanded = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
        try
        {
            return expanded.Length == 0 ? expanded : Path.GetFullPath(expanded);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return expanded; // the engine reports the problem in plain words
        }
    }

    private sealed class UsageException(string message) : Exception(message);
}
