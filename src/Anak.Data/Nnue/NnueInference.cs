using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using Anak.Core;

namespace Anak.Data.Nnue;

/// <summary>
/// Ultra-fast zero-allocation SIMD inference kernels (AVX-512BW / AVX2 / scalar)
/// for Anak v1.2+ ArchV2 INT16 single-layer networks (Pairwise-Mul and SCReLU).
/// </summary>
[SkipLocalsInit]
public static unsafe class NnueInference
{
    /// <summary>
    /// Computes the material-phase output bucket index in [0..outputBuckets-1].
    /// For 8 buckets: (pieceCount - 2) / 4 maps 2..32 pieces smoothly across buckets 0..7.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int GetV2OutputBucket(in Board board, int outputBuckets)
    {
        if (outputBuckets == 8)
        {
            int idx = (BitOperations.PopCount(board.Occupied) - 2) >> 2;
            return (uint)idx < 8u ? idx : (idx < 0 ? 0 : 7);
        }
        if (outputBuckets <= 1) return 0;
        int pieces = BitOperations.PopCount(board.Occupied);
        int divisor = (32 + outputBuckets - 1) / outputBuckets;
        return Math.Clamp((pieces - 2) / divisor, 0, outputBuckets - 1);
    }

    /// <summary>
    /// Evaluates an ArchV2 wide INT16 single-layer network (Pairwise-Mul or SCReLU) for the given output bucket.
    /// Zero intermediate shift truncation, overflow-safe int64 reduction.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static int EvaluateV2(short* whiteAcc, short* blackAcc, NnueWeights weights, Color sideToMove, int outputBucket)
    {
        short* ourAcc = sideToMove == Color.White ? whiteAcc : blackAcc;
        short* theirAcc = sideToMove == Color.White ? blackAcc : whiteAcc;

        int dim = weights.HiddenDim;
        short* outW = weights.GetV2OutputWeights(outputBucket);
        long sum;
        if (weights.IsV2Pairwise)
        {
            int halfDim = dim >> 1;
            sum = DotPairwiseDualV2(ourAcc, theirAcc, outW, halfDim);
        }
        else
        {
            sum = DotScreluV2(ourAcc, outW, dim) + DotScreluV2(theirAcc, outW + dim, dim);
        }

        long scaled = (sum / NnueConstants.V2QA) + weights.GetV2OutputBias(outputBucket);
        return (int)((scaled * NnueConstants.V2OutputScale) / (NnueConstants.V2QA * NnueConstants.V2QB));
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static long DotPairwiseDualV2(short* ourAcc, short* theirAcc, short* outW, int halfDim)
    {
        short* ourB = ourAcc + halfDim;
        short* theirB = theirAcc + halfDim;
        short* wTheir = outW + halfDim;
        long total = 0;
        nuint i = 0;
        nuint uHalf = (nuint)halfDim;

        if (Avx512BW.IsSupported && uHalf >= 128)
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
        else if (Avx2.IsSupported && uHalf >= 64)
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
    private static long DotScreluV2(short* acc, short* w, int dim)
    {
        long total = 0;
        int i = 0;

        if (Avx512BW.IsSupported && dim >= 64)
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
        else if (Avx2.IsSupported && dim >= 32)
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

    /// <summary>
    /// Evaluates a Shared-FT Dual-Head network (Skip 1024->1 + sparse NNZ MLP 1024->16->32->1).
    /// When <paramref name="mlpThreshold"/> > 0 and |skipCp| >= mlpThreshold, returns the fast Skip head immediately.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static int EvaluateDualHead(
        short* whiteAcc,
        short* blackAcc,
        NnueWeights weights,
        Color sideToMove,
        int outputBucket,
        int mlpThreshold = 0)
        => EvaluateDualHead(whiteAcc, blackAcc, weights, sideToMove, outputBucket, mlpThreshold, out _);

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static int EvaluateDualHead(
        short* whiteAcc,
        short* blackAcc,
        NnueWeights weights,
        Color sideToMove,
        int outputBucket,
        int mlpThreshold,
        out int mlpResidualCp)
    {
        short* ourAcc = sideToMove == Color.White ? whiteAcc : blackAcc;
        short* theirAcc = sideToMove == Color.White ? blackAcc : whiteAcc;

        int dim = weights.HiddenDim;
        int halfDim = dim >> 1;
        ref readonly NnueWeights.DualHeadBucket b = ref weights.GetDualHeadBucket(outputBucket);

        byte* p = stackalloc byte[dim];
        ushort* nnzMasks = stackalloc ushort[dim >> 6]; // 16 bits per 64 bytes (16 uint32 chunks)
        int skipDot = ComputePairwiseAndSkip(ourAcc, theirAcc, halfDim, b.SkipWeights, p, nnzMasks);
        int skipRaw = skipDot + b.OutBias;
        int skipCp = (skipRaw * NnueConstants.V2OutputScale) >> 13;

        if (mlpThreshold > 0 && Math.Abs(skipCp) >= mlpThreshold)
        {
            mlpResidualCp = 0;
            return skipCp;
        }

        // L1: 1024 -> 16 using branchless NNZ bitmask + transposed [HL/4][16][4] matmul
        byte* l1 = stackalloc byte[NnueConstants.DualHeadL1Dim];
        ComputeDualHeadL1(p, dim, nnzMasks, b.L1Weights, b.L1Biases, l1);

        // L2: 16 -> 32
        byte* l2 = stackalloc byte[NnueConstants.DualHeadL2Dim];
        ComputeDualHeadL2(l1, b.L2Weights, b.L2Biases, l2);

        // Out: 32 -> 1
        int mlpRaw = ComputeDualHeadOut(l2, b.MlpOutWeights);
        int fullCp = ((skipRaw + mlpRaw) * NnueConstants.V2OutputScale) >> 13;
        mlpResidualCp = fullCp - skipCp;
        return fullCp;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static int ComputePairwiseAndSkip(short* ourAcc, short* theirAcc, int halfDim, sbyte* skipW, byte* pOut, ushort* nnzMasks)
    {
        short* ourB = ourAcc + halfDim;
        short* theirB = theirAcc + halfDim;
        byte* pTheir = pOut + halfDim;
        sbyte* skipTheir = skipW + halfDim;
        int total = 0;
        int i = 0;

        if (Avx512BW.IsSupported && halfDim >= 64)
        {
            Vector512<short> vZero = Vector512<short>.Zero;
            Vector512<short> vMax = Vector512.Create(NnueConstants.V2QA);
            Vector512<short> vOne16 = Vector512.Create((short)1);
            Vector512<uint> vZeroU32 = Vector512<uint>.Zero;
            Vector512<long> vPerm = Vector512.Create(0L, 2, 4, 6, 1, 3, 5, 7);
            Vector512<int> vSum0 = Vector512<int>.Zero;
            Vector512<int> vSum1 = Vector512<int>.Zero;

            int halfMasks = halfDim >> 6;
            int limit = halfDim & ~63;
            for (int m = 0; i < limit; i += 64, m++)
            {
                // Our perspective: 64 pairwise products -> 64 bytes + 16-bit NNZ mask
                Vector512<short> oa0 = Vector512.Min(Vector512.Max(Vector512.Load(ourAcc + i), vZero), vMax);
                Vector512<short> ob0 = Vector512.Min(Vector512.Max(Vector512.Load(ourB + i), vZero), vMax);
                Vector512<short> oa1 = Vector512.Min(Vector512.Max(Vector512.Load(ourAcc + i + 32), vZero), vMax);
                Vector512<short> ob1 = Vector512.Min(Vector512.Max(Vector512.Load(ourB + i + 32), vZero), vMax);

                Vector512<short> op0 = Avx512BW.MultiplyHigh(oa0.AsUInt16(), Avx512BW.ShiftLeftLogical(ob0.AsUInt16(), 7)).AsInt16();
                Vector512<short> op1 = Avx512BW.MultiplyHigh(oa1.AsUInt16(), Avx512BW.ShiftLeftLogical(ob1.AsUInt16(), 7)).AsInt16();
                Vector512<byte> op = Avx512F.PermuteVar8x64(Avx512BW.PackUnsignedSaturate(op0, op1).AsInt64(), vPerm).AsByte();
                op.Store(pOut + i);
                nnzMasks[m] = (ushort)(~Vector512.Equals(op.AsUInt32(), vZeroU32).ExtractMostSignificantBits());

                Vector512<sbyte> swO = Vector512.Load(skipW + i);
                vSum0 += Avx512BW.MultiplyAddAdjacent(Avx512BW.MultiplyAddAdjacent(op, swO), vOne16);

                // Their perspective: 64 pairwise products -> 64 bytes + 16-bit NNZ mask
                Vector512<short> ta0 = Vector512.Min(Vector512.Max(Vector512.Load(theirAcc + i), vZero), vMax);
                Vector512<short> tb0 = Vector512.Min(Vector512.Max(Vector512.Load(theirB + i), vZero), vMax);
                Vector512<short> ta1 = Vector512.Min(Vector512.Max(Vector512.Load(theirAcc + i + 32), vZero), vMax);
                Vector512<short> tb1 = Vector512.Min(Vector512.Max(Vector512.Load(theirB + i + 32), vZero), vMax);

                Vector512<short> tp0 = Avx512BW.MultiplyHigh(ta0.AsUInt16(), Avx512BW.ShiftLeftLogical(tb0.AsUInt16(), 7)).AsInt16();
                Vector512<short> tp1 = Avx512BW.MultiplyHigh(ta1.AsUInt16(), Avx512BW.ShiftLeftLogical(tb1.AsUInt16(), 7)).AsInt16();
                Vector512<byte> tp = Avx512F.PermuteVar8x64(Avx512BW.PackUnsignedSaturate(tp0, tp1).AsInt64(), vPerm).AsByte();
                tp.Store(pTheir + i);
                nnzMasks[halfMasks + m] = (ushort)(~Vector512.Equals(tp.AsUInt32(), vZeroU32).ExtractMostSignificantBits());

                Vector512<sbyte> swT = Vector512.Load(skipTheir + i);
                vSum1 += Avx512BW.MultiplyAddAdjacent(Avx512BW.MultiplyAddAdjacent(tp, swT), vOne16);
            }

            total = Vector512.Sum(vSum0 + vSum1);
        }
        else if (Avx2.IsSupported && halfDim >= 32)
        {
            Vector256<short> vZero = Vector256<short>.Zero;
            Vector256<short> vMax = Vector256.Create(NnueConstants.V2QA);
            Vector256<short> vOne16 = Vector256.Create((short)1);
            Vector256<uint> vZeroU32 = Vector256<uint>.Zero;
            Vector256<int> vSum = Vector256<int>.Zero;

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
                    Vector256<byte> op = Avx2.Permute4x64(Avx2.PackUnsignedSaturate(op0, op1).AsInt64(), 0b11_01_10_00).AsByte();
                    op.Store(pOut + idx);
                    oMask |= ((~Vector256.Equals(op.AsUInt32(), vZeroU32).ExtractMostSignificantBits()) & 0xFFu) << (sub * 8);

                    Vector256<sbyte> swO = Vector256.Load(skipW + idx);
                    if (AvxVnni.IsSupported)
                        vSum = AvxVnni.MultiplyWideningAndAdd(vSum, op, swO);
                    else
                        vSum += Avx2.MultiplyAddAdjacent(Avx2.MultiplyAddAdjacent(op, swO), vOne16);

                    Vector256<short> ta0 = Vector256.Min(Vector256.Max(Vector256.Load(theirAcc + idx), vZero), vMax);
                    Vector256<short> tb0 = Vector256.Min(Vector256.Max(Vector256.Load(theirB + idx), vZero), vMax);
                    Vector256<short> ta1 = Vector256.Min(Vector256.Max(Vector256.Load(theirAcc + idx + 16), vZero), vMax);
                    Vector256<short> tb1 = Vector256.Min(Vector256.Max(Vector256.Load(theirB + idx + 16), vZero), vMax);

                    Vector256<short> tp0 = Avx2.MultiplyHigh(ta0.AsUInt16(), Avx2.ShiftLeftLogical(tb0.AsUInt16(), 7)).AsInt16();
                    Vector256<short> tp1 = Avx2.MultiplyHigh(ta1.AsUInt16(), Avx2.ShiftLeftLogical(tb1.AsUInt16(), 7)).AsInt16();
                    Vector256<byte> tp = Avx2.Permute4x64(Avx2.PackUnsignedSaturate(tp0, tp1).AsInt64(), 0b11_01_10_00).AsByte();
                    tp.Store(pTheir + idx);
                    tMask |= ((~Vector256.Equals(tp.AsUInt32(), vZeroU32).ExtractMostSignificantBits()) & 0xFFu) << (sub * 8);

                    Vector256<sbyte> swT = Vector256.Load(skipTheir + idx);
                    if (AvxVnni.IsSupported)
                        vSum = AvxVnni.MultiplyWideningAndAdd(vSum, tp, swT);
                    else
                        vSum += Avx2.MultiplyAddAdjacent(Avx2.MultiplyAddAdjacent(tp, swT), vOne16);
                }
                nnzMasks[m] = (ushort)oMask;
                nnzMasks[halfMasks + m] = (ushort)tMask;
            }

            total = Vector256.Sum(vSum);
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

        return total;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void ComputeDualHeadL1(byte* p, int dim, ushort* nnzMasks, sbyte* l1W, int* l1B, byte* l1Out)
    {
        int maskCount = dim >> 6;
        int ulongCount = dim >> 8;
        ulong* nnz64 = (ulong*)nnzMasks;
        uint* p32 = (uint*)p;

        if (Avx512BW.IsSupported)
        {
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
            return;
        }

        if (Avx2.IsSupported)
        {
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
            return;
        }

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
    private static void ComputeDualHeadL2(byte* l1, sbyte* l2W, int* l2B, byte* l2Out)
    {
        if (Avx2.IsSupported)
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
            return;
        }

        for (int m = 0; m < NnueConstants.DualHeadL2Dim; m++)
        {
            sbyte* wm = l2W + (m * 16);
            int sum = l2B[m];
            for (int k = 0; k < 16; k++) sum += l1[k] * wm[k];
            l2Out[m] = (byte)Math.Clamp(sum >> 6, 0, 127);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int ComputeDualHeadOut(byte* l2, sbyte* outW)
    {
        if (Avx2.IsSupported)
        {
            Vector256<byte> vL2 = Vector256.Load(l2);
            Vector256<sbyte> vW = Vector256.Load(outW);
            Vector256<int> prod = AvxVnni.IsSupported
                ? AvxVnni.MultiplyWideningAndAdd(Vector256<int>.Zero, vL2, vW)
                : Avx2.MultiplyAddAdjacent(Avx2.MultiplyAddAdjacent(vL2, vW), Vector256.Create((short)1));
            return Vector256.Sum(prod);
        }

        int sum = 0;
        for (int m = 0; m < NnueConstants.DualHeadL2Dim; m++) sum += l2[m] * outW[m];
        return sum;
    }
}
