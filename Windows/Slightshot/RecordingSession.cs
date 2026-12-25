using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Media.Core;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;
using Windows.Foundation;
using Slightshot.Core;

namespace Slightshot;

// Windows' media pipeline requests one limited-range BT.709 NV12 frame at a
// time. GDI capture converts straight from its DIB pointer into the rented NV12
// frame without a 33 MB intermediate BGRA copy; custom delegates still work.
internal sealed class RecordingSession : IDisposable
{
    private readonly Action<byte[]>? captureBgra;
    private readonly Action<Span<byte>>? captureNv12;
    private IDisposable? captureResource;
    private readonly RecordingFrameBuffers frameBuffers;
    private byte[]? capturePixels;
    private readonly object lifetime = new();
    private TaskCompletionSource? callbacksDrained;
    private int activeCallbacks;
    private bool acceptingSamples = true, disposed;
    private readonly CancellationTokenSource stopSignal = new();
    private readonly CancellationTokenSource abortSignal = new();
    private readonly SemaphoreSlim samples = new(1, 1);
    private readonly Stopwatch clock = new();
    private Exception? captureError;
    private long nextTimestamp;
    private int frames;
    private int stopping;
    private Task? completion;
    internal RecordingDirectory Files { get; }
    internal string DirectoryPath => Files.DirectoryPath;
    internal string SourcePath => Files.SourcePath;
    internal int Width { get; }
    internal int Height { get; }
    internal RectD Bounds { get; private init; }
    internal TimeSpan Duration => clock.Elapsed;
    internal event Action? Started;

    internal RecordingSession(int width, int height, Action<byte[]> captureFrame, IDisposable? captureResource = null)
        : this(width, height, captureFrame, null, captureResource) { }

    private RecordingSession(int width, int height, Action<byte[]>? captureBgra, Action<Span<byte>>? captureNv12, IDisposable? captureResource)
    {
        if (width <= 0 || height <= 0 || (width & 1) != 0 || (height & 1) != 0) throw new ArgumentOutOfRangeException(nameof(width));
        Width = width; Height = height;
        this.captureBgra = captureBgra;
        this.captureNv12 = captureNv12;
        this.captureResource = captureResource;
        int area = checked(width * height);
        if (captureNv12 == null) capturePixels = new byte[checked(area * 4)];
        frameBuffers = new(checked(area + area / 2));
        Files = RecordingDirectory.Create();
    }

    internal static RecordingSession Create(CapturedDisplay display, RectD selection, bool includeCursor, bool nativeResolution)
    {
        RectD region = selection.ToPixels(display.Scale, display.Scale, display.PixelWidth, display.PixelHeight);
        var geometry = RecordingGeometry.Create((int)region.Width, (int)region.Height, nativeResolution ? (int)region.Width : (int)Math.Ceiling(selection.Width), nativeResolution ? (int)region.Height : (int)Math.Ceiling(selection.Height));
        var capture = new GdiRecordingCapture(display.Left + (int)region.X, display.Top + (int)region.Y, geometry, includeCursor);
        try
        {
            return new(geometry.Width, geometry.Height, null, capture.CaptureToNv12, capture)
            {
                Bounds = new(region.X / display.Scale, region.Y / display.Scale, geometry.SourceWidth / display.Scale, geometry.SourceHeight / display.Scale)
            };
        }
        catch { capture.Dispose(); throw; }
    }

    internal Task? TryGetRunTask()
    {
        lock (lifetime) return disposed ? null : completion;
    }

    internal Task RunAsync()
    {
        lock (lifetime) { ObjectDisposedException.ThrowIf(disposed, this); return completion ??= Task.Run(EncodeAsync); }
    }

    internal void Stop()
    {
        lock (lifetime) { if (disposed) return; Interlocked.Exchange(ref stopping, 1); stopSignal.Cancel(); }
    }

    internal void Abort()
    {
        lock (lifetime) { if (disposed) return; Stop(); abortSignal.Cancel(); }
    }

    private async Task EncodeAsync()
    {
        var properties = RecordingExport.FrameProperties(Width, Height, 30);
        var source = new MediaStreamSource(new VideoStreamDescriptor(properties)) { BufferTime = TimeSpan.Zero, CanSeek = false, IsLive = true };
        source.Starting += SourceStarting;
        source.SampleRequested += SampleRequested;
        try
        {
            var folder = await StorageFolder.GetFolderFromPathAsync(DirectoryPath).AsTask(abortSignal.Token);
            var file = await folder.CreateFileAsync("source.mp4", CreationCollisionOption.FailIfExists).AsTask(abortSignal.Token);
            using var stream = await file.OpenAsync(FileAccessMode.ReadWrite).AsTask(abortSignal.Token);
            var transcoder = new MediaTranscoder { HardwareAccelerationEnabled = true, AlwaysReencode = true };
            var prepared = await transcoder.PrepareMediaStreamSourceTranscodeAsync(source, stream, RecordingExport.Profile(RecordingQuality.High, Width, Height)).AsTask(abortSignal.Token);
            if (!prepared.CanTranscode) throw new InvalidOperationException($"Windows could not start the video encoder ({prepared.FailureReason}).");
            await prepared.TranscodeAsync().AsTask(abortSignal.Token);
            if (captureError != null) throw captureError;
            if (frames == 0) throw new InvalidOperationException("No video frames were recorded. Try recording for a little longer.");
        }
        catch (Exception) when (captureError != null)
        {
            throw new InvalidOperationException("The recording stopped because the screen could no longer be captured.", captureError);
        }
        finally
        {
            clock.Stop(); Stop();
            Task drained;
            lock (lifetime)
            {
                acceptingSamples = false;
                drained = activeCallbacks == 0 ? Task.CompletedTask : (callbacksDrained = new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
            }
            source.Starting -= SourceStarting; source.SampleRequested -= SampleRequested;
            await drained;
            frameBuffers.Dispose();
            capturePixels = null;
            Interlocked.Exchange(ref captureResource, null)?.Dispose();
        }
    }

    private void SourceStarting(MediaStreamSource sender, MediaStreamSourceStartingEventArgs args)
    {
        lock (lifetime)
        {
            if (!acceptingSamples || stopping != 0) return;
            args.Request.SetActualStartPosition(TimeSpan.Zero);
            clock.Start(); Started?.Invoke();
        }
    }

    private async void SampleRequested(MediaStreamSource sender, MediaStreamSourceSampleRequestedEventArgs args)
    {
        var deferral = args.Request.GetDeferral();
        bool entered = false, admitted = false;
        RecordingFrame? frame = null;
        MediaStreamSample? sample = null;
        TypedEventHandler<MediaStreamSample, object>? processed = null;
        try
        {
            lock (lifetime)
            {
                if (!acceptingSamples) return;
                activeCallbacks++; admitted = true;
            }
            await samples.WaitAsync(stopSignal.Token); entered = true;
            if (Volatile.Read(ref stopping) != 0) return;
            TimeSpan due = TimeSpan.FromTicks(nextTimestamp) - clock.Elapsed;
            if (due > TimeSpan.Zero) await Task.Delay(due, stopSignal.Token);
            if (Volatile.Read(ref stopping) != 0) return;
            frame = await frameBuffers.RentAsync(stopSignal.Token);
            if (captureNv12 != null)
            {
                captureNv12(frame.Pixels);
                if (Volatile.Read(ref stopping) != 0) return;
            }
            else
            {
                var captured = capturePixels ?? throw new ObjectDisposedException(nameof(RecordingSession));
                captureBgra!(captured);
                if (Volatile.Read(ref stopping) != 0) return;
                BgraToNv12.Convert(captured, frame.Pixels, Width, Height);
                if (Volatile.Read(ref stopping) != 0) return;
            }
            long timestamp = frames == 0 ? 0 : Math.Max(nextTimestamp, clock.Elapsed.Ticks);
            sample = MediaStreamSample.CreateFromBuffer(frame.Pixels.AsBuffer(), TimeSpan.FromTicks(timestamp));
            sample.Duration = TimeSpan.FromTicks(TimeSpan.TicksPerSecond / 30);
            sample.KeyFrame = true;
            var submittedFrame = frame;
            processed = (completed, _) =>
            {
                completed.Processed -= processed;
                submittedFrame.Dispose();
            };
            sample.Processed += processed;
            args.Request.Sample = sample;
            frame = null;
            frames++; nextTimestamp = timestamp + sample.Duration.Ticks;
        }
        catch (OperationCanceledException) { /* Null sample finishes a normal Stop. */ }
        catch (Exception error)
        {
            captureError = error; Stop(); sender.NotifyError(MediaStreamSourceErrorStatus.Other);
        }
        finally
        {
            if (frame != null)
            {
                if (sample != null && processed != null) sample.Processed -= processed;
                frame.Dispose();
            }
            if (entered) samples.Release();
            try { deferral.Complete(); }
            finally
            {
                if (admitted) lock (lifetime) { if (--activeCallbacks == 0) callbacksDrained?.TrySetResult(); }
            }
        }
    }

    public void Dispose()
    {
        lock (lifetime)
        {
            if (disposed) return;
            if (completion is { IsCompleted: false }) throw new InvalidOperationException("Wait for recording completion before disposing the session.");
            disposed = true; acceptingSamples = false;
            frameBuffers.Dispose();
            capturePixels = null;
            Interlocked.Exchange(ref captureResource, null)?.Dispose();
            stopSignal.Dispose(); abortSignal.Dispose(); samples.Dispose();
        }
        Files.Dispose();
    }
}

internal sealed class RecordingDirectory : IDisposable
{
    private FileStream? owner;
    internal string DirectoryPath { get; }
    internal string SourcePath => Path.Combine(DirectoryPath, "source.mp4");
    private string KeepPath => Path.Combine(DirectoryPath, RecordingDirectories.KeepFile);
    internal DateTime KeptAt => File.GetLastWriteTime(KeepPath);

    private RecordingDirectory(string path, FileStream owner) { DirectoryPath = path; this.owner = owner; }

    internal static RecordingDirectory Create()
    {
        string path = Path.Combine(Path.GetTempPath(), RecordingDirectories.Prefix + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        try { return new(path, Lock(path, FileMode.CreateNew)); }
        catch { Delete(path); throw; }
    }

    internal void Keep() => File.WriteAllBytes(KeepPath, []);

    internal static List<RecordingDirectory> Sweep()
    {
        var kept = new List<RecordingDirectory>();
        List<string> candidates;
        try { candidates = Directory.EnumerateDirectories(Path.GetTempPath(), RecordingDirectories.Prefix + "*").ToList(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return kept; }
        foreach (string path in candidates)
        {
            FileStream? owner = null;
            try
            {
                RecordingOwner status;
                try { owner = Lock(path, FileMode.Open); status = RecordingOwner.Exited; }
                catch (FileNotFoundException) { status = RecordingOwner.Missing; }
                catch (IOException) { status = RecordingOwner.Running; }
                bool keep = File.Exists(Path.Combine(path, RecordingDirectories.KeepFile)) && File.Exists(Path.Combine(path, "source.mp4"));
                switch (RecordingDirectories.Classify(status, keep, DateTime.UtcNow - Directory.GetCreationTimeUtc(path)))
                {
                    case RecordingDirectoryState.Recoverable: kept.Add(new(path, owner ?? Lock(path, FileMode.OpenOrCreate))); owner = null; break;
                    case RecordingDirectoryState.Stale: owner?.Dispose(); owner = null; Delete(path); break;
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            finally { owner?.Dispose(); }
        }
        return kept;
    }

    private static FileStream Lock(string directory, FileMode mode) => new(Path.Combine(directory, RecordingDirectories.OwnerFile), mode, FileAccess.ReadWrite, FileShare.None);
    private static void Delete(string path)
    {
        try { Directory.Delete(path, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref owner, null) is not { } held) return;
        held.Dispose();
        Delete(DirectoryPath);
    }
}
