using System.Runtime.InteropServices;
using System.Text;
using Slightshot.Core;

namespace Slightshot;

internal sealed record DetectedWindow(RectD Bounds, string Title);

/// Enumerates visible, non-cloaked, non-minimized top-level windows in Z-order
/// so area capture can highlight and auto-snap to windows on hover/Space/click.
internal static class WindowEnumerator
{
    private const int GwlExStyle = -20;
    private const int WsExToolWindow = 0x00000080;

    internal static List<DetectedWindow> CaptureForDisplay(CapturedDisplay display)
    {
        var windows = new List<DetectedWindow>();
        uint ownPid = (uint)Environment.ProcessId;
        IntPtr shell = NativeMethods.GetShellWindow();
        int dispLeft = display.Left, dispTop = display.Top;
        int dispRight = dispLeft + display.PixelWidth, dispBottom = dispTop + display.PixelHeight;

        RecordingNative.EnumWindows((hwnd, _) =>
        {
            if (hwnd == IntPtr.Zero || hwnd == shell) return true;
            if (!RecordingNative.IsWindowVisible(hwnd) || NativeMethods.IsIconic(hwnd)) return true;

            RecordingNative.GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == ownPid) return true;

            int exStyle = RecordingNative.GetWindowLong(hwnd, GwlExStyle);
            if ((exStyle & WsExToolWindow) != 0) return true;

            if (NativeMethods.DwmGetWindowAttribute(hwnd, NativeMethods.DwmwaCloaked, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                return true;

            NativeMethods.NativeRect rect;
            if (NativeMethods.DwmGetWindowAttribute(hwnd, NativeMethods.DwmwaExtendedFrameBounds, out rect, Marshal.SizeOf<NativeMethods.NativeRect>()) != 0)
            {
                if (!RecordingNative.GetWindowRect(hwnd, out rect)) return true;
            }

            int left = Math.Max(rect.Left, dispLeft);
            int top = Math.Max(rect.Top, dispTop);
            int right = Math.Min(rect.Right, dispRight);
            int bottom = Math.Min(rect.Bottom, dispBottom);
            if (right - left < 16 || bottom - top < 16) return true;

            // Skip full-desktop background shells (Progman / WorkerW).
            var classBuf = new StringBuilder(64);
            NativeMethods.GetClassName(hwnd, classBuf, classBuf.Capacity);
            string cls = classBuf.ToString();
            if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return true;

            int len = NativeMethods.GetWindowTextLength(hwnd);
            string title = "";
            if (len > 0)
            {
                var titleBuf = new StringBuilder(Math.Min(len + 1, 256));
                NativeMethods.GetWindowText(hwnd, titleBuf, titleBuf.Capacity);
                title = titleBuf.ToString().Trim();
            }

            var bounds = new RectD(
                (left - dispLeft) / display.Scale,
                (top - dispTop) / display.Scale,
                (right - left) / display.Scale,
                (bottom - top) / display.Scale);
            windows.Add(new(bounds, title));
            return true;
        }, IntPtr.Zero);

        return windows;
    }

    internal static DetectedWindow? HitTest(IReadOnlyList<DetectedWindow> windows, PointD point)
    {
        for (int i = 0; i < windows.Count; i++)
            if (windows[i].Bounds.Contains(point))
                return windows[i];
        return null;
    }
}
