#if PRUNE_TELEMETRY
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Anak.Core;

namespace Anak.Search;

/// <summary>
/// Fixed-size 200-byte packed binary record for Stage 1 PruneNet telemetry.
/// Captures entry-time search/board features + full bitboards (for exact HalfKP NNUE accumulator
/// reconstruction in Python) alongside exit-time ground-truth outcomes and subtree node counts.
/// Layout must match training/prune_nn/dataset.py RECORD_DTYPE byte-for-byte.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public unsafe struct PruneTelemetryRecord
{
    public const int FeatureCount = 28;
    public const int ExpectedByteSize = 200;

    // Full board bitboards for exact HalfKP NNUE accumulator reconstruction (64 bytes: 0..63)
    public ulong White;
    public ulong Black;
    public ulong Pawns;
    public ulong Knights;
    public ulong Bishops;
    public ulong Rooks;
    public ulong Queens;
    public ulong Kings;

    // Metadata & exit ground-truth labels (24 bytes: 64..87)
    public byte SideToMove;      // 64 (0=White, 1=Black)
    public byte Depth;           // 65
    public byte Ply;             // 66
    public byte CutNode;         // 67 (0 or 1)
    public byte Outcome;         // 68 (0=FailLow, 1=FailHigh, 2=Exact)
    public byte PrunedBy;        // 69 (0=NormalExit, 1=NMP, 2=ProbCut, 3=SingularBeta, 4=LoopCutoff)
    public short Beta;           // 70..71 (exact signed beta, always within [-MateBound, +MateBound])
    public int SubtreeNodes;     // 72..75
    public int DeepMargin;       // 76..79 (bestScore - beta)
    public float SampleProb;     // 80..83 (p_keep in (0, 1], importance weight = 1 / SampleProb)
    public uint SearchId;        // 84..87 (monotonic per-Search() ID)

    // 28 entry-time scalar features (112 bytes: 88..199)
    public fixed float Features[FeatureCount];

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

public sealed class PruneTelemetryLogger : IDisposable
{
    private const int BufferSizeBytes = 256 * 1024;
    private readonly object _sync = new();
    private readonly FileStream _fileStream;
    private readonly BufferedStream _bufferedStream;
    private bool _disposed;

    public string ShardPath { get; }
    public int MinDepth { get; }
    public int RoutineSamplePct { get; }
    public long RecordsWritten { get; private set; }

    public PruneTelemetryLogger(string pathOrPrefix, int minDepth = 4, int routineSamplePct = 100)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pathOrPrefix);
        ShardPath = ResolveShardPath(pathOrPrefix);
        MinDepth = Math.Clamp(minDepth, 2, 32);
        RoutineSamplePct = Math.Clamp(routineSamplePct, 1, 100);

        string? dir = Path.GetDirectoryName(ShardPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        _fileStream = new FileStream(
            ShardPath,
            FileMode.Append,
            FileAccess.Write,
            FileShare.Read,
            bufferSize: 4096,
            useAsync: false);
        _bufferedStream = new BufferedStream(_fileStream, BufferSizeBytes);
    }

    public static string ResolveShardPath(string pathOrPrefix)
    {
        int pid = Environment.ProcessId;
        if (Directory.Exists(pathOrPrefix) ||
            pathOrPrefix.EndsWith(Path.DirectorySeparatorChar) ||
            pathOrPrefix.EndsWith(Path.AltDirectorySeparatorChar))
        {
            return Path.Combine(pathOrPrefix, $"prune_pid{pid}.pbin");
        }

        string? dir = Path.GetDirectoryName(pathOrPrefix);
        string stem = Path.GetFileNameWithoutExtension(pathOrPrefix);
        string ext = Path.GetExtension(pathOrPrefix);
        if (string.IsNullOrEmpty(ext)) ext = ".pbin";
        string fileName = $"{stem}_pid{pid}{ext}";
        return string.IsNullOrEmpty(dir) ? fileName : Path.Combine(dir, fileName);
    }

    public unsafe void WriteRecord(in PruneTelemetryRecord record)
    {
        lock (_sync)
        {
            if (_disposed) return;
            PruneTelemetryRecord copy = record;
            ReadOnlySpan<byte> bytes = MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref copy, 1));
            _bufferedStream.Write(bytes);
            RecordsWritten++;
        }
    }

    public void Flush()
    {
        lock (_sync)
        {
            if (!_disposed) _bufferedStream.Flush();
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            _bufferedStream.Dispose();
            _fileStream.Dispose();
        }
    }
}
#endif
