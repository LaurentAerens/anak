using System.Text.Json;
using Anak.Search;
using Xunit;

namespace Anak.Tests;

public sealed class PruneNetTests
{
    [Fact]
    public void EmbeddedPruneNet_LoadsAndMatchesPyTorchParity()
    {
        PruneNet? net = PruneNet.LoadEmbedded();
        Assert.NotNull(net);
        Assert.Equal(26, net.NumScalarFeatures);
        Assert.Equal(0, net.TapK);

        string parityPath = Path.GetFullPath(
            Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "training", "prune_nn", "artifacts", "prunenet_parity.json"));
        if (!File.Exists(parityPath))
        {
            return;
        }

        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(parityPath));
        JsonElement samples = doc.RootElement.GetProperty("samples");
        float[] f28 = new float[28];

        int count = 0;
        foreach (JsonElement sample in samples.EnumerateArray())
        {
            JsonElement featArr = sample.GetProperty("features_28");
            int idx = 0;
            foreach (JsonElement v in featArr.EnumerateArray())
            {
                f28[idx++] = v.GetSingle();
            }

            JsonElement logitsArr = sample.GetProperty("logits");
            float expected0 = logitsArr[0].GetSingle();
            float expected1 = logitsArr[1].GetSingle();

            PruneNetOutput actual = net.EvaluateFromFull28(f28);
            Assert.True(MathF.Abs(actual.LogitFailHigh - expected0) < 1e-4f,
                $"Sample {count} LogitFailHigh mismatch: {actual.LogitFailHigh} vs {expected0}");
            Assert.True(MathF.Abs(actual.LogitFailLow - expected1) < 1e-4f,
                $"Sample {count} LogitFailLow mismatch: {actual.LogitFailLow} vs {expected1}");
            count++;
        }

        Assert.Equal(32, count);
    }
}
