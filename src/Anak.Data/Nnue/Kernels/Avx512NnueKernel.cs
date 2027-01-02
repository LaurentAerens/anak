using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace Anak.Data.Nnue.Kernels;

/// <summary>
/// Sealed AVX-512BW NNUE kernel — Anak's primary high-performance target.
/// Inherits 256-bit DualHead L2 / Out kernels from <see cref="Avx2NnueKernel"/>.
/// </summary>
[SkipLocalsInit]
internal sealed unsafe class Avx512NnueKernel : Avx2NnueKernel
{
    public override string Name => "AVX-512BW";

    /// <summary>
    /// Pre-permutes SkipWeights and L1Weights in 64-byte blocks to match
    /// <see cref="Avx512BW.PackUnsignedSaturate(Vector512{short}, Vector512{short})"/> qword lane order
    /// (0, 4, 1, 5, 2, 6, 3, 7), eliminating all runtime PermuteVar8x64 instructions in ComputePairwiseAndSkip.
    /// </summary>
    public override void PrepareDualHeadBucket(ref NnueWeights.DualHeadBucket bucket, int hiddenDim)
    {
        if (hiddenDim < 128 || (hiddenDim & 127) != 0) return;

        ReadOnlySpan<int> map = [0, 4, 1, 5, 2, 6, 3, 7];
        int blocks = hiddenDim >> 6; // 64-byte blocks across both halves

        // Permute SkipWeights (8 qwords = 64 bytes per block)
        long* skip64 = (long*)bucket.SkipWeights;
        long* tmpSkip = stackalloc long[8];
        for (int blk = 0; blk < blocks; blk++)
        {
            long* dst = skip64 + (blk * 8);
            for (int q = 0; q < 8; q++) tmpSkip[q] = dst[map[q]];
            for (int q = 0; q < 8; q++) dst[q] = tmpSkip[q];
        }

        // Permute L1Weights (each qword = 2 uint32 chunks = 128 bytes of L1 weights; 8 qwords = 1024 bytes per block)
        sbyte* tmpL1 = stackalloc sbyte[1024];
        for (int blk = 0; blk < blocks; blk++)
        {
            sbyte* dst = bucket.L1Weights + ((nint)blk * 1024);
            for (int q = 0; q < 8; q++)
            {
                Buffer.MemoryCopy(dst + (map[q] * 128), tmpL1 + (q * 128), 128, 128);
            }
            Buffer.MemoryCopy(tmpL1, dst, 1024, 1024);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public override void AddFeature16(short* wPtr, short* acc, int dim)
    {
        int i = 0;
        if (dim >= 64)
        {
            for (; i <= dim - 64; i += 64)
            {
                (Vector512.Load(acc + i) + Vector512.Load(wPtr + i)).Store(acc + i);
                (Vector512.Load(acc + i + 32) + Vector512.Load(wPtr + i + 32)).Store(acc + i + 32);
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
        if (uDim >= 64)
        {
            for (; i <= uDim - 64; i += 64)
            {
                (Vector512.Load(srcAcc + i) - Vector512.Load(wSub + i) + Vector512.Load(wAdd + i)).Store(dstAcc + i);
                (Vector512.Load(srcAcc + i + 32) - Vector512.Load(wSub + i + 32) + Vector512.Load(wAdd + i + 32)).Store(dstAcc + i + 32);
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
        if (uDim >= 64)
        {
            for (; i <= uDim - 64; i += 64)
            {
                ((Vector512.Load(srcAcc + i) - Vector512.Load(wSub1 + i)) + (Vector512.Load(wAdd + i) - Vector512.Load(wSub2 + i))).Store(dstAcc + i);
                ((Vector512.Load(srcAcc + i + 32) - Vector512.Load(wSub1 + i + 32)) + (Vector512.Load(wAdd + i + 32) - Vector512.Load(wSub2 + i + 32))).Store(dstAcc + i + 32);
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
        if (uDim >= 64)
        {
            for (; i <= uDim - 64; i += 64)
            {
                ((Vector512.Load(srcAcc + i) + (Vector512.Load(wAdd1 + i) - Vector512.Load(wSub1 + i))) + (Vector512.Load(wAdd2 + i) - Vector512.Load(wSub2 + i))).Store(dstAcc + i);
                ((Vector512.Load(srcAcc + i + 32) + (Vector512.Load(wAdd1 + i + 32) - Vector512.Load(wSub1 + i + 32))) + (Vector512.Load(wAdd2 + i + 32) - Vector512.Load(wSub2 + i + 32))).Store(dstAcc + i + 32);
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
        if (uDim >= 128)
        {
            for (; i <= uDim - 128; i += 128)
            {
                Vector512.Load(src + i).Store(dst + i);
                Vector512.Load(src + i + 32).Store(dst + i + 32);
                Vector512.Load(src + i + 64).Store(dst + i + 64);
                Vector512.Load(src + i + 96).Store(dst + i + 96);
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
        if (uDim >= 256)
        {
            for (; i <= uDim - 256; i += 256)
            {
                Vector512<short> r0 = Vector512.Load(cachedAcc + i);
                Vector512<short> r1 = Vector512.Load(cachedAcc + i + 32);
                Vector512<short> r2 = Vector512.Load(cachedAcc + i + 64);
                Vector512<short> r3 = Vector512.Load(cachedAcc + i + 96);
                Vector512<short> r4 = Vector512.Load(cachedAcc + i + 128);
                Vector512<short> r5 = Vector512.Load(cachedAcc + i + 160);
                Vector512<short> r6 = Vector512.Load(cachedAcc + i + 192);
                Vector512<short> r7 = Vector512.Load(cachedAcc + i + 224);

                for (int a = 0; a < addedCount; a++)
                {
                    short* w = addedPtrs[a] + i;
                    r0 += Vector512.Load(w);
                    r1 += Vector512.Load(w + 32);
                    r2 += Vector512.Load(w + 64);
                    r3 += Vector512.Load(w + 96);
                    r4 += Vector512.Load(w + 128);
                    r5 += Vector512.Load(w + 160);
                    r6 += Vector512.Load(w + 192);
                    r7 += Vector512.Load(w + 224);
                }

                for (int r = 0; r < removedCount; r++)
                {
                    short* w = removedPtrs[r] + i;
                    r0 -= Vector512.Load(w);
                    r1 -= Vector512.Load(w + 32);
                    r2 -= Vector512.Load(w + 64);
                    r3 -= Vector512.Load(w + 96);
                    r4 -= Vector512.Load(w + 128);
                    r5 -= Vector512.Load(w + 160);
                    r6 -= Vector512.Load(w + 192);
                    r7 -= Vector512.Load(w + 224);
                }

                r0.Store(cachedAcc + i);
                r1.Store(cachedAcc + i + 32);
                r2.Store(cachedAcc + i + 64);
                r3.Store(cachedAcc + i + 96);
                r4.Store(cachedAcc + i + 128);
                r5.Store(cachedAcc + i + 160);
                r6.Store(cachedAcc + i + 192);
                r7.Store(cachedAcc + i + 224);

                r0.Store(dstAcc + i);
                r1.Store(dstAcc + i + 32);
                r2.Store(dstAcc + i + 64);
                r3.Store(dstAcc + i + 96);
                r4.Store(dstAcc + i + 128);
                r5.Store(dstAcc + i + 160);
                r6.Store(dstAcc + i + 192);
                r7.Store(dstAcc + i + 224);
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
        if (uDim >= 256)
        {
            for (; i <= uDim - 256; i += 256)
            {
                Vector512<short> r0 = Vector512.Load(biases + i);
                Vector512<short> r1 = Vector512.Load(biases + i + 32);
                Vector512<short> r2 = Vector512.Load(biases + i + 64);
                Vector512<short> r3 = Vector512.Load(biases + i + 96);
                Vector512<short> r4 = Vector512.Load(biases + i + 128);
                Vector512<short> r5 = Vector512.Load(biases + i + 160);
                Vector512<short> r6 = Vector512.Load(biases + i + 192);
                Vector512<short> r7 = Vector512.Load(biases + i + 224);

                for (int f = 0; f < count; f++)
                {
                    short* w = featurePtrs[f] + i;
                    r0 += Vector512.Load(w);
                    r1 += Vector512.Load(w + 32);
                    r2 += Vector512.Load(w + 64);
                    r3 += Vector512.Load(w + 96);
                    r4 += Vector512.Load(w + 128);
                    r5 += Vector512.Load(w + 160);
                    r6 += Vector512.Load(w + 192);
                    r7 += Vector512.Load(w + 224);
                }

                r0.Store(dstAcc + i);
                r1.Store(dstAcc + i + 32);
                r2.Store(dstAcc + i + 64);
                r3.Store(dstAcc + i + 96);
                r4.Store(dstAcc + i + 128);
                r5.Store(dstAcc + i + 160);
                r6.Store(dstAcc + i + 192);
                r7.Store(dstAcc + i + 224);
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

        if (uHalf >= 128)
        {
            Vector512<short> vZero = Vector512<short>.Zero;
            Vector512<short> vMax = Vector512.Create(NnueConstants.V2QA);
            Vector512<int> sum0 = Vector512<int>.Zero;
            Vector512<int> sum1 = Vector512<int>.Zero;
            Vector512<int> sum2 = Vector512<int>.Zero;
            Vector512<int> sum3 = Vector512<int>.Zero;

            nuint limit = uHalf & ~(nuint)127;
            for (nuint j = 0; j < limit; j += 128)
            {
                Vector512<short> a0 = Vector512.Min(Vector512.Max(Vector512.Load(ourAcc + j), vZero), vMax);
                Vector512<short> b0 = Vector512.Min(Vector512.Max(Vector512.Load(ourB + j), vZero), vMax);
                Vector512<short> a1 = Vector512.Min(Vector512.Max(Vector512.Load(ourAcc + j + 32), vZero), vMax);
                Vector512<short> b1 = Vector512.Min(Vector512.Max(Vector512.Load(ourB + j + 32), vZero), vMax);
                Vector512<short> a2 = Vector512.Min(Vector512.Max(Vector512.Load(ourAcc + j + 64), vZero), vMax);
                Vector512<short> b2 = Vector512.Min(Vector512.Max(Vector512.Load(ourB + j + 64), vZero), vMax);
                Vector512<short> a3 = Vector512.Min(Vector512.Max(Vector512.Load(ourAcc + j + 96), vZero), vMax);
                Vector512<short> b3 = Vector512.Min(Vector512.Max(Vector512.Load(ourB + j + 96), vZero), vMax);

                sum0 += Avx512BW.MultiplyAddAdjacent(Avx512BW.MultiplyLow(a0, Vector512.Load(outW + j)), b0);
                sum1 += Avx512BW.MultiplyAddAdjacent(Avx512BW.MultiplyLow(a1, Vector512.Load(outW + j + 32)), b1);
                sum2 += Avx512BW.MultiplyAddAdjacent(Avx512BW.MultiplyLow(a2, Vector512.Load(outW + j + 64)), b2);
                sum3 += Avx512BW.MultiplyAddAdjacent(Avx512BW.MultiplyLow(a3, Vector512.Load(outW + j + 96)), b3);
            }

            for (nuint j = 0; j < limit; j += 128)
            {
                Vector512<short> a0 = Vector512.Min(Vector512.Max(Vector512.Load(theirAcc + j), vZero), vMax);
                Vector512<short> b0 = Vector512.Min(Vector512.Max(Vector512.Load(theirB + j), vZero), vMax);
                Vector512<short> a1 = Vector512.Min(Vector512.Max(Vector512.Load(theirAcc + j + 32), vZero), vMax);
                Vector512<short> b1 = Vector512.Min(Vector512.Max(Vector512.Load(theirB + j + 32), vZero), vMax);
                Vector512<short> a2 = Vector512.Min(Vector512.Max(Vector512.Load(theirAcc + j + 64), vZero), vMax);
                Vector512<short> b2 = Vector512.Min(Vector512.Max(Vector512.Load(theirB + j + 64), vZero), vMax);
                Vector512<short> a3 = Vector512.Min(Vector512.Max(Vector512.Load(theirAcc + j + 96), vZero), vMax);
                Vector512<short> b3 = Vector512.Min(Vector512.Max(Vector512.Load(theirB + j + 96), vZero), vMax);

                sum0 += Avx512BW.MultiplyAddAdjacent(Avx512BW.MultiplyLow(a0, Vector512.Load(wTheir + j)), b0);
                sum1 += Avx512BW.MultiplyAddAdjacent(Avx512BW.MultiplyLow(a1, Vector512.Load(wTheir + j + 32)), b1);
                sum2 += Avx512BW.MultiplyAddAdjacent(Avx512BW.MultiplyLow(a2, Vector512.Load(wTheir + j + 64)), b2);
                sum3 += Avx512BW.MultiplyAddAdjacent(Avx512BW.MultiplyLow(a3, Vector512.Load(wTheir + j + 96)), b3);
            }

            i = limit;
            if (uHalf <= 1024)
            {
                (Vector512<long> lo, Vector512<long> hi) = Vector512.Widen((sum0 + sum1) + (sum2 + sum3));
                total = Vector512.Sum(lo + hi);
            }
            else
            {
                (Vector512<long> lo0, Vector512<long> hi0) = Vector512.Widen(sum0);
                (Vector512<long> lo1, Vector512<long> hi1) = Vector512.Widen(sum1);
                (Vector512<long> lo2, Vector512<long> hi2) = Vector512.Widen(sum2);
                (Vector512<long> lo3, Vector512<long> hi3) = Vector512.Widen(sum3);
                total = Vector512.Sum((lo0 + hi0) + (lo1 + hi1) + (lo2 + hi2) + (lo3 + hi3));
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

        if (dim >= 64)
        {
            Vector512<short> vZero = Vector512<short>.Zero;
            Vector512<short> vMax = Vector512.Create(NnueConstants.V2QA);
            Vector512<int> sum0 = Vector512<int>.Zero;
            Vector512<int> sum1 = Vector512<int>.Zero;

            for (; i <= dim - 64; i += 64)
            {
                Vector512<short> v0 = Vector512.Min(Vector512.Max(Vector512.Load(acc + i), vZero), vMax);
                Vector512<short> v1 = Vector512.Min(Vector512.Max(Vector512.Load(acc + i + 32), vZero), vMax);
                sum0 += Avx512BW.MultiplyAddAdjacent(Avx512BW.MultiplyLow(v0, Vector512.Load(w + i)), v0);
                sum1 += Avx512BW.MultiplyAddAdjacent(Avx512BW.MultiplyLow(v1, Vector512.Load(w + i + 32)), v1);
            }

            (Vector512<long> lo0, Vector512<long> hi0) = Vector512.Widen(sum0);
            (Vector512<long> lo1, Vector512<long> hi1) = Vector512.Widen(sum1);
            total = Vector512.Sum(lo0 + hi0 + lo1 + hi1);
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
            Vector512<short> vZero = Vector512<short>.Zero;
            Vector512<short> vMax = Vector512.Create(NnueConstants.V2QA);
            Vector512<short> vOne16 = Vector512.Create((short)1);
            Vector512<uint> vZeroU32 = Vector512<uint>.Zero;
            Vector512<int> vSum0 = Vector512<int>.Zero;
            Vector512<int> vSum1 = Vector512<int>.Zero;

            int halfMasks = halfDim >> 6;
            int limit = halfDim & ~63;
            for (int m = 0; i < limit; i += 64, m++)
            {
                Vector512<short> oa0 = Vector512.Min(Vector512.Max(Vector512.Load(ourAcc + i), vZero), vMax);
                Vector512<short> ob0 = Vector512.Min(Vector512.Max(Vector512.Load(ourB + i), vZero), vMax);
                Vector512<short> oa1 = Vector512.Min(Vector512.Max(Vector512.Load(ourAcc + i + 32), vZero), vMax);
                Vector512<short> ob1 = Vector512.Min(Vector512.Max(Vector512.Load(ourB + i + 32), vZero), vMax);

                Vector512<short> op0 = Avx512BW.MultiplyHigh(oa0.AsUInt16(), Avx512BW.ShiftLeftLogical(ob0.AsUInt16(), 7)).AsInt16();
                Vector512<short> op1 = Avx512BW.MultiplyHigh(oa1.AsUInt16(), Avx512BW.ShiftLeftLogical(ob1.AsUInt16(), 7)).AsInt16();
                Vector512<byte> op = Avx512BW.PackUnsignedSaturate(op0, op1);
                op.Store(pOut + i);
                nnzMasks[m] = (ushort)(~Vector512.Equals(op.AsUInt32(), vZeroU32).ExtractMostSignificantBits());

                Vector512<sbyte> swO = Vector512.Load(skipW + i);
                vSum0 += Avx512BW.MultiplyAddAdjacent(Avx512BW.MultiplyAddAdjacent(op, swO), vOne16);

                Vector512<short> ta0 = Vector512.Min(Vector512.Max(Vector512.Load(theirAcc + i), vZero), vMax);
                Vector512<short> tb0 = Vector512.Min(Vector512.Max(Vector512.Load(theirB + i), vZero), vMax);
                Vector512<short> ta1 = Vector512.Min(Vector512.Max(Vector512.Load(theirAcc + i + 32), vZero), vMax);
                Vector512<short> tb1 = Vector512.Min(Vector512.Max(Vector512.Load(theirB + i + 32), vZero), vMax);

                Vector512<short> tp0 = Avx512BW.MultiplyHigh(ta0.AsUInt16(), Avx512BW.ShiftLeftLogical(tb0.AsUInt16(), 7)).AsInt16();
                Vector512<short> tp1 = Avx512BW.MultiplyHigh(ta1.AsUInt16(), Avx512BW.ShiftLeftLogical(tb1.AsUInt16(), 7)).AsInt16();
                Vector512<byte> tp = Avx512BW.PackUnsignedSaturate(tp0, tp1);
                tp.Store(pTheir + i);
                nnzMasks[halfMasks + m] = (ushort)(~Vector512.Equals(tp.AsUInt32(), vZeroU32).ExtractMostSignificantBits());

                Vector512<sbyte> swT = Vector512.Load(skipTheir + i);
                vSum1 += Avx512BW.MultiplyAddAdjacent(Avx512BW.MultiplyAddAdjacent(tp, swT), vOne16);
            }

            total = Vector512.Sum(vSum0 + vSum1);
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

        Vector512<int> accA = Vector512.Load(l1B);
        Vector512<int> accB = Vector512<int>.Zero;
        Vector512<short> vOne16 = Vector512.Create((short)1);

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
                Vector512<byte> vIn0 = Vector512.Create(p32[c0]).AsByte();
                Vector512<byte> vIn1 = Vector512.Create(p32[c1]).AsByte();
                accA += Avx512BW.MultiplyAddAdjacent(Avx512BW.MultiplyAddAdjacent(vIn0, Vector512.Load(l1W + (c0 * 64))), vOne16);
                accB += Avx512BW.MultiplyAddAdjacent(Avx512BW.MultiplyAddAdjacent(vIn1, Vector512.Load(l1W + (c1 * 64))), vOne16);
            }

            if (mask != 0)
            {
                int c = baseChunk + BitOperations.TrailingZeroCount(mask);
                Vector512<byte> vIn = Vector512.Create(p32[c]).AsByte();
                accA += Avx512BW.MultiplyAddAdjacent(Avx512BW.MultiplyAddAdjacent(vIn, Vector512.Load(l1W + (c * 64))), vOne16);
            }
        }

        Vector512<int> acc = accA + accB;
        Vector512<int> clamped = Vector512.Min(
            Vector512.Max(Avx512F.ShiftRightArithmetic(acc, 6), Vector512<int>.Zero),
            Vector512.Create(127));
        Avx512F.ConvertToVector128Byte(clamped.AsUInt32()).Store(l1Out);
    }
}
