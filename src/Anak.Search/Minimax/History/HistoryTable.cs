using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Anak.Core;

namespace Anak.Search;

/// <summary>
/// Butterfly history table tracking move success frequencies across all depths.
/// Flattened 1D array indexed by ((side << 12) | (from << 6) | to) for zero-multiplication,
/// single-instruction addressing and eliminated multidimensional bounds checks.
/// Updates use gravity-based damping to bound scores within [-16384, 16384].
/// </summary>
public sealed class HistoryTable
{
    public const int MaxHistory = 16384;
    private const int TableSize = 2 * 64 * 64;
    private const int PawnThreatTableSize = 2 * 4 * 64 * 64;
    private readonly short[] _table = new short[TableSize];
    private readonly short[] _pawnThreatTable = new short[PawnThreatTableSize];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int GetIndex(Color side, Square from, Square to) =>
        ((int)side << 12) | ((int)to << 6) | (int)from;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int GetIndex(Color side, Move move) =>
        ((int)side << 12) | (move.RawValue & 0xFFF);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int GetPawnThreatIndex(Color side, Move move, ulong enemyPawnThreats)
    {
        int fromT = (int)((enemyPawnThreats >> (int)move.From) & 1UL);
        int toT = (int)((enemyPawnThreats >> (int)move.To) & 1UL);
        return ((int)side << 14) | (fromT << 13) | (toT << 12) | (move.RawValue & 0xFFF);
    }

    /// <summary>
    /// Computes the bitboard of all squares attacked by enemy pawns in O(1) (two bitshifts, zero loops).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong ComputeEnemyPawnThreats(in Board board)
    {
        Color enemy = board.SideToMove.Opponent();
        ulong pawns = board.Pawns & (enemy == Color.White ? board.White : board.Black);
        return enemy == Color.White
            ? Bitboard.WhitePawnEastAttacks(pawns) | Bitboard.WhitePawnWestAttacks(pawns)
            : Bitboard.BlackPawnEastAttacks(pawns) | Bitboard.BlackPawnWestAttacks(pawns);
    }

    /// <summary>
    /// Gets the butterfly history score for a given side, from-square, and to-square.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int GetScore(Color side, Square from, Square to)
    {
        return Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_table), GetIndex(side, from, to));
    }

    /// <summary>
    /// Gets the butterfly history score for a move.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int GetScore(Color side, Move move)
    {
        return Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_table), GetIndex(side, move));
    }

    /// <summary>
    /// Gets the blended base + pawn-threat butterfly history score for a move.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int GetScore(Color side, Move move, ulong enemyPawnThreats)
    {
        int baseScore = Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_table), GetIndex(side, move));
        int threatScore = Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_pawnThreatTable), GetPawnThreatIndex(side, move, enemyPawnThreats));
        return (baseScore + threatScore) >> 1;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ref short GetBaseSlice(Color side) =>
        ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_table), (int)side << 12);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ref short GetPawnThreatSlice(Color side) =>
        ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_pawnThreatTable), (int)side << 14);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int GetScoreFromSlices(ref short baseSlice, ref short threatSlice, Move move, ulong enemyPawnThreats)
    {
        int raw12 = move.RawValue & 0xFFF;
        int baseScore = Unsafe.Add(ref baseSlice, raw12);
        int fromT = (int)((enemyPawnThreats >> (int)move.From) & 1UL);
        int toT = (int)((enemyPawnThreats >> (int)move.To) & 1UL);
        int threatScore = Unsafe.Add(ref threatSlice, (fromT << 13) | (toT << 12) | raw12);
        return (baseScore + threatScore) >> 1;
    }

    /// <summary>
    /// Updates the history score with gravity damping:
    /// val += bonus - (val * |bonus| / 16384)
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Update(Color side, Square from, Square to, int bonus)
    {
        ref short val = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_table), GetIndex(side, from, to));
        val = (short)(val + bonus - ((val * Math.Abs(bonus)) / MaxHistory));
    }

    /// <summary>
    /// Updates the history score for a move with gravity damping.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Update(Color side, Move move, int bonus)
    {
        ref short val = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_table), GetIndex(side, move));
        val = (short)(val + bonus - ((val * Math.Abs(bonus)) / MaxHistory));
    }

    /// <summary>
    /// Updates both the base and pawn-threat butterfly history scores for a move with gravity damping.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Update(Color side, Move move, ulong enemyPawnThreats, int bonus)
    {
        int absBonus = Math.Abs(bonus);
        ref short baseVal = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_table), GetIndex(side, move));
        baseVal = (short)(baseVal + bonus - ((baseVal * absBonus) / MaxHistory));

        ref short threatVal = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_pawnThreatTable), GetPawnThreatIndex(side, move, enemyPawnThreats));
        threatVal = (short)(threatVal + bonus - ((threatVal * absBonus) / MaxHistory));
    }

    public static int BonusSlope { get; set; } = SearchHeuristics.TunedHistoryBonusSlope;
    public static int BonusOffset { get; set; } = SearchHeuristics.TunedHistoryBonusOffset;
    public static int MaxBonus { get; set; } = 1995;
    public static int MaxMalus { get; set; } = 2011;

    /// <summary>
    /// Computes history bonus based on search depth.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int CalculateBonus(int depth)
    {
        return Math.Min(Math.Max(0, BonusSlope * depth - BonusOffset), MaxBonus);
    }

    /// <summary>
    /// Computes capped history malus for failed quiet moves.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int CalculateMalus(int depth)
    {
        return Math.Min(CalculateBonus(depth), MaxMalus);
    }

    /// <summary>
    /// Clears the history table.
    /// </summary>
    public void Clear()
    {
        Array.Clear(_table);
        Array.Clear(_pawnThreatTable);
    }
}
