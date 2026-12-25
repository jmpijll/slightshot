namespace Slightshot.Core;

// Fixed-size bilinear mapping, shared by all frames of a downscaled export.
// Source annotations are composited before this final image-size conversion.
public sealed class BgraResizer
{
    private readonly int sourceWidth, sourceHeight, width, height;
    private readonly int[] firstOffset, secondOffset, xWeight;
    private readonly int[] rowFirst, rowSecond, yWeight;

    public BgraResizer(int sourceWidth, int sourceHeight, int width, int height)
    {
        if (Math.Min(Math.Min(sourceWidth, sourceHeight), Math.Min(width, height)) <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        this.sourceWidth = sourceWidth; this.sourceHeight = sourceHeight; this.width = width; this.height = height;
        firstOffset = new int[width]; secondOffset = new int[width]; xWeight = new int[width];
        for (int x = 0; x < width; x++)
        {
            double position = Math.Clamp((x + .5) * sourceWidth / width - .5, 0, sourceWidth - 1);
            int first = (int)position;
            firstOffset[x] = first * 4;
            secondOffset[x] = Math.Min(first + 1, sourceWidth - 1) * 4;
            xWeight[x] = (int)Math.Round((position - first) * 256);
        }
        rowFirst = new int[height]; rowSecond = new int[height]; yWeight = new int[height];
        int sourceStride = checked(sourceWidth * 4);
        for (int y = 0; y < height; y++)
        {
            double position = Math.Clamp((y + .5) * sourceHeight / height - .5, 0, sourceHeight - 1);
            int row = (int)position;
            rowFirst[y] = row * sourceStride;
            rowSecond[y] = Math.Min(row + 1, sourceHeight - 1) * sourceStride;
            yWeight[y] = (int)Math.Round((position - row) * 256);
        }
    }

    public void Resize(ReadOnlySpan<byte> source, Span<byte> output)
    {
        if (source.Length < checked(sourceWidth * sourceHeight * 4) || output.Length < checked(width * height * 4))
            throw new ArgumentException("Pixel buffers do not match the resize dimensions.");
        int dstStride = width * 4;
        for (int y = 0; y < height; y++)
        {
            int r0 = rowFirst[y], r1 = rowSecond[y], wy = yWeight[y], wyInv = 256 - wy;
            int dstRow = y * dstStride;
            for (int x = 0; x < width; x++)
            {
                int fx = xWeight[x], fxInv = 256 - fx;
                int a = r0 + firstOffset[x], b = r0 + secondOffset[x];
                int c = r1 + firstOffset[x], d = r1 + secondOffset[x];
                int target = dstRow + x * 4;

                int top0 = source[a] * fxInv + source[b] * fx;
                int bot0 = source[c] * fxInv + source[d] * fx;
                output[target] = (byte)((top0 * wyInv + bot0 * wy + 32768) >> 16);

                int top1 = source[a + 1] * fxInv + source[b + 1] * fx;
                int bot1 = source[c + 1] * fxInv + source[d + 1] * fx;
                output[target + 1] = (byte)((top1 * wyInv + bot1 * wy + 32768) >> 16);

                int top2 = source[a + 2] * fxInv + source[b + 2] * fx;
                int bot2 = source[c + 2] * fxInv + source[d + 2] * fx;
                output[target + 2] = (byte)((top2 * wyInv + bot2 * wy + 32768) >> 16);

                int top3 = source[a + 3] * fxInv + source[b + 3] * fx;
                int bot3 = source[c + 3] * fxInv + source[d + 3] * fx;
                output[target + 3] = (byte)((top3 * wyInv + bot3 * wy + 32768) >> 16);
            }
        }
    }
}
