using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Anak.Core;
using Anak.Data.Nnue.Kernels;

namespace Anak.Data.Nnue;

/// <summary>
/// Per-worker 64-byte aligned Finny Table (King-Bucket Accumulator Cache) for ArchV2.
/// Caches [2 perspectives x 32 (kingBucket, mirrorFlag) slots] so king-bucket refreshes
/// only diff changed pieces (~2-6 features) in a single register-blocked SIMD pass with dual store.
/// </summary>
[SkipLocalsInit]
public sealed unsafe class NnueFinnyTable : IDisposable
{
    private const int SlotsPerSide = 32; // 16 king buckets x 2 horizontal mirror states
    private const int TotalSlots = 2 * SlotsPerSide;

    private struct SlotState
    {
        public ulong White;
        public ulong Black;
        public ulong Pawns;
        public ulong Knights;
        public ulong Bishops;
        public ulong Rooks;
        public ulong Queens;
        public ulong Kings;
    }

    private short* _accBlock;
    private int _capacityDim;
    private NnueWeights? _boundWeights;
    private readonly SlotState[] _slots = new SlotState[TotalSlots];
    private bool _disposed;

    public void EnsureInitialized(NnueWeights weights)
    {
        if (ReferenceEquals(_boundWeights, weights) && _accBlock != null && _capacityDim >= weights.HiddenDim)
        {
            return;
        }

        int dim = weights.HiddenDim;
        if (_accBlock == null || _capacityDim < dim)
        {
            if (_accBlock != null) NativeMemory.AlignedFree(_accBlock);
            nuint bytes = (nuint)(TotalSlots * dim * sizeof(short));
            _accBlock = (short*)NativeMemory.AlignedAlloc(bytes, 64);
            _capacityDim = dim;
        }

        Array.Clear(_slots, 0, TotalSlots);
        long biasBytes = (long)dim * sizeof(short);
        for (int s = 0; s < TotalSlots; s++)
        {
            Buffer.MemoryCopy(weights.FeatureBiases, _accBlock + ((nint)s * dim), biasBytes, biasBytes);
        }

        _boundWeights = weights;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public void RefreshWhite(in Board board, NnueWeights weights, short* dstWhiteAcc)
    {
        EnsureInitialized(weights);
        int dim = weights.HiddenDim;
        int wKingSq = NnueAccumulator.GetWhiteKingSquare(in board);
        int wBucket = weights.Buckets == 1 ? 0 : NnueAccumulator.GetKingBucket((Square)wKingSq);
        int wFlip = weights.Buckets == 1 ? 0 : ((wKingSq & 4) != 0 ? 7 : 0);
        int slotIdx = (wBucket << 1) | (wFlip != 0 ? 1 : 0);

        ref SlotState st = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_slots), slotIdx);
        short* cachedAcc = _accBlock + ((nint)slotIdx * dim);
        short* wWeights = weights.FeatureWeights16 + ((nint)wBucket * NnueConstants.RawFeatureCount * dim);

        DiffPerspectiveAndCopy(in board, ref st, wWeights, cachedAcc, dstWhiteAcc, dim, sqXor: wFlip, colorXor: 0);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public void RefreshBlack(in Board board, NnueWeights weights, short* dstBlackAcc)
    {
        EnsureInitialized(weights);
        int dim = weights.HiddenDim;
        int bKingSq = NnueAccumulator.GetBlackKingSquare(in board);
        int bBucket = weights.Buckets == 1 ? 0 : NnueAccumulator.GetKingBucket((Square)(bKingSq ^ 56));
        int bFlip = weights.Buckets == 1 ? 0 : ((bKingSq & 4) != 0 ? 7 : 0);
        int slotIdx = SlotsPerSide + ((bBucket << 1) | (bFlip != 0 ? 1 : 0));

        ref SlotState st = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_slots), slotIdx);
        short* cachedAcc = _accBlock + ((nint)slotIdx * dim);
        short* bWeights = weights.FeatureWeights16 + ((nint)bBucket * NnueConstants.RawFeatureCount * dim);

        DiffPerspectiveAndCopy(in board, ref st, bWeights, cachedAcc, dstBlackAcc, dim, sqXor: 56 ^ bFlip, colorXor: 1);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void DiffPerspectiveAndCopy(
        in Board board,
        ref SlotState st,
        short* weights,
        short* cachedAcc,
        short* dstAcc,
        int dim,
        int sqXor,
        int colorXor)
    {
        short** addedPtrs = stackalloc short*[32];
        short** removedPtrs = stackalloc short*[32];
        int addedCount = 0;
        int removedCount = 0;

        int whiteBase = colorXor * 6;
        int blackBase = (1 ^ colorXor) * 6;

        CollectDiff(board.White & board.Pawns, st.White & st.Pawns, (whiteBase + 0) << 6, sqXor, weights, dim, addedPtrs, ref addedCount, removedPtrs, ref removedCount);
        CollectDiff(board.Black & board.Pawns, st.Black & st.Pawns, (blackBase + 0) << 6, sqXor, weights, dim, addedPtrs, ref addedCount, removedPtrs, ref removedCount);
        CollectDiff(board.White & board.Knights, st.White & st.Knights, (whiteBase + 1) << 6, sqXor, weights, dim, addedPtrs, ref addedCount, removedPtrs, ref removedCount);
        CollectDiff(board.Black & board.Knights, st.Black & st.Knights, (blackBase + 1) << 6, sqXor, weights, dim, addedPtrs, ref addedCount, removedPtrs, ref removedCount);
        CollectDiff(board.White & board.Bishops, st.White & st.Bishops, (whiteBase + 2) << 6, sqXor, weights, dim, addedPtrs, ref addedCount, removedPtrs, ref removedCount);
        CollectDiff(board.Black & board.Bishops, st.Black & st.Bishops, (blackBase + 2) << 6, sqXor, weights, dim, addedPtrs, ref addedCount, removedPtrs, ref removedCount);
        CollectDiff(board.White & board.Rooks, st.White & st.Rooks, (whiteBase + 3) << 6, sqXor, weights, dim, addedPtrs, ref addedCount, removedPtrs, ref removedCount);
        CollectDiff(board.Black & board.Rooks, st.Black & st.Rooks, (blackBase + 3) << 6, sqXor, weights, dim, addedPtrs, ref addedCount, removedPtrs, ref removedCount);
        CollectDiff(board.White & board.Queens, st.White & st.Queens, (whiteBase + 4) << 6, sqXor, weights, dim, addedPtrs, ref addedCount, removedPtrs, ref removedCount);
        CollectDiff(board.Black & board.Queens, st.Black & st.Queens, (blackBase + 4) << 6, sqXor, weights, dim, addedPtrs, ref addedCount, removedPtrs, ref removedCount);
        CollectDiff(board.White & board.Kings, st.White & st.Kings, (whiteBase + 5) << 6, sqXor, weights, dim, addedPtrs, ref addedCount, removedPtrs, ref removedCount);
        CollectDiff(board.Black & board.Kings, st.Black & st.Kings, (blackBase + 5) << 6, sqXor, weights, dim, addedPtrs, ref addedCount, removedPtrs, ref removedCount);

        st.White = board.White;
        st.Black = board.Black;
        st.Pawns = board.Pawns;
        st.Knights = board.Knights;
        st.Bishops = board.Bishops;
        st.Rooks = board.Rooks;
        st.Queens = board.Queens;
        st.Kings = board.Kings;

        if (addedCount == 0 && removedCount == 0)
        {
            CopyAcc(cachedAcc, dstAcc, dim);
            return;
        }

        ApplyDiffAndDualStore(cachedAcc, dstAcc, addedPtrs, addedCount, removedPtrs, removedCount, dim);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void CollectDiff(
        ulong curBB,
        ulong oldBB,
        int pieceBase,
        int sqXor,
        short* weights,
        int dim,
        short** addedPtrs,
        ref int addedCount,
        short** removedPtrs,
        ref int removedCount)
    {
        if (curBB == oldBB) return;

        ulong added = curBB & ~oldBB;
        ulong removed = oldBB & ~curBB;

        while (added != 0)
        {
            int sq = BitOperations.TrailingZeroCount(added);
            added &= added - 1;
            int idx = pieceBase | (sq ^ sqXor);
            addedPtrs[addedCount++] = weights + ((nint)idx * dim);
        }

        while (removed != 0)
        {
            int sq = BitOperations.TrailingZeroCount(removed);
            removed &= removed - 1;
            int idx = pieceBase | (sq ^ sqXor);
            removedPtrs[removedCount++] = weights + ((nint)idx * dim);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void CopyAcc(short* src, short* dst, int dim)
        => NnueKernel.Current.CopyAcc(src, dst, dim);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ApplyDiffAndDualStore(
        short* cachedAcc,
        short* dstAcc,
        short** addedPtrs,
        int addedCount,
        short** removedPtrs,
        int removedCount,
        int dim)
        => NnueKernel.Current.ApplyDiffAndDualStore(cachedAcc, dstAcc, addedPtrs, addedCount, removedPtrs, removedCount, dim);

    public void Dispose()
    {
        if (!_disposed)
        {
            if (_accBlock != null)
            {
                NativeMemory.AlignedFree(_accBlock);
                _accBlock = null;
            }
            _disposed = true;
        }
    }
}
