using SuperSearch.Core.Filtering;

namespace SuperSearch.Core.Tests;

public class BlacklistTests
{
    private static bool Blocks(string rule, string path) => BlacklistRule.Parse(rule).Matches(PathNormalizer.Normalize(path));

    [Theory]
    [InlineData(@"C:\Windows", @"C:\Windows", true)]
    [InlineData(@"C:\Windows", @"C:\Windows\System32", true)]
    [InlineData(@"C:\Windows", @"c:\WINDOWS\system32\drivers", true)]
    [InlineData(@"C:\Windows", @"C:\Windows2", false)]
    [InlineData(@"C:\Win", @"C:\Windows", false)]
    [InlineData(@"C:\Windows\", @"C:\Windows\System32", true)]
    [InlineData(@"C:/Windows/System32", @"C:\Windows\System32\x", true)]
    [InlineData(@"C:\Windows\System32", @"C:\Windows", false)]
    [InlineData(@"\\?\C:\Windows", @"C:\Windows\Temp", true)]
    [InlineData(@"C:\Data\..\Windows", @"C:\Windows\Temp", true)]
    [InlineData(@"D:\", @"D:\anything\below", true)]
    [InlineData(@"D:\", @"C:\anything", false)]
    [InlineData(@"\\server\share\secret", @"\\SERVER\share\secret\x", true)]
    [InlineData(@"\\server\share\secret", @"\\server\share\secrets", false)]
    public void Folder_rules_match_whole_components_case_insensitively(string rule, string path, bool expected)
    {
        Assert.Equal(BlacklistRuleKind.Folder, BlacklistRule.Parse(rule).Kind);
        Assert.Equal(expected, Blocks(rule, path));
    }

    [Fact]
    public void Environment_variables_are_expanded()
    {
        var windows = Environment.GetEnvironmentVariable("SystemRoot")!;
        Assert.True(Blocks("%SystemRoot%", Path.Combine(windows, "System32")));
        Assert.True(Blocks("%systemroot%\\System32", Path.Combine(windows, "System32", "drivers")));
    }

    [Fact]
    public void Unknown_environment_variable_makes_the_rule_invalid()
    {
        var rule = BlacklistRule.Parse("%NO_SUCH_VARIABLE_123%\\x");
        Assert.False(rule.IsValid);
        Assert.Contains("NO_SUCH_VARIABLE_123", rule.Error);
        Assert.False(rule.Matches(@"C:\x"));
    }

    [Theory]
    [InlineData("node_modules", @"C:\code\app\node_modules", true)]
    [InlineData("node_modules", @"C:\code\app\node_modules\lodash\lib", true)]
    [InlineData("node_modules", @"C:\code\app\node_modules_old", false)]
    [InlineData(".git", @"C:\repo\.git\objects", true)]
    [InlineData(".git", @"C:\repo\.github", false)]
    [InlineData("$RECYCLE.BIN", @"D:\$Recycle.Bin\S-1-5", true)]
    [InlineData("System Volume Information", @"E:\System Volume Information", true)]
    public void Name_rules_match_any_folder_with_that_name(string rule, string path, bool expected)
    {
        Assert.Equal(BlacklistRuleKind.Name, BlacklistRule.Parse(rule).Kind);
        Assert.Equal(expected, Blocks(rule, path));
    }

    [Theory]
    [InlineData(@"**\Temp", @"C:\Users\me\AppData\Local\Temp", true)]
    [InlineData(@"**\Temp", @"C:\Users\me\AppData\Local\Temp\x\y", true)]
    [InlineData(@"**\Temp", @"C:\Users\me\Temporary", false)]
    [InlineData(@"C:\Backups\202?-*", @"C:\Backups\2024-01", true)]
    [InlineData(@"C:\Backups\202?-*", @"C:\Backups\2024", false)]
    [InlineData(@"C:\Backups\202?-*", @"C:\Backups\x\2024-01", false)]
    [InlineData(@"C:\Users\*\AppData", @"C:\Users\alice\AppData\Roaming", true)]
    [InlineData(@"C:\Users\*\AppData", @"C:\Users\alice\Docs\AppData", false)]
    [InlineData(@"*.old", @"C:\stuff\archive.old\file", true)]
    [InlineData(@"\\server\*\private", @"\\server\share\private\x", true)]
    public void Pattern_rules(string rule, string path, bool expected)
    {
        Assert.Equal(BlacklistRuleKind.Pattern, BlacklistRule.Parse(rule).Kind);
        Assert.Equal(expected, Blocks(rule, path));
    }

    [Fact]
    public void Relative_paths_are_matched_anywhere()
    {
        var rule = BlacklistRule.Parse(@"AppData\Local\Temp");
        Assert.Equal(BlacklistRuleKind.Pattern, rule.Kind);
        Assert.True(rule.Matches(@"C:\Users\bob\AppData\Local\Temp\cache"));
        Assert.False(rule.Matches(@"C:\Users\bob\AppData\Local\Temporary"));
    }

    [Fact]
    public void Drive_root_rules_are_flagged()
    {
        Assert.True(BlacklistRule.Parse(@"D:\").CoversWholeDrive);
        Assert.True(BlacklistRule.Parse(@"\\server\share").CoversWholeDrive);
        Assert.False(BlacklistRule.Parse(@"D:\Data").CoversWholeDrive);
    }

    [Fact]
    public void Short_names_are_expanded()
    {
        // 8.3 short names can be disabled per volume (some build machines do); only test where they exist.
        if (!Directory.Exists(@"C:\PROGRA~1"))
        {
            return;
        }

        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        Assert.True(Blocks(programFiles, @"C:\PROGRA~1\Common Files"));
    }

    [Fact]
    public void Path_filter_reports_the_matching_rule_and_always_excluded_folders()
    {
        var filter = new PathFilter([BlacklistRule.Parse("node_modules")], [(@"C:\Results", "SuperSearch results folder")]);
        Assert.True(filter.IsBlocked(@"C:\code\node_modules", out var why));
        Assert.Contains("node_modules", why);
        Assert.True(filter.IsBlocked(@"C:\Results\run1", out why));
        Assert.Equal("SuperSearch results folder", why);
        Assert.False(filter.IsBlocked(@"C:\code\src", out _));
    }

    [Fact]
    public void All_default_rules_are_valid_on_this_pc()
    {
        foreach (var text in DefaultBlacklist.Rules)
        {
            Assert.True(BlacklistRule.Parse(text).IsValid, text);
        }
    }

    [Fact]
    public void Glob_translation_is_anchored_and_covers_subtrees()
    {
        Assert.Equal(@"^C:\\x\\[^\\]*(?:\\.*)?$", BlacklistRule.GlobToRegex(@"C:\x\*"));
    }
}
