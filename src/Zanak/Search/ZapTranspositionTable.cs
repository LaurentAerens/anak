using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using Anak.Core;

namespace Zanak.Search;

[StructLayout(LayoutKind.Sequential, Pack = 2, Size = 16)]
public struct ZapTTEntry
{
    public ulong Key;
    public Move BestMove;
    public short Score;
    public byte Depth;
    public byte Age;
    public byte Flags;
    private readonly byte _pad;

    public readonly bool IsValid
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => Key != 0 && Depth > 0;
    }
}

[StructLayout(LayoutKind.Sequential, Size = 64)]
public struct ZapTTCluster
{
    public ZapTTEntry Entry0;
    public ZapTTEntry Entry1;
    public ZapTTEntry Entry2;
    public ZapTTEntry Entry3;
}

/// <summary>
/// Cacheline-aligned (64-byte) lock-free transposition table for Zanak.
/// </summary>
public sealed unsafe class ZapTranspositionTable : IDisposable
{
    private ZapTTCluster* _clusters;
    private ulong _clusterCount;
    private ulong _mask;
    private byte _currentAge;

    public const int DefaultSizeMb = 64;

    public int SizeMb => (int)((_clusterCount * 64) / (1024 * 1024));
    public ulong EntryCount => _clusterCount * 4;
    public byte CurrentAge => _currentAge;

    public ZapTranspositionTable(int sizeMb = DefaultSizeMb)
    {
        Resize(sizeMb);
    }

    ~ZapTranspositionTable()
    {
        Dispose();
    }

    public void Dispose()
    {
        if (_clusters != null)
        {
            NativeMemory.AlignedFree(_clusters);
            _clusters = null;
        }
        GC.SuppressFinalize(this);
    }

    public void Resize(int sizeMb)
    {
        if (sizeMb <= 0) sizeMb = DefaultSizeMb;

        long targetBytes = (long)sizeMb * 1024 * 1024;
        long targetClusters = targetBytes / 64;

        if (!BitOperations.IsPow2((ulong)targetClusters))
        {
            targetClusters = (long)BitOperations.RoundUpToPowerOf2((ulong)targetClusters);
            if ((targetClusters * 64) > targetBytes && targetClusters > 1)
            {
                targetClusters >>= 1;
            }
        }

        if (targetClusters < 1024) targetClusters = 1024;

        if (_clusters != null)
        {
            NativeMemory.AlignedFree(_clusters);
            _clusters = null;
        }

        _clusterCount = (ulong)targetClusters;
        _mask = _clusterCount - 1;

        nuint byteSize = (nuint)(_clusterCount * 64);
        _clusters = (ZapTTCluster*)NativeMemory.AlignedAlloc(byteSize, 64);
        NativeMemory.Clear(_clusters, byteSize);
        _currentAge = 1;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void NewSearch()
    {
        _currentAge++;
        if (_currentAge == 0) _currentAge = 1;
    }

    public void Clear()
    {
        if (_clusters != null && _clusterCount > 0)
        {
            NativeMemory.Clear(_clusters, (nuint)(_clusterCount * 64));
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private ref ZapTTCluster GetCluster(ulong key)
    {
        ulong index = key & _mask;
        return ref _clusters[index];
    }

    /// <summary>
    /// Prefetches the 64-byte TT cluster for the given Zobrist key into CPU L1/L2 cache.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Prefetch(ulong key)
    {
        if (Sse.IsSupported)
        {
            Sse.Prefetch0(_clusters + (key & _mask));
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryGet(ulong key, out ZapTTEntry entry)
    {
        ref ZapTTCluster cluster = ref GetCluster(key);

        if (cluster.Entry0.Key == key && cluster.Entry0.IsValid) { entry = cluster.Entry0; return true; }
        if (cluster.Entry1.Key == key && cluster.Entry1.IsValid) { entry = cluster.Entry1; return true; }
        if (cluster.Entry2.Key == key && cluster.Entry2.IsValid) { entry = cluster.Entry2; return true; }
        if (cluster.Entry3.Key == key && cluster.Entry3.IsValid) { entry = cluster.Entry3; return true; }

        entry = default;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool TryUpdateMatchingSlot(ref ZapTTEntry slot, ulong key, Move bestMove, byte depth, short score, byte flags)
    {
        if (slot.Key != key) return false;

        // Never overwrite a same-search deeper or higher-confidence agent-verified entry,
        // and never let an unverified greedy probe (flags == 1) overwrite any agent-verified entry.
        if (slot.Flags >= 2 &&
            ((flags < 2 && !slot.BestMove.IsNull) ||
             (slot.Age == _currentAge &&
              (flags < slot.Flags || (flags == slot.Flags && depth < slot.Depth)))))
        {
            return true;
        }
        slot.Key = key;
        if (!bestMove.IsNull) slot.BestMove = bestMove;
        slot.Depth = depth;
        slot.Score = score;
        slot.Age = _currentAge;
        slot.Flags = flags;
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int ReplacementValue(in ZapTTEntry entry) =>
        (entry.Age == _currentAge ? 512 : 0) + (entry.Flags >= 3 ? 384 : entry.Flags >= 2 ? 256 : 0) + entry.Depth;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Store(ulong key, Move bestMove, byte depth, short score, byte flags = 1)
    {
        ref ZapTTCluster cluster = ref GetCluster(key);

        if (TryUpdateMatchingSlot(ref cluster.Entry0, key, bestMove, depth, score, flags)) return;
        if (TryUpdateMatchingSlot(ref cluster.Entry1, key, bestMove, depth, score, flags)) return;
        if (TryUpdateMatchingSlot(ref cluster.Entry2, key, bestMove, depth, score, flags)) return;
        if (TryUpdateMatchingSlot(ref cluster.Entry3, key, bestMove, depth, score, flags)) return;

        // Replacement: protect current-age completed (flags == 3), agent-verified (flags == 2), and deeper entries
        int val0 = ReplacementValue(in cluster.Entry0);
        int val1 = ReplacementValue(in cluster.Entry1);
        int val2 = ReplacementValue(in cluster.Entry2);
        int val3 = ReplacementValue(in cluster.Entry3);

        ref ZapTTEntry target = ref cluster.Entry0;
        int bestVal = val0;
        if (val1 < bestVal) { bestVal = val1; target = ref cluster.Entry1; }
        if (val2 < bestVal) { bestVal = val2; target = ref cluster.Entry2; }
        if (val3 < bestVal) { target = ref cluster.Entry3; }

        target.Key = key;
        target.BestMove = bestMove;
        target.Depth = depth;
        target.Score = score;
        target.Age = _currentAge;
        target.Flags = flags;
    }
}
