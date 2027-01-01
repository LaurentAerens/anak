using System.Numerics;
using System.Runtime.CompilerServices;
using Anak.Core;

namespace Anak.Search;

/// <summary>
/// Pre-computed search heuristics and topology-adaptive pruning helpers.
/// Implements:
/// - Logarithmic Late Move Reduction (LMR) table pre-computed via: 0.75 + ln(depth) * ln(moveIndex) / 2.25
/// - Topology-adaptive LMR and NMP adjustments based on PawnTopology openness
/// - Dynamic Null Move Pruning (NMP) reduction with zugzwang verification
/// - Static Null Move / Reverse Futility and Razor pruning margins
/// </summary>
public static class SearchHeuristics
{
    public const int MaxLmrDepth = 128;
    public const int MaxLmrMoves = 128;

    // SPSA Tuned Search Parameters (from live engine self-play on v1.2.21 - v2.0.32)
    public const int TunedLmrBase = 83;             // v2.0.32: 84, SPSA core: 83
    public const int TunedLmrDivision = 220;        // v2.0.32: 225, SPSA core: 220
    public const int TunedRfpMargin = 76;           // v2.0.32: 75, SPSA core: 76
    public const int TunedNmpBase = 5;              // v2.0.32: 4, SPSA core: 5
    public const int TunedAspirationDelta = 11;     // v2.0.32: 12, SPSA core: 11
    public const int TunedHistoryThreshold = 2125;  // v2.0.35: 2139, SPSA history: 2125
    public const int TunedRfpImprovingMultiplier = 108; // v1.3.35: 109, SPSA core: 108
    public const int TunedSingularMargin = 4;           // v2.0.34: 6, SPSA extensions: 4
    public const int TunedQsDeltaMargin = 192;          // v2.0.33: 190, SPSA pruning: 192
    public const int TunedQsSeeHistDiv = 58;            // v2.0.33: 64, SPSA pruning: 58
    public const int TunedCorrHistDivisor = 2015;       // v2.0.35: 2031, SPSA history: 2015
    public const int TunedCorrHistMax = 131;           // v2.0.35: 126, SPSA history: 131
    public const int TunedFutilityMarginD1D2 = 144;    // v2.0.33: 149, SPSA pruning: 144
    public const int TunedFutilityMarginD3 = 127;      // v2.0.33: 125, SPSA pruning: 127
    public const int TunedExtFutilityBase = 121;       // v2.0.33: 120, SPSA pruning: 121
    public const int TunedExtFutilityMargin = 90;      // Extended LMR-depth futility slope (depth 4..8)
    public const int TunedLmpBase = 3;                 // v2.0.33: 4, SPSA pruning: 3
    public const int TunedLmpMultiplier = 4;           // v2.0.33: 3, SPSA pruning: 4
    public const int TunedSeeCaptureMargin = 66;       // v2.0.33: 63, SPSA pruning: 66
    public const int TunedSeeQuietMargin = 32;         // v2.0.33: 35, SPSA pruning: 32
    public const int TunedRazorMargin = 300;           // v2.0.33: 301, SPSA pruning: 300
    public const int TunedProbCutMargin = 181;         // v2.0.33: 180, SPSA pruning: 181
    public const int TunedIirMinDepth = 3;             // v2.0.34: 4, SPSA extensions: 3
    public const int TunedIirDepthDiff = 4;            // v1.3.30: IIR stale TT entry depth gap

    // Fractional 1024-scaled LMR adjustments (v1.3.26, v1.3.27, v1.3.33, SPSA lmr)
    public const int TunedLmrPv = 1000;
    public const int TunedLmrImproving = 1039;
    public const int TunedLmrCutNode = 1014;
    public const int TunedLmrTtCapture = 1050;
    public const int TunedLmrCounterMove = 1026;
    public const int TunedLmrKingRing = 536;           // v1.3.27: middlegame king-ring aggression
    public const int TunedLmrOpponentWorsening = 248;  // v1.3.33: opponentWorsening fractional nudge
    public const int TunedLmrStatDiv = 9;              // v1.3.26: statScore / 9

    // History dynamics (v1.3.28, v1.3.31, v2.0.35 SPSA history)
    public const int TunedHistoryBonusSlope = 298;     // HistoryTable.CalculateBonus: slope * depth - offset
    public const int TunedHistoryBonusOffset = 251;
    public const int TunedHighMarginHistoryThreshold = 140; // v1.3.28: score > beta + threshold
    public const int TunedFailLowParentBonusPct = 25;       // v1.3.31: bonus >> 2 (25%)

    /// <summary>
    /// Pre-computed LMR reduction table: [depth, moveIndex].
    /// </summary>
    public static readonly int[,] LmrTable = new int[MaxLmrDepth, MaxLmrMoves];

    static SearchHeuristics()
    {
        for (int depth = 1; depth < MaxLmrDepth; depth++)
        {
            for (int moves = 1; moves < MaxLmrMoves; moves++)
            {
                double reduction = (TunedLmrBase / 100.0) + (Math.Log(depth) * Math.Log(moves) / (TunedLmrDivision / 100.0));
                LmrTable[depth, moves] = (int)reduction;
            }
        }
    }

    /// <summary>
    /// Gets the base LMR reduction for a given depth and move index.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int GetBaseLmr(int depth, int moveIndex)
    {
        int d = Math.Clamp(depth, 0, MaxLmrDepth - 1);
        int m = Math.Clamp(moveIndex, 0, MaxLmrMoves - 1);
        return LmrTable[d, m];
    }

    /// <summary>
    /// Gets the base LMR reduction for a given depth and move count (alias for GetBaseLmr).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int GetLmrReduction(int depth, int moveCount) => GetBaseLmr(depth, moveCount);

    /// <summary>
    /// Computes topology-adaptive LMR reduction adjusted for openness, PV status, and tactical context.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int AdjustLmr(int baseReduction, float openness, bool isPv = false, bool isTactical = false, bool inCheck = false)
    {
        if (inCheck || baseReduction <= 0) return 0;

        int r = baseReduction;

        // Reduce LMR for PV nodes
        if (isPv)
        {
            r = Math.Max(0, r - 1);
        }

        // Reduce LMR for tactical or capture moves
        if (isTactical)
        {
            r = Math.Max(0, r - 1);
        }

        // Open Structures (>= 0.55): tactics are sharper, reduce quiet move reductions
        if (openness >= 0.55f)
        {
            r = Math.Max(0, r - 1);
        }
        // Closed Structures (< 0.40): quiet maneuvers dominate, safely increase reduction
        else if (openness < 0.40f)
        {
            r += 1;
        }

        return Math.Max(0, r);
    }

    /// <summary>
    /// Alias for AdjustLmr.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int AdjustLmrForTopology(int baseReduction, float openness, bool isPv = false, bool isTactical = false, bool inCheck = false)
        => AdjustLmr(baseReduction, openness, isPv, isTactical, inCheck);

    /// <summary>
    /// Computes dynamic Null-Move Pruning (NMP) reduction:
    /// R = nmpBase + depth / 6 + (eval - beta) / 200, adjusted for board openness.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int GetNmpReduction(int depth, int eval, int beta, float openness, int nmpBase = TunedNmpBase)
    {
        int baseR = nmpBase + (depth / 6);
        int evalMargin = Math.Clamp((eval - beta) / 200, 0, 3);
        int r = baseR + evalMargin;

        // In open positions with high tactical volatility, be more cautious with NMP
        if (openness >= 0.55f)
        {
            r = Math.Max(2, r - 1);
        }
        // In locked/closed structures, maneuvering is slow, aggressive NMP is safe
        else if (openness < 0.40f && depth >= 8)
        {
            r += 1;
        }

        return Math.Clamp(r, 1, depth);
    }

    /// <summary>
    /// Checks whether the side to move has non-pawn material (Knights, Bishops, Rooks, Queens).
    /// Used to prevent catastrophic zugzwang blunders in Null-Move Pruning.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool HasNonPawnMaterial(in Board board, Color side)
    {
        ulong sidePieces = side == Color.White ? board.White : board.Black;
        ulong nonPawnNonKing = sidePieces & ~board.Pawns & ~board.Kings;
        return nonPawnNonKing != 0;
    }
}
