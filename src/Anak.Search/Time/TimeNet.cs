using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Anak.Search;

/// <summary>
/// Predictions returned by <see cref="TimeNet.Evaluate"/> for a single root search.
/// V1 models populate the first 3 heads; v2 6-head models also populate volatility, crisis probability, and EBF.
/// </summary>
public readonly record struct TimeNetOutput(
    float LogSoftRatio,
    float LogHardRatio,
    float TargetDepthNorm,
    float VolatilityPred = 0.0f,
    float CrisisProb = 0.0f,
    float EbfPred = 0.0f);

/// <summary>
/// Zero-allocation, NativeAOT-compatible root-level Time Management MLP evaluator.
/// Supports ATMN v1 (ClippedReLU, 3 or 6 heads) and v2 (optional SCReLU + LinearSkip residual).
/// </summary>
public sealed class TimeNet
{
    public const uint MagicValue = 0x4E4D5441; // "ATMN" little-endian
    public const uint SupportedVersion = 1;
    public const uint SupportedVersionV2 = 2;
    public const uint FlagSCReLU = 1 << 0;
    public const uint FlagLinearSkip = 1 << 1;
    public const int TotalFeatureSpace = 48;
    public const int MaxSupportedLayers = 6;
    public const int MaxSupportedWidth = 256;
    public const string EmbeddedResourceName = "networks.timenet.bin";

    private readonly int[] _featureIndices;
    private readonly int[] _layerSizes;
    private readonly float[][] _weights;
    private readonly float[][] _biases;
    private readonly float[]? _skipWeights;
    private readonly float[]? _skipBiases;
    private readonly bool _useSCReLU;
    private readonly int _maxWidth;

    public ReadOnlySpan<int> FeatureIndices => _featureIndices;
    public ReadOnlySpan<int> LayerSizes => _layerSizes;
    public int InputFeatureCount => _featureIndices.Length;
    public int LayerCount => _weights.Length;
    public int OutputCount => _layerSizes[^1];
    public bool UsesSCReLU => _useSCReLU;
    public bool HasLinearSkip => _skipWeights != null;

    private TimeNet(int[] featureIndices, int[] layerSizes, float[][] weights, float[][] biases, bool useSCReLU, float[]? skipWeights, float[]? skipBiases)
    {
        _featureIndices = featureIndices;
        _layerSizes = layerSizes;
        _weights = weights;
        _biases = biases;
        _useSCReLU = useSCReLU;
        _skipWeights = skipWeights;
        _skipBiases = skipBiases;

        int maxW = 0;
        for (int i = 0; i < layerSizes.Length; i++)
        {
            if (layerSizes[i] > maxW) maxW = layerSizes[i];
        }
        _maxWidth = maxW;
    }

    /// <summary>
    /// Loads the default embedded timenet.bin resource (NativeAOT-compatible). Returns null if not embedded.
    /// </summary>
    public static TimeNet? LoadEmbedded()
    {
        using Stream? stream = typeof(TimeNet).Assembly.GetManifestResourceStream(EmbeddedResourceName);
        if (stream == null) return null;
        return Load(stream);
    }

    public static TimeNet LoadFromFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Load(fs);
    }

    public static TimeNet Load(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return Load(ms.GetBuffer().AsSpan(0, (int)ms.Length));
    }

    public static TimeNet Load(ReadOnlySpan<byte> data)
    {
        int offset = 0;
        if (data.Length < 12)
            throw new InvalidDataException("TimeNet binary is too small for ATMN header.");

        uint magic = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset, 4));
        offset += 4;
        if (magic != MagicValue)
            throw new InvalidDataException($"Invalid TimeNet magic 0x{magic:X8}; expected 0x{MagicValue:X8} (ATMN).");

        uint version = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset, 4));
        offset += 4;
        if (version != SupportedVersion && version != SupportedVersionV2)
            throw new InvalidDataException($"Unsupported TimeNet version {version}; expected {SupportedVersion} or {SupportedVersionV2}.");

        uint flags = 0;
        if (version == SupportedVersionV2)
        {
            if (offset + 4 > data.Length)
                throw new InvalidDataException("TimeNet v2 binary truncated in flags.");
            flags = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset, 4));
            offset += 4;
        }
        bool useSCReLU = (flags & FlagSCReLU) != 0;
        bool hasLinearSkip = (flags & FlagLinearSkip) != 0;

        uint numFeaturesU = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset, 4));
        offset += 4;
        if (numFeaturesU < 1 || numFeaturesU > TotalFeatureSpace)
            throw new InvalidDataException($"Invalid TimeNet num_features={numFeaturesU}.");
        int numFeatures = (int)numFeaturesU;

        if (offset + numFeatures * 4 + 4 > data.Length)
            throw new InvalidDataException("TimeNet binary truncated in feature_indices.");

        var featureIndices = new int[numFeatures];
        for (int i = 0; i < numFeatures; i++)
        {
            uint idx = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset, 4));
            offset += 4;
            if (idx >= TotalFeatureSpace)
                throw new InvalidDataException($"TimeNet feature_indices[{i}]={idx} out of range [0..{TotalFeatureSpace - 1}].");
            featureIndices[i] = (int)idx;
        }

        uint numLayersU = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset, 4));
        offset += 4;
        if (numLayersU < 1 || numLayersU > MaxSupportedLayers)
            throw new InvalidDataException($"Invalid TimeNet num_layers={numLayersU}.");
        int numLayers = (int)numLayersU;

        if (offset + (numLayers + 1) * 4 > data.Length)
            throw new InvalidDataException("TimeNet binary truncated in layer_sizes.");

        var layerSizes = new int[numLayers + 1];
        for (int i = 0; i <= numLayers; i++)
        {
            uint sz = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset, 4));
            offset += 4;
            if (sz < 1 || sz > MaxSupportedWidth)
                throw new InvalidDataException($"Invalid TimeNet layer_sizes[{i}]={sz} (max {MaxSupportedWidth}).");
            layerSizes[i] = (int)sz;
        }

        if (layerSizes[0] != numFeatures)
            throw new InvalidDataException($"TimeNet layer_sizes[0]={layerSizes[0]} != num_features={numFeatures}.");
        int outDim = layerSizes[numLayers];
        if (outDim != 3 && outDim != 6)
            throw new InvalidDataException($"TimeNet output dimension={outDim}; expected 3 or 6.");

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
                throw new InvalidDataException($"TimeNet binary truncated in layer {l} weights/biases.");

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

        float[]? skipWeights = null;
        float[]? skipBiases = null;
        if (hasLinearSkip)
        {
            int nIn = layerSizes[0];
            int nOut = layerSizes[numLayers];
            int swCount = nIn * nOut;
            int swBytes = swCount * sizeof(float);
            int sbBytes = nOut * sizeof(float);
            if (offset + swBytes + sbBytes > data.Length)
                throw new InvalidDataException("TimeNet v2 binary truncated in linear skip weights/biases.");
            skipWeights = new float[swCount];
            skipBiases = new float[nOut];
            if (BitConverter.IsLittleEndian)
            {
                MemoryMarshal.Cast<byte, float>(data.Slice(offset, swBytes)).CopyTo(skipWeights);
                offset += swBytes;
                MemoryMarshal.Cast<byte, float>(data.Slice(offset, sbBytes)).CopyTo(skipBiases);
                offset += sbBytes;
            }
            else
            {
                for (int i = 0; i < swCount; i++, offset += 4)
                    skipWeights[i] = BinaryPrimitives.ReadSingleLittleEndian(data.Slice(offset, 4));
                for (int i = 0; i < nOut; i++, offset += 4)
                    skipBiases[i] = BinaryPrimitives.ReadSingleLittleEndian(data.Slice(offset, 4));
            }
        }

        if (offset != data.Length)
            throw new InvalidDataException($"TimeNet binary has {data.Length - offset} unexpected trailing bytes.");

        return new TimeNet(featureIndices, layerSizes, weights, biases, useSCReLU, skipWeights, skipBiases);
    }

    /// <summary>
    /// Zero-allocation SIMD forward pass using stackalloc ping-pong buffers and ClippedReLU(0, 1).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public TimeNetOutput Evaluate(ReadOnlySpan<float> allFeatures)
    {
        if (allFeatures.Length < TotalFeatureSpace)
            throw new ArgumentException($"Expected at least {TotalFeatureSpace} features.", nameof(allFeatures));

        Span<float> bufA = stackalloc float[_maxWidth];
        Span<float> bufB = stackalloc float[_maxWidth];
        Span<float> inputBuf = stackalloc float[_skipWeights != null ? _featureIndices.Length : 0];

        // Gather active features
        int[] indices = _featureIndices;
        for (int i = 0; i < indices.Length; i++)
        {
            float v = allFeatures[indices[i]];
            bufA[i] = v;
            if (_skipWeights != null) inputBuf[i] = v;
        }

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
                    if (_useSCReLU) sum *= sum;
                }

                dst[o] = sum;
            }

            useAAsInput = !useAAsInput;
        }

        Span<float> finalOut = useAAsInput ? bufA : bufB;
        int outDim = _layerSizes[^1];
        if (_skipWeights != null && _skipBiases != null)
        {
            int nIn = indices.Length;
            for (int o = 0; o < outDim; o++)
            {
                float s = _skipBiases[o];
                int row = o * nIn;
                for (int i = 0; i < nIn; i++)
                {
                    s += inputBuf[i] * _skipWeights[row + i];
                }
                finalOut[o] += s;
            }
        }

        return outDim >= 6
            ? new TimeNetOutput(finalOut[0], finalOut[1], finalOut[2], finalOut[3], finalOut[4], finalOut[5])
            : new TimeNetOutput(finalOut[0], finalOut[1], finalOut[2]);
    }
}
