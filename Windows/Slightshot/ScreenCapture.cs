using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Slightshot;

public sealed record CapturedDisplay(BitmapSource Image, int Left, int Top, int PixelWidth, int PixelHeight, double Scale)
{
    public EditorImageSource Source => new(Image, Scale);
    public double Width => PixelWidth / Scale;
    public double Height => PixelHeight / Scale;
}

internal static class ScreenCapture
{
    // Freeze every monitor before creating any overlays so none appear in another capture.
    // Raw GDI DIB capture with SRCCOPY | CAPTUREBLT avoids System.Drawing's extra
    // full-screen copies and includes layered/transparent windows.
    public static unsafe List<CapturedDisplay> CaptureAll(bool includeCursor)
    {
        var displays = new List<CapturedDisplay>();
        IntPtr screen = RecordingNative.GetDC(IntPtr.Zero);
        if (screen == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "Slightshot could not access the desktop display.");
        try
        {
            bool success = NativeMethods.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr monitor, IntPtr dc, ref NativeMethods.NativeRect r, IntPtr data) =>
            {
                int width = r.Right - r.Left, height = r.Bottom - r.Top;
                if (width <= 0 || height <= 0) return true;
                NativeMethods.GetDpiForMonitor(monitor, 0, out uint dpi, out _);
                double scale = (dpi == 0 ? 96 : dpi) / 96.0;
                IntPtr memory = IntPtr.Zero, dib = IntPtr.Zero, previous = IntPtr.Zero;
                try
                {
                    memory = RecordingNative.CreateCompatibleDC(screen);
                    var info = new RecordingNative.BitmapInfo
                    {
                        Header = new RecordingNative.BitmapInfoHeader
                        {
                            Size = 40, Width = width, Height = -height, Planes = 1, BitCount = 32
                        }
                    };
                    dib = RecordingNative.CreateDIBSection(screen, ref info, 0, out IntPtr bits, IntPtr.Zero, 0);
                    if (memory == IntPtr.Zero || dib == IntPtr.Zero || bits == IntPtr.Zero)
                        throw new Win32Exception(Marshal.GetLastWin32Error(), "Slightshot could not allocate a screen capture buffer.");
                    previous = RecordingNative.SelectObject(memory, dib);
                    if (!RecordingNative.BitBlt(memory, 0, 0, width, height, screen, r.Left, r.Top, NativeMethods.SrcCopy | NativeMethods.CaptureBlt))
                        throw new Win32Exception(Marshal.GetLastWin32Error(), "Slightshot could not copy pixels from the display.");
                    if (includeCursor) DrawCursor(memory, r);
                    RecordingNative.GdiFlush();
                    // Bgr32 ignores GDI's undefined reserved alpha byte without a per-pixel loop.
                    int stride = checked(width * 4);
                    var source = BitmapSource.Create(width, height, 96 * scale, 96 * scale, PixelFormats.Bgr32, null, bits, checked(stride * height), stride);
                    source.Freeze();
                    displays.Add(new(source, r.Left, r.Top, width, height, scale));
                }
                finally
                {
                    if (previous != IntPtr.Zero && memory != IntPtr.Zero) RecordingNative.SelectObject(memory, previous);
                    if (dib != IntPtr.Zero) NativeMethods.DeleteObject(dib);
                    if (memory != IntPtr.Zero) RecordingNative.DeleteDC(memory);
                }
                return true;
            }, IntPtr.Zero);
            if (!success || displays.Count == 0) throw new InvalidOperationException("Slightshot could not capture the displays.");
            return displays;
        }
        finally { RecordingNative.ReleaseDC(IntPtr.Zero, screen); }
    }

    public static CapturedDisplay UnderPointer(IReadOnlyList<CapturedDisplay> displays)
    {
        NativeMethods.GetCursorPos(out var point);
        return displays.FirstOrDefault(d => point.X >= d.Left && point.X < d.Left + d.PixelWidth && point.Y >= d.Top && point.Y < d.Top + d.PixelHeight) ?? displays[0];
    }

    private static void DrawCursor(IntPtr memoryDc, NativeMethods.NativeRect monitor)
    {
        var cursor = new NativeMethods.CursorInfo { Size = Marshal.SizeOf<NativeMethods.CursorInfo>() };
        if (!NativeMethods.GetCursorInfo(ref cursor) || (cursor.Flags & 1) == 0 || !NativeMethods.GetIconInfo(cursor.Cursor, out var icon)) return;
        try
        {
            NativeMethods.DrawIconEx(memoryDc, cursor.Position.X - monitor.Left - (int)icon.HotspotX, cursor.Position.Y - monitor.Top - (int)icon.HotspotY, cursor.Cursor, 0, 0, 0, IntPtr.Zero, 3);
        }
        finally
        {
            if (icon.Mask != IntPtr.Zero) NativeMethods.DeleteObject(icon.Mask);
            if (icon.Color != IntPtr.Zero) NativeMethods.DeleteObject(icon.Color);
        }
    }
}
