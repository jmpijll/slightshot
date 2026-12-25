using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Slightshot.Core;

namespace Slightshot;

// One top-down BGRA DIB reused for the whole recording. BitBlt copies a pixel-exact
// area and StretchBlt scales any other; no full-monitor bitmap or frame queue.
internal sealed class GdiRecordingCapture : IDisposable
{
    private readonly int left, top, sourceWidth, sourceHeight, width, height;
    private readonly bool includeCursor;
    private IntPtr memory, bitmap, previous, pixels;

    internal GdiRecordingCapture(int left, int top, RecordingGeometry geometry, bool includeCursor)
    {
        this.left = left; this.top = top; sourceWidth = geometry.SourceWidth; sourceHeight = geometry.SourceHeight; width = geometry.Width; height = geometry.Height; this.includeCursor = includeCursor;
        IntPtr screen = RecordingNative.GetDC(IntPtr.Zero);
        try
        {
            memory = RecordingNative.CreateCompatibleDC(screen);
            var info = new RecordingNative.BitmapInfo { Header = new() { Size = 40, Width = width, Height = -height, Planes = 1, BitCount = 32 } };
            bitmap = RecordingNative.CreateDIBSection(screen, ref info, 0, out pixels, IntPtr.Zero, 0);
            if (screen == IntPtr.Zero || memory == IntPtr.Zero || bitmap == IntPtr.Zero || pixels == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "The screen capture buffer could not be created.");
            previous = RecordingNative.SelectObject(memory, bitmap);
            RecordingNative.SetStretchBltMode(memory, 4);
        }
        catch { Dispose(); throw; }
        finally { if (screen != IntPtr.Zero) RecordingNative.ReleaseDC(IntPtr.Zero, screen); }
    }

    /// Captures directly from the reusable DIB pointer into NV12 without a 33 MB
    /// intermediate Marshal.Copy or 8.3M-iteration alpha fixup loop.
    internal unsafe void CaptureToNv12(Span<byte> nv12)
    {
        CaptureIntoDib();
        var span = new ReadOnlySpan<byte>((void*)pixels, checked(width * height * 4));
        BgraToNv12.Convert(span, nv12, width, height);
    }

    internal void Capture(byte[] bytes)
    {
        if (bytes.Length != checked(width * height * 4)) throw new ArgumentException("The recording buffer has an unexpected size.", nameof(bytes));
        CaptureIntoDib();
        Marshal.Copy(pixels, bytes, 0, bytes.Length);
        for (int index = 3; index < bytes.Length; index += 4) bytes[index] = 255;
    }

    private void CaptureIntoDib()
    {
        bool connected = false;
        NativeMethods.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr monitor, IntPtr dc, ref NativeMethods.NativeRect bounds, IntPtr data) =>
        {
            if (left >= bounds.Left && top >= bounds.Top && left + sourceWidth <= bounds.Right && top + sourceHeight <= bounds.Bottom) connected = true;
            return true;
        }, IntPtr.Zero);
        if (!connected) throw new InvalidOperationException("The selected display is no longer available.");
        // A screen DC must be released by the thread that acquired it. Media
        // callbacks can change worker threads, so only the memory DIB persists.
        // Note: WDA_EXCLUDEFROMCAPTURE is applied safely on the UI thread when
        // Slightshot creates its own recording windows — never cross-thread at 30 Hz
        // across tooltip/layered windows where SetWindowDisplayAffinity fails with ERROR_INVALID_PARAMETER.
        IntPtr screen = RecordingNative.GetDC(IntPtr.Zero);
        try
        {
            bool copied = sourceWidth == width && sourceHeight == height
                ? RecordingNative.BitBlt(memory, 0, 0, width, height, screen, left, top, 0x40CC0020)
                : RecordingNative.StretchBlt(memory, 0, 0, width, height, screen, left, top, sourceWidth, sourceHeight, 0x40CC0020);
            if (screen == IntPtr.Zero || !copied)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "The selected screen area could not be recorded.");
        }
        finally { if (screen != IntPtr.Zero) RecordingNative.ReleaseDC(IntPtr.Zero, screen); }
        if (includeCursor) DrawCursor();
        if (!RecordingNative.GdiFlush()) throw new Win32Exception(Marshal.GetLastWin32Error(), "The recording frame could not be completed.");
    }

    private void DrawCursor()
    {
        var cursor = new NativeMethods.CursorInfo { Size = Marshal.SizeOf<NativeMethods.CursorInfo>() };
        if (!NativeMethods.GetCursorInfo(ref cursor) || (cursor.Flags & 1) == 0 || !NativeMethods.GetIconInfo(cursor.Cursor, out var icon)) return;
        try
        {
            IntPtr cursorBitmap = icon.Color != IntPtr.Zero ? icon.Color : icon.Mask;
            RecordingNative.GetObject(cursorBitmap, Marshal.SizeOf<RecordingNative.Bitmap>(), out var dimensions);
            int cursorHeight = icon.Color != IntPtr.Zero ? dimensions.Height : dimensions.Height / 2;
            double scaleX = (double)width / sourceWidth, scaleY = (double)height / sourceHeight;
            NativeMethods.DrawIconEx(memory, (int)Math.Round((cursor.Position.X - left - icon.HotspotX) * scaleX), (int)Math.Round((cursor.Position.Y - top - icon.HotspotY) * scaleY), cursor.Cursor,
                Math.Max(1, (int)Math.Round(dimensions.Width * scaleX)), Math.Max(1, (int)Math.Round(cursorHeight * scaleY)), 0, IntPtr.Zero, 3);
        }
        finally { if (icon.Mask != IntPtr.Zero) NativeMethods.DeleteObject(icon.Mask); if (icon.Color != IntPtr.Zero) NativeMethods.DeleteObject(icon.Color); }
    }

    public void Dispose()
    {
        if (previous != IntPtr.Zero && memory != IntPtr.Zero) RecordingNative.SelectObject(memory, previous);
        if (bitmap != IntPtr.Zero) NativeMethods.DeleteObject(bitmap);
        if (memory != IntPtr.Zero) RecordingNative.DeleteDC(memory);
        memory = bitmap = previous = pixels = IntPtr.Zero;
    }
}

internal static class RecordingWindowExclusion
{
    private const int GwlExStyle = -20;
    private const int WsExLayered = 0x00080000;
    private const int ErrorInvalidParameter = 87;

    internal static void RoundCorners(Window window, double radius)
    {
        IntPtr handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero || !RecordingNative.GetWindowRect(handle, out var bounds)) return;
        int diameter = (int)Math.Round(radius * 2 * NativeMethods.GetDpiForWindow(handle) / 96);
        IntPtr region = RecordingNative.CreateRoundRectRgn(0, 0, bounds.Right - bounds.Left + 1, bounds.Bottom - bounds.Top + 1, diameter, diameter);
        if (region == IntPtr.Zero) return;
        if (RecordingNative.SetWindowRgn(handle, region, true) == 0) NativeMethods.DeleteObject(region);
    }

    internal static void Exclude(Window window)
    {
        IntPtr handle = new WindowInteropHelper(window).EnsureHandle();
        if (handle == IntPtr.Zero) return;
        if ((RecordingNative.GetWindowLong(handle, GwlExStyle) & WsExLayered) != 0) return;
        if (!RecordingNative.SetWindowDisplayAffinity(handle, 0x11))
        {
            int error = Marshal.GetLastWin32Error();
            if (error == ErrorInvalidParameter) return;
            throw new Win32Exception(error, "Slightshot could not hide its recording controls from the video.");
        }
    }
}

internal static class RecordingNative
{
    [DllImport("user32.dll")] internal static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32.dll")] internal static extern int ReleaseDC(IntPtr window, IntPtr dc);
    [DllImport("gdi32.dll", SetLastError = true)] internal static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll", SetLastError = true)] internal static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapInfo info, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll")] internal static extern IntPtr SelectObject(IntPtr dc, IntPtr value);
    [DllImport("gdi32.dll")] internal static extern int SetStretchBltMode(IntPtr dc, int mode);
    [DllImport("gdi32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool GdiFlush();
    [DllImport("gdi32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool BitBlt(IntPtr destination, int x, int y, int width, int height, IntPtr source, int sourceX, int sourceY, uint operation);
    [DllImport("gdi32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool StretchBlt(IntPtr destination, int x, int y, int width, int height, IntPtr source, int sourceX, int sourceY, int sourceWidth, int sourceHeight, uint operation);
    [DllImport("gdi32.dll", EntryPoint = "GetObjectW")] internal static extern int GetObject(IntPtr value, int size, out Bitmap bitmap);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool SetWindowDisplayAffinity(IntPtr window, uint affinity);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool GetWindowDisplayAffinity(IntPtr window, out uint affinity);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool GetWindowRect(IntPtr window, out NativeMethods.NativeRect bounds);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] internal static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] internal static extern int SetWindowLong(IntPtr window, int index, int value);
    [DllImport("gdi32.dll", SetLastError = true)] internal static extern IntPtr CreateRectRgn(int left, int top, int right, int bottom);
    [DllImport("gdi32.dll", SetLastError = true)] internal static extern int CombineRgn(IntPtr destination, IntPtr first, IntPtr second, int mode);
    [DllImport("user32.dll")] internal static extern int GetWindowRgn(IntPtr window, IntPtr region);
    [DllImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool PtInRegion(IntPtr region, int x, int y);
    [DllImport("gdi32.dll")] internal static extern IntPtr CreateRoundRectRgn(int left, int top, int right, int bottom, int ellipseWidth, int ellipseHeight);
    [DllImport("user32.dll")] internal static extern int SetWindowRgn(IntPtr window, IntPtr region, [MarshalAs(UnmanagedType.Bool)] bool redraw);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool EnumWindows(WindowCallback callback, IntPtr data);
    [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool ShutdownBlockReasonCreate(IntPtr window, string reason);
    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool ShutdownBlockReasonQuery(IntPtr window, char[]? reason, ref uint length);
    internal delegate bool WindowCallback(IntPtr window, IntPtr data);
    [StructLayout(LayoutKind.Sequential)] internal struct BitmapInfo { internal BitmapInfoHeader Header; internal uint Color; }
    [StructLayout(LayoutKind.Sequential)] internal struct BitmapInfoHeader { internal uint Size; internal int Width, Height; internal ushort Planes, BitCount; internal uint Compression, ImageSize; internal int XPixels, YPixels; internal uint Colors, ImportantColors; }
    [StructLayout(LayoutKind.Sequential)] internal struct Bitmap { internal int Type, Width, Height, WidthBytes; internal ushort Planes, BitsPixel; internal IntPtr Bits; }
}
