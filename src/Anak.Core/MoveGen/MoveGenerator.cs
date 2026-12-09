using System.Numerics;
using System.Runtime.CompilerServices;

namespace Anak.Core;

[SkipLocalsInit]
public static class MoveGenerator
{
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void GenerateLegalMoves(in Board board, ref MoveList list)
    {
        Color us = board.SideToMove;
        Color them = us.Opponent();

        ulong ourPieces = board.GetPieces(us);
        ulong enemyPieces = board.GetPieces(them);
        ulong occupied = board.Occupied;

        ulong kingBb = board.Kings & ourPieces;
        if (kingBb == 0) return;
        Square kingSq = Bitboard.Lsb(kingBb);

        ulong enemyPawns = board.Pawns & enemyPieces;
        ulong enemyKnights = board.Knights & enemyPieces;
        ulong enemyBq = (board.Bishops | board.Queens) & enemyPieces;
        ulong enemyRq = (board.Rooks | board.Queens) & enemyPieces;

        // 1. Identify Checkers
        ulong checkers = 0UL;

        // Pawn checkers
        ulong pawnAttackers = us == Color.White
            ? Bitboard.GetWhitePawnAttacks((int)kingSq)
            : Bitboard.GetBlackPawnAttacks((int)kingSq);
        checkers |= pawnAttackers & enemyPawns;

        // Knight checkers
        checkers |= Bitboard.GetKnightAttacks((int)kingSq) & enemyKnights;

        // Bishop / Queen checkers
        ulong bishopAttacks = 0UL;
        if ((enemyBq & Bitboard.GetBishopRays(kingSq)) != 0)
        {
            bishopAttacks = MagicBitboards.GetBishopAttacks(kingSq, occupied);
            checkers |= bishopAttacks & enemyBq;
        }

        // Rook / Queen checkers
        ulong rookAttacks = 0UL;
        if ((enemyRq & Bitboard.GetRookRays(kingSq)) != 0)
        {
            rookAttacks = MagicBitboards.GetRookAttacks(kingSq, occupied);
            checkers |= rookAttacks & enemyRq;
        }

        // 2. King Moves (always generated, in check or not)
        ulong enemyPawnAttacks = us == Color.White
            ? ((enemyPawns & ~Bitboard.FileA) >> 9) | ((enemyPawns & ~Bitboard.FileH) >> 7)
            : ((enemyPawns & ~Bitboard.FileA) << 7) | ((enemyPawns & ~Bitboard.FileH) << 9);

        ulong enemyKingBb = board.Kings & enemyPieces;
        ulong enemyKingAttacks = enemyKingBb != 0 ? Bitboard.GetKingAttacks((int)Bitboard.Lsb(enemyKingBb)) : 0UL;
        ulong unsafeForKing = enemyPawnAttacks | enemyKingAttacks;

        ulong kingTargets = Bitboard.GetKingAttacks((int)kingSq) & ~ourPieces & ~unsafeForKing;
        ulong occWithoutKing = occupied ^ (1UL << (int)kingSq);

        while (kingTargets != 0)
        {
            Square to = Bitboard.PopLsb(ref kingTargets);
            if (!IsSquareAttackedCustom(to, occWithoutKing, enemyKnights, enemyBq, enemyRq))
            {
                bool isCapture = (enemyPieces & (1UL << (int)to)) != 0;
                list.Add(new Move(kingSq, to, isCapture ? MoveType.Capture : MoveType.Quiet));
            }
        }

        if ((checkers & (checkers - 1)) != 0)
        {
            // In double check (2 or more bits set), only king moves can escape check
            return;
        }

        int numCheckers = checkers != 0 ? 1 : 0;

        // 3. Setup Target Mask for remaining pieces
        ulong targetMask;
        if (numCheckers == 1)
        {
            Square checkerSq = Bitboard.Lsb(checkers);
            targetMask = (1UL << (int)checkerSq) | Bitboard.Between[(int)kingSq, (int)checkerSq];
        }
        else
        {
            targetMask = ~ourPieces;
        }

        // 4. Calculate Pinned Pieces (X-ray through friendly blockers only; skips 2nd magic lookup when unblocked)
        ulong pinnedPieces = 0UL;
        ulong pinners = 0UL;
        ulong diagBlockers = bishopAttacks & ourPieces;
        if (diagBlockers != 0)
        {
            pinners |= MagicBitboards.GetBishopAttacks(kingSq, occupied ^ diagBlockers) & ~bishopAttacks & enemyBq;
        }
        ulong orthBlockers = rookAttacks & ourPieces;
        if (orthBlockers != 0)
        {
            pinners |= MagicBitboards.GetRookAttacks(kingSq, occupied ^ orthBlockers) & ~rookAttacks & enemyRq;
        }

        while (pinners != 0)
        {
            Square pinnerSq = Bitboard.PopLsb(ref pinners);
            pinnedPieces |= Bitboard.Between[(int)kingSq, (int)pinnerSq] & ourPieces;
        }

        // 5. Castling (only legal when not in check and castling rights remain)
        if (numCheckers == 0 && board.Castling != CastlingRights.None)
        {
            if (us == Color.White)
            {
                if ((board.Castling & CastlingRights.WhiteKingside) != 0)
                {
                    const ulong emptyMask = (1UL << (int)Square.F1) | (1UL << (int)Square.G1);
                    if ((occupied & emptyMask) == 0 && (unsafeForKing & emptyMask) == 0 &&
                        !IsSquareAttackedCustom(Square.F1, occupied, enemyKnights, enemyBq, enemyRq) &&
                        !IsSquareAttackedCustom(Square.G1, occupied, enemyKnights, enemyBq, enemyRq))
                    {
                        list.Add(new Move(Square.E1, Square.G1, MoveType.KingCastle));
                    }
                }
                if ((board.Castling & CastlingRights.WhiteQueenside) != 0)
                {
                    const ulong emptyMask = (1UL << (int)Square.B1) | (1UL << (int)Square.C1) | (1UL << (int)Square.D1);
                    const ulong checkMask = (1UL << (int)Square.C1) | (1UL << (int)Square.D1);
                    if ((occupied & emptyMask) == 0 && (unsafeForKing & checkMask) == 0 &&
                        !IsSquareAttackedCustom(Square.D1, occupied, enemyKnights, enemyBq, enemyRq) &&
                        !IsSquareAttackedCustom(Square.C1, occupied, enemyKnights, enemyBq, enemyRq))
                    {
                        list.Add(new Move(Square.E1, Square.C1, MoveType.QueenCastle));
                    }
                }
            }
            else
            {
                if ((board.Castling & CastlingRights.BlackKingside) != 0)
                {
                    const ulong emptyMask = (1UL << (int)Square.F8) | (1UL << (int)Square.G8);
                    if ((occupied & emptyMask) == 0 && (unsafeForKing & emptyMask) == 0 &&
                        !IsSquareAttackedCustom(Square.F8, occupied, enemyKnights, enemyBq, enemyRq) &&
                        !IsSquareAttackedCustom(Square.G8, occupied, enemyKnights, enemyBq, enemyRq))
                    {
                        list.Add(new Move(Square.E8, Square.G8, MoveType.KingCastle));
                    }
                }
                if ((board.Castling & CastlingRights.BlackQueenside) != 0)
                {
                    const ulong emptyMask = (1UL << (int)Square.B8) | (1UL << (int)Square.C8) | (1UL << (int)Square.D8);
                    const ulong checkMask = (1UL << (int)Square.C8) | (1UL << (int)Square.D8);
                    if ((occupied & emptyMask) == 0 && (unsafeForKing & checkMask) == 0 &&
                        !IsSquareAttackedCustom(Square.D8, occupied, enemyKnights, enemyBq, enemyRq) &&
                        !IsSquareAttackedCustom(Square.C8, occupied, enemyKnights, enemyBq, enemyRq))
                    {
                        list.Add(new Move(Square.E8, Square.C8, MoveType.QueenCastle));
                    }
                }
            }
        }

        // 6. Knight Moves (pinned knights can never move)
        ulong knights = board.Knights & ourPieces & ~pinnedPieces;
        while (knights != 0)
        {
            Square from = Bitboard.PopLsb(ref knights);
            ulong moves = Bitboard.GetKnightAttacks((int)from) & targetMask;
            while (moves != 0)
            {
                Square to = Bitboard.PopLsb(ref moves);
                bool isCap = (enemyPieces & (1UL << (int)to)) != 0;
                list.Add(new Move(from, to, isCap ? MoveType.Capture : MoveType.Quiet));
            }
        }

        // 7. Bishop & Queen Diagonal Moves
        ulong diagSliders = (board.Bishops | board.Queens) & ourPieces;
        while (diagSliders != 0)
        {
            Square from = Bitboard.PopLsb(ref diagSliders);
            ulong moves = MagicBitboards.GetBishopAttacks(from, occupied) & targetMask;
            if ((pinnedPieces & (1UL << (int)from)) != 0)
            {
                moves &= Bitboard.Line[(int)kingSq, (int)from];
            }
            while (moves != 0)
            {
                Square to = Bitboard.PopLsb(ref moves);
                bool isCap = (enemyPieces & (1UL << (int)to)) != 0;
                list.Add(new Move(from, to, isCap ? MoveType.Capture : MoveType.Quiet));
            }
        }

        // 8. Rook & Queen Orthogonal Moves
        ulong orthoSliders = (board.Rooks | board.Queens) & ourPieces;
        while (orthoSliders != 0)
        {
            Square from = Bitboard.PopLsb(ref orthoSliders);
            ulong moves = MagicBitboards.GetRookAttacks(from, occupied) & targetMask;
            if ((pinnedPieces & (1UL << (int)from)) != 0)
            {
                moves &= Bitboard.Line[(int)kingSq, (int)from];
            }
            while (moves != 0)
            {
                Square to = Bitboard.PopLsb(ref moves);
                bool isCap = (enemyPieces & (1UL << (int)to)) != 0;
                list.Add(new Move(from, to, isCap ? MoveType.Capture : MoveType.Quiet));
            }
        }

        // 9. Pawn Moves (Bulk Bitboard Generation)
        if (us == Color.White)
        {
            ulong pawns = board.Pawns & ourPieces;
            ulong pawnsOn7 = pawns & Bitboard.Rank7;
            ulong pawnsNot7 = pawns & ~Bitboard.Rank7;
            ulong unpinnedNot7 = pawnsNot7 & ~pinnedPieces;
            ulong pinnedNot7 = pawnsNot7 & pinnedPieces;

            if (unpinnedNot7 != 0)
            {
                ulong empty = ~occupied;
                ulong singlePush = (unpinnedNot7 << 8) & empty;
                ulong doublePush = ((singlePush & Bitboard.Rank3) << 8) & empty & targetMask;
                singlePush &= targetMask;
                ulong capWest = ((unpinnedNot7 & ~Bitboard.FileA) << 7) & enemyPieces & targetMask;
                ulong capEast = ((unpinnedNot7 & ~Bitboard.FileH) << 9) & enemyPieces & targetMask;

                while (singlePush != 0)
                {
                    Square to = Bitboard.PopLsb(ref singlePush);
                    list.Add(new Move((Square)((int)to - 8), to, MoveType.Quiet));
                }
                while (doublePush != 0)
                {
                    Square to = Bitboard.PopLsb(ref doublePush);
                    list.Add(new Move((Square)((int)to - 16), to, MoveType.DoublePawnPush));
                }
                while (capWest != 0)
                {
                    Square to = Bitboard.PopLsb(ref capWest);
                    list.Add(new Move((Square)((int)to - 7), to, MoveType.Capture));
                }
                while (capEast != 0)
                {
                    Square to = Bitboard.PopLsb(ref capEast);
                    list.Add(new Move((Square)((int)to - 9), to, MoveType.Capture));
                }
            }

            while (pinnedNot7 != 0)
            {
                Square from = Bitboard.PopLsb(ref pinnedNot7);
                ulong allowedMask = targetMask & Bitboard.Line[(int)kingSq, (int)from];

                Square to1 = (Square)((int)from + 8);
                ulong to1Bit = 1UL << (int)to1;
                if ((occupied & to1Bit) == 0)
                {
                    if ((to1Bit & allowedMask) != 0)
                    {
                        list.Add(new Move(from, to1, MoveType.Quiet));
                    }
                    if ((int)from < 16)
                    {
                        Square to2 = (Square)((int)from + 16);
                        ulong to2Bit = to1Bit << 8;
                        if ((occupied & to2Bit) == 0 && (to2Bit & allowedMask) != 0)
                        {
                            list.Add(new Move(from, to2, MoveType.DoublePawnPush));
                        }
                    }
                }

                ulong attacks = Bitboard.GetWhitePawnAttacks((int)from) & enemyPieces & allowedMask;
                while (attacks != 0)
                {
                    Square to = Bitboard.PopLsb(ref attacks);
                    list.Add(new Move(from, to, MoveType.Capture));
                }
            }

            while (pawnsOn7 != 0)
            {
                Square from = Bitboard.PopLsb(ref pawnsOn7);
                bool isPinned = (pinnedPieces & (1UL << (int)from)) != 0;
                ulong allowedMask = isPinned ? (targetMask & Bitboard.Line[(int)kingSq, (int)from]) : targetMask;

                Square to1 = (Square)((int)from + 8);
                ulong to1Bit = 1UL << (int)to1;
                if ((occupied & to1Bit) == 0 && (to1Bit & allowedMask) != 0)
                {
                    list.Add(new Move(from, to1, MoveType.QueenPromotion));
                    list.Add(new Move(from, to1, MoveType.RookPromotion));
                    list.Add(new Move(from, to1, MoveType.BishopPromotion));
                    list.Add(new Move(from, to1, MoveType.KnightPromotion));
                }

                ulong attacks = Bitboard.GetWhitePawnAttacks((int)from) & enemyPieces & allowedMask;
                while (attacks != 0)
                {
                    Square to = Bitboard.PopLsb(ref attacks);
                    list.Add(new Move(from, to, MoveType.QueenPromotionCapture));
                    list.Add(new Move(from, to, MoveType.RookPromotionCapture));
                    list.Add(new Move(from, to, MoveType.BishopPromotionCapture));
                    list.Add(new Move(from, to, MoveType.KnightPromotionCapture));
                }
            }

            // En Passant
            if (board.EpSquare != Square.None)
            {
                Square epTo = board.EpSquare;
                int epFile = (int)epTo.File();
                Square epCapSq = (Square)((int)epTo - 8);

                if (epFile > 0)
                {
                    Square from = (Square)((int)epCapSq - 1);
                    if (((1UL << (int)from) & pawns) != 0)
                    {
                        TryAddEnPassant(in board, from, epTo, epCapSq, kingSq, numCheckers, checkers, enemyPieces, occupied, ref list);
                    }
                }
                if (epFile < 7)
                {
                    Square from = (Square)((int)epCapSq + 1);
                    if (((1UL << (int)from) & pawns) != 0)
                    {
                        TryAddEnPassant(in board, from, epTo, epCapSq, kingSq, numCheckers, checkers, enemyPieces, occupied, ref list);
                    }
                }
            }
        }
        else // Black Pawns
        {
            ulong pawns = board.Pawns & ourPieces;
            ulong pawnsOn2 = pawns & Bitboard.Rank2;
            ulong pawnsNot2 = pawns & ~Bitboard.Rank2;
            ulong unpinnedNot2 = pawnsNot2 & ~pinnedPieces;
            ulong pinnedNot2 = pawnsNot2 & pinnedPieces;

            if (unpinnedNot2 != 0)
            {
                ulong empty = ~occupied;
                ulong singlePush = (unpinnedNot2 >> 8) & empty;
                ulong doublePush = ((singlePush & Bitboard.Rank6) >> 8) & empty & targetMask;
                singlePush &= targetMask;
                ulong capWest = ((unpinnedNot2 & ~Bitboard.FileA) >> 9) & enemyPieces & targetMask;
                ulong capEast = ((unpinnedNot2 & ~Bitboard.FileH) >> 7) & enemyPieces & targetMask;

                while (singlePush != 0)
                {
                    Square to = Bitboard.PopLsb(ref singlePush);
                    list.Add(new Move((Square)((int)to + 8), to, MoveType.Quiet));
                }
                while (doublePush != 0)
                {
                    Square to = Bitboard.PopLsb(ref doublePush);
                    list.Add(new Move((Square)((int)to + 16), to, MoveType.DoublePawnPush));
                }
                while (capWest != 0)
                {
                    Square to = Bitboard.PopLsb(ref capWest);
                    list.Add(new Move((Square)((int)to + 9), to, MoveType.Capture));
                }
                while (capEast != 0)
                {
                    Square to = Bitboard.PopLsb(ref capEast);
                    list.Add(new Move((Square)((int)to + 7), to, MoveType.Capture));
                }
            }

            while (pinnedNot2 != 0)
            {
                Square from = Bitboard.PopLsb(ref pinnedNot2);
                ulong allowedMask = targetMask & Bitboard.Line[(int)kingSq, (int)from];

                Square to1 = (Square)((int)from - 8);
                ulong to1Bit = 1UL << (int)to1;
                if ((occupied & to1Bit) == 0)
                {
                    if ((to1Bit & allowedMask) != 0)
                    {
                        list.Add(new Move(from, to1, MoveType.Quiet));
                    }
                    if ((int)from >= 48)
                    {
                        Square to2 = (Square)((int)from - 16);
                        ulong to2Bit = to1Bit >> 8;
                        if ((occupied & to2Bit) == 0 && (to2Bit & allowedMask) != 0)
                        {
                            list.Add(new Move(from, to2, MoveType.DoublePawnPush));
                        }
                    }
                }

                ulong attacks = Bitboard.GetBlackPawnAttacks((int)from) & enemyPieces & allowedMask;
                while (attacks != 0)
                {
                    Square to = Bitboard.PopLsb(ref attacks);
                    list.Add(new Move(from, to, MoveType.Capture));
                }
            }

            while (pawnsOn2 != 0)
            {
                Square from = Bitboard.PopLsb(ref pawnsOn2);
                bool isPinned = (pinnedPieces & (1UL << (int)from)) != 0;
                ulong allowedMask = isPinned ? (targetMask & Bitboard.Line[(int)kingSq, (int)from]) : targetMask;

                Square to1 = (Square)((int)from - 8);
                ulong to1Bit = 1UL << (int)to1;
                if ((occupied & to1Bit) == 0 && (to1Bit & allowedMask) != 0)
                {
                    list.Add(new Move(from, to1, MoveType.QueenPromotion));
                    list.Add(new Move(from, to1, MoveType.RookPromotion));
                    list.Add(new Move(from, to1, MoveType.BishopPromotion));
                    list.Add(new Move(from, to1, MoveType.KnightPromotion));
                }

                ulong attacks = Bitboard.GetBlackPawnAttacks((int)from) & enemyPieces & allowedMask;
                while (attacks != 0)
                {
                    Square to = Bitboard.PopLsb(ref attacks);
                    list.Add(new Move(from, to, MoveType.QueenPromotionCapture));
                    list.Add(new Move(from, to, MoveType.RookPromotionCapture));
                    list.Add(new Move(from, to, MoveType.BishopPromotionCapture));
                    list.Add(new Move(from, to, MoveType.KnightPromotionCapture));
                }
            }

            // En Passant
            if (board.EpSquare != Square.None)
            {
                Square epTo = board.EpSquare;
                int epFile = (int)epTo.File();
                Square epCapSq = (Square)((int)epTo + 8);

                if (epFile > 0)
                {
                    Square from = (Square)((int)epCapSq - 1);
                    if (((1UL << (int)from) & pawns) != 0)
                    {
                        TryAddEnPassant(in board, from, epTo, epCapSq, kingSq, numCheckers, checkers, enemyPieces, occupied, ref list);
                    }
                }
                if (epFile < 7)
                {
                    Square from = (Square)((int)epCapSq + 1);
                    if (((1UL << (int)from) & pawns) != 0)
                    {
                        TryAddEnPassant(in board, from, epTo, epCapSq, kingSq, numCheckers, checkers, enemyPieces, occupied, ref list);
                    }
                }
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void GenerateLegalQuiets(in Board board, ref MoveList list)
    {
        Color us = board.SideToMove;
        Color them = us.Opponent();

        ulong ourPieces = board.GetPieces(us);
        ulong enemyPieces = board.GetPieces(them);
        ulong occupied = board.Occupied;

        ulong kingBb = board.Kings & ourPieces;
        if (kingBb == 0) return;
        Square kingSq = Bitboard.Lsb(kingBb);

        ulong enemyPawns = board.Pawns & enemyPieces;
        ulong enemyKnights = board.Knights & enemyPieces;
        ulong enemyBq = (board.Bishops | board.Queens) & enemyPieces;
        ulong enemyRq = (board.Rooks | board.Queens) & enemyPieces;

        // 1. Identify Checkers
        ulong checkers = 0UL;
        ulong pawnAttackers = us == Color.White
            ? Bitboard.GetWhitePawnAttacks((int)kingSq)
            : Bitboard.GetBlackPawnAttacks((int)kingSq);
        checkers |= pawnAttackers & enemyPawns;
        checkers |= Bitboard.GetKnightAttacks((int)kingSq) & enemyKnights;
        ulong bishopAttacks = 0UL;
        if ((enemyBq & Bitboard.GetBishopRays(kingSq)) != 0)
        {
            bishopAttacks = MagicBitboards.GetBishopAttacks(kingSq, occupied);
            checkers |= bishopAttacks & enemyBq;
        }
        ulong rookAttacks = 0UL;
        if ((enemyRq & Bitboard.GetRookRays(kingSq)) != 0)
        {
            rookAttacks = MagicBitboards.GetRookAttacks(kingSq, occupied);
            checkers |= rookAttacks & enemyRq;
        }

        // 2. King Quiet Moves
        ulong enemyPawnAttacks = us == Color.White
            ? ((enemyPawns & ~Bitboard.FileA) >> 9) | ((enemyPawns & ~Bitboard.FileH) >> 7)
            : ((enemyPawns & ~Bitboard.FileA) << 7) | ((enemyPawns & ~Bitboard.FileH) << 9);

        ulong enemyKingBb = board.Kings & enemyPieces;
        ulong enemyKingAttacks = enemyKingBb != 0 ? Bitboard.GetKingAttacks((int)Bitboard.Lsb(enemyKingBb)) : 0UL;
        ulong unsafeForKing = enemyPawnAttacks | enemyKingAttacks;

        ulong kingTargets = Bitboard.GetKingAttacks((int)kingSq) & ~occupied & ~unsafeForKing;
        ulong occWithoutKing = occupied ^ (1UL << (int)kingSq);

        while (kingTargets != 0)
        {
            Square to = Bitboard.PopLsb(ref kingTargets);
            if (!IsSquareAttackedCustom(to, occWithoutKing, enemyKnights, enemyBq, enemyRq))
            {
                list.Add(new Move(kingSq, to, MoveType.Quiet));
            }
        }

        if ((checkers & (checkers - 1)) != 0)
        {
            // In double check, only king moves can escape check
            return;
        }

        int numCheckers = checkers != 0 ? 1 : 0;

        // 3. Setup Quiet Target Mask for remaining pieces
        ulong quietTargetMask;
        if (numCheckers == 1)
        {
            Square checkerSq = Bitboard.Lsb(checkers);
            ulong captureMask = 1UL << (int)checkerSq;
            if (((enemyBq | enemyRq) & captureMask) != 0)
            {
                quietTargetMask = Bitboard.Between[(int)kingSq, (int)checkerSq];
            }
            else
            {
                // Checker is pawn or knight: cannot be blocked by quiet moves
                return;
            }
        }
        else
        {
            quietTargetMask = ~occupied;
        }

        // 4. Calculate Pinned Pieces (X-ray through friendly blockers only)
        ulong pinnedPieces = 0UL;
        ulong pinners = 0UL;
        ulong diagBlockers = bishopAttacks & ourPieces;
        if (diagBlockers != 0)
        {
            pinners |= MagicBitboards.GetBishopAttacks(kingSq, occupied ^ diagBlockers) & ~bishopAttacks & enemyBq;
        }
        ulong orthBlockers = rookAttacks & ourPieces;
        if (orthBlockers != 0)
        {
            pinners |= MagicBitboards.GetRookAttacks(kingSq, occupied ^ orthBlockers) & ~rookAttacks & enemyRq;
        }

        while (pinners != 0)
        {
            Square pinnerSq = Bitboard.PopLsb(ref pinners);
            pinnedPieces |= Bitboard.Between[(int)kingSq, (int)pinnerSq] & ourPieces;
        }

        // 5. Castling (only legal when not in check and castling rights remain)
        if (numCheckers == 0 && board.Castling != CastlingRights.None)
        {
            if (us == Color.White)
            {
                if ((board.Castling & CastlingRights.WhiteKingside) != 0)
                {
                    const ulong emptyMask = (1UL << (int)Square.F1) | (1UL << (int)Square.G1);
                    if ((occupied & emptyMask) == 0 && (unsafeForKing & emptyMask) == 0 &&
                        !IsSquareAttackedCustom(Square.F1, occupied, enemyKnights, enemyBq, enemyRq) &&
                        !IsSquareAttackedCustom(Square.G1, occupied, enemyKnights, enemyBq, enemyRq))
                    {
                        list.Add(new Move(Square.E1, Square.G1, MoveType.KingCastle));
                    }
                }
                if ((board.Castling & CastlingRights.WhiteQueenside) != 0)
                {
                    const ulong emptyMask = (1UL << (int)Square.B1) | (1UL << (int)Square.C1) | (1UL << (int)Square.D1);
                    const ulong checkMask = (1UL << (int)Square.C1) | (1UL << (int)Square.D1);
                    if ((occupied & emptyMask) == 0 && (unsafeForKing & checkMask) == 0 &&
                        !IsSquareAttackedCustom(Square.D1, occupied, enemyKnights, enemyBq, enemyRq) &&
                        !IsSquareAttackedCustom(Square.C1, occupied, enemyKnights, enemyBq, enemyRq))
                    {
                        list.Add(new Move(Square.E1, Square.C1, MoveType.QueenCastle));
                    }
                }
            }
            else
            {
                if ((board.Castling & CastlingRights.BlackKingside) != 0)
                {
                    const ulong emptyMask = (1UL << (int)Square.F8) | (1UL << (int)Square.G8);
                    if ((occupied & emptyMask) == 0 && (unsafeForKing & emptyMask) == 0 &&
                        !IsSquareAttackedCustom(Square.F8, occupied, enemyKnights, enemyBq, enemyRq) &&
                        !IsSquareAttackedCustom(Square.G8, occupied, enemyKnights, enemyBq, enemyRq))
                    {
                        list.Add(new Move(Square.E8, Square.G8, MoveType.KingCastle));
                    }
                }
                if ((board.Castling & CastlingRights.BlackQueenside) != 0)
                {
                    const ulong emptyMask = (1UL << (int)Square.B8) | (1UL << (int)Square.C8) | (1UL << (int)Square.D8);
                    const ulong checkMask = (1UL << (int)Square.C8) | (1UL << (int)Square.D8);
                    if ((occupied & emptyMask) == 0 && (unsafeForKing & checkMask) == 0 &&
                        !IsSquareAttackedCustom(Square.D8, occupied, enemyKnights, enemyBq, enemyRq) &&
                        !IsSquareAttackedCustom(Square.C8, occupied, enemyKnights, enemyBq, enemyRq))
                    {
                        list.Add(new Move(Square.E8, Square.C8, MoveType.QueenCastle));
                    }
                }
            }
        }

        // 6. Knight Quiet Moves (pinned knights can never move)
        ulong knights = board.Knights & ourPieces & ~pinnedPieces;
        while (knights != 0)
        {
            Square from = Bitboard.PopLsb(ref knights);
            ulong moves = Bitboard.GetKnightAttacks((int)from) & quietTargetMask;
            while (moves != 0)
            {
                Square to = Bitboard.PopLsb(ref moves);
                list.Add(new Move(from, to, MoveType.Quiet));
            }
        }

        // 7. Bishop & Queen Diagonal Quiet Moves
        ulong diagSliders = (board.Bishops | board.Queens) & ourPieces;
        while (diagSliders != 0)
        {
            Square from = Bitboard.PopLsb(ref diagSliders);
            ulong moves = MagicBitboards.GetBishopAttacks(from, occupied) & quietTargetMask;
            if ((pinnedPieces & (1UL << (int)from)) != 0)
            {
                moves &= Bitboard.Line[(int)kingSq, (int)from];
            }
            while (moves != 0)
            {
                Square to = Bitboard.PopLsb(ref moves);
                list.Add(new Move(from, to, MoveType.Quiet));
            }
        }

        // 8. Rook & Queen Orthogonal Quiet Moves
        ulong orthoSliders = (board.Rooks | board.Queens) & ourPieces;
        while (orthoSliders != 0)
        {
            Square from = Bitboard.PopLsb(ref orthoSliders);
            ulong moves = MagicBitboards.GetRookAttacks(from, occupied) & quietTargetMask;
            if ((pinnedPieces & (1UL << (int)from)) != 0)
            {
                moves &= Bitboard.Line[(int)kingSq, (int)from];
            }
            while (moves != 0)
            {
                Square to = Bitboard.PopLsb(ref moves);
                list.Add(new Move(from, to, MoveType.Quiet));
            }
        }

        // 9. Pawn Quiet Moves (Pushes only, no promotions — Bulk Bitboard Generation)
        if (us == Color.White)
        {
            ulong pawnsNot7 = (board.Pawns & ourPieces) & ~Bitboard.Rank7;
            ulong unpinnedNot7 = pawnsNot7 & ~pinnedPieces;
            ulong pinnedNot7 = pawnsNot7 & pinnedPieces;

            if (unpinnedNot7 != 0)
            {
                ulong empty = ~occupied;
                ulong singlePush = (unpinnedNot7 << 8) & empty;
                ulong doublePush = ((singlePush & Bitboard.Rank3) << 8) & quietTargetMask;
                singlePush &= quietTargetMask;

                while (singlePush != 0)
                {
                    Square to = Bitboard.PopLsb(ref singlePush);
                    list.Add(new Move((Square)((int)to - 8), to, MoveType.Quiet));
                }
                while (doublePush != 0)
                {
                    Square to = Bitboard.PopLsb(ref doublePush);
                    list.Add(new Move((Square)((int)to - 16), to, MoveType.DoublePawnPush));
                }
            }

            while (pinnedNot7 != 0)
            {
                Square from = Bitboard.PopLsb(ref pinnedNot7);
                ulong allowedMask = quietTargetMask & Bitboard.Line[(int)kingSq, (int)from];

                Square to1 = (Square)((int)from + 8);
                ulong to1Bit = 1UL << (int)to1;
                if ((occupied & to1Bit) == 0)
                {
                    if ((to1Bit & allowedMask) != 0)
                    {
                        list.Add(new Move(from, to1, MoveType.Quiet));
                    }
                    if ((int)from < 16)
                    {
                        Square to2 = (Square)((int)from + 16);
                        ulong to2Bit = to1Bit << 8;
                        if ((occupied & to2Bit) == 0 && (to2Bit & allowedMask) != 0)
                        {
                            list.Add(new Move(from, to2, MoveType.DoublePawnPush));
                        }
                    }
                }
            }
        }
        else // Black Pawns
        {
            ulong pawnsNot2 = (board.Pawns & ourPieces) & ~Bitboard.Rank2;
            ulong unpinnedNot2 = pawnsNot2 & ~pinnedPieces;
            ulong pinnedNot2 = pawnsNot2 & pinnedPieces;

            if (unpinnedNot2 != 0)
            {
                ulong empty = ~occupied;
                ulong singlePush = (unpinnedNot2 >> 8) & empty;
                ulong doublePush = ((singlePush & Bitboard.Rank6) >> 8) & quietTargetMask;
                singlePush &= quietTargetMask;

                while (singlePush != 0)
                {
                    Square to = Bitboard.PopLsb(ref singlePush);
                    list.Add(new Move((Square)((int)to + 8), to, MoveType.Quiet));
                }
                while (doublePush != 0)
                {
                    Square to = Bitboard.PopLsb(ref doublePush);
                    list.Add(new Move((Square)((int)to + 16), to, MoveType.DoublePawnPush));
                }
            }

            while (pinnedNot2 != 0)
            {
                Square from = Bitboard.PopLsb(ref pinnedNot2);
                ulong allowedMask = quietTargetMask & Bitboard.Line[(int)kingSq, (int)from];

                Square to1 = (Square)((int)from - 8);
                ulong to1Bit = 1UL << (int)to1;
                if ((occupied & to1Bit) == 0)
                {
                    if ((to1Bit & allowedMask) != 0)
                    {
                        list.Add(new Move(from, to1, MoveType.Quiet));
                    }
                    if ((int)from >= 48)
                    {
                        Square to2 = (Square)((int)from - 16);
                        ulong to2Bit = to1Bit >> 8;
                        if ((occupied & to2Bit) == 0 && (to2Bit & allowedMask) != 0)
                        {
                            list.Add(new Move(from, to2, MoveType.DoublePawnPush));
                        }
                    }
                }
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void GenerateLegalCaptures(in Board board, ref MoveList list)
    {
        Color us = board.SideToMove;
        Color them = us.Opponent();

        ulong ourPieces = board.GetPieces(us);
        ulong enemyPieces = board.GetPieces(them);
        ulong occupied = board.Occupied;

        ulong kingBb = board.Kings & ourPieces;
        if (kingBb == 0) return;
        Square kingSq = Bitboard.Lsb(kingBb);

        ulong enemyPawns = board.Pawns & enemyPieces;
        ulong enemyKnights = board.Knights & enemyPieces;
        ulong enemyBq = (board.Bishops | board.Queens) & enemyPieces;
        ulong enemyRq = (board.Rooks | board.Queens) & enemyPieces;

        // 1. King Captures
        ulong kingCandidates = Bitboard.GetKingAttacks((int)kingSq) & enemyPieces;
        if (kingCandidates != 0)
        {
            ulong enemyPawnAttacks = us == Color.White
                ? ((enemyPawns & ~Bitboard.FileA) >> 9) | ((enemyPawns & ~Bitboard.FileH) >> 7)
                : ((enemyPawns & ~Bitboard.FileA) << 7) | ((enemyPawns & ~Bitboard.FileH) << 9);

            ulong enemyKingBb = board.Kings & enemyPieces;
            ulong enemyKingAttacks = enemyKingBb != 0 ? Bitboard.GetKingAttacks((int)Bitboard.Lsb(enemyKingBb)) : 0UL;
            ulong kingTargets = kingCandidates & ~(enemyPawnAttacks | enemyKingAttacks);

            if (kingTargets != 0)
            {
                ulong occWithoutKing = occupied ^ (1UL << (int)kingSq);
                while (kingTargets != 0)
                {
                    Square to = Bitboard.PopLsb(ref kingTargets);
                    if (!IsSquareAttackedCustom(to, occWithoutKing, enemyKnights, enemyBq, enemyRq))
                    {
                        list.Add(new Move(kingSq, to, MoveType.Capture));
                    }
                }
            }
        }

        // 2. Target Mask for captures is enemy pieces
        ulong targetMask = enemyPieces;

        // 3. Calculate Pinned Pieces
        ulong pinnedPieces = 0UL;

        ulong pinners = 0UL;
        if ((enemyBq & Bitboard.GetBishopRays(kingSq)) != 0)
        {
            pinners |= MagicBitboards.GetBishopAttacks(kingSq, enemyPieces) & enemyBq;
        }
        if ((enemyRq & Bitboard.GetRookRays(kingSq)) != 0)
        {
            pinners |= MagicBitboards.GetRookAttacks(kingSq, enemyPieces) & enemyRq;
        }

        while (pinners != 0)
        {
            Square pinnerSq = Bitboard.PopLsb(ref pinners);
            ulong blockers = Bitboard.Between[(int)kingSq, (int)pinnerSq] & occupied;
            if (BitOperations.IsPow2(blockers))
            {
                pinnedPieces |= blockers;
            }
        }

        // 4. Knight Captures (pinned knights cannot capture)
        ulong knights = board.Knights & ourPieces & ~pinnedPieces;
        while (knights != 0)
        {
            Square from = Bitboard.PopLsb(ref knights);
            ulong moves = Bitboard.GetKnightAttacks((int)from) & targetMask;
            while (moves != 0)
            {
                Square to = Bitboard.PopLsb(ref moves);
                list.Add(new Move(from, to, MoveType.Capture));
            }
        }

        // 5. Bishop & Queen Captures
        ulong diagSliders = (board.Bishops | board.Queens) & ourPieces;
        while (diagSliders != 0)
        {
            Square from = Bitboard.PopLsb(ref diagSliders);
            ulong moves = MagicBitboards.GetBishopAttacks(from, occupied) & targetMask;
            if ((pinnedPieces & (1UL << (int)from)) != 0)
            {
                moves &= Bitboard.Line[(int)kingSq, (int)from];
            }
            while (moves != 0)
            {
                Square to = Bitboard.PopLsb(ref moves);
                list.Add(new Move(from, to, MoveType.Capture));
            }
        }

        // 6. Rook & Queen Captures
        ulong orthoSliders = (board.Rooks | board.Queens) & ourPieces;
        while (orthoSliders != 0)
        {
            Square from = Bitboard.PopLsb(ref orthoSliders);
            ulong moves = MagicBitboards.GetRookAttacks(from, occupied) & targetMask;
            if ((pinnedPieces & (1UL << (int)from)) != 0)
            {
                moves &= Bitboard.Line[(int)kingSq, (int)from];
            }
            while (moves != 0)
            {
                Square to = Bitboard.PopLsb(ref moves);
                list.Add(new Move(from, to, MoveType.Capture));
            }
        }

        // 7. Pawn Captures & Promotions
        if (us == Color.White)
        {
            ulong pawns = (board.Pawns & ourPieces) &
                          (((enemyPieces & ~Bitboard.FileH) >> 7) | ((enemyPieces & ~Bitboard.FileA) >> 9) | Bitboard.Rank7);
            while (pawns != 0)
            {
                Square from = Bitboard.PopLsb(ref pawns);
                bool isPinned = (pinnedPieces & (1UL << (int)from)) != 0;
                int r = (int)from.Rank();

                // Promotions on single push (rank 7 -> 8)
                if (r == 6)
                {
                    Square to1 = (Square)((int)from + 8);
                    if ((occupied & (1UL << (int)to1)) == 0)
                    {
                        ulong allowedMask = isPinned ? Bitboard.Line[(int)kingSq, (int)from] : ~0UL;
                        if (((1UL << (int)to1) & allowedMask) != 0)
                        {
                            list.Add(new Move(from, to1, MoveType.QueenPromotion));
                            list.Add(new Move(from, to1, MoveType.RookPromotion));
                            list.Add(new Move(from, to1, MoveType.BishopPromotion));
                            list.Add(new Move(from, to1, MoveType.KnightPromotion));
                        }
                    }
                }

                ulong allowedCapMask = isPinned ? (targetMask & Bitboard.Line[(int)kingSq, (int)from]) : targetMask;

                // Captures
                ulong attacks = Bitboard.GetWhitePawnAttacks((int)from) & enemyPieces & allowedCapMask;
                if (r == 6) // Promotion Capture
                {
                    while (attacks != 0)
                    {
                        Square to = Bitboard.PopLsb(ref attacks);
                        list.Add(new Move(from, to, MoveType.QueenPromotionCapture));
                        list.Add(new Move(from, to, MoveType.RookPromotionCapture));
                        list.Add(new Move(from, to, MoveType.BishopPromotionCapture));
                        list.Add(new Move(from, to, MoveType.KnightPromotionCapture));
                    }
                }
                else
                {
                    while (attacks != 0)
                    {
                        Square to = Bitboard.PopLsb(ref attacks);
                        list.Add(new Move(from, to, MoveType.Capture));
                    }
                }
            }

            // En Passant
            if (board.EpSquare != Square.None)
            {
                Square epTo = board.EpSquare;
                int epFile = (int)epTo.File();
                Square epCapSq = (Square)((int)epTo - 8);

                if (epFile > 0)
                {
                    Square from = (Square)((int)epCapSq - 1);
                    if (((1UL << (int)from) & board.Pawns & ourPieces) != 0)
                    {
                        TryAddEnPassant(in board, from, epTo, epCapSq, kingSq, 0, 0UL, enemyPieces, occupied, ref list);
                    }
                }
                if (epFile < 7)
                {
                    Square from = (Square)((int)epCapSq + 1);
                    if (((1UL << (int)from) & board.Pawns & ourPieces) != 0)
                    {
                        TryAddEnPassant(in board, from, epTo, epCapSq, kingSq, 0, 0UL, enemyPieces, occupied, ref list);
                    }
                }
            }
        }
        else // Black Pawns
        {
            ulong pawns = (board.Pawns & ourPieces) &
                          (((enemyPieces & ~Bitboard.FileA) << 7) | ((enemyPieces & ~Bitboard.FileH) << 9) | Bitboard.Rank2);
            while (pawns != 0)
            {
                Square from = Bitboard.PopLsb(ref pawns);
                bool isPinned = (pinnedPieces & (1UL << (int)from)) != 0;
                int r = (int)from.Rank();

                // Promotions on single push (rank 2 -> 1)
                if (r == 1)
                {
                    Square to1 = (Square)((int)from - 8);
                    if ((occupied & (1UL << (int)to1)) == 0)
                    {
                        ulong allowedMask = isPinned ? Bitboard.Line[(int)kingSq, (int)from] : ~0UL;
                        if (((1UL << (int)to1) & allowedMask) != 0)
                        {
                            list.Add(new Move(from, to1, MoveType.QueenPromotion));
                            list.Add(new Move(from, to1, MoveType.RookPromotion));
                            list.Add(new Move(from, to1, MoveType.BishopPromotion));
                            list.Add(new Move(from, to1, MoveType.KnightPromotion));
                        }
                    }
                }

                ulong allowedCapMask = isPinned ? (targetMask & Bitboard.Line[(int)kingSq, (int)from]) : targetMask;

                // Captures
                ulong attacks = Bitboard.GetBlackPawnAttacks((int)from) & enemyPieces & allowedCapMask;
                if (r == 1) // Promotion Capture
                {
                    while (attacks != 0)
                    {
                        Square to = Bitboard.PopLsb(ref attacks);
                        list.Add(new Move(from, to, MoveType.QueenPromotionCapture));
                        list.Add(new Move(from, to, MoveType.RookPromotionCapture));
                        list.Add(new Move(from, to, MoveType.BishopPromotionCapture));
                        list.Add(new Move(from, to, MoveType.KnightPromotionCapture));
                    }
                }
                else
                {
                    while (attacks != 0)
                    {
                        Square to = Bitboard.PopLsb(ref attacks);
                        list.Add(new Move(from, to, MoveType.Capture));
                    }
                }
            }

            // En Passant
            if (board.EpSquare != Square.None)
            {
                Square epTo = board.EpSquare;
                int epFile = (int)epTo.File();
                Square epCapSq = (Square)((int)epTo + 8);

                if (epFile > 0)
                {
                    Square from = (Square)((int)epCapSq - 1);
                    if (((1UL << (int)from) & board.Pawns & ourPieces) != 0)
                    {
                        TryAddEnPassant(in board, from, epTo, epCapSq, kingSq, 0, 0UL, enemyPieces, occupied, ref list);
                    }
                }
                if (epFile < 7)
                {
                    Square from = (Square)((int)epCapSq + 1);
                    if (((1UL << (int)from) & board.Pawns & ourPieces) != 0)
                    {
                        TryAddEnPassant(in board, from, epTo, epCapSq, kingSq, 0, 0UL, enemyPieces, occupied, ref list);
                    }
                }
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsEnPassantLegal(
        in Board board,
        Square from,
        Square to,
        Square capSq,
        Square kingSq,
        int numCheckers,
        ulong checkers,
        ulong enemyPieces,
        ulong occupied)
    {
        if (numCheckers > 0)
        {
            Square checkerSq = Bitboard.Lsb(checkers);
            bool blocks = (Bitboard.Between[(int)kingSq, (int)checkerSq] & (1UL << (int)to)) != 0;
            bool captures = capSq == checkerSq;
            if (!blocks && !captures) return false;
        }

        ulong occAfter = (occupied ^ (1UL << (int)from) ^ (1UL << (int)capSq)) | (1UL << (int)to);
        ulong enemySliders = enemyPieces & (board.Bishops | board.Rooks | board.Queens);
        if (enemySliders == 0)
        {
            return true;
        }

        ulong rAttackers = (board.Rooks | board.Queens) & enemySliders;
        if ((rAttackers & Bitboard.GetRookRays(kingSq)) != 0 && (MagicBitboards.GetRookAttacks(kingSq, occAfter) & rAttackers) != 0) return false;

        ulong bAttackers = (board.Bishops | board.Queens) & enemySliders;
        if ((bAttackers & Bitboard.GetBishopRays(kingSq)) != 0 && (MagicBitboards.GetBishopAttacks(kingSq, occAfter) & bAttackers) != 0) return false;

        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void TryAddEnPassant(
        in Board board,
        Square from,
        Square to,
        Square capSq,
        Square kingSq,
        int numCheckers,
        ulong checkers,
        ulong enemyPieces,
        ulong occupied,
        ref MoveList list)
    {
        if (IsEnPassantLegal(in board, from, to, capSq, kingSq, numCheckers, checkers, enemyPieces, occupied))
        {
            list.Add(new Move(from, to, MoveType.EnPassant));
        }
    }

    /// <summary>
    /// Returns true if the side to move has at least one legal move, short-circuiting immediately on the first match.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static bool HasAnyLegalMove(in Board board)
    {
        Color us = board.SideToMove;
        Color them = us.Opponent();

        ulong ourPieces = board.GetPieces(us);
        ulong enemyPieces = board.GetPieces(them);
        ulong occupied = board.Occupied;

        ulong kingBb = board.Kings & ourPieces;
        if (kingBb == 0) return false;
        Square kingSq = Bitboard.Lsb(kingBb);

        ulong enemyPawns = board.Pawns & enemyPieces;
        ulong enemyKnights = board.Knights & enemyPieces;
        ulong enemyBq = (board.Bishops | board.Queens) & enemyPieces;
        ulong enemyRq = (board.Rooks | board.Queens) & enemyPieces;

        // 1. Identify Checkers
        ulong checkers = 0UL;
        ulong pawnAttackers = us == Color.White
            ? Bitboard.WhitePawnAttacks[(int)kingSq]
            : Bitboard.BlackPawnAttacks[(int)kingSq];
        checkers |= pawnAttackers & enemyPawns;
        checkers |= Bitboard.KnightAttacks[(int)kingSq] & enemyKnights;
        if ((enemyBq & Bitboard.GetBishopRays(kingSq)) != 0)
        {
            checkers |= MagicBitboards.GetBishopAttacks(kingSq, occupied) & enemyBq;
        }
        if ((enemyRq & Bitboard.GetRookRays(kingSq)) != 0)
        {
            checkers |= MagicBitboards.GetRookAttacks(kingSq, occupied) & enemyRq;
        }

        // 2. King Moves
        ulong enemyPawnAttacks = us == Color.White
            ? ((enemyPawns & ~Bitboard.FileA) >> 9) | ((enemyPawns & ~Bitboard.FileH) >> 7)
            : ((enemyPawns & ~Bitboard.FileA) << 7) | ((enemyPawns & ~Bitboard.FileH) << 9);

        ulong enemyKingBb = board.Kings & enemyPieces;
        ulong enemyKingAttacks = enemyKingBb != 0 ? Bitboard.KingAttacks[(int)Bitboard.Lsb(enemyKingBb)] : 0UL;
        ulong unsafeForKing = enemyPawnAttacks | enemyKingAttacks;

        ulong kingTargets = Bitboard.KingAttacks[(int)kingSq] & ~ourPieces & ~unsafeForKing;
        ulong occWithoutKing = occupied ^ (1UL << (int)kingSq);

        while (kingTargets != 0)
        {
            Square to = Bitboard.PopLsb(ref kingTargets);
            if (!IsSquareAttackedCustom(to, occWithoutKing, enemyKnights, enemyBq, enemyRq))
            {
                return true;
            }
        }

        // Double check: only king moves can escape
        if ((checkers & (checkers - 1)) != 0) return false;

        int numCheckers = checkers != 0 ? 1 : 0;
        ulong targetMask;
        if (numCheckers == 1)
        {
            Square checkerSq = Bitboard.Lsb(checkers);
            targetMask = (1UL << (int)checkerSq) | Bitboard.Between[(int)kingSq, (int)checkerSq];
        }
        else
        {
            targetMask = ~ourPieces;
        }

        // 3. Pinned Pieces
        ulong pinnedPieces = 0UL;
        ulong pinners = 0UL;
        if ((enemyBq & Bitboard.GetBishopRays(kingSq)) != 0)
        {
            pinners |= MagicBitboards.GetBishopAttacks(kingSq, enemyPieces) & enemyBq;
        }
        if ((enemyRq & Bitboard.GetRookRays(kingSq)) != 0)
        {
            pinners |= MagicBitboards.GetRookAttacks(kingSq, enemyPieces) & enemyRq;
        }
        while (pinners != 0)
        {
            Square pinnerSq = Bitboard.PopLsb(ref pinners);
            ulong blockers = Bitboard.Between[(int)kingSq, (int)pinnerSq] & occupied;
            if (BitOperations.IsPow2(blockers))
            {
                pinnedPieces |= blockers;
            }
        }

        // 4. Knights
        ulong knights = board.Knights & ourPieces & ~pinnedPieces;
        while (knights != 0)
        {
            Square from = Bitboard.PopLsb(ref knights);
            if ((Bitboard.KnightAttacks[(int)from] & targetMask) != 0) return true;
        }

        // 5. Diagonal Sliders
        ulong diagSliders = (board.Bishops | board.Queens) & ourPieces;
        while (diagSliders != 0)
        {
            Square from = Bitboard.PopLsb(ref diagSliders);
            ulong moves = MagicBitboards.GetBishopAttacks(from, occupied) & targetMask;
            if ((pinnedPieces & (1UL << (int)from)) != 0)
            {
                moves &= Bitboard.Line[(int)kingSq, (int)from];
            }
            if (moves != 0) return true;
        }

        // 6. Orthogonal Sliders
        ulong orthoSliders = (board.Rooks | board.Queens) & ourPieces;
        while (orthoSliders != 0)
        {
            Square from = Bitboard.PopLsb(ref orthoSliders);
            ulong moves = MagicBitboards.GetRookAttacks(from, occupied) & targetMask;
            if ((pinnedPieces & (1UL << (int)from)) != 0)
            {
                moves &= Bitboard.Line[(int)kingSq, (int)from];
            }
            if (moves != 0) return true;
        }

        // 7. Pawns
        ulong pawns = board.Pawns & ourPieces;
        if (pawns != 0)
        {
            ulong empty = ~occupied;
            if (us == Color.White)
            {
                ulong unpinned = pawns & ~pinnedPieces;
                if (unpinned != 0)
                {
                    ulong singlePush = (unpinned << 8) & empty;
                    if ((singlePush & targetMask) != 0) return true;
                    if (numCheckers == 1 && (((singlePush & Bitboard.Rank3) << 8) & empty & targetMask) != 0) return true;
                    if ((((unpinned & ~Bitboard.FileA) << 7) & enemyPieces & targetMask) != 0) return true;
                    if ((((unpinned & ~Bitboard.FileH) << 9) & enemyPieces & targetMask) != 0) return true;
                }

                ulong pinnedPawns = pawns & pinnedPieces;
                while (pinnedPawns != 0)
                {
                    Square from = Bitboard.PopLsb(ref pinnedPawns);
                    ulong allowedMask = targetMask & Bitboard.Line[(int)kingSq, (int)from];
                    ulong to1Bit = 1UL << ((int)from + 8);
                    if ((occupied & to1Bit) == 0)
                    {
                        if ((to1Bit & allowedMask) != 0) return true;
                        if ((int)from < 16)
                        {
                            ulong to2Bit = to1Bit << 8;
                            if ((occupied & to2Bit) == 0 && (to2Bit & allowedMask) != 0) return true;
                        }
                    }
                    if ((Bitboard.WhitePawnAttacks[(int)from] & enemyPieces & allowedMask) != 0) return true;
                }

                if (board.EpSquare != Square.None)
                {
                    Square epTo = board.EpSquare;
                    int epFile = (int)epTo.File();
                    Square epCapSq = (Square)((int)epTo - 8);
                    if (epFile > 0)
                    {
                        Square from = (Square)((int)epCapSq - 1);
                        if (((1UL << (int)from) & pawns) != 0 &&
                            IsEnPassantLegal(in board, from, epTo, epCapSq, kingSq, numCheckers, checkers, enemyPieces, occupied))
                            return true;
                    }
                    if (epFile < 7)
                    {
                        Square from = (Square)((int)epCapSq + 1);
                        if (((1UL << (int)from) & pawns) != 0 &&
                            IsEnPassantLegal(in board, from, epTo, epCapSq, kingSq, numCheckers, checkers, enemyPieces, occupied))
                            return true;
                    }
                }
            }
            else
            {
                ulong unpinned = pawns & ~pinnedPieces;
                if (unpinned != 0)
                {
                    ulong singlePush = (unpinned >> 8) & empty;
                    if ((singlePush & targetMask) != 0) return true;
                    if (numCheckers == 1 && (((singlePush & Bitboard.Rank6) >> 8) & empty & targetMask) != 0) return true;
                    if ((((unpinned & ~Bitboard.FileA) >> 9) & enemyPieces & targetMask) != 0) return true;
                    if ((((unpinned & ~Bitboard.FileH) >> 7) & enemyPieces & targetMask) != 0) return true;
                }

                ulong pinnedPawns = pawns & pinnedPieces;
                while (pinnedPawns != 0)
                {
                    Square from = Bitboard.PopLsb(ref pinnedPawns);
                    ulong allowedMask = targetMask & Bitboard.Line[(int)kingSq, (int)from];
                    ulong to1Bit = 1UL << ((int)from - 8);
                    if ((occupied & to1Bit) == 0)
                    {
                        if ((to1Bit & allowedMask) != 0) return true;
                        if ((int)from >= 48)
                        {
                            ulong to2Bit = to1Bit >> 8;
                            if ((occupied & to2Bit) == 0 && (to2Bit & allowedMask) != 0) return true;
                        }
                    }
                    if ((Bitboard.BlackPawnAttacks[(int)from] & enemyPieces & allowedMask) != 0) return true;
                }

                if (board.EpSquare != Square.None)
                {
                    Square epTo = board.EpSquare;
                    int epFile = (int)epTo.File();
                    Square epCapSq = (Square)((int)epTo + 8);
                    if (epFile > 0)
                    {
                        Square from = (Square)((int)epCapSq - 1);
                        if (((1UL << (int)from) & pawns) != 0 &&
                            IsEnPassantLegal(in board, from, epTo, epCapSq, kingSq, numCheckers, checkers, enemyPieces, occupied))
                            return true;
                    }
                    if (epFile < 7)
                    {
                        Square from = (Square)((int)epCapSq + 1);
                        if (((1UL << (int)from) & pawns) != 0 &&
                            IsEnPassantLegal(in board, from, epTo, epCapSq, kingSq, numCheckers, checkers, enemyPieces, occupied))
                            return true;
                    }
                }
            }
        }

        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsSquareAttackedCustom(
        Square sq,
        ulong occ,
        ulong enemyKnights,
        ulong enemyBq,
        ulong enemyRq)
    {
        int s = (byte)sq;

        if ((Bitboard.GetKnightAttacks(s) & enemyKnights) != 0) return true;

        if ((enemyBq & Bitboard.GetBishopRays(sq)) != 0 && (MagicBitboards.GetBishopAttacks(sq, occ) & enemyBq) != 0) return true;

        if ((enemyRq & Bitboard.GetRookRays(sq)) != 0 && (MagicBitboards.GetRookAttacks(sq, occ) & enemyRq) != 0) return true;

        return false;
    }
}
