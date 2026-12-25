using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;

namespace Slightshot.Core;

public enum Nv12Matrix { Bt709 = 1, Bt601 = 2 }

// Native top-down NV12 planes → opaque full-range BGRA. Consume the validated
// native spans while locked, without copying/allocating another source frame.
public static class Nv12ToBgra
{
    private const int ParallelPixelThreshold = 262_144;

    public static bool IsSimdSupported => (Avx2.IsSupported && Ssse3.IsSupported) || AdvSimd.Arm64.IsSupported;

    public static void Convert(ReadOnlySpan<byte> luma, ReadOnlySpan<byte> chroma, Span<byte> output, int width, int height,
        int stride, Nv12Matrix matrix, bool fullRange) => Convert(luma, chroma, output, width, height, stride, matrix, fullRange, true);

    internal static unsafe void Convert(ReadOnlySpan<byte> luma, ReadOnlySpan<byte> chroma, Span<byte> output, int width, int height,
        int stride, Nv12Matrix matrix, bool fullRange, bool vectorized)
    {
        if (width <= 0 || height <= 0 || (width & 1) != 0 || (height & 1) != 0 || stride < width) throw new ArgumentOutOfRangeException(nameof(width));
        if (luma.Length < checked((height - 1) * stride + width) || chroma.Length < checked((height / 2 - 1) * stride + width)
            || output.Length < checked(width * height * 4)) throw new ArgumentException("NV12 planes do not match the visible conversion dimensions.");
        if (luma.Overlaps(output) || chroma.Overlaps(output)) throw new ArgumentException("Source planes and output pixels must have distinct storage.");
        var coefficients = (matrix, fullRange) switch
        {
            (Nv12Matrix.Bt709, false) => new Coefficients(76309, 117489, 13975, 34925, 138438, 16),
            (Nv12Matrix.Bt709, true) => new Coefficients(65536, 103206, 12276, 30679, 121609, 0),
            (Nv12Matrix.Bt601, false) => new Coefficients(76309, 104597, 25675, 53279, 132201, 16),
            (Nv12Matrix.Bt601, true) => new Coefficients(65536, 91881, 22553, 46802, 116130, 0),
            _ => throw new ArgumentOutOfRangeException(nameof(matrix))
        };

        fixed (byte* lumaPtr = &MemoryMarshal.GetReference(luma))
        fixed (byte* chromaPtr = &MemoryMarshal.GetReference(chroma))
        fixed (byte* outputPtr = &MemoryMarshal.GetReference(output))
        {
            byte* yPlane = lumaPtr;
            byte* uvPlane = chromaPtr;
            uint* dstPixels = (uint*)outputPtr;
            int area = checked(width * height);
            int rowPairs = height / 2;
            int threads = area >= ParallelPixelThreshold ? Math.Min(Environment.ProcessorCount, rowPairs / 16) : 1;
            if (threads <= 1)
            {
                ConvertRange(yPlane, uvPlane, dstPixels, width, stride, 0, height, coefficients, vectorized);
                return;
            }
            ConvertParallel(yPlane, uvPlane, dstPixels, width, height, stride, threads, coefficients, vectorized);
        }
    }

    private static unsafe void ConvertParallel(byte* yPlane, byte* uvPlane, uint* dstPixels, int width, int height, int stride,
        int threads, Coefficients coefficients, bool vectorized)
    {
        int rowPairs = height / 2;
        int pairsPerBand = (rowPairs + threads - 1) / threads;
        Parallel.For(0, threads, band =>
        {
            int startRow = band * pairsPerBand * 2;
            int endRow = Math.Min(height, startRow + pairsPerBand * 2);
            if (startRow < endRow)
                ConvertRange(yPlane, uvPlane, dstPixels, width, stride, startRow, endRow, coefficients, vectorized);
        });
    }

    private static unsafe void ConvertRange(byte* luma, byte* chroma, uint* pixels, int width, int stride,
        int startRow, int endRow, Coefficients coefficients, bool vectorized)
    {
        var uShuffle = Vector128.Create((byte)0, 0, 2, 2, 4, 4, 6, 6, 128, 128, 128, 128, 128, 128, 128, 128);
        var vShuffle = Vector128.Create((byte)1, 1, 3, 3, 5, 5, 7, 7, 128, 128, 128, 128, 128, 128, 128, 128);
        bool useAvx2 = vectorized && Avx2.IsSupported && Ssse3.IsSupported;
        bool useNeon = vectorized && !useAvx2 && AdvSimd.Arm64.IsSupported;

        for (int row = startRow; row < endRow; row += 2)
        {
            int top = row * stride, bottom = top + stride, uv = row / 2 * stride, outputTop = row * width, x = 0;
            if (useAvx2)
            {
                for (; x <= width - 8; x += 8)
                {
                    var packed = Vector128.Create(BinaryPrimitives.ReadUInt64LittleEndian(new ReadOnlySpan<byte>(chroma + uv + x, 8)), 0UL).AsByte();
                    var u = Avx2.Subtract(Avx2.ConvertToVector256Int32(Ssse3.Shuffle(packed, uShuffle)), Vector256.Create(128));
                    var v = Avx2.Subtract(Avx2.ConvertToVector256Int32(Ssse3.Shuffle(packed, vShuffle)), Vector256.Create(128));
                    var red = Avx2.MultiplyLow(v, Vector256.Create(coefficients.RedV));
                    var green = Avx2.Subtract(Vector256<int>.Zero, Avx2.Add(Avx2.MultiplyLow(u, Vector256.Create(coefficients.GreenU)), Avx2.MultiplyLow(v, Vector256.Create(coefficients.GreenV))));
                    var blue = Avx2.MultiplyLow(u, Vector256.Create(coefficients.BlueU));
                    WriteVectorAvx2(luma + top + x, pixels + outputTop + x, coefficients, red, green, blue);
                    WriteVectorAvx2(luma + bottom + x, pixels + outputTop + width + x, coefficients, red, green, blue);
                }
            }
            else if (useNeon)
            {
                var bias128 = Vector128.Create(128);
                var cRedV = Vector128.Create(coefficients.RedV);
                var cGreenU = Vector128.Create(coefficients.GreenU);
                var cGreenV = Vector128.Create(coefficients.GreenV);
                var cBlueU = Vector128.Create(coefficients.BlueU);
                for (; x <= width - 8; x += 8)
                {
                    ulong packedUv = Unsafe.ReadUnaligned<ulong>(chroma + uv + x);
                    var packed = Vector128.CreateScalarUnsafe(packedUv).AsByte();
                    var uBytes = AdvSimd.Arm64.UnzipEven(packed, packed);
                    var vBytes = AdvSimd.Arm64.UnzipOdd(packed, packed);
                    var uDup = AdvSimd.Arm64.ZipLow(uBytes, uBytes);
                    var vDup = AdvSimd.Arm64.ZipLow(vBytes, vBytes);

                    var u16 = AdvSimd.ZeroExtendWideningLower(uDup.GetLower());
                    var v16 = AdvSimd.ZeroExtendWideningLower(vDup.GetLower());
                    var uLo = AdvSimd.Subtract(AdvSimd.ZeroExtendWideningLower(u16.GetLower()).AsInt32(), bias128);
                    var uHi = AdvSimd.Subtract(AdvSimd.ZeroExtendWideningUpper(u16).AsInt32(), bias128);
                    var vLo = AdvSimd.Subtract(AdvSimd.ZeroExtendWideningLower(v16.GetLower()).AsInt32(), bias128);
                    var vHi = AdvSimd.Subtract(AdvSimd.ZeroExtendWideningUpper(v16).AsInt32(), bias128);

                    var redLo = AdvSimd.Multiply(vLo, cRedV);
                    var redHi = AdvSimd.Multiply(vHi, cRedV);
                    var greenLo = AdvSimd.Negate(AdvSimd.MultiplyAdd(AdvSimd.Multiply(uLo, cGreenU), vLo, cGreenV));
                    var greenHi = AdvSimd.Negate(AdvSimd.MultiplyAdd(AdvSimd.Multiply(uHi, cGreenU), vHi, cGreenV));
                    var blueLo = AdvSimd.Multiply(uLo, cBlueU);
                    var blueHi = AdvSimd.Multiply(uHi, cBlueU);

                    WriteVectorNeon8(luma + top + x, pixels + outputTop + x, coefficients, redLo, redHi, greenLo, greenHi, blueLo, blueHi);
                    WriteVectorNeon8(luma + bottom + x, pixels + outputTop + width + x, coefficients, redLo, redHi, greenLo, greenHi, blueLo, blueHi);
                }
            }
            for (; x < width; x += 2)
            {
                int u = chroma[uv + x] - 128, v = chroma[uv + x + 1] - 128;
                int red = v * coefficients.RedV, green = -u * coefficients.GreenU - v * coefficients.GreenV, blue = u * coefficients.BlueU;
                pixels[outputTop + x] = Pixel(luma[top + x], coefficients, red, green, blue);
                pixels[outputTop + x + 1] = Pixel(luma[top + x + 1], coefficients, red, green, blue);
                pixels[outputTop + width + x] = Pixel(luma[bottom + x], coefficients, red, green, blue);
                pixels[outputTop + width + x + 1] = Pixel(luma[bottom + x + 1], coefficients, red, green, blue);
            }
        }
    }

    private readonly record struct Coefficients(int Luma, int RedV, int GreenU, int GreenV, int BlueU, int Offset);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint Pixel(byte y, Coefficients coefficients, int red, int green, int blue)
    {
        int luma = (y - coefficients.Offset) * coefficients.Luma + 32768;
        return 0xff000000u | ((uint)Math.Clamp((luma + red) >> 16, 0, 255) << 16)
            | ((uint)Math.Clamp((luma + green) >> 16, 0, 255) << 8) | (uint)Math.Clamp((luma + blue) >> 16, 0, 255);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static unsafe void WriteVectorAvx2(byte* luma, uint* output, Coefficients coefficients,
        Vector256<int> red, Vector256<int> green, Vector256<int> blue)
    {
        var y = Avx2.ConvertToVector256Int32(Vector128.Create(BinaryPrimitives.ReadUInt64LittleEndian(new ReadOnlySpan<byte>(luma, 8)), 0UL).AsByte());
        var scaled = Avx2.Add(Avx2.MultiplyLow(Avx2.Subtract(y, Vector256.Create(coefficients.Offset)), Vector256.Create(coefficients.Luma)), Vector256.Create(32768));
        static Vector256<int> Channel(Vector256<int> value) => Avx2.Min(Avx2.Max(Avx2.ShiftRightArithmetic(value, 16), Vector256<int>.Zero), Vector256.Create(255));
        var r = Channel(Avx2.Add(scaled, red)); var g = Channel(Avx2.Add(scaled, green)); var b = Channel(Avx2.Add(scaled, blue));
        var packed = Avx2.Or(Avx2.Or(Avx2.ShiftLeftLogical(r, 16), Avx2.ShiftLeftLogical(g, 8)), Avx2.Or(b, Vector256.Create(unchecked((int)0xff000000))));
        packed.AsUInt32().Store(output);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static unsafe void WriteVectorNeon8(byte* luma, uint* output, Coefficients coefficients,
        Vector128<int> redLo, Vector128<int> redHi, Vector128<int> greenLo, Vector128<int> greenHi, Vector128<int> blueLo, Vector128<int> blueHi)
    {
        var yBytes = Vector128.CreateScalarUnsafe(Unsafe.ReadUnaligned<ulong>(luma)).AsByte();
        var y16 = AdvSimd.ZeroExtendWideningLower(yBytes.GetLower());
        var yLo = AdvSimd.ZeroExtendWideningLower(y16.GetLower()).AsInt32();
        var yHi = AdvSimd.ZeroExtendWideningUpper(y16).AsInt32();
        var offset = Vector128.Create(coefficients.Offset);
        var scale = Vector128.Create(coefficients.Luma);
        var round = Vector128.Create(32768);
        WriteNeon4(AdvSimd.MultiplyAdd(round, AdvSimd.Subtract(yLo, offset), scale), redLo, greenLo, blueLo, output);
        WriteNeon4(AdvSimd.MultiplyAdd(round, AdvSimd.Subtract(yHi, offset), scale), redHi, greenHi, blueHi, output + 4);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static unsafe void WriteNeon4(Vector128<int> scaled, Vector128<int> red, Vector128<int> green, Vector128<int> blue, uint* output)
    {
        static Vector128<int> Channel(Vector128<int> value) => AdvSimd.Min(AdvSimd.Max(AdvSimd.ShiftRightArithmetic(value, 16), Vector128<int>.Zero), Vector128.Create(255));
        var r = Channel(AdvSimd.Add(scaled, red));
        var g = Channel(AdvSimd.Add(scaled, green));
        var b = Channel(AdvSimd.Add(scaled, blue));
        var packed = AdvSimd.Or(
            AdvSimd.Or(Vector128.ShiftLeft(r, 16), Vector128.ShiftLeft(g, 8)),
            AdvSimd.Or(b, Vector128.Create(unchecked((int)0xff000000))));
        packed.AsUInt32().Store(output);
    }
}
