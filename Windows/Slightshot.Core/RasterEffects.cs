using System.Buffers;

namespace Slightshot.Core;

// Operates on premultiplied BGRA pixels. Visual obscuring, not secure redaction.
public static class RasterEffects
{
    public const double BlurRadius = 8;
    public const double PixelBlockSize = 12;

    public static RectD? Region(Annotation annotation, RectD selection)
    {
        if (!annotation.IsRasterEffect || annotation.Points.Length < 2) return null;
        var rect = RectD.Between(annotation.Points[0], annotation.Points[^1]);
        double left = Math.Max(rect.Left, selection.Left), top = Math.Max(rect.Top, selection.Top);
        double right = Math.Min(rect.Right, selection.Right), bottom = Math.Min(rect.Bottom, selection.Bottom);
        return right > left && bottom > top ? new(left, top, right - left, bottom - top) : null;
    }

    public static void Pixelate(byte[] pixels, int width, int height, int blockSize)
    {
        if (width <= 0 || height <= 0) return;
        blockSize = Math.Max(1, blockSize);
        for (int top = 0; top < height; top += blockSize)
        for (int left = 0; left < width; left += blockSize)
        {
            int right = Math.Min(width, left + blockSize), bottom = Math.Min(height, top + blockSize);
            long s0 = 0, s1 = 0, s2 = 0, s3 = 0;
            for (int y = top; y < bottom; y++)
            {
                int rowOffset = (y * width + left) * 4;
                for (int x = left; x < right; x++, rowOffset += 4)
                {
                    s0 += pixels[rowOffset];
                    s1 += pixels[rowOffset + 1];
                    s2 += pixels[rowOffset + 2];
                    s3 += pixels[rowOffset + 3];
                }
            }
            int count = (right - left) * (bottom - top);
            int half = count / 2;
            byte c0 = (byte)((s0 + half) / count);
            byte c1 = (byte)((s1 + half) / count);
            byte c2 = (byte)((s2 + half) / count);
            byte c3 = (byte)((s3 + half) / count);
            for (int y = top; y < bottom; y++)
            {
                int rowOffset = (y * width + left) * 4;
                for (int x = left; x < right; x++, rowOffset += 4)
                {
                    pixels[rowOffset] = c0;
                    pixels[rowOffset + 1] = c1;
                    pixels[rowOffset + 2] = c2;
                    pixels[rowOffset + 3] = c3;
                }
            }
        }
    }

    // Three sliding box passes approximate a Gaussian in linear time, avoiding
    // a radius-dependent convolution for every pixel during a rectangle drag.
    public static void Blur(byte[] pixels, int width, int height, double radius)
    {
        if (width <= 0 || height <= 0) return;
        int required = checked(width * height * 4);
        if (pixels.Length < required) throw new ArgumentException("Pixel buffer is smaller than the blur dimensions.", nameof(pixels));
        Span<int> radii = stackalloc int[3];
        ComputeBoxRadii(radius, radii);
        byte[] scratch = ArrayPool<byte>.Shared.Rent(required);
        try
        {
            for (int i = 0; i < 3; i++)
            {
                int boxRadius = radii[i];
                if (boxRadius == 0) continue;
                HorizontalBoxPass(pixels, scratch, width, height, boxRadius);
                VerticalBoxPass(scratch, pixels, width, height, boxRadius);
            }
        }
        finally { ArrayPool<byte>.Shared.Return(scratch); }
    }

    public static int BlurPadding(double radius)
    {
        Span<int> radii = stackalloc int[3];
        ComputeBoxRadii(radius, radii);
        return radii[0] + radii[1] + radii[2];
    }

    private static void ComputeBoxRadii(double radius, Span<int> radii)
    {
        double sigma = Math.Max(0, radius);
        int lower = (int)Math.Floor(Math.Sqrt(4 * sigma * sigma + 1));
        if ((lower & 1) == 0) lower--;
        lower = Math.Max(1, lower);
        int lowerCount = Math.Clamp((int)Math.Round((12 * sigma * sigma - 3 * lower * lower - 12 * lower - 9) / (-4 * lower - 4)), 0, 3);
        int lowerHalf = (lower - 1) / 2;
        int upperHalf = (lower + 1) / 2;
        radii[0] = 0 < lowerCount ? lowerHalf : upperHalf;
        radii[1] = 1 < lowerCount ? lowerHalf : upperHalf;
        radii[2] = 2 < lowerCount ? lowerHalf : upperHalf;
    }

    private static void HorizontalBoxPass(byte[] source, byte[] target, int width, int height, int radius)
    {
        int stride = width * 4, count = radius * 2 + 1, half = count / 2;
        int maxX = width - 1;
        for (int row = 0; row < height; row++)
        {
            int rowStart = row * stride;
            int s0 = source[rowStart] * (radius + 1);
            int s1 = source[rowStart + 1] * (radius + 1);
            int s2 = source[rowStart + 2] * (radius + 1);
            int s3 = source[rowStart + 3] * (radius + 1);
            for (int offset = 1; offset <= radius; offset++)
            {
                int idx = rowStart + Math.Min(offset, maxX) * 4;
                s0 += source[idx];
                s1 += source[idx + 1];
                s2 += source[idx + 2];
                s3 += source[idx + 3];
            }
            for (int x = 0; x < width; x++)
            {
                int dst = rowStart + x * 4;
                target[dst] = (byte)((s0 + half) / count);
                target[dst + 1] = (byte)((s1 + half) / count);
                target[dst + 2] = (byte)((s2 + half) / count);
                target[dst + 3] = (byte)((s3 + half) / count);
                int addIdx = rowStart + Math.Min(x + radius + 1, maxX) * 4;
                int remIdx = rowStart + Math.Max(x - radius, 0) * 4;
                s0 += source[addIdx] - source[remIdx];
                s1 += source[addIdx + 1] - source[remIdx + 1];
                s2 += source[addIdx + 2] - source[remIdx + 2];
                s3 += source[addIdx + 3] - source[remIdx + 3];
            }
        }
    }

    private static void VerticalBoxPass(byte[] source, byte[] target, int width, int height, int radius)
    {
        // Keep running sums for a scanline and walk memory in row order.
        int stride = width * 4, count = radius * 2 + 1, half = count / 2;
        int[] sums = ArrayPool<int>.Shared.Rent(stride);
        try
        {
            for (int index = 0; index < stride; index++) sums[index] = source[index] * (radius + 1);
            for (int row = 1; row <= radius; row++)
            {
                int offset = Math.Min(row, height - 1) * stride;
                for (int index = 0; index < stride; index++) sums[index] += source[offset + index];
            }
            for (int row = 0; row < height; row++)
            {
                int offset = row * stride;
                int add = Math.Min(row + radius + 1, height - 1) * stride, remove = Math.Max(row - radius, 0) * stride;
                for (int index = 0; index < stride; index++)
                {
                    target[offset + index] = (byte)((sums[index] + half) / count);
                    sums[index] += source[add + index] - source[remove + index];
                }
            }
        }
        finally { ArrayPool<int>.Shared.Return(sums); }
    }
}
