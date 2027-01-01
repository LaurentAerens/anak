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
    public const int TunedHistoryThreshold = 2139;  // default: 2101, SPSA-tuned: 2139 (SearchRoot LMR)
    public const int TunedRfpImprovingMultiplier = 108; // v1.3.35: 109, SPSA core: 108
    public const int TunedSingularMargin = 6;           // default: 6
    public const int TunedQsDeltaMargin = 190;          // v1.2.21: 188, SPSA: 190
    public const int TunedQsSeeHistDiv = 64;            // v1.3.32: -(capHist >> 6)
    public const int TunedCorrHistDivisor = 2031;       // v1.1.x: 2028, v1.2.0 SPSA: 2031
    public const int TunedCorrHistMax = 126;           // v1.1.x: 110, v1.2.0 SPSA: 126
    public const int TunedFutilityMarginD1D2 = 149;    // v1.2.21: 150, SPSA: 149
    public const int TunedFutilityMarginD3 = 125;      // v1.2.21: 124, SPSA: 125
    public const int TunedExtFutilityBase = 120;       // Extended LMR-depth futility base (depth 4..8)
    public const int TunedExtFutilityMargin = 90;      // Extended LMR-depth futility slope (depth 4..8)
    public const int TunedLmpBase = 4;                 // default: 3, SPSA-tuned: 4
    public const int TunedLmpMultiplier = 3;           // v1.2.21: 2, SPSA: 3
    public const int TunedSeeCaptureMargin = 63;       // v1.2.21: 61, SPSA: 63
    public const int TunedSeeQuietMargin = 35;         // v1.2.21: 34, SPSA: 35
    public const int TunedRazorMargin = 301;           // v1.2.21: 300, SPSA: 301
    public const int TunedProbCutMargin = 180;         // ProbCut beta margin
    public const int TunedIirMinDepth = 4;             // v1.3.30: IIR min depth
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

    // History dynamics (v1.3.28, v1.3.31)
    public const int TunedHistoryBonusSlope = 300;     // HistoryTable.CalculateBonus: slope * depth - offset
    public const int TunedHistoryBonusOffset = 250;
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
