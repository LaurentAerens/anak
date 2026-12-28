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
/// Fixed-size 200-byte packed binary telemetry record (32-byte header/targets + 42 x float32 features).
/// Matches TimeSearchHistory.PopulateFeatures(dst[0..41]) byte-for-byte.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public unsafe struct TimeTelemetryRecord
{
    public const int FeatureCount = 42;
    public const int ExpectedByteSize = 200;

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
        // TimeNet v2 Extended Features (32..39)
        "tt_eval_disagreement",
        "tt_move_is_tactical",
        "tt_bound_exact",
        "clock_fraction_remaining",
        "log2_threads",
        "has_tt_hit",
        "tt_depth_minus_prev_depth",
        "tactical_move_count_norm",
        // Cyclic moves-to-go split (40..41)
        "has_moves_to_go",
        "inv_moves_to_go",
    ];
}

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
    public TimeSearchHistory History { get; } = new();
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
}
#endif
