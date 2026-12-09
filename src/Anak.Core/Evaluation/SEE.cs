using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Anak.Core;

/// <summary>
/// High-performance bitboard Static Exchange Evaluation (SEE).
/// Determines the static material outcome (gain/loss in centipawns) of a sequence of captures on a target square.
/// Used for move ordering, pruning losing captures, and resolving leaf captures.
/// </summary>
[SkipLocalsInit]
public static class StaticExchangeEvaluator
{
    private static readonly int[] _pieceValues =
    [
        0,     // None
        100,   // Pawn
        320,   // Knight
        330,   // Bishop
        500,   // Rook
        900,   // Queen
        20000  // King
    ];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int GetPieceValue(PieceType pt) =>
        (uint)pt <= 6 ? Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_pieceValues), (int)pt) : 0;

    /// <summary>
    /// Returns true if the static exchange evaluation of <paramref name="move"/> is greater than or equal to <paramref name="threshold"/>.
    /// Uses fast early-exit bounds before computing the full x-ray exchange sequence.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool HasPositiveOrEqualSee(in Board board, Move move, int threshold = 0)
    {
        Square from = move.From;
        Square to = move.To;
        Piece movedPiece = board.GetPieceAt(from);
        if (movedPiece == Piece.None) return 0 >= threshold;

        PieceType attackerType = move.IsPromotion ? move.PromotionPieceType : movedPiece.Type();
        Color us = board.SideToMove;
        Color them = us.Opponent();

        Piece capturedPiece = move.Type == MoveType.EnPassant
            ? PieceExtensions.Create(them, PieceType.Pawn)
            : board.GetPieceAt(to);

        int victimVal = capturedPiece != Piece.None ? GetPieceValue(capturedPiece.Type()) : 0;
        if (move.IsPromotion)
        {
            victimVal += GetPieceValue(move.PromotionPieceType) - 100;
        }

        // Fast early exit 1: if even capturing the target for free fails to reach threshold, return false
        int swap = victimVal - threshold;
        if (swap < 0)
        {
            return false;
        }

        // Fast early exit 2: if even losing our moving piece for nothing still meets threshold, return true
        swap = GetPieceValue(attackerType) - swap;
        if (swap <= 0)
        {
            return true;
        }

        if (capturedPiece == Piece.None && !move.IsPromotion && !board.IsSquareAttacked(to, them))
        {
            return true;
        }

        return HasPositiveOrEqualSeeSlow(in board, move, from, to, them, swap);
    }

    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
    private static bool HasPositiveOrEqualSeeSlow(in Board board, Move move, Square from, Square to, Color them, int swap)
    {
        int res = 1;
        ulong occupied = board.Occupied ^ (1UL << (byte)from);
        if (move.Type == MoveType.EnPassant)
        {
            occupied ^= 1UL << ((byte)to ^ 8);
        }

        ulong diagSliders = (board.Bishops | board.Queens) & Bitboard.GetBishopRays(to);
        ulong orthSliders = (board.Rooks | board.Queens) & Bitboard.GetRookRays(to);
        ulong attackers = GetAllAttackersCore(in board, to, occupied, diagSliders, orthSliders) & occupied;
        Color side = them;

        while (true)
        {
            ulong sideAttackers = attackers & board.GetPieces(side);
            if (sideAttackers == 0)
            {
                break;
            }

            res ^= 1;
            ulong attackerBit = GetLeastValuableAttackerBit(in board, sideAttackers, out PieceType currentAttacker);

            if ((swap = GetPieceValue(currentAttacker) - swap) < res)
            {
                break;
            }

            occupied ^= attackerBit;

            if ((currentAttacker is PieceType.Pawn or PieceType.Bishop or PieceType.Queen) && (diagSliders & occupied & ~attackers) != 0)
            {
                attackers |= MagicBitboards.GetBishopAttacks(to, occupied) & diagSliders;
            }
            if ((currentAttacker is PieceType.Rook or PieceType.Queen) && (orthSliders & occupied & ~attackers) != 0)
            {
                attackers |= MagicBitboards.GetRookAttacks(to, occupied) & orthSliders;
            }

            attackers &= occupied;
            side = side.Opponent();
        }

        return res != 0;
    }

    /// <summary>
    /// Computes the Static Exchange Evaluation (SEE) score in centipawns for <paramref name="move"/>.
    /// Positive scores represent winning trades, 0 equal trades, and negative scores losing trades.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static int Evaluate(in Board board, Move move)
    {
        Square from = move.From;
        Square to = move.To;
        Piece movedPiece = board.GetPieceAt(from);
        if (movedPiece == Piece.None) return 0;

        PieceType attackerType = move.IsPromotion ? move.PromotionPieceType : movedPiece.Type();
        Color us = board.SideToMove;
        Color them = us.Opponent();

        Piece capturedPiece = move.Type == MoveType.EnPassant
            ? PieceExtensions.Create(them, PieceType.Pawn)
            : board.GetPieceAt(to);

        int victimVal = capturedPiece != Piece.None ? GetPieceValue(capturedPiece.Type()) : 0;
        if (move.IsPromotion)
        {
            victimVal += GetPieceValue(move.PromotionPieceType) - 100;
        }

        // Fast path for quiet moves: if target square is undefended by opponent, SEE is >= 0
        if (capturedPiece == Piece.None && !move.IsPromotion)
        {
            if (!board.IsSquareAttacked(to, them))
            {
                return 0;
            }
        }

        Span<int> gain = stackalloc int[32];
        gain[0] = victimVal;

        ulong occupied = board.Occupied ^ (1UL << (byte)from);
        if (move.Type == MoveType.EnPassant)
        {
            occupied ^= 1UL << ((byte)to ^ 8);
        }

        ulong diagSliders = (board.Bishops | board.Queens) & Bitboard.GetBishopRays(to);
        ulong orthSliders = (board.Rooks | board.Queens) & Bitboard.GetRookRays(to);
        ulong attackers = GetAllAttackersCore(in board, to, occupied, diagSliders, orthSliders);
        Color side = them;
        int d = 0;
        PieceType currentAttacker = attackerType;

        while (true)
        {
            d++;
            gain[d] = GetPieceValue(currentAttacker) - gain[d - 1];

            ulong sidePieces = side == Color.White ? board.White : board.Black;
            ulong sideAttackers = attackers & sidePieces & occupied;
            if (sideAttackers == 0)
            {
                break;
            }

            ulong attackerBit = GetLeastValuableAttackerBit(in board, sideAttackers, out currentAttacker);
            if (currentAttacker == PieceType.None)
            {
                break;
            }

            occupied ^= attackerBit;

            // X-rays uncovered?
            if ((currentAttacker is PieceType.Pawn or PieceType.Bishop or PieceType.Queen) && (diagSliders & occupied & ~attackers) != 0)
            {
                attackers |= MagicBitboards.GetBishopAttacks(to, occupied) & diagSliders;
            }
            if ((currentAttacker is PieceType.Rook or PieceType.Queen) && (orthSliders & occupied & ~attackers) != 0)
            {
                attackers |= MagicBitboards.GetRookAttacks(to, occupied) & orthSliders;
            }

            attackers &= occupied;
            side = side.Opponent();
        }

        // Negamax backpropagation
        while (--d > 0)
        {
            gain[d - 1] = -Math.Max(-gain[d - 1], gain[d]);
        }

        return gain[0];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong GetAllAttackers(in Board board, Square to, ulong occupied)
    {
        ulong diagSliders = (board.Bishops | board.Queens) & Bitboard.GetBishopRays(to);
        ulong orthSliders = (board.Rooks | board.Queens) & Bitboard.GetRookRays(to);
        return GetAllAttackersCore(in board, to, occupied, diagSliders, orthSliders);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong GetAllAttackersCore(in Board board, Square to, ulong occupied, ulong diagSliders, ulong orthSliders)
    {
        int s = (byte)to;
        ulong attackers = 0UL;

        // Pawns
        attackers |= Bitboard.GetBlackPawnAttacks(s) & board.Pawns & board.White;
        attackers |= Bitboard.GetWhitePawnAttacks(s) & board.Pawns & board.Black;

        // Knights
        attackers |= Bitboard.GetKnightAttacks(s) & board.Knights;

        // Kings
        attackers |= Bitboard.GetKingAttacks(s) & board.Kings;

        // Bishops / Queens
        if (diagSliders != 0)
        {
            attackers |= MagicBitboards.GetBishopAttacks(to, occupied) & diagSliders;
        }

        // Rooks / Queens
        if (orthSliders != 0)
        {
            attackers |= MagicBitboards.GetRookAttacks(to, occupied) & orthSliders;
        }

        return attackers;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong GetLeastValuableAttackerBit(in Board board, ulong sideAttackers, out PieceType type)
    {
        ulong subset;

        // 1. Pawn
        if ((subset = sideAttackers & board.Pawns) != 0)
        {
            type = PieceType.Pawn;
            return subset & (0UL - subset);
        }

        // 2. Knight
        if ((subset = sideAttackers & board.Knights) != 0)
        {
            type = PieceType.Knight;
            return subset & (0UL - subset);
        }

        // 3. Bishop
        if ((subset = sideAttackers & board.Bishops) != 0)
        {
            type = PieceType.Bishop;
            return subset & (0UL - subset);
        }

        // 4. Rook
        if ((subset = sideAttackers & board.Rooks) != 0)
        {
            type = PieceType.Rook;
            return subset & (0UL - subset);
        }

        // 5. Queen
        if ((subset = sideAttackers & board.Queens) != 0)
        {
            type = PieceType.Queen;
            return subset & (0UL - subset);
        }

        // 6. King
        if ((subset = sideAttackers & board.Kings) != 0)
        {
            type = PieceType.King;
            return subset & (0UL - subset);
        }

        type = PieceType.None;
        return 0UL;
    }
}
