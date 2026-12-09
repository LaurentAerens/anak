using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using Anak.Core;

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
    {
        nuint i = 0;
        nuint uDim = (nuint)dim;
        if (Avx512BW.IsSupported && uDim >= 128)
        {
            for (; i <= uDim - 128; i += 128)
            {
                Vector512.Load(src + i).Store(dst + i);
                Vector512.Load(src + i + 32).Store(dst + i + 32);
                Vector512.Load(src + i + 64).Store(dst + i + 64);
                Vector512.Load(src + i + 96).Store(dst + i + 96);
            }
        }
        else if (Avx2.IsSupported && uDim >= 64)
        {
            for (; i <= uDim - 64; i += 64)
            {
                Vector256.Load(src + i).Store(dst + i);
                Vector256.Load(src + i + 16).Store(dst + i + 16);
                Vector256.Load(src + i + 32).Store(dst + i + 32);
                Vector256.Load(src + i + 48).Store(dst + i + 48);
            }
        }
        else if (Vector128.IsHardwareAccelerated && uDim >= 32)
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
    private static void ApplyDiffAndDualStore(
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

        if (Avx512BW.IsSupported && uDim >= 256)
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
        else if (Avx2.IsSupported && uDim >= 128)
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
        else if (Vector128.IsHardwareAccelerated && uDim >= 32)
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
