using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;

namespace Slightshot;

/// Renders a clean gradient backdrop with padding, rounded corners, and soft
/// drop shadow around a cropped screenshot when Backdrop mode is enabled.
internal static class BackdropRenderer
{
    internal static BitmapSource Apply(BitmapSource source)
    {
        double dpiX = source.DpiX > 0 ? source.DpiX : 96;
        double dpiY = source.DpiY > 0 ? source.DpiY : 96;
        double scaleX = dpiX / 96.0, scaleY = dpiY / 96.0;
        double contentW = source.PixelWidth / scaleX;
        double contentH = source.PixelHeight / scaleY;
        double padding = Math.Clamp(Math.Round(Math.Min(contentW, contentH) * 0.08), 24, 56);
        double cornerRadius = 12;
        double totalW = contentW + padding * 2;
        double totalH = contentH + padding * 2;

        var gradient = new LinearGradientBrush(
            Color.FromRgb(0x66, 0x7E, 0xEA),
            Color.FromRgb(0x76, 0x4B, 0xA2),
            new Point(0, 0),
            new Point(1, 1));
        gradient.Freeze();

        var shadowVisual = new DrawingVisual
        {
            Effect = new DropShadowEffect
            {
                Color = Colors.Black,
                BlurRadius = 24,
                ShadowDepth = 8,
                Direction = 270,
                Opacity = 0.42
            }
        };
        var imageRect = new Rect(padding, padding, contentW, contentH);
        using (var dc = shadowVisual.RenderOpen())
            dc.DrawRoundedRectangle(Brushes.Black, null, imageRect, cornerRadius, cornerRadius);

        var root = new DrawingVisual();
        using (var dc = root.RenderOpen())
        {
            dc.DrawRectangle(gradient, null, new Rect(0, 0, totalW, totalH));
            dc.DrawDrawing(shadowVisual.Drawing);
            dc.PushClip(new RectangleGeometry(imageRect, cornerRadius, cornerRadius));
            dc.DrawImage(source, imageRect);
            dc.Pop();
            dc.DrawRoundedRectangle(null, new Pen(AnnotationRenderer.Brush("#FFFFFF", 0.25), 1), imageRect, cornerRadius, cornerRadius);
        }

        // Render shadowVisual + root cleanly using a ContainerVisual so DropShadowEffect applies.
        var container = new ContainerVisual();
        var bg = new DrawingVisual();
        using (var dc = bg.RenderOpen())
            dc.DrawRectangle(gradient, null, new Rect(0, 0, totalW, totalH));
        var fg = new DrawingVisual();
        using (var dc = fg.RenderOpen())
        {
            dc.PushClip(new RectangleGeometry(imageRect, cornerRadius, cornerRadius));
            dc.DrawImage(source, imageRect);
            dc.Pop();
            dc.DrawRoundedRectangle(null, new Pen(AnnotationRenderer.Brush("#FFFFFF", 0.25), 1), imageRect, cornerRadius, cornerRadius);
        }
        container.Children.Add(bg);
        container.Children.Add(shadowVisual);
        container.Children.Add(fg);

        int pixelW = Math.Max(1, (int)Math.Round(totalW * scaleX));
        int pixelH = Math.Max(1, (int)Math.Round(totalH * scaleY));
        var rendered = new RenderTargetBitmap(pixelW, pixelH, dpiX, dpiY, PixelFormats.Pbgra32);
        rendered.Render(container);
        rendered.Freeze();
        return rendered;
    }
}
