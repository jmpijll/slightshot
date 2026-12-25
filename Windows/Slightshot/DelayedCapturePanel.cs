using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace Slightshot;

internal sealed class DelayedCapturePanel : Window
{
    private readonly TextBlock label = new() { Text = "Capture in 5…", Foreground = Brushes.White,
        FontSize = 13, FontFamily = new FontFamily("Consolas"), Width = 130, VerticalAlignment = VerticalAlignment.Center };

    internal DelayedCapturePanel(Action cancel)
    {
        Title = "Delayed screenshot"; WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize;
        Background = Appearance.Brush("#17171A");
        ShowInTaskbar = false; Topmost = true; ShowActivated = false;
        var button = new Button { Content = "Cancel", Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(12, 0, 0, 0) };
        AutomationProperties.SetName(button, "Cancel delayed capture");
        button.Click += (_, _) => cancel();
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(label); row.Children.Add(button); Content = row;

        var monitor = WindowPlacement.MonitorAtPointer();
        double scale = monitor.Scale;
        int pixelWidth = (int)Math.Round(250 * scale);
        int pixelHeight = (int)Math.Round(52 * scale);
        int x = monitor.Work.Left + (monitor.Work.Right - monitor.Work.Left - pixelWidth) / 2;
        int y = monitor.Work.Bottom - (int)Math.Round((52 + 24) * scale);
        WindowPlacement.PlaceOnMonitor(this, x, y, pixelWidth, pixelHeight, scale, topmost: true, activate: false);

        SourceInitialized += (_, _) =>
        {
            IntPtr handle = new WindowInteropHelper(this).Handle;
            RecordingNative.SetWindowLong(handle, -20, RecordingNative.GetWindowLong(handle, -20) | 0x08000000); // WS_EX_NOACTIVATE
            RecordingWindowExclusion.RoundCorners(this, 10);
        };
        SizeChanged += (_, _) => RecordingWindowExclusion.RoundCorners(this, 10);
        DpiChanged += (_, _) => RecordingWindowExclusion.RoundCorners(this, 10);
    }

    internal void Update(int seconds) => label.Text = $"Capture in {seconds}…";
}
