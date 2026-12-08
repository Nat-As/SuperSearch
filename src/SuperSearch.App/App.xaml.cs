using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace SuperSearch.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        var options = StartupOptions.Parse(e.Args);
#pragma warning disable WPF0001 // Fluent (Windows 11) styling that follows the system light/dark setting.
        // README screenshots are always taken in the light theme so they look the same on every PC.
        ThemeMode = options.ScreenshotFolder is null ? ThemeMode.System : ThemeMode.Light;
#pragma warning restore WPF0001

        DispatcherUnhandledException += OnUnhandled;
        TaskScheduler.UnobservedTaskException += (_, args) => args.SetObserved();
        base.OnStartup(e);

        var window = new MainWindow(options);
        MainWindow = window;
        window.Show();
    }

    private static void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show(
            "Something went wrong, but your files were not changed.\n\n" + e.Exception.Message +
            "\n\nIf this keeps happening, please report it at github.com/Nat-As/SuperSearch/issues.",
            "SuperSearch", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}

/// <summary>Command-line options for the window (mainly used to produce README screenshots).</summary>
public sealed record StartupOptions(string? ScreenshotFolder, IReadOnlyList<string> Folders, string? OutputFolder)
{
    public static StartupOptions Parse(string[] args)
    {
        string? shots = null, output = null;
        var folders = new List<string>();
        for (var i = 0; i + 1 < args.Length; i += 2)
        {
            switch (args[i].ToLowerInvariant())
            {
                case "--screenshots":
                    shots = Path.GetFullPath(args[i + 1]);
                    break;
                case "--folder":
                    folders.Add(Path.GetFullPath(args[i + 1]));
                    break;
                case "--out":
                    output = Path.GetFullPath(args[i + 1]);
                    break;
            }
        }

        return new StartupOptions(shots, folders, output);
    }
}
