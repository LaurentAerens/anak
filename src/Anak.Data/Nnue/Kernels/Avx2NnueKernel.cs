using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace Anak.Data.Nnue.Kernels;

/// <summary>
/// AVX2 (+ optional AVX-VNNI) NNUE kernel overrides.
/// Inherited by <see cref="Avx512NnueKernel"/> for small 256-bit layers (DualHead L2 / Out).
/// </summary>
[SkipLocalsInit]
internal unsafe class Avx2NnueKernel : NnueKernelBase
{
    public override string Name => AvxVnni.IsSupported ? "AVX2+VNNI" : "AVX2";

    /// <summary>
    /// Pre-permutes SkipWeights and L1Weights in 32-byte blocks to match
    /// <see cref="Avx2.PackUnsignedSaturate(Vector256{short}, Vector256{short})"/> qword lane order
    /// (0, 2, 1, 3), eliminating all 32 runtime Permute4x64 instructions in ComputePairwiseAndSkip.
    /// </summary>
    public override void PrepareDualHeadBucket(ref NnueWeights.DualHeadBucket bucket, int hiddenDim)
    {
        if (hiddenDim < 128 || (hiddenDim & 127) != 0) return;

        ReadOnlySpan<int> map = [0, 2, 1, 3];
        int blocks = hiddenDim >> 5; // 32-byte blocks across both halves

        // Permute SkipWeights (4 qwords = 32 bytes per block)
        long* skip64 = (long*)bucket.SkipWeights;
        long* tmpSkip = stackalloc long[4];
        for (int blk = 0; blk < blocks; blk++)
        {
            long* dst = skip64 + (blk * 4);
            for (int q = 0; q < 4; q++) tmpSkip[q] = dst[map[q]];
            for (int q = 0; q < 4; q++) dst[q] = tmpSkip[q];
        }

        // Permute L1Weights (each qword = 2 uint32 chunks = 128 bytes of L1 weights; 4 qwords = 512 bytes per block)
        sbyte* tmpL1 = stackalloc sbyte[512];
        for (int blk = 0; blk < blocks; blk++)
        {
            sbyte* dst = bucket.L1Weights + ((nint)blk * 512);
            for (int q = 0; q < 4; q++)
            {
                Buffer.MemoryCopy(dst + (map[q] * 128), tmpL1 + (q * 128), 128, 128);
            }
            Buffer.MemoryCopy(tmpL1, dst, 512, 512);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public override void AddFeature16(short* wPtr, short* acc, int dim)
    {
        int i = 0;
        if (dim >= 32)
        {
            for (; i <= dim - 32; i += 32)
            {
                (Vector256.Load(acc + i) + Vector256.Load(wPtr + i)).Store(acc + i);
                (Vector256.Load(acc + i + 16) + Vector256.Load(wPtr + i + 16)).Store(acc + i + 16);
            }
        }

        for (; i < dim; i++)
        {
            acc[i] += wPtr[i];
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public override void SubAddFeature16(short* wSub, short* wAdd, short* srcAcc, short* dstAcc, int dim)
    {
        nuint i = 0;
        nuint uDim = (nuint)dim;
        if (uDim >= 32)
        {
            for (; i <= uDim - 32; i += 32)
            {
                (Vector256.Load(srcAcc + i) - Vector256.Load(wSub + i) + Vector256.Load(wAdd + i)).Store(dstAcc + i);
                (Vector256.Load(srcAcc + i + 16) - Vector256.Load(wSub + i + 16) + Vector256.Load(wAdd + i + 16)).Store(dstAcc + i + 16);
            }
        }

        for (; i < uDim; i++)
        {
            dstAcc[i] = (short)(srcAcc[i] - wSub[i] + wAdd[i]);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public override void SubSubAddFeature16(short* wSub1, short* wSub2, short* wAdd, short* srcAcc, short* dstAcc, int dim)
    {
        nuint i = 0;
        nuint uDim = (nuint)dim;
        if (uDim >= 32)
        {
            for (; i <= uDim - 32; i += 32)
            {
                ((Vector256.Load(srcAcc + i) - Vector256.Load(wSub1 + i)) + (Vector256.Load(wAdd + i) - Vector256.Load(wSub2 + i))).Store(dstAcc + i);
                ((Vector256.Load(srcAcc + i + 16) - Vector256.Load(wSub1 + i + 16)) + (Vector256.Load(wAdd + i + 16) - Vector256.Load(wSub2 + i + 16))).Store(dstAcc + i + 16);
            }
        }

        for (; i < uDim; i++)
        {
            dstAcc[i] = (short)(srcAcc[i] - wSub1[i] - wSub2[i] + wAdd[i]);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public override void SubSubAddAddFeature16(short* wSub1, short* wSub2, short* wAdd1, short* wAdd2, short* srcAcc, short* dstAcc, int dim)
    {
        nuint i = 0;
        nuint uDim = (nuint)dim;
        if (uDim >= 32)
        {
            for (; i <= uDim - 32; i += 32)
            {
                ((Vector256.Load(srcAcc + i) + (Vector256.Load(wAdd1 + i) - Vector256.Load(wSub1 + i))) + (Vector256.Load(wAdd2 + i) - Vector256.Load(wSub2 + i))).Store(dstAcc + i);
                ((Vector256.Load(srcAcc + i + 16) + (Vector256.Load(wAdd1 + i + 16) - Vector256.Load(wSub1 + i + 16))) + (Vector256.Load(wAdd2 + i + 16) - Vector256.Load(wSub2 + i + 16))).Store(dstAcc + i + 16);
            }
        }

        for (; i < uDim; i++)
        {
            dstAcc[i] = (short)(srcAcc[i] - wSub1[i] - wSub2[i] + wAdd1[i] + wAdd2[i]);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public override void CopyAcc(short* src, short* dst, int dim)
    {
        nuint i = 0;
        nuint uDim = (nuint)dim;
        if (uDim >= 64)
        {
            for (; i <= uDim - 64; i += 64)
            {
                Vector256.Load(src + i).Store(dst + i);
                Vector256.Load(src + i + 16).Store(dst + i + 16);
                Vector256.Load(src + i + 32).Store(dst + i + 32);
                Vector256.Load(src + i + 48).Store(dst + i + 48);
            }
        }

        for (; i < uDim; i++)
        {
            dst[i] = src[i];
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public override void ApplyDiffAndDualStore(
        short* cachedAcc,
        short* dstAcc,
        short** addedPtrs,
        int addedCount,
        short** removedPtrs,
        int removedCount,
        int dim)
    {
        nuint i = 0;
        nuint uDim = (nuint)dim;
        if (uDim >= 128)
        {
            for (; i <= uDim - 128; i += 128)
            {
                Vector256<short> r0 = Vector256.Load(cachedAcc + i);
                Vector256<short> r1 = Vector256.Load(cachedAcc + i + 16);
                Vector256<short> r2 = Vector256.Load(cachedAcc + i + 32);
                Vector256<short> r3 = Vector256.Load(cachedAcc + i + 48);
                Vector256<short> r4 = Vector256.Load(cachedAcc + i + 64);
                Vector256<short> r5 = Vector256.Load(cachedAcc + i + 80);
                Vector256<short> r6 = Vector256.Load(cachedAcc + i + 96);
                Vector256<short> r7 = Vector256.Load(cachedAcc + i + 112);

                for (int a = 0; a < addedCount; a++)
                {
                    short* w = addedPtrs[a] + i;
                    r0 += Vector256.Load(w);
                    r1 += Vector256.Load(w + 16);
                    r2 += Vector256.Load(w + 32);
                    r3 += Vector256.Load(w + 48);
                    r4 += Vector256.Load(w + 64);
                    r5 += Vector256.Load(w + 80);
                    r6 += Vector256.Load(w + 96);
                    r7 += Vector256.Load(w + 112);
                }

                for (int r = 0; r < removedCount; r++)
                {
                    short* w = removedPtrs[r] + i;
                    r0 -= Vector256.Load(w);
                    r1 -= Vector256.Load(w + 16);
                    r2 -= Vector256.Load(w + 32);
                    r3 -= Vector256.Load(w + 48);
                    r4 -= Vector256.Load(w + 64);
                    r5 -= Vector256.Load(w + 80);
                    r6 -= Vector256.Load(w + 96);
                    r7 -= Vector256.Load(w + 112);
                }

                r0.Store(cachedAcc + i);
                r1.Store(cachedAcc + i + 16);
                r2.Store(cachedAcc + i + 32);
                r3.Store(cachedAcc + i + 48);
                r4.Store(cachedAcc + i + 64);
                r5.Store(cachedAcc + i + 80);
                r6.Store(cachedAcc + i + 96);
                r7.Store(cachedAcc + i + 112);

                r0.Store(dstAcc + i);
                r1.Store(dstAcc + i + 16);
                r2.Store(dstAcc + i + 32);
                r3.Store(dstAcc + i + 48);
                r4.Store(dstAcc + i + 64);
                r5.Store(dstAcc + i + 80);
                r6.Store(dstAcc + i + 96);
                r7.Store(dstAcc + i + 112);
            }
        }

        for (; i < uDim; i++)
        {
            int val = cachedAcc[i];
            for (int a = 0; a < addedCount; a++) val += addedPtrs[a][i];
            for (int r = 0; r < removedCount; r++) val -= removedPtrs[r][i];
            short res = (short)val;
            cachedAcc[i] = res;
            dstAcc[i] = res;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public override void AccumulateFeatures16(
        short* biases,
        short* dstAcc,
        short** featurePtrs,
        int count,
        int dim)
    {
        nuint i = 0;
        nuint uDim = (nuint)dim;
        if (uDim >= 128)
        {
            for (; i <= uDim - 128; i += 128)
            {
                Vector256<short> r0 = Vector256.Load(biases + i);
                Vector256<short> r1 = Vector256.Load(biases + i + 16);
                Vector256<short> r2 = Vector256.Load(biases + i + 32);
                Vector256<short> r3 = Vector256.Load(biases + i + 48);
                Vector256<short> r4 = Vector256.Load(biases + i + 64);
                Vector256<short> r5 = Vector256.Load(biases + i + 80);
                Vector256<short> r6 = Vector256.Load(biases + i + 96);
                Vector256<short> r7 = Vector256.Load(biases + i + 112);

                for (int f = 0; f < count; f++)
                {
                    short* w = featurePtrs[f] + i;
                    r0 += Vector256.Load(w);
                    r1 += Vector256.Load(w + 16);
                    r2 += Vector256.Load(w + 32);
                    r3 += Vector256.Load(w + 48);
                    r4 += Vector256.Load(w + 64);
                    r5 += Vector256.Load(w + 80);
                    r6 += Vector256.Load(w + 96);
                    r7 += Vector256.Load(w + 112);
                }

                r0.Store(dstAcc + i);
                r1.Store(dstAcc + i + 16);
                r2.Store(dstAcc + i + 32);
                r3.Store(dstAcc + i + 48);
                r4.Store(dstAcc + i + 64);
                r5.Store(dstAcc + i + 80);
                r6.Store(dstAcc + i + 96);
                r7.Store(dstAcc + i + 112);
            }
        }

        for (; i < uDim; i++)
        {
            int val = biases[i];
            for (int f = 0; f < count; f++) val += featurePtrs[f][i];
            dstAcc[i] = (short)val;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public override long DotPairwiseDualV2(short* ourAcc, short* theirAcc, short* outW, int halfDim)
    {
        short* ourB = ourAcc + halfDim;
        short* theirB = theirAcc + halfDim;
        short* wTheir = outW + halfDim;
        long total = 0;
        nuint i = 0;
        nuint uHalf = (nuint)halfDim;

        if (uHalf >= 64)
        {
            Vector256<short> vZero = Vector256<short>.Zero;
            Vector256<short> vMax = Vector256.Create(NnueConstants.V2QA);
            Vector256<int> sum0 = Vector256<int>.Zero;
            Vector256<int> sum1 = Vector256<int>.Zero;
            Vector256<int> sum2 = Vector256<int>.Zero;
            Vector256<int> sum3 = Vector256<int>.Zero;

            nuint limit = uHalf & ~(nuint)63;
            if (AvxVnni.IsSupported)
            {
                for (nuint j = 0; j < limit; j += 64)
                {
                    Vector256<short> a0 = Vector256.Min(Vector256.Max(Vector256.Load(ourAcc + j), vZero), vMax);
                    Vector256<short> b0 = Vector256.Min(Vector256.Max(Vector256.Load(ourB + j), vZero), vMax);
                    Vector256<short> a1 = Vector256.Min(Vector256.Max(Vector256.Load(ourAcc + j + 16), vZero), vMax);
                    Vector256<short> b1 = Vector256.Min(Vector256.Max(Vector256.Load(ourB + j + 16), vZero), vMax);
                    Vector256<short> a2 = Vector256.Min(Vector256.Max(Vector256.Load(ourAcc + j + 32), vZero), vMax);
                    Vector256<short> b2 = Vector256.Min(Vector256.Max(Vector256.Load(ourB + j + 32), vZero), vMax);
                    Vector256<short> a3 = Vector256.Min(Vector256.Max(Vector256.Load(ourAcc + j + 48), vZero), vMax);
                    Vector256<short> b3 = Vector256.Min(Vector256.Max(Vector256.Load(ourB + j + 48), vZero), vMax);

                    sum0 = AvxVnni.MultiplyWideningAndAdd(sum0, Avx2.MultiplyLow(a0, Vector256.Load(outW + j)), b0);
                    sum1 = AvxVnni.MultiplyWideningAndAdd(sum1, Avx2.MultiplyLow(a1, Vector256.Load(outW + j + 16)), b1);
                    sum2 = AvxVnni.MultiplyWideningAndAdd(sum2, Avx2.MultiplyLow(a2, Vector256.Load(outW + j + 32)), b2);
                    sum3 = AvxVnni.MultiplyWideningAndAdd(sum3, Avx2.MultiplyLow(a3, Vector256.Load(outW + j + 48)), b3);
                }

                for (nuint j = 0; j < limit; j += 64)
                {
                    Vector256<short> a0 = Vector256.Min(Vector256.Max(Vector256.Load(theirAcc + j), vZero), vMax);
                    Vector256<short> b0 = Vector256.Min(Vector256.Max(Vector256.Load(theirB + j), vZero), vMax);
                    Vector256<short> a1 = Vector256.Min(Vector256.Max(Vector256.Load(theirAcc + j + 16), vZero), vMax);
                    Vector256<short> b1 = Vector256.Min(Vector256.Max(Vector256.Load(theirB + j + 16), vZero), vMax);
                    Vector256<short> a2 = Vector256.Min(Vector256.Max(Vector256.Load(theirAcc + j + 32), vZero), vMax);
                    Vector256<short> b2 = Vector256.Min(Vector256.Max(Vector256.Load(theirB + j + 32), vZero), vMax);
                    Vector256<short> a3 = Vector256.Min(Vector256.Max(Vector256.Load(theirAcc + j + 48), vZero), vMax);
                    Vector256<short> b3 = Vector256.Min(Vector256.Max(Vector256.Load(theirB + j + 48), vZero), vMax);

                    sum0 = AvxVnni.MultiplyWideningAndAdd(sum0, Avx2.MultiplyLow(a0, Vector256.Load(wTheir + j)), b0);
                    sum1 = AvxVnni.MultiplyWideningAndAdd(sum1, Avx2.MultiplyLow(a1, Vector256.Load(wTheir + j + 16)), b1);
                    sum2 = AvxVnni.MultiplyWideningAndAdd(sum2, Avx2.MultiplyLow(a2, Vector256.Load(wTheir + j + 32)), b2);
                    sum3 = AvxVnni.MultiplyWideningAndAdd(sum3, Avx2.MultiplyLow(a3, Vector256.Load(wTheir + j + 48)), b3);
                }
            }
            else
            {
                for (nuint j = 0; j < limit; j += 64)
                {
                    Vector256<short> a0 = Vector256.Min(Vector256.Max(Vector256.Load(ourAcc + j), vZero), vMax);
                    Vector256<short> b0 = Vector256.Min(Vector256.Max(Vector256.Load(ourB + j), vZero), vMax);
                    Vector256<short> a1 = Vector256.Min(Vector256.Max(Vector256.Load(ourAcc + j + 16), vZero), vMax);
                    Vector256<short> b1 = Vector256.Min(Vector256.Max(Vector256.Load(ourB + j + 16), vZero), vMax);
                    Vector256<short> a2 = Vector256.Min(Vector256.Max(Vector256.Load(ourAcc + j + 32), vZero), vMax);
                    Vector256<short> b2 = Vector256.Min(Vector256.Max(Vector256.Load(ourB + j + 32), vZero), vMax);
                    Vector256<short> a3 = Vector256.Min(Vector256.Max(Vector256.Load(ourAcc + j + 48), vZero), vMax);
                    Vector256<short> b3 = Vector256.Min(Vector256.Max(Vector256.Load(ourB + j + 48), vZero), vMax);

                    sum0 += Avx2.MultiplyAddAdjacent(Avx2.MultiplyLow(a0, Vector256.Load(outW + j)), b0);
                    sum1 += Avx2.MultiplyAddAdjacent(Avx2.MultiplyLow(a1, Vector256.Load(outW + j + 16)), b1);
                    sum2 += Avx2.MultiplyAddAdjacent(Avx2.MultiplyLow(a2, Vector256.Load(outW + j + 32)), b2);
                    sum3 += Avx2.MultiplyAddAdjacent(Avx2.MultiplyLow(a3, Vector256.Load(outW + j + 48)), b3);
                }

                for (nuint j = 0; j < limit; j += 64)
                {
                    Vector256<short> a0 = Vector256.Min(Vector256.Max(Vector256.Load(theirAcc + j), vZero), vMax);
                    Vector256<short> b0 = Vector256.Min(Vector256.Max(Vector256.Load(theirB + j), vZero), vMax);
                    Vector256<short> a1 = Vector256.Min(Vector256.Max(Vector256.Load(theirAcc + j + 16), vZero), vMax);
                    Vector256<short> b1 = Vector256.Min(Vector256.Max(Vector256.Load(theirB + j + 16), vZero), vMax);
                    Vector256<short> a2 = Vector256.Min(Vector256.Max(Vector256.Load(theirAcc + j + 32), vZero), vMax);
                    Vector256<short> b2 = Vector256.Min(Vector256.Max(Vector256.Load(theirB + j + 32), vZero), vMax);
                    Vector256<short> a3 = Vector256.Min(Vector256.Max(Vector256.Load(theirAcc + j + 48), vZero), vMax);
                    Vector256<short> b3 = Vector256.Min(Vector256.Max(Vector256.Load(theirB + j + 48), vZero), vMax);

                    sum0 += Avx2.MultiplyAddAdjacent(Avx2.MultiplyLow(a0, Vector256.Load(wTheir + j)), b0);
                    sum1 += Avx2.MultiplyAddAdjacent(Avx2.MultiplyLow(a1, Vector256.Load(wTheir + j + 16)), b1);
                    sum2 += Avx2.MultiplyAddAdjacent(Avx2.MultiplyLow(a2, Vector256.Load(wTheir + j + 32)), b2);
                    sum3 += Avx2.MultiplyAddAdjacent(Avx2.MultiplyLow(a3, Vector256.Load(wTheir + j + 48)), b3);
                }
            }

            i = limit;
            if (uHalf <= 512)
            {
                (Vector256<long> lo, Vector256<long> hi) = Vector256.Widen((sum0 + sum1) + (sum2 + sum3));
                total = Vector256.Sum(lo + hi);
            }
            else
            {
                (Vector256<long> lo0, Vector256<long> hi0) = Vector256.Widen(sum0);
                (Vector256<long> lo1, Vector256<long> hi1) = Vector256.Widen(sum1);
                (Vector256<long> lo2, Vector256<long> hi2) = Vector256.Widen(sum2);
                (Vector256<long> lo3, Vector256<long> hi3) = Vector256.Widen(sum3);
                total = Vector256.Sum((lo0 + hi0) + (lo1 + hi1) + (lo2 + hi2) + (lo3 + hi3));
            }
        }

        for (; i < uHalf; i++)
        {
            int ova = Math.Clamp(ourAcc[i], (short)0, NnueConstants.V2QA);
            int ovb = Math.Clamp(ourB[i], (short)0, NnueConstants.V2QA);
            total += (long)(short)(ova * outW[i]) * ovb;

            int tva = Math.Clamp(theirAcc[i], (short)0, NnueConstants.V2QA);
            int tvb = Math.Clamp(theirB[i], (short)0, NnueConstants.V2QA);
            total += (long)(short)(tva * wTheir[i]) * tvb;
        }

        return total;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public override long DotScreluV2(short* acc, short* w, int dim)
    {
        long total = 0;
        int i = 0;

        if (dim >= 32)
        {
            Vector256<short> vZero = Vector256<short>.Zero;
            Vector256<short> vMax = Vector256.Create(NnueConstants.V2QA);
            Vector256<int> sum0 = Vector256<int>.Zero;
            Vector256<int> sum1 = Vector256<int>.Zero;

            for (; i <= dim - 32; i += 32)
            {
                Vector256<short> v0 = Vector256.Min(Vector256.Max(Vector256.Load(acc + i), vZero), vMax);
                Vector256<short> v1 = Vector256.Min(Vector256.Max(Vector256.Load(acc + i + 16), vZero), vMax);
                sum0 += Avx2.MultiplyAddAdjacent(Avx2.MultiplyLow(v0, Vector256.Load(w + i)), v0);
                sum1 += Avx2.MultiplyAddAdjacent(Avx2.MultiplyLow(v1, Vector256.Load(w + i + 16)), v1);
            }

            (Vector256<long> lo0, Vector256<long> hi0) = Vector256.Widen(sum0);
            (Vector256<long> lo1, Vector256<long> hi1) = Vector256.Widen(sum1);
            total = Vector256.Sum(lo0 + hi0 + lo1 + hi1);
        }

        for (; i < dim; i++)
        {
            int v = Math.Clamp(acc[i], (short)0, NnueConstants.V2QA);
            total += (long)(short)(v * w[i]) * v;
        }

        return total;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public override int ComputePairwiseAndSkip(short* ourAcc, short* theirAcc, int halfDim, sbyte* skipW, byte* pOut, ushort* nnzMasks)
    {
        short* ourB = ourAcc + halfDim;
        short* theirB = theirAcc + halfDim;
        byte* pTheir = pOut + halfDim;
        sbyte* skipTheir = skipW + halfDim;
        int total = 0;
        int i = 0;

        if (halfDim >= 64)
        {
            Vector256<short> vZero = Vector256<short>.Zero;
            Vector256<short> vMax = Vector256.Create(NnueConstants.V2QA);
            Vector256<short> vOne16 = Vector256.Create((short)1);
            Vector256<uint> vZeroU32 = Vector256<uint>.Zero;
            Vector256<int> vSum0 = Vector256<int>.Zero;
            Vector256<int> vSum1 = Vector256<int>.Zero;

            int halfMasks = halfDim >> 6;
            int limit = halfDim & ~63;
            for (int m = 0; i < limit; i += 64, m++)
            {
                uint oMask = 0, tMask = 0;
                for (int sub = 0; sub < 2; sub++)
                {
                    int idx = i + (sub * 32);
                    Vector256<short> oa0 = Vector256.Min(Vector256.Max(Vector256.Load(ourAcc + idx), vZero), vMax);
                    Vector256<short> ob0 = Vector256.Min(Vector256.Max(Vector256.Load(ourB + idx), vZero), vMax);
                    Vector256<short> oa1 = Vector256.Min(Vector256.Max(Vector256.Load(ourAcc + idx + 16), vZero), vMax);
                    Vector256<short> ob1 = Vector256.Min(Vector256.Max(Vector256.Load(ourB + idx + 16), vZero), vMax);

                    Vector256<short> op0 = Avx2.MultiplyHigh(oa0.AsUInt16(), Avx2.ShiftLeftLogical(ob0.AsUInt16(), 7)).AsInt16();
                    Vector256<short> op1 = Avx2.MultiplyHigh(oa1.AsUInt16(), Avx2.ShiftLeftLogical(ob1.AsUInt16(), 7)).AsInt16();
                    Vector256<byte> op = Avx2.PackUnsignedSaturate(op0, op1);
                    op.Store(pOut + idx);
                    oMask |= ((~Vector256.Equals(op.AsUInt32(), vZeroU32).ExtractMostSignificantBits()) & 0xFFu) << (sub * 8);

                    Vector256<sbyte> swO = Vector256.Load(skipW + idx);
                    if (AvxVnni.IsSupported)
                        vSum0 = AvxVnni.MultiplyWideningAndAdd(vSum0, op, swO);
                    else
                        vSum0 += Avx2.MultiplyAddAdjacent(Avx2.MultiplyAddAdjacent(op, swO), vOne16);

                    Vector256<short> ta0 = Vector256.Min(Vector256.Max(Vector256.Load(theirAcc + idx), vZero), vMax);
                    Vector256<short> tb0 = Vector256.Min(Vector256.Max(Vector256.Load(theirB + idx), vZero), vMax);
                    Vector256<short> ta1 = Vector256.Min(Vector256.Max(Vector256.Load(theirAcc + idx + 16), vZero), vMax);
                    Vector256<short> tb1 = Vector256.Min(Vector256.Max(Vector256.Load(theirB + idx + 16), vZero), vMax);

                    Vector256<short> tp0 = Avx2.MultiplyHigh(ta0.AsUInt16(), Avx2.ShiftLeftLogical(tb0.AsUInt16(), 7)).AsInt16();
                    Vector256<short> tp1 = Avx2.MultiplyHigh(ta1.AsUInt16(), Avx2.ShiftLeftLogical(tb1.AsUInt16(), 7)).AsInt16();
                    Vector256<byte> tp = Avx2.PackUnsignedSaturate(tp0, tp1);
                    tp.Store(pTheir + idx);
                    tMask |= ((~Vector256.Equals(tp.AsUInt32(), vZeroU32).ExtractMostSignificantBits()) & 0xFFu) << (sub * 8);

                    Vector256<sbyte> swT = Vector256.Load(skipTheir + idx);
                    if (AvxVnni.IsSupported)
                        vSum1 = AvxVnni.MultiplyWideningAndAdd(vSum1, tp, swT);
                    else
                        vSum1 += Avx2.MultiplyAddAdjacent(Avx2.MultiplyAddAdjacent(tp, swT), vOne16);
                }

                nnzMasks[m] = (ushort)oMask;
                nnzMasks[halfMasks + m] = (ushort)tMask;
            }

            total = Vector256.Sum(vSum0 + vSum1);
        }

        if (i < halfDim)
        {
            for (; i < halfDim; i++)
            {
                int oa = Math.Clamp(ourAcc[i], (short)0, NnueConstants.V2QA);
                int ob = Math.Clamp(ourB[i], (short)0, NnueConstants.V2QA);
                byte po = (byte)((oa * ob) >> 9);
                pOut[i] = po;
                total += po * skipW[i];

                int ta = Math.Clamp(theirAcc[i], (short)0, NnueConstants.V2QA);
                int tb = Math.Clamp(theirB[i], (short)0, NnueConstants.V2QA);
                byte pt = (byte)((ta * tb) >> 9);
                pTheir[i] = pt;
                total += pt * skipTheir[i];
            }

            ComputeNnzMasksScalar(pOut, halfDim, nnzMasks);
        }

        return total;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public override void ComputeDualHeadL1(byte* p, int dim, ushort* nnzMasks, sbyte* l1W, int* l1B, byte* l1Out)
    {
        int ulongCount = dim >> 8;
        ulong* nnz64 = (ulong*)nnzMasks;
        uint* p32 = (uint*)p;

        Vector256<int> acc0A = Vector256.Load(l1B);
        Vector256<int> acc1A = Vector256.Load(l1B + 8);
        Vector256<int> acc0B = Vector256<int>.Zero;
        Vector256<int> acc1B = Vector256<int>.Zero;

        if (AvxVnni.IsSupported)
        {
            for (int g = 0; g < ulongCount; g++)
            {
                ulong mask = nnz64[g];
                int baseChunk = g << 6;
                while ((mask & (mask - 1)) != 0)
                {
                    int b0 = BitOperations.TrailingZeroCount(mask);
                    mask &= mask - 1;
                    int b1 = BitOperations.TrailingZeroCount(mask);
                    mask &= mask - 1;

                    int c0 = baseChunk + b0;
                    int c1 = baseChunk + b1;
                    Vector256<byte> vIn0 = Vector256.Create(p32[c0]).AsByte();
                    Vector256<byte> vIn1 = Vector256.Create(p32[c1]).AsByte();
                    sbyte* wc0 = l1W + (c0 * 64);
                    sbyte* wc1 = l1W + (c1 * 64);
                    acc0A = AvxVnni.MultiplyWideningAndAdd(acc0A, vIn0, Vector256.Load(wc0));
                    acc1A = AvxVnni.MultiplyWideningAndAdd(acc1A, vIn0, Vector256.Load(wc0 + 32));
                    acc0B = AvxVnni.MultiplyWideningAndAdd(acc0B, vIn1, Vector256.Load(wc1));
                    acc1B = AvxVnni.MultiplyWideningAndAdd(acc1B, vIn1, Vector256.Load(wc1 + 32));
                }

                if (mask != 0)
                {
                    int c = baseChunk + BitOperations.TrailingZeroCount(mask);
                    Vector256<byte> vIn = Vector256.Create(p32[c]).AsByte();
                    sbyte* wc = l1W + (c * 64);
                    acc0A = AvxVnni.MultiplyWideningAndAdd(acc0A, vIn, Vector256.Load(wc));
                    acc1A = AvxVnni.MultiplyWideningAndAdd(acc1A, vIn, Vector256.Load(wc + 32));
                }
            }
        }
        else
        {
            Vector256<short> vOne16 = Vector256.Create((short)1);
            for (int g = 0; g < ulongCount; g++)
            {
                ulong mask = nnz64[g];
                int baseChunk = g << 6;
                while ((mask & (mask - 1)) != 0)
                {
                    int b0 = BitOperations.TrailingZeroCount(mask);
                    mask &= mask - 1;
                    int b1 = BitOperations.TrailingZeroCount(mask);
                    mask &= mask - 1;

                    int c0 = baseChunk + b0;
                    int c1 = baseChunk + b1;
                    Vector256<byte> vIn0 = Vector256.Create(p32[c0]).AsByte();
                    Vector256<byte> vIn1 = Vector256.Create(p32[c1]).AsByte();
                    sbyte* wc0 = l1W + (c0 * 64);
                    sbyte* wc1 = l1W + (c1 * 64);
                    acc0A += Avx2.MultiplyAddAdjacent(Avx2.MultiplyAddAdjacent(vIn0, Vector256.Load(wc0)), vOne16);
                    acc1A += Avx2.MultiplyAddAdjacent(Avx2.MultiplyAddAdjacent(vIn0, Vector256.Load(wc0 + 32)), vOne16);
                    acc0B += Avx2.MultiplyAddAdjacent(Avx2.MultiplyAddAdjacent(vIn1, Vector256.Load(wc1)), vOne16);
                    acc1B += Avx2.MultiplyAddAdjacent(Avx2.MultiplyAddAdjacent(vIn1, Vector256.Load(wc1 + 32)), vOne16);
                }

                if (mask != 0)
                {
                    int c = baseChunk + BitOperations.TrailingZeroCount(mask);
                    Vector256<byte> vIn = Vector256.Create(p32[c]).AsByte();
                    sbyte* wc = l1W + (c * 64);
                    acc0A += Avx2.MultiplyAddAdjacent(Avx2.MultiplyAddAdjacent(vIn, Vector256.Load(wc)), vOne16);
                    acc1A += Avx2.MultiplyAddAdjacent(Avx2.MultiplyAddAdjacent(vIn, Vector256.Load(wc + 32)), vOne16);
                }
            }
        }

        Vector256<int> s0 = Avx2.ShiftRightArithmetic(acc0A + acc0B, 6);
        Vector256<int> s1 = Avx2.ShiftRightArithmetic(acc1A + acc1B, 6);
        Vector256<short> packed16 = Avx2.Permute4x64(Avx2.PackSignedSaturate(s0, s1).AsInt64(), 0b11_01_10_00).AsInt16();
        Vector128<byte> packed8 = Vector128.Min(
            Sse2.PackUnsignedSaturate(packed16.GetLower(), packed16.GetUpper()),
            Vector128.Create((byte)127));
        packed8.Store(l1Out);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public override void ComputeDualHeadL2(byte* l1, sbyte* l2W, int* l2B, byte* l2Out)
    {
        Vector128<byte> vL1 = Vector128.Load(l1);
        Vector256<byte> vL1Dual = Vector256.Create(vL1, vL1);
        Vector256<short> vOne16 = Vector256.Create((short)1);

        for (int m = 0; m < NnueConstants.DualHeadL2Dim; m += 2)
        {
            Vector256<sbyte> wPair = Vector256.Load(l2W + (m * 16));
            Vector256<int> prod = AvxVnni.IsSupported
                ? AvxVnni.MultiplyWideningAndAdd(Vector256<int>.Zero, vL1Dual, wPair)
                : Avx2.MultiplyAddAdjacent(Avx2.MultiplyAddAdjacent(vL1Dual, wPair), vOne16);

            int sum0 = Vector128.Sum(prod.GetLower()) + l2B[m];
            int sum1 = Vector128.Sum(prod.GetUpper()) + l2B[m + 1];
            l2Out[m] = (byte)Math.Clamp(sum0 >> 6, 0, 127);
            l2Out[m + 1] = (byte)Math.Clamp(sum1 >> 6, 0, 127);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public override int ComputeDualHeadOut(byte* l2, sbyte* outW)
    {
        Vector256<byte> vL2 = Vector256.Load(l2);
        Vector256<sbyte> vW = Vector256.Load(outW);
        Vector256<int> prod = AvxVnni.IsSupported
            ? AvxVnni.MultiplyWideningAndAdd(Vector256<int>.Zero, vL2, vW)
            : Avx2.MultiplyAddAdjacent(Avx2.MultiplyAddAdjacent(vL2, vW), Vector256.Create((short)1));
        return Vector256.Sum(prod);
    }
}
