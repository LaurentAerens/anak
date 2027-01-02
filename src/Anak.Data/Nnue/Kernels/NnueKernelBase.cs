using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace Anak.Data.Nnue.Kernels;

/// <summary>
/// Base NNUE kernel providing cross-platform Vector128 and scalar implementations
/// with zero AVX/AVX2/AVX-512 dependencies.
/// Subclasses override individual hot kernels for AVX2 and AVX-512BW.
/// </summary>
[SkipLocalsInit]
internal abstract unsafe class NnueKernelBase
{
    public virtual string Name => "Generic";

    /// <summary>
    /// Optional load-time weight layout preparation for a Dual-Head bucket
    /// (e.g. pre-permuting SkipWeights and L1Weights to eliminate runtime cross-lane permutes).
    /// </summary>
    public virtual void PrepareDualHeadBucket(ref NnueWeights.DualHeadBucket bucket, int hiddenDim)
    {
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public virtual void AddFeature16(short* wPtr, short* acc, int dim)
    {
        int i = 0;
        if (Vector128.IsHardwareAccelerated && dim >= 16)
        {
            for (; i <= dim - 16; i += 16)
            {
                (Vector128.Load(acc + i) + Vector128.Load(wPtr + i)).Store(acc + i);
                (Vector128.Load(acc + i + 8) + Vector128.Load(wPtr + i + 8)).Store(acc + i + 8);
            }
        }

        for (; i < dim; i++)
        {
            acc[i] += wPtr[i];
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public virtual void SubAddFeature16(short* wSub, short* wAdd, short* srcAcc, short* dstAcc, int dim)
    {
        nuint i = 0;
        nuint uDim = (nuint)dim;
        if (Vector128.IsHardwareAccelerated && uDim >= 16)
        {
            for (; i <= uDim - 16; i += 16)
            {
                (Vector128.Load(srcAcc + i) - Vector128.Load(wSub + i) + Vector128.Load(wAdd + i)).Store(dstAcc + i);
                (Vector128.Load(srcAcc + i + 8) - Vector128.Load(wSub + i + 8) + Vector128.Load(wAdd + i + 8)).Store(dstAcc + i + 8);
            }
        }

        for (; i < uDim; i++)
        {
            dstAcc[i] = (short)(srcAcc[i] - wSub[i] + wAdd[i]);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public virtual void SubSubAddFeature16(short* wSub1, short* wSub2, short* wAdd, short* srcAcc, short* dstAcc, int dim)
    {
        nuint i = 0;
        nuint uDim = (nuint)dim;
        if (Vector128.IsHardwareAccelerated && uDim >= 16)
        {
            for (; i <= uDim - 16; i += 16)
            {
                ((Vector128.Load(srcAcc + i) - Vector128.Load(wSub1 + i)) + (Vector128.Load(wAdd + i) - Vector128.Load(wSub2 + i))).Store(dstAcc + i);
                ((Vector128.Load(srcAcc + i + 8) - Vector128.Load(wSub1 + i + 8)) + (Vector128.Load(wAdd + i + 8) - Vector128.Load(wSub2 + i + 8))).Store(dstAcc + i + 8);
            }
        }

        for (; i < uDim; i++)
        {
            dstAcc[i] = (short)(srcAcc[i] - wSub1[i] - wSub2[i] + wAdd[i]);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public virtual void SubSubAddAddFeature16(short* wSub1, short* wSub2, short* wAdd1, short* wAdd2, short* srcAcc, short* dstAcc, int dim)
    {
        nuint i = 0;
        nuint uDim = (nuint)dim;
        if (Vector128.IsHardwareAccelerated && uDim >= 16)
        {
            for (; i <= uDim - 16; i += 16)
            {
                ((Vector128.Load(srcAcc + i) + (Vector128.Load(wAdd1 + i) - Vector128.Load(wSub1 + i))) + (Vector128.Load(wAdd2 + i) - Vector128.Load(wSub2 + i))).Store(dstAcc + i);
                ((Vector128.Load(srcAcc + i + 8) + (Vector128.Load(wAdd1 + i + 8) - Vector128.Load(wSub1 + i + 8))) + (Vector128.Load(wAdd2 + i + 8) - Vector128.Load(wSub2 + i + 8))).Store(dstAcc + i + 8);
            }
        }

        for (; i < uDim; i++)
        {
            dstAcc[i] = (short)(srcAcc[i] - wSub1[i] - wSub2[i] + wAdd1[i] + wAdd2[i]);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public virtual void CopyAcc(short* src, short* dst, int dim)
    {
        nuint i = 0;
        nuint uDim = (nuint)dim;
        if (Vector128.IsHardwareAccelerated && uDim >= 32)
        {
            for (; i <= uDim - 32; i += 32)
            {
                Vector128.Load(src + i).Store(dst + i);
                Vector128.Load(src + i + 8).Store(dst + i + 8);
                Vector128.Load(src + i + 16).Store(dst + i + 16);
                Vector128.Load(src + i + 24).Store(dst + i + 24);
            }
        }

        for (; i < uDim; i++)
        {
            dst[i] = src[i];
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public virtual void ApplyDiffAndDualStore(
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
        if (Vector128.IsHardwareAccelerated && uDim >= 32)
        {
            for (; i <= uDim - 32; i += 32)
            {
                Vector128<short> r0 = Vector128.Load(cachedAcc + i);
                Vector128<short> r1 = Vector128.Load(cachedAcc + i + 8);
                Vector128<short> r2 = Vector128.Load(cachedAcc + i + 16);
                Vector128<short> r3 = Vector128.Load(cachedAcc + i + 24);

                for (int a = 0; a < addedCount; a++)
                {
                    short* w = addedPtrs[a] + i;
                    r0 += Vector128.Load(w);
                    r1 += Vector128.Load(w + 8);
                    r2 += Vector128.Load(w + 16);
                    r3 += Vector128.Load(w + 24);
                }

                for (int r = 0; r < removedCount; r++)
                {
                    short* w = removedPtrs[r] + i;
                    r0 -= Vector128.Load(w);
                    r1 -= Vector128.Load(w + 8);
                    r2 -= Vector128.Load(w + 16);
                    r3 -= Vector128.Load(w + 24);
                }

                r0.Store(cachedAcc + i);
                r1.Store(cachedAcc + i + 8);
                r2.Store(cachedAcc + i + 16);
                r3.Store(cachedAcc + i + 24);

                r0.Store(dstAcc + i);
                r1.Store(dstAcc + i + 8);
                r2.Store(dstAcc + i + 16);
                r3.Store(dstAcc + i + 24);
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
    public virtual void AccumulateFeatures16(
        short* biases,
        short* dstAcc,
        short** featurePtrs,
        int count,
        int dim)
    {
        nuint i = 0;
        nuint uDim = (nuint)dim;
        if (Vector128.IsHardwareAccelerated && uDim >= 32)
        {
            for (; i <= uDim - 32; i += 32)
            {
                Vector128<short> r0 = Vector128.Load(biases + i);
                Vector128<short> r1 = Vector128.Load(biases + i + 8);
                Vector128<short> r2 = Vector128.Load(biases + i + 16);
                Vector128<short> r3 = Vector128.Load(biases + i + 24);

                for (int f = 0; f < count; f++)
                {
                    short* w = featurePtrs[f] + i;
                    r0 += Vector128.Load(w);
                    r1 += Vector128.Load(w + 8);
                    r2 += Vector128.Load(w + 16);
                    r3 += Vector128.Load(w + 24);
                }

                r0.Store(dstAcc + i);
                r1.Store(dstAcc + i + 8);
                r2.Store(dstAcc + i + 16);
                r3.Store(dstAcc + i + 24);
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
    public virtual long DotPairwiseDualV2(short* ourAcc, short* theirAcc, short* outW, int halfDim)
    {
        short* ourB = ourAcc + halfDim;
        short* theirB = theirAcc + halfDim;
        short* wTheir = outW + halfDim;
        long total = 0;

        for (nuint i = 0; i < (nuint)halfDim; i++)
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
    public virtual long DotScreluV2(short* acc, short* w, int dim)
    {
        long total = 0;
        for (int i = 0; i < dim; i++)
        {
            int v = Math.Clamp(acc[i], (short)0, NnueConstants.V2QA);
            total += (long)(short)(v * w[i]) * v;
        }

        return total;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public virtual int ComputePairwiseAndSkip(short* ourAcc, short* theirAcc, int halfDim, sbyte* skipW, byte* pOut, ushort* nnzMasks)
    {
        short* ourB = ourAcc + halfDim;
        short* theirB = theirAcc + halfDim;
        byte* pTheir = pOut + halfDim;
        sbyte* skipTheir = skipW + halfDim;
        int total = 0;

        for (int i = 0; i < halfDim; i++)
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
        return total;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public virtual void ComputeDualHeadL1(byte* p, int dim, ushort* nnzMasks, sbyte* l1W, int* l1B, byte* l1Out)
    {
        uint* p32 = (uint*)p;
        int chunks = dim >> 2;
        int* accScalar = stackalloc int[NnueConstants.DualHeadL1Dim];
        for (int k = 0; k < NnueConstants.DualHeadL1Dim; k++) accScalar[k] = l1B[k];

        for (int c = 0; c < chunks; c++)
        {
            if (p32[c] == 0) continue;
            sbyte* wc = l1W + (c * 64);
            int baseJ = c << 2;
            byte b0 = p[baseJ], b1 = p[baseJ + 1], b2 = p[baseJ + 2], b3 = p[baseJ + 3];
            for (int k = 0; k < NnueConstants.DualHeadL1Dim; k++)
            {
                sbyte* wk = wc + (k << 2);
                accScalar[k] += (b0 * wk[0]) + (b1 * wk[1]) + (b2 * wk[2]) + (b3 * wk[3]);
            }
        }

        for (int k = 0; k < NnueConstants.DualHeadL1Dim; k++)
        {
            l1Out[k] = (byte)Math.Clamp(accScalar[k] >> 6, 0, 127);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public virtual void ComputeDualHeadL2(byte* l1, sbyte* l2W, int* l2B, byte* l2Out)
    {
        for (int m = 0; m < NnueConstants.DualHeadL2Dim; m++)
        {
            sbyte* wm = l2W + (m * 16);
            int sum = l2B[m];
            for (int k = 0; k < 16; k++) sum += l1[k] * wm[k];
            l2Out[m] = (byte)Math.Clamp(sum >> 6, 0, 127);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public virtual int ComputeDualHeadOut(byte* l2, sbyte* outW)
    {
        int sum = 0;
        for (int m = 0; m < NnueConstants.DualHeadL2Dim; m++) sum += l2[m] * outW[m];
        return sum;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    protected static void ComputeNnzMasksScalar(byte* pOut, int halfDim, ushort* nnzMasks)
    {
        int maskCount = (halfDim << 1) >> 6;
        uint* p32 = (uint*)pOut;
        for (int m = 0; m < maskCount; m++)
        {
            uint mask = 0;
            int bc = m << 4;
            for (int bit = 0; bit < 16; bit++)
            {
                if (p32[bc + bit] != 0) mask |= 1u << bit;
            }
            nnzMasks[m] = (ushort)mask;
        }
    }
}
