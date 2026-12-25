using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Slightshot;

/// Places WPF windows on mixed-DPI monitors using physical coordinates without
/// premature SWP_SHOWWINDOW before WPF layout finishes.
internal static class WindowPlacement
{
    internal readonly record struct MonitorBounds(NativeMethods.NativeRect Monitor, NativeMethods.NativeRect Work, double Scale);

    internal static MonitorBounds MonitorAtPointer()
    {
        NativeMethods.GetCursorPos(out var pointer);
        return MonitorAtPoint(pointer);
    }

    internal static MonitorBounds MonitorAtPoint(NativeMethods.NativePoint point)
    {
        IntPtr handle = NativeMethods.MonitorFromPoint(point, NativeMethods.MonitorDefaultToNearest);
        var info = new NativeMethods.MonitorInfo { Size = (uint)Marshal.SizeOf<NativeMethods.MonitorInfo>() };
        if (handle != IntPtr.Zero && NativeMethods.GetMonitorInfo(handle, ref info))
        {
            double scale = 1;
            if (NativeMethods.GetDpiForMonitor(handle, 0, out uint dpi, out _) == 0 && dpi > 0)
                scale = dpi / 96.0;
            return new(info.Monitor, info.Work, scale);
        }
        return new(
            new NativeMethods.NativeRect { Left = 0, Top = 0, Right = (int)SystemParameters.PrimaryScreenWidth, Bottom = (int)SystemParameters.PrimaryScreenHeight },
            new NativeMethods.NativeRect { Left = (int)SystemParameters.WorkArea.Left, Top = (int)SystemParameters.WorkArea.Top, Right = (int)SystemParameters.WorkArea.Right, Bottom = (int)SystemParameters.WorkArea.Bottom },
            1);
    }

    internal static void PlaceOnMonitor(Window window, int pixelX, int pixelY, int pixelWidth, int pixelHeight, double scale, bool topmost = true, bool activate = false)
    {
        double safeScale = scale > 0 ? scale : 1;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Width = Math.Max(1, pixelWidth / safeScale);
        window.Height = Math.Max(1, pixelHeight / safeScale);
        window.Left = pixelX / safeScale;
        window.Top = pixelY / safeScale;
        void Apply()
        {
            IntPtr handle = new WindowInteropHelper(window).Handle;
            if (handle == IntPtr.Zero) return;
            IntPtr insertAfter = topmost ? new IntPtr(-1) : IntPtr.Zero;
            uint flags = (topmost ? 0u : NativeMethods.SwpNoZOrder) | (activate ? 0u : NativeMethods.SwpNoActivate);
            NativeMethods.SetWindowPos(handle, insertAfter, pixelX, pixelY, Math.Max(1, pixelWidth), Math.Max(1, pixelHeight), flags);
        }
        window.SourceInitialized += (_, _) => Apply();
        window.Loaded += (_, _) => Apply();
    }
}
