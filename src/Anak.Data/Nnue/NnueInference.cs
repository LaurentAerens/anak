using System.Numerics;
using System.Runtime.CompilerServices;
using Anak.Core;
using Anak.Data.Nnue.Kernels;

namespace Anak.Data.Nnue;

/// <summary>
/// Zero-allocation NNUE inference orchestration for ArchV2 INT16 single-layer (Pairwise-Mul / SCReLU)
/// and Shared-FT Dual-Head networks. Delegates SIMD loops to <see cref="NnueKernel.Current"/>.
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
            sum = NnueKernel.Current.DotPairwiseDualV2(ourAcc, theirAcc, outW, halfDim);
        }
        else
        {
            sum = NnueKernel.Current.DotScreluV2(ourAcc, outW, dim)
                + NnueKernel.Current.DotScreluV2(theirAcc, outW + dim, dim);
        }

        long scaled = (sum / NnueConstants.V2QA) + weights.GetV2OutputBias(outputBucket);
        return (int)((scaled * NnueConstants.V2OutputScale) / (NnueConstants.V2QA * NnueConstants.V2QB));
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
        int skipDot = NnueKernel.Current.ComputePairwiseAndSkip(ourAcc, theirAcc, halfDim, b.SkipWeights, p, nnzMasks);
        int skipRaw = skipDot + b.OutBias;
        int skipCp = (skipRaw * NnueConstants.V2OutputScale) >> 13;

        if (mlpThreshold > 0 && Math.Abs(skipCp) >= mlpThreshold)
        {
            mlpResidualCp = 0;
            return skipCp;
        }

        // L1: 1024 -> 16 using branchless NNZ bitmask + transposed [HL/4][16][4] matmul
        byte* l1 = stackalloc byte[NnueConstants.DualHeadL1Dim];
        NnueKernel.Current.ComputeDualHeadL1(p, dim, nnzMasks, b.L1Weights, b.L1Biases, l1);

        // L2: 16 -> 32
        byte* l2 = stackalloc byte[NnueConstants.DualHeadL2Dim];
        NnueKernel.Current.ComputeDualHeadL2(l1, b.L2Weights, b.L2Biases, l2);

        // Out: 32 -> 1
        int mlpRaw = NnueKernel.Current.ComputeDualHeadOut(l2, b.MlpOutWeights);
        int fullCp = ((skipRaw + mlpRaw) * NnueConstants.V2OutputScale) >> 13;
        mlpResidualCp = fullCp - skipCp;
        return fullCp;
    }
}
