using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Slightshot.Core;
using MF = Slightshot.MediaFoundationInterop;

namespace Slightshot;

// A sequential Media Foundation reader avoids seek + thumbnail image encoding
// for every exported frame. All COM work and release stay on one owned MTA.
internal sealed class VideoSequentialDecoder : IDisposable
{
    private readonly BlockingCollection<Action> requests = new(1);
    private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Thread thread;
    private NativeReader? reader;

    private VideoSequentialDecoder(string path, int width, int height, bool metadataOnly = false, VideoExportMetrics? metrics = null, bool canSeek = false)
    {
        thread = new Thread(() =>
        {
            bool com = false, foundation = false;
            try
            {
                MF.Check(MF.CoInitializeEx(0, 0)); com = true;
                MF.Check(MF.MFStartup(0x20070, 0)); foundation = true;
                reader = new NativeReader(path, width, height, metadataOnly, metrics, canSeek); ready.TrySetResult();
                foreach (var request in requests.GetConsumingEnumerable()) request();
            }
            catch (Exception error) { ready.TrySetException(error); }
            finally { reader?.Dispose(); if (foundation) MF.MFShutdown(); if (com) MF.CoUninitialize(); }
        }) { IsBackground = true, Name = "Slightshot sequential video decoder" };
        thread.SetApartmentState(ApartmentState.MTA); thread.Start();
    }

    internal static async Task<VideoSequentialDecoder> OpenAsync(string path, int width, int height, VideoExportMetrics? metrics = null, bool canSeek = false)
    {
        var decoder = new VideoSequentialDecoder(path, width, height, metrics: metrics, canSeek: canSeek);
        try { await decoder.ready.Task.ConfigureAwait(false); return decoder; }
        catch { decoder.Dispose(); throw; }
    }

    internal Task GetFrameAsync(TimeSpan position, byte[] output, CancellationToken cancellation, TimeSpan? exclusiveEnd = null)
    {
        cancellation.ThrowIfCancellationRequested();
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        requests.Add(() =>
        {
            try { reader!.CopyFrame(position, output, cancellation, exclusiveEnd); completed.TrySetResult(); }
            catch (OperationCanceledException) { completed.TrySetCanceled(cancellation); }
            catch (Exception error) { completed.TrySetException(error); }
        }, cancellation);
        return completed.Task;
    }

    internal static async Task<VideoDecodedStatistics> InspectAsync(string path, int width, int height, CancellationToken cancellation = default)
    {
        using var decoder = new VideoSequentialDecoder(path, width, height, metadataOnly: true);
        await decoder.ready.Task.ConfigureAwait(false);
        var completed = new TaskCompletionSource<VideoDecodedStatistics>(TaskCreationOptions.RunContinuationsAsynchronously);
        decoder.requests.Add(() =>
        {
            try { completed.TrySetResult(decoder.reader!.Inspect(cancellation)); }
            catch (OperationCanceledException) { completed.TrySetCanceled(cancellation); }
            catch (Exception error) { completed.TrySetException(error); }
        }, cancellation);
        return await completed.Task.ConfigureAwait(false);
    }

    public void Dispose() { requests.CompleteAdding(); thread.Join(); requests.Dispose(); }

    private sealed unsafe class NativeReader : IDisposable
    {
        private const uint FirstVideo = 0xfffffffc;
        private nint source;
        private readonly int width, height;
        private int defaultStride, decodedWidth, decodedHeight, cropX, cropY;
        private Nv12Matrix matrix;
        private bool fullRange;
        private readonly VideoExportMetrics? metrics;
        private readonly bool canSeek;
        private byte[] current = [], next = [];
        private ExactSizeBufferPool.BufferLease? currentLease, nextLease;
        private long currentTime, nextTime, sourceOrigin, lastPosition;
        private bool hasCurrent, hasNext, ended, hasOrigin;

        internal NativeReader(string path, int width, int height, bool metadataOnly, VideoExportMetrics? metrics, bool canSeek)
        {
            this.width = width; this.height = height; this.metrics = metrics; this.canSeek = canSeek;
            nint attributes = 0, mediaType = 0;
            try
            {
                if (!metadataOnly)
                {
                    int byteCount = checked(width * height * 4);
                    currentLease = VideoPixelBuffers.Shared.Rent(byteCount); current = currentLease.Pixels;
                    nextLease = VideoPixelBuffers.Shared.Rent(byteCount); next = nextLease.Pixels;
                }
                MF.Check(MF.MFCreateAttributes(out attributes, 1));
                MF.Check(MF.MFCreateSourceReaderFromURL(path, attributes, out source));
                MF.Check(((delegate* unmanaged[Stdcall]<nint, uint, int, int>)MF.Slot(source, 4))(source, 0xfffffffe, 0));
                MF.Check(((delegate* unmanaged[Stdcall]<nint, uint, int, int>)MF.Slot(source, 4))(source, FirstVideo, 1));
                MF.Check(MF.MFCreateMediaType(out mediaType));
                MF.SetGuid(mediaType, new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f"), new("73646976-0000-0010-8000-00aa00389b71"));
                MF.SetGuid(mediaType, new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5"), new("3231564e-0000-0010-8000-00aa00389b71"));
                MF.Check(((delegate* unmanaged[Stdcall]<nint, uint, nint, nint, int>)MF.Slot(source, 7))(source, FirstVideo, 0, mediaType));
                if (!metadataOnly) { ConfigureWorkerThreads(metrics); ValidateFormat(); }
            }
            catch { Dispose(); throw; }
            finally { MF.Release(mediaType); MF.Release(attributes); }
        }

        private void ConfigureWorkerThreads(VideoExportMetrics? metrics)
        {
            Guid extendedInterface = new("7b981cf0-560e-4116-9875-b099895f23d7"), category = default, classId = default;
            nint extended = 0, transform = 0, attributes = 0;
            bool available = false, applied = false; uint? configured = null; int? previous = null;
            try
            {
                if (((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)MF.Slot(source, 0))(source, &extendedInterface, &extended) != 0) return;
                if (((delegate* unmanaged[Stdcall]<nint, uint, uint, Guid*, nint*, int>)MF.Slot(extended, 16))(extended, FirstVideo, 0, &category, &transform) != 0
                    || category != new Guid("d6c02d4b-6833-45b4-971a-05a4b04bab91")) return;
                if (((delegate* unmanaged[Stdcall]<nint, nint*, int>)MF.Slot(transform, 8))(transform, &attributes) != 0) return;
                available = true;
                Guid classKey = new("6821c42b-65a4-4e82-99bc-9a88205ecd0c"), workers = new("9561c3e8-ea9e-4435-9b1e-a93e691894d8");
                _ = ((delegate* unmanaged[Stdcall]<nint, Guid*, Guid*, int>)MF.Slot(attributes, 10))(attributes, &classKey, &classId);
                uint value = 0;
                if (((delegate* unmanaged[Stdcall]<nint, Guid*, uint*, int>)MF.Slot(attributes, 7))(attributes, &workers, &value) == 0) previous = unchecked((int)value);
                applied = ((delegate* unmanaged[Stdcall]<nint, Guid*, uint, int>)MF.Slot(attributes, 21))(attributes, &workers, MF.RecommendedCodecWorkerThreads) == 0;
                if (((delegate* unmanaged[Stdcall]<nint, Guid*, uint*, int>)MF.Slot(attributes, 7))(attributes, &workers, &value) == 0) configured = value;
            }
            finally
            {
                metrics?.RecordDecoderWorkerControl(available, applied, configured, previous, category, classId);
                MF.Release(attributes); MF.Release(transform); MF.Release(extended);
            }
        }

        private void ValidateFormat()
        {
            nint negotiated = 0;
            try
            {
                MF.Check(((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)MF.Slot(source, 6))(source, FirstVideo, &negotiated));
                Guid sizeKey = new("1652c33d-d6b2-4012-b834-72030849a37d"); ulong dimensions = 0;
                MF.Check(((delegate* unmanaged[Stdcall]<nint, Guid*, ulong*, int>)MF.Slot(negotiated, 8))(negotiated, &sizeKey, &dimensions));
                decodedWidth = checked((int)(dimensions >> 32)); decodedHeight = checked((int)(dimensions & uint.MaxValue));
                cropX = cropY = 0;
                if (decodedWidth != width || decodedHeight != height)
                {
                    bool cropped = TryAperture(negotiated, new("d7388766-18fe-48c6-a177-ee894867c8c4"))
                        || TryAperture(negotiated, new("66758743-7e5f-400d-980a-aa8596c85696"));
                    if (!cropped) throw new InvalidOperationException($"Windows changed the decoded video to {decodedWidth}×{decodedHeight}; no exact {width}×{height} display aperture was present.");
                }
                Guid subtypeKey = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5"), subtype = default;
                MF.Check(((delegate* unmanaged[Stdcall]<nint, Guid*, Guid*, int>)MF.Slot(negotiated, 10))(negotiated, &subtypeKey, &subtype));
                if (subtype != new Guid("3231564e-0000-0010-8000-00aa00389b71")) throw new InvalidOperationException("Windows changed the decoded video pixel format from 8-bit NV12.");
                if (width <= 0 || height <= 0 || decodedWidth <= 0 || decodedHeight <= 0
                    || ((width | height | decodedWidth | decodedHeight | cropX | cropY) & 1) != 0)
                    throw new InvalidOperationException("The decoded NV12 dimensions and display aperture must align to complete 2×2 chroma blocks.");
                Guid strideKey = new("644b4e48-1e02-4516-b0eb-c01ca9d49ac6"); uint stride = 0;
                int strideResult = ((delegate* unmanaged[Stdcall]<nint, Guid*, uint*, int>)MF.Slot(negotiated, 7))(negotiated, &strideKey, &stride);
                defaultStride = strideResult >= 0 ? unchecked((int)stride) : decodedWidth;
                if (defaultStride < decodedWidth) throw new InvalidOperationException("Windows returned an invalid top-down NV12 stride.");
                ValidateColor(negotiated);
                Guid rotationKey = new("c380465d-2271-428c-9b83-ecea3b4a85c1"); uint rotation = 0;
                int rotated = ((delegate* unmanaged[Stdcall]<nint, Guid*, uint*, int>)MF.Slot(negotiated, 7))(negotiated, &rotationKey, &rotation);
                if (rotated >= 0 && rotation != 0) throw new InvalidOperationException("This recording has unsupported rotation metadata.");
            }
            finally { MF.Release(negotiated); }
        }

        private void ValidateColor(nint mediaType)
        {
            static uint? Value(nint attributes, Guid key)
            {
                uint value = 0;
                return ((delegate* unmanaged[Stdcall]<nint, Guid*, uint*, int>)MF.Slot(attributes, 7))(attributes, &key, &value) == 0 ? value : null;
            }
            uint? rawMatrix = Value(mediaType, new("3e23d450-2c75-4d25-a00e-b91670d12327"));
            uint? range = Value(mediaType, new("c21b8ee5-b956-4071-8daf-325edf5cab11"));
            uint? primaries = Value(mediaType, new("dbfbe4d7-0740-4ee0-8192-850ab0e21935"));
            uint? transfer = Value(mediaType, new("5fb0fce9-be5c-4935-a811-ec838f8eed93"));
            var color = Nv12ColorProfile.ForSdrH264(rawMatrix, range, primaries, transfer);
            matrix = color.Matrix; fullRange = color.FullRange;
            metrics?.RecordDecoderColor(new(rawMatrix, range, primaries, transfer, matrix.ToString(), fullRange,
                rawMatrix is null or 0 ? "MF unknown matrix defaults to BT.709" : "Negotiated MF matrix",
                range is null or 0 ? "Own SDR H.264 recording: absent full-range flag defaults to limited range" : "Negotiated MF nominal range"));
        }

        private bool TryAperture(nint mediaType, Guid key)
        {
            VideoArea area = default; uint size = 0;
            int result = ((delegate* unmanaged[Stdcall]<nint, Guid*, VideoArea*, uint, uint*, int>)MF.Slot(mediaType, 15))(mediaType, &key, &area, (uint)sizeof(VideoArea), &size);
            if (result < 0 || size != sizeof(VideoArea) || area.Width != width || area.Height != height || area.XFraction != 0 || area.YFraction != 0
                || area.X < 0 || area.Y < 0 || area.X + (long)width > decodedWidth || area.Y + (long)height > decodedHeight) return false;
            cropX = area.X; cropY = area.Y; return true;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct VideoArea { public ushort XFraction; public short X; public ushort YFraction; public short Y; public int Width; public int Height; }

        internal VideoDecodedStatistics Inspect(CancellationToken cancellation)
        {
            var timestamps = new List<long>(); long finalDuration = 0;
            for (;;)
            {
                cancellation.ThrowIfCancellationRequested();
                nint sample = 0; uint stream = 0, flags = 0; long time = 0;
                try
                {
                    MF.Check(((delegate* unmanaged[Stdcall]<nint, uint, uint, uint*, uint*, long*, nint*, int>)MF.Slot(source, 9))
                        (source, FirstVideo, 0, &stream, &flags, &time, &sample));
                    if ((flags & 1) != 0) throw new InvalidOperationException("Windows reported a video inspection decoding error.");
                    if (sample != 0)
                    {
                        timestamps.Add(time); finalDuration = 0; long sampleDuration = 0;
                        if (((delegate* unmanaged[Stdcall]<nint, long*, int>)MF.Slot(sample, 37))(sample, &sampleDuration) >= 0) finalDuration = sampleDuration;
                    }
                    if ((flags & 2) != 0) break;
                }
                finally { MF.Release(sample); }
            }
            return new(timestamps.Count, timestamps.Count == 0 ? 0 : timestamps[0], timestamps.Count == 0 ? 0 : timestamps[^1], finalDuration, timestamps);
        }

        internal void CopyFrame(TimeSpan position, byte[] output, CancellationToken cancellation, TimeSpan? exclusiveEnd)
        {
            cancellation.ThrowIfCancellationRequested();
            if (canSeek && hasOrigin && (position.Ticks < lastPosition || position.Ticks - lastPosition > TimeSpan.TicksPerSecond))
                Seek(position);

            if (!hasCurrent)
            {
                if (!hasOrigin)
                {
                    if (!ReadSampleRaw(out nint firstSample, out long rawTime, cancellation))
                        throw new InvalidOperationException("No video samples could be decoded.");
                    sourceOrigin = rawTime; hasOrigin = true;
                    metrics?.RecordDecoderSourceOrigin(sourceOrigin);
                    if (canSeek && position.Ticks > TimeSpan.TicksPerSecond)
                    {
                        MF.Release(firstSample);
                        Seek(position);
                        AdvanceToPositionWithoutWastedConverts(position, exclusiveEnd, cancellation);
                    }
                    else
                    {
                        try { ConvertSample(firstSample, current); }
                        finally { MF.Release(firstSample); }
                        currentTime = 0;
                        hasCurrent = true;
                    }
                }
                else
                {
                    AdvanceToPositionWithoutWastedConverts(position, exclusiveEnd, cancellation);
                }
            }

            if (exclusiveEnd is { } end && currentTime >= end.Ticks)
            {
                if (!canSeek) throw new InvalidOperationException("No decoded frame is inside the trimmed recording.");
                Seek(TimeSpan.Zero);
                AdvanceToPositionWithoutWastedConverts(TimeSpan.Zero, exclusiveEnd, cancellation);
                if (currentTime >= end.Ticks) throw new InvalidOperationException("No decoded frame is inside the trimmed recording.");
            }

            // Advance through cached lookahead / upcoming samples, skipping NV12→BGRA
            // conversions for any intermediate samples that get immediately superseded.
            if (!hasNext && !ended)
                AdvanceLookahead(position, exclusiveEnd, cancellation);
            else
            {
                while (hasNext && (exclusiveEnd is null || nextTime < exclusiveEnd.Value.Ticks)
                    && (nextTime <= position.Ticks || nextTime == position.Ticks + 1))
                {
                    (current, next) = (next, current);
                    currentTime = nextTime;
                    hasNext = false;
                    if (!ended) AdvanceLookahead(position, exclusiveEnd, cancellation);
                }
            }

            Buffer.BlockCopy(current, 0, output, 0, current.Length);
            lastPosition = position.Ticks;
        }

        // Fast-forward after a seek or cold start: hold at most one native IMFSample
        // while skipping earlier timestamps, and convert ONLY the winning frame!
        private void AdvanceToPositionWithoutWastedConverts(TimeSpan position, TimeSpan? exclusiveEnd, CancellationToken cancellation)
        {
            nint keptSample = 0;
            long keptTime = 0;
            try
            {
                if (!ReadSampleRaw(out keptSample, out long firstRaw, cancellation))
                    throw new InvalidOperationException("No video sample was available at this recording position.");
                keptTime = checked(firstRaw - sourceOrigin);

                while (!ended)
                {
                    if (!ReadSampleRaw(out nint candidate, out long rawTime, cancellation)) break;
                    long candTime = checked(rawTime - sourceOrigin);
                    bool withinEnd = exclusiveEnd is null || candTime < exclusiveEnd.Value.Ticks;
                    if (withinEnd && (candTime <= position.Ticks || candTime == position.Ticks + 1))
                    {
                        MF.Release(keptSample);
                        keptSample = candidate;
                        keptTime = candTime;
                        continue;
                    }
                    // candidate is the first sample strictly after position: retain as lookahead.
                    try { ConvertSample(candidate, next); }
                    finally { MF.Release(candidate); }
                    nextTime = candTime;
                    hasNext = true;
                    break;
                }

                ConvertSample(keptSample, current);
                currentTime = keptTime;
                hasCurrent = true;
            }
            finally { MF.Release(keptSample); }
        }

        private void AdvanceLookahead(TimeSpan position, TimeSpan? exclusiveEnd, CancellationToken cancellation)
        {
            nint keptSample = 0;
            long keptTime = currentTime;
            try
            {
                while (!ended)
                {
                    if (!ReadSampleRaw(out nint candidate, out long rawTime, cancellation)) break;
                    long candTime = checked(rawTime - sourceOrigin);
                    bool withinEnd = exclusiveEnd is null || candTime < exclusiveEnd.Value.Ticks;
                    if (withinEnd && (candTime <= position.Ticks || candTime == position.Ticks + 1))
                    {
                        MF.Release(keptSample);
                        keptSample = candidate;
                        keptTime = candTime;
                        continue;
                    }
                    try { ConvertSample(candidate, next); }
                    finally { MF.Release(candidate); }
                    nextTime = candTime;
                    hasNext = true;
                    break;
                }

                if (keptSample != 0)
                {
                    ConvertSample(keptSample, current);
                    currentTime = keptTime;
                    hasCurrent = true;
                }
            }
            finally { MF.Release(keptSample); }
        }

        private void Seek(TimeSpan position)
        {
            Guid timeFormat = Guid.Empty;
            byte* value = stackalloc byte[24]; new Span<byte>(value, 24).Clear();
            *(ushort*)value = 20; // PROPVARIANT VT_I8
            *(long*)(value + 8) = Math.Max(0, Math.Min(position.Ticks, checked(sourceOrigin + position.Ticks)));
            MF.Check(((delegate* unmanaged[Stdcall]<nint, Guid*, byte*, int>)MF.Slot(source, 8))(source, &timeFormat, value));
            hasCurrent = hasNext = ended = false;
        }

        private bool ReadSampleRaw(out nint sampleOut, out long timestamp, CancellationToken cancellation)
        {
            sampleOut = 0;
            timestamp = 0;
            while (!ended)
            {
                cancellation.ThrowIfCancellationRequested();
                nint sample = 0; uint stream = 0, flags = 0; long time = 0;
                try
                {
                    MF.Check(((delegate* unmanaged[Stdcall]<nint, uint, uint, uint*, uint*, long*, nint*, int>)MF.Slot(source, 9))
                        (source, FirstVideo, 0, &stream, &flags, &time, &sample));
                    if ((flags & 1) != 0) throw new InvalidOperationException("Windows reported a sequential video decoding error.");
                    if ((flags & 0x30) != 0) ValidateFormat();
                    ended = (flags & 2) != 0;
                    if (sample == 0) continue;
                    sampleOut = sample;
                    sample = 0;
                    timestamp = time;
                    return true;
                }
                finally { MF.Release(sample); }
            }
            return false;
        }

        private void ConvertSample(nint sample, byte[] target)
        {
            nint buffer = 0, twoD = 0;
            try
            {
                MF.Check(((delegate* unmanaged[Stdcall]<nint, nint*, int>)MF.Slot(sample, 41))(sample, &buffer));
                Guid iid = new("33ae5ea6-4316-436f-8ddd-d73d22f829ec");
                int queried = ((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)MF.Slot(buffer, 0))(buffer, &iid, &twoD);
                nint pixels = 0; int stride = defaultStride;
                if (queried >= 0)
                {
                    nint start = 0; uint length = 0;
                    MF.Check(((delegate* unmanaged[Stdcall]<nint, uint, nint*, int*, nint*, uint*, int>)MF.Slot(twoD, 10))(twoD, 1, &pixels, &stride, &start, &length));
                    bool failed = false;
                    try { ConvertPlanes(pixels, stride, start, length, target); }
                    catch { failed = true; throw; }
                    finally { MF.SafeUnlock(twoD, 4, failed); }
                }
                else
                {
                    uint maximum = 0, length = 0;
                    MF.Check(((delegate* unmanaged[Stdcall]<nint, nint*, uint*, uint*, int>)MF.Slot(buffer, 3))(buffer, &pixels, &maximum, &length));
                    bool failed = false;
                    try
                    {
                        if (checked(defaultStride * (long)decodedHeight * 3 / 2) > length) throw new InvalidOperationException("Decoded NV12 buffer was shorter than its coded dimensions.");
                        ConvertPlanes(pixels, defaultStride, pixels, length, target);
                    }
                    catch { failed = true; throw; }
                    finally { MF.SafeUnlock(buffer, 4, failed); }
                }
            }
            finally { MF.Release(twoD); MF.Release(buffer); }
        }

        private void ConvertPlanes(nint pixels, int stride, nint start, uint length, byte[] target)
        {
            if (stride < decodedWidth) throw new InvalidOperationException("Invalid top-down NV12 scanline pitch.");
            nint luma = pixels + checked((nint)(cropY * (long)stride + cropX));
            nint chroma = pixels + checked((nint)(decodedHeight * (long)stride + cropY / 2L * stride + cropX));
            int lumaLength = checked((height - 1) * stride + width), chromaLength = checked((height / 2 - 1) * stride + width);
            long end = checked((long)start + length);
            if ((long)luma < (long)start || checked((long)luma + lumaLength) > end
                || (long)chroma < (long)start || checked((long)chroma + chromaLength) > end)
                throw new InvalidOperationException("Decoded NV12 planes lie outside their native buffer.");
            Nv12ToBgra.Convert(new ReadOnlySpan<byte>((void*)luma, lumaLength), new ReadOnlySpan<byte>((void*)chroma, chromaLength),
                target, width, height, stride, matrix, fullRange);
        }

        public void Dispose()
        {
            MF.Release(source); source = 0;
            currentLease?.Dispose(); currentLease = null;
            nextLease?.Dispose(); nextLease = null; current = next = [];
        }
    }
}

internal sealed record VideoDecodedStatistics(int Frames, long FirstPresentationTicks, long LastPresentationTicks,
    long LastDurationTicks, IReadOnlyList<long> PresentationTicks);
