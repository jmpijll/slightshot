using System.IO;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;
using Slightshot.Core;

namespace Slightshot;

internal static class RecordingExport
{
    internal static void ValidateDestination(string source, string destination)
    {
        if (StringComparer.OrdinalIgnoreCase.Equals(Path.GetFullPath(source), Path.GetFullPath(destination)))
            throw new InvalidOperationException("Choose a save location different from the temporary recording. The original video has been preserved.");
    }

    internal static VideoEncodingProperties FrameProperties(int width, int height, int framesPerSecond)
    {
        var properties = VideoEncodingProperties.CreateUncompressed(MediaEncodingSubtypes.Nv12, (uint)width, (uint)height);
        properties.FrameRate.Numerator = (uint)framesPerSecond; properties.FrameRate.Denominator = 1;
        properties.PixelAspectRatio.Numerator = properties.PixelAspectRatio.Denominator = 1;
        properties.Properties[new Guid("644b4e48-1e02-4516-b0eb-c01ca9d49ac6")] = checked((uint)width); // MF_MT_DEFAULT_STRIDE
        SetSdrColor(properties);
        return properties;
    }

    internal static MediaEncodingProfile Profile(RecordingQuality quality, int sourceWidth, int sourceHeight)
    {
        var size = quality.Dimensions(sourceWidth, sourceHeight);
        var profile = MediaEncodingProfile.CreateMp4(VideoEncodingQuality.HD1080p);
        profile.Audio = null;
        profile.Video.Width = (uint)size.Width; profile.Video.Height = (uint)size.Height;
        profile.Video.FrameRate.Numerator = (uint)quality.FramesPerSecond(); profile.Video.FrameRate.Denominator = 1;
        profile.Video.PixelAspectRatio.Numerator = profile.Video.PixelAspectRatio.Denominator = 1;
        profile.Video.Bitrate = quality.Bitrate(size.Width, size.Height);
        SetSdrColor(profile.Video);
        return profile;
    }

    private static void SetSdrColor(VideoEncodingProperties properties)
    {
        properties.Properties[new Guid("dbfbe4d7-0740-4ee0-8192-850ab0e21935")] = (uint)2; // MF_MT_VIDEO_PRIMARIES: BT.709
        properties.Properties[new Guid("5fb0fce9-be5c-4935-a811-ec838f8eed93")] = (uint)5; // MF_MT_TRANSFER_FUNCTION: BT.709
        properties.Properties[new Guid("c21b8ee5-b956-4071-8daf-325edf5cab11")] = (uint)2; // MF_MT_VIDEO_NOMINAL_RANGE: limited
        properties.Properties[new Guid("3e23d450-2c75-4d25-a00e-b91670d12327")] = (uint)1; // MF_MT_YUV_MATRIX: BT.709
    }

    internal static async Task SaveAsync(string source, string destination, RecordingQuality quality, int width, int height, CancellationToken cancellation, IProgress<double>? progress = null)
    {
        ValidateDestination(source, destination);
        string destDirectory = Path.GetDirectoryName(Path.GetFullPath(destination))!;
        ExportStagingCleanup.RememberFolder(App.ExportFoldersManifest, destDirectory);
        string staging = Path.Combine(destDirectory, ".slightshot-" + Guid.NewGuid().ToString("N") + ".mp4");
        try
        {
            cancellation.ThrowIfCancellationRequested();
            var input = await StorageFile.GetFileFromPathAsync(source).AsTask(cancellation);
            // Fast path: source.mp4 is already encoded at RecordingQuality.High.
            // Copy directly when dimensions and frame rate match without a redundant re-encode.
            var targetSize = quality.Dimensions(width, height);
            bool canDirectCopy = false;
            if (quality == RecordingQuality.High && targetSize.Width == width && targetSize.Height == height)
            {
                var sourceProfile = await MediaEncodingProfile.CreateFromFileAsync(input).AsTask(cancellation);
                double sourceRate = sourceProfile.Video.FrameRate.Denominator > 0
                    ? (double)sourceProfile.Video.FrameRate.Numerator / sourceProfile.Video.FrameRate.Denominator
                    : 0;
                canDirectCopy = sourceProfile.Video.Width == targetSize.Width
                    && sourceProfile.Video.Height == targetSize.Height
                    && Math.Abs(sourceRate - quality.FramesPerSecond()) < 0.1;
            }
            if (canDirectCopy)
            {
                await CopyFileWithProgressAsync(source, staging, cancellation, progress).ConfigureAwait(false);
            }
            else
            {
                var folder = await StorageFolder.GetFolderFromPathAsync(destDirectory).AsTask(cancellation);
                var output = await folder.CreateFileAsync(Path.GetFileName(staging), CreationCollisionOption.FailIfExists).AsTask(cancellation);
                using (var inputStream = await input.OpenReadAsync().AsTask(cancellation))
                using (var outputStream = await output.OpenAsync(FileAccessMode.ReadWrite).AsTask(cancellation))
                {
                    var transcoder = new MediaTranscoder { HardwareAccelerationEnabled = true, AlwaysReencode = true };
                    var prepared = await transcoder.PrepareStreamTranscodeAsync(inputStream, outputStream, Profile(quality, width, height)).AsTask(cancellation);
                    if (!prepared.CanTranscode) throw new InvalidOperationException($"Windows could not export this recording ({prepared.FailureReason}).");
                    await prepared.TranscodeAsync().AsTask(cancellation, progress);
                }
            }
            cancellation.ThrowIfCancellationRequested();
            if (File.Exists(destination)) File.Replace(staging, destination, null);
            else File.Move(staging, destination);
        }
        finally { try { File.Delete(staging); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }

    private static async Task CopyFileWithProgressAsync(string source, string staging, CancellationToken cancellation, IProgress<double>? progress)
    {
        const int chunkSize = 64 * 1024;
        await using var src = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, chunkSize, useAsync: true);
        await using var dst = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None, chunkSize, useAsync: true);
        long total = Math.Max(1, src.Length);
        long copied = 0;
        byte[] buffer = new byte[chunkSize];
        int read;
        while ((read = await src.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellation).ConfigureAwait(false)) > 0)
        {
            await dst.WriteAsync(buffer.AsMemory(0, read), cancellation).ConfigureAwait(false);
            copied += read;
            progress?.Report(Math.Min(100, copied * 100.0 / total));
            cancellation.ThrowIfCancellationRequested();
        }
        await dst.FlushAsync(cancellation).ConfigureAwait(false);
    }
}
