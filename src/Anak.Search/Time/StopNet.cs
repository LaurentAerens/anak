using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Anak.Search;

/// <summary>
/// Predictions returned by <see cref="StopNet.Evaluate"/> after a completed iterative-deepening ply.
/// </summary>
public readonly record struct StopNetOutput(float LogitChange, float LogNextIterRatio)
{
    public float ChangeProbability => 1.0f / (1.0f + MathF.Exp(-Math.Clamp(LogitChange, -20.0f, 20.0f)));
}

/// <summary>
/// Zero-allocation, NativeAOT-compatible Stage-2 per-iteration Value-of-Information stopping MLP.
/// Loads self-describing ASPN binary weights exported by training/time_nn/train_stopnet.py.
/// </summary>
public sealed class StopNet
{
    public const uint MagicValue = 0x4E505341; // "ASPN" little-endian
    public const uint SupportedVersion = 1;
    public const int FeatureCount = 18;
    public const int MaxSupportedLayers = 6;
    public const int MaxSupportedWidth = 128;
    public const string EmbeddedResourceName = "networks.stopnet.bin";

    private readonly int[] _layerSizes;
    private readonly float[][] _weights;
    private readonly float[][] _biases;
    private readonly int _maxWidth;

    public ReadOnlySpan<int> LayerSizes => _layerSizes;
    public int LayerCount => _weights.Length;

    private StopNet(int[] layerSizes, float[][] weights, float[][] biases)
    {
        _layerSizes = layerSizes;
        _weights = weights;
        _biases = biases;

        int maxW = 0;
        for (int i = 0; i < layerSizes.Length; i++)
        {
            if (layerSizes[i] > maxW) maxW = layerSizes[i];
        }
        _maxWidth = maxW;
    }

    public static StopNet? LoadEmbedded()
    {
        using Stream? stream = typeof(StopNet).Assembly.GetManifestResourceStream(EmbeddedResourceName);
        if (stream == null) return null;
        return Load(stream);
    }

    public static StopNet LoadFromFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Load(fs);
    }

    public static StopNet Load(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return Load(ms.GetBuffer().AsSpan(0, (int)ms.Length));
    }

    public static StopNet Load(ReadOnlySpan<byte> data)
    {
        int offset = 0;
        if (data.Length < 16)
            throw new InvalidDataException("StopNet binary is too small for ASPN header.");

        uint magic = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset, 4));
        offset += 4;
        if (magic != MagicValue)
            throw new InvalidDataException($"Invalid StopNet magic 0x{magic:X8}; expected 0x{MagicValue:X8} (ASPN).");

        uint version = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset, 4));
        offset += 4;
        if (version != SupportedVersion)
            throw new InvalidDataException($"Unsupported StopNet version {version}; expected {SupportedVersion}.");

        uint numFeaturesU = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset, 4));
        offset += 4;
        if (numFeaturesU != FeatureCount)
            throw new InvalidDataException($"Invalid StopNet num_features={numFeaturesU}; expected {FeatureCount}.");

        uint numLayersU = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset, 4));
        offset += 4;
        if (numLayersU < 1 || numLayersU > MaxSupportedLayers)
            throw new InvalidDataException($"Invalid StopNet num_layers={numLayersU}.");
        int numLayers = (int)numLayersU;

        if (offset + (numLayers + 1) * 4 > data.Length)
            throw new InvalidDataException("StopNet binary truncated in layer_sizes.");

        var layerSizes = new int[numLayers + 1];
        for (int i = 0; i <= numLayers; i++)
        {
            uint sz = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset, 4));
            offset += 4;
            if (sz < 1 || sz > MaxSupportedWidth)
                throw new InvalidDataException($"Invalid StopNet layer_sizes[{i}]={sz} (max {MaxSupportedWidth}).");
            layerSizes[i] = (int)sz;
        }

        if (layerSizes[0] != FeatureCount)
            throw new InvalidDataException($"StopNet layer_sizes[0]={layerSizes[0]} != {FeatureCount}.");
        if (layerSizes[numLayers] != 2)
            throw new InvalidDataException($"StopNet output dimension={layerSizes[numLayers]} != 2.");

        var weights = new float[numLayers][];
        var biases = new float[numLayers][];

        for (int l = 0; l < numLayers; l++)
        {
            int nIn = layerSizes[l];
            int nOut = layerSizes[l + 1];
            int wCount = nIn * nOut;
            int wBytes = wCount * sizeof(float);
            int bBytes = nOut * sizeof(float);

            if (offset + wBytes + bBytes > data.Length)
                throw new InvalidDataException($"StopNet binary truncated in layer {l} weights/biases.");

            var w = new float[wCount];
            var b = new float[nOut];

            if (BitConverter.IsLittleEndian)
            {
                MemoryMarshal.Cast<byte, float>(data.Slice(offset, wBytes)).CopyTo(w);
                offset += wBytes;
                MemoryMarshal.Cast<byte, float>(data.Slice(offset, bBytes)).CopyTo(b);
                offset += bBytes;
            }
            else
            {
                for (int i = 0; i < wCount; i++, offset += 4)
                    w[i] = BinaryPrimitives.ReadSingleLittleEndian(data.Slice(offset, 4));
                for (int i = 0; i < nOut; i++, offset += 4)
                    b[i] = BinaryPrimitives.ReadSingleLittleEndian(data.Slice(offset, 4));
            }

            weights[l] = w;
            biases[l] = b;
        }

        if (offset != data.Length)
            throw new InvalidDataException($"StopNet binary has {data.Length - offset} unexpected trailing bytes.");

        return new StopNet(layerSizes, weights, biases);
    }

    /// <summary>
    /// Populates the 18 live per-iteration features shared identically between STOP_TELEMETRY datagen and inference.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void PopulateFeatures(
        Span<float> dst,
        float stage1LogSoftRatio,
        int currentDepth,
        int expectedDepth,
        long elapsedMs,
        long baseSoftMs,
        long hardLimitMs,
        long lastIterMs,
        long prevIterMs,
        ulong iterNodes,
        ulong prevIterNodes,
        int stableMoveDepths,
        int bestMoveChanges,
        double bestMoveNodeFrac,
        double normEntropy,
        int scoreCp,
        int prevIterScoreCp,
        int rootStaticEvalCp,
        bool hadFailLow,
        bool hadFailHigh)
    {
        dst[0] = Math.Clamp(stage1LogSoftRatio, -1.5f, 1.5f);
        dst[1] = currentDepth / 30.0f;
        dst[2] = Math.Clamp((currentDepth - expectedDepth) / 10.0f, -2.0f, 2.0f);
        dst[3] = Math.Clamp(MathF.Log(1.0f + Math.Max(0L, elapsedMs) / Math.Max(1.0f, baseSoftMs)), 0.0f, 3.0f);
        dst[4] = Math.Clamp(Math.Max(0L, elapsedMs) / Math.Max(1.0f, hardLimitMs), 0.0f, 1.5f);
        dst[5] = Math.Clamp(MathF.Log(1.0f + Math.Max(0L, lastIterMs) / Math.Max(1.0f, hardLimitMs - elapsedMs)), 0.0f, 4.0f);
        dst[6] = Math.Clamp(MathF.Log(Math.Max(1.0f, lastIterMs) / Math.Max(1.0f, prevIterMs)), -2.0f, 3.0f);
        dst[7] = Math.Clamp(MathF.Log(Math.Max(1.0f, iterNodes) / Math.Max(1.0f, prevIterNodes)), -2.0f, 3.0f);
        dst[8] = Math.Clamp(stableMoveDepths / 10.0f, 0.0f, 2.0f);
        dst[9] = Math.Clamp(bestMoveChanges / 5.0f, 0.0f, 2.0f);
        dst[10] = Math.Clamp((float)bestMoveNodeFrac, 0.0f, 1.0f);
        dst[11] = Math.Clamp((float)normEntropy, 0.0f, 1.0f);
        float sNorm = MathF.Tanh(Math.Clamp(scoreCp, -2000, 2000) / 400.0f);
        dst[12] = sNorm;
        dst[13] = MathF.Abs(sNorm);
        dst[14] = MathF.Tanh(Math.Clamp(scoreCp - prevIterScoreCp, -2000, 2000) / 100.0f);
        dst[15] = MathF.Tanh(Math.Clamp(scoreCp - rootStaticEvalCp, -2000, 2000) / 150.0f);
        dst[16] = hadFailLow ? 1.0f : 0.0f;
        dst[17] = hadFailHigh ? 1.0f : 0.0f;
    }

    /// <summary>
    /// Zero-allocation SIMD forward pass using stackalloc ping-pong buffers and ClippedReLU(0, 1).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public StopNetOutput Evaluate(ReadOnlySpan<float> features)
    {
        if (features.Length < FeatureCount)
            throw new ArgumentException($"Expected at least {FeatureCount} features.", nameof(features));

        Span<float> bufA = stackalloc float[_maxWidth];
        Span<float> bufB = stackalloc float[_maxWidth];
        features.Slice(0, FeatureCount).CopyTo(bufA);

        int numLayers = _weights.Length;
        bool useAAsInput = true;
        int vecSize = Vector<float>.Count;

        for (int l = 0; l < numLayers; l++)
        {
            int nIn = _layerSizes[l];
            int nOut = _layerSizes[l + 1];
            float[] w = _weights[l];
            float[] b = _biases[l];
            bool applyActivation = l < numLayers - 1;

            Span<float> src = useAAsInput ? bufA : bufB;
            Span<float> dst = useAAsInput ? bufB : bufA;

            ref float srcRef = ref MemoryMarshal.GetReference(src);
            ref float wRef = ref MemoryMarshal.GetArrayDataReference(w);

            for (int o = 0; o < nOut; o++)
            {
                int rowOffset = o * nIn;
                float sum = b[o];
                int i = 0;

                if (Vector.IsHardwareAccelerated && nIn >= vecSize)
                {
                    Vector<float> acc = Vector<float>.Zero;
                    int limit = nIn - vecSize;
                    for (; i <= limit; i += vecSize)
                    {
                        var vSrc = Unsafe.ReadUnaligned<Vector<float>>(ref Unsafe.As<float, byte>(ref Unsafe.Add(ref srcRef, i)));
                        var vW = Unsafe.ReadUnaligned<Vector<float>>(ref Unsafe.As<float, byte>(ref Unsafe.Add(ref wRef, rowOffset + i)));
                        acc += vSrc * vW;
                    }
                    sum += Vector.Sum(acc);
                }

                for (; i < nIn; i++)
                {
                    sum += Unsafe.Add(ref srcRef, i) * Unsafe.Add(ref wRef, rowOffset + i);
                }

                if (applyActivation)
                {
                    if (sum < 0.0f) sum = 0.0f;
                    else if (sum > 1.0f) sum = 1.0f;
                }

                dst[o] = sum;
            }

            useAAsInput = !useAAsInput;
        }

        Span<float> finalOut = useAAsInput ? bufA : bufB;
        return new StopNetOutput(finalOut[0], finalOut[1]);
    }
}
