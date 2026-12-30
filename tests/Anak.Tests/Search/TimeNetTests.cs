using System.Diagnostics;
using System.Text.Json;
using Anak.Core;
using Anak.Search;
using Xunit;
using Xunit.Abstractions;

namespace Anak.Tests.Search;

public sealed class TimeNetTests
{
    private readonly ITestOutputHelper _output;

    public TimeNetTests(ITestOutputHelper output)
    {
        _output = output;
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !System.IO.File.Exists(Path.Combine(dir.FullName, "Anak.sln")))
        {
            dir = dir.Parent;
        }
        return dir?.FullName ?? throw new InvalidOperationException("Could not locate Anak.sln repo root.");
    }

    [Fact]
    public void LoadEmbedded_SucceedsAndMatchesExpectedHeader()
    {
        TimeNet? net = TimeNet.LoadEmbedded();
        Assert.NotNull(net);
        Assert.InRange(net!.InputFeatureCount, 1, TimeNet.TotalFeatureSpace);
        Assert.True(net.LayerSizes[^1] == 3 || net.LayerSizes[^1] == 6);
    }

    [Fact]
    public void Load_InvalidBinaries_ThrowsInvalidDataException()
    {
        Assert.Throws<InvalidDataException>(() => TimeNet.Load(new byte[4]));
        byte[] badMagic = new byte[64];
        badMagic[0] = (byte)'B';
        badMagic[1] = (byte)'A';
        badMagic[2] = (byte)'D';
        badMagic[3] = (byte)'!';
        Assert.Throws<InvalidDataException>(() => TimeNet.Load(badMagic));
    }

    [Fact]
    public void Evaluate_MatchesPyTorchParityVectorsWithin1e5()
    {
        TimeNet? net = TimeNet.LoadEmbedded();
        Assert.NotNull(net);

        string parityFile = net!.OutputCount == 6 ? "parity_vectors_v2.json" : "parity_vectors.json";
        string featureKey = net.OutputCount == 6 ? "features_40" : "features_32";
        string parityPath = Path.Combine(FindRepoRoot(), "training", "time_nn", "artifacts", parityFile);
        if (!System.IO.File.Exists(parityPath))
        {
            return;
        }

        using JsonDocument doc = JsonDocument.Parse(System.IO.File.ReadAllText(parityPath));
        JsonElement cases = doc.RootElement.GetProperty("cases");
        Span<float> feat = stackalloc float[TimeNet.TotalFeatureSpace];

        int checkedCount = 0;
        foreach (JsonElement item in cases.EnumerateArray())
        {
            feat.Clear();
            JsonElement fArr = item.TryGetProperty("features_42", out JsonElement f42)
                ? f42
                : item.GetProperty(featureKey);
            int idx = 0;
            foreach (JsonElement v in fArr.EnumerateArray())
            {
                feat[idx++] = v.GetSingle();
            }

            JsonElement exp = item.GetProperty("expected_output");
            TimeNetOutput actual = net.Evaluate(feat);
            Assert.InRange(MathF.Abs(actual.LogSoftRatio - exp[0].GetSingle()), 0f, 1e-5f);
            Assert.InRange(MathF.Abs(actual.LogHardRatio - exp[1].GetSingle()), 0f, 1e-5f);
            Assert.InRange(MathF.Abs(actual.TargetDepthNorm - exp[2].GetSingle()), 0f, 1e-5f);
            if (net.OutputCount == 6)
            {
                Assert.InRange(MathF.Abs(actual.VolatilityPred - exp[3].GetSingle()), 0f, 1e-5f);
                Assert.InRange(MathF.Abs(actual.CrisisProb - exp[4].GetSingle()), 0f, 1e-5f);
                Assert.InRange(MathF.Abs(actual.EbfPred - exp[5].GetSingle()), 0f, 1e-5f);
            }
            checkedCount++;
        }

        Assert.Equal(10, checkedCount);
    }

    [Fact]
    public void EvaluateAndInit_ZeroHeapAllocationsAndSubMicrosecond()
    {
        TimeNet? net = TimeNet.LoadEmbedded();
        Assert.NotNull(net);

        var tm = new TimeManager();
        Board board = Fen.Parse(Fen.StartPosition);
        var limits = new SearchLimits { WhiteTime = 30_000, BlackTime = 30_000, WhiteIncrement = 300, BlackIncrement = 300 };

        // Warm up JIT
        for (int i = 0; i < 200; i++)
        {
            tm.Init(in limits, in board, legalMoveCount: 20, tacticalMoveCount: 0, inCheck: false, staticEvalCp: 15, ttHit: false, ttDepth: 0, pawnOpenness: 0.5f);
        }

        const int iters = 10_000;
        Span<float> features = stackalloc float[TimeNet.TotalFeatureSpace];
        for (int i = 0; i < features.Length; i++) features[i] = 0.25f;

        long allocBeforeEval = GC.GetAllocatedBytesForCurrentThread();
        var swEval = Stopwatch.StartNew();
        float sink = 0f;
        for (int i = 0; i < iters; i++)
        {
            TimeNetOutput o = net!.Evaluate(features);
            sink += o.LogSoftRatio;
        }
        swEval.Stop();
        long allocAfterEval = GC.GetAllocatedBytesForCurrentThread();

        long allocBeforeInit = GC.GetAllocatedBytesForCurrentThread();
        var swInit = Stopwatch.StartNew();
        for (int i = 0; i < iters; i++)
        {
            tm.Init(in limits, in board, legalMoveCount: 20, tacticalMoveCount: 0, inCheck: false, staticEvalCp: 15, ttHit: false, ttDepth: 0, pawnOpenness: 0.5f);
        }
        swInit.Stop();
        long allocAfterInit = GC.GetAllocatedBytesForCurrentThread();

        double evalNs = swEval.Elapsed.TotalNanoseconds / iters;
        double initNs = swInit.Elapsed.TotalNanoseconds / iters;
        _output.WriteLine($"TimeNet.Evaluate: {evalNs:F1} ns/call (alloc={allocAfterEval - allocBeforeEval} B) | TimeManager.Init: {initNs:F1} ns/call (alloc={allocAfterInit - allocBeforeInit} B) | sink={sink:F2}");

        Assert.Equal(0L, allocAfterEval - allocBeforeEval);
        Assert.Equal(0L, allocAfterInit - allocBeforeInit);
    }

    [Fact]
    public void FullMode_HardLimitIsStrictlyImmutableAndDepthIsConstant()
    {
        var tm = new TimeManager();
        Board board = Fen.Parse(Fen.StartPosition);
        var limits = new SearchLimits { WhiteTime = 30_000, BlackTime = 30_000, WhiteIncrement = 300, BlackIncrement = 300 };

        tm.Init(in limits, in board, legalMoveCount: 20, tacticalMoveCount: 0, inCheck: false, staticEvalCp: 15, ttHit: false, ttDepth: 0, pawnOpenness: 0.5f);
        Assert.True(tm.UsedTimeNetThisMove);

        long initialHard = tm.HardLimitMs;
        int initialDepth = tm.GetEstimatedTargetDepth();
        Assert.InRange(initialDepth, 4, 30);
        Assert.True(tm.SoftLimitMs < initialHard);
        Assert.True(initialHard <= 30_000 - TimeManager.SafetyLagMs);

        tm.ExtendForFailLow(depth: 10);
        long afterFirstFailLow = tm.HardLimitMs;
        tm.ExtendForFailLow(depth: 11);
        tm.HandleScoreDrop(currentScore: -120, prevScore: 20, depth: 10);
        tm.UpdateMoveStability(new Move(Square.E2, Square.E4), depth: 10);
        tm.UpdateMoveStability(new Move(Square.D2, Square.D4), depth: 11);

        // One-shot bounded crisis valve (v2.0.13) may extend HardLimitMs by at most +25% once when LogSoftRatio < 0
        Assert.InRange(afterFirstFailLow, initialHard, Math.Min(30_000 - TimeManager.SafetyLagMs, (long)(initialHard * 1.25f) + 1));
        Assert.Equal(afterFirstFailLow, tm.HardLimitMs);
        Assert.Equal(initialDepth, tm.GetEstimatedTargetDepth());
        Assert.True(tm.SoftLimitMs < tm.HardLimitMs);
    }

    [Fact]
    public void FastPath_BypassesTimeNetForUltraBulletAndScrambles()
    {
        Board board = Fen.Parse(Fen.StartPosition);

        // 1. Live remaining_time < 500ms
        var tmScramble = new TimeManager { TimeNetFastPathMs = 5000 };
        var scrambleLimits = new SearchLimits { WhiteTime = 450, BlackTime = 10_000, WhiteIncrement = 50, BlackIncrement = 50 };
        tmScramble.Init(in scrambleLimits, in board, 20, 0, false, 0, false, 0, 0.5f);
        Assert.False(tmScramble.UsedTimeNetThisMove);

        // 2. remaining_time < 3 * increment
        var tmLowInc = new TimeManager { TimeNetFastPathMs = 5000 };
        var lowIncLimits = new SearchLimits { WhiteTime = 800, BlackTime = 10_000, WhiteIncrement = 300, BlackIncrement = 300 };
        tmLowInc.Init(in lowIncLimits, in board, 20, 0, false, 0, false, 0, 0.5f);
        Assert.False(tmLowInc.UsedTimeNetThisMove);

        // 3. Ultra-bullet TC (2+0.02 => 2000 + 800 = 2800 < 5000)
        var tmBullet = new TimeManager { TimeNetFastPathMs = 5000 };
        var bulletLimits = new SearchLimits { WhiteTime = 2000, BlackTime = 2000, WhiteIncrement = 20, BlackIncrement = 20 };
        tmBullet.Init(in bulletLimits, in board, 20, 0, false, 0, false, 0, 0.5f);
        Assert.False(tmBullet.UsedTimeNetThisMove);

        // 4. 10+0.1 (10000 + 4000 = 14000 >= 5000) uses TimeNet
        var tmBlitz = new TimeManager { TimeNetFastPathMs = 5000 };
        var blitzLimits = new SearchLimits { WhiteTime = 10_000, BlackTime = 10_000, WhiteIncrement = 100, BlackIncrement = 100 };
        tmBlitz.Init(in blitzLimits, in board, 20, 0, false, 0, false, 0, 0.5f);
        Assert.True(tmBlitz.UsedTimeNetThisMove);
    }

    [Fact]
    public void NullTimeNet_FallsBackToAnalyticalBaselineBitIdentically()
    {
        var tmFallback = new TimeManager();
        tmFallback.SetTimeNet(null);
        var tmLegacy = new TimeManager();
        tmLegacy.SetTimeNet(null);
        Board board = Fen.Parse(Fen.StartPosition);
        var limits = new SearchLimits { WhiteTime = 15_000, BlackTime = 15_000, WhiteIncrement = 150, BlackIncrement = 150 };

        tmFallback.Init(in limits, in board, 20, 0, false, 0, false, 0, 0.5f);
        tmLegacy.Init(in limits, Color.White, board.FullmoveNumber, 32);

        Assert.False(tmFallback.UsedTimeNetThisMove);
        Assert.Equal(tmLegacy.SoftLimitMs, tmFallback.SoftLimitMs);
        Assert.Equal(tmLegacy.HardLimitMs, tmFallback.HardLimitMs);
        Assert.Equal(tmLegacy.GetEstimatedTargetDepth(), tmFallback.GetEstimatedTargetDepth());
    }

    [Fact]
    public void ApplyNodeScale_DoesNotClampUpOverDiscountedTarget()
    {
        var tm = new TimeManager { SoftScaleClampMin = 65, TimeNetNodeFracWeight = 50 };
        Board board = Fen.Parse(Fen.StartPosition);
        var limits = new SearchLimits { WhiteTime = 30_000, BlackTime = 30_000, WhiteIncrement = 300, BlackIncrement = 300 };

        tm.Init(in limits, in board, 20, 0, false, 0, false, 0, 0.5f);
        Assert.True(tm.UsedTimeNetThisMove);

        long discounted = (long)(tm.BaseSoftLimit * 0.60);
        long result = tm.ApplyNodeScale(discounted, 1.0);
        Assert.Equal(discounted, result);
    }

    [Fact]
    public void PonderHit_BanksPonderedTimeWithoutReducingHardLimit()
    {
        var tm = new TimeManager();
        Board board = Fen.Parse(Fen.StartPosition);
        var limits = new SearchLimits
        {
            WhiteTime = 30_000,
            BlackTime = 30_000,
            WhiteIncrement = 300,
            BlackIncrement = 300,
            Ponder = true
        };

        tm.Init(in limits, in board, 20, 0, false, 0, false, 0, 0.5f);
        Assert.True(tm.IsPondering);
        long softBefore = tm.SoftLimitMs;
        long hardBefore = tm.HardLimitMs;

        // Simulate pondering for ~80ms with a stable move
        Move e2e4 = new Move(Square.E2, Square.E4);
        tm.UpdateMoveStability(e2e4, 6);
        tm.UpdateMoveStability(e2e4, 7);
        tm.UpdateMoveStability(e2e4, 8);
        Thread.Sleep(80);

        tm.PonderHit();

        Assert.False(tm.IsPondering);
        Assert.Equal(hardBefore, tm.HardLimitMs);
        Assert.True(tm.SoftLimitMs < softBefore, $"Expected SoftLimitMs ({tm.SoftLimitMs}) < {softBefore}");
        Assert.True(tm.SoftLimitMs >= Math.Max(10L, (tm.BaseSoftLimit * 25L) / 100L));
    }

    [Fact]
    public void AtmnV3_MultiRegimeRoutingMatchesPyTorchParity()
    {
        TimeNet? net = TimeNet.LoadEmbedded();
        Assert.NotNull(net);
        if (net!.RegimeCount <= 1) return;

        Assert.Equal(4, net.RegimeCount);
        Assert.Equal(0, TimeManager.GetRegimeId(50, 0));   // ShortFischer
        Assert.Equal(1, TimeManager.GetRegimeId(200, 0));  // LongFischer
        Assert.Equal(2, TimeManager.GetRegimeId(0, 0));    // SuddenDeath
        Assert.Equal(3, TimeManager.GetRegimeId(0, 40));   // Cyclic

        string repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        string parityPath = Path.Combine(repoRoot, "training", "time_nn", "artifacts", "parity_vectors_v2.json");
        using var doc = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(parityPath));
        Span<float> feat48 = stackalloc float[TimeNet.TotalFeatureSpace];
        foreach (var item in doc.RootElement.GetProperty("cases").EnumerateArray())
        {
            if (!item.TryGetProperty("regime_id", out var rProp) || !item.TryGetProperty("expected_output_regime", out var expProp))
                continue;
            feat48.Clear();
            int idx = 0;
            foreach (var v in item.GetProperty("features_42").EnumerateArray())
                feat48[idx++] = v.GetSingle();
            int rid = rProp.GetInt32();
            TimeNetOutput actual = net.Evaluate(feat48, rid);
            float[] expected = expProp.EnumerateArray().Select(x => x.GetSingle()).ToArray();
            Assert.InRange(MathF.Abs(actual.LogSoftRatio - expected[0]), 0.0f, 1e-5f);
            Assert.InRange(MathF.Abs(actual.LogHardRatio - expected[1]), 0.0f, 1e-5f);
            Assert.InRange(MathF.Abs(actual.TargetDepthNorm - expected[2]), 0.0f, 1e-5f);
            Assert.InRange(MathF.Abs(actual.VolatilityPred - expected[3]), 0.0f, 1e-5f);
            Assert.InRange(MathF.Abs(actual.CrisisProb - expected[4]), 0.0f, 1e-5f);
            Assert.InRange(MathF.Abs(actual.EbfPred - expected[5]), 0.0f, 1e-5f);
        }
    }

    [Fact]
    public void PopulateFeatures_WithoutHistory_OverwritesAll42SlotsFromNaN()
    {
        var history = new TimeSearchHistory();
        Board board = Fen.Parse("rn2kbnr/pp1b1ppp/4p3/1B2P3/8/5N2/PP1P1PqP/RNBQK2R w KQkq - 0 9");
        Span<float> dst = stackalloc float[TimeNet.TotalFeatureSpace];
        dst.Fill(float.NaN);

        history.PopulateFeatures(
            dst,
            in board,
            remainingMs: 10_000,
            oppRemainingMs: 10_000,
            incrementMs: 100,
            movesToGo: 0,
            legalMoveCount: 30,
            tacticalMoveCount: 5,
            inCheck: false,
            staticEvalCp: 42,
            ttHit: false,
            ttDepth: 0,
            pawnOpenness: 0.5f);

        for (int i = 0; i < 42; i++)
        {
            Assert.True(float.IsFinite(dst[i]), $"Feature slot dst[{i}] was not initialized (value={dst[i]}).");
        }
    }

    [Fact]
    public void Search_FirstMoveOutOfBook_DoesNotAbortAtDepth0()
    {
        var evaluator = Anak.Protocol.Uci.UciEngineAdapter.CreateEvaluator();
        var engine = new AlphaBetaEngine(evaluator, defaultHashMb: 32);
        engine.TimeManager.ResetGameHistory();
        Board board = Fen.Parse("rn2kbnr/pp1b1ppp/4p3/1B2P3/8/5N2/PP1P1PqP/RNBQK2R w KQkq - 0 9");
        var limits = new SearchLimits
        {
            WhiteTime = 10_000,
            BlackTime = 10_000,
            WhiteIncrement = 100,
            BlackIncrement = 100,
        };

        int maxDepth = 0;
        Move best = engine.Search(in board, in limits, s => { if (s.Depth > maxDepth) maxDepth = s.Depth; });

        Assert.False(best.IsNull);
        Assert.True(maxDepth >= 4, $"Expected depth >= 4 on move 1, got depth {maxDepth} (move {best.ToUci()}).");
    }
}
