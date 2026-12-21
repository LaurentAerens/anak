using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using Anak.Core;

namespace Anak.Search;

/// <summary>
/// Controls how <see cref="TimeNet"/> participates in <see cref="TimeManager"/>.
/// </summary>
public enum TimeNetMode
{
    Off = 0,
    DepthOnly = 1,
    Full = 2,
}

/// <summary>
/// Manages dynamic time allocation for search moves and periodic time expiration checks.
/// </summary>
public sealed class TimeManager
{
    private readonly Stopwatch _stopwatch = new();
    private readonly TimeSearchHistory _history = new();
    private TimeNet? _timeNet;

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
    private bool _usedTimeNetThisMove;
    private ulong _normalCheckMask = 1023;
    private int _lastRemainingMs;

    private int _moveBestMoveChanges;
    private bool _moveHadFailLow;
    private bool _moveHadScoreDrop;
    private int _moveBaseSoftForHistory;
    private int _moveHardForHistory;

#if TIME_TELEMETRY
    private long _initialHardLimitMs;
    public long BaseSoftLimitMs => _baseSoftLimitMs;
    public long InitialHardLimitMs => _initialHardLimitMs;
    public int BestMoveChanges => _moveBestMoveChanges;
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
    public int ScoreDropThreshold { get; set; } = 41;
    public float PredictedLogSoftRatio => _predictedLogSoftRatio;
    public bool UsedTimeNetThisMove => _usedTimeNetThisMove;
    public int LastRemainingMs => _lastRemainingMs;
    public TimeNet? ActiveTimeNet => _timeNet;
    public TimeSearchHistory History => _history;

    // SPSA-tuned legacy Dynamic Time Management parameters
    public int TimeMovesToGo { get; set; } = 30;
    public int TimeIncFactor { get; set; } = 81;
    public int TimeHardMultiplier { get; set; } = 180;
    public int TimeSoftHardRatio { get; set; } = 57;
    public int TimeFlipScale { get; set; } = 154;
    public int TimeStableScale { get; set; } = 72;
    public int TimeScoreDropScale { get; set; } = 139;
    public int TimeFailLowScale { get; set; } = 138;

    // Phase 2A: TimeNet experimental harness parameters
    public TimeNetMode TimeNetMode { get; set; } = TimeNetMode.Full;
    public int TimeNetFastPathMs { get; set; } = 5000;
    public int SoftScaleClampMin { get; set; } = 65;
    public int SoftScaleClampMax { get; set; } = 160;
    public int HardHeadroomMin { get; set; } = 120;
    public int HardHeadroomMax { get; set; } = 260;
    public int TimeNetStabilityScale { get; set; } = 85;
    public int TimeNetFlipScale { get; set; } = 125;
    public int TimeNetScoreDropScale { get; set; } = 120;
    public int TimeNetNodeFracWeight { get; set; } = 50;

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
        if (TimeNetMode == TimeNetMode.Off || _timeNet == null) return false;
        if (limits.Infinite || limits.MoveTime > 0) return false;

        int rem = sideToMove == Color.White ? limits.WhiteTime : limits.BlackTime;
        int inc = sideToMove == Color.White ? limits.WhiteIncrement : limits.BlackIncrement;
        if (rem <= 0) return false;

        return !IsFastPath(rem, inc);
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

    /// <summary>
    /// Backward-compatible alias for <see cref="GetEstimatedTargetDepth"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int EstimateTargetDepth() => _estimatedTargetDepth;

    private static int ComputeLegacyEstimatedDepth(long softLimitMs)
    {
        if (softLimitMs < 30) return 9;
        if (softLimitMs < 80) return 11;
        if (softLimitMs < 250) return 13;
        if (softLimitMs < 1000) return 15;
        if (softLimitMs < 5000) return 18;
        return 22;
    }

    private static int ComputeFastPathEstimatedDepth(long softLimitMs)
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
        float pawnOpenness)
    {
        int pieceCount = BitOperations.PopCount(board.Occupied);
        InitAnalytical(in limits, board.SideToMove, board.FullmoveNumber, pieceCount);

        if (!_hasTimeLimit || limits.Infinite || limits.MoveTime > 0) return;

        int remainingTime = board.SideToMove == Color.White ? limits.WhiteTime : limits.BlackTime;
        int oppRemainingTime = board.SideToMove == Color.White ? limits.BlackTime : limits.WhiteTime;
        int increment = board.SideToMove == Color.White ? limits.WhiteIncrement : limits.BlackIncrement;
        if (remainingTime <= 0) return;

        _history.CaptureInitialClock(remainingTime);

        if (TimeNetMode == TimeNetMode.Off || _timeNet == null)
        {
            return;
        }

        // Fast-path bypass for extreme bullet / low-time scrambles
        if (IsFastPath(remainingTime, increment))
        {
            _estimatedTargetDepth = ComputeFastPathEstimatedDepth(_softLimitMs);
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
            pawnOpenness);

        TimeNetOutput pred = _timeNet.Evaluate(features);
        _predictedLogSoftRatio = Math.Clamp(pred.LogSoftRatio, -1.5f, 1.5f);
        _estimatedTargetDepth = Math.Clamp((int)MathF.Round(pred.TargetDepthNorm * 30.0f), 4, 30);
        _usedTimeNetThisMove = true;

        if (TimeNetMode == TimeNetMode.Full)
        {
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
    }

    private void InitAnalytical(in SearchLimits limits, Color sideToMove, int fullmoveNumber, int pieceCount)
    {
        _stopwatch.Restart();
        CheckMask = 1023;
        _normalCheckMask = 1023;
        _lastBestMove = Move.Null;
        _stableMoveDepths = 0;
        _hadFailLowThisIter = false;
        _isPondering = limits.Ponder;
        _predictedLogSoftRatio = 0.0f;
        _usedTimeNetThisMove = false;
        _moveBestMoveChanges = 0;
        _moveHadFailLow = false;
        _moveHadScoreDrop = false;
        _moveBaseSoftForHistory = 0;
        _moveHardForHistory = 0;
        _lastRemainingMs = 0;
#if TIME_TELEMETRY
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
            _estimatedTargetDepth = ComputeLegacyEstimatedDepth(_softLimitMs);
            _normalCheckMask = _hardLimitMs < 100 ? 63UL : (_hardLimitMs < 250 ? 127UL : 1023UL);
            CheckMask = _normalCheckMask;
            return;
        }

        int remainingTime = sideToMove == Color.White ? limits.WhiteTime : limits.BlackTime;
        int increment = sideToMove == Color.White ? limits.WhiteIncrement : limits.BlackIncrement;
        _lastRemainingMs = Math.Max(0, remainingTime);

        if (remainingTime <= 0)
        {
            if (!limits.HasNodeLimit && !limits.HasDepthLimit)
            {
                _hasTimeLimit = true;
                _softLimitMs = 2970;
                _hardLimitMs = 3000;
                _baseSoftLimitMs = _softLimitMs;
                _maxAllowedMs = 3000;
                _estimatedTargetDepth = ComputeLegacyEstimatedDepth(_softLimitMs);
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
            _estimatedTargetDepth = ComputeLegacyEstimatedDepth(_softLimitMs);
            _normalCheckMask = 31;
            CheckMask = 31;
            _moveBaseSoftForHistory = (int)_baseSoftLimitMs;
            _moveHardForHistory = (int)_hardLimitMs;
            return;
        }

        int movesToGo;
        if (limits.MovesToGo > 0)
        {
            movesToGo = Math.Clamp(limits.MovesToGo, 2, 50);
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

        long allocated = (remainingTime / movesToGo) + ((long)increment * TimeIncFactor / 100);

        if (increment > 0 && remainingTime < increment * 3)
        {
            allocated = Math.Min(allocated, (long)(increment * 0.85));
        }

        long maxAllowed = Math.Max(5, remainingTime - safetyLag);
        _maxAllowedMs = maxAllowed;
        _softLimitMs = Math.Clamp(allocated, 5, maxAllowed);

        float hardMultiplier = remainingTime < 2000 ? 1.5f : (TimeHardMultiplier / 100.0f);
        long targetHard = (long)(_softLimitMs * hardMultiplier);
        _hardLimitMs = Math.Clamp(targetHard, _softLimitMs, maxAllowed);

        float softCapRatio = remainingTime < 2000 ? 0.80f : (TimeSoftHardRatio / 100.0f);
        _softLimitMs = Math.Min(_softLimitMs, Math.Max(5, (long)(_hardLimitMs * softCapRatio)));
        _baseSoftLimitMs = _softLimitMs;
        _estimatedTargetDepth = ComputeLegacyEstimatedDepth(_softLimitMs);
        _moveBaseSoftForHistory = (int)Math.Clamp(_baseSoftLimitMs, 0, int.MaxValue);
        _moveHardForHistory = (int)Math.Clamp(_hardLimitMs, 0, int.MaxValue);
#if TIME_TELEMETRY
        _initialHardLimitMs = _hardLimitMs;
#endif
        UpdateCheckMask(remainingTime);
    }

    private void UpdateCheckMask(int remainingTime)
    {
        if (_hardLimitMs < 100 || remainingTime < 500)
        {
            _normalCheckMask = 31;
        }
        else if (_hardLimitMs < 250 || remainingTime < 1500)
        {
            _normalCheckMask = 63;
        }
        else
        {
            _normalCheckMask = 511;
        }
        CheckMask = _normalCheckMask;
    }

    /// <summary>
    /// Phase 2B shortcut: relaxes CheckMask to 8191 on early depths well below expectedDepth
    /// when plenty of clock remains, restoring normal CheckMask as search approaches target depth.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void UpdateCheckMaskForDepth(int currentDepth, bool relaxEarlyCheck)
    {
        if (!_hasTimeLimit) return;
        if (relaxEarlyCheck && _lastRemainingMs >= 2000 && _estimatedTargetDepth >= 12 && currentDepth <= _estimatedTargetDepth - 4)
        {
            CheckMask = 8191;
        }
        else
        {
            CheckMask = _normalCheckMask;
        }
    }

    public void CapForSingleMove(long maxSoftMs = 5, long maxHardMs = 10)
    {
        if (!_hasTimeLimit) return;
        _hardLimitMs = Math.Min(_hardLimitMs, maxHardMs);
        _softLimitMs = Math.Min(_softLimitMs, Math.Min(maxSoftMs, Math.Max(1, _hardLimitMs - 1)));
        _normalCheckMask = 31;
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
    /// </summary>
    public void UpdateMoveStability(Move currentBest, int depth)
    {
        if (!_hasTimeLimit || currentBest.IsNull) return;

        bool useNnRules = TimeNetMode == TimeNetMode.Full && _usedTimeNetThisMove;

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
            if (depth >= 8 && _stableMoveDepths >= 2)
            {
                if (useNnRules)
                {
                    _softLimitMs = ClampTimeNetSoft((long)(_softLimitMs * (TimeNetFlipScale / 100.0f)));
                }
                else
                {
                    long maxSoft = Math.Max(1, Math.Min(_hardLimitMs - 1, (long)(_hardLimitMs * 0.80f)));
                    _softLimitMs = Math.Clamp((long)(_softLimitMs * (TimeFlipScale / 100.0f)), 1, maxSoft);
                }
            }
            _lastBestMove = currentBest;
            _stableMoveDepths = 1;
        }

        if (_stableMoveDepths >= 4 && !_hadFailLowThisIter)
        {
            if (useNnRules)
            {
                _softLimitMs = ClampTimeNetSoft((long)(_baseSoftLimitMs * (TimeNetStabilityScale / 100.0f)));
            }
            else
            {
                long maxSoft = Math.Max(1, _hardLimitMs - 1);
                _softLimitMs = Math.Clamp((long)(_baseSoftLimitMs * (TimeStableScale / 100.0f)), Math.Min(10, maxSoft), maxSoft);
            }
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
            if (TimeNetMode == TimeNetMode.Full && _usedTimeNetThisMove)
            {
                _softLimitMs = ClampTimeNetSoft((long)(_softLimitMs * (TimeNetScoreDropScale / 100.0f)));
            }
            else
            {
                long maxSoft = Math.Max(1, Math.Min(_hardLimitMs - 1, (long)(_hardLimitMs * 0.80f)));
                _softLimitMs = Math.Clamp((long)(_softLimitMs * (TimeScoreDropScale / 100.0f)), 1, maxSoft);
            }
        }
    }

    /// <summary>
    /// Extends time budget when an aspiration search fails low at the root on depth >= 6.
    /// When TimeNet is active in Full mode, HardLimit remains strictly immutable.
    /// </summary>
    public void ExtendForFailLow(int depth)
    {
        if (!_hasTimeLimit || depth < 6 || IsTimeCrunch) return;

        _hadFailLowThisIter = true;
        _moveHadFailLow = true;

        if (TimeNetMode == TimeNetMode.Full && _usedTimeNetThisMove)
        {
            // Strict Phase 2 contract: HardLimit is strictly immutable after Init.
            _softLimitMs = ClampTimeNetSoft((long)(_softLimitMs * (TimeNetFlipScale / 100.0f)));
            return;
        }

        if (_maxAllowedMs > _hardLimitMs)
        {
            long potentialHard = (long)(_baseSoftLimitMs * 2.2f);
            _hardLimitMs = Math.Clamp(potentialHard, _hardLimitMs, _maxAllowedMs);
        }

        long maxSoft = Math.Max(1, Math.Min(_hardLimitMs - 1, (long)(_hardLimitMs * 0.80f)));
        _softLimitMs = Math.Clamp((long)(_softLimitMs * (TimeFailLowScale / 100.0f)), 1, maxSoft);
    }

    /// <summary>
    /// Applies root node-fraction/entropy scaling to <paramref name="targetTime"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public long ApplyNodeScale(long targetTime, double rawNodeScale)
    {
        if (TimeNetMode == TimeNetMode.Full && _usedTimeNetThisMove)
        {
            double w = TimeNetNodeFracWeight / 100.0;
            double blended = 1.0 + (rawNodeScale - 1.0) * w;
            return ClampTimeNetSoft((long)(targetTime * blended));
        }

        return Math.Min(Math.Max(1, _hardLimitMs - 1), (long)(targetTime * rawNodeScale));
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
