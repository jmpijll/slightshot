using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Slightshot.Core;

namespace Slightshot;

internal sealed class OverlayWindow : Window
{
    private const double SelectionDragThreshold = 4;
    private readonly CapturedDisplay? display;
    private readonly EditorImageSource imageSource;
    private readonly IReadOnlyList<DetectedWindow> detectedWindows;
    private readonly Canvas toolbarChrome;
    private readonly ScrollViewer? scroll;
    private readonly Grid imageContent;
    private double zoom = 1;
    private readonly Settings settings;
    private readonly Action<OverlayWindow> takeOver;
    private readonly Action cancel;
    private readonly Action<OverlayWindow, CaptureAction, BitmapSource> complete;
    private readonly Action<CapturedDisplay, RectD> record;
    private readonly Action<OverlayWindow, BitmapSource, Rect?>? pin;
    private readonly OverlaySurface surface;
    private readonly Canvas chrome = new();
    private readonly Toolbar toolbar;
    private readonly DispatcherTimer toastTimer = new() { Interval = TimeSpan.FromSeconds(1.8) };
    private TextBox? textEntry;
    private PointD textOrigin;
    private double textMaxWidth;
    private int? editingTextIndex;
    private enum Drag { None, PendingSelection, NewSelection, MoveSelection, ResizeSelection, Drawing, MoveAnnotation }
    private Drag drag;
    private PointD anchor, grabOffset, lastPointer;
    private SelectionHandle resizeHandle;
    private RectD resizeOriginal;
    private Annotation[]? moveSnapshot;
    private Annotation? moveOriginal;
    private int moveIndex = -1;
    private readonly List<PointD> points = [];
    private bool copyOnRelease;
    private bool ocrBusy;
    private readonly AnnotationSizeScroll sizeScroll = new();
    private readonly AnnotationSizeIndicator sizeIndicator = new();
    private RectD Bounds => imageSource.Bounds;

    internal bool HasAnnotations => surface.Annotations.Count > 0 || textEntry != null;
    internal bool HasSelection => surface.Selection is { Width: > 0, Height: > 0 };

    public OverlayWindow(
        CapturedDisplay display,
        Settings settings,
        bool underPointer,
        Action<OverlayWindow> takeOver,
        Action cancel,
        Action<OverlayWindow, CaptureAction, BitmapSource> complete,
        Action<CapturedDisplay, RectD>? record = null,
        IReadOnlyList<DetectedWindow>? detectedWindows = null,
        Action<OverlayWindow, BitmapSource, Rect?>? pin = null)
        : this(display.Source, settings, underPointer, takeOver, cancel, complete, display, record, detectedWindows, pin) { }

    public OverlayWindow(
        EditorImageSource imageSource,
        Settings settings,
        Action<OverlayWindow> takeOver,
        Action cancel,
        Action<OverlayWindow, CaptureAction, BitmapSource> complete,
        Action<OverlayWindow, BitmapSource, Rect?>? pin = null)
        : this(imageSource, settings, false, takeOver, cancel, complete, null, null, null, pin) { }

    private OverlayWindow(
        EditorImageSource imageSource,
        Settings settings,
        bool underPointer,
        Action<OverlayWindow> takeOver,
        Action cancel,
        Action<OverlayWindow, CaptureAction, BitmapSource> complete,
        CapturedDisplay? display,
        Action<CapturedDisplay, RectD>? record,
        IReadOnlyList<DetectedWindow>? detectedWindows,
        Action<OverlayWindow, BitmapSource, Rect?>? pin)
    {
        this.imageSource = imageSource; this.display = display; this.settings = settings;
        this.takeOver = takeOver; this.cancel = cancel; this.complete = complete;
        this.record = record ?? ((_, _) => { });
        this.detectedWindows = detectedWindows ?? [];
        this.pin = pin;
        Background = display == null ? Brushes.DimGray : Brushes.Black; Cursor = Cursors.Cross;
        surface = new OverlaySurface(imageSource, settings, display == null) { ShowHint = underPointer };
        RenderOptions.SetBitmapScalingMode(surface, BitmapScalingMode.NearestNeighbor);
        imageContent = new Grid(); imageContent.Children.Add(surface); imageContent.Children.Add(chrome);
        if (display != null)
        {
            WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; ShowInTaskbar = false; Topmost = true;
            WindowPlacement.PlaceOnMonitor(this, display.Left, display.Top, display.PixelWidth, display.PixelHeight, display.Scale, topmost: true, activate: false);
            toolbarChrome = chrome; Content = imageContent;
        }
        else
        {
            Title = "Edit Image from Clipboard"; ResizeMode = ResizeMode.CanResize;
            Width = Math.Max(660, imageSource.Width + 36); Height = Math.Max(520, imageSource.Height + 90);
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            imageContent.Width = Math.Max(640, imageSource.Width); imageContent.Height = Math.Max(460, imageSource.Height);
            scroll = new ScrollViewer { Content = imageContent, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            toolbarChrome = new Canvas();
            var editor = new Grid(); editor.Children.Add(scroll); editor.Children.Add(toolbarChrome);
            var controls = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 4, 8, 4) };
            foreach (var (label, factor) in new[] { ("Fit", 1.0), ("100%", imageSource.Scale) })
            {
                var button = new Button { Content = label, Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(0, 0, 6, 0) };
                button.Click += (_, _) =>
                {
                    if (label == "Fit")
                    {
                        zoom = scroll.ViewportWidth > 0 && scroll.ViewportHeight > 0 && imageSource.Width > 0 && imageSource.Height > 0
                            ? Math.Min(1, Math.Min(scroll.ViewportWidth / imageSource.Width, scroll.ViewportHeight / imageSource.Height))
                            : 1;
                    }
                    else zoom = factor;
                    imageContent.LayoutTransform = new ScaleTransform(zoom, zoom);
                    Refresh(); Focus();
                };
                controls.Children.Add(button);
            }
            var root = new DockPanel(); DockPanel.SetDock(controls, Dock.Top); root.Children.Add(controls); root.Children.Add(editor); Content = root;
            scroll.ScrollChanged += (_, _) => Refresh();
            SizeChanged += (_, _) => Refresh();
            surface.Selection = Bounds;
        }

        toolbar = new Toolbar(
            toolbarChrome,
            imageSource,
            settings,
            tool =>
            {
                sizeScroll.Reset(); sizeIndicator.Hide(); CommitText();
                if (tool != Tool.Select) surface.SelectedAnnotationIndex = -1;
                surface.MagnifierPoint = null; Refresh();
            },
            OnStyleChanged,
            Undo,
            Redo,
            Perform,
            cancel,
            BeginRecording,
            PinSelection,
            RunOcr,
            _ => Refresh(),
            display != null);

        toastTimer.Tick += (_, _) => { toastTimer.Stop(); surface.StatusToast = null; surface.InvalidateVisual(); };
        Closed += (_, _) => toastTimer.Stop();

        surface.MouseLeftButtonDown += MouseDownOnSurface;
        surface.MouseMove += MouseMoved;
        surface.MouseLeftButtonUp += MouseUpOnSurface;
        surface.MouseRightButtonDown += (_, _) => cancel();
        surface.PreviewMouseWheel += SizeScrolled;
        surface.MouseLeave += (_, _) => { sizeIndicator.Hide(); surface.MagnifierPoint = null; surface.HoveredWindow = null; surface.InvalidateVisual(); };
        PreviewKeyDown += KeyPressed;
        Loaded += (_, _) => Refresh();
    }

    private void OnStyleChanged()
    {
        if (textEntry != null)
        {
            var brush = AnnotationRenderer.Brush(settings.AnnotationColor);
            textEntry.Foreground = brush;
            textEntry.CaretBrush = brush;
        }
        Refresh();
    }

    public void Relinquish() { surface.ShowHint = false; surface.MagnifierPoint = null; surface.HoveredWindow = null; surface.InvalidateVisual(); }
    private PointD Position(MouseEventArgs e) { var p = e.GetPosition(surface); return new PointD(p.X, p.Y).Clamp(Bounds); }
    private static bool Shift => Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
    private static bool Control => Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
    private static bool Alt => Keyboard.Modifiers.HasFlag(ModifierKeys.Alt);

    private void MouseDownOnSurface(object sender, MouseButtonEventArgs e)
    {
        sizeIndicator.Hide();
        takeOver(this); surface.ShowHint = false; CommitText();
        var p = Position(e); lastPointer = p;

        if (surface.Selection is { } selection)
        {
            if (e.ClickCount == 2 && toolbar.ActiveTool is Tool.Select or Tool.Text && selection.Contains(p))
            {
                int hitText = HitTestAnnotation(p);
                if (hitText >= 0 && surface.Annotations[hitText].Tool == Tool.Text)
                {
                    BeginEditText(hitText);
                    return;
                }
            }
            if (e.ClickCount == 2 && toolbar.ActiveTool is not (Tool.Step or Tool.Select) && selection.Contains(p))
            {
                DefaultPerform();
                return;
            }
            if (SelectionGeometry.Hit(p, selection, zoom) is { } handle)
            {
                drag = Drag.ResizeSelection; resizeHandle = handle; resizeOriginal = selection; surface.CaptureMouse(); return;
            }
            if (toolbar.ActiveTool == Tool.Select && selection.Contains(p))
            {
                int hit = HitTestAnnotation(p);
                surface.SelectedAnnotationIndex = hit;
                if (hit >= 0)
                {
                    drag = Drag.MoveAnnotation;
                    moveIndex = hit;
                    moveSnapshot = surface.Annotations.Snapshot();
                    moveOriginal = surface.Annotations[hit];
                    anchor = p;
                    surface.CaptureMouse();
                    Refresh();
                    return;
                }
                Refresh();
                return;
            }
            if (toolbar.ActiveTool is { } tool && selection.Contains(p))
            {
                surface.SelectedAnnotationIndex = -1;
                if (tool == Tool.Text) { BeginText(p); return; }
                drag = Drag.Drawing; anchor = p; points.Clear(); points.Add(p); surface.LiveAnnotation = MakeAnnotation(p); surface.CaptureMouse(); Refresh(); return;
            }
            if (selection.Contains(p))
            {
                drag = Drag.MoveSelection; grabOffset = new(p.X - selection.Left, p.Y - selection.Top); surface.CaptureMouse(); return;
            }
            // Accidental click outside an existing selection must not wipe annotations until dragged >= 4px.
            drag = Drag.PendingSelection;
            anchor = p;
            copyOnRelease = Control;
            surface.CaptureMouse();
            return;
        }

        // No selection yet: start PendingSelection so a single click snaps a hovered window, while >= 4px drags a custom area.
        drag = Drag.PendingSelection;
        anchor = p;
        copyOnRelease = Control;
        surface.CaptureMouse();
    }

    private int HitTestAnnotation(PointD point)
    {
        double dpi = VisualTreeHelper.GetDpi(surface).DpiScaleX * zoom;
        for (int i = surface.Annotations.Count - 1; i >= 0; i--)
        {
            var ann = surface.Annotations[i];
            double tw = 0, th = 0;
            if (ann.Tool == Tool.Text)
            {
                var box = surface.MeasureAnnotationBounds(ann, dpi);
                tw = box.Width; th = box.Height;
            }
            if (AnnotationGeometry.HitTest(ann, point, 8 / zoom, tw, th))
                return i;
        }
        return -1;
    }

    private void SizeScrolled(object sender, MouseWheelEventArgs e)
        => e.Handled = ChangeSizeAt(e.GetPosition(surface), e.Delta);

    internal bool ChangeSizeAt(Point point, int delta)
    {
        if (surface.Selection is not { } selection || !selection.Contains(new(point.X, point.Y)) ||
            toolbar.ActiveTool is not { } tool || !AnnotationSizeScroll.Supports(tool) || textEntry != null ||
            drag is Drag.PendingSelection or Drag.NewSelection or Drag.ResizeSelection or Drag.MoveSelection or Drag.MoveAnnotation)
        { sizeScroll.Reset(); return false; }
        if (delta == 0) return false;
        if (sizeScroll.Adjust(tool, settings.LineWidth, settings.FontSize, delta / 120.0) is not { } change) return true;
        if (change.IsText) settings.FontSize = change.Value;
        else
        {
            settings.LineWidth = change.Value; toolbar.SyncWidth();
            if (surface.LiveAnnotation is { } live) surface.LiveAnnotation = live with { Width = change.Value };
        }
        sizeIndicator.Show(change, surface.TranslatePoint(point, toolbarChrome), toolbarChrome);
        Refresh();
        return true;
    }

    private void BeginNewSelection(PointD origin, PointD current)
    {
        surface.Annotations.Clear();
        surface.SelectedAnnotationIndex = -1;
        surface.LiveAnnotation = null;
        surface.HoveredWindow = null;
        drag = Drag.NewSelection;
        anchor = origin;
        surface.Selection = Shift ? SelectionGeometry.Square(origin, current, Bounds) : RectD.Between(origin, current);
    }

    private void SelectDisplay()
    {
        surface.ShowHint = false; surface.HoveredWindow = null; surface.Selection = Bounds; surface.MagnifierPoint = null; surface.Annotations.DiscardRedo(); Refresh();
    }

    private void MouseMoved(object sender, MouseEventArgs e)
    {
        var p = Position(e); lastPointer = p;
        sizeIndicator.Move(surface.TranslatePoint(e.GetPosition(surface), toolbarChrome), toolbarChrome);
        switch (drag)
        {
            case Drag.PendingSelection:
                if (double.Hypot(p.X - anchor.X, p.Y - anchor.Y) >= SelectionDragThreshold)
                    BeginNewSelection(anchor, p);
                break;
            case Drag.NewSelection:
                surface.Selection = Shift ? SelectionGeometry.Square(anchor, p, Bounds) : RectD.Between(anchor, p);
                break;
            case Drag.MoveSelection:
                if (surface.Selection is { } moving) surface.Selection = moving.MoveTo(new(p.X - grabOffset.X, p.Y - grabOffset.Y), Bounds);
                break;
            case Drag.ResizeSelection:
                surface.Selection = resizeHandle.Resize(resizeOriginal, p).Clamp(Bounds);
                break;
            case Drag.Drawing:
                if (surface.LiveAnnotation is { Tool: Tool.Step }) break;
                if (surface.Selection is { } drawing) { p = p.Clamp(drawing); points.Add(p); surface.LiveAnnotation = MakeAnnotation(p); }
                break;
            case Drag.MoveAnnotation:
                if (moveOriginal != null && moveIndex >= 0 && moveIndex < surface.Annotations.Count)
                {
                    var moved = AnnotationGeometry.MoveBy(moveOriginal, p.X - anchor.X, p.Y - anchor.Y);
                    surface.Annotations.PreviewReplaceAt(moveIndex, moved);
                }
                break;
            case Drag.None:
                if (surface.Selection == null && detectedWindows.Count > 0)
                    surface.HoveredWindow = WindowEnumerator.HitTest(detectedWindows, p);
                else
                    surface.HoveredWindow = null;
                break;
        }
        surface.MagnifierPoint = surface.Selection == null || drag is Drag.NewSelection or Drag.ResizeSelection ? p : null;
        if (surface.Selection is { } selection)
        {
            Cursor = SelectionGeometry.Hit(p, selection, zoom) switch
            {
                SelectionHandle.Left or SelectionHandle.Right => Cursors.SizeWE,
                SelectionHandle.Top or SelectionHandle.Bottom => Cursors.SizeNS,
                SelectionHandle.TopLeft or SelectionHandle.BottomRight => Cursors.SizeNWSE,
                SelectionHandle.TopRight or SelectionHandle.BottomLeft => Cursors.SizeNESW,
                _ => toolbar.ActiveTool == Tool.Select ? Cursors.Arrow
                    : toolbar.ActiveTool == Tool.Text ? Cursors.IBeam
                    : toolbar.ActiveTool == null && selection.Contains(p) ? Cursors.Hand
                    : Cursors.Cross
            };
        }
        else Cursor = Cursors.Cross;
        Refresh();
    }

    private void MouseUpOnSurface(object sender, MouseButtonEventArgs e)
    {
        surface.ReleaseMouseCapture();
        if (drag == Drag.PendingSelection)
        {
            if (surface.Selection == null && surface.HoveredWindow is { } hovered)
            {
                surface.Selection = hovered.Bounds;
                surface.HoveredWindow = null;
                surface.ShowHint = false;
                if (copyOnRelease) { drag = Drag.None; copyOnRelease = false; Perform(CaptureAction.Copy); return; }
            }
            else if (surface.Selection != null)
            {
                surface.SelectedAnnotationIndex = -1;
            }
        }
        else if (drag == Drag.MoveAnnotation)
        {
            if (moveSnapshot != null) surface.Annotations.CommitSnapshot(moveSnapshot);
            moveSnapshot = null; moveOriginal = null; moveIndex = -1;
        }
        else if (drag == Drag.Drawing && surface.LiveAnnotation is { } live)
        {
            if (!live.IsRasterEffect || surface.Selection is { } selection && RasterEffects.Region(live, selection) != null)
                surface.Annotations.Add(live);
            surface.LiveAnnotation = null;
        }
        else if (drag == Drag.NewSelection)
        {
            if (surface.Selection is { } r && (r.Width < (display == null ? 1 / imageSource.Scale : 4) || r.Height < (display == null ? 1 / imageSource.Scale : 4)))
            {
                surface.Selection = null; surface.ShowHint = true;
            }
            else if (copyOnRelease) { drag = Drag.None; copyOnRelease = false; Perform(CaptureAction.Copy); return; }
        }
        drag = Drag.None; copyOnRelease = false;
        if (surface.Selection != null) { surface.MagnifierPoint = null; toolbar.RestoreTool(); }
        Refresh();
    }

    private Annotation? MakeAnnotation(PointD end)
    {
        if (toolbar.ActiveTool is not { } tool || tool == Tool.Select) return null;
        if (tool == Tool.Step) return new(tool, [anchor], settings.AnnotationColor, settings.LineWidth, StepNumber: Annotation.NextStepNumber(surface.Annotations));
        if (Shift && tool is Tool.Line or Tool.Arrow or Tool.Rectangle)
            end = SelectionGeometry.AxisLocked(anchor, end);
        else if (Shift && tool is Tool.Ellipse or Tool.Spotlight && surface.Selection is { } sel)
        {
            var sq = SelectionGeometry.Square(anchor, end, sel);
            return new(tool, [new(sq.Left, sq.Top), new(sq.Right, sq.Bottom)], settings.AnnotationColor, settings.LineWidth, settings.FontSize);
        }
        return new(tool, tool is Tool.Pen or Tool.Marker ? points.ToArray() : [anchor, end], settings.AnnotationColor, settings.LineWidth, settings.FontSize);
    }

    private void BeginText(PointD point)
    {
        editingTextIndex = null;
        textOrigin = new(point.X + 4, point.Y + 3);
        double available = Math.Max(80, surface.Selection!.Value.Right - textOrigin.X - 4);
        textMaxWidth = available;
        CreateTextBox(point, "", settings.AnnotationColor, settings.FontSize, available + 8);
    }

    private void BeginEditText(int index)
    {
        var existing = surface.Annotations[index];
        editingTextIndex = index;
        surface.SelectedAnnotationIndex = -1;
        textOrigin = existing.Points[0];
        double available = existing.MaxWidth > 0 ? existing.MaxWidth : Math.Max(80, surface.Selection!.Value.Right - textOrigin.X - 4);
        textMaxWidth = available;
        var origin = new PointD(Math.Max(0, textOrigin.X - 4), Math.Max(0, textOrigin.Y - 3));
        CreateTextBox(origin, existing.Text, existing.Color, existing.FontSize, available + 8);
    }

    private void CreateTextBox(PointD boxPosition, string initialText, string colorHex, double fontSize, double maxWidth)
    {
        var brush = AnnotationRenderer.Brush(colorHex);
        textEntry = new AnnotationTextBox
        {
            Text = initialText,
            MinWidth = 64,
            MaxWidth = maxWidth,
            MinHeight = fontSize * 1.6,
            FontFamily = new FontFamily("Segoe UI"),
            FontWeight = FontWeights.SemiBold,
            FontSize = fontSize,
            Foreground = brush,
            CaretBrush = brush,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(4, 3, 4, 3),
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap
        };
        Canvas.SetLeft(textEntry, boxPosition.X); Canvas.SetTop(textEntry, boxPosition.Y);
        chrome.Children.Add(textEntry);
        textEntry.Focus();
        textEntry.CaretIndex = initialText.Length;
        Refresh();
    }

    private void CommitText()
    {
        if (textEntry == null) return;
        string text = textEntry.Text;
        double fontSize = textEntry.FontSize;
        chrome.Children.Remove(textEntry);
        textEntry = null;
        int? editIdx = editingTextIndex;
        editingTextIndex = null;
        Focus();
        if (editIdx is { } idx && idx >= 0 && idx < surface.Annotations.Count)
        {
            if (string.IsNullOrWhiteSpace(text))
                surface.Annotations.RemoveAt(idx);
            else
                surface.Annotations.ReplaceAt(idx, surface.Annotations[idx] with { Text = text, Color = settings.AnnotationColor, FontSize = fontSize, MaxWidth = textMaxWidth });
        }
        else if (!string.IsNullOrWhiteSpace(text))
        {
            surface.Annotations.Add(new(Tool.Text, [textOrigin], settings.AnnotationColor, settings.LineWidth, fontSize, text, MaxWidth: textMaxWidth));
        }
        Refresh();
    }

    private void Undo()
    {
        if (textEntry != null) { chrome.Children.Remove(textEntry); textEntry = null; editingTextIndex = null; Focus(); Refresh(); return; }
        surface.SelectedAnnotationIndex = -1;
        surface.Annotations.Undo();
        Refresh();
    }

    private void Redo()
    {
        if (textEntry != null || surface.LiveAnnotation != null) return;
        surface.SelectedAnnotationIndex = -1;
        surface.Annotations.Redo();
        Refresh();
    }

    private bool HandleHistoryShortcut(Key key, ModifierKeys modifiers)
    {
        if (!modifiers.HasFlag(ModifierKeys.Control) || key is not (Key.Z or Key.Y)) return false;
        bool redo = key == Key.Y || modifiers.HasFlag(ModifierKeys.Shift);
        if (textEntry != null)
        {
            if (!redo) return false;
            textEntry.Redo();
        }
        else if (redo) Redo();
        else Undo();
        return true;
    }

    private void KeyPressed(object sender, KeyEventArgs e)
    {
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Escape) { if (textEntry != null) Undo(); else cancel(); e.Handled = true; return; }
        if (textEntry != null && key == Key.Enter && Control) { CommitText(); e.Handled = true; return; }
        if (HandleHistoryShortcut(key, Keyboard.Modifiers)) { e.Handled = true; return; }
        if (Control)
        {
            switch (key)
            {
                case Key.A when textEntry == null: SelectDisplay(); break;
                case Key.C when textEntry == null: Perform(CaptureAction.Copy); break;
                case Key.S: Perform(Shift ? CaptureAction.SaveAs : CaptureAction.Save); break;
                case Key.P when Shift: PinSelection(); break;
                case Key.P: Perform(CaptureAction.Print); break;
                case Key.T when Shift: RunOcr(); break;
                case Key.X when textEntry == null: cancel(); break;
                default: return;
            }
            e.Handled = true; return;
        }
        if (textEntry != null) return;

        // Space snaps the currently hovered window when no selection exists yet.
        if (key == Key.Space && surface.Selection == null && surface.HoveredWindow is { } hovered)
        {
            surface.Selection = hovered.Bounds;
            surface.HoveredWindow = null;
            surface.ShowHint = false;
            surface.MagnifierPoint = null;
            toolbar.RestoreTool();
            Refresh();
            e.Handled = true;
            return;
        }

        // Delete / Backspace removes the selected annotation.
        if ((key == Key.Delete || key == Key.Back) && surface.SelectedAnnotationIndex >= 0 && surface.SelectedAnnotationIndex < surface.Annotations.Count)
        {
            surface.Annotations.RemoveAt(surface.SelectedAnnotationIndex);
            surface.SelectedAnnotationIndex = -1;
            Refresh();
            e.Handled = true;
            return;
        }

        if (key == Key.Enter) { DefaultPerform(); e.Handled = true; return; }

        // Pixel Color Picker: pressing C copies #RRGGBB under the pointer.
        if (key == Key.C && !Alt)
        {
            CopyHoveredHexColor();
            e.Handled = true;
            return;
        }

        // Single-key tool shortcuts (V, P, L, A, R, O, H, M, T, B, X, N and 1–9).
        if (!Alt && surface.Selection != null && TryKeyToChar(key, out char keyChar) && ToolShortcuts.FromKeyChar(keyChar) is { } shortcutTool)
        {
            toolbar.Select(toolbar.ActiveTool == shortcutTool ? null : shortcutTool);
            e.Handled = true;
            return;
        }

        int delta = Shift ? 10 : 1;
        PointD offset = key switch { Key.Left => new(-delta, 0), Key.Right => new(delta, 0), Key.Up => new(0, -delta), Key.Down => new(0, delta), _ => default };
        if (offset != default && surface.Selection is { } r) { surface.Selection = r.MoveTo(new(r.X + offset.X, r.Y + offset.Y), Bounds); Refresh(); e.Handled = true; }
    }

    private static bool TryKeyToChar(Key key, out char ch)
    {
        if (key is >= Key.A and <= Key.Z) { ch = (char)('A' + (key - Key.A)); return true; }
        if (key is >= Key.D0 and <= Key.D9) { ch = (char)('0' + (key - Key.D0)); return true; }
        ch = '\0';
        return false;
    }

    private void CopyHoveredHexColor()
    {
        try
        {
            string hex = surface.SampleHexColor(lastPointer);
            ClipboardHelper.SetTextWithRetry(hex);
            ShowToast($"Copied {hex}");
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException or InvalidOperationException)
        {
            ShowToast("Could not copy color");
        }
    }

    private void ShowToast(string message)
    {
        toastTimer.Stop();
        surface.StatusToast = message;
        surface.InvalidateVisual();
        toastTimer.Start();
    }

    private void DefaultPerform() { if (settings.DefaultAction != DefaultAction.StayOpen) Perform(settings.DefaultAction == DefaultAction.Save ? CaptureAction.Save : CaptureAction.Copy); }

    private void BeginRecording()
    {
        if (display != null && surface.Selection is { Width: >= 8, Height: >= 8 } selection) record(display, selection);
    }

    private BitmapSource? RenderSelection(bool applyBackdrop)
    {
        CommitText();
        if (surface.Selection is not { Width: > 0, Height: > 0 } selection) return null;
        surface.MagnifierPoint = null;
        surface.SelectedAnnotationIndex = -1;
        return display == null
            ? AnnotationRenderer.Flatten(imageSource, selection, surface.Annotations, applyBackdrop)
            : AnnotationRenderer.Flatten(display, selection, surface.Annotations, settings.NativeResolution, applyBackdrop);
    }

    private void PinSelection()
    {
        if (pin == null) return;
        var bitmap = RenderSelection(toolbar.BackdropEnabled);
        if (bitmap == null) return;
        Rect? anchorRect = null;
        if (display != null && surface.Selection is { } sel)
            anchorRect = new Rect(display.Left / display.Scale + sel.Left, display.Top / display.Scale + sel.Top, sel.Width, sel.Height);
        pin(this, bitmap, anchorRect);
    }

    private async void RunOcr()
    {
        if (ocrBusy) return;
        var bitmap = RenderSelection(applyBackdrop: false);
        if (bitmap == null) return;
        ocrBusy = true;
        ShowToast("Recognizing text…");
        try
        {
            string text = await OcrService.RecognizeAsync(bitmap);
            if (string.IsNullOrWhiteSpace(text))
            {
                ShowToast("No text found in selection");
            }
            else
            {
                ClipboardHelper.SetTextWithRetry(text);
                ShowToast("Copied text to clipboard");
                if (settings.PlaySound) System.Media.SystemSounds.Asterisk.Play();
            }
        }
        catch (Exception ex)
        {
            ShowToast($"OCR failed: {ex.Message}");
        }
        finally { ocrBusy = false; }
    }

    internal void Perform(CaptureAction action)
    {
        var bitmap = RenderSelection(toolbar.BackdropEnabled);
        if (bitmap == null) return;
        complete(this, action, bitmap);
    }

    private void Refresh()
    {
        surface.InvalidateVisual();
        if (toolbar == null) return;
        toolbar.SetRedoAvailability(textEntry == null && surface.LiveAnnotation == null && surface.Annotations.CanRedo);
        var selection = surface.Selection;
        var bounds = Bounds;
        if (display == null)
        {
            bounds = new(0, 0, toolbarChrome.ActualWidth, toolbarChrome.ActualHeight);
            if (selection is { } r)
            {
                var origin = surface.TranslatePoint(new Point(r.X, r.Y), toolbarChrome);
                selection = new(origin.X, origin.Y, r.Width * zoom, r.Height * zoom);
            }
        }
        if (bounds.Width > 0 && bounds.Height > 0) toolbar.Layout(selection, bounds, drag != Drag.NewSelection);
    }

    internal void PrepareSmokeFixture(RectD selection, IEnumerable<Annotation> annotations)
    {
        surface.Selection = selection; surface.Annotations.AddRange(annotations); surface.ShowHint = false; surface.HoveredWindow = null; toolbar.Select(Tool.Arrow); Refresh();
    }

    private sealed class AnnotationTextBox : TextBox
    {
        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            var pen = new Pen(AnnotationRenderer.Brush("#FFFFFF", 0.7), 1) { DashStyle = new DashStyle([3.0, 3.0], 0) };
            dc.DrawRectangle(null, pen, new Rect(0.5, 0.5, Math.Max(0, ActualWidth - 1), Math.Max(0, ActualHeight - 1)));
        }
    }
}
