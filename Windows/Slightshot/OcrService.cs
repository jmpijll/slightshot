using System.Runtime.InteropServices.WindowsRuntime;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace Slightshot;

/// On-device offline OCR powered by Windows.Media.Ocr (zero external dependencies).
internal static class OcrService
{
    internal static async Task<string> RecognizeAsync(BitmapSource source)
    {
        var engine = OcrEngine.TryCreateFromUserProfileLanguages()
            ?? throw new InvalidOperationException("No Windows OCR language pack is available for your user profile.");

        var converted = source.Format == PixelFormats.Bgra32
            ? source
            : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        int width = converted.PixelWidth, height = converted.PixelHeight;
        int stride = checked(width * 4);
        byte[] pixels = new byte[checked(stride * height)];
        converted.CopyPixels(pixels, stride, 0);

        using var softwareBitmap = new SoftwareBitmap(BitmapPixelFormat.Bgra8, width, height, BitmapAlphaMode.Premultiplied);
        softwareBitmap.CopyFromBuffer(pixels.AsBuffer());
        var result = await engine.RecognizeAsync(softwareBitmap).AsTask();
        if (result == null || result.Lines.Count == 0) return "";
        return string.Join(Environment.NewLine, result.Lines.Select(line => line.Text)).Trim();
    }
}
