using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using Anak.Core;

namespace Anak.Search;

/// <summary>
/// Manages dynamic time allocation for search moves and periodic time expiration checks.
/// </summary>
public sealed class TimeManager
{
    private readonly Stopwatch _stopwatch = new();
    private readonly TimeSearchHistory _history = new();
    private TimeNet? _timeNet;
    private StopNet? _stopNet;

    private long _softLimitMs;
    private long _hardLimitMs;
    private long _baseSoftLimitMs;
    private long _maxAllowedMs;
    private bool _hasTimeLimit;
    private volatile bool _isPondering;
    private Move _lastBestMove = Move.Null;
    private int _stableMoveDepths;
    private bool _hadFailLowThisIter;
    private int _estimatedTargetDepth = 64;
    private float _predictedLogSoftRatio;
    private float _predictedVolatility;
    private float _predictedCrisisProb;
    private float _predictedEbf;
    private bool _usedTimeNetThisMove;
    private bool _usedCrisisValve;

    private int _moveBestMoveChanges;
    private bool _moveHadFailLow;
    private bool _moveHadScoreDrop;
    private int _moveBaseSoftForHistory;
    private int _moveHardForHistory;

#if TIME_TELEMETRY
    private long _initialAnalyticalSoftMs;
    private long _initialHardLimitMs;
    public long BaseSoftLimitMs => _baseSoftLimitMs;
    public long InitialAnalyticalSoftLimitMs => _initialAnalyticalSoftMs;
    public long InitialHardLimitMs => _initialHardLimitMs;
    public bool HadFailLowSearch => _moveHadFailLow;
    public bool HadScoreDropSearch => _moveHadScoreDrop;

    public void ApplySoftLimitJitter(float scale)
    {
        if (!_hasTimeLimit || _maxAllowedMs <= 5) return;
        long jittered = Math.Clamp((long)(_softLimitMs * scale), 5, Math.Max(5, _maxAllowedMs - 1));
        _softLimitMs = jittered;
        _baseSoftLimitMs = jittered;
        if (_hardLimitMs < _softLimitMs)
        {
            _hardLimitMs = Math.Clamp(_softLimitMs, _softLimitMs, _maxAllowedMs);
        }
    }
#endif

    public const int SafetyLagMs = 40;
    public int MoveOverheadMs { get; set; } = SafetyLagMs;

    public ulong CheckMask { get; private set; } = 1023;
    public long ElapsedMilliseconds => _stopwatch.ElapsedMilliseconds;
    public long SoftLimitMs => _softLimitMs;
    public long HardLimitMs => _hardLimitMs;
    public long BaseSoftLimit => _baseSoftLimitMs;
    public bool HasTimeLimit => _hasTimeLimit;
    public bool IsTimeCrunch => _hasTimeLimit && (_softLimitMs < 20 || _hardLimitMs < 35);
    public int StableMoveDepths => _stableMoveDepths;
    public int BestMoveChanges => _moveBestMoveChanges;
    public int ScoreDropThreshold { get; set; } = 41;
    public float PredictedLogSoftRatio => _predictedLogSoftRatio;
    public float PredictedVolatility => _predictedVolatility;
    public float PredictedCrisisProb => _predictedCrisisProb;
    public float PredictedEbf => _predictedEbf;
    public bool UsedTimeNetThisMove => _usedTimeNetThisMove;
    public bool IsPondering => _isPondering;
    public TimeSearchHistory History => _history;
    public StopNet? StopNet => _stopNet;

    // Internal defaults for InitAnalytical base time anchor (used by TimeNet and scramble/movetime fallback)
    private const int TimeMovesToGo = 30;
    private const int TimeIncFactor = 81;
    private const int TimeHardMultiplier = 180;
    private const int TimeSoftHardRatio = 57;

    // Phase 2: TimeNet tuning parameters (always active when TimeNet is loaded & outside fast-path)
    public int TimeNetFastPathMs { get; set; } = 0;
    public int SoftScaleClampMin { get; set; } = 65;
    public int SoftScaleClampMax { get; set; } = 161;
    public int HardHeadroomMin { get; set; } = 121;
    public int HardHeadroomMax { get; set; } = 259;
    public int TimeNetStabilityScale { get; set; } = 88;
    public int TimeNetFlipScale { get; set; } = 123;
    public int TimeNetScoreDropScale { get; set; } = 115;
    public int TimeNetNodeFracWeight { get; set; } = 50;

    // Stage-2 StopNet thresholds (defaults match v2.0.16)
    public int StopNetChangeTenths { get; set; } = 0; // 0 => disabled (Head 1 doomed-iteration ablation)
    public int StopNetSoftGatePct { get; set; } = 45;  // 45% of SoftLimitMs
    public int StopNetDoomedPct { get; set; } = 85;    // 85% multiplier on predicted next iter ms (calibrated for node-ratio EBF)

    public TimeManager()
    {
        try
        {
            _timeNet = TimeNet.LoadEmbedded();
        }
        catch
        {
            _timeNet = null;
        }
        try
        {
            _stopNet = StopNet.LoadEmbedded();
        }
        catch
        {
            _stopNet = null;
        }
    }

    public bool TryLoadTimeNetFromFile(string path, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(path) || path == "<empty>")
        {
            try
            {
                _timeNet = TimeNet.LoadEmbedded();
                return true;
            }
            catch (Exception ex)
            {
                _timeNet = null;
                error = ex.Message;
                return false;
            }
        }

        if (path.Equals("none", StringComparison.OrdinalIgnoreCase) || path.Equals("off", StringComparison.OrdinalIgnoreCase))
        {
            _timeNet = null;
            return true;
        }

        try
        {
            _timeNet = TimeNet.LoadFromFile(path);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public void SetTimeNet(TimeNet? net) => _timeNet = net;

    public void ResetGameHistory() => _history.Reset();

    /// <summary>
    /// Returns true if <see cref="TimeNet"/> will run on this search (so root features should be gathered).
    /// Returns false when TimeNet is Off, unavailable, or bypassed by the bullet/scramble fast-path.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool NeedsRootFeatures(in SearchLimits limits, Color sideToMove)
    {
        if (_timeNet == null) return false;
        if (limits.Infinite || limits.MoveTime > 0) return false;

        int rem = sideToMove == Color.White ? limits.WhiteTime : limits.BlackTime;
        int inc = sideToMove == Color.White ? limits.WhiteIncrement : limits.BlackIncrement;
        if (rem <= 0) return false;

        return !IsFastPath(rem, inc);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int GetRegimeId(int incrementMs, int movesToGo)
    {
        if (movesToGo > 0) return 3;    // Cyclic (40/10, 40/15, 40/40)
        if (incrementMs <= 0) return 2; // Sudden Death (15+0, 60+0)
        return incrementMs > 100 ? 1 : 0; // 1 = LongFischer (20+0.2+), 0 = ShortFischer (5+0.05)
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool IsFastPath(int remainingTime, int increment)
    {
        if (remainingTime < 500) return true;
        if (increment > 0 && remainingTime < increment * 3) return true;
        int initialClock = _history.InitialClockMs > 0 ? _history.InitialClockMs : remainingTime;
        if (TimeNetFastPathMs > 0 && initialClock + 40L * Math.Max(increment, 0) < TimeNetFastPathMs) return true;
        return false;
    }

    /// <summary>
    /// Read-only getter for the cached target depth estimated at Init.
    /// Never mutated mid-move and never used as a hard stopping condition.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int GetEstimatedTargetDepth() => _estimatedTargetDepth;

    private static int ComputeFallbackEstimatedDepth(long softLimitMs)
    {
        ulong clamped = (ulong)Math.Max(1L, softLimitMs);
        int log2Ms = BitOperations.Log2(clamped);
        return Math.Clamp(6 + (log2Ms * 11) / 10, 6, 22);
    }

    /// <summary>
    /// Legacy overload preserved for existing tests and callers.
    /// </summary>
    public void Init(in SearchLimits limits, Color sideToMove, int fullmoveNumber = 1, int pieceCount = 32)
    {
        InitAnalytical(in limits, sideToMove, fullmoveNumber, pieceCount);
    }

    /// <summary>
    /// Full Phase 2 Init with optional zero-allocation TimeNet inference and fast-path bypass.
    /// </summary>
    public void Init(
        in SearchLimits limits,
        in Board board,
        int legalMoveCount,
        int tacticalMoveCount,
        bool inCheck,
        int staticEvalCp,
        bool ttHit,
        int ttDepth,
        float pawnOpenness,
        int ttScoreCp = 0,
        bool ttMoveIsTactical = false,
        bool ttBoundExact = false,
        int threadCount = 1)
    {
        int pieceCount = BitOperations.PopCount(board.Occupied);
        InitAnalytical(in limits, board.SideToMove, board.FullmoveNumber, pieceCount);

        if (!_hasTimeLimit || limits.Infinite || limits.MoveTime > 0) return;

        int remainingTime = board.SideToMove == Color.White ? limits.WhiteTime : limits.BlackTime;
        int oppRemainingTime = board.SideToMove == Color.White ? limits.BlackTime : limits.WhiteTime;
        int increment = board.SideToMove == Color.White ? limits.WhiteIncrement : limits.BlackIncrement;
        int oppIncrement = board.SideToMove == Color.White ? limits.BlackIncrement : limits.WhiteIncrement;
        if (remainingTime <= 0) return;

        _history.CaptureInitialClock(remainingTime);

        if (_timeNet == null)
        {
            return;
        }

        // Fast-path bypass for extreme bullet / low-time scrambles
        if (IsFastPath(remainingTime, increment))
        {
            return;
        }

        // Zero-allocation feature gather + SIMD MLP inference
        Span<float> features = stackalloc float[TimeNet.TotalFeatureSpace];
        _history.PopulateFeatures(
            features,
            in board,
            remainingTime,
            oppRemainingTime,
            increment,
            limits.MovesToGo,
            legalMoveCount,
            tacticalMoveCount,
            inCheck,
            staticEvalCp,
            ttHit,
            ttDepth,
            pawnOpenness,
            oppIncrement,
            ttScoreCp,
            ttMoveIsTactical,
            ttBoundExact,
            threadCount);

        int regimeId = GetRegimeId(increment, limits.MovesToGo);
        TimeNetOutput pred = _timeNet.Evaluate(features, regimeId);
        if (!float.IsFinite(pred.LogSoftRatio) || !float.IsFinite(pred.LogHardRatio))
        {
            return;
        }
        _predictedLogSoftRatio = Math.Clamp(pred.LogSoftRatio, -1.5f, 1.5f);
        _predictedVolatility = Math.Clamp(pred.VolatilityPred, 0.0f, 1.0f);
        _predictedCrisisProb = Math.Clamp(pred.CrisisProb, 0.0f, 1.0f);
        _predictedEbf = Math.Clamp(pred.EbfPred, 0.0f, 2.5f);
        _estimatedTargetDepth = Math.Clamp((int)MathF.Round(pred.TargetDepthNorm * 30.0f), 4, 30);
        _usedTimeNetThisMove = true;

        long tBase = Math.Max(5L, _baseSoftLimitMs);
        float softMult = MathF.Exp(_predictedLogSoftRatio);
        long nnSoft = Math.Clamp((long)(tBase * softMult), 5L, Math.Max(5L, _maxAllowedMs - 1));

        float rawHardRatio = MathF.Exp(Math.Clamp(pred.LogHardRatio, 0.0f, 2.0f));
        float minHeadroom = HardHeadroomMin / 100.0f;
        float maxHeadroom = Math.Max(minHeadroom, HardHeadroomMax / 100.0f);
        float headroom = Math.Clamp(rawHardRatio / Math.Max(softMult, 0.22f), minHeadroom, maxHeadroom);

        long nnHard = Math.Clamp((long)(nnSoft * headroom), nnSoft + 1, _maxAllowedMs);
        if (nnHard <= nnSoft)
        {
            nnSoft = Math.Max(5L, nnHard - 1);
        }

        _baseSoftLimitMs = nnSoft;
        _softLimitMs = nnSoft;
        _hardLimitMs = nnHard;
        _moveBaseSoftForHistory = (int)Math.Clamp(nnSoft, 0, int.MaxValue);
        _moveHardForHistory = (int)Math.Clamp(nnHard, 0, int.MaxValue);

        UpdateCheckMask(remainingTime);
    }

    private void InitAnalytical(in SearchLimits limits, Color sideToMove, int fullmoveNumber, int pieceCount)
    {
        _stopwatch.Restart();
        CheckMask = 1023;
        _lastBestMove = Move.Null;
        _stableMoveDepths = 0;
        _hadFailLowThisIter = false;
        _isPondering = limits.Ponder;
        _predictedLogSoftRatio = 0.0f;
        _usedTimeNetThisMove = false;
        _usedCrisisValve = false;
        _moveBestMoveChanges = 0;
        _moveHadFailLow = false;
        _moveHadScoreDrop = false;
        _moveBaseSoftForHistory = 0;
        _moveHardForHistory = 0;
#if TIME_TELEMETRY
        _initialAnalyticalSoftMs = 0;
        _initialHardLimitMs = 0;
#endif

        if (limits.Infinite)
        {
            _hasTimeLimit = false;
            _softLimitMs = long.MaxValue;
            _hardLimitMs = long.MaxValue;
            _baseSoftLimitMs = long.MaxValue;
            _maxAllowedMs = long.MaxValue;
            _estimatedTargetDepth = 64;
            return;
        }

        if (limits.MoveTime > 0)
        {
            _hasTimeLimit = true;
            _softLimitMs = Math.Max(1, limits.MoveTime - MoveOverheadMs);
            _hardLimitMs = limits.MoveTime;
            _baseSoftLimitMs = _softLimitMs;
            _maxAllowedMs = limits.MoveTime;
            _estimatedTargetDepth = ComputeFallbackEstimatedDepth(_softLimitMs);
            CheckMask = _hardLimitMs < 100 ? 63UL : (_hardLimitMs < 250 ? 127UL : 1023UL);
            return;
        }

        int remainingTime = sideToMove == Color.White ? limits.WhiteTime : limits.BlackTime;
        int increment = sideToMove == Color.White ? limits.WhiteIncrement : limits.BlackIncrement;

        if (remainingTime <= 0)
        {
            if (!limits.HasNodeLimit && !limits.HasDepthLimit)
            {
                _hasTimeLimit = true;
                _softLimitMs = 2970;
                _hardLimitMs = 3000;
                _baseSoftLimitMs = _softLimitMs;
                _maxAllowedMs = 3000;
                _estimatedTargetDepth = ComputeFallbackEstimatedDepth(_softLimitMs);
                return;
            }

            _hasTimeLimit = false;
            _softLimitMs = long.MaxValue;
            _hardLimitMs = long.MaxValue;
            _baseSoftLimitMs = long.MaxValue;
            _maxAllowedMs = long.MaxValue;
            _estimatedTargetDepth = 64;
            return;
        }

        _hasTimeLimit = true;

        int safetyLag = remainingTime < 500 ? Math.Min(MoveOverheadMs, Math.Max(10, remainingTime / 5)) : MoveOverheadMs;

        // Emergency low-time handling (< 150ms)
        if (remainingTime < 150)
        {
            long overhead = Math.Clamp(remainingTime / 3, 25, 45);
            long maxLow = Math.Max(5, remainingTime - overhead);
            _maxAllowedMs = maxLow;
            _hardLimitMs = Math.Clamp(remainingTime / 2, 5, maxLow);
            _softLimitMs = Math.Max(5, (long)(_hardLimitMs * 0.5f));
            _baseSoftLimitMs = _softLimitMs;
            _estimatedTargetDepth = ComputeFallbackEstimatedDepth(_softLimitMs);
            CheckMask = 31;
            _moveBaseSoftForHistory = (int)_baseSoftLimitMs;
            _moveHardForHistory = (int)_hardLimitMs;
            return;
        }

        int movesToGo;
        bool hasExplicitMovesToGo = limits.MovesToGo > 0;
        if (hasExplicitMovesToGo)
        {
            movesToGo = Math.Clamp(limits.MovesToGo, 1, 50);
        }
        else if (fullmoveNumber <= 12 && pieceCount >= 26)
        {
            movesToGo = TimeMovesToGo + 6;
        }
        else if (pieceCount <= 12)
        {
            movesToGo = Math.Max(22, TimeMovesToGo - 8);
        }
        else
        {
            movesToGo = TimeMovesToGo;
        }

        long allocated = hasExplicitMovesToGo && movesToGo == 1
            ? (long)(remainingTime * 0.55) + ((long)increment * TimeIncFactor / 100)
            : (remainingTime / movesToGo) + ((long)increment * TimeIncFactor / 100);

        if (increment > 0 && remainingTime < increment * 3)
        {
            allocated = Math.Min(allocated, (long)(increment * 0.85));
        }

        long maxAllowed = Math.Max(5, remainingTime - safetyLag);
        _maxAllowedMs = maxAllowed;
        _softLimitMs = Math.Clamp(allocated, 5, maxAllowed);

        float hardMultiplier = remainingTime < 2000 ? 1.5f : (TimeHardMultiplier / 100.0f);
        long targetHard = (long)(_softLimitMs * hardMultiplier);
        if (hasExplicitMovesToGo && movesToGo <= 4)
        {
            long boundaryCap = movesToGo == 1
                ? (long)(maxAllowed * 0.85)
                : (long)(maxAllowed * 0.90 / (movesToGo - 0.5));
            targetHard = Math.Min(targetHard, Math.Max(5L, boundaryCap));
        }
        _hardLimitMs = Math.Clamp(targetHard, _softLimitMs, maxAllowed);

        float softCapRatio = (remainingTime < 2000 || (hasExplicitMovesToGo && movesToGo <= 4))
            ? 0.80f
            : (TimeSoftHardRatio / 100.0f);
        _softLimitMs = Math.Min(_softLimitMs, Math.Max(5, (long)(_hardLimitMs * softCapRatio)));
        _baseSoftLimitMs = _softLimitMs;
        _estimatedTargetDepth = ComputeFallbackEstimatedDepth(_softLimitMs);
        _moveBaseSoftForHistory = (int)Math.Clamp(_baseSoftLimitMs, 0, int.MaxValue);
        _moveHardForHistory = (int)Math.Clamp(_hardLimitMs, 0, int.MaxValue);
#if TIME_TELEMETRY
        _initialAnalyticalSoftMs = _baseSoftLimitMs;
        _initialHardLimitMs = _hardLimitMs;
#endif
        UpdateCheckMask(remainingTime);
    }

    private void UpdateCheckMask(int remainingTime)
    {
        if (_hardLimitMs < 100 || remainingTime < 500)
        {
            CheckMask = 31;
        }
        else if (_hardLimitMs < 250 || remainingTime < 1500)
        {
            CheckMask = 63;
        }
        else
        {
            CheckMask = 511;
        }
    }

    public void CapForSingleMove(long maxSoftMs = 5, long maxHardMs = 10)
    {
        if (!_hasTimeLimit) return;
        _hardLimitMs = Math.Min(_hardLimitMs, maxHardMs);
        _softLimitMs = Math.Min(_softLimitMs, Math.Min(maxSoftMs, Math.Max(1, _hardLimitMs - 1)));
        CheckMask = 31;
    }

    private long ClampTimeNetSoft(long candidateSoft)
    {
        long minSoft = Math.Max(5L, (long)(_baseSoftLimitMs * (SoftScaleClampMin / 100.0f)));
        long maxByClamp = Math.Max(minSoft, (long)(_baseSoftLimitMs * (SoftScaleClampMax / 100.0f)));
        long maxSoft = Math.Max(1L, Math.Min(_hardLimitMs - 1, maxByClamp));
        return Math.Clamp(candidateSoft, Math.Min(minSoft, maxSoft), maxSoft);
    }

    /// <summary>
    /// Adjusts soft time limits based on root best move stability and late move flips.
    /// In scramble / movetime fallback mode (non-TimeNet), tracks stability only and keeps limits fixed.
    /// </summary>
    public void UpdateMoveStability(Move currentBest, int depth)
    {
        if (!_hasTimeLimit || currentBest.IsNull) return;

        if (currentBest == _lastBestMove)
        {
            _stableMoveDepths++;
        }
        else
        {
            if (!_lastBestMove.IsNull)
            {
                _moveBestMoveChanges++;
            }
            if (_usedTimeNetThisMove && depth >= 8 && _stableMoveDepths >= 2)
            {
                _softLimitMs = ClampTimeNetSoft((long)(_softLimitMs * (TimeNetFlipScale / 100.0f)));
            }
            _lastBestMove = currentBest;
            _stableMoveDepths = 1;
        }

        if (_usedTimeNetThisMove && _stableMoveDepths >= 4 && !_hadFailLowThisIter)
        {
            _softLimitMs = ClampTimeNetSoft((long)(_baseSoftLimitMs * (TimeNetStabilityScale / 100.0f)));
        }

        _hadFailLowThisIter = false;
    }

    /// <summary>
    /// Extends soft time limit when evaluation drops sharply.
    /// </summary>
    public void HandleScoreDrop(int currentScore, int prevScore, int depth)
    {
        if (!_hasTimeLimit || depth < 6) return;
        if (Math.Abs(prevScore) < Value.MateValue - 100 && currentScore < prevScore - ScoreDropThreshold)
        {
            _moveHadScoreDrop = true;
            if (_usedTimeNetThisMove)
            {
                _softLimitMs = ClampTimeNetSoft((long)(_softLimitMs * (TimeNetScoreDropScale / 100.0f)));
            }
        }
    }

    /// <summary>
    /// Extends time budget when an aspiration search fails low at the root on depth >= 6.
    /// </summary>
    public void ExtendForFailLow(int depth)
    {
        if (!_hasTimeLimit || depth < 6 || IsTimeCrunch) return;

        _hadFailLowThisIter = true;
        _moveHadFailLow = true;

        if (!_usedTimeNetThisMove) return;

        // One-shot bounded emergency valve: when TimeNet predicted a calm position (< 0)
        // and a surprise deep fail-low hits at depth >= 10, allow a single +25% hard extension.
        if (!_usedCrisisValve && depth >= 10 && _predictedLogSoftRatio < 0.0f && _maxAllowedMs > _hardLimitMs)
        {
            _usedCrisisValve = true;
            long extCap = _hardLimitMs + (_maxAllowedMs - _hardLimitMs) / 4;
            long targetHard = Math.Min((long)(_hardLimitMs * 1.25f), extCap);
            _hardLimitMs = Math.Clamp(targetHard, _hardLimitMs, _maxAllowedMs);
        }
        _softLimitMs = ClampTimeNetSoft((long)(_softLimitMs * (TimeNetFlipScale / 100.0f)));
    }

    /// <summary>
    /// Applies root node-fraction/entropy scaling to <paramref name="targetTime"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public long ApplyNodeScale(long targetTime, double rawNodeScale)
    {
        if (!_usedTimeNetThisMove)
        {
            return Math.Min(Math.Max(1, _hardLimitMs - 1), targetTime);
        }

        double w = TimeNetNodeFracWeight / 100.0;
        double blended = 1.0 + (rawNodeScale - 1.0) * w;
        long scaled = (long)(targetTime * blended);
        long minSoft = Math.Min(targetTime, Math.Max(5L, (long)(_baseSoftLimitMs * (SoftScaleClampMin / 100.0f))));
        long maxByClamp = Math.Max(minSoft, (long)(_baseSoftLimitMs * (SoftScaleClampMax / 100.0f)));
        long maxSoft = Math.Max(1L, Math.Min(_hardLimitMs - 1, maxByClamp));
        return Math.Clamp(scaled, Math.Min(minSoft, maxSoft), maxSoft);
    }

    /// <summary>
    /// Updates rolling per-game search history after a non-trivial clock-limited search finishes.
    /// </summary>
    public void RecordSearchCompleted(
        int completedDepth,
        int actualMs,
        float bestMoveNodeFraction,
        int rootEvalCp,
        int oppRemainingMs,
        bool isMateScore,
        bool isSingleMove)
    {
        if (!_hasTimeLimit || isSingleMove || completedDepth <= 0 || _moveBaseSoftForHistory <= 0) return;

        bool hadCrisis = _moveHadFailLow || _moveHadScoreDrop;
        _history.RecordMove(
            completedDepth,
            actualMs,
            _moveBaseSoftForHistory,
            Math.Max(_moveHardForHistory, _moveBaseSoftForHistory),
            _moveBestMoveChanges,
            bestMoveNodeFraction,
            rootEvalCp,
            oppRemainingMs,
            hadCrisis,
            isMateScore);
    }

    public void PonderHit()
    {
        if (_isPondering)
        {
            long ponderedMs = _stopwatch.ElapsedMilliseconds;
            if (_hasTimeLimit && ponderedMs > 0 && _baseSoftLimitMs > 0)
            {
                bool stable = _stableMoveDepths >= 2 && !_hadFailLowThisIter && !_moveHadScoreDrop;
                long creditMs = stable ? (ponderedMs / 2) : (ponderedMs / 4);
                long minSoft = Math.Max(10L, (_baseSoftLimitMs * 25L) / 100L);
                _softLimitMs = Math.Max(minSoft, _softLimitMs - creditMs);
            }
            _stopwatch.Restart();
            _isPondering = false;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool ShouldStop(ulong nodes)
    {
        if (!_hasTimeLimit || _isPondering) return false;
        if ((nodes & CheckMask) != 0) return false;

        return _stopwatch.ElapsedMilliseconds >= _hardLimitMs;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsHardTimeUp()
    {
        if (!_hasTimeLimit || _isPondering) return false;
        return _stopwatch.ElapsedMilliseconds >= _hardLimitMs;
    }
}
