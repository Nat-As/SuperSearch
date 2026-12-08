using System.Runtime.InteropServices.WindowsRuntime;
using SuperSearch.Core.Matching;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace SuperSearch.Core.Ocr;

public sealed record OcrSettings
{
    /// <summary>Extra Windows OCR passes (rotations, contrast stretch, 2x enlargement) for pictures where the first pass finds nothing.</summary>
    public bool Thorough { get; init; } = true;

    /// <summary>Use the OCR engine built into Windows (the default, fast engine).</summary>
    public bool UseWindowsOcr { get; init; } = true;

    /// <summary>Also use Tesseract, when it is installed, on pictures where Windows OCR found nothing.</summary>
    public bool UseTesseract { get; init; } = true;

    /// <summary>tesseract.exe or its folder; null = look in the standard install folders and PATH.</summary>
    public string? TesseractPath { get; init; }

    /// <summary>Tesseract languages, for example "eng+deu"; null = English if installed, else the first installed language.</summary>
    public string? TesseractLanguages { get; init; }

    /// <summary>Per-picture limit for each engine; a picture that takes longer is reported.</summary>
    public int TimeoutSeconds { get; init; } = 60;

    /// <summary>Pictures read at the same time per engine; 0 = one per logical processor.</summary>
    public int MaxConcurrency { get; init; }
}

public enum OcrOutcome
{
    /// <summary>The picture was read (whether or not a term was found).</summary>
    Read,

    /// <summary>Too small to contain readable text (icons, bullets); intentionally not read.</summary>
    TooSmall,

    /// <summary>Not a picture format Windows can decode (for example EMF/WMF, or a damaged file).</summary>
    Unsupported,

    /// <summary>Recognition failed or timed out in every engine.</summary>
    Failed,
}

/// <summary>
/// Reads text in pictures. Pictures are decoded once with the Windows Imaging Component (PNG, JPEG, GIF,
/// BMP, TIFF incl. multi-page, ICO, JPEG XR, plus WebP/HEIF where Windows has those codecs), then read by:
/// 1. Windows OCR (built in, fast; the default), with extra passes in thorough mode;
/// 2. Tesseract, if installed and enabled, for pictures where Windows OCR found nothing. The engines are
///    complementary (Tesseract copes better with noise, faint text and heavy JPEG; Windows with inverted
///    text and screenshots). See docs/decisions.md.
/// If Windows OCR is unavailable (no OCR language) but Tesseract is installed, Tesseract does the reading.
/// </summary>
public sealed class OcrService
{
    public const int MinDimension = 24;
    public const int MaxFrames = 100;

    private readonly OcrSettings _settings;
    private readonly WindowsOcrEngine? _windows;
    private readonly TesseractEngine? _tesseract;
    private long _picturesRead;

    private OcrService(OcrSettings settings, WindowsOcrEngine? windows, TesseractEngine? tesseract, string description)
    {
        _settings = settings;
        _windows = windows;
        _tesseract = tesseract;
        Description = description;
    }

    /// <summary>Recognition language of the primary engine, for example en-US (or eng for Tesseract only).</summary>
    public string Language => _windows?.Language ?? _tesseract?.Languages ?? "";

    /// <summary>Which engines are used, in words.</summary>
    public string Description { get; }

    public bool UsesWindowsOcr => _windows is not null;

    public bool UsesTesseract => _tesseract is not null;

    /// <summary>For example "5.4.0.20240606", or null when Tesseract is not used.</summary>
    public string? TesseractVersion => _tesseract?.Version;

    public long PicturesRead => Interlocked.Read(ref _picturesRead);

    public long Failures => (_windows?.Failures ?? 0) + (_tesseract?.Failures ?? 0);

    public static int MaxImageDimension => WindowsOcrEngine.MaxImageDimension;

    /// <summary>Creates the service, or returns null with a user-facing reason when no OCR engine can run on this PC.</summary>
    public static OcrService? TryCreate(OcrSettings settings, out string status)
    {
        var concurrency = settings.MaxConcurrency > 0 ? settings.MaxConcurrency : Environment.ProcessorCount;
        var windowsStatus = "Windows OCR switched off";
        var windows = settings.UseWindowsOcr ? WindowsOcrEngine.TryCreate(concurrency, settings.TimeoutSeconds, out windowsStatus) : null;
        TesseractEngine? tesseract = null;
        var tesseractStatus = "Tesseract switched off";
        if (settings.UseTesseract)
        {
            tesseract = TesseractEngine.TryFind(settings.TesseractPath, settings.TesseractLanguages, concurrency, settings.TimeoutSeconds, out tesseractStatus);
        }

        if (windows is null && tesseract is null)
        {
            status = "Text in pictures cannot be read: " + windowsStatus + (settings.UseTesseract ? " " + tesseractStatus : "");
            return null;
        }

        var thorough = settings.Thorough && windows is not null ? ", extra passes for hard-to-read pictures" : "";
        var description = (windows, tesseract) switch
        {
            (not null, not null) => $"{windowsStatus}{thorough}; then {tesseractStatus} for pictures where Windows found nothing",
            (not null, null) => $"{windowsStatus}{thorough}",
            _ => $"{tesseractStatus} (Windows OCR unavailable: {windowsStatus})",
        };
        status = description;
        return new OcrService(settings, windows, tesseract, description);
    }

    /// <summary>Looks for an installed Tesseract without starting a search (for the window's status line).</summary>
    public static string DescribeTesseract(OcrSettings settings)
    {
        var engine = TesseractEngine.TryFind(settings.TesseractPath, settings.TesseractLanguages, 1, 10, out var status);
        return engine is null ? status : $"{status}, installed at {Path.GetDirectoryName(engine.ExePath)}";
    }

    /// <summary>Decodes and reads a picture file or embedded picture, searching every frame/pass until done.</summary>
    public OcrOutcome Search(byte[] picture, SearchContext ctx, string location)
    {
        IReadOnlyList<GrayImage> frames;
        try
        {
            using var stream = new InMemoryRandomAccessStream();
            stream.WriteAsync(picture.AsBuffer()).AsTask(ctx.CancellationToken).GetAwaiter().GetResult();
            stream.Seek(0);
            frames = Decode(stream, ctx.CancellationToken);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return OcrOutcome.Unsupported;
        }

        return SearchFrames(frames, ctx, location);
    }

    /// <summary>Reads an image stream that is already in a decodable format (used for rendered PDF pages).</summary>
    public OcrOutcome Search(IRandomAccessStream picture, SearchContext ctx, string location)
    {
        IReadOnlyList<GrayImage> frames;
        try
        {
            frames = Decode(picture, ctx.CancellationToken);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return OcrOutcome.Unsupported;
        }

        return SearchFrames(frames, ctx, location);
    }

    private OcrOutcome SearchFrames(IReadOnlyList<GrayImage> frames, SearchContext ctx, string location)
    {
        if (frames.Count == 0)
        {
            return OcrOutcome.TooSmall;
        }

        var outcome = OcrOutcome.Read;
        for (var f = 0; f < frames.Count && !ctx.Done; f++)
        {
            var where = frames.Count > 1 ? $"{location}, frame {f + 1}" : location;
            if (SearchFrame(frames[f], ctx, where) == OcrOutcome.Failed)
            {
                outcome = OcrOutcome.Failed;
            }
        }

        return outcome;
    }

    private OcrOutcome SearchFrame(GrayImage image, SearchContext ctx, string location)
    {
        Interlocked.Increment(ref _picturesRead);
        var anyRead = false;
        if (_windows is not null)
        {
            var where = location + " (OCR)";
            var first = _windows.Recognize(image, ctx.CancellationToken);
            if (first is not null)
            {
                anyRead = true;
                if (ctx.Search(first, where) || (_settings.Thorough && ExtraWindowsPasses(image, first, ctx, where)))
                {
                    return OcrOutcome.Read;
                }
            }
        }

        if (_tesseract is not null && !ctx.Done)
        {
            var text = _tesseract.Recognize(image, ctx.CancellationToken);
            if (text is not null)
            {
                anyRead = true;
                ctx.Search(text, location + " (Tesseract OCR)");
            }
        }

        return anyRead ? OcrOutcome.Read : OcrOutcome.Failed;
    }

    /// <summary>Thorough mode: rotations, contrast stretch and enlargement. Returns true when the search is done.</summary>
    private bool ExtraWindowsPasses(GrayImage image, string first, SearchContext ctx, string where)
    {
        // Hardly any real words on a sizeable picture: it may be sideways or upside down (scans, phone photos).
        // A wrong rotation also produces word-like gibberish, so every rotation is tried; stop only on a hit.
        if (CountRealWords(first) < 3 && Math.Min(image.Width, image.Height) >= 200)
        {
            foreach (var degrees in new[] { 270, 90, 180 })
            {
                if (ctx.Search(_windows!.Recognize(image.Rotated(degrees), ctx.CancellationToken), where))
                {
                    return true;
                }
            }
        }

        // Faint or low-contrast text (scans, washed-out photos, heavy JPEG compression).
        var stretched = image.Stretched();
        if (stretched is not null && ctx.Search(_windows!.Recognize(stretched, ctx.CancellationToken), where))
        {
            return true;
        }

        // Small text (screenshots, thumbnails, icons with captions): enlarge. Large pictures gain little and cost a lot.
        var basis = stretched ?? image;
        return Math.Max(basis.Width, basis.Height) <= 2500 && ctx.Search(_windows!.Recognize(basis.Upscaled2x(), ctx.CancellationToken), where);
    }

    /// <summary>Decodes all frames (up to <see cref="MaxFrames"/>) to grayscale, respecting EXIF orientation and the engine's size limit.</summary>
    internal static List<GrayImage> Decode(IRandomAccessStream stream, CancellationToken ct)
    {
        var decoder = BitmapDecoder.CreateAsync(stream).AsTask(ct).GetAwaiter().GetResult();
        var frames = new List<GrayImage>();
        var count = Math.Min(decoder.FrameCount, (uint)MaxFrames);
        for (uint i = 0; i < count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var frame = decoder.GetFrameAsync(i).AsTask(ct).GetAwaiter().GetResult();
            int width = (int)frame.PixelWidth, height = (int)frame.PixelHeight;
            if (width < MinDimension || height < MinDimension)
            {
                continue;
            }

            var transform = new BitmapTransform();
            var scale = Math.Min(1.0, (double)MaxImageDimension / Math.Max(width, height));
            if (scale < 1.0)
            {
                transform.ScaledWidth = (uint)Math.Max(1, width * scale);
                transform.ScaledHeight = (uint)Math.Max(1, height * scale);
                transform.InterpolationMode = BitmapInterpolationMode.Fant;
                width = (int)transform.ScaledWidth;
                height = (int)transform.ScaledHeight;
            }

            var data = frame.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform,
                ExifOrientationMode.RespectExifOrientation, ColorManagementMode.DoNotColorManage).AsTask(ct).GetAwaiter().GetResult();
            var pixels = data.DetachPixelData();
            if (frame.OrientedPixelWidth != frame.PixelWidth)
            {
                (width, height) = (height, width); // EXIF rotation by 90/270 degrees swapped the sides
            }

            if (pixels.Length >= width * height * 4)
            {
                frames.Add(GrayImage.FromPremultipliedBgra(pixels, width, height));
            }
        }

        return frames;
    }

    /// <summary>Tokens of three or more letters: a rough sign that the picture was read the right way up.</summary>
    internal static int CountRealWords(string? text) =>
        string.IsNullOrWhiteSpace(text) ? 0 : text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Count(w => w.Length >= 3 && w.All(char.IsLetter));
}
