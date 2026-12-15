using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Diagnostics;
using Anak.Core;
using Anak.Data.Evaluation;
using Anak.Data.Nnue;
using SearchTraceWriter = Anak.Search.SearchTraceWriter;
using Zanak.Time;

namespace Zanak.Search;

public readonly record struct ZapAgentTrace(
    uint Generation, ulong ZobristKey, ulong LinkedSpinesMask, int Ply, ZapAgentRole Role,
    int BaselineScore, int BestScore, Move Alternative, bool Completed, int AppliedRoots,
    ZapTrajectoryStep[] Trajectory);

public readonly record struct ZapBatchTrace(
    uint Generation, ulong ZobristKey, int Ply, ZapAgentRole Role, int Horizon,
    int BaselineScore, int BestScore, int ExploredSiblings, int RemainingSiblings,
    bool Completed, int AppliedRoots, double ElapsedMs);

internal sealed class ZapSiblingWork
{
    public Move[] Moves = [];
    public int Next;
    public int Batches;
    public int Baseline;
    public int BestScore;
    public Move BestMove;
    public ZapTrajectoryStep[] BestSteps = [];
}

/// <summary>
/// Pre-spawned, long-running pool of background worker threads dedicated to exploring shock crosspoints
/// using recursive zero-branching probes (pure ZAP).
/// </summary>
public sealed class ZapWorkerPool : IDisposable
{
    private readonly int _workerCount;
    private readonly Thread[] _threads;
    private readonly AutoResetEvent[] _wakeEvents;
    private readonly ManualResetEventSlim _allIdleEvent = new(true);
    private readonly object _runLock = new();
    private readonly ZapWorkQueue _workQueue;
    private readonly ZapSharedState _sharedState;
    private readonly ZapParams _params;
    private readonly ZapTranspositionTable? _tt;
    private readonly IEvaluator _masterEvaluator;
    private readonly ITablebaseProber? _tablebase;
    private readonly TimeManager? _timeManager;

    private volatile bool _disposed;
    private volatile bool _isRunning;
    private bool _runOnCaller;
    private int _activeWorkers;
    private Color _engineColor;
    private SearchBudget _currentBudget;
    [StructLayout(LayoutKind.Sequential, Size = 64)]
    private struct PaddedInt
    {
        public int Value;
    }

    [StructLayout(LayoutKind.Sequential, Size = 64)]
    private struct PaddedLong
    {
        public long Value;
    }

    private PaddedInt _inFlight;
    private Board _rootBoard;
    private int _rootEpoch;

    public int WorkerCount => _workerCount;
    internal SearchTraceWriter? SearchTrace { get; set; }

    public ZapWorkerPool(
        int workerCount,
        ZapWorkQueue workQueue,
        ZapSharedState sharedState,
        ZapParams parameters,
        IEvaluator masterEvaluator,
        ZapTranspositionTable? tt = null,
        ITablebaseProber? tablebase = null,
        TimeManager? timeManager = null)
    {
        _workerCount = Math.Max(1, workerCount);
        _workQueue = workQueue;
        _sharedState = sharedState;
        _params = parameters;
        _masterEvaluator = masterEvaluator;
        _tt = tt;
        _tablebase = tablebase;
        _timeManager = timeManager;
        _tree.RootChanged = (rootIndex, value, line) => _sharedState.SetTreeResult(rootIndex, value, line);

        _threads = new Thread[_workerCount];
        _wakeEvents = new AutoResetEvent[_workerCount];

        for (int i = 0; i < _workerCount; i++)
        {
            _wakeEvents[i] = new AutoResetEvent(false);
            int workerId = i;
            _threads[i] = new Thread(() => WorkerLoop(workerId))
            {
                Name = $"ZapWorker-{workerId}",
                IsBackground = true,
                Priority = ThreadPriority.BelowNormal
            };
            _threads[i].Start();
        }
    }

    /// <summary>
    /// Notifies the worker pool of the current search's root board so worker-local evaluators can align topologies.
    /// </summary>
    public void SetRootBoard(in Board rootBoard)
    {
        _rootBoard = rootBoard;
        Interlocked.Increment(ref _rootEpoch);
    }

    public void StartExploration(Color engineColor, in SearchBudget budget, bool runOnCaller = false)
    {
        lock (_runLock)
        {
            _engineColor = engineColor;
            _currentBudget = budget;
            _runOnCaller = runOnCaller;
            _isRunning = true;
        }
        if (!runOnCaller) WakeWorkers();
    }

    public void StopExploration()
    {
        lock (_runLock) _isRunning = false;
        WakeWorkers();
        _allIdleEvent.Wait();
    }

    public void WakeWorkers()
    {
        for (int i = 0; i < _workerCount; i++)
        {
            _wakeEvents[i].Set();
        }
    }

    public void WaitForIdle(int timeoutMs = 50)
    {
        _allIdleEvent.Wait(timeoutMs);
    }

    /// <summary>True while any worker is processing a crosspoint (and may still enqueue new work).</summary>
    public bool HasInFlightWork => Volatile.Read(ref _inFlight.Value) > 0;

    private PaddedInt _agentsImproved;
    private PaddedInt _agentsSpliced;
    private PaddedLong _subspinePositions;
    private PaddedInt _completedCrosspoints;
    private PaddedInt _siblingsTraced;
    private PaddedLong _firstBatchMs = new() { Value = -1 };
    private readonly ZapSpineTree _tree = new();
    private readonly int[] _killer0 = new int[64];
    private readonly int[] _killer1 = new int[64];
    private readonly short[] _quietHistory = new short[2 * 64 * 64];
    public int AgentsImproved => Volatile.Read(ref _agentsImproved.Value);
    public int AgentsSpliced => Volatile.Read(ref _agentsSpliced.Value);
    public long SubspinePositions => Interlocked.Read(ref _subspinePositions.Value);
    public int CompletedCrosspoints => Volatile.Read(ref _completedCrosspoints.Value);
    public int SiblingsTraced => Volatile.Read(ref _siblingsTraced.Value);
    public long FirstBatchMs => Interlocked.Read(ref _firstBatchMs.Value);
    public event Action<ZapBatchTrace>? BatchCompleted;

    /// <summary>The spine tree shared by the search thread and all agents.</summary>
    internal ZapSpineTree SpineTree => _tree;

    public void ResetDiagnostics()
    {
        Interlocked.Exchange(ref _agentsImproved.Value, 0);
        Interlocked.Exchange(ref _agentsSpliced.Value, 0);
        Interlocked.Exchange(ref _subspinePositions.Value, 0);
        Interlocked.Exchange(ref _completedCrosspoints.Value, 0);
        Interlocked.Exchange(ref _siblingsTraced.Value, 0);
        Interlocked.Exchange(ref _firstBatchMs.Value, -1);
        Array.Clear(_killer0, 0, _killer0.Length);
        Array.Clear(_killer1, 0, _killer1.Length);
        Array.Clear(_quietHistory, 0, _quietHistory.Length);
    }

    private void WorkerLoop(int workerId)
    {
        var policy = new ZapPolicy(_params);
        IEvaluator evaluator = _masterEvaluator is IIncrementalEvaluator incremental
            ? incremental.CreateWorkerInstance()
            : _masterEvaluator;

        // One reusable mutable Board per worker thread; mutated in-place via MakeMove/UnmakeMove.
        Unsafe.SkipInit(out Board workerBoard);

        int lastEpoch = 0;

        while (!_disposed)
        {
            _wakeEvents[workerId].WaitOne();

            lock (_runLock)
            {
                if (!_isRunning || _disposed || _runOnCaller) continue;
                _allIdleEvent.Reset();
                _activeWorkers++;
            }

            while (CanContinue())
            {
                // Align root NNUE expert when root changes
                int currentEpoch = Volatile.Read(ref _rootEpoch);
                if (currentEpoch != lastEpoch)
                {
                    if (evaluator is ZanakNnueEvaluator workerNnue)
                    {
                        workerNnue.SetRootTopology(in _rootBoard);
                    }
                    lastEpoch = currentEpoch;
                }

                if (_workQueue.TryDequeue(out ZapCrosspoint cp, _sharedState, _sharedState.Generation))
                {
                    Interlocked.Increment(ref _inFlight.Value);
                    try
                    {
                        ProcessCrosspoint(in cp, policy, evaluator, ref workerBoard);
                    }
                    finally
                    {
                        Interlocked.Decrement(ref _inFlight.Value);
                    }
                }
                else
                {
                    _wakeEvents[workerId].WaitOne(2);
                    if (!_isRunning || _sharedState.IsStopped)
                    {
                        break;
                    }
                }
            }

            lock (_runLock)
            {
                if (--_activeWorkers == 0) _allIdleEvent.Set();
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal void ProcessCrosspoint(in ZapCrosspoint cp, ZapPolicy policy, IEvaluator evaluator)
    {
        Unsafe.SkipInit(out Board scratchBoard);
        ProcessCrosspoint(in cp, policy, evaluator, ref scratchBoard);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal void ProcessCrosspoint(in ZapCrosspoint cp, ZapPolicy policy, IEvaluator evaluator, ref Board board)
    {
        ZapSiblingWork? work = cp.Work;
        try
        {
            ProcessBatch(in cp, policy, evaluator, ref board, ref work);
        }
        finally
        {
            _workQueue.FinishBatch(in cp, work, work != null && work.Next < work.Moves.Length);
        }
    }

    private void ProcessBatch(in ZapCrosspoint cp, ZapPolicy policy, IEvaluator evaluator, ref Board board, ref ZapSiblingWork? work)
    {
        long started = Stopwatch.GetTimestamp();
        ulong linkedMask = cp.LinkedSpinesMask;
        if (linkedMask == 0) return;

        if (cp.HasBoard) cp.CopyBoardTo(out board);
        else if (cp.TreeEdge == null || !cp.TreeEdge.Live || !ZapSpineTree.TryRebuildBoard(cp.TreeEdge, cp.TreeStep, out board) ||
            board.ZobristKey != cp.ZobristKey) return;
        ulong zobrist = board.ZobristKey;
        bool isOpponentTurn = board.SideToMove != _engineColor;
        int remainingHorizon = Math.Max(1, cp.RemainingHorizon);
        if (cp.Generation != _sharedState.Generation || !CanContinue() ||
            cp.OriginalMove.IsNull || !board.IsLegal(cp.OriginalMove)) return;

        // Seed the incremental NNUE accumulator once at the crosspoint board (depth 0);
        // each sibling in this batch rolls back to depth 0 instead of recomputing from scratch.
        if (evaluator is ZanakNnueEvaluator nnue) nnue.ResetAccumulatorStack(in board);
        else if (evaluator is IIncrementalEvaluator rootIncremental) rootIncremental.InitSearch(in board);

        int parentRaw = (int)evaluator.Evaluate(in board);
        int parentEval = board.SideToMove == _engineColor ? parentRaw : -parentRaw;

        var children = new List<ZapSpineTree.Child>();
        if (work == null)
        {
            MoveList legalMoves = default;
            MoveGenerator.GenerateLegalMoves(in board, ref legalMoves);
            if (legalMoves.Count == 0) return;
            Span<bool> keep = stackalloc bool[legalMoves.Count];
            Span<int> siblingLoss = stackalloc int[legalMoves.Count];
            Span<int> siblingCapSee = stackalloc int[legalMoves.Count];
            int filterMargin = cp.Ply >= 4
                ? Math.Max(80, _params.RootFilterMarginCp * 3 / 4)
                : _params.RootFilterMarginCp;
            ZapRootFilter.FilterInPlace(ref board, legalMoves.AsSpan(), keep, filterMargin, siblingLoss, out int nullLoss, siblingCapSee);
            Span<Move> candMoves = stackalloc Move[legalMoves.Count];
            Span<int> candScores = stackalloc int[legalMoves.Count];
            int candCount = 0;
            Move hint = _tt != null && _tt.TryGet(zobrist, out var entry) ? entry.BestMove : Move.Null;
            if (hint.IsNull && !cp.HintMove.IsNull) hint = cp.HintMove;
            int killer0 = (uint)cp.Ply < (uint)_killer0.Length ? Volatile.Read(ref _killer0[cp.Ply]) : 0;
            int killer1 = (uint)cp.Ply < (uint)_killer1.Length ? Volatile.Read(ref _killer1[cp.Ply]) : 0;
            int sideIdx = (int)board.SideToMove;
            for (int i = 0; i < legalMoves.Count; i++)
            {
                Move move = legalMoves[i];
                if (!keep[i] || move == cp.OriginalMove) continue;
                int score = move == hint ? 100_000 : 0;
                if (move.IsPromotion) score += 20_000;
                if (move.IsCapture)
                {
                    int see = siblingCapSee[i] != int.MinValue ? siblingCapSee[i] : StaticExchangeEvaluator.Evaluate(in board, move);
                    score += see >= 0 ? 10_000 + see : see;
                }
                else
                {
                    if (move.RawValue == killer0) score += 8_000;
                    else if (move.RawValue == killer1) score += 6_000;
                    score += Math.Clamp((int)Volatile.Read(ref _quietHistory[(sideIdx << 12) | ((int)move.From << 6) | (int)move.To]), -4_000, 4_000);
                    if (nullLoss >= 100) score += Math.Max(0, nullLoss - siblingLoss[i]) * 10;
                    score += ZapPolicy.ScoreQuietCentrality(move);
                }
                if (board.GivesCheck(move)) score += 5_000;

                int pos = candCount++;
                while (pos > 0 && candScores[pos - 1] < score)
                {
                    candScores[pos] = candScores[pos - 1];
                    candMoves[pos] = candMoves[pos - 1];
                    pos--;
                }
                candScores[pos] = score;
                candMoves[pos] = move;
            }
            // This orders agent siblings only; the greedy spine policy still selects exactly one move.
            work = new ZapSiblingWork { Moves = candMoves[..candCount].ToArray() };
            ZapTrajectory originalTrajectory = default;
            work.Baseline = TraceContinuation(ref board, parentEval, cp.OriginalMove, remainingHorizon, cp.Ply, policy, evaluator, ref originalTrajectory);
            work.BestScore = work.Baseline;
            work.BestSteps = originalTrajectory.AsSpan().ToArray();
            children.Add(new ZapSpineTree.Child(work.BestSteps, work.Baseline));
        }

        _sharedState.GetBestCandidate(out int currentLeaderIdx);
        bool refutingLeader = isOpponentTurn && (uint)currentLeaderIdx < 64 && (linkedMask & (1UL << currentLeaderIdx)) != 0;
        int secondBestScore = refutingLeader ? _sharedState.GetSecondBestCandidate().Score : int.MinValue;

        int batchLimit = Math.Max(1, _params.MaxSiblingExploration);
        bool improved = false;
        int batchSiblingsTraced = 0;
        Span<Move> triedQuiets = stackalloc Move[batchLimit];
        int triedQuietCount = 0;
        for (int count = 0; count < batchLimit && work.Next < work.Moves.Length; count++)
        {
            if (!CanContinue() || cp.Generation != _sharedState.Generation || !_workQueue.IsCurrent(in cp)) break;
            Move sibling = work.Moves[work.Next++];

            ZapTrajectory traj = default;
            int terminalScore = TraceContinuation(ref board, parentEval, sibling, remainingHorizon, cp.Ply, policy, evaluator, ref traj);
            ZapTrajectoryStep[] steps = traj.AsSpan().ToArray();
            children.Add(new ZapSpineTree.Child(steps, terminalScore));
            batchSiblingsTraced++;

            if (isOpponentTurn ? terminalScore < work.BestScore : terminalScore > work.BestScore)
            {
                work.BestScore = terminalScore;
                work.BestMove = sibling;
                work.BestSteps = steps;
                improved = true;
                if (!sibling.IsCapture && !sibling.IsPromotion)
                {
                    int side = (int)board.SideToMove;
                    int bonus = GetQuietHistoryImprovementBonus(remainingHorizon);
                    UpdateQuietHistory(side, sibling, bonus);
                    for (int q = 0; q < triedQuietCount; q++)
                    {
                        UpdateQuietHistory(side, triedQuiets[q], -(bonus / 4));
                    }
                }
                if (refutingLeader && secondBestScore > int.MinValue + 1000 && work.BestScore < secondBestScore - 30)
                {
                    break;
                }
            }
            else if (!sibling.IsCapture && !sibling.IsPromotion && triedQuietCount < triedQuiets.Length)
            {
                triedQuiets[triedQuietCount++] = sibling;
            }
        }
        work.Batches++;
        if (batchSiblingsTraced > 0) Interlocked.Add(ref _siblingsTraced.Value, batchSiblingsTraced);
        bool completed = work.Next == work.Moves.Length;

        if (cp.Generation != _sharedState.Generation || !_isRunning || !_workQueue.IsCurrent(in cp))
        {
            _sharedState.TraceAgent(in cp, work.Baseline, work.BestScore, work.BestMove, false, 0, work.BestSteps);
            return;
        }

        byte ttFlags = completed ? (byte)3 : (byte)2;
        if (!work.BestMove.IsNull)
        {
            if (improved)
            {
                Interlocked.Increment(ref _agentsImproved.Value);
                if (!work.BestMove.IsCapture && (uint)cp.Ply < (uint)_killer0.Length)
                {
                    int prev0 = Volatile.Read(ref _killer0[cp.Ply]);
                    if (prev0 != work.BestMove.RawValue)
                    {
                        Volatile.Write(ref _killer1[cp.Ply], prev0);
                        Volatile.Write(ref _killer0[cp.Ply], work.BestMove.RawValue);
                    }
                }
            }
            _tt?.Store(zobrist, work.BestMove, (byte)Math.Clamp(remainingHorizon, 1, 255), (short)Math.Clamp(work.BestScore, short.MinValue + 1, short.MaxValue - 1), flags: ttFlags);
        }
        else if (completed)
        {
            // All surviving siblings were tested and none beat the original greedy move: mark it completed in TT.
            _tt?.Store(zobrist, cp.OriginalMove, (byte)Math.Clamp(remainingHorizon, 1, 255), (short)Math.Clamp(work.BestScore, short.MinValue + 1, short.MaxValue - 1), flags: 3);
        }

        // 6. Expand the tree node and back the values up to every root spine through it.
        int candidateCount = _sharedState.CandidateCount;
        Span<int> scoresBefore = stackalloc int[candidateCount];
        for (int r = 0; r < candidateCount; r++) scoresBefore[r] = _sharedState.GetScore(r);
        EnsureRootSpines(linkedMask);
        var expanded = _tree.Expand(in cp, !isOpponentTurn, children, out int changedRoots, out List<ZapSpineTree.Edge>? promotedEdges);
        if (changedRoots > 0) Interlocked.Increment(ref _agentsSpliced.Value);
        if (promotedEdges != null)
        {
            foreach (ZapSpineTree.Edge promoted in promotedEdges)
            {
                _workQueue.PromoteEdge(promoted);
            }
        }

        // 7. Every subspine position is a new crosspoint; distance from the node's best line lowers its rank.
        int offered = 0;
        foreach ((ZapSpineTree.Edge edge, int gap) in expanded)
        {
            offered += _workQueue.EnqueueSubspineInPlace(ref board, edge, linkedMask, cp.Ply, cp.SpineGap + gap, _engineColor, cp.Generation);
        }
        Interlocked.Add(ref _subspinePositions.Value, offered);

        for (int r = 0; r < candidateCount; r++)
        {
            ZapRootCandidate updated = _sharedState.GetCandidate(r);
            if (updated.Score != scoresBefore[r])
            {
                _workQueue.DecaySpinePickCount(r);
                CreditEarlierDecisions(r, in updated, zobrist, Math.Abs(updated.Score - scoresBefore[r]), cp.Generation, ref board);
            }
        }
        if (completed)
        {
            Interlocked.Increment(ref _completedCrosspoints.Value);
            _sharedState.IncrementRootCompletedCrosspoints(cp.RootCandidateIndex);
        }
        Interlocked.CompareExchange(ref _firstBatchMs.Value, _timeManager?.ElapsedMilliseconds ?? 0, -1);
        BatchCompleted?.Invoke(new ZapBatchTrace(cp.Generation, cp.ZobristKey, cp.Ply, cp.Role,
            remainingHorizon, work.Baseline, work.BestScore, work.Next, work.Moves.Length - work.Next,
            completed, changedRoots, Stopwatch.GetElapsedTime(started).TotalMilliseconds));
        _sharedState.TraceAgent(in cp, work.Baseline, work.BestScore, work.BestMove, completed, changedRoots, work.BestSteps);
    }

    /// <summary>Root spines published only through the shared state (e.g. by tests) enter the tree on first use.</summary>
    private void EnsureRootSpines(ulong mask)
    {
        while (mask != 0)
        {
            int r = System.Numerics.BitOperations.TrailingZeroCount(mask);
            mask &= mask - 1;
            if (r >= _sharedState.CandidateCount || _tree.HasRoot(r)) continue;
            ZapRootCandidate candidate = _sharedState.GetCandidate(r);
            _tree.SetRootSpine(r, candidate.Trajectory, candidate.Score);
        }
    }

    internal static int GetQuietHistoryImprovementBonus(int remainingHorizon) =>
        Math.Min(1024, remainingHorizon * remainingHorizon * 4);

    private void UpdateQuietHistory(int side, Move move, int delta)
    {
        ref short slot = ref _quietHistory[(side << 12) | ((int)move.From << 6) | (int)move.To];
        int cur = Volatile.Read(ref slot);
        int next = cur + delta - (cur * Math.Abs(delta)) / 4096;
        Volatile.Write(ref slot, (short)Math.Clamp(next, -4_000, 4_000));
    }

    private bool CanContinue() => _isRunning && !_sharedState.IsStopped &&
        (_timeManager == null || _timeManager.ElapsedMilliseconds < _currentBudget.HardLimitMs);

    private int TraceContinuation(ref Board board, int parentEval, Move move, int horizon, int ply,
        ZapPolicy policy, IEvaluator evaluator, ref ZapTrajectory trajectory)
    {
        ulong startKey = board.ZobristKey;
        Color startSide = board.SideToMove;
        IIncrementalEvaluator? incremental = evaluator as IIncrementalEvaluator;
        incremental?.RollbackTo(0);
        Piece piece = board.GetPieceAt(move.From);
        if (!board.MakeMove(move, out BoardState state, piece))
        {
            throw new InvalidOperationException($"Illegal crosspoint continuation: {move.ToUci()}");
        }
        SearchTrace?.WriteEdge(startKey, board.ZobristKey, move);
        incremental?.PushMove(move, piece, state.CapturedPiece, in board);
        int childRaw = (int)evaluator.Evaluate(in board);
        int childEval = board.SideToMove == _engineColor ? childRaw : -childRaw;

        ZapTrajectory tail = default;
        int score = ZapProbe.Trace(ref board, Math.Max(0, horizon - 1), policy, evaluator, _engineColor, ref tail,
            initialLastMove: move, parameters: _params, tablebase: _tablebase, searchPly: ply + 1, tt: _tt,
            maxPlies: Math.Max(0, horizon - 1), searchTrace: SearchTrace, initAccumulator: false, initialEval: childEval);

        // Unwind the worker's single board back to the crosspoint position (zero Board copies)
        ReadOnlySpan<ZapTrajectoryStep> tailSpan = tail.AsSpan();
        for (int i = tailSpan.Length - 1; i >= 0; i--)
        {
            ref readonly ZapTrajectoryStep s = ref tailSpan[i];
            board.UnmakeMove(s.Move, in s.State);
        }
        board.UnmakeMove(move, in state, piece);

        trajectory.Clear();
        trajectory.Add(new ZapTrajectoryStep(state, startKey, move, startSide,
            (short)Math.Clamp(parentEval, short.MinValue + 1, short.MaxValue - 1),
            (short)Math.Clamp(childEval, short.MinValue + 1, short.MaxValue - 1),
            (short)Math.Clamp(childEval - parentEval, short.MinValue + 1, short.MaxValue - 1)));
        foreach (var step in tailSpan) trajectory.Add(step);
        _sharedState.IncrementNodes(trajectory.Count);
        return score;
    }


    /// <summary>
    /// When an agent changes a line at a junction, the decisions that led into it (the other side's
    /// moves at junction-1, junction-3, ...) were judged against a stale score. Re-rank them so an
    /// agent looks at them again; the TT now carries the new finding, so the revisit sees it.
    /// </summary>
    private void CreditEarlierDecisions(int rootIdx, in ZapRootCandidate candidate, ulong junctionKey, int delta, uint generation, ref Board board)
    {
        if (delta < _params.BackCreditMinCp || _rootBoard.ZobristKey == 0) return;
        ZapTrajectoryStep[] traj = candidate.Trajectory;
        int junction = -1;
        for (int i = 0; i < traj.Length; i++)
        {
            if (traj[i].ZobristKey == junctionKey) { junction = i; break; }
        }
        if (junction < 1) return;

        Span<int> boosts = stackalloc int[junction];
        BackCreditTargets(junction, delta, _params, boosts);
        Board.CopyShallow(in _rootBoard, out board);
        if (!board.IsLegal(candidate.Move) || !board.MakeMove(candidate.Move, out _)) return;
        for (int i = 0; i < junction; i++)
        {
            ZapTrajectoryStep step = traj[i];
            if (step.ZobristKey != board.ZobristKey) return;
            int boost = boosts[i];
            if (boost > 0)
            {
                ZapAgentRole role = step.SideToMove == _engineColor ? ZapAgentRole.Promotion : ZapAgentRole.Refutation;
                bool stepPrevCapture = i == 0 ? candidate.Move.IsCapture : traj[i - 1].Move.IsCapture;
                var crosspoint = new ZapCrosspoint(board, rootIdx, i + 1, candidate.Trajectory[^1].StaticEval,
                    (short)Math.Min(short.MaxValue, boost),
                    role == ZapAgentRole.Refutation ? CrosspointKind.AdversarialRefutation : CrosspointKind.Opportunity,
                    Math.Max(1, traj.Length - i), step.Move, _params.CrosspointRootBiasWeight,
                    generation, role, step.ParentEval, stepPrevCapture, _params);
                _workQueue.Reconsider(in crosspoint, boost);
            }
            if (!board.MakeMove(step.Move, out _)) return;
        }
    }

    /// <summary>
    /// Boost per trajectory index for a change at <paramref name="junction"/>: the other side's
    /// decisions at junction-1, junction-3, ... get the delta, decayed per step back.
    /// </summary>
    internal static void BackCreditTargets(int junction, int delta, ZapParams parameters, Span<int> boosts)
    {
        boosts.Clear();
        int boost = delta;
        for (int step = 0, i = junction - 1; step < parameters.BackCreditMaxSteps && i >= 0 && boost > 0; step++, i -= 2)
        {
            boosts[i] = boost;
            boost = boost * parameters.CrosspointDebtDecayPct / 100;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        StopExploration();
        _disposed = true;
        _isRunning = false;

        for (int i = 0; i < _workerCount; i++)
        {
            _wakeEvents[i].Set();
        }

        for (int i = 0; i < _workerCount; i++)
        {
            _threads[i].Join();
            _wakeEvents[i].Dispose();
        }
        _allIdleEvent.Dispose();
    }
}
