using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Slightshot.Core;

namespace Slightshot;

// Viewbox scales this native-pixel canvas uniformly. Mouse coordinates arrive
// back in source pixels, so resizing the window never changes mark placement.
internal sealed class VideoAnnotationSurface : FrameworkElement
{
    private readonly VideoAnnotationHistory history;
    private readonly Settings settings;
    private BitmapSource? frame;
    private EditorImageSource? frameSource;
    private AnnotationCompositor? compositor;
    private Annotation? live;
    private PointD anchor;
    private double gestureScale = 1;
    private readonly AnnotationSizeScroll sizeScroll = new();
    internal Action<AnnotationSizeChange, Point>? SizeChangedByWheel { get; set; }
    private readonly List<PointD> points = [];
    internal TimeSpan Position { get; set; }
    internal Tool? ActiveTool { get; set; }
    internal Action<Annotation>? AnnotationCreated { get; set; }
    internal Action<Guid?>? SelectionRequested { get; set; }
    internal Action<PointD>? TextRequested { get; set; }
    internal Action? PauseRequested { get; set; }
    internal double ViewScale { get; set; } = 1;
    internal BitmapSource? CurrentFrame => frame;

    internal VideoAnnotationSurface(VideoAnnotationHistory history, Settings settings, int width, int height)
    {
        this.history = history; this.settings = settings;
        Width = width; Height = height; Focusable = true; Cursor = Cursors.Arrow;
    }

    internal void SetFrame(BitmapSource image)
    {
        frame = image;
        frameSource = new EditorImageSource(image, Width > 0 ? image.PixelWidth / Width : 1);
        compositor = new AnnotationCompositor(frameSource);
        InvalidateVisual();
    }

    internal void Refresh() => InvalidateVisual();

    protected override void OnRender(DrawingContext dc)
    {
        if (frame == null || frameSource == null || compositor == null)
        {
            dc.DrawRectangle(Brushes.Black, null, new Rect(0, 0, Width, Height));
            return;
        }
        var committed = history.VisibleAt(Position);
        if (committed.Length == 0 && live == null)
        {
            dc.DrawImage(frame, new Rect(0, 0, Width, Height));
        }
        else
        {
            // Reuse the frame's AnnotationCompositor so dragging a blur/pixelate/shape
            // does not reallocate or recomposite earlier committed annotations every tick.
            compositor.DrawComposition(dc, frameSource.Bounds, committed, live);
        }
        if (history.Selected is { } selected && selected.IsVisible(Position))
        {
            var bounds = Bounds(selected.Annotation); double scale = Math.Max(0.05, ViewScale);
            bounds.Inflate(4 / scale, 4 / scale);
            dc.DrawRectangle(null, new Pen(Brushes.White, 1 / scale) { DashStyle = DashStyles.Dash }, bounds);
        }
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e); PauseRequested?.Invoke(); Focus();
        var mouse = e.GetPosition(this); var point = new PointD(mouse.X, mouse.Y).Clamp(new(0, 0, Width, Height));
        if (ActiveTool is null or Tool.Select)
        {
            var selected = history.Items.LastOrDefault(item => item.IsVisible(Position) && HitTest(item.Annotation, point, mouse));
            SelectionRequested?.Invoke(selected?.Id); e.Handled = true; return;
        }
        if (ActiveTool == Tool.Text) { TextRequested?.Invoke(point); e.Handled = true; return; }
        gestureScale = Math.Max(0.05, ViewScale);
        anchor = point; points.Clear(); points.Add(point); live = Make(point); CaptureMouse(); Refresh(); e.Handled = true;
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        e.Handled = ChangeSizeAt(e.GetPosition(this), e.Delta);
    }

    internal bool ChangeSizeAt(Point point, int delta)
    {
        if (frame == null || ActiveTool is not { } tool || !AnnotationSizeScroll.Supports(tool) ||
            point.X < 0 || point.Y < 0 || point.X > Width || point.Y > Height)
        { sizeScroll.Reset(); return false; }
        if (delta == 0) return false;
        if (sizeScroll.Adjust(tool, settings.LineWidth, settings.FontSize, delta / 120.0) is not { } change) return true;
        if (change.IsText) settings.FontSize = change.Value;
        else
        {
            settings.LineWidth = change.Value;
            if (live != null) { live = live with { Width = change.Value / gestureScale }; Refresh(); }
        }
        SizeChangedByWheel?.Invoke(change, point);
        return true;
    }

    internal void ResetSizeScroll() => sizeScroll.Reset();

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (live == null || !IsMouseCaptured || live.Tool == Tool.Step) return;
        var mouse = e.GetPosition(this); var point = new PointD(mouse.X, mouse.Y).Clamp(new(0, 0, Width, Height));
        points.Add(point); live = Make(point); Refresh();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (live == null) return;
        var annotation = live; live = null; ReleaseMouseCapture();
        if (!annotation.IsRasterEffect || RasterEffects.Region(annotation, new(0, 0, Width, Height)) != null)
            AnnotationCreated?.Invoke(annotation);
        Refresh(); e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (live != null) { live = null; Refresh(); }
    }

    internal void CancelGesture() { live = null; if (IsMouseCaptured) ReleaseMouseCapture(); Refresh(); }

    private Annotation Make(PointD end)
    {
        var tool = ActiveTool!.Value;
        var frameBounds = new RectD(0, 0, Width, Height);
        if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0)
        {
            if (tool is Tool.Line or Tool.Arrow or Tool.Rectangle)
                end = SelectionGeometry.AxisLocked(anchor, end).Clamp(frameBounds);
            else if (tool is Tool.Ellipse or Tool.Spotlight)
            {
                var sq = SelectionGeometry.Square(anchor, end, frameBounds);
                return new(tool, [new(sq.Left, sq.Top), new(sq.Right, sq.Bottom)],
                    settings.AnnotationColor, settings.LineWidth / gestureScale, settings.FontSize / gestureScale,
                    StepNumber: Annotation.NextStepNumber(history.Items.Select(item => item.Annotation)), RasterScale: 1 / gestureScale, StepScale: 1 / gestureScale);
            }
        }
        double scale = gestureScale;
        return new(tool, tool is Tool.Pen or Tool.Marker ? points.ToArray() : tool == Tool.Step ? [anchor] : [anchor, end],
            settings.AnnotationColor, settings.LineWidth / scale, settings.FontSize / scale,
            StepNumber: Annotation.NextStepNumber(history.Items.Select(item => item.Annotation)), RasterScale: 1 / scale, StepScale: 1 / scale);
    }

    private bool HitTest(Annotation annotation, PointD point, Point mouse)
    {
        if (annotation.Tool == Tool.Text) return Bounds(annotation).Contains(mouse);
        return AnnotationGeometry.HitTest(annotation, point, 8 / Math.Max(0.05, ViewScale)) || Bounds(annotation).Contains(mouse);
    }

    private static Rect Bounds(Annotation annotation)
    {
        if (annotation.Points.Length == 0) return Rect.Empty;
        var points = annotation.Points;
        if (annotation.Tool == Tool.Text)
        {
            var text = AnnotationRenderer.Text(annotation.Text, annotation.FontSize, Brushes.White, maxWidth: annotation.MaxWidth);
            return new(points[0].X, points[0].Y, Math.Max(1, text.Width), Math.Max(1, text.Height));
        }
        if (annotation.Tool == Tool.Step)
        {
            double radius = annotation.StepDiameter / 2;
            return new(points[0].X - radius, points[0].Y - radius, radius * 2, radius * 2);
        }
        double left = points.Min(p => p.X), top = points.Min(p => p.Y), right = points.Max(p => p.X), bottom = points.Max(p => p.Y);
        var bounds = new Rect(left, top, Math.Max(1, right - left), Math.Max(1, bottom - top));
        if (!annotation.IsRasterEffect && annotation.Tool != Tool.Spotlight) bounds.Inflate(Math.Max(8, annotation.EffectiveWidth), Math.Max(8, annotation.EffectiveWidth));
        return bounds;
    }
}
