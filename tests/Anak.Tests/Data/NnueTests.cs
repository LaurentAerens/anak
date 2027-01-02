using System.Buffers.Binary;
using Anak.Core;
using Anak.Data.Nnue;
using Xunit;

namespace Anak.Tests.Data;

public sealed class NnueTests
{
    [Fact]
    public void MultiTierEvaluator_IncrementalSearchStack_MatchesFullEvaluation()
    {
        using var evaluator = new MultiTierNnueEvaluator();
        Assert.True(evaluator.IsActive);

        Board board = Fen.Parse("r3k2r/p1ppqpb1/bn2pnp1/3PN3/1p2P3/2N2Q1p/PPPBBPPP/R3K2R w KQkq - 0 1");
        evaluator.InitSearch(in board);

        MoveList moves = new();
        MoveGenerator.GenerateLegalMoves(in board, ref moves);

        for (int i = 0; i < moves.Count; i++)
        {
            Move move = moves[i];
            Board next = board;
            Piece moved = next.GetPieceAt(move.From);
            Assert.True(next.MakeMove(move, out BoardState state));

            evaluator.PushMove(move, moved, state.CapturedPiece, in next);
            int incEval = evaluator.Evaluate(in next).Raw;
            evaluator.RollbackTo(0);

            int fullEval = MultiTierNnueEvaluator.EvaluateWithWeights(in next, evaluator.ActiveWeights!);
            if (next.HalfmoveClock > 0)
            {
                fullEval = (fullEval * Math.Max(0, 200 - next.HalfmoveClock)) / 200;
            }

            Assert.Equal(fullEval, incEval);
        }
    }

    [Fact]
    public void MultiTierEvaluator_WorkerInstance_EvaluatesIdentically()
    {
        using var parent = new MultiTierNnueEvaluator();
        using var worker = (MultiTierNnueEvaluator)parent.CreateWorkerInstance();

        Board board = Fen.Parse("r1bq1rk1/ppp2ppp/2np1n2/2b1p3/2B1P3/2NP1N2/PPP2PPP/R1BQ1RK1 w - - 0 7");
        parent.InitSearch(in board);
        worker.InitSearch(in board);

        Assert.Equal(parent.Evaluate(in board).Raw, worker.Evaluate(in board).Raw);
    }

    [Fact]
    public unsafe void DualHead_SimdMatchesScalarReference_ForBothFullMlpAndFastSkip()
    {
        const int hiddenDim = 1024;
        const int kingBuckets = 16;
        const int outputBuckets = 8;
        const int l1Dim = NnueConstants.DualHeadL1Dim;
        const int l2Dim = NnueConstants.DualHeadL2Dim;

        var rng = new Random(2026);
        int featureCount = kingBuckets * NnueConstants.RawFeatureCount;
        int ftWBytes = featureCount * hiddenDim * sizeof(short);
        int ftBBytes = hiddenDim * sizeof(short);
        int perBucketBytes = hiddenDim + (hiddenDim * l1Dim) + (l1Dim * 4) + (l2Dim * l1Dim) + (l2Dim * 4) + l2Dim + 4;
        byte[] data = new byte[16 + ftWBytes + ftBBytes + (outputBuckets * perBucketBytes)];
        Span<byte> span = data;

        BinaryPrimitives.WriteUInt32LittleEndian(span[0..4], NnueConstants.MagicHeader);
        BinaryPrimitives.WriteUInt32LittleEndian(span[4..8], NnueConstants.FormatVersion);
        BinaryPrimitives.WriteUInt16LittleEndian(span[8..10], NnueConstants.ArchDualHead);
        BinaryPrimitives.WriteUInt16LittleEndian(span[10..12], (ushort)hiddenDim);
        BinaryPrimitives.WriteUInt16LittleEndian(span[12..14], (ushort)outputBuckets);
        BinaryPrimitives.WriteUInt16LittleEndian(span[14..16], (ushort)((1 << 8) | kingBuckets));

        int off = 16;
        for (int i = 0; i < featureCount * hiddenDim; i++) { BinaryPrimitives.WriteInt16LittleEndian(span.Slice(off, 2), (short)rng.Next(-30, 31)); off += 2; }
        for (int i = 0; i < hiddenDim; i++) { BinaryPrimitives.WriteInt16LittleEndian(span.Slice(off, 2), (short)rng.Next(-15, 70)); off += 2; }
        for (int b = 0; b < outputBuckets; b++)
        {
            for (int i = 0; i < hiddenDim; i++) span[off++] = unchecked((byte)(sbyte)rng.Next(-90, 91));
            for (int i = 0; i < hiddenDim * l1Dim; i++) span[off++] = unchecked((byte)(sbyte)rng.Next(-60, 61));
            for (int i = 0; i < l1Dim; i++) { BinaryPrimitives.WriteInt32LittleEndian(span.Slice(off, 4), rng.Next(-4000, 4001)); off += 4; }
            for (int i = 0; i < l2Dim * l1Dim; i++) span[off++] = unchecked((byte)(sbyte)rng.Next(-60, 61));
            for (int i = 0; i < l2Dim; i++) { BinaryPrimitives.WriteInt32LittleEndian(span.Slice(off, 4), rng.Next(-4000, 4001)); off += 4; }
            for (int i = 0; i < l2Dim; i++) span[off++] = unchecked((byte)(sbyte)rng.Next(-90, 91));
            BinaryPrimitives.WriteInt32LittleEndian(span.Slice(off, 4), rng.Next(-3000, 3001)); off += 4;
        }

        using NnueWeights? weights = NnueWeights.LoadFromSpan(data);
        Assert.NotNull(weights);
        Assert.True(weights!.IsDualHead);

        Board board = Fen.Parse("r3k2r/p1ppqpb1/bn2pnp1/3PN3/1p2P3/2N2Q1p/PPPBBPPP/R3K2R w KQkq - 0 1");
        short[] wAcc = new short[hiddenDim];
        short[] bAcc = new short[hiddenDim];

        fixed (short* pW = wAcc, pB = bAcc)
        {
            NnueAccumulator.ComputeFull(in board, weights, pW, pB);
            int bucket = NnueInference.GetV2OutputBucket(in board, weights.OutputBuckets);
            int simdFull = NnueInference.EvaluateDualHead(pW, pB, weights, board.SideToMove, bucket, mlpThreshold: 0);
            int simdSkip = NnueInference.EvaluateDualHead(pW, pB, weights, board.SideToMove, bucket, mlpThreshold: 1);

            // Scalar reference against raw (unpermuted) binary payload
            ref readonly NnueWeights.DualHeadBucket bk = ref weights.GetDualHeadBucket(bucket);
            int bucketOffset = 16 + ftWBytes + ftBBytes + (bucket * perBucketBytes);
            int rawSkipOff = bucketOffset;
            int rawL1Off = bucketOffset + hiddenDim;

            byte[] p = new byte[hiddenDim];
            int half = hiddenDim / 2;
            int skipDot = 0;
            for (int i = 0; i < half; i++)
            {
                int oa = Math.Clamp(pW[i], (short)0, NnueConstants.V2QA);
                int ob = Math.Clamp(pW[i + half], (short)0, NnueConstants.V2QA);
                p[i] = (byte)((oa * ob) >> 9);
                skipDot += p[i] * unchecked((sbyte)data[rawSkipOff + i]);

                int ta = Math.Clamp(pB[i], (short)0, NnueConstants.V2QA);
                int tb = Math.Clamp(pB[i + half], (short)0, NnueConstants.V2QA);
                p[i + half] = (byte)((ta * tb) >> 9);
                skipDot += p[i + half] * unchecked((sbyte)data[rawSkipOff + i + half]);
            }
            int skipRaw = skipDot + bk.OutBias;
            int expectedSkip = (skipRaw * NnueConstants.V2OutputScale) >> 13;

            byte[] l1 = new byte[l1Dim];
            for (int k = 0; k < l1Dim; k++)
            {
                int acc = bk.L1Biases[k];
                for (int c = 0; c < hiddenDim / 4; c++)
                {
                    int wk = rawL1Off + (c * 64) + (k * 4);
                    acc += (p[c * 4] * unchecked((sbyte)data[wk]))
                         + (p[c * 4 + 1] * unchecked((sbyte)data[wk + 1]))
                         + (p[c * 4 + 2] * unchecked((sbyte)data[wk + 2]))
                         + (p[c * 4 + 3] * unchecked((sbyte)data[wk + 3]));
                }
                l1[k] = (byte)Math.Clamp(acc >> 6, 0, 127);
            }

            byte[] l2 = new byte[l2Dim];
            for (int m = 0; m < l2Dim; m++)
            {
                int acc = bk.L2Biases[m];
                for (int k = 0; k < l1Dim; k++) acc += l1[k] * bk.L2Weights[m * l1Dim + k];
                l2[m] = (byte)Math.Clamp(acc >> 6, 0, 127);
            }

            int mlpRaw = 0;
            for (int m = 0; m < l2Dim; m++) mlpRaw += l2[m] * bk.MlpOutWeights[m];
            int expectedFull = ((skipRaw + mlpRaw) * NnueConstants.V2OutputScale) >> 13;

            Assert.Equal(expectedSkip, simdSkip);
            Assert.Equal(expectedFull, simdFull);
        }
    }
}
