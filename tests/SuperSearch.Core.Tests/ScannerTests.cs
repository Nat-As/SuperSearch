using System.Security.Cryptography;
using SuperSearch.Core.Matching;
using SuperSearch.Core.Scanning;

namespace SuperSearch.Core.Tests;

public class ScannerTests
{
    private static ScanOptions Options(TempTree t, string output, params string[] blacklist) => new()
    {
        Roots = [t.Root],
        Terms = [new SearchTerm("Dolor"), new SearchTerm("Lorem Ipsum")],
        Blacklist = blacklist,
        OutputFolder = output,
        Ocr = null, // OCR has its own tests; keep these deterministic and fast
    };

    /// <summary>A small tree that exercises every v0.0.1 code path.</summary>
    private static void Populate(TempTree t)
    {
        t.Text("root.txt", "nothing");
        t.Text(@"A\a.txt", "line one\nDolor here");
        t.Text(@"A\B\b.md", "lorem\nipsum");
        t.Text(@"A\B\C\D\deep.log", "deep Dolor");
        t.Zip(@"Docs\report.docx", Fixtures.Docx([["Status of Lorem Ipsum"]]));
        t.Zip(@"Docs\Sheets\book.xlsx", Fixtures.Xlsx("rem Ipsum"));
        t.Zip(@"Docs\Sheets\deck.pptx", Fixtures.Pptx(["a", "Dolor"]));
        t.Bytes(@"Docs\scan.pdf", Fixtures.Pdf(null, null));
        t.Bytes(@"Docs\text.pdf", Fixtures.Pdf("Dolor on page one"));
        t.Bytes(@"Pictures\photo.png", Fixtures.PngHeader());
        t.Zip(@"Pictures\bundle.zip", new Dictionary<string, string> { ["x.txt"] = "Dolor" });
        t.Text(@"Pictures\Dolor_notes.bin", "\0\0\0binary");
        t.Text(@"node_modules\pkg\index.js", "Dolor must never be found here");
        t.Text(@"A\B\node_modules\x.js", "Dolor must never be found here either");
        t.Text(@"Archive\2023\old.txt", "Dolor blacklisted by pattern");
        t.Bytes(@"Mail\weekly.msg", MsgBuilder.Build(subject: "Weekly", body: "nothing to report", embedded: ("Inner", "still nothing")));
        t.Bytes(@"Mail\weekly.eml", EmailFixtures.Eml("Weekly", "nothing to report"));
    }

    [Fact]
    public async Task Finds_hits_in_every_supported_format_and_reports_the_rest()
    {
        using var t = new TempTree();
        using var outDir = new TempTree();
        Populate(t);
        var opened = new List<string>();
        var scanner = new Scanner(Options(t, outDir.Root, "node_modules", @"**\Archive\20??")) { OnDirectoryOpened = d => { lock (opened) { opened.Add(d); } } };
        var s = await scanner.RunAsync();

        Assert.Equal(ScanPhase.Finished, s.Phase);
        Assert.Equal(1.0, s.Progress);
        Assert.All(s.Units, u => Assert.Equal(UnitStatus.Complete, u.Status));

        var results = File.ReadAllLines(s.ResultsPath);
        string Hit(string file) => Assert.Single(results, l => l.Contains("," + file + ",", StringComparison.Ordinal));
        Assert.Contains("Line 2", Hit("a.txt"), StringComparison.Ordinal);
        Assert.Contains("Line 1", Hit("b.md"), StringComparison.Ordinal);
        Assert.Contains("Line 1", Hit("deep.log"), StringComparison.Ordinal);
        Assert.Contains("Body, paragraph 1", Hit("report.docx"), StringComparison.Ordinal);
        Assert.Contains("Sheet 'Data'!B7", Hit("book.xlsx"), StringComparison.Ordinal);
        Assert.Contains("Slide 2", Hit("deck.pptx"), StringComparison.Ordinal);
        Assert.Contains("Page 1", Hit("text.pdf"), StringComparison.Ordinal);
        Assert.Contains("File name", Hit("Dolor_notes.bin"), StringComparison.Ordinal);
        Assert.DoesNotContain(results, l => l.Contains("never be found", StringComparison.Ordinal) || l.Contains("node_modules", StringComparison.Ordinal) || l.Contains("old.txt", StringComparison.Ordinal));
        Assert.Equal(8, s.FilesWithHits);

        // Blacklisted folders are pruned before descending: never opened.
        Assert.DoesNotContain(opened, d => d.Contains("node_modules", StringComparison.OrdinalIgnoreCase) || d.Contains(@"Archive\2023", StringComparison.OrdinalIgnoreCase));

        var skipped = File.ReadAllText(s.SkippedPath);
        Assert.Contains("photo.png", skipped, StringComparison.Ordinal);
        Assert.Contains("bundle.zip", skipped, StringComparison.Ordinal);
        Assert.Contains("scan.pdf", skipped, StringComparison.Ordinal);
        Assert.Contains("Excluded folder", skipped, StringComparison.Ordinal);
        Assert.Equal(3, s.DirectoriesExcluded); // node_modules (planning), A\B\node_modules (walk), Archive\2023 (planning)

        var summary = File.ReadAllText(s.SummaryPath);
        Assert.Contains("FINISHED", summary, StringComparison.Ordinal);
        Assert.Contains("[excluded: blacklist rule \"node_modules\"]", summary, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Never_modifies_anything_in_the_searched_tree()
    {
        using var t = new TempTree();
        using var outDir = new TempTree();
        Populate(t);
        File.SetAttributes(Path.Combine(t.Root, @"A\a.txt"), FileAttributes.ReadOnly | FileAttributes.Hidden);
        var before = Snapshot(t.Root);

        await new Scanner(Options(t, outDir.Root) with { AllHits = true }).RunAsync();

        Assert.Equal(before, Snapshot(t.Root));
    }

    [Fact]
    public async Task Results_folder_inside_the_searched_folder_is_not_searched()
    {
        using var t = new TempTree();
        t.Text("a.txt", "Dolor");
        var output = t.Dir("results");
        var first = await new Scanner(Options(t, output)).RunAsync();
        var second = await new Scanner(Options(t, output)).RunAsync();
        Assert.Equal(1, first.FilesWithHits);
        Assert.Equal(1, second.FilesWithHits); // first run's results.csv (which contains "Dolor") is not searched
        Assert.Contains("SuperSearch results folder", File.ReadAllText(second.SkippedPath), StringComparison.Ordinal);
    }

    [Fact]
    public void Blacklisted_root_is_refused_with_the_rule_named()
    {
        using var t = new TempTree();
        var e = Assert.Throws<ScanSetupException>(() => new Scanner(Options(t, t.Root + "_out", Path.GetFileName(t.Root))));
        Assert.Contains("excluded by blacklist rule", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Invalid_blacklist_rule_is_refused()
    {
        using var t = new TempTree();
        var e = Assert.Throws<ScanSetupException>(() => new Scanner(Options(t, t.Root + "_out", "%NOPE_NOT_SET%\\x")));
        Assert.Contains("NOPE_NOT_SET", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Missing_folder_and_missing_terms_are_refused()
    {
        Assert.Throws<ScanSetupException>(() => new Scanner(new ScanOptions { Roots = [@"C:\does\not\exist\here"], Terms = [new SearchTerm("x")], OutputFolder = Path.GetTempPath() }));
        Assert.Throws<ScanSetupException>(() => new Scanner(new ScanOptions { Roots = [Path.GetTempPath()], Terms = [], OutputFolder = Path.GetTempPath() }));
    }

    [Fact]
    public async Task Nested_roots_are_searched_once()
    {
        using var t = new TempTree();
        using var outDir = new TempTree();
        t.Text(@"sub\a.txt", "Dolor");
        var s = await new Scanner(Options(t, outDir.Root) with { Roots = [t.Root, Path.Combine(t.Root, "sub"), t.Root + "\\"] }).RunAsync();
        Assert.Equal(1, s.FilesWithHits);
        Assert.Single(s.Tree);
    }

    [Fact]
    public async Task Stopping_leaves_a_consistent_summary()
    {
        using var t = new TempTree();
        using var outDir = new TempTree();
        for (var i = 0; i < 200; i++)
        {
            t.Text($@"d{i % 10}\e{i % 7}\f{i}.txt", "nothing to see " + new string('x', 5000));
        }

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var s = await new Scanner(Options(t, outDir.Root)).RunAsync(cts.Token);
        Assert.Equal(ScanPhase.Stopped, s.Phase);
        Assert.Contains("STOPPED", File.ReadAllText(s.SummaryPath), StringComparison.Ordinal);
    }

    private static Dictionary<string, string> Snapshot(string root)
    {
        var result = new Dictionary<string, string>();
        foreach (var path in Directory.EnumerateFileSystemEntries(root, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 }))
        {
            var info = new FileInfo(path);
            var isDir = (info.Attributes & FileAttributes.Directory) != 0;
            var hash = isDir ? "dir" : Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
            var length = isDir ? 0 : info.Length;
            result[path] = $"{hash}|{length}|{info.Attributes}|{info.CreationTimeUtc.Ticks}|{info.LastWriteTimeUtc.Ticks}";
        }

        return result;
    }
}
