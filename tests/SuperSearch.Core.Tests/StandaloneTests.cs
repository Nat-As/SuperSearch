using System.Xml.Linq;
using SuperSearch.Core.Output;

namespace SuperSearch.Core.Tests;

/// <summary>CLAUDE.md R6: SuperSearch runs standalone: no install, no admin rights, no prerequisites.</summary>
public class StandaloneTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "SuperSearch.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }

    [Fact]
    public void Manifest_never_asks_for_administrator_rights()
    {
        var manifest = File.ReadAllText(Path.Combine(RepoRoot(), "src", "app.manifest"));
        Assert.Contains("level=\"asInvoker\"", manifest, StringComparison.Ordinal);
        Assert.DoesNotContain("requireAdministrator", manifest, StringComparison.Ordinal);
        Assert.DoesNotContain("highestAvailable", manifest, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("SuperSearch.App")]
    [InlineData("SuperSearch.Cli")]
    public void Both_programs_use_the_shared_manifest(string project)
    {
        var csproj = XDocument.Load(Path.Combine(RepoRoot(), "src", project, project + ".csproj"));
        Assert.Equal(@"..\app.manifest", csproj.Descendants("ApplicationManifest").Single().Value);
    }

    [Fact]
    public void Release_build_is_self_contained_single_file()
    {
        var script = File.ReadAllText(Path.Combine(RepoRoot(), "build", "publish.ps1"));
        Assert.Contains("'--self-contained', 'true'", script, StringComparison.Ordinal);
        Assert.Contains("-p:PublishSingleFile=true", script, StringComparison.Ordinal);
        Assert.Contains("-p:IncludeNativeLibrariesForSelfExtract=true", script, StringComparison.Ordinal);
    }

    [Fact]
    public void Settings_use_the_portable_folder_when_it_exists_and_is_writable()
    {
        using var program = new TempTree();
        using var appData = new TempTree();
        Assert.Equal(Path.Combine(appData.Root, "SuperSearch"), SettingsStore.ResolveFolder(program.Root, appData.Root));

        var portable = program.Dir(SettingsStore.PortableFolderName);
        Assert.Equal(portable, SettingsStore.ResolveFolder(program.Root, appData.Root));
        Assert.Empty(Directory.EnumerateFileSystemEntries(portable)); // the write probe leaves nothing behind
    }
}
