using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Slightshot.Core;

namespace Slightshot;

/// Borderless, always-on-top floating screenshot window ("Pin to Screen").
/// Supports dragging, scroll-wheel zoom (25%–400%), Copy (Ctrl+C), Save (Ctrl+S),
/// Close (Esc / Ctrl+W), and a right-click context menu.
internal sealed class PinnedScreenshotWindow : Window
{
    private readonly BitmapSource image;
    private readonly Func<CaptureAction, BitmapSource, bool> performOutput;
    private readonly double baseWidth;
    private readonly double baseHeight;
    private double zoom = 1.0;

    internal PinnedScreenshotWindow(BitmapSource image, Func<CaptureAction, BitmapSource, bool> performOutput, Rect? anchorScreenRect = null)
    {
        this.image = image;
        this.performOutput = performOutput;

        double dpiX = image.DpiX > 0 ? image.DpiX : 96;
        double dpiY = image.DpiY > 0 ? image.DpiY : 96;
        baseWidth = Math.Max(64, image.PixelWidth * 96.0 / dpiX);
        baseHeight = Math.Max(48, image.PixelHeight * 96.0 / dpiY);

        Title = "Pinned screenshot";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        Topmost = true;
        ShowInTaskbar = false;
        Background = Brushes.Transparent;

        var img = new Image { Source = image, Stretch = Stretch.Fill };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        var frame = new Border
        {
            BorderBrush = AnnotationRenderer.Brush("#FFFFFF", 0.75),
            BorderThickness = new Thickness(1),
            Child = img
        };
        Content = frame;

        if (anchorScreenRect is { } rect)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = rect.Left;
            Top = rect.Top;
            Width = baseWidth + 2;
            Height = baseHeight + 2;
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Width = baseWidth + 2;
            Height = baseHeight + 2;
        }

        ContextMenu = BuildMenu();
        MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); };
        PreviewMouseWheel += OnMouseWheel;
        PreviewKeyDown += OnKeyDown;
    }

    private ContextMenu BuildMenu()
    {
        var menu = new ContextMenu();
        AddItem(menu, "Copy    Ctrl+C", () => performOutput(CaptureAction.Copy, image));
        AddItem(menu, "Save    Ctrl+S", () => performOutput(CaptureAction.Save, image));
        AddItem(menu, "Save As…    Ctrl+Shift+S", () => performOutput(CaptureAction.SaveAs, image));
        menu.Items.Add(new Separator());
        AddItem(menu, "Reset Zoom (100%)", () => SetZoom(1.0));
        menu.Items.Add(new Separator());
        AddItem(menu, "Close    Esc", Close);
        return menu;
    }

    private static void AddItem(ContextMenu menu, string header, Action action)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => action();
        menu.Items.Add(item);
    }

    private void OnMouseWheel(object sender, MouseWheelEventArgs e)
    {
        double factor = e.Delta > 0 ? 1.1 : 1 / 1.1;
        SetZoom(Math.Clamp(zoom * factor, 0.25, 4.0));
        e.Handled = true;
    }

    private void SetZoom(double nextZoom)
    {
        double centerX = Left + Width / 2;
        double centerY = Top + Height / 2;
        zoom = nextZoom;
        Width = Math.Max(32, baseWidth * zoom) + 2;
        Height = Math.Max(32, baseHeight * zoom) + 2;
        Left = centerX - Width / 2;
        Top = centerY - Height / 2;
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        bool shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        if (key == Key.Escape || (ctrl && key == Key.W)) { Close(); e.Handled = true; return; }
        if (ctrl && key == Key.C) { performOutput(CaptureAction.Copy, image); e.Handled = true; return; }
        if (ctrl && key == Key.S) { performOutput(shift ? CaptureAction.SaveAs : CaptureAction.Save, image); e.Handled = true; return; }
        if (ctrl && key == Key.D0) { SetZoom(1.0); e.Handled = true; }
    }
}
