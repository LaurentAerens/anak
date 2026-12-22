#if TIME_TELEMETRY
using System.Runtime.InteropServices;
using Anak.Core;
using Anak.Search;
using Xunit;

namespace Anak.Tests.Search;

public sealed class TimeTelemetryTests
{
    [Fact]
    public unsafe void RecordLayout_IsExact160BytesWithExpectedOffsets()
    {
        Assert.Equal(TimeTelemetryRecord.ExpectedByteSize, sizeof(TimeTelemetryRecord));
        Assert.Equal(160, Marshal.SizeOf<TimeTelemetryRecord>());
        Assert.Equal(0, (int)Marshal.OffsetOf<TimeTelemetryRecord>(nameof(TimeTelemetryRecord.RemainingTimeMs)));
        Assert.Equal(4, (int)Marshal.OffsetOf<TimeTelemetryRecord>(nameof(TimeTelemetryRecord.IncrementMs)));
        Assert.Equal(6, (int)Marshal.OffsetOf<TimeTelemetryRecord>(nameof(TimeTelemetryRecord.MovesToGo)));
        Assert.Equal(8, (int)Marshal.OffsetOf<TimeTelemetryRecord>(nameof(TimeTelemetryRecord.LegacySoftLimitMs)));
        Assert.Equal(12, (int)Marshal.OffsetOf<TimeTelemetryRecord>(nameof(TimeTelemetryRecord.LegacyHardLimitMs)));
        Assert.Equal(16, (int)Marshal.OffsetOf<TimeTelemetryRecord>(nameof(TimeTelemetryRecord.ActualTimeSpentMs)));
        Assert.Equal(20, (int)Marshal.OffsetOf<TimeTelemetryRecord>(nameof(TimeTelemetryRecord.BestMoveNodeFraction)));
        Assert.Equal(24, (int)Marshal.OffsetOf<TimeTelemetryRecord>(nameof(TimeTelemetryRecord.RootEvalCp)));
        Assert.Equal(26, (int)Marshal.OffsetOf<TimeTelemetryRecord>(nameof(TimeTelemetryRecord.EvalDeltaFromPrev)));
        Assert.Equal(28, (int)Marshal.OffsetOf<TimeTelemetryRecord>(nameof(TimeTelemetryRecord.ActualCompletedDepth)));
        Assert.Equal(29, (int)Marshal.OffsetOf<TimeTelemetryRecord>(nameof(TimeTelemetryRecord.BestMoveChanges)));
        Assert.Equal(30, (int)Marshal.OffsetOf<TimeTelemetryRecord>(nameof(TimeTelemetryRecord.GameResult)));
        Assert.Equal(31, (int)Marshal.OffsetOf<TimeTelemetryRecord>(nameof(TimeTelemetryRecord.Flags)));
        Assert.Equal(32, (int)Marshal.OffsetOf<TimeTelemetryRecord>(nameof(TimeTelemetryRecord.Features)));
        Assert.Equal(TimeTelemetryRecord.FeatureCount, TimeTelemetryRecord.FeatureNames.Length);
    }

    [Fact]
    public void History_ColdStartDefaults_MatchSpecification()
    {
        var history = new TimeSearchHistory();
        Board board = Fen.Parse(Fen.StartPosition);
        Span<float> features = stackalloc float[TimeTelemetryRecord.FeatureCount];
        history.PopulateFeatures(features, in board, 10_000, 10_000, 100, 0, 20, 0, false, 0, false, 0, 0.5f);

        Assert.Equal(0.40f, features[20], precision: 3);
        Assert.Equal(0.333f, features[21], precision: 3);
        Assert.Equal(0.50f, features[22], precision: 3);
        Assert.Equal(0.0f, features[23], precision: 3);
        Assert.Equal(0.65f, features[24], precision: 3);
        Assert.Equal(0.0f, features[25], precision: 3);
        Assert.Equal(0.0f, features[26], precision: 3);
        Assert.Equal(0.15f, features[27], precision: 3);
        Assert.Equal(0.0f, features[28], precision: 3);
        Assert.Equal(0.0f, features[29], precision: 3);
        Assert.Equal(0.0f, features[30], precision: 3);
        Assert.Equal(0.0f, features[31], precision: 3);
    }

    [Fact]
    public void Logger_ConcurrentWritesAndFlush_ProducesExactMultipleOf160Bytes()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"anak_tt_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string shardPath;
            using (var logger = new TimeTelemetryLogger(Path.Combine(tempDir, "tc5"), jitterPct: 40, seed: 42))
            {
                shardPath = logger.ShardPath;
                Parallel.For(0, 8, worker =>
                {
                    for (int i = 0; i < 50; i++)
                    {
                        TimeTelemetryRecord rec = default;
                        rec.RemainingTimeMs = 5000 + worker * 100 + i;
                        rec.LegacySoftLimitMs = 200;
                        rec.ActualCompletedDepth = 10;
                        logger.WriteRecord(in rec);
                    }
                });
                logger.Flush();
                Assert.Equal(400, logger.RecordsWritten);
            }

            long fileLen = new FileInfo(shardPath).Length;
            Assert.Equal(400L * TimeTelemetryRecord.ExpectedByteSize, fileLen);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void TimeManager_ApplySoftLimitJitter_StaysWithinBounds()
    {
        var tm = new TimeManager();
        var limits = new SearchLimits { WhiteTime = 10_000, WhiteIncrement = 100 };
        tm.Init(in limits, Color.White, fullmoveNumber: 10, pieceCount: 28);

        long baseSoft = tm.BaseSoftLimitMs;
        long initHard = tm.InitialHardLimitMs;
        Assert.True(baseSoft > 0);
        Assert.True(initHard >= baseSoft);

        tm.ApplySoftLimitJitter(1.40f);
        Assert.True(tm.SoftLimitMs >= baseSoft);
        Assert.True(tm.SoftLimitMs < 10_000);
    }
}
#endif
