using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Storage;
using Slightshot.Core;

namespace Slightshot;

/// Zero-dependency animated GIF exporter using WPF's built-in GifBitmapEncoder
/// (15 fps sampling of trimmed, annotated video frames with automatic downscaling).
internal static class GifExport
{
    private const int FramesPerSecond = 15;
    private const int MaximumDimension = 960;

    internal static async Task SaveAsync(string source, string destination, IReadOnlyList<TimedAnnotation> annotations,
        CancellationToken cancellation, IProgress<double>? progress = null, VideoTrim? trim = null)
    {
        RecordingExport.ValidateDestination(source, destination);
        string destDirectory = Path.GetDirectoryName(Path.GetFullPath(destination))!;
        ExportStagingCleanup.RememberFolder(App.ExportFoldersManifest, destDirectory);
        string staging = Path.Combine(destDirectory, ".slightshot-" + Guid.NewGuid().ToString("N") + ".gif");
        try
        {
            cancellation.ThrowIfCancellationRequested();
            var input = await StorageFile.GetFileFromPathAsync(source).AsTask(cancellation);
            var metadata = await input.Properties.GetVideoPropertiesAsync().AsTask(cancellation);
            int sourceWidth = checked((int)metadata.Width), sourceHeight = checked((int)metadata.Height);
            TimeSpan duration = metadata.Duration;
            if (sourceWidth <= 0 || sourceHeight <= 0 || duration <= TimeSpan.Zero)
                throw new InvalidOperationException("This recording has no playable video frames.");
            var kept = (trim ?? VideoTrim.Whole(duration)).Within(duration);
            if (kept.Length <= TimeSpan.Zero)
                throw new InvalidOperationException("The trimmed recording has no video frames.");
            var visible = kept.Clip(annotations);
            TimeSpan length = kept.Length;
            TimeSpan? exclusiveEnd = kept == VideoTrim.Whole(duration) ? null : kept.End;

            double scale = Math.Min(1.0, (double)MaximumDimension / Math.Max(sourceWidth, sourceHeight));
            int outWidth = Math.Max(2, (int)Math.Round(sourceWidth * scale));
            int outHeight = Math.Max(2, (int)Math.Round(sourceHeight * scale));
            BgraResizer? resizer = outWidth != sourceWidth || outHeight != sourceHeight
                ? new BgraResizer(sourceWidth, sourceHeight, outWidth, outHeight)
                : null;
            byte[]? resized = resizer != null ? new byte[checked(outWidth * outHeight * 4)] : null;

            using var pixelLease = VideoPixelBuffers.Shared.Rent(checked(sourceWidth * sourceHeight * 4));
            using var sequential = await VideoSequentialDecoder.OpenAsync(source, sourceWidth, sourceHeight, canSeek: kept.Start > TimeSpan.Zero);
            using var renderer = new VideoRenderWorker();
            byte[] pixels = pixelLease.Pixels;

            var encoder = new GifBitmapEncoder();
            int totalFrames = Math.Max(1, (int)Math.Ceiling(length.TotalSeconds * FramesPerSecond));
            for (int frameIndex = 0; frameIndex < totalFrames; frameIndex++)
            {
                cancellation.ThrowIfCancellationRequested();
                var position = TimeSpan.FromTicks(frameIndex * TimeSpan.TicksPerSecond / FramesPerSecond);
                if (position >= length) break;
                await sequential.GetFrameAsync(kept.Start + position, pixels, cancellation, exclusiveEnd);
                if (visible.Length > 0)
                    await renderer.ComposeAsync(pixels, sourceWidth, sourceHeight, position, visible, cancellation);

                byte[] frameBytes = pixels;
                if (resizer != null)
                {
                    resizer.Resize(pixels, resized!);
                    frameBytes = resized!;
                }

                // Frame delay in hundredths of a second (~7 cs ≈ 14.3 fps; 100/15 ≈ 6.67).
                var frameMetadata = new BitmapMetadata("gif");
                frameMetadata.SetQuery("/grctlext/Delay", (ushort)Math.Max(1, (int)Math.Round(100.0 / FramesPerSecond)));
                frameMetadata.SetQuery("/grctlext/Disposal", (byte)1);
                var bitmap = BitmapSource.Create(outWidth, outHeight, 96, 96, PixelFormats.Bgra32, null, frameBytes, checked(outWidth * 4));
                bitmap.Freeze();
                encoder.Frames.Add(BitmapFrame.Create(bitmap, null, frameMetadata, null));
                progress?.Report(Math.Min(95, (frameIndex + 1) * 95.0 / totalFrames));
            }

            if (encoder.Frames.Count == 0)
                throw new InvalidOperationException("No GIF frames were exported.");

            // Encode the GIF bytes and inject the NETSCAPE2.0 looping application extension
            // so exported GIFs loop continuously in browsers, Slack, Discord and GitHub.
            byte[] gifBytes;
            using (var memory = new MemoryStream())
            {
                encoder.Save(memory);
                gifBytes = InjectLoopExtension(memory.ToArray());
            }
            cancellation.ThrowIfCancellationRequested();
            await File.WriteAllBytesAsync(staging, gifBytes, cancellation).ConfigureAwait(false);
            progress?.Report(100);
            if (File.Exists(destination)) File.Replace(staging, destination, null);
            else File.Move(staging, destination);
        }
        finally { try { File.Delete(staging); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }

    private static byte[] InjectLoopExtension(byte[] gif)
    {
        // GIF89a header is 13 bytes; if Global Color Table flag (bit 7 of byte 10) is set,
        // skip 3 * 2^(N+1) bytes before inserting the 19-byte NETSCAPE2.0 loop block.
        if (gif.Length < 14 || gif[0] != (byte)'G' || gif[1] != (byte)'I' || gif[2] != (byte)'F')
            return gif;
        int offset = 13;
        if ((gif[10] & 0x80) != 0)
        {
            int gctEntries = 1 << ((gif[10] & 0x07) + 1);
            offset += gctEntries * 3;
        }
        if (offset >= gif.Length) return gif;
        byte[] netscape =
        [
            0x21, 0xFF, 0x0B,
            (byte)'N', (byte)'E', (byte)'T', (byte)'S', (byte)'C', (byte)'A', (byte)'P', (byte)'E', (byte)'2', (byte)'.', (byte)'0',
            0x03, 0x01, 0x00, 0x00, 0x00
        ];
        byte[] result = new byte[gif.Length + netscape.Length];
        Buffer.BlockCopy(gif, 0, result, 0, offset);
        Buffer.BlockCopy(netscape, 0, result, offset, netscape.Length);
        Buffer.BlockCopy(gif, offset, result, offset + netscape.Length, gif.Length - offset);
        return result;
    }
}
