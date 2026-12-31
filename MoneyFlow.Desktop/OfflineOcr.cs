using MoneyFlow.Infrastructure;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Drawing = System.Drawing;
using BitmapFrame = System.Windows.Media.Imaging.BitmapFrame;

namespace MoneyFlow.Desktop;

/// <summary>Read a decoded preview in memory. No network, language installation or file handoff.</summary>
internal static class OfflineOcr
{
    // Windows only guarantees desktop OCR for packaged apps. Probe this process and
    // handle runtime failures independently of the optional Tesseract installation.
    private static readonly Lazy<OcrEngine?> Engine = new(() =>
    {
        try { return OcrEngine.TryCreateFromLanguage(new Windows.Globalization.Language("en-US")); }
        catch (Exception ex) when (OptionalFailure(ex)) { return null; }
    });

    private static bool OptionalFailure(Exception ex) => ex is
        COMException or InvalidOperationException or NotSupportedException or UnauthorizedAccessException or
        ArgumentException or TypeInitializationException or TypeLoadException or IOException or
        DllNotFoundException or EntryPointNotFoundException or System.ComponentModel.Win32Exception or TimeoutException;

    private static bool Tesseract
    {
        get
        {
            try { return ReceiptReader.Available; }
            catch (Exception ex) when (OptionalFailure(ex)) { return false; }
        }
    }

    internal static bool Available => Engine.Value != null || Tesseract;

    internal static async Task<string> ReadAsync(BitmapSource source, bool sinhala, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        // Use Tesseract's bilingual model when requested. Windows OCR here is English only.
        bool useTesseract = Tesseract;
        if (sinhala && useTesseract)
        {
            var result = await ReadTesseractAsync(source, true, cancellation).ConfigureAwait(false);
            if (result.Length > 0) return result;
        }

        cancellation.ThrowIfCancellationRequested();
        if (Engine.Value is { } engine)
        {
            try
            {
                var result = await ReadWindowsAsync(engine, source, cancellation).ConfigureAwait(false);
                if (result.Length > 0) return result;
            }
            catch (Exception ex) when (OptionalFailure(ex)) { /* optional engine unavailable */ }
        }

        cancellation.ThrowIfCancellationRequested();
        return !sinhala && useTesseract
            ? await ReadTesseractAsync(source, false, cancellation).ConfigureAwait(false) : "";
    }

    private static async Task<string> ReadWindowsAsync(OcrEngine engine, BitmapSource source, CancellationToken cancellation)
    {
        int width = source.PixelWidth, height = source.PixelHeight;
        if (Math.Max(width, height) > OcrEngine.MaxImageDimension) return "";
        var pixels = new byte[checked(width * height * 4)];
        new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0).CopyPixels(pixels, width * 4, 0);
        using var bitmap = SoftwareBitmap.CreateCopyFromBuffer(pixels.AsBuffer(), BitmapPixelFormat.Bgra8,
            width, height, BitmapAlphaMode.Ignore);
        var result = await engine.RecognizeAsync(bitmap).AsTask(cancellation).ConfigureAwait(false);
        // Preserve line boundaries for ReceiptFields.Parse. OcrResult.Text flattens them.
        return Normalize(string.Join("\n", result.Lines.Select(line => line.Text)));
    }

    private static async Task<string> ReadTesseractAsync(BitmapSource source, bool sinhala, CancellationToken cancellation)
    {
        try
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(new FormatConvertedBitmap(source, PixelFormats.Gray8, null, 0)));
            using var png = new MemoryStream();
            encoder.Save(png);
            return Normalize(await ReceiptReader.ReadAsync(png.ToArray(), sinhala, cancellation).ConfigureAwait(false));
        }
        catch (Exception ex) when (OptionalFailure(ex)) { return ""; }
    }

    private static string Normalize(string text)
    {
        var normalized = text.ReplaceLineEndings("\n").Normalize(NormalizationForm.FormC).Trim();
        return normalized[..Math.Min(normalized.Length, 16_384)];
    }

    // Isolated synthetic check used only by --smoke. No receipt files or ledger access.
    internal static async Task<string> SmokeAsync()
    {
        if (!Available) return "No local OCR engine available. Manual receipt review enabled.";
        using var image = new Drawing.Bitmap(860, 260);
        using (var canvas = Drawing.Graphics.FromImage(image))
        using (var font = new Drawing.Font("Arial", 34, Drawing.GraphicsUnit.Pixel))
        {
            canvas.Clear(Drawing.Color.White);
            canvas.DrawString("Sample Market\nBread   123.00\nMilk   200.00\nTotal   323.00", font, Drawing.Brushes.Black, 40, 36);
        }
        using var stream = new MemoryStream();
        image.Save(stream, Drawing.Imaging.ImageFormat.Png);
        stream.Position = 0;
        var sample = new PngBitmapDecoder(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
        sample.Freeze();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var text = await Task.Run(() => ReadAsync(sample, false, timeout.Token)).ConfigureAwait(false);
        if (ReceiptFields.Parse(text) is not { Merchant: "Sample Market", Total: 32300 })
            throw new InvalidOperationException("Offline recognition of the generated English receipt failed.");
        return "Offline OCR verified on a generated English receipt.";
    }
}
