using System.Collections.Concurrent;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace SuperSearch.Core.Ocr;

/// <summary>The OCR engine built into Windows (Windows.Media.Ocr). Fast; in-process; one language at a time.</summary>
internal sealed class WindowsOcrEngine
{
    private readonly Windows.Globalization.Language _language;
    private readonly SemaphoreSlim _gate;
    private readonly ConcurrentBag<OcrEngine> _engines = [];
    private readonly int _timeoutSeconds;
    private long _failures;

    private WindowsOcrEngine(OcrEngine first, int concurrency, int timeoutSeconds)
    {
        _language = first.RecognizerLanguage;
        _engines.Add(first);
        _gate = new SemaphoreSlim(concurrency, concurrency);
        _timeoutSeconds = timeoutSeconds;
    }

    public string Language => _language.LanguageTag;

    public long Failures => Interlocked.Read(ref _failures);

    public static int MaxImageDimension => (int)OcrEngine.MaxImageDimension;

    /// <summary>Creates the engine on a worker (MTA) thread, never on a UI thread. Null with a reason when unavailable.</summary>
    public static WindowsOcrEngine? TryCreate(int concurrency, int timeoutSeconds, out string status)
    {
        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
        {
            var (engine, message) = Task.Run(() => (TryCreate(concurrency, timeoutSeconds, out var s), s)).GetAwaiter().GetResult();
            status = message;
            return engine;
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
                status = "Windows has no OCR language installed. Add one in Settings > Time & language > Language & region (for example English, with \"Optical character recognition\").";
                return null;
            }

            status = $"Windows OCR ({engine.RecognizerLanguage.LanguageTag})";
            return new WindowsOcrEngine(engine, concurrency, timeoutSeconds);
        }
        catch (Exception e) when (e is TypeLoadException or System.Runtime.InteropServices.COMException or PlatformNotSupportedException)
        {
            status = "Windows OCR is not available on this PC (" + e.Message + ").";
            return null;
        }
    }

    /// <summary>One recognition pass. Null on failure or timeout; throws only when the search is cancelled.</summary>
    public string? Recognize(GrayImage image, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Max(5, _timeoutSeconds)));
        _gate.Wait(cancellationToken);
        var engine = _engines.TryTake(out var pooled) ? pooled : OcrEngine.TryCreateFromLanguage(_language);
        try
        {
            if (engine is null)
            {
                Interlocked.Increment(ref _failures);
                return null;
            }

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
            if (engine is not null)
            {
                _engines.Add(engine);
            }

            _gate.Release();
        }
    }
}
