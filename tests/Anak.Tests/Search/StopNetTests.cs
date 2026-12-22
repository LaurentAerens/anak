using System.Text.Json;
using Anak.Search;
using Xunit;

namespace Anak.Tests.Search;

public sealed class StopNetTests
{
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Anak.sln")))
        {
            dir = dir.Parent;
        }
        return dir?.FullName ?? throw new InvalidOperationException("Could not locate Anak.sln repo root.");
    }

    [Fact]
    public void LoadEmbedded_SucceedsAndMatchesHeader()
    {
        StopNet? net = StopNet.LoadEmbedded();
        Assert.NotNull(net);
        Assert.Equal(StopNet.FeatureCount, net!.LayerSizes[0]);
        Assert.Equal(2, net.LayerSizes[^1]);
    }

    [Fact]
    public void Evaluate_MatchesPyTorchParityVectorsWithin1e5()
    {
        string parityPath = Path.Combine(FindRepoRoot(), "training", "time_nn", "artifacts", "stopnet_parity.json");
        if (!File.Exists(parityPath)) return;

        StopNet? net = StopNet.LoadEmbedded();
        Assert.NotNull(net);

        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(parityPath));
        Span<float> feat = stackalloc float[StopNet.FeatureCount];
        int checkedCount = 0;

        foreach (JsonElement item in doc.RootElement.GetProperty("cases").EnumerateArray())
        {
            int idx = 0;
            foreach (JsonElement v in item.GetProperty("features_18").EnumerateArray())
            {
                feat[idx++] = v.GetSingle();
            }

            JsonElement exp = item.GetProperty("expected_output");
            StopNetOutput actual = net!.Evaluate(feat);
            Assert.InRange(MathF.Abs(actual.LogitChange - exp[0].GetSingle()), 0f, 1e-5f);
            Assert.InRange(MathF.Abs(actual.LogNextIterRatio - exp[1].GetSingle()), 0f, 1e-5f);
            checkedCount++;
        }

        Assert.Equal(10, checkedCount);
    }

    [Fact]
    public void Evaluate_ZeroHeapAllocations()
    {
        StopNet? net = StopNet.LoadEmbedded();
        Assert.NotNull(net);

        Span<float> feat = stackalloc float[StopNet.FeatureCount];
        for (int i = 0; i < feat.Length; i++) feat[i] = 0.25f;

        for (int i = 0; i < 100; i++) net!.Evaluate(feat);

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++) net!.Evaluate(feat);
        long after = GC.GetAllocatedBytesForCurrentThread();

        Assert.Equal(0L, after - before);
    }
}
