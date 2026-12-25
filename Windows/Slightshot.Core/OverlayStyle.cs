namespace Slightshot.Core;

// Keep these tokens aligned with ToolbarPanel, ToolbarController and PalettePanel on macOS.
public static class OverlayStyle
{
    public const double ButtonSize = 30;
    public const double ButtonRadius = 6;
    public const double PanelRadius = 9;
    public const double PanelPadding = 4;
    public const double ButtonSpacing = 2;
    public const double SelectionGap = 8;
    public const double DisplayMargin = 4;
    public const double ToolsWidth = 38;
    public const double ToolsHeight = 489; // 15 buttons (12 tools + color + undo + redo) + one 1-point separator + 15 2-point gaps + padding.
    public const double ActionsWidth = 265; // 8 buttons (Pin, OCR, Backdrop, Print, Copy, Save, Record, Close) + separator + gaps + padding.
    public const double ActionsHeight = 38;
    public static readonly string[] Swatches = ["#FF3B30", "#FF9500", "#FFCC00", "#34C759", "#00C7BE", "#0A84FF", "#5E5CE6", "#FF2D55", "#FFFFFF", "#8E8E93", "#000000", "#A2845E"];

    public static (RectD Tools, RectD Actions) Layout(RectD selection, RectD bounds)
    {
        double toolX = selection.Right + SelectionGap;
        if (toolX + ToolsWidth > bounds.Right - DisplayMargin) toolX = selection.Left - SelectionGap - ToolsWidth;
        if (toolX < DisplayMargin) toolX = Math.Max(DisplayMargin, selection.Right - ToolsWidth - SelectionGap);
        toolX = Fit(toolX, ToolsWidth, bounds.Width);
        double toolY = Fit(selection.Top, ToolsHeight, bounds.Height);
        double actionY = selection.Bottom + SelectionGap;
        if (actionY + ActionsHeight > bounds.Bottom - DisplayMargin) actionY = selection.Top - SelectionGap - ActionsHeight;
        if (actionY < DisplayMargin) actionY = Math.Max(DisplayMargin, selection.Bottom - ActionsHeight - SelectionGap);
        actionY = Fit(actionY, ActionsHeight, bounds.Height);
        return (new(toolX, toolY, ToolsWidth, ToolsHeight), new(Fit(selection.Right - ActionsWidth, ActionsWidth, bounds.Width), actionY, ActionsWidth, ActionsHeight));
    }

    public static double Fit(double value, double size, double available, double margin = DisplayMargin) => Math.Max(margin, Math.Min(value, available - size - margin));
}

public enum Tool { Select, Pen, Line, Arrow, Rectangle, Ellipse, Spotlight, Marker, Text, Blur, Pixelate, Step }
public enum CaptureAction { Copy, Save, SaveAs, Print }
public enum DefaultAction { Copy, Save, StayOpen }
public enum ImageFormat { Png, Jpeg, Tiff }

public sealed record Annotation(
    Tool Tool,
    PointD[] Points,
    string Color,
    double Width,
    double FontSize = 18,
    string Text = "",
    int StepNumber = 1,
    double RasterScale = 1,
    double StepScale = 1,
    double MaxWidth = 0)
{
    public double EffectiveWidth => Tool == Tool.Marker ? Width * 6 : Width;
    public double Alpha => Tool == Tool.Marker ? 0.35 : 1;
    public bool IsRasterEffect => Tool is Tool.Blur or Tool.Pixelate;
    public double EffectiveRasterScale => double.IsFinite(RasterScale) && RasterScale > 0 ? RasterScale : 1;
    public double EffectiveStepScale => double.IsFinite(StepScale) && StepScale > 0 ? StepScale : 1;
    public double StepDiameter => Math.Max(32, 16 + StepNumber.ToString(System.Globalization.CultureInfo.InvariantCulture).Length * 12) * EffectiveStepScale;
    public static int NextStepNumber(IEnumerable<Annotation> annotations)
        => annotations.Where(annotation => annotation.Tool == Tool.Step).Select(annotation => annotation.StepNumber).DefaultIfEmpty(0).Max() + 1;
}

public static class ToolShortcuts
{
    private static readonly Tool[] Ordered = Enum.GetValues<Tool>();

    public static Tool? FromKeyChar(char key)
    {
        char upper = char.ToUpperInvariant(key);
        if (upper is >= '0' and <= '9')
        {
            int index = upper - '0';
            return index < Ordered.Length ? Ordered[index] : null;
        }
        return upper switch
        {
            'V' => Tool.Select,
            'P' => Tool.Pen,
            'L' => Tool.Line,
            'A' => Tool.Arrow,
            'R' => Tool.Rectangle,
            'O' => Tool.Ellipse,
            'H' => Tool.Spotlight,
            'M' => Tool.Marker,
            'T' => Tool.Text,
            'B' => Tool.Blur,
            'X' => Tool.Pixelate,
            'N' => Tool.Step,
            _ => null
        };
    }

    public static string ShortcutHint(Tool tool) => tool switch
    {
        Tool.Select => "Select  V",
        Tool.Pen => "Pen  P",
        Tool.Line => "Line  L",
        Tool.Arrow => "Arrow  A",
        Tool.Rectangle => "Rectangle  R",
        Tool.Ellipse => "Ellipse  O",
        Tool.Spotlight => "Spotlight  H",
        Tool.Marker => "Marker  M",
        Tool.Text => "Text  T",
        Tool.Blur => "Blur  B",
        Tool.Pixelate => "Pixelate  X",
        Tool.Step => "Numbered steps  N",
        _ => tool.ToString()
    };
}

public static class AnnotationGeometry
{
    public static RectD Bounds(Annotation annotation, double measuredTextWidth = 0, double measuredTextHeight = 0)
    {
        if (annotation.Points.Length == 0) return new(0, 0, 0, 0);
        if (annotation.Tool == Tool.Step)
        {
            double r = annotation.StepDiameter / 2;
            var center = annotation.Points[0];
            return new(center.X - r, center.Y - r, r * 2, r * 2);
        }
        if (annotation.Tool == Tool.Text)
        {
            var origin = annotation.Points[0];
            double w = measuredTextWidth > 0 ? measuredTextWidth : Math.Max(40, annotation.Text.Length * annotation.FontSize * 0.55);
            double h = measuredTextHeight > 0 ? measuredTextHeight : Math.Max(annotation.FontSize * 1.35, (annotation.Text.Split('\n').Length) * annotation.FontSize * 1.35);
            if (annotation.MaxWidth > 0 && w > annotation.MaxWidth) w = annotation.MaxWidth;
            return new(origin.X, origin.Y, w, h);
        }
        double minX = annotation.Points[0].X, maxX = minX, minY = annotation.Points[0].Y, maxY = minY;
        for (int i = 1; i < annotation.Points.Length; i++)
        {
            var pt = annotation.Points[i];
            if (pt.X < minX) minX = pt.X;
            if (pt.X > maxX) maxX = pt.X;
            if (pt.Y < minY) minY = pt.Y;
            if (pt.Y > maxY) maxY = pt.Y;
        }
        double pad = annotation.IsRasterEffect || annotation.Tool == Tool.Spotlight ? 0 : Math.Max(4, annotation.EffectiveWidth / 2);
        return new(minX - pad, minY - pad, Math.Max(1, maxX - minX) + pad * 2, Math.Max(1, maxY - minY) + pad * 2);
    }

    public static bool HitTest(Annotation annotation, PointD point, double tolerance = 8, double measuredTextWidth = 0, double measuredTextHeight = 0)
    {
        if (annotation.Points.Length == 0) return false;
        double threshold = Math.Max(tolerance, annotation.EffectiveWidth / 2 + 4);
        switch (annotation.Tool)
        {
            case Tool.Step:
            {
                double dx = point.X - annotation.Points[0].X, dy = point.Y - annotation.Points[0].Y;
                double r = annotation.StepDiameter / 2 + 3;
                return dx * dx + dy * dy <= r * r;
            }
            case Tool.Text:
            {
                var box = Bounds(annotation, measuredTextWidth, measuredTextHeight);
                return point.X >= box.Left - 4 && point.X <= box.Right + 4 && point.Y >= box.Top - 4 && point.Y <= box.Bottom + 4;
            }
            case Tool.Blur:
            case Tool.Pixelate:
            case Tool.Spotlight:
                return RectD.Between(annotation.Points[0], annotation.Points[^1]).Contains(point);
            case Tool.Rectangle:
            {
                var rect = RectD.Between(annotation.Points[0], annotation.Points[^1]);
                if (point.X < rect.Left - threshold || point.X > rect.Right + threshold || point.Y < rect.Top - threshold || point.Y > rect.Bottom + threshold)
                    return false;
                bool insideHole = rect.Width > threshold * 2 && rect.Height > threshold * 2 &&
                    point.X > rect.Left + threshold && point.X < rect.Right - threshold &&
                    point.Y > rect.Top + threshold && point.Y < rect.Bottom - threshold;
                return !insideHole;
            }
            case Tool.Ellipse:
            {
                var rect = RectD.Between(annotation.Points[0], annotation.Points[^1]);
                double rx = rect.Width / 2, ry = rect.Height / 2;
                if (rx < 1 || ry < 1) return false;
                double dx = point.X - rect.MidX, dy = point.Y - rect.MidY;
                double outerRx = rx + threshold, outerRy = ry + threshold;
                double outer = (dx * dx) / (outerRx * outerRx) + (dy * dy) / (outerRy * outerRy);
                if (outer > 1) return false;
                double innerRx = rx - threshold, innerRy = ry - threshold;
                if (innerRx <= 0 || innerRy <= 0) return true;
                double inner = (dx * dx) / (innerRx * innerRx) + (dy * dy) / (innerRy * innerRy);
                return inner >= 1;
            }
            case Tool.Line:
            case Tool.Arrow:
                return DistanceToSegment(point, annotation.Points[0], annotation.Points[^1]) <= threshold;
            case Tool.Pen:
            case Tool.Marker:
                if (annotation.Points.Length == 1)
                {
                    double dx = point.X - annotation.Points[0].X, dy = point.Y - annotation.Points[0].Y;
                    return dx * dx + dy * dy <= threshold * threshold;
                }
                for (int i = 0; i < annotation.Points.Length - 1; i++)
                    if (DistanceToSegment(point, annotation.Points[i], annotation.Points[i + 1]) <= threshold)
                        return true;
                return false;
            default:
                return false;
        }
    }

    public static Annotation MoveBy(Annotation annotation, double dx, double dy)
    {
        if (dx == 0 && dy == 0) return annotation;
        var moved = new PointD[annotation.Points.Length];
        for (int i = 0; i < moved.Length; i++)
            moved[i] = new(annotation.Points[i].X + dx, annotation.Points[i].Y + dy);
        return annotation with { Points = moved };
    }

    public static double DistanceToSegment(PointD p, PointD a, PointD b)
    {
        double vx = b.X - a.X, vy = b.Y - a.Y;
        double lenSq = vx * vx + vy * vy;
        if (lenSq <= 1e-9) return double.Hypot(p.X - a.X, p.Y - a.Y);
        double t = Math.Clamp(((p.X - a.X) * vx + (p.Y - a.Y) * vy) / lenSq, 0, 1);
        return double.Hypot(p.X - (a.X + t * vx), p.Y - (a.Y + t * vy));
    }
}
