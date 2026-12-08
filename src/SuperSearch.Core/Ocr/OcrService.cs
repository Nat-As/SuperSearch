using System.Runtime.InteropServices.WindowsRuntime;
using SuperSearch.Core.Matching;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace SuperSearch.Core.Ocr;

public sealed record OcrSettings
{
    /// <summary>Extra passes (contrast stretch, 2x enlargement, rotations) for pictures where the first pass finds nothing.</summary>
    public bool Thorough { get; init; } = true;

    /// <summary>Per-picture limit; a picture that takes longer is reported and skipped.</summary>
    public int TimeoutSeconds { get; init; } = 60;

    /// <summary>Pictures read at the same time; 0 = one per logical processor.</summary>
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

    /// <summary>Recognition failed or timed out.</summary>
    Failed,
}

/// <summary>
/// Reads text from pictures with the OCR engine built into Windows (Windows.Media.Ocr), so nothing
/// has to be installed or bundled. Decoding uses the Windows Imaging Component (PNG, JPEG, GIF, BMP,
/// TIFF incl. multi-page, ICO, JPEG XR, plus WebP/HEIF where Windows has those codecs).
/// See docs/decisions.md for why this engine was chosen.
/// </summary>
public sealed class OcrService
{
    public const int MinDimension = 24;
    public const int MaxFrames = 100;

    private readonly OcrSettings _settings;
    private readonly Windows.Globalization.Language _language;
    private readonly SemaphoreSlim _gate;
    private readonly System.Collections.Concurrent.ConcurrentBag<OcrEngine> _engines = [];
    private long _picturesRead, _failures;

    private OcrService(OcrSettings settings, Windows.Globalization.Language language)
    {
        _settings = settings;
        _language = language;
        var concurrency = settings.MaxConcurrency > 0 ? settings.MaxConcurrency : Environment.ProcessorCount;
        _gate = new SemaphoreSlim(concurrency, concurrency);
    }

    /// <summary>Language tag used for recognition, for example en-US.</summary>
    public string Language => _language.LanguageTag;

    public string Description => $"Windows OCR ({Language}{(_settings.Thorough ? ", extra passes for hard-to-read pictures" : "")})";

    public long PicturesRead => Interlocked.Read(ref _picturesRead);

    public long Failures => Interlocked.Read(ref _failures);

    public static int MaxImageDimension => (int)OcrEngine.MaxImageDimension;

    /// <summary>Creates the service, or returns null with a user-facing reason when OCR cannot run on this PC.</summary>
    public static OcrService? TryCreate(OcrSettings settings, out string status)
    {
        // OCR engines must never be created on a UI (STA) thread: they are used from worker threads,
        // and an STA-created engine can deadlock the process while it shuts down.
        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
        {
            var (service, message) = Task.Run(() => (TryCreate(settings, out var s), s)).GetAwaiter().GetResult();
            status = message;
            return service;
        }

        try
        {
            var engine = OcrEngine.TryCreateFromUserProfileLanguages();
            if (engine is null)
            {
                var available = OcrEngine.AvailableRecognizerLanguages.FirstOrDefault();
                engine = available is null ? null : OcrEngine.TryCreateFromLanguage(available);
            }

            if (engine is null)
            {
                status = "Text in pictures cannot be read: Windows has no OCR language installed. Add one in Settings > Time & language > Language & region (for example English, with \"Optical character recognition\").";
                return null;
            }

            var service = new OcrService(settings, engine.RecognizerLanguage);
            service._engines.Add(engine);
            status = service.Description;
            return service;
        }
        catch (Exception e) when (e is TypeLoadException or System.Runtime.InteropServices.COMException or PlatformNotSupportedException)
        {
            status = "Text in pictures cannot be read: Windows OCR is not available on this PC (" + e.Message + ").";
            return null;
        }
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
            var where = (frames.Count > 1 ? $"{location}, frame {f + 1}" : location) + " (OCR)";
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
        var first = Recognize(image, ctx.CancellationToken);
        if (first is null)
        {
            return OcrOutcome.Failed;
        }

        if (ctx.Search(first, location) || !_settings.Thorough)
        {
            return OcrOutcome.Read;
        }

        // Hardly any real words on a sizeable picture: it may be sideways or upside down (scans, phone photos).
        // A wrong rotation also produces word-like gibberish, so every rotation is tried; stop only on a hit.
        if (CountRealWords(first) < 3 && Math.Min(image.Width, image.Height) >= 200)
        {
            foreach (var degrees in new[] { 270, 90, 180 })
            {
                if (ctx.Search(Recognize(image.Rotated(degrees), ctx.CancellationToken), location))
                {
                    return OcrOutcome.Read;
                }
            }
        }

        // Faint or low-contrast text (scans, washed-out photos, heavy JPEG compression).
        var stretched = image.Stretched();
        if (stretched is not null && ctx.Search(Recognize(stretched, ctx.CancellationToken), location))
        {
            return OcrOutcome.Read;
        }

        // Small text (screenshots, thumbnails, icons with captions): enlarge. Large pictures gain little and cost a lot.
        var basis = stretched ?? image;
        if (Math.Max(basis.Width, basis.Height) <= 2500)
        {
            ctx.Search(Recognize(basis.Upscaled2x(), ctx.CancellationToken), location);
        }

        return OcrOutcome.Read;
    }

    /// <summary>Runs one recognition pass. Returns null on failure or timeout (never throws, except on cancellation).</summary>
    internal string? Recognize(GrayImage image, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Max(5, _settings.TimeoutSeconds)));
        _gate.Wait(cancellationToken);
        var engine = Rent();
        try
        {
            using var bitmap = SoftwareBitmap.CreateCopyFromBuffer(image.Pixels.AsBuffer(), BitmapPixelFormat.Gray8, image.Width, image.Height);
            var result = engine.RecognizeAsync(bitmap).AsTask(timeout.Token).GetAwaiter().GetResult();
            return string.Join('\n', result.Lines.Select(l => l.Text));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e) when (e is OperationCanceledException or System.Runtime.InteropServices.COMException or ArgumentException or InvalidOperationException)
        {
            Interlocked.Increment(ref _failures);
            return null;
        }
        finally
        {
            _engines.Add(engine);
            _gate.Release();
        }
    }

    private OcrEngine Rent() =>
        _engines.TryTake(out var engine) ? engine : OcrEngine.TryCreateFromLanguage(_language) ?? throw new InvalidOperationException("OCR engine could not be created.");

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
