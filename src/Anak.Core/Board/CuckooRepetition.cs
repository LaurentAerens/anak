using System.Runtime.CompilerServices;

namespace Anak.Core;

/// <summary>
/// Marcel van Kervinck's Cuckoo hash table for O(ply) upcoming 1-move repetition detection.
/// Stores all 3,668 reversible non-pawn, non-castling 1-move Zobrist XOR deltas in an 8,192-entry table.
/// </summary>
public static class CuckooRepetition
{
    public const int TableSize = 8192;
    public const int TableMask = TableSize - 1;

    internal static readonly ulong[] Keys = new ulong[TableSize];
    internal static readonly ushort[] Moves = new ushort[TableSize];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int H1(ulong h) => (int)(h & TableMask);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int H2(ulong h) => (int)((h >> 16) & TableMask);

    static CuckooRepetition()
    {
        Piece[] pieces =
        [
            Piece.WhiteKnight, Piece.WhiteBishop, Piece.WhiteRook, Piece.WhiteQueen, Piece.WhiteKing,
            Piece.BlackKnight, Piece.BlackBishop, Piece.BlackRook, Piece.BlackQueen, Piece.BlackKing
        ];

        foreach (Piece piece in pieces)
        {
            PieceType pt = piece.Type();
            for (int s1 = 0; s1 < 64; s1++)
            {
                ulong sq1Bit = 1UL << s1;
                ulong reach = pt switch
                {
                    PieceType.Knight => Bitboard.GetKnightAttacks(s1),
                    PieceType.Bishop => Bitboard.GetBishopRays((Square)s1),
                    PieceType.Rook => Bitboard.GetRookRays((Square)s1),
                    PieceType.Queen => Bitboard.GetBishopRays((Square)s1) | Bitboard.GetRookRays((Square)s1),
                    PieceType.King => Bitboard.GetKingAttacks(s1),
                    _ => 0UL
                };

                for (int s2 = s1 + 1; s2 < 64; s2++)
                {
                    if ((reach & (1UL << s2)) == 0)
                    {
                        continue;
                    }

                    ulong key = Zobrist.PieceSquare[(int)piece, s1] ^ Zobrist.PieceSquare[(int)piece, s2] ^ Zobrist.BlackToMove;
                    ushort move = (ushort)((s1 << 6) | s2);
                    int slot = H1(key);

                    while (true)
                    {
                        (Keys[slot], key) = (key, Keys[slot]);
                        (Moves[slot], move) = (move, Moves[slot]);

                        if (move == 0)
                        {
                            break;
                        }

                        slot = (slot == H1(key)) ? H2(key) : H1(key);
                    }
                }
            }
        }
    }
}
