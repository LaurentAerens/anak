using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using Anak.Core;

namespace Anak.Search;

/// <summary>
/// Predictions returned by <see cref="PruneNet.Evaluate"/> for a high-depth non-PV node.
/// </summary>
public readonly record struct PruneNetOutput(float LogitFailHigh, float LogitFailLow)
{
    public float FailHighProb => 1.0f / (1.0f + MathF.Exp(-Math.Clamp(LogitFailHigh, -20.0f, 20.0f)));
    public float FailLowProb => 1.0f / (1.0f + MathF.Exp(-Math.Clamp(LogitFailLow, -20.0f, 20.0f)));
}

/// <summary>
/// Zero-allocation, NativeAOT-compatible, SIMD-accelerated depth-gated horizon-skipping pruning MLP.
/// Loads self-describing APRN v1 binary weights exported by training/prune_nn/export_and_eval_test.py.
/// </summary>
public sealed class PruneNet
{
    public const uint MagicValue = 0x4E525041; // "APRN" little-endian
    public const uint SupportedVersion = 1;
    public const uint FlagSCReLU = 1 << 0;
    public const uint FlagLinearSkip = 1 << 1;
    public const uint FlagNnueTap = 1 << 2;
    public const int FullFeatureCount = 28;
    public const int MaxSupportedFeatures = 64;
    public const int MaxSupportedLayers = 6;
    public const int MaxSupportedWidth = 128;
    public const string EmbeddedResourceName = "networks.prunenet.bin";

    private readonly int _numScalarFeatures;
    private readonly int _tapK;
    private readonly int _accDim;
    private readonly byte[] _featureIndices;
    private readonly int[] _layerSizes;
    private readonly float[][] _weights;
    private readonly float[][] _biases;
    private readonly float[][] _weightsTransposed;
    private readonly float[][] _biasesPadded;
    private readonly int[] _paddedOutDims;
    private readonly float[]? _skipWeights;
    private readonly float[]? _skipBiases;
    private readonly bool _useSCReLU;
    private readonly int _maxWidth;
    private readonly int _maxPaddedWidth;

    public int NumScalarFeatures => _numScalarFeatures;
    public int TapK => _tapK;
    public int AccDim => _accDim;
    public ReadOnlySpan<byte> FeatureIndices => _featureIndices;
    public ReadOnlySpan<int> LayerSizes => _layerSizes;

    private PruneNet(
        int numScalarFeatures,
        int tapK,
        int accDim,
        byte[] featureIndices,
        int[] layerSizes,
        float[][] weights,
        float[][] biases,
        bool useSCReLU,
        float[]? skipWeights,
        float[]? skipBiases)
    {
        _numScalarFeatures = numScalarFeatures;
        _tapK = tapK;
        _accDim = accDim;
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
        _maxPaddedWidth = (maxW + 15) & ~15;

        int numLayers = weights.Length;
        _weightsTransposed = new float[numLayers][];
        _biasesPadded = new float[numLayers][];
        _paddedOutDims = new int[numLayers];
        for (int l = 0; l < numLayers; l++)
        {
            int nIn = layerSizes[l];
            int nOut = layerSizes[l + 1];
            int padOut = (nOut + 15) & ~15;
            _paddedOutDims[l] = padOut;

            var wT = new float[nIn * padOut];
            float[] wSrc = weights[l];
            for (int o = 0; o < nOut; o++)
            {
                int rowOff = o * nIn;
                for (int i = 0; i < nIn; i++)
                {
                    wT[(i * padOut) + o] = wSrc[rowOff + i];
                }
            }
            _weightsTransposed[l] = wT;

            var bPad = new float[padOut];
            Array.Copy(biases[l], bPad, nOut);
            _biasesPadded[l] = bPad;
        }
    }

    public static PruneNet? LoadEmbedded()
    {
        using Stream? stream = typeof(PruneNet).Assembly.GetManifestResourceStream(EmbeddedResourceName);
        if (stream == null) return null;
        return Load(stream);
    }

    public static PruneNet LoadFromFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Load(fs);
    }

    public static PruneNet Load(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return Load(ms.GetBuffer().AsSpan(0, (int)ms.Length));
    }

    public static PruneNet Load(ReadOnlySpan<byte> data)
    {
        int offset = 0;
        if (data.Length < 28)
            throw new InvalidDataException("PruneNet binary is too small for APRN header.");

        uint magic = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset, 4));
        offset += 4;
        if (magic != MagicValue)
            throw new InvalidDataException($"Invalid PruneNet magic 0x{magic:X8}; expected 0x{MagicValue:X8} (APRN).");

        uint version = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset, 4));
        offset += 4;
        if (version != SupportedVersion)
            throw new InvalidDataException($"Unsupported PruneNet version {version}; expected {SupportedVersion}.");

        uint flags = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset, 4));
        offset += 4;
        bool useSCReLU = (flags & FlagSCReLU) != 0;
        bool hasLinearSkip = (flags & FlagLinearSkip) != 0;

        int numScalar = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset, 4));
        offset += 4;
        int tapK = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset, 4));
        offset += 4;
        int accDim = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset, 4));
        offset += 4;
        int numLayers = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset, 4));
        offset += 4;

        if (numScalar < 1 || numScalar > MaxSupportedFeatures)
            throw new InvalidDataException($"Invalid PruneNet numScalar={numScalar}.");
        if (tapK != 0)
            throw new NotSupportedException($"PruneNet NNUE tapK={tapK} is not enabled in scalar build.");
        if (numLayers < 1 || numLayers > MaxSupportedLayers)
            throw new InvalidDataException($"Invalid PruneNet numLayers={numLayers}.");

        if (offset + (numLayers + 1) * 4 + numScalar > data.Length)
            throw new InvalidDataException("PruneNet binary truncated in layer_sizes or feature map.");

        var layerSizes = new int[numLayers + 1];
        for (int i = 0; i <= numLayers; i++)
        {
            int sz = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset, 4));
            offset += 4;
            if (sz < 1 || sz > MaxSupportedWidth)
                throw new InvalidDataException($"Invalid PruneNet layer_sizes[{i}]={sz}.");
            layerSizes[i] = sz;
        }

        if (layerSizes[0] != numScalar + tapK)
            throw new InvalidDataException($"PruneNet layer_sizes[0]={layerSizes[0]} != {numScalar + tapK}.");
        if (layerSizes[numLayers] != 2)
            throw new InvalidDataException($"PruneNet output dim={layerSizes[numLayers]} != 2.");

        var featureIndices = new byte[numScalar];
        data.Slice(offset, numScalar).CopyTo(featureIndices);
        offset += numScalar;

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
                throw new InvalidDataException($"PruneNet binary truncated in layer {l}.");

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
            int swCount = nIn * 2;
            int swBytes = swCount * sizeof(float);
            int sbBytes = 2 * sizeof(float);
            if (offset + swBytes + sbBytes > data.Length)
                throw new InvalidDataException("PruneNet binary truncated in skip weights.");

            skipWeights = new float[swCount];
            skipBiases = new float[2];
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
                for (int i = 0; i < 2; i++, offset += 4)
                    skipBiases[i] = BinaryPrimitives.ReadSingleLittleEndian(data.Slice(offset, 4));
            }
        }

        if (offset != data.Length)
            throw new InvalidDataException($"PruneNet binary has {data.Length - offset} unexpected trailing bytes.");

        return new PruneNet(numScalar, tapK, accDim, featureIndices, layerSizes, weights, biases, useSCReLU, skipWeights, skipBiases);
    }

    /// <summary>
    /// Evaluates the PruneNet MLP on a packed input span matching <see cref="NumScalarFeatures"/>.
    /// Zero heap allocations; SIMD vectorized dot products.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public PruneNetOutput EvaluatePacked(ReadOnlySpan<float> input)
    {
        Span<float> bufA = stackalloc float[_maxPaddedWidth];
        Span<float> bufB = stackalloc float[_maxPaddedWidth];

        int inDim = _layerSizes[0];
        input.Slice(0, inDim).CopyTo(bufA);

        int numLayers = _weights.Length;
        for (int l = 0; l < numLayers; l++)
        {
            int nIn = _layerSizes[l];
            int nOut = _layerSizes[l + 1];
            bool isLast = l == numLayers - 1;

            Span<float> src = (l & 1) == 0 ? bufA : bufB;
            Span<float> dst = (l & 1) == 0 ? bufB : bufA;

            if (Avx512F.IsSupported && !isLast)
            {
                int padOut = _paddedOutDims[l];
                ref float srcRef = ref MemoryMarshal.GetReference(src);
                ref float dstRef = ref MemoryMarshal.GetReference(dst);
                ref float wTRef = ref MemoryMarshal.GetArrayDataReference(_weightsTransposed[l]);
                ref float bRef = ref MemoryMarshal.GetArrayDataReference(_biasesPadded[l]);
                Vector512<float> vZero = Vector512<float>.Zero;
                Vector512<float> vOne = Vector512.Create(1.0f);

                for (int o = 0; o < padOut; o += 16)
                {
                    Vector512<float> acc = Vector512.LoadUnsafe(ref bRef, (nuint)o);
                    for (int i = 0; i < nIn; i++)
                    {
                        Vector512<float> vIn = Vector512.Create(Unsafe.Add(ref srcRef, i));
                        Vector512<float> vW = Vector512.LoadUnsafe(ref wTRef, (nuint)((i * padOut) + o));
                        acc = Avx512F.FusedMultiplyAdd(vIn, vW, acc);
                    }

                    if (_useSCReLU)
                    {
                        Vector512<float> c = Vector512.Min(Vector512.Max(acc, vZero), vOne);
                        acc = c * c;
                    }
                    else
                    {
                        acc = Vector512.Max(acc, vZero);
                    }

                    acc.StoreUnsafe(ref dstRef, (nuint)o);
                }
            }
            else if (Avx.IsSupported && Fma.IsSupported && !isLast)
            {
                int padOut = _paddedOutDims[l];
                ref float srcRef = ref MemoryMarshal.GetReference(src);
                ref float dstRef = ref MemoryMarshal.GetReference(dst);
                ref float wTRef = ref MemoryMarshal.GetArrayDataReference(_weightsTransposed[l]);
                ref float bRef = ref MemoryMarshal.GetArrayDataReference(_biasesPadded[l]);
                Vector256<float> vZero = Vector256<float>.Zero;
                Vector256<float> vOne = Vector256.Create(1.0f);

                for (int o = 0; o < padOut; o += 8)
                {
                    Vector256<float> acc = Vector256.LoadUnsafe(ref bRef, (nuint)o);
                    for (int i = 0; i < nIn; i++)
                    {
                        Vector256<float> vIn = Vector256.Create(Unsafe.Add(ref srcRef, i));
                        Vector256<float> vW = Vector256.LoadUnsafe(ref wTRef, (nuint)((i * padOut) + o));
                        acc = Fma.MultiplyAdd(vIn, vW, acc);
                    }

                    if (_useSCReLU)
                    {
                        Vector256<float> c = Vector256.Min(Vector256.Max(acc, vZero), vOne);
                        acc = c * c;
                    }
                    else
                    {
                        acc = Vector256.Max(acc, vZero);
                    }

                    acc.StoreUnsafe(ref dstRef, (nuint)o);
                }
            }
            else
            {
                float[] w = _weights[l];
                float[] b = _biases[l];
                for (int o = 0; o < nOut; o++)
                {
                    float acc = b[o] + DotSimd(src.Slice(0, nIn), w.AsSpan(o * nIn, nIn));
                    if (!isLast)
                    {
                        if (_useSCReLU)
                        {
                            float c = Math.Clamp(acc, 0.0f, 1.0f);
                            acc = c * c;
                        }
                        else
                        {
                            acc = acc > 0.0f ? acc : 0.0f;
                        }
                    }
                    dst[o] = acc;
                }
            }
        }

        Span<float> finalBuf = (numLayers & 1) == 0 ? bufA : bufB;
        float out0 = finalBuf[0];
        float out1 = finalBuf[1];

        if (_skipWeights != null && _skipBiases != null)
        {
            out0 += _skipBiases[0] + DotSimd(input.Slice(0, inDim), _skipWeights.AsSpan(0, inDim));
            out1 += _skipBiases[1] + DotSimd(input.Slice(0, inDim), _skipWeights.AsSpan(inDim, inDim));
        }

        return new PruneNetOutput(out0, out1);
    }

    /// <summary>
    /// Evaluates the PruneNet MLP from a full 28-element feature vector using the model's feature index map.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public PruneNetOutput EvaluateFromFull28(ReadOnlySpan<float> full28)
    {
        Span<float> packed = stackalloc float[_numScalarFeatures];
        byte[] map = _featureIndices;
        for (int i = 0; i < map.Length; i++)
        {
            packed[i] = full28[map[i]];
        }
        return EvaluatePacked(packed);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float DotSimd(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        int n = a.Length;
        int i = 0;
        float sum = 0.0f;
        int vecLen = Vector<float>.Count;
        if (Vector.IsHardwareAccelerated && n >= vecLen)
        {
            Vector<float> vSum = Vector<float>.Zero;
            int limit = n - vecLen;
            for (; i <= limit; i += vecLen)
            {
                vSum += new Vector<float>(a.Slice(i, vecLen)) * new Vector<float>(b.Slice(i, vecLen));
            }
            sum = Vector.Sum(vSum);
        }
        for (; i < n; i++)
        {
            sum += a[i] * b[i];
        }
        return sum;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int ComputeNonPawnMaterial(in Board board, Color side)
    {
        ulong sideMask = side == Color.White ? board.White : board.Black;
        int n = BitOperations.PopCount(sideMask & board.Knights);
        int b = BitOperations.PopCount(sideMask & board.Bishops);
        int r = BitOperations.PopCount(sideMask & board.Rooks);
        int q = BitOperations.PopCount(sideMask & board.Queens);
        return (n * 3) + (b * 3) + (r * 5) + (q * 9);
    }
}
