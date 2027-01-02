using System.Numerics;
using System.Runtime.CompilerServices;
using Anak.Core;
using Anak.Data.Nnue.Kernels;

namespace Anak.Data.Nnue;

/// <summary>
/// Dual-perspective INT16 King-Bucketed HalfKP accumulator with True Horizontal Mirroring (ArchV2).
/// Supports fused single-pass SIMD incremental updates (AVX-512BW / AVX2 / Vector128) and Finny Table refreshes.
/// </summary>
[SkipLocalsInit]
public static unsafe class NnueAccumulator
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int GetKingBucket(Square square)
    {
        int sq = (int)square;
        int file = sq & 7;
        return ((sq >> 2) & 12) | ((file ^ -(file >> 2)) & 3);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int GetWhiteKingSquare(in Board board)
    {
        ulong kings = board.White & board.Kings;
        return kings == 0 ? 4 : BitOperations.TrailingZeroCount(kings);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int GetBlackKingSquare(in Board board)
    {
        ulong kings = board.Black & board.Kings;
        return kings == 0 ? 60 : BitOperations.TrailingZeroCount(kings);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int GetWhiteFeatureIndexMirrored(PieceType pieceType, Color color, Square square, int flip)
    {
        return ((((int)color * 6) + (int)pieceType - 1) << 6) | ((int)square ^ flip);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int GetBlackFeatureIndexMirrored(PieceType pieceType, Color color, Square square, int flip)
    {
        return ((((1 ^ (int)color) * 6) + (int)pieceType - 1) << 6) | (((int)square ^ 56) ^ flip);
    }

    public static void ComputeFull(in Board board, NnueWeights weights, short* whiteAcc, short* blackAcc)
    {
        int dim = weights.HiddenDim;
        int wKingSq = GetWhiteKingSquare(in board);
        int bKingSq = GetBlackKingSquare(in board);
        int wBucket = weights.Buckets == 1 ? 0 : GetKingBucket((Square)wKingSq);
        int bBucket = weights.Buckets == 1 ? 0 : GetKingBucket((Square)(bKingSq ^ 56));
        int wFlip = weights.Buckets == 1 ? 0 : ((wKingSq & 4) != 0 ? 7 : 0);
        int bFlip = weights.Buckets == 1 ? 0 : ((bKingSq & 4) != 0 ? 7 : 0);

        short* wWeights = weights.FeatureWeights16 + ((nint)wBucket * NnueConstants.RawFeatureCount * dim);
        short* bWeights = weights.FeatureWeights16 + ((nint)bBucket * NnueConstants.RawFeatureCount * dim);

        short** wPtrs = stackalloc short*[32];
        short** bPtrs = stackalloc short*[32];
        int count = 0;

        ulong occupied = board.Occupied;
        while (occupied != 0)
        {
            Square sq = (Square)BitOperations.TrailingZeroCount(occupied);
            Piece piece = board.GetPieceAt(sq);
            int wIdx = GetWhiteFeatureIndexMirrored(piece.Type(), piece.Color(), sq, wFlip);
            int bIdx = GetBlackFeatureIndexMirrored(piece.Type(), piece.Color(), sq, bFlip);
            wPtrs[count] = wWeights + ((nint)wIdx * dim);
            bPtrs[count] = bWeights + ((nint)bIdx * dim);
            count++;
            occupied &= occupied - 1;
        }

        NnueKernel.Current.AccumulateFeatures16(weights.FeatureBiases, whiteAcc, wPtrs, count, dim);
        NnueKernel.Current.AccumulateFeatures16(weights.FeatureBiases, blackAcc, bPtrs, count, dim);
    }

    public static void RefreshWhite(in Board board, NnueWeights weights, short* whiteAcc)
    {
        int dim = weights.HiddenDim;
        int wKingSq = GetWhiteKingSquare(in board);
        int wBucket = weights.Buckets == 1 ? 0 : GetKingBucket((Square)wKingSq);
        int wFlip = weights.Buckets == 1 ? 0 : ((wKingSq & 4) != 0 ? 7 : 0);
        short* wWeights = weights.FeatureWeights16 + ((nint)wBucket * NnueConstants.RawFeatureCount * dim);

        short** wPtrs = stackalloc short*[32];
        int count = 0;

        ulong occupied = board.Occupied;
        while (occupied != 0)
        {
            Square sq = (Square)BitOperations.TrailingZeroCount(occupied);
            Piece piece = board.GetPieceAt(sq);
            if (piece != Piece.None)
            {
                int wIdx = GetWhiteFeatureIndexMirrored(piece.Type(), piece.Color(), sq, wFlip);
                wPtrs[count++] = wWeights + ((nint)wIdx * dim);
            }
            occupied &= occupied - 1;
        }

        NnueKernel.Current.AccumulateFeatures16(weights.FeatureBiases, whiteAcc, wPtrs, count, dim);
    }

    public static void RefreshBlack(in Board board, NnueWeights weights, short* blackAcc)
    {
        int dim = weights.HiddenDim;
        int bKingSq = GetBlackKingSquare(in board);
        int bBucket = weights.Buckets == 1 ? 0 : GetKingBucket((Square)(bKingSq ^ 56));
        int bFlip = weights.Buckets == 1 ? 0 : ((bKingSq & 4) != 0 ? 7 : 0);
        short* bWeights = weights.FeatureWeights16 + ((nint)bBucket * NnueConstants.RawFeatureCount * dim);

        short** bPtrs = stackalloc short*[32];
        int count = 0;

        ulong occupied = board.Occupied;
        while (occupied != 0)
        {
            Square sq = (Square)BitOperations.TrailingZeroCount(occupied);
            Piece piece = board.GetPieceAt(sq);
            if (piece != Piece.None)
            {
                int bIdx = GetBlackFeatureIndexMirrored(piece.Type(), piece.Color(), sq, bFlip);
                bPtrs[count++] = bWeights + ((nint)bIdx * dim);
            }
            occupied &= occupied - 1;
        }

        NnueKernel.Current.AccumulateFeatures16(weights.FeatureBiases, blackAcc, bPtrs, count, dim);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void UpdateMove(
        Move move,
        Piece movedPiece,
        Piece capturedPiece,
        NnueWeights weights,
        short* whiteAcc,
        short* blackAcc,
        in Board boardAfter,
        NnueFinnyTable? finny = null)
    {
        UpdateMove(move, movedPiece, capturedPiece, weights, whiteAcc, blackAcc, whiteAcc, blackAcc, in boardAfter, finny);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void UpdateMove(
        Move move,
        Piece movedPiece,
        Piece capturedPiece,
        NnueWeights weights,
        short* srcWhiteAcc,
        short* srcBlackAcc,
        short* dstWhiteAcc,
        short* dstBlackAcc,
        in Board boardAfter,
        NnueFinnyTable? finny = null)
    {
        int dim = weights.HiddenDim;
        Color us = movedPiece.Color();
        Color them = us.Opponent();
        PieceType movedType = movedPiece.Type();
        Square from = move.From;
        Square to = move.To;

        int wKingSq = GetWhiteKingSquare(in boardAfter);
        int bKingSq = GetBlackKingSquare(in boardAfter);
        int wBucket = weights.Buckets == 1 ? 0 : GetKingBucket((Square)wKingSq);
        int bBucket = weights.Buckets == 1 ? 0 : GetKingBucket((Square)(bKingSq ^ 56));
        int wFlip = weights.Buckets == 1 ? 0 : ((wKingSq & 4) != 0 ? 7 : 0);
        int bFlip = weights.Buckets == 1 ? 0 : ((bKingSq & 4) != 0 ? 7 : 0);

        short* wWeights = weights.FeatureWeights16 + ((nint)wBucket * NnueConstants.RawFeatureCount * dim);
        short* bWeights = weights.FeatureWeights16 + ((nint)bBucket * NnueConstants.RawFeatureCount * dim);

        if (movedType == PieceType.King && weights.Buckets > 1)
        {
            if (us == Color.White)
            {
                int bFrom = GetBlackFeatureIndexMirrored(movedType, us, from, bFlip);
                int bTo = GetBlackFeatureIndexMirrored(movedType, us, to, bFlip);

                if (move.IsCastling)
                {
                    Square rFrom = to > from ? Square.H1 : Square.A1;
                    Square rTo = to > from ? Square.F1 : Square.D1;
                    SubSubAddAddFeature16(bFrom, GetBlackFeatureIndexMirrored(PieceType.Rook, us, rFrom, bFlip),
                        bTo, GetBlackFeatureIndexMirrored(PieceType.Rook, us, rTo, bFlip), bWeights, srcBlackAcc, dstBlackAcc, dim);
                }
                else if (capturedPiece != Piece.None)
                {
                    SubSubAddFeature16(bFrom, GetBlackFeatureIndexMirrored(capturedPiece.Type(), them, to, bFlip),
                        bTo, bWeights, srcBlackAcc, dstBlackAcc, dim);
                }
                else
                {
                    SubAddFeature16(bFrom, bTo, bWeights, srcBlackAcc, dstBlackAcc, dim);
                }

                bool crossedHalf = (((int)from ^ (int)to) & 4) != 0;
                if (GetKingBucket(from) != GetKingBucket(to) || crossedHalf || move.IsCastling)
                {
                    if (finny != null) finny.RefreshWhite(in boardAfter, weights, dstWhiteAcc);
                    else RefreshWhite(in boardAfter, weights, dstWhiteAcc);
                }
                else
                {
                    int wFrom = GetWhiteFeatureIndexMirrored(movedType, us, from, wFlip);
                    int wTo = GetWhiteFeatureIndexMirrored(movedType, us, to, wFlip);
                    if (capturedPiece != Piece.None)
                    {
                        SubSubAddFeature16(wFrom, GetWhiteFeatureIndexMirrored(capturedPiece.Type(), them, to, wFlip),
                            wTo, wWeights, srcWhiteAcc, dstWhiteAcc, dim);
                    }
                    else
                    {
                        SubAddFeature16(wFrom, wTo, wWeights, srcWhiteAcc, dstWhiteAcc, dim);
                    }
                }
            }
            else
            {
                int wFrom = GetWhiteFeatureIndexMirrored(movedType, us, from, wFlip);
                int wTo = GetWhiteFeatureIndexMirrored(movedType, us, to, wFlip);

                if (move.IsCastling)
                {
                    Square rFrom = to > from ? Square.H8 : Square.A8;
                    Square rTo = to > from ? Square.F8 : Square.D8;
                    SubSubAddAddFeature16(wFrom, GetWhiteFeatureIndexMirrored(PieceType.Rook, us, rFrom, wFlip),
                        wTo, GetWhiteFeatureIndexMirrored(PieceType.Rook, us, rTo, wFlip), wWeights, srcWhiteAcc, dstWhiteAcc, dim);
                }
                else if (capturedPiece != Piece.None)
                {
                    SubSubAddFeature16(wFrom, GetWhiteFeatureIndexMirrored(capturedPiece.Type(), them, to, wFlip),
                        wTo, wWeights, srcWhiteAcc, dstWhiteAcc, dim);
                }
                else
                {
                    SubAddFeature16(wFrom, wTo, wWeights, srcWhiteAcc, dstWhiteAcc, dim);
                }

                bool crossedHalf = (((int)from ^ (int)to) & 4) != 0;
                if (GetKingBucket((Square)((int)from ^ 56)) != GetKingBucket((Square)((int)to ^ 56)) || crossedHalf || move.IsCastling)
                {
                    if (finny != null) finny.RefreshBlack(in boardAfter, weights, dstBlackAcc);
                    else RefreshBlack(in boardAfter, weights, dstBlackAcc);
                }
                else
                {
                    int bFrom = GetBlackFeatureIndexMirrored(movedType, us, from, bFlip);
                    int bTo = GetBlackFeatureIndexMirrored(movedType, us, to, bFlip);
                    if (capturedPiece != Piece.None)
                    {
                        SubSubAddFeature16(bFrom, GetBlackFeatureIndexMirrored(capturedPiece.Type(), them, to, bFlip),
                            bTo, bWeights, srcBlackAcc, dstBlackAcc, dim);
                    }
                    else
                    {
                        SubAddFeature16(bFrom, bTo, bWeights, srcBlackAcc, dstBlackAcc, dim);
                    }
                }
            }
            return;
        }

        int wfFrom = GetWhiteFeatureIndexMirrored(movedType, us, from, wFlip);
        int bfFrom = GetBlackFeatureIndexMirrored(movedType, us, from, bFlip);
        PieceType addedType = move.IsPromotion ? move.PromotionPieceType : movedType;
        int wfTo = GetWhiteFeatureIndexMirrored(addedType, us, to, wFlip);
        int bfTo = GetBlackFeatureIndexMirrored(addedType, us, to, bFlip);

        if (capturedPiece != Piece.None)
        {
            Square capSq = move.Type == MoveType.EnPassant
                ? SquareExtensions.Create(to.File(), from.Rank())
                : to;
            PieceType capType = capturedPiece.Type();
            SubSubAddFeature16(wfFrom, GetWhiteFeatureIndexMirrored(capType, them, capSq, wFlip), wfTo, wWeights, srcWhiteAcc, dstWhiteAcc, dim);
            SubSubAddFeature16(bfFrom, GetBlackFeatureIndexMirrored(capType, them, capSq, bFlip), bfTo, bWeights, srcBlackAcc, dstBlackAcc, dim);
        }
        else if (move.IsCastling)
        {
            int rankBase = (int)us * 56;
            bool kingCastle = to > from;
            Square rFrom = (Square)(rankBase + (kingCastle ? 7 : 0));
            Square rTo = (Square)(rankBase + (kingCastle ? 5 : 3));
            SubSubAddAddFeature16(wfFrom, GetWhiteFeatureIndexMirrored(PieceType.Rook, us, rFrom, wFlip),
                wfTo, GetWhiteFeatureIndexMirrored(PieceType.Rook, us, rTo, wFlip), wWeights, srcWhiteAcc, dstWhiteAcc, dim);
            SubSubAddAddFeature16(bfFrom, GetBlackFeatureIndexMirrored(PieceType.Rook, us, rFrom, bFlip),
                bfTo, GetBlackFeatureIndexMirrored(PieceType.Rook, us, rTo, bFlip), bWeights, srcBlackAcc, dstBlackAcc, dim);
        }
        else
        {
            SubAddFeature16(wfFrom, wfTo, wWeights, srcWhiteAcc, dstWhiteAcc, dim);
            SubAddFeature16(bfFrom, bfTo, bWeights, srcBlackAcc, dstBlackAcc, dim);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void AddFeature16(int featureIdx, short* weights, short* acc, int dim)
    {
        short* wPtr = weights + ((nint)featureIdx * dim);
        NnueKernel.Current.AddFeature16(wPtr, acc, dim);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void SubAddFeature16(int subIdx, int addIdx, short* weights, short* srcAcc, short* dstAcc, int dim)
    {
        short* wSub = weights + ((nint)subIdx * dim);
        short* wAdd = weights + ((nint)addIdx * dim);
        NnueKernel.Current.SubAddFeature16(wSub, wAdd, srcAcc, dstAcc, dim);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void SubSubAddFeature16(int sub1Idx, int sub2Idx, int addIdx, short* weights, short* srcAcc, short* dstAcc, int dim)
    {
        short* wSub1 = weights + ((nint)sub1Idx * dim);
        short* wSub2 = weights + ((nint)sub2Idx * dim);
        short* wAdd = weights + ((nint)addIdx * dim);
        NnueKernel.Current.SubSubAddFeature16(wSub1, wSub2, wAdd, srcAcc, dstAcc, dim);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void SubSubAddAddFeature16(int sub1Idx, int sub2Idx, int add1Idx, int add2Idx, short* weights, short* srcAcc, short* dstAcc, int dim)
    {
        short* wSub1 = weights + ((nint)sub1Idx * dim);
        short* wSub2 = weights + ((nint)sub2Idx * dim);
        short* wAdd1 = weights + ((nint)add1Idx * dim);
        short* wAdd2 = weights + ((nint)add2Idx * dim);
        NnueKernel.Current.SubSubAddAddFeature16(wSub1, wSub2, wAdd1, wAdd2, srcAcc, dstAcc, dim);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void UpdateNonKingMove(
        Move move,
        Piece movedPiece,
        Piece capturedPiece,
        NnueWeights weights,
        int wBucket,
        int wFlip,
        int bBucket,
        int bFlip,
        short* srcWhiteAcc,
        short* srcBlackAcc,
        short* dstWhiteAcc,
        short* dstBlackAcc)
    {
        int dim = weights.HiddenDim;
        Color us = movedPiece.Color();
        Color them = us.Opponent();
        PieceType movedType = movedPiece.Type();
        Square from = move.From;
        Square to = move.To;

        short* wWeights = weights.FeatureWeights16 + ((nint)wBucket * NnueConstants.RawFeatureCount * dim);
        short* bWeights = weights.FeatureWeights16 + ((nint)bBucket * NnueConstants.RawFeatureCount * dim);

        int wfFrom = GetWhiteFeatureIndexMirrored(movedType, us, from, wFlip);
        int bfFrom = GetBlackFeatureIndexMirrored(movedType, us, from, bFlip);
        PieceType addedType = move.IsPromotion ? move.PromotionPieceType : movedType;
        int wfTo = GetWhiteFeatureIndexMirrored(addedType, us, to, wFlip);
        int bfTo = GetBlackFeatureIndexMirrored(addedType, us, to, bFlip);

        if (capturedPiece != Piece.None)
        {
            Square capSq = move.Type == MoveType.EnPassant
                ? SquareExtensions.Create(to.File(), from.Rank())
                : to;
            PieceType capType = capturedPiece.Type();
            SubSubAddFeature16(wfFrom, GetWhiteFeatureIndexMirrored(capType, them, capSq, wFlip), wfTo, wWeights, srcWhiteAcc, dstWhiteAcc, dim);
            SubSubAddFeature16(bfFrom, GetBlackFeatureIndexMirrored(capType, them, capSq, bFlip), bfTo, bWeights, srcBlackAcc, dstBlackAcc, dim);
        }
        else
        {
            SubAddFeature16(wfFrom, wfTo, wWeights, srcWhiteAcc, dstWhiteAcc, dim);
            SubAddFeature16(bfFrom, bfTo, bWeights, srcBlackAcc, dstBlackAcc, dim);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void UpdateWhiteSingle(
        Move move,
        Piece movedPiece,
        Piece capturedPiece,
        NnueWeights weights,
        int wBucket,
        int wFlip,
        short* srcWhiteAcc,
        short* dstWhiteAcc,
        int dim)
    {
        Color us = movedPiece.Color();
        PieceType movedType = movedPiece.Type();
        Square from = move.From;
        Square to = move.To;
        short* wWeights = weights.FeatureWeights16 + ((nint)wBucket * NnueConstants.RawFeatureCount * dim);
        int wfFrom = GetWhiteFeatureIndexMirrored(movedType, us, from, wFlip);

        if (move.IsCastling)
        {
            Square rFrom = to > from ? (us == Color.White ? Square.H1 : Square.H8) : (us == Color.White ? Square.A1 : Square.A8);
            Square rTo = to > from ? (us == Color.White ? Square.F1 : Square.F8) : (us == Color.White ? Square.D1 : Square.D8);
            int wfTo = GetWhiteFeatureIndexMirrored(PieceType.King, us, to, wFlip);
            SubSubAddAddFeature16(wfFrom, GetWhiteFeatureIndexMirrored(PieceType.Rook, us, rFrom, wFlip),
                wfTo, GetWhiteFeatureIndexMirrored(PieceType.Rook, us, rTo, wFlip), wWeights, srcWhiteAcc, dstWhiteAcc, dim);
            return;
        }

        PieceType addedType = move.IsPromotion ? move.PromotionPieceType : movedType;
        int wfTo2 = GetWhiteFeatureIndexMirrored(addedType, us, to, wFlip);
        if (capturedPiece != Piece.None)
        {
            Square capSq = move.Type == MoveType.EnPassant
                ? SquareExtensions.Create(to.File(), from.Rank())
                : to;
            SubSubAddFeature16(wfFrom, GetWhiteFeatureIndexMirrored(capturedPiece.Type(), us.Opponent(), capSq, wFlip),
                wfTo2, wWeights, srcWhiteAcc, dstWhiteAcc, dim);
        }
        else
        {
            SubAddFeature16(wfFrom, wfTo2, wWeights, srcWhiteAcc, dstWhiteAcc, dim);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void UpdateBlackSingle(
        Move move,
        Piece movedPiece,
        Piece capturedPiece,
        NnueWeights weights,
        int bBucket,
        int bFlip,
        short* srcBlackAcc,
        short* dstBlackAcc,
        int dim)
    {
        Color us = movedPiece.Color();
        PieceType movedType = movedPiece.Type();
        Square from = move.From;
        Square to = move.To;
        short* bWeights = weights.FeatureWeights16 + ((nint)bBucket * NnueConstants.RawFeatureCount * dim);
        int bfFrom = GetBlackFeatureIndexMirrored(movedType, us, from, bFlip);

        if (move.IsCastling)
        {
            Square rFrom = to > from ? (us == Color.White ? Square.H1 : Square.H8) : (us == Color.White ? Square.A1 : Square.A8);
            Square rTo = to > from ? (us == Color.White ? Square.F1 : Square.F8) : (us == Color.White ? Square.D1 : Square.D8);
            int bfTo = GetBlackFeatureIndexMirrored(PieceType.King, us, to, bFlip);
            SubSubAddAddFeature16(bfFrom, GetBlackFeatureIndexMirrored(PieceType.Rook, us, rFrom, bFlip),
                bfTo, GetBlackFeatureIndexMirrored(PieceType.Rook, us, rTo, bFlip), bWeights, srcBlackAcc, dstBlackAcc, dim);
            return;
        }

        PieceType addedType = move.IsPromotion ? move.PromotionPieceType : movedType;
        int bfTo2 = GetBlackFeatureIndexMirrored(addedType, us, to, bFlip);
        if (capturedPiece != Piece.None)
        {
            Square capSq = move.Type == MoveType.EnPassant
                ? SquareExtensions.Create(to.File(), from.Rank())
                : to;
            SubSubAddFeature16(bfFrom, GetBlackFeatureIndexMirrored(capturedPiece.Type(), us.Opponent(), capSq, bFlip),
                bfTo2, bWeights, srcBlackAcc, dstBlackAcc, dim);
        }
        else
        {
            SubAddFeature16(bfFrom, bfTo2, bWeights, srcBlackAcc, dstBlackAcc, dim);
        }
    }
}
