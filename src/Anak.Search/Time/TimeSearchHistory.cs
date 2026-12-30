using System.Numerics;
using Anak.Core;

namespace Anak.Search;

/// <summary>
/// Zero-allocation per-game rolling search history used by <see cref="TimeNet"/> inference
/// in normal builds. Mirrors Phase 1 cold-start defaults and feature formulas byte-for-byte.
/// </summary>
public sealed class TimeSearchHistory
{
    private const int EvalWindow = 5;
    private readonly int[] _absDeltas = new int[EvalWindow];
    private int _deltaCount;
    private int _deltaIndex;

    public bool HasPreviousMove { get; private set; }
    public int InitialClockMs { get; private set; }
    public int PrevDepth { get; private set; }
    public int PrevActualMs { get; private set; }
    public int PrevSoftLimitMs { get; private set; }
    public int PrevHardLimitMs { get; private set; }
    public int PrevBestMoveChanges { get; private set; }
    public float PrevBestMoveNodeFraction { get; private set; } = 0.65f;
    public int PrevRootEvalCp { get; private set; }
    public int PrevOppRemainingMs { get; private set; }
    public bool HasPrevOppRemaining { get; private set; }
    public int ConsecutiveStableMoves { get; private set; }
    public bool PrevCrisisFlag { get; private set; }

    public void Reset()
    {
        Array.Clear(_absDeltas);
        _deltaCount = 0;
        _deltaIndex = 0;
        HasPreviousMove = false;
        InitialClockMs = 0;
        PrevDepth = 0;
        PrevActualMs = 0;
        PrevSoftLimitMs = 0;
        PrevHardLimitMs = 0;
        PrevBestMoveChanges = 0;
        PrevBestMoveNodeFraction = 0.65f;
        PrevRootEvalCp = 0;
        PrevOppRemainingMs = 0;
        HasPrevOppRemaining = false;
        ConsecutiveStableMoves = 0;
        PrevCrisisFlag = false;
    }

    public int CaptureInitialClock(int remainingMs)
    {
        if (InitialClockMs <= 0 && remainingMs > 0)
        {
            InitialClockMs = remainingMs;
        }
        return InitialClockMs > 0 ? InitialClockMs : remainingMs;
    }

    public void PopulateFeatures(
        Span<float> dst,
        in Board board,
        int remainingMs,
        int oppRemainingMs,
        int incrementMs,
        int movesToGo,
        int legalMoveCount,
        int tacticalMoveCount,
        bool inCheck,
        int staticEvalCp,
        bool ttHit,
        int ttDepth,
        float pawnOpenness,
        int oppIncrementMs = -1,
        int ttScoreCp = 0,
        bool ttMoveIsTactical = false,
        bool ttBoundExact = false,
        int threadCount = 1)
    {
        // Clock (0..3)
        dst[0] = MathF.Log10(Math.Max(remainingMs, 10)) / 6.0f;
        dst[1] = Math.Clamp((float)Math.Max(incrementMs, 0) / Math.Max(remainingMs, 1), 0.0f, 1.0f);
        int oppClamped = Math.Max(oppRemainingMs, 0);
        dst[2] = MathF.Tanh((float)(remainingMs - oppClamped) / Math.Max(remainingMs + oppClamped, 1000));
        dst[3] = Math.Clamp((movesToGo > 0 ? movesToGo : 30) / 50.0f, 0.0f, 1.0f);

        // Board & Root Movegen (4..19)
        int sideIdx = board.SideToMove == Color.White ? 0 : 1;
        int ply = Math.Max(0, (board.FullmoveNumber - 1) * 2 + sideIdx);
        dst[4] = Math.Clamp(ply / 120.0f, 0.0f, 1.0f);

        int nCount = BitOperations.PopCount(board.Knights);
        int bCount = BitOperations.PopCount(board.Bishops);
        int rCount = BitOperations.PopCount(board.Rooks);
        int qCount = BitOperations.PopCount(board.Queens);
        int pCount = BitOperations.PopCount(board.Pawns);
        int totalPieces = BitOperations.PopCount(board.Occupied);

        dst[5] = Math.Clamp((nCount + bCount + 2 * rCount + 4 * qCount) / 24.0f, 0.0f, 1.0f);
        dst[6] = Math.Clamp(legalMoveCount / 60.0f, 0.0f, 1.0f);
        dst[7] = (float)tacticalMoveCount / Math.Max(legalMoveCount, 1);
        dst[8] = inCheck ? 1.0f : 0.0f;
        dst[9] = Math.Clamp(pCount / 16.0f, 0.0f, 1.0f);
        dst[10] = Math.Clamp(totalPieces / 32.0f, 0.0f, 1.0f);
        dst[11] = Math.Clamp(qCount / 2.0f, 0.0f, 1.0f);
        dst[12] = MathF.Tanh(Math.Abs(staticEvalCp) / 400.0f);
        dst[13] = 0.0f; // Not known at Init; excluded in pure-Init 21-feature models
        dst[14] = Math.Clamp(pawnOpenness, 0.0f, 1.0f);
        dst[15] = MathF.Tanh(staticEvalCp / 400.0f);
        dst[16] = ttHit ? Math.Clamp(ttDepth / 20.0f, 0.0f, 1.0f) : 0.0f;

        ulong ourMask = board.SideToMove == Color.White ? board.White : board.Black;
        ulong oppMask = board.SideToMove == Color.White ? board.Black : board.White;
        int ourMat =
            BitOperations.PopCount(board.Pawns & ourMask) * 100 +
            BitOperations.PopCount(board.Knights & ourMask) * 320 +
            BitOperations.PopCount(board.Bishops & ourMask) * 330 +
            BitOperations.PopCount(board.Rooks & ourMask) * 500 +
            BitOperations.PopCount(board.Queens & ourMask) * 900;
        int oppMat =
            BitOperations.PopCount(board.Pawns & oppMask) * 100 +
            BitOperations.PopCount(board.Knights & oppMask) * 320 +
            BitOperations.PopCount(board.Bishops & oppMask) * 330 +
            BitOperations.PopCount(board.Rooks & oppMask) * 500 +
            BitOperations.PopCount(board.Queens & oppMask) * 900;
        dst[17] = MathF.Tanh((ourMat - oppMat) / 600.0f);
        dst[18] = Math.Clamp(board.HalfmoveClock / 100.0f, 0.0f, 1.0f);

        ulong nonPawnNonKing = ~(board.Pawns | board.Kings);
        int ourNonPawns = BitOperations.PopCount(ourMask & nonPawnNonKing);
        int allNonPawns = BitOperations.PopCount(board.Occupied & nonPawnNonKing);
        dst[19] = (float)ourNonPawns / Math.Max(allNonPawns, 1);

        // Search History (20..31)
        if (!HasPreviousMove)
        {
            dst[20] = 0.40f;
            dst[21] = 0.333f;
            dst[22] = 0.50f;
            dst[23] = 0.0f;
            dst[24] = 0.65f;
            dst[25] = 0.0f;
            dst[26] = 0.0f;
            dst[27] = 0.15f;
            dst[28] = 0.0f;
            dst[29] = 0.0f;
            dst[30] = 0.0f;
            dst[31] = 0.0f;
        }
        else
        {
            dst[20] = Math.Clamp(PrevDepth / 30.0f, 0.0f, 1.0f);
            dst[21] = Math.Clamp((float)PrevActualMs / Math.Max(PrevSoftLimitMs, 1), 0.0f, 3.0f) / 3.0f;
            dst[22] = Math.Clamp((float)PrevActualMs / Math.Max(PrevHardLimitMs, 1), 0.0f, 1.0f);
            dst[23] = Math.Clamp(PrevBestMoveChanges / 5.0f, 0.0f, 1.0f);
            dst[24] = Math.Clamp(PrevBestMoveNodeFraction, 0.0f, 1.0f);
            dst[25] = MathF.Tanh(ComputeMeanAbsDelta(3) / 100.0f);
            dst[26] = MathF.Tanh(ComputeMeanAbsDelta(5) / 100.0f);

            int oppActualMs = -1;
            if (HasPrevOppRemaining && oppRemainingMs >= 0)
            {
                int effectiveOppInc = oppIncrementMs >= 0 ? oppIncrementMs : incrementMs;
                oppActualMs = Math.Max(0, PrevOppRemainingMs + Math.Max(0, effectiveOppInc) - oppRemainingMs);
            }

            if (oppActualMs >= 0 && PrevOppRemainingMs > 0)
            {
                dst[27] = Math.Clamp((float)oppActualMs / Math.Max(PrevOppRemainingMs, 1), 0.0f, 0.25f) / 0.25f;
                dst[28] = MathF.Tanh(MathF.Log((oppActualMs + 10.0f) / (PrevActualMs + 10.0f)));
            }
            else
            {
                dst[27] = 0.15f;
                dst[28] = 0.0f;
            }

            dst[29] = Math.Clamp(ConsecutiveStableMoves / 10.0f, 0.0f, 1.0f);
            dst[30] = PrevCrisisFlag ? 1.0f : 0.0f;
            dst[31] = MathF.Tanh(PrevRootEvalCp / 400.0f);
        }

        if (dst.Length >= 42)
        {
            PopulateExtendedV2Features(dst, remainingMs, movesToGo, tacticalMoveCount, ttHit, ttDepth, staticEvalCp, ttScoreCp, ttMoveIsTactical, ttBoundExact, threadCount);
        }
    }

    private void PopulateExtendedV2Features(
        Span<float> dst,
        int remainingMs,
        int movesToGo,
        int tacticalMoveCount,
        bool ttHit,
        int ttDepth,
        int staticEvalCp,
        int ttScoreCp,
        bool ttMoveIsTactical,
        bool ttBoundExact,
        int threadCount)
    {
        dst[32] = ttHit ? MathF.Tanh(Math.Abs(ttScoreCp - staticEvalCp) / 150.0f) : 0.0f;
        dst[33] = ttMoveIsTactical ? 1.0f : 0.0f;
        dst[34] = ttBoundExact ? 1.0f : 0.0f;
        int initClk = InitialClockMs > 0 ? InitialClockMs : Math.Max(remainingMs, 1);
        dst[35] = Math.Clamp((float)remainingMs / Math.Max(initClk, 1), 0.0f, 2.0f);
        dst[36] = MathF.Log2(Math.Max(1, threadCount)) / 6.0f;
        dst[37] = ttHit ? 1.0f : 0.0f;
        dst[38] = HasPreviousMove && ttHit ? Math.Clamp((ttDepth - PrevDepth) / 10.0f, -1.0f, 1.0f) : 0.0f;
        dst[39] = Math.Clamp(tacticalMoveCount / 20.0f, 0.0f, 1.0f);
        // Cyclic moves-to-go split features (sharp resolution near movestogo=1..5)
        dst[40] = movesToGo > 0 ? 1.0f : 0.0f;
        dst[41] = movesToGo > 0 ? 1.0f / Math.Max(1, movesToGo) : 0.0f;
    }

    public int ComputeEvalDelta(int currentRootEvalCp)
    {
        return HasPreviousMove ? currentRootEvalCp - PrevRootEvalCp : 0;
    }

    public void RecordMove(
        int completedDepth,
        int actualMs,
        int baseSoftLimitMs,
        int hardLimitMs,
        int bestMoveChanges,
        float bestMoveNodeFraction,
        int rootEvalCp,
        int oppRemainingMs,
        bool hadCrisis,
        bool isMateScore)
    {
        if (HasPreviousMove && !isMateScore)
        {
            int absDelta = Math.Abs(rootEvalCp - PrevRootEvalCp);
            _absDeltas[_deltaIndex] = Math.Min(absDelta, 2000);
            _deltaIndex = (_deltaIndex + 1) % EvalWindow;
            if (_deltaCount < EvalWindow) _deltaCount++;
        }

        HasPreviousMove = true;
        PrevDepth = completedDepth;
        PrevActualMs = actualMs;
        PrevSoftLimitMs = baseSoftLimitMs;
        PrevHardLimitMs = hardLimitMs;
        PrevBestMoveChanges = bestMoveChanges;
        PrevBestMoveNodeFraction = bestMoveNodeFraction;
        if (!isMateScore)
        {
            PrevRootEvalCp = rootEvalCp;
        }
        if (oppRemainingMs >= 0)
        {
            PrevOppRemainingMs = oppRemainingMs;
            HasPrevOppRemaining = true;
        }
        ConsecutiveStableMoves = (bestMoveChanges == 0 && !hadCrisis) ? ConsecutiveStableMoves + 1 : 0;
        PrevCrisisFlag = hadCrisis;
    }

    private float ComputeMeanAbsDelta(int window)
    {
        int n = Math.Min(window, _deltaCount);
        if (n <= 0) return 0.0f;

        int sum = 0;
        for (int i = 0; i < n; i++)
        {
            int idx = (_deltaIndex - 1 - i + EvalWindow * 2) % EvalWindow;
            sum += _absDeltas[idx];
        }
        return (float)sum / n;
    }
}
