using System.Runtime.InteropServices;

namespace Slightshot;

/// Shared Media Foundation COM vtable & lifecycle helpers used by
/// VideoSequentialDecoder and VideoSinkWriter.
internal static unsafe class MediaFoundationInterop
{
    internal static nint Slot(nint instance, int index) => Marshal.ReadIntPtr(Marshal.ReadIntPtr(instance), index * IntPtr.Size);
    internal static void Check(int result) => Marshal.ThrowExceptionForHR(result);
    internal static void Release(nint instance) { if (instance != 0) Marshal.Release(instance); }

    internal static void SetUInt32(nint attributes, Guid key, uint value)
        => Check(((delegate* unmanaged[Stdcall]<nint, Guid*, uint, int>)Slot(attributes, 21))(attributes, &key, value));

    internal static void SetUInt64(nint attributes, Guid key, ulong value)
        => Check(((delegate* unmanaged[Stdcall]<nint, Guid*, ulong, int>)Slot(attributes, 22))(attributes, &key, value));

    internal static void SetGuid(nint attributes, Guid key, Guid value)
        => Check(((delegate* unmanaged[Stdcall]<nint, Guid*, Guid*, int>)Slot(attributes, 24))(attributes, &key, &value));

    /// Unlocks a COM buffer safely in a finally block without masking a primary exception.
    internal static void SafeUnlock(nint target, int unlockSlot, bool primaryFailed)
    {
        int hr = ((delegate* unmanaged[Stdcall]<nint, int>)Slot(target, unlockSlot))(target);
        if (!primaryFailed) Check(hr);
    }

    internal static uint RecommendedCodecWorkerThreads => (uint)Math.Clamp(Environment.ProcessorCount, 2, 8);

    [DllImport("ole32.dll")] internal static extern int CoInitializeEx(nint reserved, uint flags);
    [DllImport("ole32.dll")] internal static extern void CoUninitialize();
    [DllImport("mfplat.dll")] internal static extern int MFStartup(uint version, uint flags);
    [DllImport("mfplat.dll")] internal static extern int MFShutdown();
    [DllImport("mfplat.dll")] internal static extern int MFCreateAttributes(out nint attributes, uint size);
    [DllImport("mfplat.dll")] internal static extern int MFCreateMediaType(out nint mediaType);
    [DllImport("mfplat.dll")] internal static extern int MFCreateMemoryBuffer(uint size, out nint buffer);
    [DllImport("mfplat.dll")] internal static extern int MFCreateSample(out nint sample);
    [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode)] internal static extern int MFCreateSourceReaderFromURL(string path, nint attributes, out nint sourceReader);
    [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode)] internal static extern int MFCreateSinkWriterFromURL(string path, nint byteStream, nint attributes, out nint writer);
}
