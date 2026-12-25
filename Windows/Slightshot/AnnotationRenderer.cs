using System.Collections.Concurrent;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Slightshot.Core;

namespace Slightshot;

internal static class AnnotationRenderer
{
    private static readonly ConcurrentDictionary<(string Hex, byte Alpha), SolidColorBrush> BrushCache = new();

    internal static SolidColorBrush Brush(string hex, double alpha = 1)
    {
        byte a = (byte)Math.Round(255 * Math.Clamp(alpha, 0, 1));
        return BrushCache.GetOrAdd((hex, a), static key =>
        {
            var color = (Color)ColorConverter.ConvertFromString(key.Hex);
            color.A = key.Alpha;
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        });
    }

    internal static Point Point(PointD p) => new(p.X, p.Y);
    internal static Rect Rect(RectD r) => new(r.X, r.Y, Math.Max(0, r.Width), Math.Max(0, r.Height));

    internal static FormattedText Text(string text, double size, Brush brush, double pixelsPerDip = 1, bool monospace = false, double maxWidth = 0)
    {
        var formatted = new FormattedText(
            text,
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface(new FontFamily(monospace ? "Consolas" : "Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal),
            size,
            brush,
            pixelsPerDip);
        if (maxWidth > 0 && double.IsFinite(maxWidth))
            formatted.MaxTextWidth = maxWidth;
        return formatted;
    }

    public static void Draw(DrawingContext dc, Annotation annotation, double pixelsPerDip = 1, RectD? spotlightClip = null)
    {
        var points = annotation.Points;
        if (points.Length == 0) return;
        var brush = Brush(annotation.Color, annotation.Alpha);
        double width = annotation.EffectiveWidth;
        var pen = new Pen(brush, width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round }; pen.Freeze();
        Point start = Point(points[0]), end = Point(points[^1]);
        switch (annotation.Tool)
        {
            case Tool.Pen:
            case Tool.Marker:
                if (points.Length == 1) { dc.DrawEllipse(brush, null, start, width / 2, width / 2); break; }
                var stroke = new StreamGeometry();
                using (var path = stroke.Open())
                {
                    path.BeginFigure(start, false, false);
                    if (points.Length == 2) path.LineTo(end, true, false);
                    else for (int i = 0; i < points.Length - 1; i++)
                    {
                        var p0 = points[Math.Max(i - 1, 0)]; var p1 = points[i]; var p2 = points[i + 1]; var p3 = points[Math.Min(i + 2, points.Length - 1)];
                        path.BezierTo(new(p1.X + (p2.X - p0.X) / 6, p1.Y + (p2.Y - p0.Y) / 6), new(p2.X - (p3.X - p1.X) / 6, p2.Y - (p3.Y - p1.Y) / 6), Point(p2), true, false);
                    }
                }
                stroke.Freeze(); dc.DrawGeometry(null, pen, stroke); break;
            case Tool.Line: dc.DrawLine(pen, start, end); break;
            case Tool.Arrow:
                double dx = end.X - start.X, dy = end.Y - start.Y, length = Math.Sqrt(dx * dx + dy * dy);
                if (length < 0.5) break;
                double headLength = Math.Min(Math.Max(width * 4.5, 10), length), headWidth = headLength * 0.62;
                double ux = dx / length, uy = dy / length;
                var @base = new Point(end.X - ux * headLength, end.Y - uy * headLength);
                dc.DrawLine(pen, start, new(end.X - ux * headLength * 0.75, end.Y - uy * headLength * 0.75));
                var head = new StreamGeometry();
                using (var path = head.Open()) { path.BeginFigure(end, true, true); path.LineTo(new(@base.X - uy * headWidth / 2, @base.Y + ux * headWidth / 2), true, false); path.LineTo(new(@base.X + uy * headWidth / 2, @base.Y - ux * headWidth / 2), true, false); }
                head.Freeze(); dc.DrawGeometry(brush, null, head); break;
            case Tool.Rectangle:
                var rectangle = Rect(RectD.Between(points[0], points[^1]));
                if (rectangle.Width < width || rectangle.Height < width) break;
                rectangle.Inflate(-width / 2, -width / 2);
                var rectPen = new Pen(brush, width); rectPen.Freeze();
                dc.DrawRectangle(null, rectPen, rectangle); break;
            case Tool.Ellipse:
                var ellipseRect = Rect(RectD.Between(points[0], points[^1]));
                if (ellipseRect.Width < width || ellipseRect.Height < width) break;
                ellipseRect.Inflate(-width / 2, -width / 2);
                var ellipsePen = new Pen(brush, width); ellipsePen.Freeze();
                dc.DrawEllipse(null, ellipsePen, new Point(ellipseRect.X + ellipseRect.Width / 2, ellipseRect.Y + ellipseRect.Height / 2), ellipseRect.Width / 2, ellipseRect.Height / 2);
                break;
            case Tool.Spotlight:
                DrawSpotlight(dc, RectD.Between(points[0], points[^1]), spotlightClip);
                break;
            case Tool.Text:
                // Match TextBox wrapping width so committed text wraps identically to typed text.
                dc.DrawText(Text(annotation.Text, annotation.FontSize, Brush("#000000", 0.55), pixelsPerDip, maxWidth: annotation.MaxWidth), new(start.X, start.Y + 1));
                dc.DrawText(Text(annotation.Text, annotation.FontSize, brush, pixelsPerDip, maxWidth: annotation.MaxWidth), start); break;
            case Tool.Step: DrawStep(dc, annotation, brush, start, pixelsPerDip); break;
        }
    }

    private static void DrawSpotlight(DrawingContext dc, RectD focus, RectD? clip)
    {
        if (focus.Width < 1 || focus.Height < 1) return;
        Rect outer = clip is { } c ? Rect(c) : new Rect(-10000, -10000, 20000, 20000);
        Rect hole = Rect(focus);
        var dim = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(outer), new RectangleGeometry(hole, 4, 4));
        dim.Freeze();
        dc.DrawGeometry(Brush("#000000", 0.52), null, dim);
        var borderPen = new Pen(Brush("#FFFFFF", 0.85), 1.5); borderPen.Freeze();
        dc.DrawRoundedRectangle(null, borderPen, hole, 4, 4);
    }

    private static void DrawStep(DrawingContext dc, Annotation annotation, SolidColorBrush brush, Point center, double pixelsPerDip)
    {
        double scale = annotation.EffectiveStepScale;
        double radius = annotation.StepDiameter / 2 - 0.75 * scale;
        var ringPen = new Pen(Brushes.White, 1.5 * scale); ringPen.Freeze();
        dc.DrawEllipse(brush, ringPen, center, radius, radius);
        var color = brush.Color;
        double brightness = (0.2126 * color.R + 0.7152 * color.G + 0.0722 * color.B) / 255;
        var text = Text(annotation.StepNumber.ToString(CultureInfo.InvariantCulture), 18 * scale, brightness > 0.6 ? Brushes.Black : Brushes.White, pixelsPerDip);
        // Outlined glyphs stay identical in the live surface and export at fractional DPI.
        var glyph = text.BuildGeometry(new Point(center.X - text.Width / 2, center.Y - text.Height / 2));
        dc.DrawGeometry(brightness > 0.6 ? Brushes.Black : Brushes.White, null, glyph);
    }

    public static BitmapSource Flatten(CapturedDisplay display, RectD selection, IEnumerable<Annotation> annotations, bool nativeResolution, bool backdrop = false)
    {
        var composed = new AnnotationCompositor(display.Source).Committed(selection, annotations.ToArray());
        if (!nativeResolution)
        {
            int width = Math.Max(1, (int)Math.Round(selection.Width)), height = Math.Max(1, (int)Math.Round(selection.Height));
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
                dc.DrawImage(composed, new Rect(0, 0, selection.Width, selection.Height));
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual); bitmap.Freeze();
            composed = bitmap;
        }
        return backdrop ? BackdropRenderer.Apply(composed) : composed;
    }

    public static BitmapSource Flatten(EditorImageSource source, RectD selection, IEnumerable<Annotation> annotations, bool backdrop = false)
    {
        var composed = new AnnotationCompositor(source).Committed(source.AlignedSelection(selection), annotations.ToArray());
        return backdrop ? BackdropRenderer.Apply(composed) : composed;
    }
}
