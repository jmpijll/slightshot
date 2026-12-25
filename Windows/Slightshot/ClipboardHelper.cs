using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media.Imaging;
using Slightshot.Core;

namespace Slightshot;

/// Safe clipboard operations with retry on CLIPBRD_E_CANT_OPEN (0x800401D0)
/// and deterministic stream disposal.
internal static class ClipboardHelper
{
    private const int ClipbrdECantOpen = unchecked((int)0x800401D0);
    private const int MaxAttempts = 8;

    internal static void SetDataObjectWithRetry(DataObject data, bool copy)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                Clipboard.SetDataObject(data, copy);
                return;
            }
            catch (COMException ex) when (ex.HResult == ClipbrdECantOpen && attempt < MaxAttempts)
            {
                Thread.Sleep(25 * attempt);
            }
        }
    }

    internal static void SetTextWithRetry(string text)
    {
        var data = new DataObject();
        data.SetText(text);
        SetDataObjectWithRetry(data, true);
    }

    internal static void SetFileDropWithRetry(string filePath)
    {
        var files = new System.Collections.Specialized.StringCollection { filePath };
        var data = new DataObject();
        data.SetFileDropList(files);
        SetDataObjectWithRetry(data, true);
    }

    internal static void SetImageWithRetry(BitmapSource bitmap, double jpegQuality)
    {
        byte[] pngBytes;
        using (var png = new MemoryStream())
        {
            OutputService.Encode(bitmap, ImageFormat.Png, jpegQuality).Save(png);
            pngBytes = png.ToArray();
        }
        using var payload = new MemoryStream(pngBytes, writable: false);
        var data = new DataObject();
        data.SetImage(bitmap);
        data.SetData("PNG", payload);
        SetDataObjectWithRetry(data, true);
    }

    internal static IDataObject? GetDataObjectWithRetry()
    {
        for (int attempt = 1; ; attempt++)
        {
            try { return Clipboard.GetDataObject(); }
            catch (COMException ex) when (ex.HResult == ClipbrdECantOpen && attempt < MaxAttempts)
            {
                Thread.Sleep(25 * attempt);
            }
        }
    }
}
