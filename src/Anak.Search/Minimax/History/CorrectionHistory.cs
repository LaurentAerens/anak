using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Anak.Core;

namespace Anak.Search;

/// <summary>
/// Pawn structure correction history table.
/// Learns positional evaluation offsets on the fly keyed by [SideToMove, PawnKey].
/// Dimensions: short[2 * 16384], indexed by ((int)side << 14) | ((pawnKey ^ (pawnKey >> 16)) & 16383).
/// </summary>
public sealed class CorrectionHistory
{
    public const int TableSizePerColor = 16384;
    public const int TableMask = 16383;
    public const int TotalTableSize = TableSizePerColor * 2;
    public static int MaxCorrection { get; set; } = SearchHeuristics.TunedCorrHistMax;
    public const int ScaleFactor = 128;
    public static int WeightDivisor { get; set; } = SearchHeuristics.TunedCorrHistDivisor;

    private readonly short[] _table = new short[TotalTableSize];
    private readonly short[] _whiteNonPawnTable = new short[TotalTableSize];
    private readonly short[] _blackNonPawnTable = new short[TotalTableSize];
    private readonly short[] _contTable = new short[2 * 16 * 64];
    private readonly short[] _cont2Table = new short[2 * 16 * 64];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int GetContIndex(Color side, Piece prev1Piece, Square prev1To) =>
        ((int)side << 10) | ((int)prev1Piece << 6) | (int)prev1To;

    /// <summary>
    /// Computes the dense table index from the side to move and 64-bit pawn hash key.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int GetIndex(Color side, ulong pawnKey)
    {
        return ((int)side << 14) | (int)((pawnKey ^ (pawnKey >> 16)) & (ulong)TableMask);
    }

    /// <summary>
    /// Overload for backwards compatibility / default White indexing.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int GetIndex(ulong pawnKey)
    {
        return GetIndex(Color.White, pawnKey);
    }

    /// <summary>
    /// Computes or retrieves the 64-bit Zobrist key of the pawn structure on the board in O(1) when incrementally maintained.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong ComputePawnKey(in Board board)
    {
        return (board.PawnKey != 0UL || board.Pawns == 0UL)
            ? board.PawnKey
            : Zobrist.ComputePawnKey(in board);
    }

    /// <summary>
    /// Gets the evaluation correction for the given side and pawn key (in centipawns, clamped to [-MaxCorrection, MaxCorrection]).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int GetCorrection(Color side, ulong pawnKey)
    {
        return Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_table), GetIndex(side, pawnKey)) / ScaleFactor;
    }

    /// <summary>
    /// Gets the evaluation correction for the pawn structure of the board based on side to move.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int GetCorrection(in Board board)
    {
        return GetCorrection(board.SideToMove, ComputePawnKey(in board));
    }

    /// <summary>
    /// Overload for backwards compatibility / tests (defaults to White).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int GetCorrection(ulong pawnKey)
    {
        return GetCorrection(Color.White, pawnKey);
    }

    /// <summary>
    /// Gets the blended evaluation correction from pawn, non-pawn (white/black), and continuation correction histories.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int GetIndexWithSideOffset(int sideOffset, ulong key)
    {
        return sideOffset | (int)((key ^ (key >> 16)) & (ulong)TableMask);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int GetCorrection(in Board board, Piece prev1Piece, Square prev1To, Piece prev2Piece = Piece.None, Square prev2To = Square.None)
    {
        Color side = board.SideToMove;
        int sideOffset = (int)side << 14;
        int pawnCorr = Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_table), GetIndexWithSideOffset(sideOffset, board.PawnKey));
        int whiteNpCorr = Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_whiteNonPawnTable), GetIndexWithSideOffset(sideOffset, board.WhiteNonPawnKey));
        int blackNpCorr = Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_blackNonPawnTable), GetIndexWithSideOffset(sideOffset, board.BlackNonPawnKey));
        int contCorr = (prev1Piece != Piece.None && prev1To != Square.None)
            ? Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_contTable), GetContIndex(side, prev1Piece, prev1To))
            : 0;
        int cont2Corr = (prev2Piece != Piece.None && prev2To != Square.None)
            ? Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_cont2Table), GetContIndex(side, prev2Piece, prev2To))
            : 0;

        return (pawnCorr + whiteNpCorr + blackNpCorr + contCorr + (cont2Corr >> 1)) / (ScaleFactor * 2);
    }

    /// <summary>
    /// Gets the adjusted static evaluation offset by blended pawn, non-pawn, and continuation correction history.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int GetAdjustedEval(in Board board, Piece prev1Piece, Square prev1To, int staticEval)
    {
        return staticEval + GetCorrection(in board, prev1Piece, prev1To);
    }

    /// <summary>
    /// Gets the adjusted static evaluation offset including 2-ply continuation correction history.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int GetAdjustedEval(in Board board, Piece prev1Piece, Square prev1To, Piece prev2Piece, Square prev2To, int staticEval)
    {
        return staticEval + GetCorrection(in board, prev1Piece, prev1To, prev2Piece, prev2To);
    }

    /// <summary>
    /// Gets the adjusted static evaluation offset by pawn correction history.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int GetAdjustedEval(Color side, ulong pawnKey, int staticEval)
    {
        return staticEval + GetCorrection(side, pawnKey);
    }

    /// <summary>
    /// Gets the adjusted static evaluation offset by pawn correction history for the board.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int GetAdjustedEval(in Board board, int staticEval)
    {
        return staticEval + GetCorrection(board.SideToMove, ComputePawnKey(in board));
    }

    /// <summary>
    /// Overload for backwards compatibility / tests (defaults to White).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int GetAdjustedEval(ulong pawnKey, int staticEval)
    {
        return staticEval + GetCorrection(Color.White, pawnKey);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void UpdateEntry(ref short entry, int target, int weight, int div)
    {
        int current = entry;
        int delta = (target - current) * weight;
        int step = div == SearchHeuristics.TunedCorrHistDivisor
            ? delta / SearchHeuristics.TunedCorrHistDivisor
            : delta / div;
        entry = (short)(current + step);
    }

    /// <summary>
    /// Updates pawn, white/black non-pawn, and continuation correction histories weighted by search depth.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Update(in Board board, Piece prev1Piece, Square prev1To, int depth, int searchScore, int rawEval, Piece prev2Piece = Piece.None, Square prev2To = Square.None)
    {
        int diff = Math.Clamp(searchScore - rawEval, -MaxCorrection, MaxCorrection);
        int target = diff * ScaleFactor;
        int weight = Math.Min(depth * 32, 512);
        int div = WeightDivisor;
        Color side = board.SideToMove;
        int sideOffset = (int)side << 14;

        UpdateEntry(ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_table), GetIndexWithSideOffset(sideOffset, board.PawnKey)), target, weight, div);
        UpdateEntry(ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_whiteNonPawnTable), GetIndexWithSideOffset(sideOffset, board.WhiteNonPawnKey)), target, weight, div);
        UpdateEntry(ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_blackNonPawnTable), GetIndexWithSideOffset(sideOffset, board.BlackNonPawnKey)), target, weight, div);

        if (prev1Piece != Piece.None && prev1To != Square.None)
        {
            UpdateEntry(ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_contTable), GetContIndex(side, prev1Piece, prev1To)), target, weight, div);
        }

        if (prev2Piece != Piece.None && prev2To != Square.None)
        {
            UpdateEntry(ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_cont2Table), GetContIndex(side, prev2Piece, prev2To)), target, weight >> 1, div);
        }
    }

    /// <summary>
    /// Updates the pawn correction history offset using exponential moving average weighted by search depth.
    /// Uses unadjusted raw static evaluation so that the learned offset converges to the true evaluation error (searchScore - rawEval).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Update(Color side, ulong pawnKey, int depth, int searchScore, int rawEval)
    {
        int diff = Math.Clamp(searchScore - rawEval, -MaxCorrection, MaxCorrection);
        int target = diff * ScaleFactor;
        int weight = Math.Min(depth * 32, 512);

        int index = GetIndex(side, pawnKey);
        UpdateEntry(ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_table), index), target, weight, WeightDivisor);
    }

    /// <summary>
    /// Updates the pawn correction history offset using board pawn structure and side to move, weighted by depth.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Update(in Board board, int depth, int searchScore, int rawEval)
    {
        Update(board.SideToMove, ComputePawnKey(in board), depth, searchScore, rawEval);
    }

    /// <summary>
    /// Overload for backward compatibility / tests (defaults to White).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Update(ulong pawnKey, int depth, int searchScore, int rawEval)
    {
        Update(Color.White, pawnKey, depth, searchScore, rawEval);
    }

    /// <summary>
    /// Overload for backward compatibility / tests (defaults depth to 1).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Update(Color side, ulong pawnKey, int searchScore, int rawEval)
    {
        Update(side, pawnKey, 1, searchScore, rawEval);
    }

    /// <summary>
    /// Overload for backward compatibility / tests (defaults to White, depth 1).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Update(ulong pawnKey, int searchScore, int rawEval)
    {
        Update(Color.White, pawnKey, 1, searchScore, rawEval);
    }

    /// <summary>
    /// Overload for backward compatibility / tests (defaults depth to 1).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Update(in Board board, int searchScore, int rawEval)
    {
        Update(in board, 1, searchScore, rawEval);
    }

    /// <summary>
    /// Clears the correction history table.
    /// </summary>
    public void Clear()
    {
        Array.Clear(_table);
        Array.Clear(_whiteNonPawnTable);
        Array.Clear(_blackNonPawnTable);
        Array.Clear(_contTable);
        Array.Clear(_cont2Table);
    }
}
