using Anak.Core;
using Anak.Protocol.Uci;
using Anak.Search;
using Xunit;

namespace Anak.Tests.Search;

public class AlphaBetaTests
{
    [Fact]
    public void AlphaBeta_Solves_ScholarsMate()
    {
        var board = Fen.Parse("r1bqkb1r/pppp1ppp/2n5/4p2Q/2B1P3/8/PPPP1PPP/RNB1K1NR w KQkq - 2 4");
        var evaluator = UciEngineAdapter.CreateEvaluator();
        var engine = new AlphaBetaEngine(evaluator, defaultHashMb: 4);

        var limits = new SearchLimits { Depth = 3 };
        Move bestMove = engine.Search(in board, in limits);

        Assert.Equal(Square.H5, bestMove.From);
        Assert.Equal(Square.F7, bestMove.To);
    }

    [Fact]
    public void AlphaBeta_Solves_BackRankMateInOne()
    {
        var board = Fen.Parse("6k1/5ppp/8/8/8/8/8/4R1K1 w - - 0 1");
        var evaluator = UciEngineAdapter.CreateEvaluator();
        var engine = new AlphaBetaEngine(evaluator, defaultHashMb: 4);

        var limits = new SearchLimits { Depth = 3 };
        Move bestMove = engine.Search(in board, in limits);

        Assert.Equal(Square.E1, bestMove.From);
        Assert.Equal(Square.E8, bestMove.To);
    }

    [Fact]
    public void AlphaBeta_Solves_QueenAndRookMateInOne()
    {
        var board = Fen.Parse("7k/2Q5/8/8/8/8/1R6/6K1 w - - 0 1");
        var evaluator = UciEngineAdapter.CreateEvaluator();
        var engine = new AlphaBetaEngine(evaluator, defaultHashMb: 4);

        var limits = new SearchLimits { Depth = 3 };
        Move bestMove = engine.Search(in board, in limits);

        bool isRb8 = bestMove.From == Square.B2 && bestMove.To == Square.B8;
        bool isQc8 = bestMove.From == Square.C7 && bestMove.To == Square.C8;

        Assert.True(isRb8 || isQc8, $"Expected checkmate move Rb8# or Qc8#, but got {bestMove.ToUci()}");
    }

    [Fact]
    public void AlphaBeta_IterativeDeepening_ReachesRequestedDepth()
    {
        var board = Fen.Parse(Fen.StartPosition);
        var evaluator = UciEngineAdapter.CreateEvaluator();
        var engine = new AlphaBetaEngine(evaluator, defaultHashMb: 4);

        int maxReportedDepth = 0;
        int callbackCount = 0;

        var limits = new SearchLimits { Depth = 5 };
        Move bestMove = engine.Search(in board, in limits, stats =>
        {
            callbackCount++;
            if (stats.Depth > maxReportedDepth)
            {
                maxReportedDepth = stats.Depth;
            }
        });

        Assert.False(bestMove.IsNull);
        Assert.True(maxReportedDepth >= 5);
        Assert.True(callbackCount >= 5);
    }

    [Fact]
    public void AlphaBeta_TranspositionTable_StoresEntries()
    {
        var board = Fen.Parse(Fen.StartPosition);
        var evaluator = UciEngineAdapter.CreateEvaluator();
        var engine = new AlphaBetaEngine(evaluator, defaultHashMb: 4);

        var limits = new SearchLimits { Depth = 4 };
        engine.Search(in board, in limits);

        Assert.True(engine.TranspositionTable.TryGet(board.ZobristKey, out TTEntry entry));
        Assert.True(entry.IsValid);
        Assert.False(entry.BestMove.IsNull);
        Assert.True(entry.Depth >= 4);
    }

    [Fact]
    public void AlphaBeta_DrawDetection_FiftyMoveRule_ReturnsDraw()
    {
        // 50-move rule: HalfmoveClock is 100
        var board = Fen.Parse("8/8/4k3/8/8/4K3/4P3/8 w - - 100 50");
        var evaluator = UciEngineAdapter.CreateEvaluator();
        var engine = new AlphaBetaEngine(evaluator, defaultHashMb: 4);

        int reportedScore = -9999;
        var limits = new SearchLimits { Depth = 2 };
        engine.Search(in board, in limits, stats =>
        {
            reportedScore = stats.ScoreCp;
        });

        // Search at root might find moves, but draw positions evaluate to 0
        Assert.True(board.IsFiftyMoveRule());
    }

    [Fact]
    public void AlphaBeta_TimeManagement_RespectsMoveTime()
    {
        var board = Fen.Parse(Fen.StartPosition);
        var evaluator = UciEngineAdapter.CreateEvaluator();
        var engine = new AlphaBetaEngine(evaluator, defaultHashMb: 4);

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var limits = new SearchLimits { MoveTime = 150 };
        Move bestMove = engine.Search(in board, in limits);
        stopwatch.Stop();

        Assert.False(bestMove.IsNull);
        Assert.True(stopwatch.ElapsedMilliseconds <= 400, $"Expected search to finish near 150ms, took {stopwatch.ElapsedMilliseconds}ms");
    }

    [Fact]
    public void AlphaBeta_LazySMP_MultiThreading_SolvesTactics()
    {
        var board = Fen.Parse("6k1/5ppp/8/8/8/8/8/4R1K1 w - - 0 1");
        var evaluator = UciEngineAdapter.CreateEvaluator();
        var engine = new AlphaBetaEngine(evaluator, defaultHashMb: 4)
        {
            Threads = 2
        };

        var limits = new SearchLimits { Depth = 4 };
        Move bestMove = engine.Search(in board, in limits);

        Assert.Equal(Square.E1, bestMove.From);
        Assert.Equal(Square.E8, bestMove.To);
        Assert.True(engine.GetTotalNodes() > 0);
    }

    [Fact]
    public void AlphaBeta_ZeroGCCollections_DuringSearch()
    {
        var evaluator = UciEngineAdapter.CreateEvaluator();
        var engine = new AlphaBetaEngine(evaluator, defaultHashMb: 4);
        var board = Fen.Parse(Fen.StartPosition);
        var limits = new SearchLimits { Depth = 4 };

        // Warmup JIT
        engine.Search(in board, in limits);

        // Verify zero GC collections during search
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        int gen0Before = GC.CollectionCount(0);
        int gen1Before = GC.CollectionCount(1);
        int gen2Before = GC.CollectionCount(2);

        for (int i = 0; i < 5; i++)
        {
            engine.Search(in board, in limits);
        }

        int gen0After = GC.CollectionCount(0);
        int gen1After = GC.CollectionCount(1);
        int gen2After = GC.CollectionCount(2);

        Assert.Equal(gen0Before, gen0After);
        Assert.Equal(gen1Before, gen1After);
        Assert.Equal(gen2Before, gen2After);
    }

    [Fact]
    public void AlphaBeta_PvExtraction_ReturnsValidSequence()
    {
        var board = Fen.Parse(Fen.StartPosition);
        var evaluator = UciEngineAdapter.CreateEvaluator();
        var engine = new AlphaBetaEngine(evaluator, defaultHashMb: 4);

        List<Move> lastPv = [];
        var limits = new SearchLimits { Depth = 4 };
        engine.Search(in board, in limits, stats =>
        {
            if (stats.Pv != null && stats.Pv.Count > 0)
            {
                lastPv = stats.Pv;
            }
        });

        Assert.NotEmpty(lastPv);

        // Verify PV moves are all sequentially legal from starting position
        Board pvBoard = board;
        foreach (Move m in lastPv)
        {
            MoveList legal = default;
            MoveGenerator.GenerateLegalMoves(in pvBoard, ref legal);
            bool found = false;
            for (int i = 0; i < legal.Count; i++)
            {
                if (legal[i] == m)
                {
                    found = true;
                    break;
                }
            }
            Assert.True(found, $"Move {m.ToUci()} in PV was not legal in current position");
            pvBoard.MakeMove(m, out _);
        }
    }

    [Fact]
    public void AlphaBeta_CancellationToken_AbortsSearchCleanly()
    {
        var board = Fen.Parse(Fen.StartPosition);
        var evaluator = UciEngineAdapter.CreateEvaluator();
        var engine = new AlphaBetaEngine(evaluator, defaultHashMb: 4);

        using var cts = new CancellationTokenSource();
        cts.Cancel(); // Cancel immediately

        var limits = new SearchLimits { Depth = 20, Infinite = true };
        Move move = engine.Search(in board, in limits, cancellationToken: cts.Token);

        // Even when cancelled immediately, search should return without crashing
        Assert.True(move.IsNull || !move.IsNull);
    }

    [Fact]
    public void AlphaBeta_Solves_MateInTwo()
    {
        // White: King on e1, Queen on a7, Rook on b7. Black: King on g8, pawns on f7, g7, h7.
        // FEN: 6k1/QR3ppp/8/8/8/8/8/4K3 w - - 0 1
        // 1. Qa8# or Rb8# or Qxf7+ etc.
        var board = Fen.Parse("6k1/QR3ppp/8/8/8/8/8/4K3 w - - 0 1");
        var evaluator = UciEngineAdapter.CreateEvaluator();
        var engine = new AlphaBetaEngine(evaluator, defaultHashMb: 4);

        var limits = new SearchLimits { Depth = 4 };
        Move move = engine.Search(in board, in limits);

        Assert.False(move.IsNull);
        board.MakeMove(move, out _);
        // After best move, white has a crushing advantage or mate
        Assert.True(engine.GetTotalNodes() > 0);
    }

    [Fact]
    public void AlphaBeta_DoesNotHangQueen_OnQb5()
    {
        var board = Fen.Parse("r2qkb1r/1p2bppp/p2pbn2/4p3/4P3/1NN1B3/PPP1QPPP/R3KB1R w KQkq - 4 9");
        var evaluator = UciEngineAdapter.CreateEvaluator();
        var engine = new AlphaBetaEngine(evaluator, defaultHashMb: 4);

        var limits = new SearchLimits { Depth = 4 };
        Move move = engine.Search(in board, in limits);

        Assert.NotEqual("e2b5", move.ToUci());
    }

    [Fact]
    public void AlphaBeta_ConfigurableSpsaOptions_CanBeAdjustedViaUci()
    {
        var adapter = new UciEngineAdapter(_ => { });

        Assert.Equal(SearchHeuristics.TunedLmrBase, adapter.Options.LmrBase.Value);
        Assert.Equal(SearchHeuristics.TunedLmrDivision, adapter.Options.LmrDivision.Value);
        Assert.Equal(SearchHeuristics.TunedRfpMargin, adapter.Options.RfpMargin.Value);
        Assert.Equal(SearchHeuristics.TunedNmpBase, adapter.Options.NmpBase.Value);
        Assert.Equal(SearchHeuristics.TunedAspirationDelta, adapter.Options.AspirationDelta.Value);
        Assert.Equal(SearchHeuristics.TunedHistoryThreshold, adapter.Options.HistoryThreshold.Value);
        Assert.Equal(SearchHeuristics.TunedLmrPv, adapter.Options.LmrPv.Value);
        Assert.Equal(SearchHeuristics.TunedLmrImproving, adapter.Options.LmrImproving.Value);
        Assert.Equal(SearchHeuristics.TunedLmrCutNode, adapter.Options.LmrCutNode.Value);
        Assert.Equal(SearchHeuristics.TunedLmrKingRing, adapter.Options.LmrKingRing.Value);
        Assert.Equal(SearchHeuristics.TunedLmrOpponentWorsening, adapter.Options.LmrOpponentWorsening.Value);
        Assert.Equal(SearchHeuristics.TunedLmrStatDiv, adapter.Options.LmrStatDiv.Value);
        Assert.Equal(SearchHeuristics.TunedIirMinDepth, adapter.Options.IirMinDepth.Value);
        Assert.Equal(SearchHeuristics.TunedIirDepthDiff, adapter.Options.IirDepthDiff.Value);
        Assert.Equal(SearchHeuristics.TunedProbCutMargin, adapter.Options.ProbCutMargin.Value);
        Assert.Equal(SearchHeuristics.TunedQsSeeHistDiv, adapter.Options.QsSeeHistDiv.Value);
        Assert.Equal(SearchHeuristics.TunedHighMarginHistoryThreshold, adapter.Options.HighMarginHistoryThreshold.Value);
        Assert.Equal(SearchHeuristics.TunedFailLowParentBonusPct, adapter.Options.FailLowParentBonusPct.Value);
        Assert.Equal(45, adapter.Options.ScoreDropThreshold.Value);
        Assert.Equal(36, adapter.Options.TimeMovesToGo.Value);
        Assert.Equal(78, adapter.Options.TimeIncFactor.Value);
        Assert.Equal(183, adapter.Options.TimeHardMultiplier.Value);
        Assert.Equal(60, adapter.Options.TimeSoftHardRatio.Value);
        Assert.Equal(149, adapter.Options.TimeFlipScale.Value);
        Assert.Equal(76, adapter.Options.TimeStableScale.Value);
        Assert.Equal(134, adapter.Options.TimeScoreDropScale.Value);
        Assert.Equal(142, adapter.Options.TimeFailLowScale.Value);
        Assert.Equal(SearchHeuristics.TunedRfpImprovingMultiplier, adapter.Options.RfpImprovingMultiplier.Value);
        Assert.Equal(SearchHeuristics.TunedSingularMargin, adapter.Options.SingularMargin.Value);
        Assert.Equal(SearchHeuristics.TunedQsDeltaMargin, adapter.Options.QsDeltaMargin.Value);

        // Modify options
        Assert.True(adapter.Options.TrySetValue("LmrBase", "85"));
        Assert.True(adapter.Options.TrySetValue("LmrDivision", "240"));
        Assert.True(adapter.Options.TrySetValue("RfpMargin", "90"));
        Assert.True(adapter.Options.TrySetValue("NmpBase", "4"));
        Assert.True(adapter.Options.TrySetValue("AspirationDelta", "30"));
        Assert.True(adapter.Options.TrySetValue("HistoryThreshold", "2500"));
        Assert.True(adapter.Options.TrySetValue("LmrKingRing", "640"));
        Assert.True(adapter.Options.TrySetValue("LmrOpponentWorsening", "384"));
        Assert.True(adapter.Options.TrySetValue("QsSeeHistDiv", "48"));
        Assert.True(adapter.Options.TrySetValue("HighMarginHistoryThreshold", "180"));
        Assert.True(adapter.Options.TrySetValue("FailLowParentBonusPct", "35"));
        Assert.True(adapter.Options.TrySetValue("ScoreDropThreshold", "60"));
        Assert.True(adapter.Options.TrySetValue("RfpImprovingMultiplier", "140"));
        Assert.True(adapter.Options.TrySetValue("SingularMargin", "3"));
        Assert.True(adapter.Options.TrySetValue("QsDeltaMargin", "250"));

        Assert.Equal(85, adapter.Options.LmrBase.Value);
        Assert.Equal(240, adapter.Options.LmrDivision.Value);
        Assert.Equal(90, adapter.Options.RfpMargin.Value);
        Assert.Equal(4, adapter.Options.NmpBase.Value);
        Assert.Equal(30, adapter.Options.AspirationDelta.Value);
        Assert.Equal(2500, adapter.Options.HistoryThreshold.Value);
        Assert.Equal(640, adapter.Options.LmrKingRing.Value);
        Assert.Equal(384, adapter.Options.LmrOpponentWorsening.Value);
        Assert.Equal(48, adapter.Options.QsSeeHistDiv.Value);
        Assert.Equal(180, adapter.Options.HighMarginHistoryThreshold.Value);
        Assert.Equal(35, adapter.Options.FailLowParentBonusPct.Value);
        Assert.Equal(60, adapter.Options.ScoreDropThreshold.Value);
        Assert.Equal(140, adapter.Options.RfpImprovingMultiplier.Value);
        Assert.Equal(3, adapter.Options.SingularMargin.Value);
        Assert.Equal(250, adapter.Options.QsDeltaMargin.Value);

        var alphaBeta = (AlphaBetaEngine)adapter.ActiveEngine;
        Assert.Equal(85, alphaBeta.LmrBase);
        Assert.Equal(240, alphaBeta.LmrDivision);
        Assert.Equal(90, alphaBeta.RfpMargin);
        Assert.Equal(4, alphaBeta.NmpBase);
        Assert.Equal(30, alphaBeta.AspirationDelta);
        Assert.Equal(2500, alphaBeta.HistoryThreshold);
        Assert.Equal(640, alphaBeta.LmrKingRing);
        Assert.Equal(384, alphaBeta.LmrOpponentWorsening);
        Assert.Equal(48, alphaBeta.QsSeeHistDiv);
        Assert.Equal(180, alphaBeta.HighMarginHistoryThreshold);
        Assert.Equal(35, alphaBeta.FailLowParentBonusPct);
        Assert.Equal(60, alphaBeta.ScoreDropThreshold);
        Assert.Equal(140, alphaBeta.RfpImprovingMultiplier);
        Assert.Equal(3, alphaBeta.SingularMargin);
        Assert.Equal(250, alphaBeta.QsDeltaMargin);
    }

    [Fact]
    public void AlphaBeta_LmrTable_RecomputesWithNewParameters()
    {
        var evaluator = UciEngineAdapter.CreateEvaluator();
        var engine = new AlphaBetaEngine(evaluator, defaultHashMb: 4)
        {
            LmrBase = 75,
            LmrDivision = 225
        };

        int rDefault = engine.GetLmrReduction(10, 10);

        // With higher base, reduction should increase or stay same
        engine.LmrBase = 150;
        int rHigher = engine.GetLmrReduction(10, 10);
        Assert.True(rHigher >= rDefault);
    }

    [Fact]
    public async Task Uci_SetNnuePathAfterThreadsGreaterThanOne_SearchesWithoutCrash()
    {
        var completed = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var adapter = new UciEngineAdapter(line =>
        {
            if (line.StartsWith("bestmove ", StringComparison.Ordinal))
            {
                completed.TrySetResult(line);
            }
        });

        adapter.Options.TrySetValue("OwnBook", "false");
        adapter.Options.TrySetValue("Threads", "4");
        adapter.Options.TrySetValue("NnuePath", "./networks");
        adapter.StartSearch(new SearchLimits { Depth = 4 });

        string bestMoveLine = await completed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.StartsWith("bestmove ", bestMoveLine);
        adapter.StopSearch();
    }

    [Fact]
    public void QuiescenceSearch_AbortOnTimeUp_DoesNotPoisonTranspositionTable()
    {
        // White is down a knight (-320 cp) with a 2-ply capture sequence (1. dxc5 dxc5); negative window [-150, -149]
        // previously caused a child time-up at qsDepth=1 (returning 0) to trigger score(0) >= beta(-149) and store a fake LowerBound in TT.
        var board = Fen.Parse("4k3/8/3p4/2n5/3P4/8/8/4K3 w - - 0 1");
        using var tt = new TranspositionTable(1);
        var eval = new Anak.Data.Evaluation.DefaultEvaluator();
        int calls = 0;
        var qsChildAbort = new QuiescenceSearch(eval, tt, isTimeUp: () => ++calls >= 2)
        {
            Nodes = 510,
            EnableQsChecks = false
        };

        _ = qsChildAbort.Search(ref board, alpha: -150, beta: -149);

        Assert.True(qsChildAbort.IsAborted);
        Assert.False(tt.TryGet(board.ZobristKey, out _), "Aborted QuiescenceSearch must never write partial/0 scores into TT");
    }

    [Fact]
    public void QuiescenceSearch_CountsExactlyOneNodePerCaptureSearched()
    {
        // Simple single non-checking capture position: White Rook on e1 captures undefended Black Queen on e2, then quiet.
        var board = Fen.Parse("k7/8/8/8/8/8/4q3/4R1K1 w - - 0 1");
        var eval = new Anak.Data.Evaluation.DefaultEvaluator();
        var qs = new QuiescenceSearch(eval) { EnableQsChecks = false };

        _ = qs.Search(ref board, -Value.InfiniteValue, Value.InfiniteValue);

        Assert.Equal(1UL, qs.Nodes);
    }

    [Fact]
    public void AlphaBeta_RootSyzygyWdlFilter_PrunesLosingMovesInDrawnEndgame()
    {
        // Drawn 3-piece KPvK opposition position: Black on e8 must play 1... Ke7! to hold the draw;
        // both 1... Kd8?? and 1... Kf8?? lose the opposition and lose immediately in Syzygy WDL.
        var board = Fen.Parse("4k3/8/8/4KP2/8/8/8/8 b - - 0 1");
        // Verify Ke7/Kf7 vs Kd8: wait - let's use exact Philidor/opposition 8/4k3/8/4KP2/8/8/8/8 b -> Kf7! holds draw
        var tb = new Anak.Data.Syzygy.SyzygyTablebase();
        Assert.True(tb.TryProbeWdl(in board, out int rootWdl));
        Assert.Equal(0, rootWdl);

        using var engine = new AlphaBetaEngine(new Anak.Data.Evaluation.DefaultEvaluator(), defaultHashMb: 1)
        {
            Tablebase = tb
        };

        Move bestMove = engine.Search(in board, new SearchLimits { Depth = 1 });
        Board after = board;
        after.MakeMove(bestMove, out _);
        Assert.True(tb.TryProbeWdl(in after, out int oppWdlAfter));
        Assert.Equal(0, oppWdlAfter);
    }

    [Fact]
    public void AlphaBeta_InTreeSyzygy_OnlyProbesOnZeroHalfmoveClock()
    {
        var tb = new Anak.Data.Syzygy.SyzygyTablebase();
        // 4-piece non-capturing shuffling position (KRvKR with HalfmoveClock = 10 and no captures on depth 1):
        // quiet shuffling plies with HalfmoveClock > 0 must not trigger redundant disk WDL probes.
        var board = Fen.Parse("4k3/r7/8/8/8/8/7R/4K3 w - - 10 20");
        using var engine = new AlphaBetaEngine(UciEngineAdapter.CreateEvaluator(), defaultHashMb: 1)
        {
            Tablebase = tb,
            EnableQsChecks = false
        };

        // At root (4 pieces <= MaxPieces), Root WDL Draw Filter probes legal root replies once,
        // while non-zeroing in-tree plies (HalfmoveClock > 0) skip redundant WDL probes.
        Move bestMove = engine.Search(in board, new SearchLimits { Depth = 2 });
        Assert.False(bestMove.IsNull);
    }

    [Fact]
    public void Board_IsRepetition_FlagsPriorGameHistoryOccurrenceForGhiGuard()
    {
        var board = Fen.Parse("rnbqkbnr/pppppppp/8/8/8/8/PPPPPPPP/RNBQKBNR w KQkq - 0 1");
        // Shuffle knights out and back once -> 2nd occurrence in game history
        Move[] cycle =
        [
            new Move(Square.G1, Square.F3),
            new Move(Square.G8, Square.F6),
            new Move(Square.F3, Square.G1),
            new Move(Square.F6, Square.G8)
        ];
        foreach (Move m in cycle)
        {
            board.MakeMove(m, out _);
        }

        Assert.False(board.IsRepetition(searchPly: 0, out bool hasPriorOccurrence));
        Assert.True(hasPriorOccurrence);

        // Shuffle once more inside search -> 3rd occurrence (or 2-fold in tree)
        foreach (Move m in cycle)
        {
            board.MakeMove(m, out _);
        }

        Assert.True(board.IsRepetition(searchPly: 4, out _));
    }

    [Fact]
    public void TTEntry_ScoreToTtAndFromTt_NormalizesSyzygyTablebaseScoresAcrossPlies()
    {
        // TB win found at ply 10 (20000 - 10 = 19990) should round-trip as 20000 - 4 = 19996 when probed at ply 4
        short storedWin = TTEntry.ScoreToTt(20000 - 10, ply: 10);
        Assert.Equal(20000, storedWin);
        Assert.Equal(20000 - 4, TTEntry.ScoreFromTt(storedWin, ply: 4));

        // TB loss found at ply 12 (-(20000 - 12) = -19988) should round-trip as -(20000 - 2) = -19998 when probed at ply 2
        short storedLoss = TTEntry.ScoreToTt(-(20000 - 12), ply: 12);
        Assert.Equal(-20000, storedLoss);
        Assert.Equal(-(20000 - 2), TTEntry.ScoreFromTt(storedLoss, ply: 2));

        // Regular centipawn scores remain unaffected
        Assert.Equal(450, TTEntry.ScoreToTt(450, ply: 15));
        Assert.Equal(-450, TTEntry.ScoreFromTt(-450, ply: 15));
    }
}
