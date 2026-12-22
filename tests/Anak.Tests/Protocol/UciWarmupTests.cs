using Anak.Core;
using Anak.Protocol.Uci;
using Anak.Search;
using Xunit;

namespace Anak.Tests.Protocol;

public sealed class UciWarmupTests
{
    [Fact]
    public void RepeatedWarmup_DoesNotClearTranspositionTable()
    {
        var adapter = new UciEngineAdapter(_ => { });
        adapter.Warmup();

        var ab = Assert.IsType<AlphaBetaEngine>(adapter.ActiveEngine);
        Board board = Fen.Parse(Fen.StartPosition);
        var move = new Move(Square.E2, Square.E4);

        ab.TranspositionTable.Store(
            board.ZobristKey,
            move,
            depth: 10,
            score: 42,
            age: ab.TranspositionTable.CurrentAge,
            flags: TTFlags.Exact,
            staticEval: 30);

        Assert.True(ab.TranspositionTable.TryGet(board.ZobristKey, out TTEntry before));
        Assert.Equal(move, before.BestMove);
        Assert.Equal(10, before.Depth);

        // Simulate fastchess sending repeated isready pings between moves
        adapter.Warmup();
        adapter.Warmup();
        adapter.Warmup();

        Assert.True(ab.TranspositionTable.TryGet(board.ZobristKey, out TTEntry after));
        Assert.Equal(move, after.BestMove);
        Assert.Equal(10, after.Depth);
        Assert.Equal(42, after.Score);
    }
}
