using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace SuperSearch.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        var options = StartupOptions.Parse(e.Args);
        if (options.ScreenshotFolder is not null)
        {
            // README screenshots are published: never show the real user name in expanded paths.
            foreach (var (name, value) in new[]
            {
                ("USERPROFILE", @"C:\Users\you"),
                ("LOCALAPPDATA", @"C:\Users\you\AppData\Local"),
                ("APPDATA", @"C:\Users\you\AppData\Roaming"),
                ("USERNAME", "you"),
            })
            {
                Environment.SetEnvironmentVariable(name, value);
            }
        }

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

    /// <summary>
    /// Ends the process as soon as the window has closed. Windows' built-in PDF renderer (used to OCR
    /// scanned pages) deadlocks against WPF's graphics stack while system DLLs unload during a normal
    /// exit, leaving an invisible process behind. Everything is already saved by now (settings on
    /// closing; results, skipped list and summary when the search ends), so skipping the unload is safe.
    /// See docs/decisions.md.
    /// </summary>
    protected override void OnExit(ExitEventArgs e)
    {
        base.OnExit(e);
        Console.Out.Flush();
        TerminateProcess(GetCurrentProcess(), (uint)e.ApplicationExitCode);
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool TerminateProcess(IntPtr process, uint exitCode);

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
