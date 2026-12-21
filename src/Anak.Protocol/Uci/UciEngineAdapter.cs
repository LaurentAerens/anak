using System.Diagnostics;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using Anak.Core;
using Anak.Search;
using File = System.IO.File;

namespace Anak.Protocol.Uci;

/// <summary>
/// Glues the UCI protocol commands to the underlying chess engine components:
/// Board state, AlphaBetaEngine search, PolyGlot opening book, Syzygy tablebases, and evaluation.
/// </summary>
public sealed class UciEngineAdapter
{
    private readonly Action<string> _outputWriter;
    private readonly UciOptionRegistry _options;
    private readonly IEvaluator _evaluator;
    private readonly AlphaBetaEngine _alphaBetaEngine;
    private Board _board;
    private readonly List<Move> _gameMoves = new();
    private readonly Anak.Data.PolyGlot.PolyGlotBook _book = new();
    private readonly Anak.Data.Syzygy.SyzygyTablebase _tablebase = new();

    private CancellationTokenSource? _searchCts;
    private Task? _searchTask;
    private bool _searchHasTrace;
    private long _searchSessionId;
    private readonly object _syncLock = new();
#if TIME_TELEMETRY
    private TimeTelemetryLogger? _timeTelemetry;
#endif

    public UciOptionRegistry Options => _options;
    public Board CurrentBoard => _board;
    public bool IsSearching => _searchTask != null && !_searchTask.IsCompleted;
    public IEvaluator Evaluator => _evaluator;
    public ISearchEngine ActiveEngine => _alphaBetaEngine;

    public UciEngineAdapter(Action<string> outputWriter)
    {
        _outputWriter = outputWriter ?? throw new ArgumentNullException(nameof(outputWriter));
        _options = new UciOptionRegistry();

        // Instantiate evaluation engine
        _evaluator = CreateEvaluator();

        // Instantiate Alpha-Beta search engine
        _alphaBetaEngine = new AlphaBetaEngine(_evaluator, defaultHashMb: _options.Hash.Value)
        {
            Threads = _options.Threads.Value
        };

        // Subscribe to UCI option change notifications
        _options.Hash.ValueChanged += OnHashChanged;
        _options.Threads.ValueChanged += OnThreadsChanged;

        // Wire opening book
        _book.LoadOrDefault(_options.BookFile.Value);
        _book.OwnBook = _options.OwnBook.Value;
        _book.Mode = ParseBookMode(_options.BookMode.Value);

        _options.BookFile.ValueChanged += path => _book.LoadOrDefault(path);
        _options.OwnBook.ValueChanged += enabled => _book.OwnBook = enabled;
        _options.BookMode.ValueChanged += modeStr => _book.Mode = ParseBookMode(modeStr);

        // Wire NNUE evaluator options
        if (_evaluator is Anak.Data.Nnue.MultiTierNnueEvaluator nnue)
        {
            nnue.UseNnue = _options.UseNnue.Value;
            nnue.MlpThreshold = _options.MlpThreshold.Value;
            nnue.NnueDirectory = _options.NnuePath.Value;
            nnue.LoadFromDirectory(_options.NnuePath.Value);

            _options.UseNnue.ValueChanged += val => nnue.UseNnue = val;
            _options.MlpThreshold.ValueChanged += val => nnue.MlpThreshold = val;
            _options.NnuePath.ValueChanged += path =>
            {
                nnue.NnueDirectory = path;
                nnue.LoadFromDirectory(path);
            };
        }

        // Wire Syzygy tablebases
        _tablebase.SyzygyPath = _options.SyzygyPath.Value;
        _tablebase.SyzygyProbeDepth = _options.SyzygyProbeDepth.Value;

        _options.SyzygyPath.ValueChanged += path => _tablebase.SyzygyPath = path;
        _options.SyzygyProbeDepth.ValueChanged += depth => _tablebase.SyzygyProbeDepth = depth;

        if (_evaluator is Anak.Data.Nnue.MultiTierNnueEvaluator nnueTb)
        {
            nnueTb.Tablebase = _tablebase;
        }

        _alphaBetaEngine.Tablebase = _tablebase;

        // Wire AlphaBeta search options for SPSA tuning
        _alphaBetaEngine.LmrBase = _options.LmrBase.Value;
        _alphaBetaEngine.LmrDivision = _options.LmrDivision.Value;
        _alphaBetaEngine.RfpMargin = _options.RfpMargin.Value;
        _alphaBetaEngine.NmpBase = _options.NmpBase.Value;
        _alphaBetaEngine.AspirationDelta = _options.AspirationDelta.Value;
        _alphaBetaEngine.HistoryThreshold = _options.HistoryThreshold.Value;
        _alphaBetaEngine.ScoreDropThreshold = _options.ScoreDropThreshold.Value;
        _alphaBetaEngine.RfpImprovingMultiplier = _options.RfpImprovingMultiplier.Value;
        _alphaBetaEngine.SingularMargin = _options.SingularMargin.Value;
        _alphaBetaEngine.QsDeltaMargin = _options.QsDeltaMargin.Value;
        _alphaBetaEngine.QsSeeHistDiv = _options.QsSeeHistDiv.Value;
        _alphaBetaEngine.FutilityMarginD1D2 = _options.FutilityMarginD1D2.Value;
        _alphaBetaEngine.FutilityMarginD3 = _options.FutilityMarginD3.Value;
        _alphaBetaEngine.ExtFutilityBase = _options.ExtFutilityBase.Value;
        _alphaBetaEngine.ExtFutilityMargin = _options.ExtFutilityMargin.Value;
        _alphaBetaEngine.LmpBase = _options.LmpBase.Value;
        _alphaBetaEngine.LmpMultiplier = _options.LmpMultiplier.Value;
        _alphaBetaEngine.SeeCaptureMargin = _options.SeeCaptureMargin.Value;
        _alphaBetaEngine.SeeQuietMargin = _options.SeeQuietMargin.Value;
        _alphaBetaEngine.RazorMargin = _options.RazorMargin.Value;
        _alphaBetaEngine.ProbCutMargin = _options.ProbCutMargin.Value;
        _alphaBetaEngine.IirMinDepth = _options.IirMinDepth.Value;
        _alphaBetaEngine.IirDepthDiff = _options.IirDepthDiff.Value;
        _alphaBetaEngine.LmrPv = _options.LmrPv.Value;
        _alphaBetaEngine.LmrImproving = _options.LmrImproving.Value;
        _alphaBetaEngine.LmrCutNode = _options.LmrCutNode.Value;
        _alphaBetaEngine.LmrTtCapture = _options.LmrTtCapture.Value;
        _alphaBetaEngine.LmrCounterMove = _options.LmrCounterMove.Value;
        _alphaBetaEngine.LmrKingRing = _options.LmrKingRing.Value;
        _alphaBetaEngine.LmrOpponentWorsening = _options.LmrOpponentWorsening.Value;
        _alphaBetaEngine.LmrStatDiv = _options.LmrStatDiv.Value;
        _alphaBetaEngine.HighMarginHistoryThreshold = _options.HighMarginHistoryThreshold.Value;
        _alphaBetaEngine.FailLowParentBonusPct = _options.FailLowParentBonusPct.Value;
        _alphaBetaEngine.MoveOverheadMs = _options.MoveOverhead.Value;
        _alphaBetaEngine.TimeMovesToGo = _options.TimeMovesToGo.Value;
        _alphaBetaEngine.TimeIncFactor = _options.TimeIncFactor.Value;
        _alphaBetaEngine.TimeHardMultiplier = _options.TimeHardMultiplier.Value;
        _alphaBetaEngine.TimeSoftHardRatio = _options.TimeSoftHardRatio.Value;
        _alphaBetaEngine.TimeFlipScale = _options.TimeFlipScale.Value;
        _alphaBetaEngine.TimeStableScale = _options.TimeStableScale.Value;
        _alphaBetaEngine.TimeScoreDropScale = _options.TimeScoreDropScale.Value;
        _alphaBetaEngine.TimeFailLowScale = _options.TimeFailLowScale.Value;
        _alphaBetaEngine.TimeNetMode = ParseTimeNetMode(_options.TimeNetMode.Value);
        _alphaBetaEngine.TimeNetFastPathMs = _options.TimeNetFastPathMs.Value;
        _alphaBetaEngine.SoftScaleClampMin = _options.SoftScaleClampMin.Value;
        _alphaBetaEngine.SoftScaleClampMax = _options.SoftScaleClampMax.Value;
        _alphaBetaEngine.HardHeadroomMin = _options.HardHeadroomMin.Value;
        _alphaBetaEngine.HardHeadroomMax = _options.HardHeadroomMax.Value;
        _alphaBetaEngine.TimeNetStabilityScale = _options.TimeNetStabilityScale.Value;
        _alphaBetaEngine.TimeNetFlipScale = _options.TimeNetFlipScale.Value;
        _alphaBetaEngine.TimeNetScoreDropScale = _options.TimeNetScoreDropScale.Value;
        _alphaBetaEngine.TimeNetNodeFracWeight = _options.TimeNetNodeFracWeight.Value;
        _alphaBetaEngine.TimeNetRelaxEarlyCheck = _options.TimeNetRelaxEarlyCheck.Value;
        _alphaBetaEngine.TimeNetSmartIterStop = _options.TimeNetSmartIterStop.Value;
        _alphaBetaEngine.TimeNetAspirationPrior = _options.TimeNetAspirationPrior.Value;
        _alphaBetaEngine.TimeNetHorizonPruning = _options.TimeNetHorizonPruning.Value;

        _options.LmrBase.ValueChanged += val => _alphaBetaEngine.LmrBase = val;
        _options.LmrDivision.ValueChanged += val => _alphaBetaEngine.LmrDivision = val;
        _options.RfpMargin.ValueChanged += val => _alphaBetaEngine.RfpMargin = val;
        _options.NmpBase.ValueChanged += val => _alphaBetaEngine.NmpBase = val;
        _options.AspirationDelta.ValueChanged += val => _alphaBetaEngine.AspirationDelta = val;
        _options.HistoryThreshold.ValueChanged += val => _alphaBetaEngine.HistoryThreshold = val;
        _options.ScoreDropThreshold.ValueChanged += val => _alphaBetaEngine.ScoreDropThreshold = val;
        _options.RfpImprovingMultiplier.ValueChanged += val => _alphaBetaEngine.RfpImprovingMultiplier = val;
        _options.SingularMargin.ValueChanged += val => _alphaBetaEngine.SingularMargin = val;
        _options.QsDeltaMargin.ValueChanged += val => _alphaBetaEngine.QsDeltaMargin = val;
        _options.QsSeeHistDiv.ValueChanged += val => _alphaBetaEngine.QsSeeHistDiv = val;
        _options.FutilityMarginD1D2.ValueChanged += val => _alphaBetaEngine.FutilityMarginD1D2 = val;
        _options.FutilityMarginD3.ValueChanged += val => _alphaBetaEngine.FutilityMarginD3 = val;
        _options.ExtFutilityBase.ValueChanged += val => _alphaBetaEngine.ExtFutilityBase = val;
        _options.ExtFutilityMargin.ValueChanged += val => _alphaBetaEngine.ExtFutilityMargin = val;
        _options.LmpBase.ValueChanged += val => _alphaBetaEngine.LmpBase = val;
        _options.LmpMultiplier.ValueChanged += val => _alphaBetaEngine.LmpMultiplier = val;
        _options.SeeCaptureMargin.ValueChanged += val => _alphaBetaEngine.SeeCaptureMargin = val;
        _options.SeeQuietMargin.ValueChanged += val => _alphaBetaEngine.SeeQuietMargin = val;
        _options.RazorMargin.ValueChanged += val => _alphaBetaEngine.RazorMargin = val;
        _options.ProbCutMargin.ValueChanged += val => _alphaBetaEngine.ProbCutMargin = val;
        _options.IirMinDepth.ValueChanged += val => _alphaBetaEngine.IirMinDepth = val;
        _options.IirDepthDiff.ValueChanged += val => _alphaBetaEngine.IirDepthDiff = val;
        _options.LmrPv.ValueChanged += val => _alphaBetaEngine.LmrPv = val;
        _options.LmrImproving.ValueChanged += val => _alphaBetaEngine.LmrImproving = val;
        _options.LmrCutNode.ValueChanged += val => _alphaBetaEngine.LmrCutNode = val;
        _options.LmrTtCapture.ValueChanged += val => _alphaBetaEngine.LmrTtCapture = val;
        _options.LmrCounterMove.ValueChanged += val => _alphaBetaEngine.LmrCounterMove = val;
        _options.LmrKingRing.ValueChanged += val => _alphaBetaEngine.LmrKingRing = val;
        _options.LmrOpponentWorsening.ValueChanged += val => _alphaBetaEngine.LmrOpponentWorsening = val;
        _options.LmrStatDiv.ValueChanged += val => _alphaBetaEngine.LmrStatDiv = val;
        _options.HighMarginHistoryThreshold.ValueChanged += val => _alphaBetaEngine.HighMarginHistoryThreshold = val;
        _options.FailLowParentBonusPct.ValueChanged += val => _alphaBetaEngine.FailLowParentBonusPct = val;
        _options.HistoryBonusSlope.ValueChanged += val => HistoryTable.BonusSlope = val;
        _options.HistoryBonusOffset.ValueChanged += val => HistoryTable.BonusOffset = val;
        _options.HistoryMaxBonus.ValueChanged += val => HistoryTable.MaxBonus = val;
        _options.HistoryMaxMalus.ValueChanged += val => HistoryTable.MaxMalus = val;
        _options.CorrHistDivisor.ValueChanged += val => CorrectionHistory.WeightDivisor = val;
        _options.CorrHistMax.ValueChanged += val => CorrectionHistory.MaxCorrection = val;
        _options.MoveOverhead.ValueChanged += val => _alphaBetaEngine.MoveOverheadMs = val;
        _options.TimeMovesToGo.ValueChanged += val => _alphaBetaEngine.TimeMovesToGo = val;
        _options.TimeIncFactor.ValueChanged += val => _alphaBetaEngine.TimeIncFactor = val;
        _options.TimeHardMultiplier.ValueChanged += val => _alphaBetaEngine.TimeHardMultiplier = val;
        _options.TimeSoftHardRatio.ValueChanged += val => _alphaBetaEngine.TimeSoftHardRatio = val;
        _options.TimeFlipScale.ValueChanged += val => _alphaBetaEngine.TimeFlipScale = val;
        _options.TimeStableScale.ValueChanged += val => _alphaBetaEngine.TimeStableScale = val;
        _options.TimeScoreDropScale.ValueChanged += val => _alphaBetaEngine.TimeScoreDropScale = val;
        _options.TimeFailLowScale.ValueChanged += val => _alphaBetaEngine.TimeFailLowScale = val;
        _options.TimeNetMode.ValueChanged += mode => _alphaBetaEngine.TimeNetMode = ParseTimeNetMode(mode);
        _options.TimeNetFile.ValueChanged += path =>
        {
            if (!_alphaBetaEngine.TimeManager.TryLoadTimeNetFromFile(path, out string? err))
            {
                _outputWriter($"info string TimeNet load failed: {err} (falling back to analytical TimeManager)");
            }
        };
        _options.TimeNetFastPathMs.ValueChanged += val => _alphaBetaEngine.TimeNetFastPathMs = val;
        _options.SoftScaleClampMin.ValueChanged += val => _alphaBetaEngine.SoftScaleClampMin = val;
        _options.SoftScaleClampMax.ValueChanged += val => _alphaBetaEngine.SoftScaleClampMax = val;
        _options.HardHeadroomMin.ValueChanged += val => _alphaBetaEngine.HardHeadroomMin = val;
        _options.HardHeadroomMax.ValueChanged += val => _alphaBetaEngine.HardHeadroomMax = val;
        _options.TimeNetStabilityScale.ValueChanged += val => _alphaBetaEngine.TimeNetStabilityScale = val;
        _options.TimeNetFlipScale.ValueChanged += val => _alphaBetaEngine.TimeNetFlipScale = val;
        _options.TimeNetScoreDropScale.ValueChanged += val => _alphaBetaEngine.TimeNetScoreDropScale = val;
        _options.TimeNetNodeFracWeight.ValueChanged += val => _alphaBetaEngine.TimeNetNodeFracWeight = val;
        _options.TimeNetRelaxEarlyCheck.ValueChanged += val => _alphaBetaEngine.TimeNetRelaxEarlyCheck = val;
        _options.TimeNetSmartIterStop.ValueChanged += val => _alphaBetaEngine.TimeNetSmartIterStop = val;
        _options.TimeNetAspirationPrior.ValueChanged += val => _alphaBetaEngine.TimeNetAspirationPrior = val;
        _options.TimeNetHorizonPruning.ValueChanged += val => _alphaBetaEngine.TimeNetHorizonPruning = val;
#if TIME_TELEMETRY
        _options.TimeTelemetryPath.ValueChanged += OnTimeTelemetryPathChanged;
        _options.TimeTelemetryJitterPct.ValueChanged += val =>
        {
            if (_timeTelemetry != null) _timeTelemetry.JitterPct = val;
        };
#endif

        // Initialize board to standard start position
        _board = Fen.Parse(Fen.StartPosition);
    }

#if TIME_TELEMETRY
    private void OnTimeTelemetryPathChanged(string path)
    {
        lock (_syncLock)
        {
            StopSearchInternal();
            _timeTelemetry?.Dispose();
            _timeTelemetry = null;
            _alphaBetaEngine.TimeTelemetry = null;

            if (!string.IsNullOrWhiteSpace(path) && path != "<empty>")
            {
                _timeTelemetry = new TimeTelemetryLogger(path, _options.TimeTelemetryJitterPct.Value);
                _alphaBetaEngine.TimeTelemetry = _timeTelemetry;
            }
        }
    }
#endif

    private void OnHashChanged(int hashMb)
    {
        lock (_syncLock)
        {
            _alphaBetaEngine.TranspositionTable.Resize(hashMb);
        }
    }

    private void OnThreadsChanged(int threads)
    {
        lock (_syncLock)
        {
            int t = Math.Max(1, threads);
            _alphaBetaEngine.Threads = t;
        }
    }


    /// <summary>
    /// Warms up evaluation and search JIT compilation paths before games start.
    /// </summary>
    public void Warmup()
    {
        lock (_syncLock)
        {
            // isready may arrive during go; never let a warmup overwrite a live diagnostic trace.
            if (_searchHasTrace && IsSearching) return;
            Board b = Fen.Parse(Fen.StartPosition);
            _evaluator.Evaluate(in b, ReadOnlySpan<Move>.Empty);
            _alphaBetaEngine.Search(in b, new SearchLimits { Depth = 1 });
            _alphaBetaEngine.TranspositionTable.Clear();
            _alphaBetaEngine.ClearHistory();
        }
    }

    /// <summary>
    /// Resets the engine state for a new game: clears transposition table,
    /// resets move history, and restores starting board position.
    /// </summary>
    public void NewGame()
    {
        lock (_syncLock)
        {
            StopSearchInternal();
            _alphaBetaEngine.TranspositionTable.Clear();
            _alphaBetaEngine.ClearHistory();
            _gameMoves.Clear();
            _board = Fen.Parse(Fen.StartPosition);
            _alphaBetaEngine.TimeManager.ResetGameHistory();
#if TIME_TELEMETRY
            _timeTelemetry?.ResetGame();
#endif
        }
    }

    /// <summary>
    /// Sets the engine's current position from a FEN string (or startpos)
    /// and sequentially applies any subsequent UCI move strings.
    /// </summary>
    /// <param name="fen">FEN string, or null/empty/"startpos" for standard initial position.</param>
    /// <param name="moves">List of UCI move strings (e.g. "e2e4", "e7e5").</param>
    public void SetPosition(string? fen, IEnumerable<string>? moves)
    {
        lock (_syncLock)
        {
            StopSearchInternal();

            if (string.IsNullOrWhiteSpace(fen) || fen.Equals("startpos", StringComparison.OrdinalIgnoreCase))
            {
                _board = Fen.Parse(Fen.StartPosition);
            }
            else
            {
                _board = Fen.Parse(fen);
            }

            _gameMoves.Clear();

            if (moves != null)
            {
                foreach (var moveStr in moves)
                {
                    if (string.IsNullOrWhiteSpace(moveStr)) continue;

                    Move legalMove = ParseAndMatchMove(ref _board, moveStr);
                    if (!legalMove.IsNull)
                    {
                        _board.MakeMove(legalMove, out _);
                        _gameMoves.Add(legalMove);
                    }
                }
            }
        }
    }

    /// <summary>
    /// Starts asynchronous search with the given search limits.
    /// </summary>
    /// <param name="limits">UCI search limits (clock, increment, depth, nodes, etc.).</param>
    public void StartSearch(SearchLimits limits)
    {
        lock (_syncLock)
        {
            StopSearchInternal();

            long currentSession = Interlocked.Increment(ref _searchSessionId);
            _searchCts = new CancellationTokenSource();
            var token = _searchCts.Token;
            string tracePath = _options.SearchTraceFile.Value;
            _searchHasTrace = !string.IsNullOrEmpty(tracePath) && tracePath != "<empty>";

            try
            {
                // 1. Check opening book if enabled
                if (_options.OwnBook.Value && _book.TryGetMove(in _board, out Move bookMove))
                {
                    using (SearchTraceWriter.Open(tracePath, _board.ZobristKey)) { }
                    _outputWriter($"info depth 1 score cp 0 pv {bookMove.ToUci()}");
                    _outputWriter($"info string book hit {bookMove.ToUci()}");
                    _outputWriter($"bestmove {bookMove.ToUci()}");
                    return;
                }

                // 2. Check Syzygy tablebases at root (only for wins that survive the 50-move rule; for draws/losses and
                //    cursed wins let search find the most active move). The piece limit follows the loaded table files.
                if (_tablebase.MaxPieces > 0 &&
                    BitOperations.PopCount(_board.Occupied) <= _tablebase.MaxPieces &&
                    _tablebase.TryProbeDtz(in _board, out Move tbMove, out int dtzScore) &&
                    dtzScore > 0 && dtzScore + _board.HalfmoveClock <= 100)
                {
                    using (SearchTraceWriter.Open(tracePath, _board.ZobristKey)) { }
                    int scoreCp = 20000 - dtzScore;
                    _outputWriter($"info depth 1 score cp {scoreCp} tbhits {_tablebase.TbHits} pv {tbMove.ToUci()}");
                    _outputWriter($"info string syzygy hit DTZ={dtzScore} (win)");
                    _outputWriter($"bestmove {tbMove.ToUci()}");
                    return;
                }
            }
            catch (Exception ex)
            {
                _outputWriter($"info string search error: {ex.Message}");
                MoveList legalMoves = default;
                _board.GenerateLegalMoves(ref legalMoves);
                _outputWriter($"bestmove {(legalMoves.Count > 0 ? legalMoves[0].ToUci() : "0000")}");
                return;
            }

            // 3. Clone board for asynchronous search thread
            Board searchBoard = _board;

            _searchTask = Task.Run(() =>
            {
                try
                {
                    _alphaBetaEngine.SearchTraceFile = tracePath;
                    Move bestMove = _alphaBetaEngine.Search(
                        in searchBoard,
                        in limits,
                        stats =>
                        {
                            if (Interlocked.Read(ref _searchSessionId) == currentSession)
                            {
                                FormatAndSendInfo(stats);
                            }
                        },
                        token);

                    if (Interlocked.Read(ref _searchSessionId) == currentSession)
                    {
                        if (bestMove.IsNull)
                        {
                            MoveList legalMoves = default;
                            searchBoard.GenerateLegalMoves(ref legalMoves);
                            if (legalMoves.Count > 0)
                            {
                                bestMove = legalMoves[0];
                            }
                        }

                        string bestMoveStr = bestMove.IsNull ? "0000" : bestMove.ToUci();
                        _outputWriter($"bestmove {bestMoveStr}");
                    }
                }
                catch (OperationCanceledException)
                {
                    if (Interlocked.Read(ref _searchSessionId) == currentSession)
                    {
                        MoveList legalMoves = default;
                        searchBoard.GenerateLegalMoves(ref legalMoves);
                        string fallback = legalMoves.Count > 0 ? legalMoves[0].ToUci() : "0000";
                        _outputWriter($"bestmove {fallback}");
                    }
                }
                catch (Exception ex)
                {
                    if (Interlocked.Read(ref _searchSessionId) == currentSession)
                    {
                        _outputWriter($"info string search error: {ex.Message}");
                        MoveList legalMoves = default;
                        searchBoard.GenerateLegalMoves(ref legalMoves);
                        string fallback = legalMoves.Count > 0 ? legalMoves[0].ToUci() : "0000";
                        _outputWriter($"bestmove {fallback}");
                    }
                }
                finally
                {
                    _alphaBetaEngine.SearchTraceFile = string.Empty;
                }
            }, _searchHasTrace ? CancellationToken.None : token);
        }
    }

    /// <summary>
    /// Stops any ongoing search immediately.
    /// </summary>
    public void StopSearch()
    {
        lock (_syncLock)
        {
            StopSearchInternal();
#if TIME_TELEMETRY
            _timeTelemetry?.Flush();
#endif
        }
    }

    private void StopSearchInternal()
    {
        if (_searchCts != null)
        {
            _searchCts.Cancel();
            _searchCts.Dispose();
            _searchCts = null;
        }

        if (_searchTask != null)
        {
            try
            {
                // Always wait for the active search task to exit before returning so subsequent
                // NewGame / SetPosition / Hash Resize calls cannot race with unwinding helpers.
                _searchTask.GetAwaiter().GetResult();
            }
            catch
            {
                // Task cancellation exceptions are safely ignored
            }
            _searchTask = null;
        }
    }

    /// <summary>
    /// Transitions from ponder search to normal search.
    /// </summary>
    public void PonderHit()
    {
        _alphaBetaEngine.PonderHit();
    }

    /// <summary>
    /// Formats search statistics into a standard UCI 'info' line and writes it.
    /// </summary>
    private void FormatAndSendInfo(SearchStatistics stats)
    {
        string scoreStr = SearchScoreFormat.FormatUci(stats);

        string pvStr = string.Empty;
        if (stats.Pv != null && stats.Pv.Count > 0)
        {
            pvStr = " pv " + string.Join(' ', stats.Pv.Select(m => m.ToUci()));
        }
        else if (!stats.BestMove.IsNull)
        {
            pvStr = $" pv {stats.BestMove.ToUci()}";
        }

        string infoLine = $"info depth {stats.Depth} seldepth {stats.SelDepth} score {scoreStr} nodes {stats.Nodes} nps {stats.Nps} time {stats.TimeMs} hashfull {stats.HashfullPermille} tbhits {stats.TbHits}{pvStr}";
        _outputWriter(infoLine);
    }

    /// <summary>
    /// Parses a UCI move string (e.g. "e2e4", "e7e8q") and matches it against
    /// the board's legal moves to produce a fully validated Move struct.
    /// </summary>
    public static Move ParseAndMatchMove(ref Board board, ReadOnlySpan<char> moveStr)
    {
        if (moveStr.Length < 4) return Move.Null;

        Square from = SquareExtensions.Parse(moveStr[..2]);
        Square to = SquareExtensions.Parse(moveStr.Slice(2, 2));

        PieceType promo = PieceType.None;
        if (moveStr.Length >= 5)
        {
            promo = char.ToLowerInvariant(moveStr[4]) switch
            {
                'n' => PieceType.Knight,
                'b' => PieceType.Bishop,
                'r' => PieceType.Rook,
                'q' => PieceType.Queen,
                _ => PieceType.None
            };
        }

        MoveList moves = default;
        board.GenerateLegalMoves(ref moves);

        for (int i = 0; i < moves.Count; i++)
        {
            Move candidate = moves[i];
            if (candidate.From == from && candidate.To == to)
            {
                if (promo != PieceType.None)
                {
                    if (candidate.PromotionPieceType == promo) return candidate;
                }
                else
                {
                    return candidate;
                }
            }
        }

        return Move.Null;
    }

    private static TimeNetMode ParseTimeNetMode(string modeStr) => modeStr.ToLowerInvariant() switch
    {
        "depthonly" => TimeNetMode.DepthOnly,
        "full" => TimeNetMode.Full,
        _ => TimeNetMode.Off
    };

    private static Anak.Data.PolyGlot.BookMode ParseBookMode(string modeStr) => modeStr switch
    {
        "BestMove" => Anak.Data.PolyGlot.BookMode.BestMove,
        "UniformRandom" => Anak.Data.PolyGlot.BookMode.UniformRandom,
        _ => Anak.Data.PolyGlot.BookMode.WeightedRandom
    };

    /// <summary>
    /// Factory for the evaluation engine: tries to resolve MultiTierNnueEvaluator from Anak.Data,
    /// or falls back to an internal high-performance material evaluator.
    /// </summary>
    public static IEvaluator CreateEvaluator()
    {
        try
        {
            return new Anak.Data.Nnue.MultiTierNnueEvaluator();
        }
        catch
        {
            return new InternalMaterialEvaluator();
        }
    }
}

/// <summary>
/// Fast zero-allocation fallback material and mobility evaluator implementing IEvaluator.
/// </summary>
public sealed class InternalMaterialEvaluator : IEvaluator
{
    private const int PawnVal = 100;
    private const int KnightVal = 320;
    private const int BishopVal = 330;
    private const int RookVal = 500;
    private const int QueenVal = 900;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Value Evaluate(in Board board, ReadOnlySpan<Move> legalMoves)
    {
        // 1. Material score
        int whiteMaterial =
            BitOperations.PopCount(board.PieceMaskPawn & board.ColorMaskWhite) * PawnVal +
            BitOperations.PopCount(board.PieceMaskKnight & board.ColorMaskWhite) * KnightVal +
            BitOperations.PopCount(board.PieceMaskBishop & board.ColorMaskWhite) * BishopVal +
            BitOperations.PopCount(board.PieceMaskRook & board.ColorMaskWhite) * RookVal +
            BitOperations.PopCount(board.PieceMaskQueen & board.ColorMaskWhite) * QueenVal;

        int blackMaterial =
            BitOperations.PopCount(board.PieceMaskPawn & board.ColorMaskBlack) * PawnVal +
            BitOperations.PopCount(board.PieceMaskKnight & board.ColorMaskBlack) * KnightVal +
            BitOperations.PopCount(board.PieceMaskBishop & board.ColorMaskBlack) * BishopVal +
            BitOperations.PopCount(board.PieceMaskRook & board.ColorMaskBlack) * RookVal +
            BitOperations.PopCount(board.PieceMaskQueen & board.ColorMaskBlack) * QueenVal;

        // 2. Mobility bonus (centipawns per legal move for side to move)
        int mobilityScore = legalMoves.Length * 4;

        int sidePerspective = board.SideToMove == Color.White
            ? (whiteMaterial - blackMaterial) + mobilityScore
            : (blackMaterial - whiteMaterial) + mobilityScore;

        return new Value(sidePerspective);
    }
}
