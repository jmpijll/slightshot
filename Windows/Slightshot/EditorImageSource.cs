using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using Slightshot.Core;

namespace Slightshot;

/// Frozen pixels and their point mapping; no monitor or screen placement implied.
public sealed record EditorImageSource(BitmapSource Image, double Scale)
{
    public int PixelWidth => Image.PixelWidth;
    public int PixelHeight => Image.PixelHeight;
    public double Width => PixelWidth / Scale;
    public double Height => PixelHeight / Scale;
    public RectD Bounds => new(0, 0, Width, Height);

    public RectD AlignedSelection(RectD selection)
    {
        var pixels = selection.ToPixels(Scale, Scale, PixelWidth, PixelHeight);
        return new(pixels.X / Scale, pixels.Y / Scale, pixels.Width / Scale, pixels.Height / Scale);
    }

    public static EditorImageSource Clipboard(BitmapSource image, double width, double height)
        => new(image, ImageEditorGeometry.FitScale(image.PixelWidth, image.PixelHeight, width, height));
}

internal static class ClipboardImage
{
    public static BitmapSource? Read()
    {
        var data = ClipboardHelper.GetDataObjectWithRetry();
        if (data == null) return null;
        // PNG carries original pixels and alpha even when the Bitmap clipboard
        // representation is an opaque, DPI-adjusted fallback. Never read file drops.
        foreach (string format in new[] { "PNG", DataFormats.Tiff })
        {
            if (!data.GetDataPresent(format, false)) continue;
            object? raw = data.GetData(format, false);
            byte[]? rawBytes = null;
            if (raw is MemoryStream sourceStream)
            {
                using (sourceStream) rawBytes = sourceStream.ToArray();
            }
            else if (raw is byte[] array)
            {
                rawBytes = array;
            }
            if (rawBytes != null)
            {
                using var bytes = new MemoryStream(rawBytes, writable: false);
                try
                {
                    var image = BitmapDecoder.Create(bytes, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
                    image.Freeze(); return image;
                }
                catch (Exception error) when (error is FileFormatException or NotSupportedException or ArgumentException) { }
            }
        }
        if (!data.GetDataPresent(DataFormats.Bitmap, false)) return null;
        var fallback = System.Windows.Clipboard.GetImage();
        fallback?.Freeze(); return fallback;
    }
}
