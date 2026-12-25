using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;

namespace Slightshot.Core;

// Full-range opaque BGRA → limited-range BT.709 NV12. The top-down Y plane
// is followed by U,V pairs averaged over each 2×2 source block. Fixed-point
// coefficients follow the Microsoft 8-bit YUV conversion equations.
public static class BgraToNv12
{
    private const int ParallelPixelThreshold = 262_144;

    public static bool IsSimdSupported => (Avx2.IsSupported && Sse41.IsSupported) || AdvSimd.Arm64.IsSupported;

    public static void Convert(ReadOnlySpan<byte> source, Span<byte> output, int width, int height) => Convert(source, output, width, height, true);

    internal static unsafe void Convert(ReadOnlySpan<byte> source, Span<byte> output, int width, int height, bool vectorized)
    {
        if (width <= 0 || height <= 0 || (width & 1) != 0 || (height & 1) != 0) throw new ArgumentOutOfRangeException(nameof(width));
        int area = checked(width * height);
        if (source.Length < checked(area * 4) || output.Length < checked(area + area / 2)) throw new ArgumentException("Pixel buffers do not match the conversion dimensions.");
        if (source.Overlaps(output)) throw new ArgumentException("Source and output buffers must not overlap.");

        fixed (byte* srcBytes = &MemoryMarshal.GetReference(source))
        fixed (byte* dstBytes = &MemoryMarshal.GetReference(output))
        {
            uint* pixels = (uint*)srcBytes;
            byte* dst = dstBytes;
            int rowPairs = height / 2;
            int threads = area >= ParallelPixelThreshold ? Math.Min(Environment.ProcessorCount, rowPairs / 16) : 1;
            if (threads <= 1)
            {
                ConvertRange(pixels, dst, width, area, 0, height, vectorized);
                return;
            }
            ConvertParallel(pixels, dst, width, height, area, threads, vectorized);
        }
    }

    private static unsafe void ConvertParallel(uint* pixels, byte* dst, int width, int height, int area, int threads, bool vectorized)
    {
        int rowPairs = height / 2;
        int pairsPerBand = (rowPairs + threads - 1) / threads;
        Parallel.For(0, threads, band =>
        {
            int startRow = band * pairsPerBand * 2;
            int endRow = Math.Min(height, startRow + pairsPerBand * 2);
            if (startRow < endRow)
                ConvertRange(pixels, dst, width, area, startRow, endRow, vectorized);
        });
    }

    private static unsafe void ConvertRange(uint* pixels, byte* output, int width, int area, int startRow, int endRow, bool vectorized)
    {
        var mask256 = Vector256.Create(255u);
        var mask128 = Vector128.Create(255u);
        bool useAvx2 = vectorized && Avx2.IsSupported && Sse41.IsSupported;
        bool useNeon = vectorized && !useAvx2 && AdvSimd.Arm64.IsSupported;

        for (int y = startRow; y < endRow; y += 2)
        {
            int top = y * width, bottom = top + width, chroma = area + y / 2 * width, x = 0;
            if (useAvx2)
            {
                for (; x <= width - 8; x += 8)
                {
                    var a = Vector256.Load(pixels + top + x);
                    var b = Vector256.Load(pixels + bottom + x);
                    WriteLumaAvx2(a, output + top + x);
                    WriteLumaAvx2(b, output + bottom + x);
                    var red = SumBlocksAvx2(Avx2.And(Avx2.ShiftRightLogical(a, 16), mask256), Avx2.And(Avx2.ShiftRightLogical(b, 16), mask256));
                    var green = SumBlocksAvx2(Avx2.And(Avx2.ShiftRightLogical(a, 8), mask256), Avx2.And(Avx2.ShiftRightLogical(b, 8), mask256));
                    var blue = SumBlocksAvx2(Avx2.And(a, mask256), Avx2.And(b, mask256));
                    var u = ChromaSse(red, green, blue, -6596, -22189, 28784);
                    var v = ChromaSse(red, green, blue, 28784, -26145, -2639);
                    var uv = Sse2.UnpackLow(Sse2.PackSignedSaturate(u, Vector128<int>.Zero), Sse2.PackSignedSaturate(v, Vector128<int>.Zero));
                    var bytes = Sse2.PackUnsignedSaturate(uv, Vector128<short>.Zero);
                    Unsafe.WriteUnaligned(output + chroma + x, bytes.AsUInt64().GetElement(0));
                }
            }
            else if (useNeon)
            {
                for (; x <= width - 8; x += 8)
                {
                    var a0 = Vector128.Load(pixels + top + x);
                    var a1 = Vector128.Load(pixels + top + x + 4);
                    var b0 = Vector128.Load(pixels + bottom + x);
                    var b1 = Vector128.Load(pixels + bottom + x + 4);
                    WriteLumaNeon(a0, a1, output + top + x);
                    WriteLumaNeon(b0, b1, output + bottom + x);

                    var r0 = AdvSimd.Add(AdvSimd.And(AdvSimd.ShiftRightLogical(a0, 16), mask128), AdvSimd.And(AdvSimd.ShiftRightLogical(b0, 16), mask128)).AsInt32();
                    var r1 = AdvSimd.Add(AdvSimd.And(AdvSimd.ShiftRightLogical(a1, 16), mask128), AdvSimd.And(AdvSimd.ShiftRightLogical(b1, 16), mask128)).AsInt32();
                    var red = AdvSimd.Arm64.AddPairwise(r0, r1);

                    var g0 = AdvSimd.Add(AdvSimd.And(AdvSimd.ShiftRightLogical(a0, 8), mask128), AdvSimd.And(AdvSimd.ShiftRightLogical(b0, 8), mask128)).AsInt32();
                    var g1 = AdvSimd.Add(AdvSimd.And(AdvSimd.ShiftRightLogical(a1, 8), mask128), AdvSimd.And(AdvSimd.ShiftRightLogical(b1, 8), mask128)).AsInt32();
                    var green = AdvSimd.Arm64.AddPairwise(g0, g1);

                    var bl0 = AdvSimd.Add(AdvSimd.And(a0, mask128), AdvSimd.And(b0, mask128)).AsInt32();
                    var bl1 = AdvSimd.Add(AdvSimd.And(a1, mask128), AdvSimd.And(b1, mask128)).AsInt32();
                    var blue = AdvSimd.Arm64.AddPairwise(bl0, bl1);

                    var u = ChromaNeon(red, green, blue, -6596, -22189, 28784);
                    var v = ChromaNeon(red, green, blue, 28784, -26145, -2639);
                    var uBytes = AdvSimd.ExtractNarrowingSaturateUnsignedLower(AdvSimd.ExtractNarrowingSaturateLower(u).ToVector128Unsafe());
                    var vBytes = AdvSimd.ExtractNarrowingSaturateUnsignedLower(AdvSimd.ExtractNarrowingSaturateLower(v).ToVector128Unsafe());
                    var uv = AdvSimd.Arm64.ZipLow(uBytes.ToVector128Unsafe(), vBytes.ToVector128Unsafe());
                    Unsafe.WriteUnaligned(output + chroma + x, uv.AsUInt64().GetElement(0));
                }
            }
            for (; x < width; x += 2)
            {
                uint a = pixels[top + x], b = pixels[top + x + 1], c = pixels[bottom + x], d = pixels[bottom + x + 1];
                output[top + x] = Luma(a); output[top + x + 1] = Luma(b);
                output[bottom + x] = Luma(c); output[bottom + x + 1] = Luma(d);
                int red = ChannelSum(a, b, c, d, 16), green = ChannelSum(a, b, c, d, 8), blue = ChannelSum(a, b, c, d, 0);
                output[chroma + x] = (byte)((-6596 * red - 22189 * green + 28784 * blue + 33685504) >> 18);
                output[chroma + x + 1] = (byte)((28784 * red - 26145 * green - 2639 * blue + 33685504) >> 18);
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int ChannelSum(uint a, uint b, uint c, uint d, int shift) => (int)(((a >> shift) & 255) + ((b >> shift) & 255) + ((c >> shift) & 255) + ((d >> shift) & 255));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static byte Luma(uint pixel) => (byte)((11966 * ((pixel >> 16) & 255) + 40254 * ((pixel >> 8) & 255) + 4064 * (pixel & 255) + 32768) / 65536 + 16);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<int> SumBlocksAvx2(Vector256<uint> a, Vector256<uint> b)
    {
        var sums = Avx2.HorizontalAdd(Avx2.Add(a, b).AsInt32(), Vector256<int>.Zero);
        return Sse2.UnpackLow(sums.GetLower().AsInt64(), sums.GetUpper().AsInt64()).AsInt32();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<int> ChromaSse(Vector128<int> r, Vector128<int> g, Vector128<int> b, int cr, int cg, int cb)
    {
        var sum = Sse2.Add(Sse2.Add(Sse41.MultiplyLow(r, Vector128.Create(cr)), Sse41.MultiplyLow(g, Vector128.Create(cg))), Sse41.MultiplyLow(b, Vector128.Create(cb)));
        return Sse2.ShiftRightArithmetic(Sse2.Add(sum, Vector128.Create(33685504)), 18);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static unsafe void WriteLumaAvx2(Vector256<uint> pixels, byte* output)
    {
        var mask = Vector256.Create(255u);
        var r = Avx2.And(Avx2.ShiftRightLogical(pixels, 16), mask).AsInt32();
        var g = Avx2.And(Avx2.ShiftRightLogical(pixels, 8), mask).AsInt32();
        var b = Avx2.And(pixels, mask).AsInt32();
        var sum = Avx2.Add(Avx2.Add(Avx2.MultiplyLow(r, Vector256.Create(11966)), Avx2.MultiplyLow(g, Vector256.Create(40254))), Avx2.MultiplyLow(b, Vector256.Create(4064)));
        var values = Avx2.Add(Avx2.ShiftRightLogical(Avx2.Add(sum, Vector256.Create(32768)).AsUInt32(), 16), Vector256.Create(16u)).AsInt32();
        var words = Sse2.PackSignedSaturate(values.GetLower(), values.GetUpper());
        Unsafe.WriteUnaligned(output, Sse2.PackUnsignedSaturate(words, Vector128<short>.Zero).AsUInt64().GetElement(0));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<int> ChromaNeon(Vector128<int> r, Vector128<int> g, Vector128<int> b, int cr, int cg, int cb)
    {
        var sum = AdvSimd.MultiplyAdd(Vector128.Create(33685504), r, Vector128.Create(cr));
        sum = AdvSimd.MultiplyAdd(sum, g, Vector128.Create(cg));
        sum = AdvSimd.MultiplyAdd(sum, b, Vector128.Create(cb));
        return AdvSimd.ShiftRightArithmetic(sum, 18);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<uint> LumaNeon4(Vector128<uint> pixels)
    {
        var mask = Vector128.Create(255u);
        var r = AdvSimd.And(AdvSimd.ShiftRightLogical(pixels, 16), mask);
        var g = AdvSimd.And(AdvSimd.ShiftRightLogical(pixels, 8), mask);
        var b = AdvSimd.And(pixels, mask);
        var sum = AdvSimd.MultiplyAdd(Vector128.Create(32768u), r, Vector128.Create(11966u));
        sum = AdvSimd.MultiplyAdd(sum, g, Vector128.Create(40254u));
        sum = AdvSimd.MultiplyAdd(sum, b, Vector128.Create(4064u));
        return AdvSimd.Add(AdvSimd.ShiftRightLogical(sum, 16), Vector128.Create(16u));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static unsafe void WriteLumaNeon(Vector128<uint> p0, Vector128<uint> p1, byte* output)
    {
        var l0 = LumaNeon4(p0);
        var l1 = LumaNeon4(p1);
        var w0 = AdvSimd.ExtractNarrowingLower(l0);
        var words = AdvSimd.ExtractNarrowingUpper(w0, l1);
        var bytes = AdvSimd.ExtractNarrowingLower(words);
        Unsafe.WriteUnaligned(output, bytes.AsUInt64().GetElement(0));
    }
}
