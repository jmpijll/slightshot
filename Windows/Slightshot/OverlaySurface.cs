using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Slightshot.Core;

namespace Slightshot;

internal sealed class OverlaySurface(EditorImageSource display, Settings settings, bool showPixelDimensions = false) : FrameworkElement
{
    private readonly AnnotationCompositor compositor = new(display);
    public RectD? Selection { get; set; }
    public AnnotationHistory Annotations { get; } = new();
    public Annotation? LiveAnnotation { get; set; }
    public int SelectedAnnotationIndex { get; set; } = -1;
    public DetectedWindow? HoveredWindow { get; set; }
    public string? StatusToast { get; set; }
    public bool ShowHint { get; set; }
    public PointD? MagnifierPoint { get; set; }

    protected override void OnRender(DrawingContext dc)
    {
        double zoom = 1;
        if (showPixelDimensions && Window.GetWindow(this) is { } window)
        {
            var origin = TranslatePoint(new Point(0, 0), window);
            zoom = Math.Max(0.01, TranslatePoint(new Point(1, 0), window).X - origin.X);
        }
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX * zoom;
        bool composite = Annotations.Any(a => a.IsRasterEffect || a.Tool == Tool.Step) ||
            LiveAnnotation is { IsRasterEffect: true } or { Tool: Tool.Step };
        var sourceBounds = new Rect(0, 0, display.Width, display.Height);
        if (composite && Selection is { Width: > 0, Height: > 0 } hole)
        {
            dc.PushClip(new CombinedGeometry(GeometryCombineMode.Exclude,
                new RectangleGeometry(sourceBounds), new RectangleGeometry(AnnotationRenderer.Rect(hole))));
            dc.DrawImage(display.Image, sourceBounds); dc.Pop();
        }
        else dc.DrawImage(display.Image, sourceBounds);

        Geometry veil = new RectangleGeometry(new Rect(0, 0, ActualWidth, ActualHeight));
        if (Selection is { } selection)
            veil = new CombinedGeometry(GeometryCombineMode.Exclude, veil, new RectangleGeometry(AnnotationRenderer.Rect(selection)));
        else if (HoveredWindow is { } hovered)
            veil = new CombinedGeometry(GeometryCombineMode.Exclude, veil, new RectangleGeometry(AnnotationRenderer.Rect(hovered.Bounds)));
        dc.DrawGeometry(AnnotationRenderer.Brush("#000000", settings.DimOpacity), null, veil);

        if (Selection is { Width: > 0, Height: > 0 } r)
        {
            dc.PushClip(new RectangleGeometry(AnnotationRenderer.Rect(r)));
            if (composite)
            {
                var aligned = showPixelDimensions ? display.AlignedSelection(r) : r;
                compositor.DrawComposition(dc, aligned, Annotations, LiveAnnotation);
            }
            else
            {
                foreach (var annotation in Annotations) AnnotationRenderer.Draw(dc, annotation, scale, r);
                if (LiveAnnotation != null) AnnotationRenderer.Draw(dc, LiveAnnotation, scale, r);
            }
            if (SelectedAnnotationIndex >= 0 && SelectedAnnotationIndex < Annotations.Count)
            {
                var selectedBounds = MeasureAnnotationBounds(Annotations[SelectedAnnotationIndex], scale);
                selectedBounds.Inflate(4 / zoom, 4 / zoom);
                var dashPen = new Pen(AnnotationRenderer.Brush("#FFFFFF", 0.95), 1.5 / scale) { DashStyle = DashStyles.Dash };
                var shadowPen = new Pen(AnnotationRenderer.Brush("#000000", 0.55), 3 / scale) { DashStyle = DashStyles.Dash };
                dc.DrawRectangle(null, shadowPen, selectedBounds);
                dc.DrawRectangle(null, dashPen, selectedBounds);
            }
            dc.Pop();
            var outline = AnnotationRenderer.Rect(r); outline.Inflate(0.5 / scale, 0.5 / scale);
            dc.DrawRectangle(null, new Pen(AnnotationRenderer.Brush("#FFFFFF", 0.95), 2 / scale), outline);
            foreach (var handle in Enum.GetValues<SelectionHandle>())
            {
                var anchor = handle.Anchor(r);
                dc.DrawRectangle(Brushes.White, new Pen(AnnotationRenderer.Brush("#000000", 0.45), 1 / scale), new Rect(anchor.X - 3.5 / zoom, anchor.Y - 3.5 / zoom, 7 / zoom, 7 / zoom));
            }
            if (settings.ShowDimensions)
            {
                var text = AnnotationRenderer.Text(DimensionsLabel(r), 11 / zoom, Brushes.White, scale, true);
                double width = text.Width + 14 / zoom, height = text.Height + 6 / zoom;
                double x = OverlayStyle.Fit(r.Left, width, ActualWidth, 2), y = r.Top - height - 5;
                if (y < 2) y = r.Top + 5;
                dc.DrawRoundedRectangle(AnnotationRenderer.Brush("#000000", 0.72), null, new Rect(x, y, width, height), 4, 4);
                dc.DrawText(text, new(x + 7 / zoom, y + 3 / zoom));
            }
        }
        else if (HoveredWindow is { } hovered)
        {
            var winRect = AnnotationRenderer.Rect(hovered.Bounds);
            dc.DrawRectangle(null, new Pen(AnnotationRenderer.Brush("#0A84FF", 0.95), 2 / scale), winRect);
            string badge = string.IsNullOrEmpty(hovered.Title) ? "Click or Space to capture window" : $"{hovered.Title}  ·  Click or Space";
            var text = AnnotationRenderer.Text(badge, 12, Brushes.White, scale);
            double w = Math.Min(ActualWidth - 16, text.Width + 20), h = text.Height + 10;
            double x = OverlayStyle.Fit(winRect.Left + (winRect.Width - w) / 2, w, ActualWidth, 8);
            double y = winRect.Top > h + 10 ? winRect.Top - h - 6 : winRect.Top + 8;
            dc.DrawRoundedRectangle(AnnotationRenderer.Brush("#17171A", 0.85), new Pen(AnnotationRenderer.Brush("#FFFFFF", 0.2), 1), new Rect(x, y, w, h), 6, 6);
            dc.DrawText(text, new Point(x + 10, y + 5));
        }
        else if (ShowHint)
        {
            var text = AnnotationRenderer.Text("Drag to select  ·  Click/Space to snap window  ·  C to copy color  ·  Esc to cancel", 13, AnnotationRenderer.Brush("#FFFFFF", 0.9), scale);
            double x = (ActualWidth - text.Width) / 2 - 14, y = ActualHeight * 0.14 - text.Height / 2 - 8;
            dc.DrawRoundedRectangle(AnnotationRenderer.Brush("#000000", 0.6), null, new Rect(x, y, text.Width + 28, text.Height + 16), 9, 9);
            dc.DrawText(text, new(x + 14, y + 8));
        }

        if (!string.IsNullOrEmpty(StatusToast))
        {
            var toastText = AnnotationRenderer.Text(StatusToast, 12 / zoom, Brushes.White, scale);
            double w = toastText.Width + 24 / zoom, h = toastText.Height + 12 / zoom;
            double x = (ActualWidth - w) / 2, y = 24 / zoom;
            dc.DrawRoundedRectangle(AnnotationRenderer.Brush("#17171A", 0.9), new Pen(AnnotationRenderer.Brush("#FFFFFF", 0.25), 1 / scale), new Rect(x, y, w, h), 8 / zoom, 8 / zoom);
            dc.DrawText(toastText, new Point(x + 12 / zoom, y + 6 / zoom));
        }

        if (settings.ShowMagnifier && MagnifierPoint is { } point) DrawMagnifier(dc, point, scale);
    }

    internal Rect MeasureAnnotationBounds(Annotation annotation, double pixelsPerDip = 1)
    {
        if (annotation.Tool == Tool.Text && annotation.Points.Length > 0)
        {
            var formatted = AnnotationRenderer.Text(annotation.Text, annotation.FontSize, Brushes.White, pixelsPerDip, maxWidth: annotation.MaxWidth);
            return new Rect(annotation.Points[0].X, annotation.Points[0].Y, Math.Max(16, formatted.Width), Math.Max(16, formatted.Height));
        }
        return AnnotationRenderer.Rect(AnnotationGeometry.Bounds(annotation));
    }

    internal string SampleHexColor(PointD point)
    {
        int px = Math.Clamp((int)Math.Floor(point.X * display.Scale), 0, display.PixelWidth - 1);
        int py = Math.Clamp((int)Math.Floor(point.Y * display.Scale), 0, display.PixelHeight - 1);
        var colorSource = display.Image.Format == PixelFormats.Bgra32 || display.Image.Format == PixelFormats.Bgr32
            ? display.Image
            : new FormatConvertedBitmap(display.Image, PixelFormats.Bgra32, null, 0);
        byte[] pixel = new byte[4];
        colorSource.CopyPixels(new Int32Rect(px, py, 1, 1), pixel, 4, 0);
        return $"#{pixel[2]:X2}{pixel[1]:X2}{pixel[0]:X2}";
    }

    internal string DimensionsLabel(RectD selection)
    {
        var dimensions = showPixelDimensions
            ? selection.ToPixels(display.Scale, display.Scale, display.PixelWidth, display.PixelHeight) : selection;
        return $"{Math.Round(dimensions.Width)} × {Math.Round(dimensions.Height)}";
    }

    private void DrawMagnifier(DrawingContext dc, PointD point, double pixelsPerDip)
    {
        const double side = 136, height = 174, cell = 8;
        double x = point.X + 18, y = point.Y + 18;
        if (x + side > ActualWidth - 6) x = point.X - 18 - side;
        if (y + height > ActualHeight - 6) y = point.Y - 18 - height;
        x = OverlayStyle.Fit(x, side, ActualWidth, 6); y = OverlayStyle.Fit(y, height, ActualHeight, 6);
        dc.PushTransform(new TranslateTransform(x, y));
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, side, height), 8, 8));
        dc.DrawRectangle(Brushes.Black, null, new Rect(0, 0, side, height));
        int px = Math.Clamp((int)Math.Floor(point.X * display.Scale), 0, display.PixelWidth - 1), py = Math.Clamp((int)Math.Floor(point.Y * display.Scale), 0, display.PixelHeight - 1);
        int left = Math.Max(0, px - 8), top = Math.Max(0, py - 8), right = Math.Min(display.PixelWidth, px + 9), bottom = Math.Min(display.PixelHeight, py + 9);
        var crop = new CroppedBitmap(display.Image, new Int32Rect(left, top, right - left, bottom - top));
        var image = new DrawingImage(new ImageDrawing(crop, new Rect((left - px + 8) * cell, (top - py + 8) * cell, (right - left) * cell, (bottom - top) * cell)));
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.NearestNeighbor);
        dc.DrawImage(image, new Rect((left - px + 8) * cell, (top - py + 8) * cell, (right - left) * cell, (bottom - top) * cell));
        var gridPen = new Pen(AnnotationRenderer.Brush("#FFFFFF", 0.12), 1 / pixelsPerDip);
        for (int i = 1; i < 17; i++) { dc.DrawLine(gridPen, new(i * cell, 0), new(i * cell, side)); dc.DrawLine(gridPen, new(0, i * cell), new(side, i * cell)); }
        dc.DrawRectangle(null, new Pen(AnnotationRenderer.Brush(settings.AnnotationColor), 1.5), new Rect(63.5, 63.5, 9, 9));
        dc.DrawRectangle(AnnotationRenderer.Brush("#000000", 0.92), null, new Rect(0, 136, side, 38));
        dc.DrawText(AnnotationRenderer.Text($"{Math.Round(point.X)}, {Math.Round(point.Y)}", 11, Brushes.White, pixelsPerDip, true), new(8, 138));
        string hex = SampleHexColor(point);
        dc.DrawRoundedRectangle(AnnotationRenderer.Brush(hex), new Pen(AnnotationRenderer.Brush("#FFFFFF", 0.5), 1), new Rect(8, 158, 11, 11), 2, 2);
        dc.DrawText(AnnotationRenderer.Text(hex, 11, AnnotationRenderer.Brush("#FFFFFF", 0.85), pixelsPerDip, true), new(25, 157));
        dc.Pop(); dc.DrawRoundedRectangle(null, new Pen(AnnotationRenderer.Brush("#FFFFFF", 0.35), 1), new Rect(0, 0, side, height), 8, 8); dc.Pop();
    }
}
