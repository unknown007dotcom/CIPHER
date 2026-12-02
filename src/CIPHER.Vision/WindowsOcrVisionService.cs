using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using CIPHER.Core;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace CIPHER.Vision;

/// <summary>
/// Offline OCR backed by the OS-provided WinRT <see cref="OcrEngine"/> (<c>Windows.Media.Ocr</c>).
/// Loaded lazily on first OCR request: zero idle memory footprint and zero cloud uploads.
/// </summary>
public sealed class WindowsOcrVisionService : IVisionCaptureService
{
    private const long MaxImageFileBytes = 32L * 1024 * 1024;

    private readonly Func<string?> _languageProvider;
    private readonly object _gate = new();
    private OcrEngine? _engine;
    private string? _engineLanguage;
    private string _unavailableReason = string.Empty;

    public WindowsOcrVisionService(Func<string?>? languageProvider = null)
    {
        _languageProvider = languageProvider ?? (() => "en-US");
    }

    public bool IsAvailable => GetOrCreateEngine() is not null;

    public string UnavailableReason
    {
        get
        {
            _ = GetOrCreateEngine();
            return _unavailableReason;
        }
    }

    public async Task<string?> ReadWindowTextAsync(IntPtr windowHandle, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var engine = GetOrCreateEngine();
        if (engine is null)
        {
            return null;
        }

        var pngBytes = WindowBitmapCapture.CapturePngBytes(windowHandle);
        if (pngBytes is null || pngBytes.Length == 0)
        {
            return null;
        }

        return await RecognizeBytesAsync(engine, pngBytes, cancellationToken).ConfigureAwait(false);
    }

    public async Task<string?> ReadImageFileTextAsync(string imagePath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath))
        {
            return null;
        }

        var engine = GetOrCreateEngine();
        if (engine is null)
        {
            return null;
        }

        var info = new FileInfo(imagePath);
        if (info.Length <= 0 || info.Length > MaxImageFileBytes)
        {
            return null;
        }

        var bytes = await File.ReadAllBytesAsync(imagePath, cancellationToken).ConfigureAwait(false);
        return await RecognizeBytesAsync(engine, bytes, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<string?> RecognizeBytesAsync(
        OcrEngine engine,
        byte[] rawImageBytes,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        byte[] preparedBytes;
        try
        {
            preparedBytes = NormalizeDimensionsForOcr(rawImageBytes, (int)OcrEngine.MaxImageDimension);
        }
        catch (ArgumentException)
        {
            return null;
        }

        try
        {
            using var stream = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(stream.GetOutputStreamAt(0)))
            {
                writer.WriteBytes(preparedBytes);
                await writer.StoreAsync();
                await writer.FlushAsync();
                writer.DetachStream();
            }

            stream.Seek(0);
            var decoder = await BitmapDecoder.CreateAsync(stream);
            using var softwareBitmap = await decoder.GetSoftwareBitmapAsync(
                BitmapPixelFormat.Bgra8,
                BitmapAlphaMode.Premultiplied);

            cancellationToken.ThrowIfCancellationRequested();
            var result = await engine.RecognizeAsync(softwareBitmap);
            if (result is null)
            {
                return string.Empty;
            }

            var lines = result.Lines
                .Select(line => line.Text?.Trim() ?? string.Empty)
                .Where(line => line.Length > 0)
                .ToList();

            return lines.Count > 0
                ? string.Join(Environment.NewLine, lines)
                : (result.Text?.Trim() ?? string.Empty);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static byte[] NormalizeDimensionsForOcr(byte[] imageBytes, int maxDimension)
    {
        using var inputStream = new MemoryStream(imageBytes, writable: false);
        using var original = new Bitmap(inputStream);

        var scale = 1.0;
        if (original.Height < 48 || original.Width < 120)
        {
            scale = 2.0;
        }

        var maxCurrent = Math.Max(original.Width * scale, original.Height * scale);
        if (maxCurrent > maxDimension)
        {
            scale *= maxDimension / maxCurrent;
        }

        if (Math.Abs(scale - 1.0) < 0.01)
        {
            return imageBytes;
        }

        var targetWidth = Math.Clamp((int)Math.Round(original.Width * scale), 1, maxDimension);
        var targetHeight = Math.Clamp((int)Math.Round(original.Height * scale), 1, maxDimension);

        using var resized = new Bitmap(targetWidth, targetHeight, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(resized))
        {
            graphics.Clear(Color.White);
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.DrawImage(original, 0, 0, targetWidth, targetHeight);
        }

        using var output = new MemoryStream();
        resized.Save(output, ImageFormat.Png);
        return output.ToArray();
    }

    private OcrEngine? GetOrCreateEngine()
    {
        var requestedLanguage = _languageProvider()?.Trim() ?? "en-US";
        lock (_gate)
        {
            if (_engine is not null &&
                string.Equals(_engineLanguage, requestedLanguage, StringComparison.OrdinalIgnoreCase))
            {
                return _engine;
            }

            try
            {
                OcrEngine? created = null;
                if (!string.IsNullOrWhiteSpace(requestedLanguage))
                {
                    try
                    {
                        var language = new Language(requestedLanguage);
                        if (OcrEngine.IsLanguageSupported(language))
                        {
                            created = OcrEngine.TryCreateFromLanguage(language);
                        }
                    }
                    catch (ArgumentException)
                    {
                        // Fall back to installed profile languages below.
                    }
                }

                created ??= OcrEngine.TryCreateFromUserProfileLanguages();
                if (created is null)
                {
                    var fallback = OcrEngine.AvailableRecognizerLanguages.FirstOrDefault();
                    if (fallback is not null)
                    {
                        created = OcrEngine.TryCreateFromLanguage(fallback);
                    }
                }

                if (created is null)
                {
                    _unavailableReason =
                        "No Windows OCR language pack is installed on this PC (install an English or local OCR language pack in Windows Settings > Time & language > Language & region).";
                    return null;
                }

                _engine = created;
                _engineLanguage = requestedLanguage;
                _unavailableReason = string.Empty;
                return _engine;
            }
            catch (Exception ex)
            {
                _unavailableReason = $"Windows.Media.Ocr could not initialize: {ex.Message}";
                return null;
            }
        }
    }
}
