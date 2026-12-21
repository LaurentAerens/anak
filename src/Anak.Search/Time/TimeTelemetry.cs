#if TIME_TELEMETRY
using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Anak.Core;

namespace Anak.Search;

/// <summary>
/// Bitmask flags stored in <see cref="TimeTelemetryRecord.Flags"/>.
/// </summary>
[Flags]
public enum TimeTelemetryFlags : byte
{
    None = 0,
    IsFilteredOut = 1 << 0,
    HadFailLow = 1 << 1,
    HadScoreDrop = 1 << 2,
    IsSingleMove = 1 << 3,
    IsMateScore = 1 << 4,
    IsLowTimeScramble = 1 << 5,
    JitterApplied = 1 << 6,
}

/// <summary>
/// Fixed-size 160-byte packed binary telemetry record (32-byte header/targets + 32 x float32 features).
/// Layout must match training/time_nn/dataset.py RECORD_DTYPE byte-for-byte.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public unsafe struct TimeTelemetryRecord
{
    public const int FeatureCount = 32;
    public const int ExpectedByteSize = 160;

    // 0..31: Raw clock & outcome targets (32 bytes)
    public int RemainingTimeMs;        // 0..3
    public ushort IncrementMs;         // 4..5
    public ushort MovesToGo;           // 6..7
    public int LegacySoftLimitMs;      // 8..11  (pre-jitter T_base)
    public int LegacyHardLimitMs;      // 12..15 (pre-jitter initial hard limit)
    public int ActualTimeSpentMs;      // 16..19
    public float BestMoveNodeFraction; // 20..23
    public short RootEvalCp;           // 24..25
    public short EvalDeltaFromPrev;    // 26..27
    public byte ActualCompletedDepth;  // 28
    public byte BestMoveChanges;       // 29
    public sbyte GameResult;           // 30 (-1, 0, +1, or 127 = unknown in UCI)
    public byte Flags;                 // 31 (TimeTelemetryFlags)

    // 32..159: 32 normalized float32 candidate features (128 bytes)
    public fixed float Features[FeatureCount];

    public static readonly string[] FeatureNames =
    [
        // Clock (0..3)
        "log_rem_time",
        "inc_ratio",
        "time_advantage",
        "moves_to_go_norm",
        // Board & Root Movegen (4..19)
        "ply_norm",
        "game_phase",
        "root_legal_moves",
        "capture_promo_ratio",
        "in_check",
        "pawn_count_norm",
        "piece_count_norm",
        "queen_present",
        "eval_abs_norm",
        "root_move_1_vs_2_score_gap",
        "pawn_openness",
        "signed_eval_norm",
        "tt_hit_depth_norm",
        "material_imbalance",
        "halfmove_clock_norm",
        "piece_balance_ratio",
        // Search History (20..31)
        "prev_depth_norm",
        "prev_time_ratio",
        "prev_hard_ratio",
        "prev_instability",
        "prev_node_fraction",
        "eval_volatility_3ply",
        "eval_volatility_5ply",
        "opp_time_ratio",
        "opp_time_vs_ours_ratio",
        "consecutive_stable_moves",
        "prev_crisis_flag",
        "prev_eval_signed",
    ];
}

/// <summary>
/// Per-game rolling search history used to populate telemetry history features
/// with clean move-1 cold-start defaults.
/// </summary>
public sealed class TimeTelemetryHistory
{
    private const int EvalWindow = 5;
    private readonly int[] _absDeltas = new int[EvalWindow];
    private int _deltaCount;
    private int _deltaIndex;

    public bool HasPreviousMove { get; private set; }
    public int PrevDepth { get; private set; }
    public int PrevActualMs { get; private set; }
    public int PrevSoftLimitMs { get; private set; }
    public int PrevHardLimitMs { get; private set; }
    public int PrevBestMoveChanges { get; private set; }
    public float PrevBestMoveNodeFraction { get; private set; }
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

    public unsafe void PopulateHistoryFeatures(float* dst, int oppRemainingMs, int incrementMs)
    {
        if (!HasPreviousMove)
        {
            dst[20] = 0.40f;  // prev_depth_norm
            dst[21] = 0.333f; // prev_time_ratio
            dst[22] = 0.50f;  // prev_hard_ratio
            dst[23] = 0.0f;   // prev_instability
            dst[24] = 0.65f;  // prev_node_fraction
            dst[25] = 0.0f;   // eval_volatility_3ply
            dst[26] = 0.0f;   // eval_volatility_5ply
            dst[27] = 0.15f;  // opp_time_ratio
            dst[28] = 0.0f;   // opp_time_vs_ours_ratio
            dst[29] = 0.0f;   // consecutive_stable_moves
            dst[30] = 0.0f;   // prev_crisis_flag
            dst[31] = 0.0f;   // prev_eval_signed
            return;
        }

        dst[20] = Math.Clamp(PrevDepth / 30.0f, 0.0f, 1.0f);
        dst[21] = Math.Clamp((float)PrevActualMs / Math.Max(PrevSoftLimitMs, 1), 0.0f, 3.0f) / 3.0f;
        dst[22] = Math.Clamp((float)PrevActualMs / Math.Max(PrevHardLimitMs, 1), 0.0f, 1.0f);
        dst[23] = Math.Clamp(PrevBestMoveChanges / 5.0f, 0.0f, 1.0f);
        dst[24] = Math.Clamp(PrevBestMoveNodeFraction, 0.0f, 1.0f);

        float vol3 = ComputeMeanAbsDelta(3);
        float vol5 = ComputeMeanAbsDelta(5);
        dst[25] = MathF.Tanh(vol3 / 100.0f);
        dst[26] = MathF.Tanh(vol5 / 100.0f);

        int oppActualMs = -1;
        if (HasPrevOppRemaining && oppRemainingMs >= 0)
        {
            oppActualMs = Math.Max(0, PrevOppRemainingMs + Math.Max(0, incrementMs) - oppRemainingMs);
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

    public int ComputeEvalDelta(int currentRootEvalCp)
    {
        return HasPreviousMove ? currentRootEvalCp - PrevRootEvalCp : 0;
    }

    public void RecordMove(
        int completedDepth,
        int actualMs,
        int legacySoftLimitMs,
        int legacyHardLimitMs,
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
        PrevSoftLimitMs = legacySoftLimitMs;
        PrevHardLimitMs = legacyHardLimitMs;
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

/// <summary>
/// Thread-safe and multi-process-safe buffered binary writer for <see cref="TimeTelemetryRecord"/>.
/// Writes to a per-PID shard file so concurrent fastchess processes never contend on locks.
/// </summary>
public sealed class TimeTelemetryLogger : IDisposable
{
    private const int BufferSizeBytes = 64 * 1024;
    private readonly object _sync = new();
    private readonly FileStream _fileStream;
    private readonly BufferedStream _bufferedStream;
    private readonly Random _rng;
    private bool _disposed;

    public string ShardPath { get; }
    public int JitterPct { get; set; }
    public TimeTelemetryHistory History { get; } = new();
    public long RecordsWritten { get; private set; }

    public TimeTelemetryLogger(string pathOrPrefix, int jitterPct = 0, int? seed = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pathOrPrefix);
        ShardPath = ResolveShardPath(pathOrPrefix);
        JitterPct = Math.Clamp(jitterPct, 0, 50);
        _rng = seed.HasValue ? new Random(seed.Value) : new Random(HashCode.Combine(Environment.ProcessId, Environment.TickCount64));

        string? dir = Path.GetDirectoryName(ShardPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        _fileStream = new FileStream(
            ShardPath,
            FileMode.Append,
            FileAccess.Write,
            FileShare.Read,
            bufferSize: 4096,
            useAsync: false);
        _bufferedStream = new BufferedStream(_fileStream, BufferSizeBytes);
    }

    public static string ResolveShardPath(string pathOrPrefix)
    {
        int pid = Environment.ProcessId;
        if (Directory.Exists(pathOrPrefix) || pathOrPrefix.EndsWith(Path.DirectorySeparatorChar) || pathOrPrefix.EndsWith(Path.AltDirectorySeparatorChar))
        {
            return Path.Combine(pathOrPrefix, $"telemetry_pid{pid}.tbin");
        }

        string? dir = Path.GetDirectoryName(pathOrPrefix);
        string stem = Path.GetFileNameWithoutExtension(pathOrPrefix);
        string ext = Path.GetExtension(pathOrPrefix);
        if (string.IsNullOrEmpty(ext)) ext = ".tbin";
        string fileName = $"{stem}_pid{pid}{ext}";
        return string.IsNullOrEmpty(dir) ? fileName : Path.Combine(dir, fileName);
    }

    /// <summary>
    /// Samples a uniform soft-limit jitter multiplier in [1 - JitterPct/100, 1 + JitterPct/100].
    /// </summary>
    public float SampleJitterScale()
    {
        if (JitterPct <= 0) return 1.0f;
        lock (_sync)
        {
            double span = JitterPct / 100.0;
            return (float)(1.0 + (_rng.NextDouble() * 2.0 - 1.0) * span);
        }
    }

    public unsafe void WriteRecord(in TimeTelemetryRecord record)
    {
        lock (_sync)
        {
            if (_disposed) return;
            fixed (TimeTelemetryRecord* ptr = &record)
            {
                var span = new ReadOnlySpan<byte>(ptr, sizeof(TimeTelemetryRecord));
                _bufferedStream.Write(span);
            }
            RecordsWritten++;
        }
    }

    public void ResetGame()
    {
        lock (_sync)
        {
            History.Reset();
            if (!_disposed)
            {
                _bufferedStream.Flush();
            }
        }
    }

    public void Flush()
    {
        lock (_sync)
        {
            if (!_disposed)
            {
                _bufferedStream.Flush();
            }
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            _bufferedStream.Flush();
            _bufferedStream.Dispose();
            _fileStream.Dispose();
        }
    }

    /// <summary>
    /// Populates clock (0..3) and board/root (4..19) normalized features into <paramref name="dst"/>.
    /// </summary>
    public static unsafe void PopulateRootFeatures(
        float* dst,
        in Board board,
        int remainingMs,
        int oppRemainingMs,
        int incrementMs,
        int movesToGo,
        in MoveList legalMoves,
        bool inCheck,
        int staticEvalCp,
        bool ttHit,
        int ttDepth,
        float pawnOpenness)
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
        dst[6] = Math.Clamp(legalMoves.Count / 60.0f, 0.0f, 1.0f);

        int tacticalCount = 0;
        for (int i = 0; i < legalMoves.Count; i++)
        {
            if (legalMoves[i].IsTactical) tacticalCount++;
        }
        dst[7] = (float)tacticalCount / Math.Max(legalMoves.Count, 1);
        dst[8] = inCheck ? 1.0f : 0.0f;
        dst[9] = Math.Clamp(pCount / 16.0f, 0.0f, 1.0f);
        dst[10] = Math.Clamp(totalPieces / 32.0f, 0.0f, 1.0f);
        dst[11] = Math.Clamp(qCount / 2.0f, 0.0f, 1.0f);
        dst[12] = MathF.Tanh(Math.Abs(staticEvalCp) / 400.0f);
        dst[13] = 0.0f; // Filled after depth 2 (fallback depth 1) completes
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
    }
}
#endif
