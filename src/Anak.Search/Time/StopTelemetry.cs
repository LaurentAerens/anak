#if STOP_TELEMETRY
using System.Runtime.InteropServices;
using Anak.Core;

namespace Anak.Search;

/// <summary>
/// Fixed-size 88-byte packed binary record for Stage-2 StopNet training.
/// One record per completed iterative-deepening ply (depth >= 4).
/// Layout must match training/time_nn/train_stopnet.py RECORD_DTYPE byte-for-byte.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public unsafe struct StopTelemetryRecord
{
    public const int FeatureCount = StopNet.FeatureCount;
    public const int ExpectedByteSize = 88;

    public ushort Depth;               // 0..1
    public byte ChangedDeeper;         // 2 (0 or 1: bestMove[d] != finalBestMove)
    public byte HasNextIter;           // 3 (0 or 1)
    public float NextIterLogRatio;     // 4..7 (log(max(1, nextIterMs) / max(1, iterMs)))
    public int IterMs;                 // 8..11
    public int NextIterMs;             // 12..15
    public fixed float Features[FeatureCount]; // 16..87 (72 bytes)
}

public sealed class StopTelemetryLogger : IDisposable
{
    private const int BufferSizeBytes = 64 * 1024;
    private readonly object _sync = new();
    private readonly FileStream _fileStream;
    private readonly BufferedStream _bufferedStream;
    private bool _disposed;

    public string ShardPath { get; }
    public long RecordsWritten { get; private set; }

    public StopTelemetryLogger(string pathOrPrefix)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pathOrPrefix);
        ShardPath = ResolveShardPath(pathOrPrefix);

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
        if (Directory.Exists(pathOrPrefix) || pathOrPrefix.EndsWith(Path.DirectorySeparatorChar) || pathOrPrefix.EndsWith(Path.AltDirectorySeparatorChar))
        {
            return Path.Combine(pathOrPrefix, $"stop_pid{pid}.sbin");
        }

        string? dir = Path.GetDirectoryName(pathOrPrefix);
        string stem = Path.GetFileNameWithoutExtension(pathOrPrefix);
        string ext = Path.GetExtension(pathOrPrefix);
        if (string.IsNullOrEmpty(ext)) ext = ".sbin";
        string fileName = $"{stem}_pid{pid}{ext}";
        return string.IsNullOrEmpty(dir) ? fileName : Path.Combine(dir, fileName);
    }

    public unsafe void WriteBatch(ReadOnlySpan<StopTelemetryRecord> records, ReadOnlySpan<Move> bestMoves, Move finalBestMove)
    {
        if (records.Length == 0 || finalBestMove.IsNull) return;

        lock (_sync)
        {
            if (_disposed) return;

            for (int i = 0; i < records.Length; i++)
            {
                StopTelemetryRecord rec = records[i];
                rec.ChangedDeeper = bestMoves[i] != finalBestMove ? (byte)1 : (byte)0;
                if (i + 1 < records.Length)
                {
                    int nextMs = Math.Max(1, records[i + 1].IterMs);
                    int curMs = Math.Max(1, rec.IterMs);
                    rec.HasNextIter = 1;
                    rec.NextIterMs = records[i + 1].IterMs;
                    rec.NextIterLogRatio = Math.Clamp(MathF.Log((float)nextMs / curMs), -2.5f, 3.5f);
                }
                else
                {
                    rec.HasNextIter = 0;
                    rec.NextIterMs = 0;
                    rec.NextIterLogRatio = 0.0f;
                }

                ReadOnlySpan<byte> bytes = MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref rec, 1));
                _bufferedStream.Write(bytes);
                RecordsWritten++;
            }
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
