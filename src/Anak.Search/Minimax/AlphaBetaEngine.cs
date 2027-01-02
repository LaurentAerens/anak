using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Anak.Core;

namespace Anak.Search;

/// <summary>
/// Ultra-high-performance, zero-allocation Alpha-Beta (Negamax) chess search engine.
/// Features:
/// - Principal Variation Search (PVS) with fail-soft negamax
/// - Iterative Deepening from depth 1 to MaxSearchDepth (128)
/// - Aspiration Windows for depth >= 4 with adaptive widening
/// - 64-byte cacheline Transposition Table probing and recording with mate-distance score conversion
/// - Pruning & Selectivity:
///   - Mate distance pruning
///   - Threefold repetition & 50-move rule draw detection
///   - QuiescenceSearch at leaf nodes (depth <= 0)
///   - Reverse Futility Pruning (Static Null Move) for depth <= 4
///   - Adaptive Null Move Pruning (NMP) with zugzwang verification
///   - Singular Extensions (+1 or +2 plies)
///   - Check Extensions (+1 ply)
///   - Topology-adaptive Late Move Reductions (LMR) with history/killer adjustments
/// - Move ordering via staged MovePicker (TT move, good captures, killers, countermoves, continuation history, butterfly quiets, bad captures)
/// - Complete history updates (butterfly, 1-ply & 2-ply continuation, killers, capture history, correction history)
/// - Dynamic time management via TimeManager and cancellation token polling
/// - Lock-free Lazy SMP multi-threaded search sharing the Transposition Table
/// </summary>
[SkipLocalsInit]
public sealed class AlphaBetaEngine : ISearchEngine, IDisposable
{
    public const int MaxSearchDepth = 128;
    public const int MaxStackSize = 256;

    private readonly IEvaluator _evaluator;
    private readonly TranspositionTable _tt;
    private readonly TimeManager _timeManager;

    private int _threads = 1;
    internal volatile bool _stopped;
    private SearchWorker[] _workers;
    private Board _sharedSearchBoard;
    private SearchLimits _sharedSearchLimits;
    private CancellationToken _sharedSearchToken;
    private int _activeHelpers;
    private readonly ManualResetEventSlim _helpersDoneEvent = new(true);

    private int _lmrBase = SearchHeuristics.TunedLmrBase;
    private int _lmrDivision = SearchHeuristics.TunedLmrDivision;
    private int _rfpMargin = SearchHeuristics.TunedRfpMargin;
    private int _nmpBase = SearchHeuristics.TunedNmpBase;
    private int _aspirationDelta = SearchHeuristics.TunedAspirationDelta;
    private int _historyThreshold = SearchHeuristics.TunedHistoryThreshold;
    private int _rfpImprovingMultiplier = SearchHeuristics.TunedRfpImprovingMultiplier;
    private int _singularMargin = SearchHeuristics.TunedSingularMargin;
    private int _qsDeltaMargin = SearchHeuristics.TunedQsDeltaMargin;
    private int _qsSeeHistDiv = SearchHeuristics.TunedQsSeeHistDiv;
    private int _futilityMarginD1D2 = SearchHeuristics.TunedFutilityMarginD1D2;
    private int _futilityMarginD3 = SearchHeuristics.TunedFutilityMarginD3;
    private int _extFutilityBase = SearchHeuristics.TunedExtFutilityBase;
    private int _extFutilityMargin = SearchHeuristics.TunedExtFutilityMargin;
    private int _lmpBase = SearchHeuristics.TunedLmpBase;
    private int _lmpMultiplier = SearchHeuristics.TunedLmpMultiplier;
    private int _seeCaptureMargin = SearchHeuristics.TunedSeeCaptureMargin;
    private int _seeQuietMargin = SearchHeuristics.TunedSeeQuietMargin;
    private int _razorMargin = SearchHeuristics.TunedRazorMargin;
    private int _probCutMargin = SearchHeuristics.TunedProbCutMargin;
    private int _iirMinDepth = SearchHeuristics.TunedIirMinDepth;
    private int _iirDepthDiff = SearchHeuristics.TunedIirDepthDiff;
    private int _lmrPv = SearchHeuristics.TunedLmrPv;
    private int _lmrImproving = SearchHeuristics.TunedLmrImproving;
    private int _lmrCutNode = SearchHeuristics.TunedLmrCutNode;
    private int _lmrTtCapture = SearchHeuristics.TunedLmrTtCapture;
    private int _lmrCounterMove = SearchHeuristics.TunedLmrCounterMove;
    private int _lmrKingRing = SearchHeuristics.TunedLmrKingRing;
    private int _lmrOpponentWorsening = SearchHeuristics.TunedLmrOpponentWorsening;
    private int _lmrStatDiv = SearchHeuristics.TunedLmrStatDiv;
    private int _highMarginHistoryThreshold = SearchHeuristics.TunedHighMarginHistoryThreshold;
    private int _failLowParentBonusPct = SearchHeuristics.TunedFailLowParentBonusPct;
    private readonly short[] _lmrTable = new short[MaxSearchDepth * 128];
    private readonly Move[] _rootAllowedMoves = new Move[MoveList.MaxMoves];
    private int _rootAllowedCount;
    private bool _hasRootAllowedMoves;
    private ulong _nodeLimit;
    private PruneNet? _pruneNet = PruneNet.LoadEmbedded();

    public PruneNet? PruneNet
    {
        get => _pruneNet;
        set => _pruneNet = value;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool IsRootMoveAllowed(Move m)
    {
        if (!_hasRootAllowedMoves) return true;
        int count = _rootAllowedCount;
        Move[] allowed = _rootAllowedMoves;
        for (int i = 0; i < count; i++)
        {
            if (allowed[i] == m) return true;
        }
        return false;
    }

    public TranspositionTable TranspositionTable => _tt;
    public TimeManager TimeManager => _timeManager;
    public IEvaluator Evaluator => _evaluator;
    public ITablebaseProber? Tablebase { get; set; }
    public int LastScoreCp { get; internal set; }
    public bool PopulateTopMoves { get; set; }

    private bool _enableQsChecks = true;
    public bool EnableQsChecks
    {
        get => _enableQsChecks;
        set
        {
            _enableQsChecks = value;
            if (_workers != null)
            {
                for (int i = 0; i < _workers.Length; i++)
                {
                    _workers[i]._qsearch.EnableQsChecks = value;
                }
            }
        }
    }

    public bool IsStopped
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _stopped;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsTimeUp()
    {
        if (_stopped) return true;
        if (_timeManager.IsHardTimeUp())
        {
            _stopped = true;
            return true;
        }
        return false;
    }

    public void PonderHit() => _timeManager.PonderHit();

    public int LmrBase
    {
        get => _lmrBase;
        set
        {
            _lmrBase = value;
            InitLmrTable();
        }
    }

    public int LmrDivision
    {
        get => _lmrDivision;
        set
        {
            _lmrDivision = Math.Max(1, value);
            InitLmrTable();
        }
    }

    public int RfpMargin
    {
        get => _rfpMargin;
        set => _rfpMargin = value;
    }

    public int RazorMargin
    {
        get => _razorMargin;
        set => _razorMargin = value;
    }

    public int NmpBase
    {
        get => _nmpBase;
        set => _nmpBase = value;
    }

    public int AspirationDelta
    {
        get => _aspirationDelta;
        set => _aspirationDelta = value;
    }

    public int HistoryThreshold
    {
        get => _historyThreshold;
        set => _historyThreshold = value;
    }

    public int ScoreDropThreshold
    {
        get => _timeManager.ScoreDropThreshold;
        set => _timeManager.ScoreDropThreshold = value;
    }

    public int RfpImprovingMultiplier
    {
        get => _rfpImprovingMultiplier;
        set => _rfpImprovingMultiplier = value;
    }

    public int SingularMargin
    {
        get => _singularMargin;
        set => _singularMargin = value;
    }

    public int QsDeltaMargin
    {
        get => _qsDeltaMargin;
        set
        {
            _qsDeltaMargin = value;
            if (_workers != null)
            {
                foreach (var w in _workers)
                {
                    w.SetQsDeltaMargin(value);
                }
            }
        }
    }

    public int QsSeeHistDiv
    {
        get => _qsSeeHistDiv;
        set
        {
            _qsSeeHistDiv = Math.Max(1, value);
            if (_workers != null)
            {
                foreach (var w in _workers)
                {
                    w.SetQsSeeHistDiv(_qsSeeHistDiv);
                }
            }
        }
    }

    public int FutilityMarginD1D2
    {
        get => _futilityMarginD1D2;
        set => _futilityMarginD1D2 = value;
    }

    public int FutilityMarginD3
    {
        get => _futilityMarginD3;
        set => _futilityMarginD3 = value;
    }

    public int ExtFutilityBase
    {
        get => _extFutilityBase;
        set => _extFutilityBase = value;
    }

    public int ExtFutilityMargin
    {
        get => _extFutilityMargin;
        set => _extFutilityMargin = value;
    }

    public int ProbCutMargin
    {
        get => _probCutMargin;
        set => _probCutMargin = value;
    }

    public int IirMinDepth
    {
        get => _iirMinDepth;
        set => _iirMinDepth = value;
    }

    public int IirDepthDiff
    {
        get => _iirDepthDiff;
        set => _iirDepthDiff = value;
    }

    public int LmrPv
    {
        get => _lmrPv;
        set => _lmrPv = value;
    }

    public int LmrImproving
    {
        get => _lmrImproving;
        set => _lmrImproving = value;
    }

    public int LmrCutNode
    {
        get => _lmrCutNode;
        set => _lmrCutNode = value;
    }

    public int LmrTtCapture
    {
        get => _lmrTtCapture;
        set => _lmrTtCapture = value;
    }

    public int LmrCounterMove
    {
        get => _lmrCounterMove;
        set => _lmrCounterMove = value;
    }

    public int LmrKingRing
    {
        get => _lmrKingRing;
        set => _lmrKingRing = value;
    }

    public int LmrOpponentWorsening
    {
        get => _lmrOpponentWorsening;
        set => _lmrOpponentWorsening = value;
    }

    public int LmrStatDiv
    {
        get => _lmrStatDiv;
        set => _lmrStatDiv = Math.Max(1, value);
    }

    public int HighMarginHistoryThreshold
    {
        get => _highMarginHistoryThreshold;
        set => _highMarginHistoryThreshold = value;
    }

    public int FailLowParentBonusPct
    {
        get => _failLowParentBonusPct;
        set => _failLowParentBonusPct = value;
    }

    public int LmpBase
    {
        get => _lmpBase;
        set => _lmpBase = value;
    }

    public int LmpMultiplier
    {
        get => _lmpMultiplier;
        set => _lmpMultiplier = value;
    }

    public int SeeCaptureMargin
    {
        get => _seeCaptureMargin;
        set => _seeCaptureMargin = value;
    }

    public int SeeQuietMargin
    {
        get => _seeQuietMargin;
        set => _seeQuietMargin = value;
    }

    public int MoveOverheadMs
    {
        get => _timeManager.MoveOverheadMs;
        set => _timeManager.MoveOverheadMs = value;
    }

    // TimeNet numeric tuning pass-throughs
    public int TimeNetFastPathMs
    {
        get => _timeManager.TimeNetFastPathMs;
        set => _timeManager.TimeNetFastPathMs = value;
    }

    public int SoftScaleClampMin
    {
        get => _timeManager.SoftScaleClampMin;
        set => _timeManager.SoftScaleClampMin = value;
    }

    public int SoftScaleClampMax
    {
        get => _timeManager.SoftScaleClampMax;
        set => _timeManager.SoftScaleClampMax = value;
    }

    public int HardHeadroomMin
    {
        get => _timeManager.HardHeadroomMin;
        set => _timeManager.HardHeadroomMin = value;
    }

    public int HardHeadroomMax
    {
        get => _timeManager.HardHeadroomMax;
        set => _timeManager.HardHeadroomMax = value;
    }

    public int TimeNetStabilityScale
    {
        get => _timeManager.TimeNetStabilityScale;
        set => _timeManager.TimeNetStabilityScale = value;
    }

    public int TimeNetFlipScale
    {
        get => _timeManager.TimeNetFlipScale;
        set => _timeManager.TimeNetFlipScale = value;
    }

    public int TimeNetScoreDropScale
    {
        get => _timeManager.TimeNetScoreDropScale;
        set => _timeManager.TimeNetScoreDropScale = value;
    }

    public int TimeNetNodeFracWeight
    {
        get => _timeManager.TimeNetNodeFracWeight;
        set => _timeManager.TimeNetNodeFracWeight = value;
    }

    public int StopNetChangeTenths
    {
        get => _timeManager.StopNetChangeTenths;
        set => _timeManager.StopNetChangeTenths = value;
    }

    public int StopNetSoftGatePct
    {
        get => _timeManager.StopNetSoftGatePct;
        set => _timeManager.StopNetSoftGatePct = value;
    }

    public int StopNetDoomedPct
    {
        get => _timeManager.StopNetDoomedPct;
        set => _timeManager.StopNetDoomedPct = value;
    }

    public int PruneNetRfpMargin { get; set; } = 250;
    public int PruneNetRfpReturnSub { get; set; } = 250;
    public int PruneNetRfpLogitHundredths { get; set; } = 147;
    public int PruneNetMinPly { get; set; } = 3;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int GetLmrReduction(int depth, int moveIndex)
    {
        return GetLmrReductionScaled(depth, moveIndex) >> 10;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int GetLmrReductionScaled(int depth, int moveIndex)
    {
        int d = Math.Clamp(depth, 0, MaxSearchDepth - 1);
        int m = Math.Clamp(moveIndex, 0, 127);
        return Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_lmrTable), (d << 7) | m);
    }

    internal short[] LmrTable => _lmrTable;

    private void InitLmrTable()
    {
        double baseVal = _lmrBase / 100.0;
        double divVal = _lmrDivision / 100.0;
        for (int depth = 1; depth < MaxSearchDepth; depth++)
        {
            for (int moves = 1; moves < 128; moves++)
            {
                double reduction = baseVal + (Math.Log(depth) * Math.Log(moves) / divVal);
                _lmrTable[(depth << 7) | moves] = (short)Math.Clamp((int)Math.Round(reduction * 1024.0), 0, short.MaxValue);
            }
        }
    }

    public int Threads
    {
        get => _threads;
        set
        {
            int t = Math.Max(1, value);
            if (_threads != t)
            {
                _threads = t;
                _tt.ClearThreads = t;
                InitWorkers(t);
            }
        }
    }

    /// <summary>
    /// Constructs an Alpha-Beta search engine instance with the specified evaluation engine and hash size.
    /// </summary>
    public AlphaBetaEngine(IEvaluator evaluator, int defaultHashMb = TranspositionTable.DefaultSizeMb)
    {
        ArgumentNullException.ThrowIfNull(evaluator);
        _evaluator = evaluator;
        _tt = new TranspositionTable(defaultHashMb);
        _timeManager = new TimeManager();
        _workers = [];
        InitLmrTable();
        InitWorkers(1);
    }

    /// <summary>
    /// Constructs an Alpha-Beta search engine instance with an existing Transposition Table.
    /// </summary>
    public AlphaBetaEngine(IEvaluator evaluator, TranspositionTable tt)
    {
        ArgumentNullException.ThrowIfNull(evaluator);
        _evaluator = evaluator;
        _tt = tt ?? new TranspositionTable();
        _timeManager = new TimeManager();
        _workers = [];
        InitLmrTable();
        InitWorkers(1);
    }

    private void InitWorkers(int count)
    {
        if (_workers != null)
        {
            foreach (var oldWorker in _workers)
            {
                oldWorker.Dispose();
            }
        }

        var workers = new SearchWorker[count];
        for (int i = 0; i < count; i++)
        {
            workers[i] = new SearchWorker(i, this, _evaluator, _tt);
            if (i > 0)
            {
                workers[i].StartHelperThread();
            }
        }
        _workers = workers;
    }

    public void Dispose()
    {
        if (_workers != null)
        {
            foreach (var worker in _workers)
            {
                worker.Dispose();
            }
            _workers = [];
        }
        _helpersDoneEvent.Dispose();
    }

    /// <summary>
    /// Clears all search history and heuristic tables across all thread workers.
    /// </summary>
    public void ClearHistory()
    {
        foreach (var worker in _workers)
        {
            worker.ClearHistories();
        }
    }

    /// <summary>
    /// Executes Alpha-Beta / PVS search for the given board position within the specified limits.
    /// </summary>
    public string SearchTraceFile { get; set; } = string.Empty;
    private SearchTraceWriter? _searchTrace;
#if STOP_TELEMETRY
    private static readonly StopTelemetryLogger? s_stopTelemetry = CreateStopTelemetryLogger();
    private static StopTelemetryLogger? CreateStopTelemetryLogger()
    {
        string? path = Environment.GetEnvironmentVariable("STOP_TELEMETRY_PATH");
        if (string.IsNullOrWhiteSpace(path)) return null;
        var logger = new StopTelemetryLogger(path);
        AppDomain.CurrentDomain.ProcessExit += (_, _) => logger.Dispose();
        return logger;
    }
#endif
#if PRUNE_TELEMETRY
    private static readonly PruneTelemetryLogger? s_pruneTelemetry = CreatePruneTelemetryLogger();
    private static int s_pruneSearchId;
    private static PruneTelemetryLogger? CreatePruneTelemetryLogger()
    {
        string? path = Environment.GetEnvironmentVariable("PRUNE_TELEMETRY_PATH");
        if (string.IsNullOrWhiteSpace(path)) return null;
        int minDepth = 4;
        if (int.TryParse(Environment.GetEnvironmentVariable("PRUNE_TELEMETRY_MIN_DEPTH"), out int parsedDepth))
            minDepth = parsedDepth;
        int routinePct = 100;
        if (int.TryParse(Environment.GetEnvironmentVariable("PRUNE_TELEMETRY_ROUTINE_PCT"), out int parsedPct))
            routinePct = parsedPct;
        var logger = new PruneTelemetryLogger(path, minDepth, routinePct);
        AppDomain.CurrentDomain.ProcessExit += (_, _) => logger.Dispose();
        return logger;
    }
#endif
#if TIME_TELEMETRY
    public TimeTelemetryLogger? TimeTelemetry { get; set; }
    private TimeTelemetryRecord _pendingTelemetry;
    private bool _hasPendingTelemetry;
#endif

    public Move Search(
        in Board board,
        in SearchLimits limits,
        Action<SearchStatistics>? infoCallback = null,
        CancellationToken cancellationToken = default)
    {
        using var trace = SearchTraceWriter.Open(SearchTraceFile, board.ZobristKey);
        if (trace == null)
            return SearchCore(in board, in limits, infoCallback, cancellationToken);
        _searchTrace = trace;
        try
        {
            return SearchCore(in board, in limits, infoCallback, cancellationToken);
        }
        finally
        {
            _searchTrace = null;
            foreach (var worker in _workers) worker._qsearch.SearchTrace = null;
        }
    }

    private Move SearchCore(
        in Board board,
        in SearchLimits limits,
        Action<SearchStatistics>? infoCallback,
        CancellationToken cancellationToken)
    {
        // 1. Advance TT generation age
        _tt.NewSearch();
#if PRUNE_TELEMETRY
        uint currentPruneSearchId = (uint)Interlocked.Increment(ref s_pruneSearchId);
        foreach (var w in _workers) w.SetPruneSearchId(currentPruneSearchId);
#endif

        // 2. Generate legal moves early so TimeNet.Init can inspect root mobility without extra movegen
        MoveList legalMoves = default;
        MoveGenerator.GenerateLegalMoves(in board, ref legalMoves);
        if (legalMoves.Count == 0)
        {
            return Move.Null;
        }

        // 3. Initialize time manager & node limit
#if TIME_TELEMETRY
        bool rootFeaturesReady = false;
#endif
        bool rootInCheck = false;
        bool rootTtHit = false;
        TTEntry rootTtEntry = default;
        int rootTtDepth = 0;
        int rootStaticEvalCp = 0;
        int rootTacticalCount = 0;
        float rootOpenness = 0.0f;
        if (_timeManager.NeedsRootFeatures(in limits, board.SideToMove))
        {
            rootInCheck = board.IsInCheck();
            rootTtHit = _tt.TryGet(board.ZobristKey, out rootTtEntry);
            rootTtDepth = rootTtHit ? rootTtEntry.Depth : 0;
            rootStaticEvalCp = rootInCheck
                ? 0
                : (rootTtHit && rootTtEntry.StaticEval != short.MinValue
                    ? rootTtEntry.StaticEval
                    : _evaluator.Evaluate(in board).Raw);
            for (int i = 0; i < legalMoves.Count; i++)
            {
                if (legalMoves[i].IsTactical) rootTacticalCount++;
            }
            rootOpenness = PawnTopology.CalculateOpenness(in board);
#if TIME_TELEMETRY
            rootFeaturesReady = true;
#endif
            _timeManager.Init(
                in limits,
                in board,
                legalMoves.Count,
                rootTacticalCount,
                rootInCheck,
                rootStaticEvalCp,
                rootTtHit,
                rootTtDepth,
                rootOpenness,
                rootTtHit ? rootTtEntry.Score : 0,
                rootTtHit && !rootTtEntry.BestMove.IsNull && rootTtEntry.BestMove.IsTactical,
                rootTtHit && rootTtEntry.Flags == TTFlags.Exact,
                _threads);
        }
        else
        {
            _timeManager.Init(in limits, board.SideToMove, board.FullmoveNumber, BitOperations.PopCount(board.Occupied));
        }

        _nodeLimit = limits.HasNodeLimit ? limits.Nodes : 0UL;
        _stopped = false;
#if TIME_TELEMETRY
        _hasPendingTelemetry = false;
        TimeTelemetryLogger? telemetry = TimeTelemetry;
        int telemetryRemMs = 0;
        int telemetryOppRemMs = 0;
        int telemetryIncMs = 0;
        bool telemetryJitterApplied = false;
        int telemetryLegacySoft = 0;
        int telemetryLegacyHard = 0;
        if (telemetry != null && _timeManager.HasTimeLimit && !limits.Infinite && !limits.Ponder && limits.MoveTime <= 0)
        {
            telemetryRemMs = board.SideToMove == Color.White ? limits.WhiteTime : limits.BlackTime;
            telemetryOppRemMs = board.SideToMove == Color.White ? limits.BlackTime : limits.WhiteTime;
            telemetryIncMs = board.SideToMove == Color.White ? limits.WhiteIncrement : limits.BlackIncrement;
            telemetryLegacySoft = (int)Math.Clamp(_timeManager.InitialAnalyticalSoftLimitMs, 0, int.MaxValue);
            telemetryLegacyHard = (int)Math.Clamp(_timeManager.InitialHardLimitMs, 0, int.MaxValue);
        }
#endif

        // 4. Ensure workers array matches thread count
        if (_workers.Length != _threads)
        {
            InitWorkers(_threads);
        }

        for (int i = 0; i < _workers.Length; i++)
        {
            _workers[i].ResetForSearch();
            _workers[i]._qsearch.SearchTrace = _searchTrace;
        }

        // 5b. Root Syzygy WDL Draw Filter (isolated in NoInlining helper to keep SearchCore stack frame tiny)
        _hasRootAllowedMoves = false;
        _rootAllowedCount = 0;
        if (legalMoves.Count > 1 &&
            board.Castling == CastlingRights.None &&
            Tablebase is { MaxPieces: > 0 } tb &&
            BitOperations.PopCount(board.Occupied) <= tb.MaxPieces)
        {
            TryFilterRootSyzygyDraws(in board, in legalMoves, tb);
        }

        int effectiveLegalCount = _hasRootAllowedMoves ? _rootAllowedCount : legalMoves.Count;
        if (effectiveLegalCount == 1)
        {
            // Only one legal (or WDL-optimal) move: if time limit or shallow search requested, we can still report depth 1
            Move singleMove = _hasRootAllowedMoves ? _rootAllowedMoves[0] : legalMoves[0];
            if (limits.HasDepthLimit && limits.Depth == 1)
            {
                infoCallback?.Invoke(new SearchStatistics
                {
                    Depth = 1,
                    SelDepth = 1,
                    Nodes = 1,
                    TbHits = _workers[0].TbHits,
                    BestMove = singleMove,
                    Pv = [singleMove],
                    ScoreCp = 0,
                    RootScore = 0.0f
                });
                return singleMove;
            }

            if (_timeManager.HasTimeLimit && !limits.Infinite && !limits.Ponder && !limits.HasDepthLimit && !limits.HasNodeLimit)
            {
                _timeManager.CapForSingleMove(maxSoftMs: 5, maxHardMs: 10);
            }
        }

#if TIME_TELEMETRY
        if (telemetry != null && _timeManager.HasTimeLimit && !limits.Infinite && !limits.Ponder && limits.MoveTime <= 0)
        {
            bool isSingleMove = effectiveLegalCount == 1;
            bool isLowTime = telemetryRemMs < 300;
            if (telemetry.JitterPct > 0 && !isSingleMove && !isLowTime)
            {
                float jitterScale = telemetry.SampleJitterScale();
                _timeManager.ApplySoftLimitJitter(jitterScale);
                telemetryJitterApplied = true;
            }

            _pendingTelemetry = default;
            _pendingTelemetry.RemainingTimeMs = telemetryRemMs;
            _pendingTelemetry.IncrementMs = (ushort)Math.Clamp(telemetryIncMs, 0, ushort.MaxValue);
            _pendingTelemetry.MovesToGo = (ushort)Math.Clamp(limits.MovesToGo, 0, ushort.MaxValue);
            _pendingTelemetry.LegacySoftLimitMs = telemetryLegacySoft;
            _pendingTelemetry.LegacyHardLimitMs = telemetryLegacyHard;
            _pendingTelemetry.GameResult = 127; // Unknown in live UCI mode

            TimeTelemetryFlags flags = TimeTelemetryFlags.None;
            if (isSingleMove) flags |= TimeTelemetryFlags.IsSingleMove | TimeTelemetryFlags.IsFilteredOut;
            if (isLowTime) flags |= TimeTelemetryFlags.IsLowTimeScramble | TimeTelemetryFlags.IsFilteredOut;
            if (telemetryJitterApplied) flags |= TimeTelemetryFlags.JitterApplied;
            _pendingTelemetry.Flags = (byte)flags;

            if (!rootFeaturesReady)
            {
                rootTtHit = _tt.TryGet(board.ZobristKey, out rootTtEntry);
                rootTtDepth = rootTtHit ? rootTtEntry.Depth : 0;
                rootInCheck = board.IsInCheck();
                rootStaticEvalCp = rootInCheck
                    ? 0
                    : (rootTtHit && rootTtEntry.StaticEval != short.MinValue
                        ? rootTtEntry.StaticEval
                        : _evaluator.Evaluate(in board).Raw);
                rootTacticalCount = 0;
                for (int i = 0; i < legalMoves.Count; i++)
                {
                    if (legalMoves[i].IsTactical) rootTacticalCount++;
                }
                rootOpenness = PawnTopology.CalculateOpenness(in board);
            }

            unsafe
            {
                fixed (float* featPtr = _pendingTelemetry.Features)
                {
                    telemetry.History.PopulateFeatures(
                        new Span<float>(featPtr, TimeTelemetryRecord.FeatureCount),
                        in board,
                        telemetryRemMs,
                        telemetryOppRemMs,
                        telemetryIncMs,
                        limits.MovesToGo,
                        legalMoves.Count,
                        rootTacticalCount,
                        rootInCheck,
                        rootStaticEvalCp,
                        rootTtHit,
                        rootTtDepth,
                        rootOpenness,
                        oppIncrementMs: -1,
                        ttScoreCp: rootTtHit ? rootTtEntry.Score : 0,
                        ttMoveIsTactical: rootTtHit && !rootTtEntry.BestMove.IsNull && rootTtEntry.BestMove.IsTactical,
                        ttBoundExact: rootTtHit && rootTtEntry.Flags == TTFlags.Exact,
                        threadCount: _threads);
                }
            }

            _hasPendingTelemetry = true;
        }
#endif

        // 6. Wake persistent Lazy SMP helper threads if Threads > 1
        bool hasHelpers = _threads > 1;
        if (hasHelpers)
        {
            _sharedSearchBoard = board;
            _sharedSearchLimits = limits;
            _sharedSearchToken = cancellationToken;
            Volatile.Write(ref _activeHelpers, _threads - 1);
            _helpersDoneEvent.Reset();
            for (int i = 1; i < _threads; i++)
            {
                _workers[i].Wake();
            }
        }

        // 7. Run main search on worker 0
        Move mainBestMove = Move.Null;
        try
        {
            mainBestMove = _workers[0].RunMainSearch(in board, in limits, infoCallback, cancellationToken);
        }
        finally
        {
            // Wait unconditionally for all helpers to finish so neither traces nor TT/worker state
            // can be mutated or freed while a helper is still unwinding.
            _stopped = true;
            if (hasHelpers)
            {
                _helpersDoneEvent.Wait();
            }
        }

        Move selectedMove = _threads > 1 ? SelectBestThread(mainBestMove) : mainBestMove;

        if (_timeManager.HasTimeLimit && !limits.Infinite && !_timeManager.IsPondering && limits.MoveTime <= 0)
        {
            var w0 = _workers[0];
            int compDepth = Math.Clamp(w0.CompletedDepth, 0, 255);
            int elapsedMs = (int)Math.Clamp(_timeManager.ElapsedMilliseconds, 0, int.MaxValue);
            int rawSc = compDepth > 0 ? w0.CompletedBestScore : 0;
            bool mateSc = Math.Abs(rawSc) >= TTEntry.MateBound;
            int oppRem = board.SideToMove == Color.White ? limits.BlackTime : limits.WhiteTime;
            float nodeFrac = !selectedMove.IsNull ? w0.GetRootBestMoveNodeFraction(selectedMove) : 0.0f;
            _timeManager.RecordSearchCompleted(
                compDepth,
                elapsedMs,
                nodeFrac,
                Math.Clamp(rawSc, -32000, 32000),
                oppRem,
                mateSc,
                isSingleMove: effectiveLegalCount == 1);
        }

#if TIME_TELEMETRY
        if (_hasPendingTelemetry && telemetry != null)
        {
            _hasPendingTelemetry = false;
            var mainWorker = _workers[0];
            int completedDepth = Math.Clamp(mainWorker.CompletedDepth, 0, 255);
            int actualMs = (int)Math.Clamp(_timeManager.ElapsedMilliseconds, 0, int.MaxValue);
            int rawScore = mainWorker.CompletedDepth > 0 ? mainWorker.CompletedBestScore : 0;
            bool isMate = Math.Abs(rawScore) >= TTEntry.MateBound;
            short rootEvalCp = (short)Math.Clamp(rawScore, -32000, 32000);
            int evalDelta = isMate ? 0 : telemetry.History.ComputeEvalDelta(rootEvalCp);

            float bestNodeFrac = 0.0f;
            if (!selectedMove.IsNull)
            {
                bestNodeFrac = mainWorker.GetRootBestMoveNodeFraction(selectedMove);
            }

            TimeTelemetryFlags flags = (TimeTelemetryFlags)_pendingTelemetry.Flags;
            if (isMate) flags |= TimeTelemetryFlags.IsMateScore | TimeTelemetryFlags.IsFilteredOut;
            if (_timeManager.HadFailLowSearch) flags |= TimeTelemetryFlags.HadFailLow;
            if (_timeManager.HadScoreDropSearch) flags |= TimeTelemetryFlags.HadScoreDrop;
            if (completedDepth == 0) flags |= TimeTelemetryFlags.IsFilteredOut;

            _pendingTelemetry.ActualTimeSpentMs = actualMs;
            _pendingTelemetry.BestMoveNodeFraction = bestNodeFrac;
            _pendingTelemetry.RootEvalCp = rootEvalCp;
            _pendingTelemetry.EvalDeltaFromPrev = (short)Math.Clamp(evalDelta, short.MinValue, short.MaxValue);
            _pendingTelemetry.ActualCompletedDepth = (byte)completedDepth;
            _pendingTelemetry.BestMoveChanges = (byte)Math.Clamp(_timeManager.BestMoveChanges, 0, 255);
            _pendingTelemetry.Flags = (byte)flags;

            telemetry.WriteRecord(in _pendingTelemetry);

            bool hadCrisis = _timeManager.HadFailLowSearch || _timeManager.HadScoreDropSearch;
            telemetry.History.RecordMove(
                completedDepth,
                actualMs,
                telemetryLegacySoft,
                telemetryLegacyHard,
                _timeManager.BestMoveChanges,
                bestNodeFrac,
                rootEvalCp,
                telemetryOppRemMs,
                hadCrisis,
                isMate);
        }
#endif
        return selectedMove;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void TryFilterRootSyzygyDraws(in Board board, in MoveList legalMoves, ITablebaseProber tb)
    {
        int count = legalMoves.Count;
        Span<sbyte> moveWdls = stackalloc sbyte[count];
        int bestWdl = int.MinValue;
        Board.CopyShallow(in board, out Board work);
        ulong rootTbHits = 0;

        for (int i = 0; i < count; i++)
        {
            Move m = legalMoves[i];
            Piece moved = work.GetPieceAt(m.From);
            work.MakeMove(m, out BoardState st, moved);

            int ourWdl;
            if (!MoveGenerator.HasAnyLegalMove(in work))
            {
                ourWdl = work.IsInCheck() ? 2 : 0;
            }
            else if (work.IsFiftyMoveRule() || work.IsThreefoldRepetition() || work.HasInsufficientMaterial())
            {
                ourWdl = 0;
            }
            else if (tb.TryProbeWdlNoCount(in work, out int oppWdl))
            {
                rootTbHits++;
                ourWdl = -oppWdl;
            }
            else
            {
                work.UnmakeMove(m, in st, moved);
                return;
            }

            work.UnmakeMove(m, in st, moved);
            moveWdls[i] = (sbyte)ourWdl;
            if (ourWdl > bestWdl)
            {
                bestWdl = ourWdl;
            }
        }

        if (bestWdl <= 0)
        {
            _workers[0].TbHits += rootTbHits;
            int allowedIdx = 0;
            for (int i = 0; i < count; i++)
            {
                if (moveWdls[i] == bestWdl)
                {
                    _rootAllowedMoves[allowedIdx++] = legalMoves[i];
                }
            }
            _rootAllowedCount = allowedIdx;
            if (allowedIdx > 0 && allowedIdx < count)
            {
                _hasRootAllowedMoves = true;
            }
        }
    }

    private Move SelectBestThread(Move mainBestMove)
    {
        if (mainBestMove.IsNull) return mainBestMove;

        int minScore = int.MaxValue;
        int validCount = 0;
        for (int i = 0; i < _workers.Length; i++)
        {
            if (_workers[i].CompletedDepth > 0 && !_workers[i].CompletedBestMove.IsNull)
            {
                validCount++;
                if (_workers[i].CompletedBestScore < minScore)
                {
                    minScore = _workers[i].CompletedBestScore;
                }
            }
        }

        if (validCount <= 1) return mainBestMove;

        // Check for proven mate scores first (prefer shortest mate win)
        int bestIdx = 0;
        int bestMateScore = _workers[0].CompletedDepth > 0 ? _workers[0].CompletedBestScore : -Value.InfiniteValue;
        for (int i = 1; i < _workers.Length; i++)
        {
            if (_workers[i].CompletedDepth > 0 && !_workers[i].CompletedBestMove.IsNull &&
                _workers[i].CompletedBestScore >= TTEntry.MateBound &&
                _workers[i].CompletedBestScore > bestMateScore)
            {
                bestMateScore = _workers[i].CompletedBestScore;
                bestIdx = i;
            }
        }
        if (bestMateScore >= TTEntry.MateBound)
        {
            return _workers[bestIdx].CompletedBestMove;
        }

        // Stockfish-style weighted voting across all completed workers
        Span<Move> uniqueMoves = stackalloc Move[validCount];
        Span<long> moveVotes = stackalloc long[validCount];
        int uniqueCount = 0;

        for (int i = 0; i < _workers.Length; i++)
        {
            int depth = _workers[i].CompletedDepth;
            Move m = _workers[i].CompletedBestMove;
            if (depth <= 0 || m.IsNull) continue;

            long weight = (long)(_workers[i].CompletedBestScore - minScore + 14) * depth;
            int found = -1;
            for (int u = 0; u < uniqueCount; u++)
            {
                if (uniqueMoves[u] == m)
                {
                    found = u;
                    break;
                }
            }
            if (found >= 0)
            {
                moveVotes[found] += weight;
            }
            else
            {
                uniqueMoves[uniqueCount] = m;
                moveVotes[uniqueCount] = weight;
                uniqueCount++;
            }
        }

        int winner = 0;
        for (int u = 1; u < uniqueCount; u++)
        {
            if (moveVotes[u] > moveVotes[winner])
            {
                winner = u;
            }
        }

        return uniqueCount > 0 ? uniqueMoves[winner] : mainBestMove;
    }

    /// <summary>
    /// Gets the aggregate nodes (main + QS) searched across all workers.
    /// </summary>
    public ulong GetTotalNodes()
    {
        ulong total = 0;
        for (int i = 0; i < _workers.Length; i++)
        {
            total += _workers[i].Nodes + _workers[i]._qsearch.Nodes;
        }
        return total;
    }

    /// <summary>
    /// Gets the aggregate tablebase hits across all workers.
    /// </summary>
    public ulong GetTotalTbHits()
    {
        ulong total = 0;
        for (int i = 0; i < _workers.Length; i++)
        {
            total += _workers[i].TbHits;
        }
        return total;
    }

    /// <summary>
    /// Internal search worker containing per-thread state, stacks, and history tables.
    /// Pre-allocated once to guarantee zero heap allocations during search.
    /// </summary>
    private sealed class SearchWorker : IDisposable
    {
        public readonly int Id;
        private readonly AlphaBetaEngine _engine;
        private readonly short[] _lmrTable;
        private ulong _checkMask = 511UL;
        private readonly IEvaluator _evaluator;
        private readonly IIncrementalEvaluator? _incEval;
        private readonly TranspositionTable _tt;
        internal readonly QuiescenceSearch _qsearch;
        private Thread? _thread;
        private AutoResetEvent? _wakeEvent;
        private volatile bool _disposing;

        public ulong Nodes;
        public ulong TbHits;
        public int SelDepth;
        public int CompletedDepth;
        public Move CompletedBestMove;
        public int CompletedBestScore;
        public ulong BetaCutoffs;
        public ulong FirstMoveCutoffs;

        private readonly SearchStack[] _stack;
        private readonly HistoryTable _history;
        private readonly CaptureHistory _captureHistory;
        private readonly ContinuationHistory _continuationHistory;
        private readonly CorrectionHistory _correctionHistory;
        private readonly Move[] _counterMoves;
        private readonly List<RootMoveCandidate> _rootCandidates = [];
        private readonly ulong[] _rootMoveNodes = new ulong[4096];
        private ulong _totalRootNodesThisSearch;
        private ulong _lastPawnKey;
        private float _lastOpenness = -1.0f;
        private int _rootDepth;
        private readonly int _rfpMarginOffset;
        private readonly int _lmrOffset;
#if PRUNE_TELEMETRY
        private ulong _pruneRng = 0x9E3779B97F4A7C15UL;
        private uint _currentPruneSearchId;
        public void SetPruneSearchId(uint searchId) => _currentPruneSearchId = searchId;

        private unsafe void CapturePruneTelemetryEntry(
            in Board board,
            int depth,
            int ply,
            int alpha,
            int beta,
            int eval,
            int staticEval,
            int rawEval,
            bool cutNode,
            bool improving,
            bool opponentWorsening,
            bool ttHit,
            in TTEntry entry,
            int ttScore,
            out PruneTelemetryRecord rec)
        {
            rec = default;
            rec.White = board.White;
            rec.Black = board.Black;
            rec.Pawns = board.Pawns;
            rec.Knights = board.Knights;
            rec.Bishops = board.Bishops;
            rec.Rooks = board.Rooks;
            rec.Queens = board.Queens;
            rec.Kings = board.Kings;
            rec.SideToMove = (byte)board.SideToMove;
            rec.Depth = (byte)Math.Clamp(depth, 0, 255);
            rec.Ply = (byte)Math.Clamp(ply, 0, 255);
            rec.CutNode = cutNode ? (byte)1 : (byte)0;
            rec.Beta = (short)Math.Clamp(beta, short.MinValue, short.MaxValue);
            rec.SearchId = _currentPruneSearchId;

            bool hasPrev1 = ply >= 1 && !_stack[ply - 1].InCheck && _stack[ply - 1].StaticEval != -Value.InfiniteValue;
            bool hasPrev2 = ply >= 2 && !_stack[ply - 2].InCheck && _stack[ply - 2].StaticEval != -Value.InfiniteValue;
            bool hasPrev4 = ply >= 4 && !_stack[ply - 4].InCheck && _stack[ply - 4].StaticEval != -Value.InfiniteValue;

            rec.Features[0] = Math.Clamp((eval - beta) / 400.0f, -4.0f, 4.0f);
            rec.Features[1] = BitOperations.PopCount(board.Pawns) / 16.0f;
            rec.Features[2] = rawEval != -Value.InfiniteValue ? Math.Clamp((staticEval - rawEval) / 200.0f, -2.0f, 2.0f) : 0.0f;
            rec.Features[3] = Math.Clamp(Math.Abs(eval) / 1000.0f, 0.0f, 4.0f);
            rec.Features[4] = hasPrev2 ? Math.Clamp((staticEval - _stack[ply - 2].StaticEval) / 400.0f, -4.0f, 4.0f) : 0.0f;
            rec.Features[5] = hasPrev4 ? Math.Clamp((staticEval - _stack[ply - 4].StaticEval) / 400.0f, -4.0f, 4.0f) : 0.0f;
            rec.Features[6] = hasPrev1 ? Math.Clamp((staticEval + _stack[ply - 1].StaticEval) / 400.0f, -4.0f, 4.0f) : 0.0f;
            rec.Features[7] = improving ? 1.0f : 0.0f;
            rec.Features[8] = opponentWorsening ? 1.0f : 0.0f;
            rec.Features[9] = Math.Clamp(depth / 16.0f, 0.0f, 2.0f);
            rec.Features[10] = Math.Clamp(ply / 24.0f, 0.0f, 2.0f);
            rec.Features[11] = _rootDepth > 0 ? Math.Clamp((float)depth / _rootDepth, 0.0f, 1.5f) : 0.5f;
            rec.Features[12] = cutNode ? 1.0f : 0.0f;
            rec.Features[13] = Math.Clamp(_stack[ply].CriticalChain / 8.0f, 0.0f, 2.0f);
            rec.Features[14] = ply >= 1 ? Math.Clamp(_stack[ply - 1].LmrReduction / 6.0f, 0.0f, 2.0f) : 0.0f;
            rec.Features[15] = ttHit ? 1.0f : 0.0f;
            rec.Features[16] = ttHit ? Math.Clamp((entry.Depth - depth) / 8.0f, -2.0f, 2.0f) : -1.0f;
            rec.Features[17] = ttHit ? Math.Clamp((ttScore - beta) / 400.0f, -4.0f, 4.0f) : 0.0f;
            rec.Features[18] = (ttHit && entry.Flags == TTFlags.LowerBound) ? 1.0f : 0.0f;
            rec.Features[19] = (ttHit && entry.Flags == TTFlags.UpperBound) ? 1.0f : 0.0f;
            rec.Features[20] = (ttHit && entry.Flags == TTFlags.Exact) ? 1.0f : 0.0f;
            rec.Features[21] = GetOpenness(in board);
            rec.Features[22] = BitOperations.PopCount(board.Occupied) / 32.0f;
            rec.Features[23] = Math.Clamp(PruneTelemetryRecord.ComputeNonPawnMaterial(in board, board.SideToMove) / 31.0f, 0.0f, 1.5f);
            rec.Features[24] = Math.Clamp(PruneTelemetryRecord.ComputeNonPawnMaterial(in board, board.SideToMove.Opponent()) / 31.0f, 0.0f, 1.5f);
            rec.Features[25] = board.Queens != 0 ? 1.0f : 0.0f;
            rec.Features[26] = (ply >= 1 && !_stack[ply - 1].CurrentMove.IsNull && _stack[ply - 1].CurrentMove.IsCapture) ? 1.0f : 0.0f;
            rec.Features[27] = (ply >= 1 && _stack[ply - 1].CurrentMove == Move.Null) ? 1.0f : 0.0f;
        }

        private void RecordPruneTelemetryExit(
            ref PruneTelemetryRecord rec,
            ulong nodesBefore,
            int score,
            int alpha,
            int beta,
            byte prunedBy,
            CancellationToken cancellationToken)
        {
            if (_engine._stopped || cancellationToken.IsCancellationRequested) return;
            var logger = s_pruneTelemetry;
            if (logger == null) return;

            ulong sub = Nodes >= nodesBefore ? Nodes - nodesBefore : 0UL;
            int subInt = sub > int.MaxValue ? int.MaxValue : (int)sub;
            byte outcome = score >= beta ? (byte)1 : (score <= alpha ? (byte)0 : (byte)2);

            bool isSurprise = (rec.CutNode != 0 && outcome == 0) || (rec.CutNode == 0 && outcome == 1);
            bool isLarge = subInt >= 500;
            int routinePct = logger.RoutineSamplePct;

            float sampleProb;
            if (routinePct >= 100 || isSurprise || isLarge)
            {
                sampleProb = 1.0f;
            }
            else
            {
                // Xorshift64* fast PRNG
                ulong x = _pruneRng;
                x ^= x >> 12;
                x ^= x << 25;
                x ^= x >> 27;
                _pruneRng = x;
                ulong r = (x * 0x2545F4914F6CDD1DUL) >> 32;
                if ((int)(r % 100UL) >= routinePct) return;
                sampleProb = routinePct / 100.0f;
            }

            rec.Outcome = outcome;
            rec.PrunedBy = prunedBy;
            rec.SubtreeNodes = subInt;
            rec.DeepMargin = Math.Clamp(score - beta, -30000, 30000);
            rec.SampleProb = sampleProb;
            logger.WriteRecord(in rec);
        }
#endif

        public SearchWorker(int id, AlphaBetaEngine engine, IEvaluator evaluator, TranspositionTable tt)
        {
            Id = id;
            _rfpMarginOffset = id == 0 ? 0 : ((id & 1) == 1 ? 8 : -8);
            _lmrOffset = id == 0 ? 0 : (id % 3 == 1 ? 1 : (id % 3 == 2 ? -1 : 0));
            _engine = engine;
            _lmrTable = engine.LmrTable;
            if (id > 0 && evaluator is IIncrementalEvaluator inc)
            {
                _evaluator = inc.CreateWorkerInstance();
            }
            else
            {
                _evaluator = evaluator;
            }
            _incEval = _evaluator as IIncrementalEvaluator;
            _tt = tt;

            _stack = new SearchStack[MaxStackSize];
            for (int i = 0; i < MaxStackSize; i++)
            {
                _stack[i].Reset();
            }

            _history = new HistoryTable();
            _captureHistory = new CaptureHistory();
            _continuationHistory = new ContinuationHistory();
            _correctionHistory = new CorrectionHistory();
            _counterMoves = new Move[16 * 64];
            _qsearch = new QuiescenceSearch(_evaluator, tt, _correctionHistory, _incEval, engine.IsTimeUp, engine, _history, _captureHistory, _continuationHistory);
            _qsearch.DeltaSafetyMargin = engine.QsDeltaMargin;
            _qsearch.EnableQsChecks = engine.EnableQsChecks;
        }

        public void StartHelperThread()
        {
            if (Id == 0 || _thread != null) return;
            _wakeEvent = new AutoResetEvent(false);
            _thread = new Thread(HelperThreadLoop)
            {
                Name = $"AnakWorker-{Id}",
                IsBackground = true
            };
            _thread.Start();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Wake() => _wakeEvent?.Set();

        private void HelperThreadLoop()
        {
            while (true)
            {
                _wakeEvent!.WaitOne();
                if (_disposing) break;

                try
                {
                    RunHelperSearch(in _engine._sharedSearchBoard, in _engine._sharedSearchLimits, _engine._sharedSearchToken);
                }
                catch
                {
                    // Helper worker exceptions or cancellations are safely swallowed.
                }
                finally
                {
                    if (Interlocked.Decrement(ref _engine._activeHelpers) == 0)
                    {
                        _engine._helpersDoneEvent.Set();
                    }
                }
            }
        }

        public void Dispose()
        {
            if (_disposing) return;
            _disposing = true;
            _wakeEvent?.Set();
            _thread?.Join();
            _wakeEvent?.Dispose();
            _wakeEvent = null;
            _thread = null;
        }

        public void SetQsDeltaMargin(int margin)
        {
            _qsearch.DeltaSafetyMargin = margin;
        }

        public void SetQsSeeHistDiv(int div)
        {
            _qsearch.SeeHistDiv = div;
        }

        public float GetRootBestMoveNodeFraction(Move bestMove)
        {
            if (_totalRootNodesThisSearch == 0 || bestMove.IsNull) return 0.0f;
            ulong nodes = _rootMoveNodes[((int)bestMove.From << 6) | (int)bestMove.To];
            return Math.Clamp((float)((double)nodes / _totalRootNodesThisSearch), 0.0f, 1.0f);
        }

        public void ResetForSearch()
        {
            _qsearch.Nodes = 0;
            Nodes = 0;
            TbHits = 0;
            SelDepth = 0;
            CompletedDepth = 0;
            CompletedBestMove = Move.Null;
            CompletedBestScore = -Value.InfiniteValue;
            BetaCutoffs = 0;
            FirstMoveCutoffs = 0;
            _rootCandidates.Clear();
            // Reset CorrectionHistory per move: tuned for single-move horizon; persisting unhashed/high-LR
            // entries across full games degrades late-game play (~-100 Elo vs per-move reset).
            _correctionHistory.Clear();
            _checkMask = _engine._timeManager.CheckMask;
            _qsearch.CheckMask = _checkMask;
            for (int i = 0; i < MaxStackSize; i++)
            {
                _stack[i].Reset();
            }
        }

        public void ClearHistories()
        {
            _history.Clear();
            _captureHistory.Clear();
            _continuationHistory.Clear();
            _correctionHistory.Clear();
            _checkMask = _engine._timeManager.CheckMask;
            _qsearch.CheckMask = _checkMask;
            Array.Clear(_counterMoves);
        }

        /// <summary>
        /// Main search loop on Worker 0: Iterative Deepening with Aspiration Windows.
        /// </summary>
        public Move RunMainSearch(
            in Board rootBoard,
            in SearchLimits limits,
            Action<SearchStatistics>? infoCallback,
            CancellationToken cancellationToken)
        {
            Board board = rootBoard;
            int maxDepth = limits.HasDepthLimit ? Math.Min(limits.Depth, MaxSearchDepth) : MaxSearchDepth;

            Move bestMove = Move.Null;
            int bestScore = 0;
            int prevScore = 0;

            // Probe TT for root move initially (must pass root WDL filter if active)
            if (_tt.TryGet(board.ZobristKey, out TTEntry rootEntry) && !rootEntry.BestMove.IsNull && _engine.IsRootMoveAllowed(rootEntry.BestMove))
            {
                bestMove = rootEntry.BestMove;
            }

            // Fallback move if TT has no entry yet
            if (bestMove.IsNull)
            {
                if (_engine._hasRootAllowedMoves && _engine._rootAllowedCount > 0)
                {
                    bestMove = _engine._rootAllowedMoves[0];
                }
                else
                {
                    MoveList legal = default;
                    MoveGenerator.GenerateLegalMoves(in board, ref legal);
                    if (legal.Count > 0)
                    {
                        bestMove = legal[0];
                    }
                }
            }

            long lastIterElapsed = 0;
            bool useStopNet = _engine._timeManager.StopNet != null && _engine._timeManager.HasTimeLimit && !limits.Infinite && limits.MoveTime <= 0;
            int stopStaticEvalCp = 0;
            long stopPrevIterMs = 1;
            long stopIterStartMs = 0;
            ulong stopPrevIterNodes = 1;
            ulong stopIterStartNodes = 0;
            int stopPrevScore = 0;
            float prevStopChangeProb = -1.0f;
            Span<float> stopFeat = stackalloc float[StopNet.FeatureCount];
#if STOP_TELEMETRY
            stopStaticEvalCp = _engine._evaluator.Evaluate(in board);
            int stopCount = 0;
            StopTelemetryRecord[]? stopBuf = s_stopTelemetry != null && _engine._timeManager.HasTimeLimit ? new StopTelemetryRecord[48] : null;
            Move[]? stopMoves = stopBuf != null ? new Move[48] : null;
#else
            if (useStopNet)
            {
                stopStaticEvalCp = _engine._evaluator.Evaluate(in board);
            }
#endif
            _incEval?.InitSearch(in board);
            int expectedDepth = _engine._timeManager.GetEstimatedTargetDepth();
            int completedDepth = 0;
            Array.Clear(_rootMoveNodes);
            _totalRootNodesThisSearch = 0;

            // --- Iterative Deepening ---
            for (int currentDepth = 1; currentDepth <= maxDepth; currentDepth++)
            {
                _rootDepth = currentDepth;
                long currentElapsed = _engine._timeManager.ElapsedMilliseconds;
                long iterDuration = currentElapsed - lastIterElapsed;
                lastIterElapsed = currentElapsed;
                stopIterStartMs = currentElapsed;
                stopIterStartNodes = _engine.GetTotalNodes();
                bool stopHadFailLow = false;
                bool stopHadFailHigh = false;

                if (_engine._stopped ||
                    cancellationToken.IsCancellationRequested ||
                    (limits.HasNodeLimit && _engine.GetTotalNodes() >= limits.Nodes))
                {
                    break;
                }

                if (currentDepth > 1 && _engine._timeManager.HasTimeLimit)
                {
                    long targetTime = GetTargetSearchTime(bestScore, _engine._timeManager.SoftLimitMs, currentDepth, expectedDepth);
                    if (currentDepth >= 6 && _totalRootNodesThisSearch > 0 && !bestMove.IsNull)
                    {
                        double bestMoveFraction = (double)_rootMoveNodes[((int)bestMove.From << 6) | (int)bestMove.To] / _totalRootNodesThisSearch;
                        double nodeScale = Math.Clamp((1.5 - bestMoveFraction) * 1.35, 0.55, 1.65);

                        double entropy = 0.0;
                        int activeMoves = 0;
                        for (int i = 0; i < _rootCandidates.Count; i++)
                        {
                            Move rm = _rootCandidates[i].Move;
                            ulong n = _rootMoveNodes[((int)rm.From << 6) | (int)rm.To];
                            if (n > 0)
                            {
                                double p = (double)n / _totalRootNodesThisSearch;
                                entropy -= p * Math.Log(p);
                                activeMoves++;
                            }
                        }
                        if (activeMoves > 1)
                        {
                            double normEntropy = entropy / Math.Log(activeMoves);
                            double entropyScale = Math.Clamp(0.85 + normEntropy * 0.45, 0.85, 1.30);
                            nodeScale = Math.Clamp(nodeScale * entropyScale, 0.50, 1.80);
                        }

                        targetTime = _engine._timeManager.ApplyNodeScale(targetTime, nodeScale);
                    }
                    // NN-guided doomed half-iteration cutoff: stop earlier (~48%) on quiet positions, hold longer (~75%) on complex positions
                    if (currentDepth >= expectedDepth && _engine._timeManager.StableMoveDepths >= 3)
                    {
                        int stopPct = _engine._timeManager.UsedTimeNetThisMove
                            ? Math.Clamp(60 + (int)MathF.Round(_engine._timeManager.PredictedLogSoftRatio * 18.0f), 48, 75)
                            : 60;
                        if (currentElapsed >= (targetTime * stopPct) / 100)
                        {
                            break;
                        }
                    }
                    // Minimum-depth guard: avoid aborting at depth <= 4 while >= 30% of hard time remains
                    bool allowEarlyExit = currentDepth > 4 || currentElapsed >= (_engine._timeManager.HardLimitMs * 7) / 10;
                    bool stopNetOwnsDoomed = useStopNet && _engine._timeManager.UsedTimeNetThisMove && !_engine._timeManager.IsTimeCrunch && currentDepth > 4;
                    bool legacyDoomed = !stopNetOwnsDoomed && (currentElapsed + (iterDuration * 2) >= _engine._timeManager.HardLimitMs);
                    if (allowEarlyExit && (currentElapsed >= targetTime || legacyDoomed))
                    {
                        break;
                    }
                }

                int score;
                Move iterBestMove = Move.Null;
                Move failHighBestMove = Move.Null;

                // Aspiration Windows for depth >= 6 (volatility-adaptive using TimeNet root prior)
                if (currentDepth >= 6)
                {
                    int clampedPrev = Math.Clamp(prevScore, -3000, 3000);
                    int baseAspDelta = _engine.AspirationDelta;
                    if (_engine._timeManager.UsedTimeNetThisMove)
                    {
                        float volScale = Math.Clamp(1.0f + _engine._timeManager.PredictedLogSoftRatio * 0.45f, 0.75f, 1.45f);
                        baseAspDelta = Math.Max(4, (int)MathF.Round(baseAspDelta * volScale));
                    }
                    if (prevStopChangeProb >= 0.0f)
                    {
                        float stopScale = Math.Clamp(0.85f + prevStopChangeProb, 0.85f, 1.45f);
                        baseAspDelta = Math.Max(4, (int)MathF.Round(baseAspDelta * stopScale));
                    }
                    int delta = baseAspDelta + (clampedPrev * clampedPrev) / 16384;
                    int alpha = Math.Max(-Value.InfiniteValue, prevScore - delta);
                    int beta = Math.Min(Value.InfiniteValue, prevScore + delta);
                    int failHighCount = 0;

                    while (true)
                    {
                        int searchDepth = Math.Max(1, currentDepth - failHighCount);
                        score = SearchRoot(ref board, searchDepth, alpha, beta, out iterBestMove, cancellationToken);

                        if (_engine._stopped || cancellationToken.IsCancellationRequested)
                        {
                            break;
                        }

                        if (score <= alpha)
                        {
                            // Fail-low: widen alpha, avoid narrowing beta to prevent oscillations
                            alpha = Math.Max(-Value.InfiniteValue, alpha - delta);
                            failHighCount = 0;
                            delta += delta + delta / 2;
                            stopHadFailLow = true;

                            // Technique 5.1: Extend time allocation on root fail-low to complete re-search
                            _engine._timeManager.ExtendForFailLow(currentDepth);
                        }
                        else if (score >= beta)
                        {
                            // Fail-high: record the better move at full depth (only adopt with synced PV if re-search times out)
                            if (!iterBestMove.IsNull && searchDepth == currentDepth)
                            {
                                failHighBestMove = iterBestMove;
                            }
                            beta = Math.Min(Value.InfiniteValue, beta + delta);
                            failHighCount++;
                            delta += delta + delta / 2;
                            stopHadFailHigh = true;
                        }
                        else
                        {
                            // Score is within window
                            break;
                        }

                        if (delta > 500)
                        {
                            alpha = -Value.InfiniteValue;
                            beta = Value.InfiniteValue;
                        }
                    }
                }
                else
                {
                    score = SearchRoot(ref board, currentDepth, -Value.InfiniteValue, Value.InfiniteValue, out iterBestMove, cancellationToken);
                }

                // If search was interrupted before completing this depth, discard incomplete iteration
                if (_engine._stopped || cancellationToken.IsCancellationRequested)
                {
                    if (!failHighBestMove.IsNull && failHighBestMove != bestMove)
                    {
                        bestMove = failHighBestMove;
                        CompletedBestMove = bestMove;
                        if (infoCallback != null)
                        {
                            long fhElapsed = _engine._timeManager.ElapsedMilliseconds;
                            ulong fhNodes = _engine.GetTotalNodes();
                            infoCallback(new SearchStatistics
                            {
                                Depth = currentDepth,
                                SelDepth = Math.Max(currentDepth, SelDepth),
                                Nodes = fhNodes,
                                TimeMs = fhElapsed,
                                Nps = fhElapsed > 0 ? (fhNodes * 1000UL) / (ulong)fhElapsed : 0,
                                ScoreCp = bestScore,
                                RootScore = MathF.Tanh(bestScore / 400.0f),
                                BestMove = bestMove,
                                Pv = ExtractPv(in board, bestMove),
                                HashfullPermille = _tt.HashfullPermille(),
                                TbHits = _engine.GetTotalTbHits(),
                            });
                        }
                    }
                    else if (!iterBestMove.IsNull && bestMove.IsNull)
                    {
                        bestMove = iterBestMove;
                    }
                    break;
                }

                if (!iterBestMove.IsNull)
                {
                    bestMove = iterBestMove;
                }
                bestScore = score;
                completedDepth = currentDepth;
                CompletedDepth = currentDepth;
                CompletedBestMove = bestMove;
                CompletedBestScore = bestScore;
                _engine._timeManager.UpdateMoveStability(bestMove, currentDepth);
                _engine._timeManager.HandleScoreDrop(score, prevScore, currentDepth);
                bool stopNetShouldStop = false;
#if STOP_TELEMETRY
                if (stopBuf != null && stopMoves != null)
                {
                    long endMs = _engine._timeManager.ElapsedMilliseconds;
                    ulong endNodes = _engine.GetTotalNodes();
                    long thisIterMs = Math.Max(0L, endMs - stopIterStartMs);
                    ulong thisIterNodes = endNodes >= stopIterStartNodes ? endNodes - stopIterStartNodes : 0UL;
                    if (currentDepth >= 4 && stopCount < stopBuf.Length && Math.Abs(score) < Value.MateValue - currentDepth)
                    {
                        double bmFrac = 0.0;
                        double normEnt = 0.0;
                        if (_totalRootNodesThisSearch > 0 && !bestMove.IsNull)
                        {
                            bmFrac = (double)_rootMoveNodes[((int)bestMove.From << 6) | (int)bestMove.To] / _totalRootNodesThisSearch;
                            double ent = 0.0;
                            int active = 0;
                            for (int ci = 0; ci < _rootCandidates.Count; ci++)
                            {
                                Move rm = _rootCandidates[ci].Move;
                                ulong n = _rootMoveNodes[((int)rm.From << 6) | (int)rm.To];
                                if (n > 0)
                                {
                                    double p = (double)n / _totalRootNodesThisSearch;
                                    ent -= p * Math.Log(p);
                                    active++;
                                }
                            }
                            if (active > 1) normEnt = ent / Math.Log(active);
                        }

                        StopTelemetryRecord rec = default;
                        rec.Depth = (ushort)currentDepth;
                        rec.IterMs = (int)Math.Clamp(thisIterMs, 0L, int.MaxValue);
                        unsafe
                        {
                            StopNet.PopulateFeatures(
                                new Span<float>(rec.Features, StopNet.FeatureCount),
                                _engine._timeManager.PredictedLogSoftRatio,
                                currentDepth,
                                expectedDepth,
                                endMs,
                                _engine._timeManager.BaseSoftLimit,
                                _engine._timeManager.HardLimitMs,
                                thisIterMs,
                                stopPrevIterMs,
                                thisIterNodes,
                                stopPrevIterNodes,
                                _engine._timeManager.StableMoveDepths,
                                _engine._timeManager.BestMoveChanges,
                                bmFrac,
                                normEnt,
                                score,
                                stopPrevScore,
                                stopStaticEvalCp,
                                stopHadFailLow,
                                stopHadFailHigh);
                        }
                        stopBuf[stopCount] = rec;
                        stopMoves[stopCount] = bestMove;
                        stopCount++;
                    }
                    stopPrevIterMs = Math.Max(1L, thisIterMs);
                    stopPrevIterNodes = Math.Max(1UL, thisIterNodes);
                    stopPrevScore = score;
                }
#else
                if (useStopNet && _engine._timeManager.UsedTimeNetThisMove && !_engine._timeManager.IsTimeCrunch && _engine._timeManager.StopNet is { } stopNet)
                {
                    long endMs = _engine._timeManager.ElapsedMilliseconds;
                    ulong endNodes = _engine.GetTotalNodes();
                    long thisIterMs = Math.Max(0L, endMs - stopIterStartMs);
                    ulong thisIterNodes = endNodes >= stopIterStartNodes ? endNodes - stopIterStartNodes : 0UL;
                    if (currentDepth >= 4 && Math.Abs(score) < Value.MateValue - currentDepth)
                    {
                        double bmFrac = 0.0;
                        double normEnt = 0.0;
                        if (_totalRootNodesThisSearch > 0 && !bestMove.IsNull)
                        {
                            bmFrac = (double)_rootMoveNodes[((int)bestMove.From << 6) | (int)bestMove.To] / _totalRootNodesThisSearch;
                            double ent = 0.0;
                            int active = 0;
                            for (int ci = 0; ci < _rootCandidates.Count; ci++)
                            {
                                Move rm = _rootCandidates[ci].Move;
                                ulong n = _rootMoveNodes[((int)rm.From << 6) | (int)rm.To];
                                if (n > 0)
                                {
                                    double p = (double)n / _totalRootNodesThisSearch;
                                    ent -= p * Math.Log(p);
                                    active++;
                                }
                            }
                            if (active > 1) normEnt = ent / Math.Log(active);
                        }

                        StopNet.PopulateFeatures(
                            stopFeat,
                            _engine._timeManager.PredictedLogSoftRatio,
                            currentDepth,
                            expectedDepth,
                            endMs,
                            _engine._timeManager.BaseSoftLimit,
                            _engine._timeManager.HardLimitMs,
                            thisIterMs,
                            stopPrevIterMs,
                            thisIterNodes,
                            stopPrevIterNodes,
                            _engine._timeManager.StableMoveDepths,
                            _engine._timeManager.BestMoveChanges,
                            bmFrac,
                            normEnt,
                            score,
                            stopPrevScore,
                            stopStaticEvalCp,
                            stopHadFailLow,
                            stopHadFailHigh);
                        StopNetOutput stopOut = stopNet.Evaluate(stopFeat);
                        prevStopChangeProb = stopOut.ChangeProbability;

                        float nextRatio = MathF.Exp(Math.Clamp(stopOut.LogNextIterRatio, -1.0f, 2.5f));
                        long predNextIterMs;
                        if (endMs >= 2 && endNodes > 0 && thisIterNodes > 0)
                        {
                            double predNextNodes = thisIterNodes * (double)nextRatio;
                            predNextIterMs = (long)(predNextNodes * endMs / endNodes);
                        }
                        else
                        {
                            predNextIterMs = (long)(Math.Max(1L, thisIterMs) * nextRatio);
                        }
                        long doomedScaled = (predNextIterMs * _engine._timeManager.StopNetDoomedPct) / 100;
                        float changeThreshold = _engine._timeManager.StopNetChangeTenths / 1000.0f;
                        if (endMs + doomedScaled >= _engine._timeManager.HardLimitMs)
                        {
                            stopNetShouldStop = true;
                        }
                        else if (currentDepth >= expectedDepth && endMs >= (_engine._timeManager.SoftLimitMs * _engine._timeManager.StopNetSoftGatePct) / 100 && stopOut.ChangeProbability < changeThreshold)
                        {
                            stopNetShouldStop = true;
                        }
                    }
                    stopPrevIterMs = Math.Max(1L, thisIterMs);
                    stopPrevIterNodes = Math.Max(1UL, thisIterNodes);
                    stopPrevScore = score;
                }
#endif
                prevScore = score;
#if TIME_TELEMETRY
                if (_engine._hasPendingTelemetry && currentDepth <= 2 && _rootCandidates.Count > 1)
                {
                    int top1 = int.MinValue;
                    int top2 = int.MinValue;
                    for (int ci = 0; ci < _rootCandidates.Count; ci++)
                    {
                        int cs = _rootCandidates[ci].MateIn > 0
                            ? 32000 - _rootCandidates[ci].MateIn
                            : (_rootCandidates[ci].MateIn < 0 ? -32000 - _rootCandidates[ci].MateIn : _rootCandidates[ci].ScoreCp);
                        if (cs > top1)
                        {
                            top2 = top1;
                            top1 = cs;
                        }
                        else if (cs > top2)
                        {
                            top2 = cs;
                        }
                    }
                    if (top2 > int.MinValue)
                    {
                        unsafe
                        {
                            _engine._pendingTelemetry.Features[13] = MathF.Tanh(Math.Max(0, top1 - top2) / 200.0f);
                        }
                    }
                }
#endif

                // Extract PV from Transposition Table
                List<Move> pv = ExtractPv(in board, bestMove);

                // Send UCI info callback
                long elapsedMs = _engine._timeManager.ElapsedMilliseconds;
                ulong totalNodes = _engine.GetTotalNodes();
                ulong nps = elapsedMs > 0 ? (totalNodes * 1000UL) / (ulong)elapsedMs : 0;

                float? cutoffEff = BetaCutoffs > 0
                    ? (float)(FirstMoveCutoffs * 100.0 / BetaCutoffs)
                    : null;

                var stats = new SearchStatistics
                {
                    Depth = currentDepth,
                    SelDepth = Math.Max(currentDepth, SelDepth),
                    Nodes = totalNodes,
                    TimeMs = elapsedMs,
                    Nps = nps,
                    BestMove = bestMove,
                    Pv = pv,
                    HashfullPermille = _tt.HashfullPermille(),
                    BetaCutoffEfficiency = cutoffEff,
                    TbHits = _engine.GetTotalTbHits(),
                };

                if (score >= TTEntry.MateBound)
                {
                    int matePlies = Value.MateValue - score;
                    int mateMoves = (matePlies + 1) / 2;
                    stats.MateIn = mateMoves;
                    stats.RootScore = 0.999f;
                }
                else if (score <= -TTEntry.MateBound)
                {
                    int matePlies = -Value.MateValue - score;
                    int mateMoves = (matePlies - 1) / 2;
                    stats.MateIn = mateMoves;
                    stats.RootScore = -0.999f;
                }
                else
                {
                    stats.ScoreCp = score;
                    _engine.LastScoreCp = score;
                    stats.RootScore = MathF.Tanh(score / 400.0f);
                }

                // Populate top candidate moves only when requested by UI callers (UCI ignores TopMoves)
                if (_engine.PopulateTopMoves && infoCallback != null && _rootCandidates.Count > 0)
                {
                    var byMove = new Dictionary<Move, RootMoveCandidate>();
                    foreach (var c in _rootCandidates)
                    {
                        byMove[c.Move] = c;
                    }

                    var sorted = byMove.Values
                        .OrderByDescending(c => c.MateIn > 0 ? 100000 - c.MateIn : (c.MateIn < 0 ? -100000 - c.MateIn : c.ScoreCp))
                        .ToList();

                    int bestIdx = sorted.FindIndex(c => c.Move == bestMove);
                    if (bestIdx > 0)
                    {
                        var bm = sorted[bestIdx];
                        sorted.RemoveAt(bestIdx);
                        sorted.Insert(0, bm);
                    }

                    List<RootMoveCandidate> top5 = [];
                    for (int i = 0; i < Math.Min(5, sorted.Count); i++)
                    {
                        var cand = sorted[i];
                        List<Move> candPv = cand.Move == bestMove ? pv : ExtractPv(in board, cand.Move);
                        top5.Add(cand with { Pv = candPv });
                    }
                    stats.TopMoves = top5;
                }

                infoCallback?.Invoke(stats);

                // Stop if mate found within current depth or StopNet triggered clean early exit
                if (stopNetShouldStop || Math.Abs(score) >= Value.MateValue - currentDepth)
                {
                    break;
                }
            }

#if STOP_TELEMETRY
            if (stopBuf != null && stopMoves != null && stopCount > 0 && s_stopTelemetry != null && !bestMove.IsNull)
            {
                s_stopTelemetry.WriteBatch(stopBuf.AsSpan(0, stopCount), stopMoves.AsSpan(0, stopCount), bestMove);
                s_stopTelemetry.Flush();
            }
#endif
            return bestMove;
        }

        private long GetTargetSearchTime(int score, long softLimitMs, int depth, int expectedDepth)
        {
            // If in time crunch, use 60% of soft limit to guarantee zero timeouts
            if (_engine._timeManager.IsTimeCrunch)
            {
                return (long)(softLimitMs * 0.60f);
            }

            // Depth guard: never terminate early before depth reaches expected target depth.
            // Early cutoff at shallow depths truncates basic tactical calculation.
            if (depth < expectedDepth)
            {
                return softLimitMs;
            }

            // Case 1: Pos is bad (score <= -50 cp)
            // No reason to look for blunders; keep going with the main models using 100% of time.
            if (score <= -50)
            {
                return softLimitMs;
            }

            // Case 3: Pos is decisively won (score >= 450 cp, >= +4.5 pawns)
            // When decisively ahead, target depth is reached, and move has been confirmed stable for >= 3 plies,
            // comfortably conclude main search at 85% soft limit (saving clock for future moves).
            if (score >= 450 && _engine._timeManager.StableMoveDepths >= 3)
            {
                return (long)(softLimitMs * 0.85f);
            }

            // In all other cases: main search gets 100% of soft limit!
            return softLimitMs;
        }

        /// <summary>
        /// Helper search loop for Lazy SMP workers.
        /// Helper threads run iterative deepening independently, populating the shared TT.
        /// </summary>
        public void RunHelperSearch(in Board rootBoard, in SearchLimits limits, CancellationToken cancellationToken)
        {
            Board board = rootBoard;
            int maxDepth = limits.HasDepthLimit ? Math.Min(limits.Depth, MaxSearchDepth) : MaxSearchDepth;

            // Offset helper start depth and apply Stockfish-style depth-skip diversity
            int startDepth = 1 + (Id & 1);
            int prevScore = 0;
            _incEval?.InitSearch(in board);

            for (int currentDepth = startDepth; currentDepth <= maxDepth; currentDepth++)
            {
                // Skip selected depths on helper threads >= 4 depth to spread threads across the tree
                if (currentDepth >= 4 && ((currentDepth + Id) & 3) == 0)
                {
                    continue;
                }

                _rootDepth = currentDepth;
                if (_engine._stopped || cancellationToken.IsCancellationRequested)
                {
                    break;
                }

                int score;
                Move iterBestMove = Move.Null;

                if (currentDepth >= 6)
                {
                    int delta = _engine.AspirationDelta + ((Id % 3) * 5);
                    int alpha = Math.Max(-Value.InfiniteValue, prevScore - delta);
                    int beta = Math.Min(Value.InfiniteValue, prevScore + delta);
                    int failHighCount = 0;

                    while (true)
                    {
                        int searchDepth = Math.Max(1, currentDepth - failHighCount);
                        score = SearchRoot(ref board, searchDepth, alpha, beta, out iterBestMove, cancellationToken);

                        if (_engine._stopped || cancellationToken.IsCancellationRequested)
                        {
                            break;
                        }

                        if (score <= alpha)
                        {
                            alpha = Math.Max(-Value.InfiniteValue, alpha - delta);
                            failHighCount = 0;
                            delta += delta + (delta / 2);
                        }
                        else if (score >= beta)
                        {
                            if (!iterBestMove.IsNull)
                            {
                                CompletedBestMove = iterBestMove;
                            }
                            beta = Math.Min(Value.InfiniteValue, beta + delta);
                            failHighCount++;
                            delta += delta + (delta / 2);
                        }
                        else
                        {
                            break;
                        }

                        if (delta > 500)
                        {
                            alpha = -Value.InfiniteValue;
                            beta = Value.InfiniteValue;
                            failHighCount = 0;
                        }
                    }
                }
                else
                {
                    score = SearchRoot(ref board, currentDepth, -Value.InfiniteValue, Value.InfiniteValue, out iterBestMove, cancellationToken);
                }

                if (_engine._stopped || cancellationToken.IsCancellationRequested)
                {
                    break;
                }

                if (!iterBestMove.IsNull)
                {
                    CompletedDepth = currentDepth;
                    CompletedBestMove = iterBestMove;
                    CompletedBestScore = score;
                }
                prevScore = score;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        private PruneNetOutput EvaluatePruneNet(
            PruneNet net,
            in Board board,
            int depth,
            int ply,
            int beta,
            int eval,
            int staticEval,
            int rawEval,
            bool cutNode,
            bool improving,
            bool opponentWorsening,
            bool ttHit,
            in TTEntry entry,
            int ttScore)
        {
            Span<float> f = stackalloc float[PruneNet.FullFeatureCount];
            bool hasPrev1 = ply >= 1 && !_stack[ply - 1].InCheck && _stack[ply - 1].StaticEval != -Value.InfiniteValue;
            bool hasPrev2 = ply >= 2 && !_stack[ply - 2].InCheck && _stack[ply - 2].StaticEval != -Value.InfiniteValue;
            bool hasPrev4 = ply >= 4 && !_stack[ply - 4].InCheck && _stack[ply - 4].StaticEval != -Value.InfiniteValue;

            f[0] = Math.Clamp((eval - beta) / 400.0f, -4.0f, 4.0f);
            f[1] = BitOperations.PopCount(board.Pawns) / 16.0f;
            f[2] = rawEval != -Value.InfiniteValue ? Math.Clamp((staticEval - rawEval) / 200.0f, -2.0f, 2.0f) : 0.0f;
            f[3] = Math.Clamp(Math.Abs(eval) / 1000.0f, 0.0f, 4.0f);
            f[4] = hasPrev2 ? Math.Clamp((staticEval - _stack[ply - 2].StaticEval) / 400.0f, -4.0f, 4.0f) : 0.0f;
            f[5] = hasPrev4 ? Math.Clamp((staticEval - _stack[ply - 4].StaticEval) / 400.0f, -4.0f, 4.0f) : 0.0f;
            f[6] = hasPrev1 ? Math.Clamp((staticEval + _stack[ply - 1].StaticEval) / 400.0f, -4.0f, 4.0f) : 0.0f;
            f[7] = improving ? 1.0f : 0.0f;
            f[8] = opponentWorsening ? 1.0f : 0.0f;
            f[9] = Math.Clamp(depth / 16.0f, 0.0f, 2.0f);
            f[10] = Math.Clamp(ply / 24.0f, 0.0f, 2.0f);
            f[11] = _rootDepth > 0 ? Math.Clamp((float)depth / _rootDepth, 0.0f, 1.5f) : 0.5f;
            f[12] = cutNode ? 1.0f : 0.0f;
            f[13] = Math.Clamp(_stack[ply].CriticalChain / 8.0f, 0.0f, 2.0f);
            f[14] = ply >= 1 ? Math.Clamp(_stack[ply - 1].LmrReduction / 6.0f, 0.0f, 2.0f) : 0.0f;
            f[15] = ttHit ? 1.0f : 0.0f;
            f[16] = ttHit ? Math.Clamp((entry.Depth - depth) / 8.0f, -2.0f, 2.0f) : -1.0f;
            f[17] = ttHit ? Math.Clamp((ttScore - beta) / 400.0f, -4.0f, 4.0f) : 0.0f;
            f[18] = (ttHit && entry.Flags == TTFlags.LowerBound) ? 1.0f : 0.0f;
            f[19] = (ttHit && entry.Flags == TTFlags.UpperBound) ? 1.0f : 0.0f;
            f[20] = (ttHit && entry.Flags == TTFlags.Exact) ? 1.0f : 0.0f;
            f[21] = 0.0f; // openness pruned in Stage 2
            f[22] = BitOperations.PopCount(board.Occupied) / 32.0f;
            f[23] = Math.Clamp(PruneNet.ComputeNonPawnMaterial(in board, board.SideToMove) / 31.0f, 0.0f, 1.5f);
            f[24] = Math.Clamp(PruneNet.ComputeNonPawnMaterial(in board, board.SideToMove.Opponent()) / 31.0f, 0.0f, 1.5f);
            f[25] = 0.0f; // has_queens pruned in Stage 2
            f[26] = (ply >= 1 && !_stack[ply - 1].CurrentMove.IsNull && _stack[ply - 1].CurrentMove.IsCapture) ? 1.0f : 0.0f;
            f[27] = (ply >= 1 && _stack[ply - 1].CurrentMove == Move.Null) ? 1.0f : 0.0f;

            return net.EvaluateFromFull28(f);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private float GetOpenness(in Board board)
        {
            ulong pKey = board.PawnKey;
            if (pKey == _lastPawnKey && _lastOpenness >= 0.0f)
            {
                return _lastOpenness;
            }

            float val = PawnTopology.CalculateOpenness(in board);
            _lastPawnKey = pKey;
            _lastOpenness = val;
            return val;
        }

        /// <summary>
        /// Root search with PVS move ordering and TT update.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        private int SearchRoot(
            ref Board board,
            int depth,
            int alpha,
            int beta,
            out Move rootBestMove,
            CancellationToken cancellationToken)
        {
            rootBestMove = Move.Null;
            int alphaOrig = alpha;
            ulong key = board.ZobristKey;

            bool ttHit = _tt.TryGet(key, out TTEntry entry);
            Move ttMove = ttHit ? entry.BestMove : Move.Null;

            _stack[0].Reset();
            _stack[0].InCheck = board.IsInCheck();
            if (!_stack[0].InCheck)
            {
                int rawEval = (ttHit && entry.StaticEval != short.MinValue)
                    ? entry.StaticEval
                    : _evaluator.Evaluate(in board).Raw;
                _stack[0].StaticEval = _correctionHistory.GetAdjustedEval(in board, Piece.None, Square.None, rawEval);
            }

            // Root move picker
            var picker = new MovePicker(
                in board,
                ttMove,
                killer0: Move.Null,
                killer1: Move.Null,
                counterMove: Move.Null,
                _history,
                _captureHistory,
                _continuationHistory,
                inCheck: _stack[0].InCheck);

            int bestScore = -Value.InfiniteValue;
            int movesSearched = 0;

            Unsafe.SkipInit(out MoveBuffer64 quietsSearched);
            Unsafe.SkipInit(out PieceBuffer64 quietsSearchedPiece);
            int quietsCount = 0;
            Unsafe.SkipInit(out MoveBuffer32 capturesSearched);
            Unsafe.SkipInit(out PieceBuffer32 capturesSearchedPiece);
            Unsafe.SkipInit(out PieceBuffer32 capturesSearchedVictim);
            int capturesCount = 0;
            float rootOpenness = depth >= 3 ? GetOpenness(in board) : 0.5f;
            if (rootOpenness >= 0.55f && BitOperations.PopCount(board.Occupied) <= 16)
            {
                rootOpenness = 0.50f;
            }

            if (Id == 0)
            {
                _rootCandidates.Clear();
            }

            while (picker.Next(out Move move))
            {
                if (_engine._hasRootAllowedMoves && !_engine.IsRootMoveAllowed(move))
                {
                    continue;
                }

                ulong nodesBefore = Nodes;
                Piece movedPiece = board.GetPieceAt(move.From);
                board.MakeMove(move, out BoardState state, movedPiece);
                _engine._searchTrace?.WriteEdge(key, board.ZobristKey, move);
                _tt.Prefetch(board.ZobristKey);
                Nodes++;
                _incEval?.PushMove(move, movedPiece, state.CapturedPiece, in board);

                _stack[0].CurrentMove = move;
                _stack[0].MovedPiece = movedPiece;

                int score;
                if (movesSearched == 0)
                {
                    // PV move searched with full window
                    score = -AlphaBeta<PvNode>(ref board, depth - 1, -beta, -alpha, ply: 1, cutNode: false, cancellationToken);
                }
                else
                {
                    // LMR / null-window search
                    int r = 0;
                    if (depth >= 3 && movesSearched > 1 && !move.IsCapture && !move.IsPromotion && !_stack[0].InCheck)
                    {
                        r = _engine.GetLmrReduction(depth, movesSearched);
                        r = SearchHeuristics.AdjustLmrForTopology(r, rootOpenness, isPv: true, isTactical: false, inCheck: false);

                        int hist = _history.GetScore(movedPiece.Color(), move, picker.GetEnemyThreats());
                        if (hist < -_engine.HistoryThreshold) r++;
                        else if (hist > _engine.HistoryThreshold) r--;
                        r = Math.Clamp(r, 0, depth - 2);
                    }

                    int nextDepth = depth - 1;
                    int searchDepth = Math.Max(0, nextDepth - r);
                    score = -AlphaBeta<NonPvNode>(ref board, searchDepth, -alpha - 1, -alpha, ply: 1, cutNode: true, cancellationToken);

                    if (!_engine._stopped && score > alpha && searchDepth < nextDepth)
                    {
                        score = -AlphaBeta<NonPvNode>(ref board, nextDepth, -alpha - 1, -alpha, ply: 1, cutNode: true, cancellationToken);
                    }

                    if (!_engine._stopped && score > alpha)
                    {
                        // Full window re-search on PVS fail-high
                        score = -AlphaBeta<PvNode>(ref board, nextDepth, -beta, -alpha, ply: 1, cutNode: false, cancellationToken);
                    }
                }

                board.UnmakeMove(move, in state, movedPiece);
                _incEval?.RollbackTo(0);

                if (Id == 0)
                {
                    ulong moveNodes = Nodes - nodesBefore;
                    _rootMoveNodes[((int)move.From << 6) | (int)move.To] += moveNodes;
                    _totalRootNodesThisSearch += moveNodes;
                }

                if (Id == 0)
                {
                    int moveCp = 0;
                    int moveMate = 0;
                    if (score >= TTEntry.MateBound)
                    {
                        moveMate = (Value.MateValue - score + 1) / 2;
                    }
                    else if (score <= -TTEntry.MateBound)
                    {
                        moveMate = (-Value.MateValue - score - 1) / 2;
                    }
                    else
                    {
                        moveCp = score;
                    }

                    _rootCandidates.Add(new RootMoveCandidate(move, moveCp, moveMate));
                }

                if (_engine._stopped || cancellationToken.IsCancellationRequested)
                {
                    return 0;
                }

                movesSearched++;

                if (!move.IsCapture && !move.IsPromotion && quietsCount < 64)
                {
                    Unsafe.Add(ref Unsafe.As<MoveBuffer64, Move>(ref quietsSearched), quietsCount) = move;
                    Unsafe.Add(ref Unsafe.As<PieceBuffer64, Piece>(ref quietsSearchedPiece), quietsCount) = movedPiece;
                    quietsCount++;
                }
                else if (move.IsCapture && capturesCount < 32)
                {
                    Unsafe.Add(ref Unsafe.As<MoveBuffer32, Move>(ref capturesSearched), capturesCount) = move;
                    Unsafe.Add(ref Unsafe.As<PieceBuffer32, Piece>(ref capturesSearchedPiece), capturesCount) = movedPiece;
                    Unsafe.Add(ref Unsafe.As<PieceBuffer32, Piece>(ref capturesSearchedVictim), capturesCount) = state.CapturedPiece;
                    capturesCount++;
                }

                if (score > bestScore)
                {
                    bestScore = score;
                    rootBestMove = move;

                    if (score > alpha)
                    {
                        alpha = score;

                        if (score >= beta)
                        {
                            // Beta cutoff at root
                            BetaCutoffs++;
                            if (movesSearched == 1)
                            {
                                FirstMoveCutoffs++;
                            }
                            UpdateHistoriesOnCutoff(in board, move, movedPiece, depth,
                                MemoryMarshal.CreateReadOnlySpan(ref Unsafe.As<MoveBuffer64, Move>(ref quietsSearched), quietsCount),
                                MemoryMarshal.CreateReadOnlySpan(ref Unsafe.As<PieceBuffer64, Piece>(ref quietsSearchedPiece), quietsCount),
                                MemoryMarshal.CreateReadOnlySpan(ref Unsafe.As<MoveBuffer32, Move>(ref capturesSearched), capturesCount),
                                MemoryMarshal.CreateReadOnlySpan(ref Unsafe.As<PieceBuffer32, Piece>(ref capturesSearchedPiece), capturesCount),
                                MemoryMarshal.CreateReadOnlySpan(ref Unsafe.As<PieceBuffer32, Piece>(ref capturesSearchedVictim), capturesCount),
                                prev1Piece: Piece.None, prev1To: Square.None, prev2Piece: Piece.None, prev2To: Square.None,
                                enemyThreats: (!move.IsCapture && !move.IsPromotion) ? picker.GetEnemyThreats() : 0UL);
                            break;
                        }
                    }
                }
            }

            if (movesSearched == 0)
            {
                return _stack[0].InCheck ? -Value.MateValue : 0;
            }

            // Store in TT
            TTFlags flag = (bestScore >= beta) ? TTFlags.LowerBound : (bestScore > alphaOrig ? TTFlags.Exact : TTFlags.UpperBound);
            Move storeMove = !rootBestMove.IsNull ? rootBestMove : ttMove;
            _tt.Store(key, storeMove, (byte)Math.Clamp(depth, 0, 255), TTEntry.ScoreToTt(bestScore, 0), _tt.CurrentAge, flag);

            return bestScore;
        }

        private interface INodeType
        {
            static abstract bool IsPv { get; }
        }

        private readonly struct PvNode : INodeType
        {
            public static bool IsPv => true;
        }

        private readonly struct NonPvNode : INodeType
        {
            public static bool IsPv => false;
        }

        /// <summary>
        /// Negamax search with Principal Variation Search, Transposition Table, and dynamic pruning.
        /// Generic on <typeparamref name="TNode"/> so RyuJIT dead-code-eliminates all PV/Non-PV branches.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        private int AlphaBeta<TNode>(
            ref Board board,
            int depth,
            int alpha,
            int beta,
            int ply,
            bool cutNode,
            CancellationToken cancellationToken,
            int knownInCheck = -1)
            where TNode : struct, INodeType
        {
            bool isPv = TNode.IsPv;
            if (_engine._stopped)
            {
                return 0;
            }

            // Update selective depth
            if (ply > SelDepth)
            {
                SelDepth = ply;
            }

            // 1. Repetition & Fifty-move draw detection
            // Must run before Quiescence Search so leaf moves (depth == 0) that repeat are scored as 0.
            bool hasPriorOccurrence = false;
            if (ply > 0 && board.HalfmoveClock >= 4)
            {
                if (board.IsFiftyMoveRule())
                {
                    if (!board.IsInCheck() || MoveGenerator.HasAnyLegalMove(in board))
                    {
                        return 0;
                    }
                    return -Value.MateValue + ply;
                }
                if (board.IsRepetition(ply, out hasPriorOccurrence))
                {
                    return 0;
                }
            }

            // Upcoming repetition detection (Cuckoo hashing): prove 1-move repetition draw early
            if (alpha < 0 && board.HalfmoveClock >= 3 && board.HasUpcomingRepetition(ply))
            {
                alpha = 0;
                if (alpha >= beta)
                {
                    return alpha;
                }
            }

            // Check detection & check extension
            bool inCheck = knownInCheck >= 0 ? knownInCheck != 0 : board.IsInCheck();
            _stack[ply].InCheck = inCheck;

            if (inCheck && depth < MaxSearchDepth && ply < 2 * _rootDepth)
            {
                depth++;
            }

            // 2. Quiescence Search at leaf nodes (inCheck is guaranteed false here)
            if (depth <= 0)
            {
                Piece qPrev1Piece = ply >= 1 ? _stack[ply - 1].MovedPiece : Piece.None;
                Square qPrev1To = ply >= 1 && !_stack[ply - 1].CurrentMove.IsNull ? _stack[ply - 1].CurrentMove.To : Square.None;
                return _qsearch.Search(ref board, alpha, beta, ply, qsDepth: 0, knownInCheck: 0, qPrev1Piece, qPrev1To);
            }

            // Stack limit safety
            if (ply >= MaxSearchDepth)
            {
                return _evaluator.Evaluate(in board).Raw;
            }

            // Clear child killers so stale siblings don't pollute move ordering
            if (ply + 1 < MaxStackSize)
            {
                _stack[ply + 1].Killer0 = Move.Null;
                _stack[ply + 1].Killer1 = Move.Null;
            }

            // Periodic time management, node limit & cancellation check (dynamically masked for low-time safety)
            if ((Nodes & _checkMask) == 0)
            {
                if (_engine._stopped ||
                    cancellationToken.IsCancellationRequested ||
                    (_rootDepth > 1 && _engine._timeManager.IsHardTimeUp()) ||
                    (_engine._nodeLimit > 0 && (Id == 0 ? _engine.GetTotalNodes() >= _engine._nodeLimit : Nodes >= _engine._nodeLimit)))
                {
                    _engine._stopped = true;
                    return 0;
                }
            }

            int alphaOrig = alpha;
            ulong key = board.ZobristKey;

            // 3. Mate Distance Pruning
            int alphaM = Math.Max(alpha, -Value.MateValue + ply);
            int betaM = Math.Min(beta, Value.MateValue - (ply + 1));
            if (alphaM >= betaM)
            {
                return alphaM;
            }
            alpha = alphaM;
            beta = betaM;

            // 3a. Insufficient Material Draw Detection
            if (ply > 0 && board.HasInsufficientMaterial())
            {
                return 0;
            }

            // 3b. Syzygy Tablebase WDL Probe (check TB availability first to avoid PopCount when no TB is loaded)
            if (_engine.Tablebase is { MaxPieces: > 0 } inTreeTb &&
                board.HalfmoveClock == 0 &&
                board.Castling == CastlingRights.None &&
                depth >= inTreeTb.SyzygyProbeDepth &&
                ply > 0 &&
                _stack[ply].ExcludedMove.IsNull)
            {
                int pieceCount = BitOperations.PopCount(board.Occupied);
                if (pieceCount <= 7 && pieceCount <= inTreeTb.MaxPieces &&
                    inTreeTb.TryProbeWdlNoCount(in board, out int wdl))
                {
                    TbHits++;
                    int tbScore = wdl switch
                    {
                        2 => 20000 - ply,
                        1 => 100,   // Cursed win
                        0 => 0,     // Draw
                        -1 => -100, // Blessed loss
                        -2 => -(20000 - ply),
                        _ => 0
                    };

                    TTFlags flag = TTFlags.Exact;
                    if (tbScore >= beta) flag = TTFlags.LowerBound;
                    else if (tbScore <= alpha) flag = TTFlags.UpperBound;

                    _tt.Store(key, Move.Null, (byte)Math.Clamp(depth, 0, 255), TTEntry.ScoreToTt(tbScore, ply), _tt.CurrentAge, flag);

                    return tbScore;
                }
            }

            // 4. Transposition Table Probe
            bool ttHit = _tt.TryGet(key, out TTEntry entry);
            Move ttMove = ttHit ? entry.BestMove : Move.Null;
            int ttScore = ttHit ? TTEntry.ScoreFromTt(entry.Score, ply) : 0;

            // TT Cutoff for non-PV nodes (when no prior game-history occurrence)
            if (!isPv && !hasPriorOccurrence && ttHit && entry.Depth >= depth && _stack[ply].ExcludedMove.IsNull)
            {
                if (entry.Flags == TTFlags.Exact) return ttScore;
                if (entry.Flags == TTFlags.LowerBound && ttScore >= beta)
                {
                    if (ply >= 1 && !_stack[ply - 1].CurrentMove.IsNull && !_stack[ply - 1].CurrentMove.IsCapture && !_stack[ply - 1].CurrentMove.IsPromotion)
                    {
                        Move prevMove = _stack[ply - 1].CurrentMove;
                        Piece prevPiece = _stack[ply - 1].MovedPiece;
                        int malus = HistoryTable.CalculateMalus(depth) >> 1;
                        _history.Update(board.SideToMove.Opponent(), prevMove, -malus);
                        if (ply >= 2 && _stack[ply - 2].MovedPiece != Piece.None && !_stack[ply - 2].CurrentMove.IsNull)
                        {
                            _continuationHistory.Update1Ply(_stack[ply - 2].MovedPiece, _stack[ply - 2].CurrentMove.To, prevPiece, prevMove.To, -malus);
                        }
                    }
                    return ttScore;
                }
                if (entry.Flags == TTFlags.UpperBound && ttScore <= alpha) return ttScore;
            }

            Piece prev1Piece = ply >= 1 ? _stack[ply - 1].MovedPiece : Piece.None;
            Square prev1To = ply >= 1 && !_stack[ply - 1].CurrentMove.IsNull ? _stack[ply - 1].CurrentMove.To : Square.None;

            // 5. Static Evaluation
            Piece prev2Piece = ply >= 2 ? _stack[ply - 2].MovedPiece : Piece.None;
            Square prev2To = ply >= 2 && !_stack[ply - 2].CurrentMove.IsNull ? _stack[ply - 2].CurrentMove.To : Square.None;
            Piece prev4Piece = ply >= 4 ? _stack[ply - 4].MovedPiece : Piece.None;
            Square prev4To = ply >= 4 && !_stack[ply - 4].CurrentMove.IsNull ? _stack[ply - 4].CurrentMove.To : Square.None;
            int staticEval = -Value.InfiniteValue;
            int rawEval = -Value.InfiniteValue;
            int eval = -Value.InfiniteValue;
            int mlpResidual = 0;
            if (!inCheck)
            {
                if (ttHit && entry.StaticEval != short.MinValue)
                {
                    rawEval = entry.StaticEval;
                }
                else
                {
                    rawEval = _evaluator.Evaluate(in board).Raw;
                    mlpResidual = _evaluator.LastMlpResidualCp;
                }
                staticEval = _correctionHistory.GetAdjustedEval(in board, prev1Piece, prev1To, prev2Piece, prev2To, rawEval);
                eval = staticEval;

                if (ttHit)
                {
                    if (entry.Flags == TTFlags.Exact)
                    {
                        eval = ttScore;
                    }
                    else if (entry.Flags == TTFlags.LowerBound && ttScore > eval)
                    {
                        eval = ttScore;
                    }
                    else if (entry.Flags == TTFlags.UpperBound && ttScore < eval)
                    {
                        eval = ttScore;
                    }
                }
            }
            _stack[ply].StaticEval = staticEval;

            // Hindsight Reductions & Extensions (Parent-Child Eval Jump)
            if (!inCheck && ply >= 1 && _stack[ply - 1].LmrReduction >= 2 &&
                !_stack[ply - 1].InCheck && _stack[ply - 1].StaticEval != -Value.InfiniteValue &&
                staticEval != -Value.InfiniteValue)
            {
                int evalSum = staticEval + _stack[ply - 1].StaticEval;
                if (_stack[ply - 1].LmrReduction >= 3 && evalSum <= -50)
                {
                    depth++;
                }
                else if (depth >= 2 && evalSum >= 120)
                {
                    depth--;
                }
            }

            // Improving heuristic: position is improving if static eval is higher than 2 plies ago for the same side
            bool improving = false;
            if (!inCheck)
            {
                if (ply >= 2 && !_stack[ply - 2].InCheck && _stack[ply - 2].StaticEval != -Value.InfiniteValue)
                {
                    improving = staticEval > _stack[ply - 2].StaticEval;
                }
                else if (ply >= 4 && !_stack[ply - 4].InCheck && _stack[ply - 4].StaticEval != -Value.InfiniteValue)
                {
                    improving = staticEval > _stack[ply - 4].StaticEval;
                }
            }
            bool opponentWorsening = !inCheck && ply >= 1 && !_stack[ply - 1].InCheck &&
                                     _stack[ply - 1].StaticEval != -Value.InfiniteValue &&
                                     staticEval + _stack[ply - 1].StaticEval > 2;

            // 5. Internal Iterative Reductions (IIR) on PV/Cut nodes when TT move is missing or stale (Idea 2.2)
            if ((isPv || cutNode) && depth >= _engine.IirMinDepth && (ttMove.IsNull || (ttHit && entry.Depth + _engine.IirDepthDiff < depth)))
            {
                depth--;
            }

            // 6. Reverse Futility Pruning (Static Null Move Pruning) for depth <= 6
            if (!isPv && !inCheck && depth <= 6 && _stack[ply].ExcludedMove.IsNull &&
                Math.Abs(beta) < TTEntry.MateBound &&
                SearchHeuristics.HasNonPawnMaterial(in board, board.SideToMove))
            {
                int rfpMargin = (_engine.RfpMargin + _rfpMarginOffset) * depth;
                if (improving)
                {
                    rfpMargin = (rfpMargin * _engine.RfpImprovingMultiplier) / 100;
                }
                if (eval - rfpMargin >= beta)
                {
                    return eval - rfpMargin;
                }
            }

            // 6b. Razoring: at shallow depth, if static eval is far below alpha, verify via QuiescenceSearch
            if (!isPv && !inCheck && depth <= 2 && _stack[ply].ExcludedMove.IsNull &&
                Math.Abs(alpha) < TTEntry.MateBound &&
                eval + _engine.RazorMargin * depth < alpha)
            {
                int razorScore = _qsearch.Search(ref board, alpha, alpha + 1, ply, qsDepth: 0, knownInCheck: 0, prev1Piece, prev1To);
                if (razorScore <= alpha)
                {
                    return razorScore;
                }
            }

            float openness = -1.0f;
            bool pruneNetEvaluated = false;
            float pruneLogitFailHigh = 0.0f;

#if !PRUNE_TELEMETRY
            // 6c. Guarded Extended RFP (depth 7..8, ply >= PruneNetMinPly) via PruneNet (APRN)
            PruneNet? pruneNet = _engine._pruneNet;
            int pnMargin = _engine.PruneNetRfpMargin;
            if (pruneNet != null &&
                !isPv && !inCheck &&
                (depth == 7 || depth == 8) && ply >= _engine.PruneNetMinPly &&
                eval >= beta + pnMargin &&
                _stack[ply].ExcludedMove.IsNull &&
                Math.Abs(beta) < TTEntry.MateBound &&
                SearchHeuristics.HasNonPawnMaterial(in board, board.SideToMove))
            {
                PruneNetOutput pOut = EvaluatePruneNet(
                    pruneNet, in board, depth, ply, beta, eval, staticEval, rawEval,
                    cutNode, improving, opponentWorsening, ttHit, in entry, ttScore);
                pruneNetEvaluated = true;
                pruneLogitFailHigh = pOut.LogitFailHigh;
                if (pruneLogitFailHigh >= _engine.PruneNetRfpLogitHundredths * 0.01f)
                {
                    return eval - _engine.PruneNetRfpReturnSub;
                }
            }
#endif

#if PRUNE_TELEMETRY
            bool logPruneNode = false;
            ulong pruneNodesBefore = 0UL;
            PruneTelemetryRecord pruneRec = default;
            if (s_pruneTelemetry != null &&
                !isPv && !inCheck &&
                depth >= s_pruneTelemetry.MinDepth &&
                _stack[ply].ExcludedMove.IsNull &&
                Math.Abs(beta) < TTEntry.MateBound &&
                SearchHeuristics.HasNonPawnMaterial(in board, board.SideToMove))
            {
                logPruneNode = true;
                pruneNodesBefore = Nodes;
                CapturePruneTelemetryEntry(
                    in board, depth, ply, alpha, beta, eval, staticEval, rawEval,
                    cutNode, improving, opponentWorsening, ttHit, in entry, ttScore, out pruneRec);
            }
#endif

            // 7. Adaptive Null Move Pruning (NMP)
            if (!isPv && !inCheck && depth >= 2 && eval >= beta &&
                _stack[ply].ExcludedMove.IsNull &&
                (ply >= 1 && _stack[ply - 1].CurrentMove != Move.Null) &&
                SearchHeuristics.HasNonPawnMaterial(in board, board.SideToMove))
            {
                openness = GetOpenness(in board);
                if (openness >= 0.55f && BitOperations.PopCount(board.Occupied) <= 16)
                {
                    openness = 0.50f;
                }
                int r = SearchHeuristics.GetNmpReduction(depth, eval, beta, openness, _engine.NmpBase);
                // PruneNet tactical-trap NMP guard: ease NMP reduction when PruneNet expects fail-low despite eval >= beta + 250
                if (pruneNetEvaluated && pruneLogitFailHigh < 0.0f && r > 1)
                {
                    r--;
                }
                int nullDepth = depth - 1 - r;

                board.MakeNullMove(out BoardState nullState);
                _engine._searchTrace?.WriteEdge(key, board.ZobristKey, Move.Null);
                _tt.Prefetch(board.ZobristKey);
                _incEval?.PushNullMove(in board);
                _stack[ply].CurrentMove = Move.Null;
                _stack[ply].MovedPiece = Piece.None;
                if (ply + 1 < MaxStackSize) _stack[ply + 1].CriticalChain = 0;

                int nullScore = -AlphaBeta<NonPvNode>(ref board, nullDepth, -beta, -beta + 1, ply + 1, cutNode: !cutNode, cancellationToken, knownInCheck: 0);
                _incEval?.RollbackTo(ply);
                board.UnmakeNullMove(in nullState);

                if (_engine._stopped || cancellationToken.IsCancellationRequested)
                {
                    return 0;
                }

                if (nullScore >= beta)
                {
                    // Do not return unproven mate scores from null move
                    int nmpRet = nullScore >= Value.MateValue - 100 ? beta : nullScore;
#if PRUNE_TELEMETRY
                    if (logPruneNode) RecordPruneTelemetryExit(ref pruneRec, pruneNodesBefore, nmpRet, alphaOrig, beta, 1, cancellationToken);
#endif
                    return nmpRet;
                }
            }

            // 9. ProbCut: if a shallow tactical search beats beta + margin, prune early
            int probCutBeta = beta + _engine.ProbCutMargin;
            if (!isPv && !inCheck && depth >= 5 && _stack[ply].ExcludedMove.IsNull &&
                Math.Abs(beta) < TTEntry.MateBound &&
                (!ttHit || entry.Depth < depth - 3 || ttScore >= probCutBeta))
            {
                if (TryProbCut(ref board, key, depth, probCutBeta, eval, ply, cutNode, cancellationToken, out int pcResult))
                {
#if PRUNE_TELEMETRY
                    if (logPruneNode) RecordPruneTelemetryExit(ref pruneRec, pruneNodesBefore, pcResult, alphaOrig, beta, 2, cancellationToken);
#endif
                    return pcResult;
                }
            }

            // 10. Singular Extensions
            int singularExtension = 0;
            if (depth >= 6 && ply > 0 && ply < 2 * _rootDepth && depth < MaxSearchDepth - 2 &&
                ttHit && !entry.BestMove.IsNull &&
                Math.Abs(ttScore) < TTEntry.MateBound &&
                entry.Depth >= depth - 3 && entry.Flags != TTFlags.UpperBound &&
                _stack[ply].ExcludedMove.IsNull)
            {
                int singularBeta = ttScore - (_engine.SingularMargin * depth);
                _stack[ply].ExcludedMove = entry.BestMove;
                int sDepth = (depth - 1) / 2;

                int sScore = AlphaBeta<NonPvNode>(ref board, sDepth, singularBeta - 1, singularBeta, ply, cutNode: cutNode, cancellationToken, knownInCheck: inCheck ? 1 : 0);
                _stack[ply].ExcludedMove = Move.Null;

                if (_engine._stopped || cancellationToken.IsCancellationRequested)
                {
                    return 0;
                }

                if (sScore < singularBeta)
                {
                    singularExtension = (!isPv && ttScore >= beta) ? 2 : 1;
                }
                else if (singularBeta >= beta)
                {
#if PRUNE_TELEMETRY
                    if (logPruneNode) RecordPruneTelemetryExit(ref pruneRec, pruneNodesBefore, singularBeta, alphaOrig, beta, 3, cancellationToken);
#endif
                    return singularBeta;
                }
                else if (ttScore >= beta)
                {
                    // Negative extension: TT move is not singular despite beating beta
                    singularExtension = -1;
                }
            }

            // 11. Move Ordering with staged MovePicker
            Move counterMove = (prev1Piece != Piece.None && prev1To != Square.None)
                ? _counterMoves[(ContinuationHistory.PieceToIndex(prev1Piece) << 6) | (int)prev1To]
                : Move.Null;

            int contBase1 = ContinuationHistory.GetBaseOffset(prev1Piece, prev1To);
            int contBase2 = ContinuationHistory.GetBaseOffset(prev2Piece, prev2To);
            int contBase4 = ContinuationHistory.GetBaseOffset(prev4Piece, prev4To);

            var picker = new MovePicker(
                in board,
                ttMove,
                _stack[ply].Killer0,
                _stack[ply].Killer1,
                counterMove,
                _history,
                _captureHistory,
                _continuationHistory,
                contBase1,
                contBase2,
                inCheck,
                contBase4);

            int bestScore = -Value.InfiniteValue;
            Move bestMove = Move.Null;
            int movesSearched = 0;
            bool ttCapture = !ttMove.IsNull && ttMove.IsCapture;

            Unsafe.SkipInit(out MoveBuffer64 quietsSearched);
            Unsafe.SkipInit(out PieceBuffer64 quietsSearchedPiece);
            int quietsCount = 0;
            Unsafe.SkipInit(out MoveBuffer32 capturesSearched);
            Unsafe.SkipInit(out PieceBuffer32 capturesSearchedPiece);
            Unsafe.SkipInit(out PieceBuffer32 capturesSearchedVictim);
            int capturesCount = 0;

            ref SearchStack ss = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_stack), ply);
            Move excludedMove = ss.ExcludedMove;
            Move killer0 = ss.Killer0;
            Move killer1 = ss.Killer1;
            bool canPruneBase = !isPv && !inCheck;
            bool futilityD1D2 = depth <= 2 && eval + (_engine.FutilityMarginD1D2 * depth) <= alpha;
            bool futilityD3 = depth == 3 && staticEval + (_engine.FutilityMarginD3 * depth) <= alpha;
            int lmpThreshold = _engine.LmpBase + ((improving ? _engine.LmpMultiplier : 1) * depth * depth);
            int seeCaptureLimit = -_engine.SeeCaptureMargin * depth;
            int seeQuietLimit = -_engine.SeeQuietMargin * depth * depth;
            int lmrMinMoves = isPv ? 2 : 1;

            while (picker.Next(out Move move))
            {
                // Skip singular extension excluded move
                if (move == excludedMove)
                {
                    continue;
                }

                bool isQuiet = move.IsQuiet;
                int givesCheckState = -1;

                // Pre-move pruning (exempt checking moves and positions where a mate threat was seen)
                if (canPruneBase && bestScore > -TTEntry.MateBound)
                {
                    if (isQuiet)
                    {
                        // Shallow Futility Pruning for non-tactical quiet moves at shallow depth
                        if (movesSearched > 0 && (futilityD1D2 || futilityD3) && !GivesCheckCached(in board, move, ref givesCheckState))
                        {
                            continue;
                        }

                        // Extended LMR-Depth Futility Pruning (depth 4..8)
                        if (movesSearched > 0 && depth >= 4 && depth <= 8)
                        {
                            int lmrDepth = Math.Max(0, depth - _engine.GetLmrReduction(depth, movesSearched));
                            if (lmrDepth <= 6 && eval + _engine.ExtFutilityBase + (_engine.ExtFutilityMargin * lmrDepth) <= alpha && !GivesCheckCached(in board, move, ref givesCheckState))
                            {
                                continue;
                            }
                        }

                        // Late Move Pruning (LMP) for quiet moves
                        if (depth <= 8 && movesSearched >= lmpThreshold && !GivesCheckCached(in board, move, ref givesCheckState))
                        {
                            continue;
                        }

                        // Quiet SEE Pruning: Prune quiet moves that blunder pieces onto attacked squares
                        if (movesSearched > 0 && depth <= 4 &&
                            !StaticExchangeEvaluator.HasPositiveOrEqualSee(in board, move, seeQuietLimit) &&
                            !GivesCheckCached(in board, move, ref givesCheckState))
                        {
                            continue;
                        }
                    }
                    else
                    {
                        // Bad Captures Pruning at shallow depth
                        if (depth <= 2 && picker.Stage == MovePickerStage.BadCaptures && !GivesCheckCached(in board, move, ref givesCheckState))
                        {
                            continue;
                        }

                        // Bad Captures SEE Pruning: Prune clearly losing exchanges at shallow depths
                        if (movesSearched > 0 && depth <= 5 && move.IsCapture && !move.IsPromotion &&
                            picker.CurrentSee < seeCaptureLimit &&
                            !GivesCheckCached(in board, move, ref givesCheckState))
                        {
                            continue;
                        }
                    }
                }

                if (openness < 0.0f && depth >= 3 && movesSearched > lmrMinMoves && !inCheck && isQuiet)
                {
                    openness = GetOpenness(in board);
                    if (openness >= 0.55f && BitOperations.PopCount(board.Occupied) <= 16)
                    {
                        openness = 0.50f;
                    }
                }

                int extension = (move == ttMove) ? singularExtension : 0;
                int nextDepth = depth - 1 + extension;
                if (ply + 1 < MaxStackSize)
                {
                    _stack[ply + 1].CriticalChain = movesSearched == 0 ? (byte)Math.Min(255, _stack[ply].CriticalChain + 1) : (byte)0;
                }

                Piece movedPiece = board.GetPieceAt(move.From);
                board.MakeMove(move, out BoardState state, movedPiece);
                _engine._searchTrace?.WriteEdge(key, board.ZobristKey, move);
                _tt.Prefetch(board.ZobristKey);
                Nodes++;
                _incEval?.PushMove(move, movedPiece, state.CapturedPiece, in board);

                ss.CurrentMove = move;
                ss.MovedPiece = movedPiece;

                int score;
                if (movesSearched == 0)
                {
                    // PV move searched with full window
                    score = -AlphaBeta<TNode>(ref board, nextDepth, -beta, -alpha, ply + 1, cutNode: TNode.IsPv ? false : !cutNode, cancellationToken, givesCheckState);
                }
                else
                {
                    // Late Move Reductions (LMR) for quiet moves and late non-winning captures
                    int r = 0;
                    if (depth >= 3 && movesSearched > lmrMinMoves && !inCheck)
                    {
                        if (isQuiet && move != killer0 && move != killer1)
                        {
                            int rScaled = Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_lmrTable), (depth << 7) | Math.Min(movesSearched, 127));
                            if (isPv) rScaled -= _engine.LmrPv;
                            if (openness >= 0.55f) rScaled -= 1024;
                            else if (openness < 0.40f) rScaled += 1024;

                            if (!improving)
                            {
                                rScaled += _engine.LmrImproving;
                            }

                            if (opponentWorsening)
                            {
                                rScaled -= _engine.LmrOpponentWorsening;
                            }

                            if (cutNode)
                            {
                                rScaled += _engine.LmrCutNode;
                            }

                            if (ttCapture)
                            {
                                rScaled += _engine.LmrTtCapture;
                            }

                            if (picker.CurrentStage == MovePickerStage.CounterMove)
                            {
                                rScaled -= _engine.LmrCounterMove;
                            }

                            if (_stack[ply].CriticalChain >= 4)
                            {
                                rScaled -= 1024;
                            }

                            if (rScaled >= 2048)
                            {
                                rScaled += _lmrOffset * 1024;
                            }

                            if (eval >= 400 && GivesCheckCached(in board, move, ref givesCheckState))
                            {
                                rScaled -= 2048;
                            }

                            if (BitOperations.PopCount(board.Occupied) >= 16)
                            {
                                ulong enemyKingBb = board.Kings & (board.SideToMove == Color.White ? board.White : board.Black);
                                if (enemyKingBb != 0 && (Bitboard.GetKingAttacks((int)Bitboard.Lsb(enemyKingBb)) & (1UL << (int)move.To)) != 0)
                                {
                                    rScaled -= _engine.LmrKingRing;
                                }
                            }

                            int hist = _history.GetScore(movedPiece.Color(), move, picker.GetEnemyThreats());
                            int conthist1 = _continuationHistory.Get1PlyAt(contBase1, movedPiece, move.To);
                            int conthist2 = _continuationHistory.Get2PlyAt(contBase2, movedPiece, move.To);
                            int conthist4 = _continuationHistory.Get4PlyAt(contBase4, movedPiece, move.To);
                            int statScore = hist + conthist1 + conthist2 + (conthist4 >> 1);
                            int statDiv = _engine.LmrStatDiv;
                            rScaled -= statDiv == 8 ? (statScore >> 3) : (statScore / statDiv);

                            // CorrectionHistory volatility LMR guard: reduce less when corrHist strongly disagrees with raw NNUE
                            if (depth >= 5 && rawEval != -Value.InfiniteValue && Math.Abs(staticEval - rawEval) >= 60)
                            {
                                rScaled -= 512;
                            }

                            // NNUE nonlinear-tension LMR guard: reduce less when MLP strongly disagrees with linear Skip head
                            if (depth >= 5 && Math.Abs(mlpResidual) >= 60)
                            {
                                rScaled -= 512;
                            }

                            // PruneNet tactical-trap LMR guard: reduce less when PruneNet expects fail-low despite eval >= beta + 250
                            if (pruneNetEvaluated && pruneLogitFailHigh < 0.0f)
                            {
                                rScaled -= 512;
                            }

                            r = Math.Clamp((rScaled + 512) >> 10, 0, depth - 2);
                        }
                        else if (move.IsCapture && !move.IsPromotion && movesSearched > 4)
                        {
                            // Capture LMR: 1-ply reduction for non-winning captures searched late (reusing cached SEE)
                            if (picker.CurrentSee <= 0)
                            {
                                r = 1;
                            }
                        }
                    }

                    int searchDepth = Math.Max(0, nextDepth - r);
                    _stack[ply].LmrReduction = (byte)r;
                    score = -AlphaBeta<NonPvNode>(ref board, searchDepth, -alpha - 1, -alpha, ply + 1, cutNode: true, cancellationToken, givesCheckState);
                    _stack[ply].LmrReduction = 0;

                    if (!_engine._stopped && score > alpha && searchDepth < nextDepth)
                    {
                        bool doDeeperSearch = score > bestScore + 50 + 2 * nextDepth;
                        bool doShallowerSearch = score < bestScore + nextDepth;
                        int reSearchDepth = Math.Max(0, nextDepth + (doDeeperSearch ? 1 : 0) - (doShallowerSearch ? 1 : 0) - (r >= 5 ? 1 : 0));
                        if (reSearchDepth > searchDepth)
                        {
                            score = -AlphaBeta<NonPvNode>(ref board, reSearchDepth, -alpha - 1, -alpha, ply + 1, cutNode: !cutNode, cancellationToken, givesCheckState);

                            // Post-LMR false fail-high: penalize continuation history when reduced fail-high fails low on re-search
                            if (!_engine._stopped && score <= alpha && !move.IsCapture && !move.IsPromotion)
                            {
                                int lmrMalus = HistoryTable.CalculateMalus(nextDepth) >> 1;
                                _continuationHistory.Update1Ply(prev1Piece, prev1To, movedPiece, move.To, -lmrMalus);
                                _continuationHistory.Update2Ply(prev2Piece, prev2To, movedPiece, move.To, -lmrMalus);
                            }
                        }
                    }

                    if (!_engine._stopped && isPv && score > alpha)
                    {
                        // PVS re-search with full window on fail-high
                        score = -AlphaBeta<PvNode>(ref board, nextDepth, -beta, -alpha, ply + 1, cutNode: false, cancellationToken, givesCheckState);
                    }
                }

                board.UnmakeMove(move, in state, movedPiece);
                _incEval?.RollbackTo(ply);

                if (_engine._stopped || cancellationToken.IsCancellationRequested)
                {
                    return 0;
                }

                movesSearched++;

                if (!move.IsCapture && !move.IsPromotion && quietsCount < 64)
                {
                    Unsafe.Add(ref Unsafe.As<MoveBuffer64, Move>(ref quietsSearched), quietsCount) = move;
                    Unsafe.Add(ref Unsafe.As<PieceBuffer64, Piece>(ref quietsSearchedPiece), quietsCount) = movedPiece;
                    quietsCount++;
                }
                else if (move.IsCapture && capturesCount < 32)
                {
                    Unsafe.Add(ref Unsafe.As<MoveBuffer32, Move>(ref capturesSearched), capturesCount) = move;
                    Unsafe.Add(ref Unsafe.As<PieceBuffer32, Piece>(ref capturesSearchedPiece), capturesCount) = movedPiece;
                    Unsafe.Add(ref Unsafe.As<PieceBuffer32, Piece>(ref capturesSearchedVictim), capturesCount) = state.CapturedPiece;
                    capturesCount++;
                }

                if (score > bestScore)
                {
                    bestScore = score;
                    bestMove = move;

                    if (score > alpha)
                    {
                        alpha = score;

                        if (score >= beta)
                        {
                            // Beta Cutoff: Update heuristics
                            BetaCutoffs++;
                            if (movesSearched == 1)
                            {
                                FirstMoveCutoffs++;
                            }
                            UpdateHistoriesOnCutoff(in board, move, movedPiece, depth,
                                MemoryMarshal.CreateReadOnlySpan(ref Unsafe.As<MoveBuffer64, Move>(ref quietsSearched), quietsCount),
                                MemoryMarshal.CreateReadOnlySpan(ref Unsafe.As<PieceBuffer64, Piece>(ref quietsSearchedPiece), quietsCount),
                                MemoryMarshal.CreateReadOnlySpan(ref Unsafe.As<MoveBuffer32, Move>(ref capturesSearched), capturesCount),
                                MemoryMarshal.CreateReadOnlySpan(ref Unsafe.As<PieceBuffer32, Piece>(ref capturesSearchedPiece), capturesCount),
                                MemoryMarshal.CreateReadOnlySpan(ref Unsafe.As<PieceBuffer32, Piece>(ref capturesSearchedVictim), capturesCount),
                                prev1Piece, prev1To, prev2Piece, prev2To,
                                enemyThreats: (!move.IsCapture && !move.IsPromotion) ? picker.GetEnemyThreats() : 0UL,
                                prev4Piece, prev4To,
                                highMargin: score > beta + _engine.HighMarginHistoryThreshold);

                            // Killer move storage in SearchStack
                            if (!move.IsCapture && !move.IsPromotion)
                            {
                                _stack[ply].AddKiller(move);
                            }

                            // Correction history update on cutoff (LowerBound: score exceeds staticEval; skip tactical cutoffs)
                            if (!inCheck && !move.IsCapture && !move.IsPromotion &&
                                rawEval != -Value.InfiniteValue && score > staticEval && Math.Abs(score) < TTEntry.MateBound)
                            {
                                _correctionHistory.Update(in board, prev1Piece, prev1To, depth, score, staticEval, prev2Piece, prev2To);
                            }

                            // Transposition Table LowerBound store
                            if (_stack[ply].ExcludedMove.IsNull)
                            {
                                short evalShort = TTEntry.ClampEval(rawEval);
                                _tt.Store(key, move, (byte)Math.Clamp(depth, 0, 255), TTEntry.ScoreToTt(score, ply), _tt.CurrentAge, TTFlags.LowerBound, evalShort);
                            }

#if PRUNE_TELEMETRY
                            if (logPruneNode) RecordPruneTelemetryExit(ref pruneRec, pruneNodesBefore, score, alphaOrig, beta, 4, cancellationToken);
#endif
                            return score;
                        }
                    }
                }
            }

            // Checkmate or Stalemate handling
            if (movesSearched == 0)
            {
                if (!_stack[ply].ExcludedMove.IsNull)
                {
                    return alpha;
                }

                int termScore = inCheck ? -(Value.MateValue - ply) : 0;
#if PRUNE_TELEMETRY
                if (logPruneNode) RecordPruneTelemetryExit(ref pruneRec, pruneNodesBefore, termScore, alphaOrig, beta, 0, cancellationToken);
#endif
                return termScore;
            }

            // Correction history update on non-cutoff nodes (skip tactical best moves)
            // Exact nodes: update in either direction; UpperBound: only update if bestScore < staticEval
            if (!inCheck && (bestMove.IsNull || (!bestMove.IsCapture && !bestMove.IsPromotion)) &&
                rawEval != -Value.InfiniteValue && Math.Abs(bestScore) < TTEntry.MateBound)
            {
                if (bestScore > alphaOrig || bestScore < staticEval)
                {
                    _correctionHistory.Update(in board, prev1Piece, prev1To, depth, bestScore, staticEval, prev2Piece, prev2To);
                }
            }

            // Fail-low parent history bonus (Idea 3.10): opponent's previous quiet move caused us to fail low
            if (bestScore <= alphaOrig && ply >= 1 && _stack[ply].ExcludedMove.IsNull &&
                prev1Piece != Piece.None && !_stack[ply - 1].CurrentMove.IsNull &&
                !_stack[ply - 1].CurrentMove.IsCapture && !_stack[ply - 1].CurrentMove.IsPromotion)
            {
                int baseBonus = HistoryTable.CalculateBonus(depth);
                int failLowPct = _engine.FailLowParentBonusPct;
                int priorBonus = failLowPct == 25 ? (baseBonus >> 2) : ((baseBonus * failLowPct) / 100);
                if (priorBonus > 0)
                {
                    _history.Update(board.SideToMove.Opponent(), _stack[ply - 1].CurrentMove, priorBonus);
                    if (prev2Piece != Piece.None && prev2To != Square.None)
                    {
                        _continuationHistory.Update1Ply(prev2Piece, prev2To, prev1Piece, prev1To, priorBonus);
                    }
                }
            }

            // Transposition Table store (Exact or UpperBound)
            if (_stack[ply].ExcludedMove.IsNull)
            {
                TTFlags flag = (bestScore > alphaOrig) ? TTFlags.Exact : TTFlags.UpperBound;
                Move storeMove = (flag == TTFlags.Exact) ? bestMove : Move.Null;
                short evalShort = TTEntry.ClampEval(rawEval);
                _tt.Store(key, storeMove, (byte)Math.Clamp(depth, 0, 255), TTEntry.ScoreToTt(bestScore, ply), _tt.CurrentAge, flag, evalShort);
            }

#if PRUNE_TELEMETRY
            if (logPruneNode) RecordPruneTelemetryExit(ref pruneRec, pruneNodesBefore, bestScore, alphaOrig, beta, 0, cancellationToken);
#endif
            return bestScore;
        }

        [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
        private bool TryProbCut(
            ref Board board,
            ulong key,
            int depth,
            int probCutBeta,
            int eval,
            int ply,
            bool cutNode,
            CancellationToken cancellationToken,
            out int result)
        {
            int probCutDepth = depth - 4;
            int seeThreshold = probCutBeta - eval;

            Unsafe.SkipInit(out MoveList pcMoves);
            pcMoves.Clear();
            MoveGenerator.GenerateLegalCaptures(in board, ref pcMoves);

            int pcCount = pcMoves.Count;
            if (pcCount > 1)
            {
                Span<int> pcScores = stackalloc int[pcCount];
                for (int i = 0; i < pcCount; i++)
                {
                    pcScores[i] = MovePicker.GetMvvLva(in board, pcMoves[i]);
                }

                for (int i = 0; i < pcCount; i++)
                {
                    int bestIdx = i;
                    int bestScore = pcScores[i];
                    for (int j = i + 1; j < pcCount; j++)
                    {
                        if (pcScores[j] > bestScore)
                        {
                            bestScore = pcScores[j];
                            bestIdx = j;
                        }
                    }
                    if (bestIdx != i)
                    {
                        (pcMoves[i], pcMoves[bestIdx]) = (pcMoves[bestIdx], pcMoves[i]);
                        (pcScores[i], pcScores[bestIdx]) = (pcScores[bestIdx], pcScores[i]);
                    }
                }
            }

            for (int i = 0; i < pcCount; i++)
            {
                Move pcMove = pcMoves[i];
                if (!StaticExchangeEvaluator.HasPositiveOrEqualSee(in board, pcMove, seeThreshold))
                {
                    continue;
                }

                Piece pcMovedPiece = board.GetPieceAt(pcMove.From);
                board.MakeMove(pcMove, out BoardState pcState, pcMovedPiece);
                _engine._searchTrace?.WriteEdge(key, board.ZobristKey, pcMove);
                _tt.Prefetch(board.ZobristKey);
                Nodes++;
                _incEval?.PushMove(pcMove, pcMovedPiece, pcState.CapturedPiece, in board);

                _stack[ply].CurrentMove = pcMove;
                _stack[ply].MovedPiece = pcMovedPiece;

                int pcScore = -_qsearch.Search(ref board, -probCutBeta, -probCutBeta + 1, ply + 1);
                if (pcScore >= probCutBeta && probCutDepth > 0 && !_engine._stopped && !cancellationToken.IsCancellationRequested)
                {
                    pcScore = -AlphaBeta<NonPvNode>(ref board, probCutDepth, -probCutBeta, -probCutBeta + 1, ply + 1, cutNode: !cutNode, cancellationToken);
                }

                board.UnmakeMove(pcMove, in pcState, pcMovedPiece);
                _incEval?.RollbackTo(ply);

                if (_engine._stopped || cancellationToken.IsCancellationRequested)
                {
                    result = 0;
                    return true;
                }

                if (pcScore >= probCutBeta)
                {
                    _tt.Store(key, pcMove, (byte)Math.Clamp(probCutDepth, 0, 255), TTEntry.ScoreToTt(pcScore, ply), _tt.CurrentAge, TTFlags.LowerBound);
                    result = pcScore;
                    return true;
                }
            }

            result = 0;
            return false;
        }

        /// <summary>
        /// Updates butterfly history, continuation history, countermoves, and capture history on a beta cutoff.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void UpdateHistoriesOnCutoff(
            in Board board,
            Move move,
            Piece movedPiece,
            int depth,
            ReadOnlySpan<Move> quietsSearched,
            ReadOnlySpan<Piece> quietsSearchedPiece,
            ReadOnlySpan<Move> capturesSearched,
            ReadOnlySpan<Piece> capturesSearchedPiece,
            ReadOnlySpan<Piece> capturesSearchedVictim,
            Piece prev1Piece,
            Square prev1To,
            Piece prev2Piece,
            Square prev2To,
            ulong enemyThreats = 0UL,
            Piece prev4Piece = Piece.None,
            Square prev4To = Square.None,
            bool highMargin = false)
        {
            int bonus = HistoryTable.CalculateBonus(highMargin ? depth + 1 : depth);
            int malus = HistoryTable.CalculateMalus(depth);

            if (!move.IsCapture && !move.IsPromotion)
            {
                // 1. Threat-indexed butterfly history bonus for best quiet move
                _history.Update(board.SideToMove, move, enemyThreats, bonus);

                // 2. 1-ply, 2-ply, and 4-ply continuation history updates
                _continuationHistory.Update1Ply(prev1Piece, prev1To, movedPiece, move.To, bonus);
                _continuationHistory.Update2Ply(prev2Piece, prev2To, movedPiece, move.To, bonus);
                _continuationHistory.Update4Ply(prev4Piece, prev4To, movedPiece, move.To, bonus);

                // 3. Countermove table
                if (prev1Piece != Piece.None && prev1To != Square.None)
                {
                    _counterMoves[(ContinuationHistory.PieceToIndex(prev1Piece) << 6) | (int)prev1To] = move;
                }

                // 4. Malus for quiet moves that failed to cause a cutoff (with history malus capping)
                for (int i = 0; i < quietsSearched.Length; i++)
                {
                    Move failed = quietsSearched[i];
                    if (failed != move)
                    {
                        Piece failedPiece = quietsSearchedPiece[i];
                        _history.Update(board.SideToMove, failed, enemyThreats, -malus);
                        _continuationHistory.Update1Ply(prev1Piece, prev1To, failedPiece, failed.To, -malus);
                        _continuationHistory.Update2Ply(prev2Piece, prev2To, failedPiece, failed.To, -malus);
                        _continuationHistory.Update4Ply(prev4Piece, prev4To, failedPiece, failed.To, -malus);
                    }
                }
            }
            else if (move.IsCapture)
            {
                // Capture history updates on capture beta cutoff
                Piece captured = move.Type == MoveType.EnPassant
                    ? PieceExtensions.Create(board.SideToMove.Opponent(), PieceType.Pawn)
                    : board.GetPieceAt(move.To);
                _captureHistory.Update(movedPiece, move.To, captured, bonus);
            }

            // Capture history malus: penalize earlier searched captures that failed to achieve a cutoff
            for (int i = 0; i < capturesSearched.Length; i++)
            {
                Move failed = capturesSearched[i];
                if (failed != move)
                {
                    _captureHistory.Update(capturesSearchedPiece[i], failed.To, capturesSearchedVictim[i], -malus);
                }
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool GivesCheckCached(in Board board, Move move, ref int givesCheckState)
        {
            if (givesCheckState < 0)
            {
                givesCheckState = board.GivesCheck(move) ? 1 : 0;
            }
            return givesCheckState != 0;
        }

        /// <summary>
        /// Traces the Principal Variation sequence through the Transposition Table.
        /// </summary>
        private List<Move> ExtractPv(in Board rootBoard, Move bestMove)
        {
            var pv = new List<Move>(MaxSearchDepth);
            if (bestMove.IsNull)
            {
                return pv;
            }

            pv.Add(bestMove);

            Board pvBoard = rootBoard;
            Span<ulong> visitedKeys = stackalloc ulong[MaxSearchDepth];
            int visitedCount = 0;
            visitedKeys[visitedCount++] = rootBoard.ZobristKey;

            pvBoard.MakeMove(bestMove, out _);
            if (pvBoard.IsFiftyMoveRule() || pvBoard.IsThreefoldRepetition())
            {
                return pv;
            }
            visitedKeys[visitedCount++] = pvBoard.ZobristKey;

            for (int i = 1; i < MaxSearchDepth; i++)
            {
                if (!_tt.TryGet(pvBoard.ZobristKey, out TTEntry entry) || entry.BestMove.IsNull)
                {
                    break;
                }

                Move m = entry.BestMove;

                // Validate move legality
                if (!pvBoard.IsLegal(m)) break;

                pv.Add(m);
                pvBoard.MakeMove(m, out _);

                // Stop on repetition or 50-move rule
                if (pvBoard.IsFiftyMoveRule() || pvBoard.IsThreefoldRepetition() || visitedKeys[..visitedCount].Contains(pvBoard.ZobristKey))
                {
                    break;
                }

                if (visitedCount < visitedKeys.Length)
                {
                    visitedKeys[visitedCount++] = pvBoard.ZobristKey;
                }
            }

            return pv;
        }
    }

    [InlineArray(32)]
    internal struct PieceBuffer32
    {
        private Piece _element0;
    }

    [InlineArray(64)]
    internal struct PieceBuffer64
    {
        private Piece _element0;
    }
}
