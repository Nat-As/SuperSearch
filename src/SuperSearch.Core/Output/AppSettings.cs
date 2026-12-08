using System.Text.Json;
using System.Text.Json.Serialization;
using SuperSearch.Core.Filtering;

namespace SuperSearch.Core.Output;

public sealed class BlacklistEntry
{
    public string Text { get; set; } = "";

    public bool Enabled { get; set; } = true;
}

/// <summary>Everything the user can set. Saved as JSON; also usable as a CLI profile.</summary>
public sealed class AppSettings
{
    /// <summary>Settings format. 2 = Outlook mail stores added to the default blacklist.</summary>
    public const int CurrentVersion = 2;

    public int Version { get; set; } = CurrentVersion;

    public List<string> Folders { get; set; } = [];

    /// <summary>One term per entry.</summary>
    public List<string> Terms { get; set; } = [];

    public bool MatchCase { get; set; }

    public bool WholeWords { get; set; } = true;

    public bool AllHits { get; set; }

    public bool MatchFileNames { get; set; } = true;

    /// <summary>Read text in pictures, scanned PDF pages and pictures inside documents.</summary>
    public bool OcrEnabled { get; set; } = true;

    /// <summary>Extra OCR passes for faint, small or sideways text in pictures where nothing was found.</summary>
    public bool OcrThorough { get; set; } = true;

    /// <summary>Also use Tesseract (if installed) on pictures where Windows OCR found nothing.</summary>
    public bool UseTesseract { get; set; } = true;

    /// <summary>tesseract.exe or its folder; empty = find it automatically.</summary>
    public string? TesseractPath { get; set; }

    /// <summary>Tesseract languages such as "eng+deu"; empty = English if installed.</summary>
    public string? TesseractLanguages { get; set; }

    public Ocr.OcrSettings ToOcrSettings() => new()
    {
        Thorough = OcrThorough,
        UseTesseract = UseTesseract,
        TesseractPath = string.IsNullOrWhiteSpace(TesseractPath) ? null : TesseractPath,
        TesseractLanguages = string.IsNullOrWhiteSpace(TesseractLanguages) ? null : TesseractLanguages,
    };

    public List<BlacklistEntry> Blacklist { get; set; } = DefaultBlacklist.Rules.Select(r => new BlacklistEntry { Text = r }).ToList();

    public string OutputFolder { get; set; } = DefaultOutputFolder;

    /// <summary>0 = automatic (one per logical processor).</summary>
    public int Workers { get; set; }

    public int MaxFileMegabytes { get; set; } = 2048;

    [JsonIgnore]
    public static string DefaultOutputFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "SuperSearch");

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    public static AppSettings FromJson(string json)
    {
        var settings = JsonSerializer.Deserialize<AppSettings>(json, Json) ?? new AppSettings();
        settings.Upgrade();
        return settings;
    }

    /// <summary>Brings settings saved by an older version up to date without undoing the user's choices.</summary>
    internal void Upgrade()
    {
        if (Version < 2)
        {
            // New default rules are added switched on; rules the user already has (on or off) are left alone.
            foreach (var rule in DefaultBlacklist.OutlookStores)
            {
                if (!Blacklist.Any(b => b.Text.Equals(rule, StringComparison.OrdinalIgnoreCase)))
                {
                    Blacklist.Add(new BlacklistEntry { Text = rule });
                }
            }
        }

        Version = CurrentVersion;
    }

    public string ToJson() => JsonSerializer.Serialize(this, Json);
}

/// <summary>
/// Where settings live. Portable mode: a "SuperSearch.settings" folder next to the program (the
/// release zip ships one), so settings travel with the program on a USB stick. Otherwise, or when
/// that folder cannot be written without administrator rights (for example under Program Files),
/// %APPDATA%\SuperSearch. SuperSearch never needs an install, admin rights or the registry.
/// </summary>
public static class SettingsStore
{
    public const string PortableFolderName = "SuperSearch.settings";

    private static readonly Lazy<string> Resolved = new(() => ResolveFolder(
        AppContext.BaseDirectory, Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)));

    public static string Folder => Resolved.Value;

    internal static string ResolveFolder(string programFolder, string appData)
    {
        var portable = Path.Combine(programFolder, PortableFolderName);
        return new DirectoryInfo(portable).Exists && OutputFiles.CanWriteTo(portable)
            ? portable
            : Path.Combine(appData, "SuperSearch");
    }

    public static string FilePath => Path.Combine(Folder, "settings.json");

    public static AppSettings Load()
    {
        try
        {
            var json = OutputFiles.ReadText(FilePath);
            return json is null ? new AppSettings() : AppSettings.FromJson(json);
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return new AppSettings();
        }
    }

    public static bool Save(AppSettings settings)
    {
        try
        {
            OutputFiles.CreateFolder(Folder);
            return OutputFiles.WriteAtomic(FilePath, settings.ToJson());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
