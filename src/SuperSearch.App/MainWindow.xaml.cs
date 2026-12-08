using System.IO;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using SuperSearch.Core.Filtering;
using SuperSearch.Core.Matching;
using SuperSearch.Core.Ocr;
using SuperSearch.Core.Output;
using SuperSearch.Core.Scanning;

namespace SuperSearch.App;

public partial class MainWindow : Window
{
    private const int MaxSkipRowsShown = 50_000;

    private readonly StartupOptions _startup;
    private readonly ObservableCollection<string> _folders = [];
    private readonly ObservableCollection<ResultRow> _results = [];
    private readonly ObservableCollection<SkipRow> _skipped = [];
    private readonly ObservableCollection<BlacklistItemViewModel> _blacklist = [];
    private readonly ObservableCollection<FolderNodeViewModel> _tree = [];
    private readonly ObservableCollection<string> _active = [];
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private Scanner? _scanner;
    private CancellationTokenSource? _cts;
    private Task? _run;
    private string? _lastRunFolder;

    public MainWindow(StartupOptions startup)
    {
        _startup = startup;
        InitializeComponent();
        FoldersList.ItemsSource = _folders;
        ResultsGrid.ItemsSource = _results;
        SkippedGrid.ItemsSource = _skipped;
        BlacklistGrid.ItemsSource = _blacklist;
        FolderTree.ItemsSource = _tree;
        ActiveList.ItemsSource = _active;
        _timer.Tick += (_, _) => Refresh();
        var initial = startup.ScreenshotFolder is null ? SettingsStore.Load() : new AppSettings();
        CheckOcr(initial);
        LoadSettings(initial);
        if (startup.ScreenshotFolder is not null)
        {
            ApplyScreenshotSetup();
        }

        Title = $"SuperSearch {AppVersion}";
        VersionText.Text = "v" + AppVersion;
        UpdateTabHeaders();
        RenderTallies(null);
        Loaded += async (_, _) =>
        {
            if (_startup.ScreenshotFolder is not null)
            {
                await TakeScreenshotsAsync(_startup.ScreenshotFolder);
            }
        };
    }

    private static string AppVersion =>
        typeof(MainWindow).Assembly.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "";

    // ------------------------------------------------------------------ settings

    private void LoadSettings(AppSettings s)
    {
        _folders.Clear();
        foreach (var f in s.Folders)
        {
            _folders.Add(f);
        }

        TermsBox.Text = string.Join(Environment.NewLine, s.Terms);
        MatchCaseBox.IsChecked = s.MatchCase;
        WholeWordsBox.IsChecked = s.WholeWords;
        FileNamesBox.IsChecked = s.MatchFileNames;
        AllHitsBox.IsChecked = s.AllHits;
        _loadedOcrEnabled = s.OcrEnabled;
        OcrBox.IsChecked = s.OcrEnabled && _ocrAvailable;
        OcrThoroughBox.IsChecked = s.OcrThorough;
        TesseractBox.IsChecked = s.UseTesseract;
        _tesseractPath = s.TesseractPath;
        _tesseractLanguages = s.TesseractLanguages;
        OutputBox.Text = string.IsNullOrWhiteSpace(s.OutputFolder) ? AppSettings.DefaultOutputFolder : s.OutputFolder;
        SetBlacklist(s.Blacklist);
        _workers = s.Workers;
        _maxFileMegabytes = s.MaxFileMegabytes;
    }

    private int _workers;
    private int _maxFileMegabytes = 2048;

    private AppSettings CurrentSettings() => new()
    {
        Folders = [.. _folders],
        Terms = Terms(),
        MatchCase = MatchCaseBox.IsChecked == true,
        WholeWords = WholeWordsBox.IsChecked == true,
        MatchFileNames = FileNamesBox.IsChecked == true,
        AllHits = AllHitsBox.IsChecked == true,
        OcrEnabled = OcrBox.IsChecked == true || !_ocrAvailable && _loadedOcrEnabled,
        OcrThorough = OcrThoroughBox.IsChecked == true,
        UseTesseract = TesseractBox.IsChecked == true,
        TesseractPath = _tesseractPath,
        TesseractLanguages = _tesseractLanguages,
        Blacklist = _blacklist.Select(b => b.ToEntry()).ToList(),
        OutputFolder = OutputBox.Text.Trim(),
        Workers = _workers,
        MaxFileMegabytes = _maxFileMegabytes,
    };

    private void SaveSettings()
    {
        if (_startup.ScreenshotFolder is null)
        {
            SettingsStore.Save(CurrentSettings());
        }
    }

    private List<string> Terms() =>
        TermsBox.Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct().ToList();

    private void SetBlacklist(IEnumerable<BlacklistEntry> entries)
    {
        _blacklist.Clear();
        foreach (var e in entries)
        {
            _blacklist.Add(new BlacklistItemViewModel(e.Text, e.Enabled));
        }
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (_run is { IsCompleted: false })
        {
            var answer = MessageBox.Show(this, "A search is still running. Stop it and close SuperSearch?\n\nResults found so far are already saved.",
                "SuperSearch", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes)
            {
                e.Cancel = true;
                return;
            }

            _cts?.Cancel();
            try
            {
                _run.Wait(TimeSpan.FromSeconds(15)); // results.csv is written row by row, so nothing found so far is lost
            }
            catch (AggregateException)
            {
                // Already reported in the summary.
            }
        }

        CommitGridEdits();
        SaveSettings();
        base.OnClosing(e);
    }

    // ------------------------------------------------------------------ OCR

    private bool _ocrAvailable = true;
    private bool _loadedOcrEnabled = true;
    private string? _tesseractPath;
    private string? _tesseractLanguages;

    /// <summary>Finds out once which OCR engines can run on this PC, and says so under the checkboxes.</summary>
    private void CheckOcr(AppSettings s)
    {
        var service = OcrService.TryCreate(s.ToOcrSettings() with { UseTesseract = true }, out var status);
        _ocrAvailable = service is not null;
        OcrStatusText.Text = service switch
        {
            null => status,
            { UsesWindowsOcr: true, UsesTesseract: true } => $"Uses the text recognition built into Windows ({service.Language}), and Tesseract {service.TesseractVersion}.",
            { UsesWindowsOcr: true } => $"Uses the text recognition built into Windows ({service.Language}).",
            _ => $"Uses Tesseract {service.TesseractVersion} (Windows has no OCR language).",
        };
        TesseractStatusText.Text = service?.UsesTesseract == true
            ? $"Tesseract {service.TesseractVersion} found."
            : "Not installed (optional). To add it, run:  winget install UB-Mannheim.TesseractOCR  then restart SuperSearch.";
        if (!_ocrAvailable)
        {
            OcrBox.IsChecked = false;
            OcrBox.IsEnabled = false;
        }

        OcrBox_Changed(this, new RoutedEventArgs());
    }

    private void OcrBox_Changed(object sender, RoutedEventArgs e)
    {
        if (OcrThoroughBox is not null)
        {
            OcrThoroughBox.IsEnabled = OcrBox.IsChecked == true;
            TesseractBox.IsEnabled = OcrBox.IsChecked == true;
        }
    }

    // ------------------------------------------------------------------ step 1: folders

    private void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Choose folders to search", Multiselect = true };
        if (dialog.ShowDialog(this) == true)
        {
            foreach (var f in dialog.FolderNames)
            {
                AddFolder(f);
            }
        }
    }

    private void AddFolder(string path)
    {
        if (!_folders.Contains(path, StringComparer.OrdinalIgnoreCase))
        {
            _folders.Add(path);
        }
    }

    private void RemoveFolder_Click(object sender, RoutedEventArgs e)
    {
        foreach (var f in FoldersList.SelectedItems.Cast<string>().ToList())
        {
            _folders.Remove(f);
        }
    }

    private void FoldersList_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Delete)
        {
            RemoveFolder_Click(sender, e);
        }
    }

    private void FoldersList_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Link : DragDropEffects.None;
        e.Handled = true;
    }

    private void FoldersList_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths)
        {
            foreach (var p in paths)
            {
                // A dropped file means "search the folder it is in".
                var folder = new DirectoryInfo(p).Exists ? p : Path.GetDirectoryName(p);
                if (folder is not null)
                {
                    AddFolder(folder);
                }
            }
        }
    }

    private void BrowseOutput_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Choose where to save results" };
        if (dialog.ShowDialog(this) == true)
        {
            OutputBox.Text = dialog.FolderName;
        }
    }

    // ------------------------------------------------------------------ step 3: run

    private async void Start_Click(object sender, RoutedEventArgs e)
    {
        CommitGridEdits();
        var settings = CurrentSettings();
        if (settings.Folders.Count == 0)
        {
            Warn("Add at least one folder to search (step 1).");
            return;
        }

        if (settings.Terms.Count == 0)
        {
            Warn("Type at least one word or phrase to search for (step 2).");
            TermsBox.Focus();
            return;
        }

        var badRule = _blacklist.FirstOrDefault(b => b.Enabled && !b.Rule.IsValid);
        if (badRule is not null)
        {
            Tabs.SelectedItem = BlacklistTab;
            Warn($"The blacklist rule \"{badRule.Text}\" cannot be used: {badRule.Rule.Error}\n\nFix it or untick it, then start again.");
            return;
        }

        var options = new ScanOptions
        {
            Roots = settings.Folders,
            Terms = settings.Terms.Select(t => new SearchTerm(t, settings.MatchCase, settings.WholeWords)).ToList(),
            Blacklist = _blacklist.Where(b => b.Enabled).Select(b => b.Text).ToList(),
            OutputFolder = string.IsNullOrWhiteSpace(settings.OutputFolder) ? AppSettings.DefaultOutputFolder : settings.OutputFolder,
            AlsoExclude = [SettingsStore.Folder],
            AllHits = settings.AllHits,
            MatchFileNames = settings.MatchFileNames,
            Ocr = OcrBox.IsChecked == true ? settings.ToOcrSettings() : null,
            Workers = settings.Workers,
            MaxFileBytes = settings.MaxFileMegabytes * 1024L * 1024,
        };

        try
        {
            _scanner = new Scanner(options);
        }
        catch (ScanSetupException ex)
        {
            Warn(ex.Message);
            return;
        }

        SaveSettings();
        _results.Clear();
        _skipped.Clear();
        _tree.Clear();
        _active.Clear();
        SetRunning(true);
        Tabs.SelectedItem = ResultsTab;
        _cts = new CancellationTokenSource();
        var scanner = _scanner;
        var token = _cts.Token;
        _run = Task.Run(() => scanner.RunAsync(token));
        _timer.Start();
        try
        {
            await _run;
        }
        catch (Exception ex)
        {
            Warn("The search stopped because of an error: " + ex.Message + "\n\nResults found so far are saved in the results folder.");
        }
        finally
        {
            _timer.Stop();
            Refresh();
            _lastRunFolder = scanner.Session.RunFolder;
            SetRunning(false);
        }
    }

    private void Stop_Click(object sender, RoutedEventArgs e)
    {
        _cts?.Cancel();
        StopButton.IsEnabled = false;
        StatusText.Text = "Stopping…";
    }

    private void OpenResults_Click(object sender, RoutedEventArgs e)
    {
        if (_lastRunFolder is { Length: > 0 })
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_lastRunFolder}\"") { UseShellExecute = true });
        }
    }

    private void SetRunning(bool running)
    {
        SetupPanel.IsEnabled = !running;
        OutputPanel.IsEnabled = !running;
        ActivePanel.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        StartButton.IsEnabled = !running;
        StopButton.IsEnabled = running;
        BlacklistGrid.IsReadOnly = running;
        OpenResultsButton.IsEnabled = !running && _scanner?.Session.RunFolder is { Length: > 0 };
    }

    /// <summary>Pulls the engine's live state into the window (4 times a second while searching).</summary>
    private void Refresh()
    {
        var s = _scanner?.Session;
        if (s is null)
        {
            return;
        }

        if (_tree.Count == 0 && s.Tree.Count > 0)
        {
            foreach (var root in s.Tree)
            {
                _tree.Add(new FolderNodeViewModel(root));
            }
        }

        foreach (var node in _tree)
        {
            node.Refresh();
        }

        for (var i = 0; i < 2000 && s.NewResults.TryDequeue(out var row); i++)
        {
            _results.Add(row);
        }

        for (var i = 0; i < 2000 && s.NewSkips.TryDequeue(out var skip); i++)
        {
            if (_skipped.Count < MaxSkipRowsShown)
            {
                _skipped.Add(skip);
            }
        }

        var active = s.ActiveFiles.Where(f => f is not null).Select(f => f!).Take(8).ToList();
        if (!active.SequenceEqual(_active))
        {
            _active.Clear();
            foreach (var f in active)
            {
                _active.Add(f);
            }
        }

        var c = CultureInfo.CurrentCulture;
        Progress.Value = s.Progress;
        var eta = s.EstimatedRemaining is { } left ? $" · about {Duration(left)} left" : "";
        StatusText.Text = s.Phase switch
        {
            ScanPhase.Starting or ScanPhase.Planning => "Looking at the folders…",
            ScanPhase.Searching => string.Create(c, $"Searching… {s.Progress * 100:0.0}% · {s.UnitsComplete:N0} of {s.Units.Count:N0} folders · {s.FilesSearched:N0} files · {s.FilesWithHits:N0} with matches · {Duration(s.Elapsed)}{eta}"),
            ScanPhase.Finished => string.Create(c, $"Finished in {Duration(s.Elapsed)}: {s.FilesWithHits:N0} files with matches out of {s.FilesSearched:N0} searched."),
            ScanPhase.Stopped => string.Create(c, $"Stopped after {Duration(s.Elapsed)}: {s.FilesWithHits:N0} files with matches so far ({s.Progress * 100:0.0}% done)."),
            _ => "The search failed: " + s.FailureMessage,
        };
        CurrentText.Text = s.IsRunning && s.CurrentDirectory is { } dir ? dir : s.RunFolder is { Length: > 0 } run && !s.IsRunning ? "Results saved in " + run : "";
        RenderTallies(s);
        UpdateTabHeaders();
    }

    private void RenderTallies(ScanSession? s)
    {
        var c = CultureInfo.CurrentCulture;
        (string Label, long Value)[] items =
        [
            ("Files searched", s?.FilesSearched ?? 0),
            ("With matches", s?.FilesWithHits ?? 0),
            ("Partly searched", s?.FilesPartlySearched ?? 0),
            ("Skipped", s?.FilesSkipped ?? 0),
            ("Errors", s?.FilesFailed ?? 0),
            ("Folders", s?.DirectoriesTraversed ?? 0),
            ("Folders excluded", s?.DirectoriesExcluded ?? 0),
            ("Unreadable folders", s?.DirectoriesUnreadable ?? 0),
            ("Pictures read (OCR)", s?.PicturesRead ?? 0),
        ];
        if (TallyPanel.Children.Count == 0)
        {
            foreach (var (label, _) in items)
            {
                var value = new TextBlock { FontSize = 20, FontWeight = FontWeights.SemiBold };
                var panel = new StackPanel { Margin = new Thickness(0, 0, 28, 6), MinWidth = 90 };
                panel.Children.Add(value);
                panel.Children.Add(new TextBlock { Text = label, Opacity = 0.7 });
                TallyPanel.Children.Add(panel);
            }
        }

        for (var i = 0; i < items.Length; i++)
        {
            ((TextBlock)((StackPanel)TallyPanel.Children[i]).Children[0]).Text = items[i].Value.ToString("N0", c);
        }
    }

    private void UpdateTabHeaders()
    {
        var c = CultureInfo.CurrentCulture;
        ResultsTab.Header = string.Create(c, $"Results ({_results.Count:N0})");
        var s = _scanner?.Session;
        var notSearched = s is null ? _skipped.Count : s.FilesSkipped + s.FilesPartlySearched + s.FilesFailed + s.DirectoriesExcluded + s.DirectoriesUnreadable;
        SkippedTab.Header = string.Create(c, $"Not searched ({notSearched:N0})");
        BlacklistTab.Header = string.Create(c, $"Blacklist ({_blacklist.Count(b => b.Enabled)})");
    }

    private static string Duration(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours}h {t.Minutes:00}m" : t.TotalMinutes >= 1 ? $"{(int)t.TotalMinutes}m {t.Seconds:00}s" : $"{t.Seconds}s";

    // ------------------------------------------------------------------ results

    private static string? SelectedPath(DataGrid grid) => grid.SelectedItem switch
    {
        ResultRow r => r.FullPath,
        SkipRow s => s.FullPath,
        _ => null,
    };

    private DataGrid? FocusedGrid() => Tabs.SelectedItem == SkippedTab ? SkippedGrid : ResultsGrid;

    private void ResultsGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is DataGrid grid && SelectedPath(grid) is { } path)
        {
            if (grid == ResultsGrid)
            {
                OpenFile(path);
            }
            else
            {
                ShowInFolder(path);
            }
        }
    }

    private void OpenFile_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedPath(ResultsGrid) is { } path)
        {
            OpenFile(path);
        }
    }

    private void ShowInFolder_Click(object sender, RoutedEventArgs e)
    {
        if (FocusedGrid() is { } grid && SelectedPath(grid) is { } path)
        {
            ShowInFolder(path);
        }
    }

    private void CopyPath_Click(object sender, RoutedEventArgs e)
    {
        if (FocusedGrid() is { } grid)
        {
            var paths = grid.SelectedItems.Cast<object>().Select(o => o switch { ResultRow r => r.FullPath, SkipRow s => s.FullPath, _ => null }).OfType<string>();
            Clipboard.SetText(string.Join(Environment.NewLine, paths));
        }
    }

    private void OpenFile(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Warn($"Windows could not open this file: {ex.Message}");
        }
    }

    private static void ShowInFolder(string path) =>
        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });

    // ------------------------------------------------------------------ blacklist

    private void AddRule_Click(object sender, RoutedEventArgs e) => AddRule(NewRuleBox.Text);

    private void NewRuleBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            AddRule(NewRuleBox.Text);
            e.Handled = true;
        }
    }

    private void AddRule(string text)
    {
        text = text.Trim();
        if (text.Length == 0)
        {
            return;
        }

        var existing = _blacklist.FirstOrDefault(b => b.Text.Equals(text, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            existing.Enabled = true;
            BlacklistGrid.SelectedItem = existing;
        }
        else
        {
            var item = new BlacklistItemViewModel(text, true);
            _blacklist.Add(item);
            BlacklistGrid.SelectedItem = item;
            BlacklistGrid.ScrollIntoView(item);
        }

        NewRuleBox.Clear();
        UpdateTabHeaders();
    }

    private void AddBlacklistFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Choose folders that should never be searched", Multiselect = true };
        if (dialog.ShowDialog(this) == true)
        {
            foreach (var f in dialog.FolderNames)
            {
                AddRule(f);
            }
        }
    }

    private void RemoveRule_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in BlacklistGrid.SelectedItems.OfType<BlacklistItemViewModel>().ToList())
        {
            _blacklist.Remove(item);
        }

        UpdateTabHeaders();
    }

    private void ResetRules_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "Replace the blacklist with the default rules?", "SuperSearch", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
        {
            SetBlacklist(DefaultBlacklist.Rules.Select(r => new BlacklistEntry { Text = r }));
            UpdateTabHeaders();
        }
    }

    private void ImportRules_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "Import blacklist", Filter = "Text files (*.txt)|*.txt|All files (*.*)|*.*" };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        var text = OutputFiles.ReadText(dialog.FileName) ?? "";
        foreach (var line in text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (line.StartsWith("# off:", StringComparison.OrdinalIgnoreCase))
            {
                var rule = line[6..].Trim();
                if (rule.Length > 0 && !_blacklist.Any(b => b.Text.Equals(rule, StringComparison.OrdinalIgnoreCase)))
                {
                    _blacklist.Add(new BlacklistItemViewModel(rule, false));
                }
            }
            else if (!line.StartsWith('#'))
            {
                AddRule(line);
            }
        }

        UpdateTabHeaders();
    }

    private void ExportRules_Click(object sender, RoutedEventArgs e)
    {
        CommitGridEdits();
        var dialog = new SaveFileDialog { Title = "Export blacklist", Filter = "Text files (*.txt)|*.txt", FileName = "SuperSearch blacklist.txt" };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        var lines = new List<string> { "# SuperSearch blacklist: one rule per line. Lines starting with # are comments; \"# off:\" marks a switched-off rule." };
        lines.AddRange(_blacklist.Select(b => b.Enabled ? b.Text : "# off: " + b.Text));
        if (!OutputFiles.WriteAtomic(dialog.FileName, string.Join(Environment.NewLine, lines) + Environment.NewLine))
        {
            Warn("The blacklist could not be saved there. Choose another place.");
        }
    }

    private void TestPathBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            TestPath_Click(sender, e);
            e.Handled = true;
        }
    }

    private void TestPath_Click(object sender, RoutedEventArgs e)
    {
        CommitGridEdits();
        var path = TestPathBox.Text.Trim().Trim('"');
        if (path.Length == 0)
        {
            TestPathResult.Text = "Type or paste a folder path, for example C:\\Windows\\System32.";
            return;
        }

        try
        {
            var filter = new PathFilter(_blacklist.Where(b => b.Enabled).Select(b => b.Rule));
            TestPathResult.Text = filter.IsBlocked(path, out var why)
                ? $"Excluded: {PathNormalizer.Normalize(path)} will not be searched ({why})."
                : $"Not excluded: {PathNormalizer.Normalize(path)} will be searched.";
        }
        catch (ArgumentException ex)
        {
            TestPathResult.Text = ex.Message;
        }
    }

    private void CommitGridEdits()
    {
        BlacklistGrid.CommitEdit(DataGridEditingUnit.Row, exitEditingMode: true);
    }

    private void Warn(string message) => MessageBox.Show(this, message, "SuperSearch", MessageBoxButton.OK, MessageBoxImage.Information);

    // ------------------------------------------------------------------ README screenshots

    private void ApplyScreenshotSetup()
    {
        _folders.Clear();
        foreach (var f in _startup.Folders)
        {
            _folders.Add(f);
        }

        TermsBox.Text = string.Join(Environment.NewLine, "Lorem ipsum", "dolor", "consectetur");
        if (_startup.OutputFolder is not null)
        {
            OutputBox.Text = _startup.OutputFolder;
        }
    }

    private async Task TakeScreenshotsAsync(string folder)
    {
        OutputFiles.CreateFolder(folder);
        await Task.Delay(800);
        Capture(Path.Combine(folder, "1-start.png"));
        Start_Click(this, new RoutedEventArgs());
        while (_run is null || !_run.IsCompleted)
        {
            await Task.Delay(200);
        }

        await Task.Delay(600);
        Tabs.SelectedItem = ResultsTab;
        await Task.Delay(400);
        Capture(Path.Combine(folder, "2-results.png"));
        Tabs.SelectedItem = ProgressTab;
        await Task.Delay(400);
        Capture(Path.Combine(folder, "3-progress.png"));
        Tabs.SelectedItem = SkippedTab;
        await Task.Delay(400);
        Capture(Path.Combine(folder, "4-not-searched.png"));
        Tabs.SelectedItem = BlacklistTab;
        TestPathBox.Text = Path.Combine(Environment.GetEnvironmentVariable("SystemRoot") ?? @"C:\Windows", "System32");
        TestPath_Click(this, new RoutedEventArgs());
        await Task.Delay(400);
        Capture(Path.Combine(folder, "5-blacklist.png"));
        Close();
    }

    private void Capture(string path)
    {
        UpdateLayout();
        var source = (FrameworkElement)Content;
        var dpi = VisualTreeHelper.GetDpi(this);
        var bitmap = new RenderTargetBitmap(
            (int)Math.Ceiling(source.ActualWidth * dpi.DpiScaleX), (int)Math.Ceiling(source.ActualHeight * dpi.DpiScaleY),
            dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, source.ActualWidth, source.ActualHeight));
            dc.DrawRectangle(new VisualBrush(source), null, new Rect(0, 0, source.ActualWidth, source.ActualHeight));
        }

        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        OutputFiles.WriteBytes(path, ms.ToArray());
    }
}
