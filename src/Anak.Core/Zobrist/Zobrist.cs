using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Anak.Core;

public static unsafe class Zobrist
{
    public static readonly PieceSquareTable PieceSquare = new();
    public static readonly ulong BlackToMove;
    public static readonly ulong[] Castling = GC.AllocateArray<ulong>(16, pinned: true);
    public static readonly ulong[] EpFile = GC.AllocateArray<ulong>(8, pinned: true);
    private static readonly ulong* _castlingPtr = (ulong*)Unsafe.AsPointer(ref MemoryMarshal.GetArrayDataReference(Castling));
    private static readonly ulong* _epFilePtr = (ulong*)Unsafe.AsPointer(ref MemoryMarshal.GetArrayDataReference(EpFile));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong GetCastling(CastlingRights rights) => _castlingPtr[(int)rights];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong GetEpFile(int file) => _epFilePtr[file];

    static Zobrist()
    {
        // Fixed seed PRNG (SplitMix64) for 100% deterministic, high-quality Zobrist keys
        ulong seed = 0x98F1070372180420UL;

        ulong NextRandom()
        {
            seed += 0x9E3779B97F4A7C15UL;
            ulong z = seed;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }

        for (int piece = 0; piece < 15; piece++)
        {
            for (int sq = 0; sq < 64; sq++)
            {
                PieceSquare[piece, sq] = NextRandom();
            }
        }

        BlackToMove = NextRandom();

        for (int i = 0; i < 16; i++)
        {
            Castling[i] = NextRandom();
        }

        for (int f = 0; f < 8; f++)
        {
            EpFile[f] = NextRandom();
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong ComputeKey(in Board board)
    {
        ulong key = 0UL;

        ulong occupied = board.Occupied;
        while (occupied != 0)
        {
            Square sq = Bitboard.PopLsb(ref occupied);
            Piece piece = board.GetPieceAt(sq);
            if (piece != Piece.None)
            {
                key ^= PieceSquare[(int)piece, (int)sq];
            }
        }

        if (board.SideToMove == Color.Black)
        {
            key ^= BlackToMove;
        }

        key ^= Castling[(int)board.Castling];

        if (board.EpSquare != Square.None)
        {
            key ^= EpFile[(int)board.EpSquare.File()];
        }

        return key;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong ComputePawnKey(in Board board)
    {
        ulong key = 0UL;
        ulong wp = board.Pawns & board.White;
        while (wp != 0)
        {
            Square sq = Bitboard.PopLsb(ref wp);
            key ^= PieceSquare[(int)Piece.WhitePawn, (int)sq];
        }

        ulong bp = board.Pawns & board.Black;
        while (bp != 0)
        {
            Square sq = Bitboard.PopLsb(ref bp);
            key ^= PieceSquare[(int)Piece.BlackPawn, (int)sq];
        }

        return key;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong ComputeNonPawnKey(in Board board, Color color)
    {
        ulong key = 0UL;
        ulong bb = (color == Color.White ? board.White : board.Black) & ~board.Pawns;
        while (bb != 0)
        {
            Square sq = Bitboard.PopLsb(ref bb);
            Piece piece = board.GetPieceAt(sq);
            if (piece != Piece.None)
            {
                key ^= PieceSquare[(int)piece, (int)sq];
            }
        }

        return key;
    }
}

/// <summary>
/// Flattened 1D lookup table for piece-square Zobrist hash keys,
/// eliminating multidimensional bounds checks and array overhead.
/// </summary>
public readonly unsafe struct PieceSquareTable
{
    private readonly ulong[] _data;
    private readonly ulong* _ptr;

    public PieceSquareTable()
    {
        _data = GC.AllocateArray<ulong>(16 * 64, pinned: true);
        _ptr = (ulong*)Unsafe.AsPointer(ref MemoryMarshal.GetArrayDataReference(_data));
    }

    public ulong this[int piece, int sq]
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _ptr[(nint)((piece << 6) | sq)];
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        set => _ptr[(nint)((piece << 6) | sq)] = value;
    }
}
