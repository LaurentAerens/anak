using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Anak.Core;

[InlineArray(1024)]
public struct RepetitionTable
{
    private ulong _element0;
}

[InlineArray(64)]
public struct Mailbox
{
    private byte _element0;
}

[SkipLocalsInit]
[StructLayout(LayoutKind.Sequential)]
public struct Board : IEquatable<Board>
{
    // Bitboard piece sets
    public ulong White;
    public ulong Black;

    public ulong Pawns;
    public ulong Knights;
    public ulong Bishops;
    public ulong Rooks;
    public ulong Queens;
    public ulong Kings;

    // State fields
    public Color SideToMove;
    public CastlingRights Castling;
    public Square EpSquare;
    public ushort HalfmoveClock;
    public ushort FullmoveNumber;
    public ulong ZobristKey;
    public ulong PawnKey;
    public ulong WhiteNonPawnKey;
    public ulong BlackNonPawnKey;

    private static ReadOnlySpan<byte> CastlingMask =>
    [
        0x0D, 0x0F, 0x0F, 0x0F, 0x0C, 0x0F, 0x0F, 0x0E, // Rank 1: A1(~WQ), E1(~W), H1(~WK)
        0x0F, 0x0F, 0x0F, 0x0F, 0x0F, 0x0F, 0x0F, 0x0F,
        0x0F, 0x0F, 0x0F, 0x0F, 0x0F, 0x0F, 0x0F, 0x0F,
        0x0F, 0x0F, 0x0F, 0x0F, 0x0F, 0x0F, 0x0F, 0x0F,
        0x0F, 0x0F, 0x0F, 0x0F, 0x0F, 0x0F, 0x0F, 0x0F,
        0x0F, 0x0F, 0x0F, 0x0F, 0x0F, 0x0F, 0x0F, 0x0F,
        0x0F, 0x0F, 0x0F, 0x0F, 0x0F, 0x0F, 0x0F, 0x0F,
        0x07, 0x0F, 0x0F, 0x0F, 0x03, 0x0F, 0x0F, 0x0B  // Rank 8: A8(~BQ), E8(~B), H8(~BK)
    ];

    // Piece mailbox (kept in hot cachelines alongside bitboards)
    private int _gamePly;
    private Mailbox _mailbox;

    // Repetition history (cold 8KB buffer placed at end of struct)
    private RepetitionTable _history;

    public int GamePly => _gamePly;

    public ulong GetHistory(int index) => _history[index];

    public readonly ulong Occupied
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => White | Black;
    }

    public readonly ulong Empty
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => ~(White | Black);
    }

    // Compatibility properties
    public readonly ulong ColorMaskWhite => White;
    public readonly ulong ColorMaskBlack => Black;
    public readonly ulong PieceMaskPawn => Pawns;
    public readonly ulong PieceMaskKnight => Knights;
    public readonly ulong PieceMaskBishop => Bishops;
    public readonly ulong PieceMaskRook => Rooks;
    public readonly ulong PieceMaskQueen => Queens;
    public readonly ulong PieceMaskKing => Kings;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly ulong GetPieces(Color color) => Unsafe.Add(ref Unsafe.AsRef(in White), (int)color);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly ulong GetPieces(PieceType type) => ((uint)type - 1) < 6
        ? Unsafe.Add(ref Unsafe.AsRef(in Pawns), (int)type - 1)
        : 0UL;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly ulong GetPieces(Piece piece) => GetPieces(piece.Color()) & GetPieces(piece.Type());

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly Piece GetPieceAt(Square square)
    {
        return (uint)square < 64
            ? (Piece)Unsafe.Add(ref Unsafe.As<Mailbox, byte>(ref Unsafe.AsRef(in _mailbox)), (int)(byte)square)
            : Piece.None;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void SetPiece(Square sq, Piece piece)
    {
        if ((uint)sq < 64)
            Unsafe.Add(ref Unsafe.As<Mailbox, byte>(ref _mailbox), (int)(byte)sq) = (byte)piece;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly bool IsSquareAttacked(Square sq, Color attackerColor)
    {
        int s = (byte)sq;
        ulong attackerPieces = attackerColor == Color.White ? White : Black;

        // Pawns
        ulong pawnAttacks = attackerColor == Color.White
            ? Bitboard.GetBlackPawnAttacks(s)
            : Bitboard.GetWhitePawnAttacks(s);
        if ((pawnAttacks & Pawns & attackerPieces) != 0) return true;

        // Knights
        if ((Bitboard.GetKnightAttacks(s) & Knights & attackerPieces) != 0) return true;

        // Kings
        if ((Bitboard.GetKingAttacks(s) & Kings & attackerPieces) != 0) return true;

        // Bishops & Queens
        ulong occ = Occupied;
        ulong enemyBishopsQueens = (Bishops | Queens) & attackerPieces;
        if ((enemyBishopsQueens & Bitboard.GetBishopRays(sq)) != 0 && (MagicBitboards.GetBishopAttacks(sq, occ) & enemyBishopsQueens) != 0) return true;

        // Rooks & Queens
        ulong enemyRooksQueens = (Rooks | Queens) & attackerPieces;
        if ((enemyRooksQueens & Bitboard.GetRookRays(sq)) != 0 && (MagicBitboards.GetRookAttacks(sq, occ) & enemyRooksQueens) != 0) return true;

        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly bool IsInCheck(Color color)
    {
        ulong kingBb = Kings & (color == Color.White ? White : Black);
        if (kingBb == 0) return false;
        Square kingSq = Bitboard.Lsb(kingBb);
        return IsSquareAttacked(kingSq, color.Opponent());
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly bool IsInCheck() => IsInCheck(SideToMove);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly bool IsCheck() => IsInCheck();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly bool GivesCheck(Move move)
    {
        Color us = SideToMove;
        Color them = us.Opponent();
        ulong enemyKingBb = Kings & (them == Color.White ? White : Black);
        if (enemyKingBb == 0) return false;

        Square kSq = Bitboard.Lsb(enemyKingBb);
        int k = (byte)kSq;

        Square from = move.From;
        Square to = move.To;
        ulong fromBit = 1UL << (byte)from;
        ulong toBit = 1UL << (byte)to;
        int checkSq = (byte)to;

        PieceType movedType = move.IsPromotion ? move.PromotionPieceType : GetPieceAt(from).Type();
        ulong occ = (Occupied & ~fromBit) | toBit;

        if (move.Type == MoveType.EnPassant)
        {
            occ &= ~(1UL << ((byte)to ^ 8));
        }
        else if (move.IsCastling)
        {
            int rankBase = (int)us * 56;
            bool kingCastle = move.Type == MoveType.KingCastle;
            Square rFrom = (Square)(rankBase + (kingCastle ? 7 : 0));
            Square rTo = (Square)(rankBase + (kingCastle ? 5 : 3));
            occ = (occ & ~(1UL << (byte)rFrom)) | (1UL << (byte)rTo);
            toBit = 1UL << (byte)rTo;
            checkSq = (byte)rTo;
            movedType = PieceType.Rook;
        }

        // 1. Direct check from the moved (or promoted) piece on 'to' (zero magic lookups)
        switch (movedType)
        {
            case PieceType.Pawn:
                ulong pawnAttacks = Bitboard.GetPawnAttacks(k, them);
                if ((pawnAttacks & toBit) != 0) return true;
                break;
            case PieceType.Knight:
                if ((Bitboard.GetKnightAttacks(k) & toBit) != 0) return true;
                break;
            case PieceType.Bishop:
                if ((Bitboard.GetBishopRays(kSq) & toBit) != 0 && (Bitboard.Between[k, checkSq] & occ) == 0) return true;
                break;
            case PieceType.Rook:
                if ((Bitboard.GetRookRays(kSq) & toBit) != 0 && (Bitboard.Between[k, checkSq] & occ) == 0) return true;
                break;
            case PieceType.Queen:
                if (((Bitboard.GetBishopRays(kSq) | Bitboard.GetRookRays(kSq)) & toBit) != 0 && (Bitboard.Between[k, checkSq] & occ) == 0) return true;
                break;
        }

        // 2. Discovered check from our remaining sliders
        ulong usPieces = Unsafe.Add(ref Unsafe.AsRef(in White), (int)us) & ~fromBit;
        ulong diagSliders = usPieces & (Bishops | Queens) & Bitboard.GetBishopRays(kSq);
        if (diagSliders != 0 && (MagicBitboards.GetBishopAttacks(kSq, occ) & diagSliders) != 0)
        {
            return true;
        }

        ulong orthSliders = usPieces & (Rooks | Queens) & Bitboard.GetRookRays(kSq);
        if (orthSliders != 0 && (MagicBitboards.GetRookAttacks(kSq, occ) & orthSliders) != 0)
        {
            return true;
        }

        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void AddPiece(Square sq, Color color, PieceType type)
    {
        ulong bit = 1UL << (byte)sq;
        Unsafe.Add(ref White, (int)color) |= bit;
        Unsafe.Add(ref Pawns, (int)type - 1) |= bit;
        Unsafe.Add(ref Unsafe.As<Mailbox, byte>(ref _mailbox), (int)(byte)sq) = (byte)PieceExtensions.Create(color, type);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void RemovePiece(Square sq, Color color, PieceType type)
    {
        ulong bit = 1UL << (byte)sq;
        Unsafe.Add(ref White, (int)color) &= ~bit;
        Unsafe.Add(ref Pawns, (int)type - 1) &= ~bit;
        Unsafe.Add(ref Unsafe.As<Mailbox, byte>(ref _mailbox), (int)(byte)sq) = 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void MovePiece(Square from, Square to, Color color, PieceType type, Piece piece)
    {
        ulong mask = (1UL << (byte)from) | (1UL << (byte)to);
        Unsafe.Add(ref White, (int)color) ^= mask;
        Unsafe.Add(ref Pawns, (int)type - 1) ^= mask;
        ref byte mb = ref Unsafe.As<Mailbox, byte>(ref _mailbox);
        Unsafe.Add(ref mb, (int)(byte)to) = (byte)piece;
        Unsafe.Add(ref mb, (int)(byte)from) = 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void MovePiece(Square from, Square to, Color color, PieceType type)
    {
        ulong mask = (1UL << (byte)from) | (1UL << (byte)to);
        Unsafe.Add(ref White, (int)color) ^= mask;
        Unsafe.Add(ref Pawns, (int)type - 1) ^= mask;
        ref byte mb = ref Unsafe.As<Mailbox, byte>(ref _mailbox);
        Unsafe.Add(ref mb, (int)(byte)to) = Unsafe.Add(ref mb, (int)(byte)from);
        Unsafe.Add(ref mb, (int)(byte)from) = 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public bool MakeMove(Move move, out BoardState state)
    {
        return MakeMove(move, out state, GetPieceAt(move.From));
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public bool MakeMove(Move move, out BoardState state, Piece movedPiece)
    {
        Square from = move.From;
        Square to = move.To;
        MoveType type = move.Type;
        Color us = SideToMove;
        Color them = us.Opponent();

        PieceType movedType = movedPiece.Type();

        // Determine captured piece
        Piece capturedPiece;
        Square capSq = to;
        if (type == MoveType.EnPassant)
        {
            capSq = (Square)((int)to ^ 8);
            capturedPiece = them == Color.White ? Piece.WhitePawn : Piece.BlackPawn;
        }
        else
        {
            capturedPiece = (Piece)Unsafe.Add(ref Unsafe.As<Mailbox, byte>(ref _mailbox), (int)(byte)to);
        }

        ulong zobristKey = ZobristKey;
        state = new BoardState(Castling, EpSquare, HalfmoveClock, capturedPiece, zobristKey, PawnKey, WhiteNonPawnKey, BlackNonPawnKey);

        // 1. Remove captured piece if any
        if (capturedPiece != Piece.None)
        {
            PieceType capType = capturedPiece.Type();
            RemovePiece(capSq, them, capType);
            ulong capZobrist = Zobrist.PieceSquare[(int)capturedPiece, (int)capSq];
            zobristKey ^= capZobrist;
            if (capType == PieceType.Pawn)
            {
                PawnKey ^= capZobrist;
            }
            else
            {
                Unsafe.Add(ref WhiteNonPawnKey, (int)them) ^= capZobrist;
            }
        }

        // 2. Move or promote the piece
        if (move.IsPromotion)
        {
            RemovePiece(from, us, PieceType.Pawn);
            ulong fromZobrist = Zobrist.PieceSquare[(int)movedPiece, (int)from];
            zobristKey ^= fromZobrist;
            PawnKey ^= fromZobrist;

            PieceType promoType = move.PromotionPieceType;
            AddPiece(to, us, promoType);
            Piece promoPiece = PieceExtensions.Create(us, promoType);
            ulong promoZobrist = Zobrist.PieceSquare[(int)promoPiece, (int)to];
            zobristKey ^= promoZobrist;
            Unsafe.Add(ref WhiteNonPawnKey, (int)us) ^= promoZobrist;
        }
        else
        {
            MovePiece(from, to, us, movedType, movedPiece);
            ulong moveZobrist = Zobrist.PieceSquare[(int)movedPiece, (int)from] ^ Zobrist.PieceSquare[(int)movedPiece, (int)to];
            zobristKey ^= moveZobrist;
            if (movedType == PieceType.Pawn)
            {
                PawnKey ^= moveZobrist;
            }
            else
            {
                Unsafe.Add(ref WhiteNonPawnKey, (int)us) ^= moveZobrist;
            }
        }

        // 3. Castling rook move
        if (move.IsCastling)
        {
            int rankBase = (int)us * 56;
            bool kingCastle = type == MoveType.KingCastle;
            Square rFrom = (Square)(rankBase + (kingCastle ? 7 : 0));
            Square rTo = (Square)(rankBase + (kingCastle ? 5 : 3));
            Piece rookPiece = us == Color.White ? Piece.WhiteRook : Piece.BlackRook;
            MovePiece(rFrom, rTo, us, PieceType.Rook, rookPiece);
            ulong rookZobrist = Zobrist.PieceSquare[(int)rookPiece, (int)rFrom] ^ Zobrist.PieceSquare[(int)rookPiece, (int)rTo];
            zobristKey ^= rookZobrist;
            Unsafe.Add(ref WhiteNonPawnKey, (int)us) ^= rookZobrist;
        }

        // 4. Update castling rights branchlessly via 64-square mask table
        if (Castling != CastlingRights.None)
        {
            ref byte castlingMaskRef = ref MemoryMarshal.GetReference(CastlingMask);
            CastlingRights newCastling = Castling & (CastlingRights)(Unsafe.Add(ref castlingMaskRef, (int)(byte)from) & Unsafe.Add(ref castlingMaskRef, (int)(byte)to));
            if (newCastling != Castling)
            {
                zobristKey ^= Zobrist.GetCastling(Castling) ^ Zobrist.GetCastling(newCastling);
                Castling = newCastling;
            }
        }

        // 5. Update en passant square
        if (EpSquare != Square.None)
        {
            zobristKey ^= Zobrist.GetEpFile((int)EpSquare & 7);
            EpSquare = Square.None;
        }

        ulong historyEpStrip = 0UL;
        if (type == MoveType.DoublePawnPush)
        {
            Square epSq = (Square)((int)from ^ 24);
            EpSquare = epSq;
            ulong epKey = Zobrist.GetEpFile((int)from & 7);
            zobristKey ^= epKey;

            ulong epAttackers = Bitboard.GetPawnAttacks((int)epSq, us) & Pawns & Unsafe.Add(ref White, (int)them);
            if (epAttackers == 0)
            {
                historyEpStrip = epKey;
            }
        }

        // 6. Update clocks
        if (movedType == PieceType.Pawn || capturedPiece != Piece.None)
        {
            HalfmoveClock = 0;
        }
        else
        {
            HalfmoveClock++;
        }

        FullmoveNumber += (ushort)us;

        // 7. Update side to move
        SideToMove = them;
        zobristKey ^= Zobrist.BlackToMove;
        ZobristKey = zobristKey;

        // 8. Update history (strip EpFile from repetition history if no enemy pawn can capture en passant)
        if ((uint)_gamePly < 1024u)
        {
            Unsafe.Add(ref Unsafe.As<RepetitionTable, ulong>(ref _history), _gamePly) = zobristKey ^ historyEpStrip;
        }
        _gamePly++;

        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public void UnmakeMove(Move move, in BoardState state)
    {
        UnmakeMove(move, in state, move.IsPromotion ? Piece.None : GetPieceAt(move.To));
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public void UnmakeMove(Move move, in BoardState state, Piece movedPiece)
    {
        if (_gamePly > 0)
        {
            _gamePly--;
        }

        Square from = move.From;
        Square to = move.To;
        MoveType type = move.Type;

        SideToMove = SideToMove.Opponent();
        Color us = SideToMove;
        Color them = us.Opponent();

        if (us == Color.Black)
        {
            FullmoveNumber--;
        }

        // 1. Undo piece move or promotion
        if (move.IsPromotion)
        {
            PieceType promoType = move.PromotionPieceType;
            RemovePiece(to, us, promoType);
            AddPiece(from, us, PieceType.Pawn);
        }
        else
        {
            MovePiece(to, from, us, movedPiece.Type());
        }

        // 2. Undo capture
        if (state.CapturedPiece != Piece.None)
        {
            Square capSq = type == MoveType.EnPassant
                ? (Square)((int)to ^ 8)
                : to;
            AddPiece(capSq, them, state.CapturedPiece.Type());
        }

        // 3. Undo castling rook move
        if (move.IsCastling)
        {
            int rankBase = (int)us * 56;
            bool kingCastle = type == MoveType.KingCastle;
            Square rFrom = (Square)(rankBase + (kingCastle ? 7 : 0));
            Square rTo = (Square)(rankBase + (kingCastle ? 5 : 3));
            MovePiece(rTo, rFrom, us, PieceType.Rook);
        }

        // 4. Restore state
        Castling = state.Castling;
        EpSquare = state.EpSquare;
        HalfmoveClock = state.HalfmoveClock;
        ZobristKey = state.ZobristKey;
        PawnKey = state.PawnKey;
        WhiteNonPawnKey = state.WhiteNonPawnKey;
        BlackNonPawnKey = state.BlackNonPawnKey;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool MakeNullMove(out BoardState state)
    {
        ulong zobristKey = ZobristKey;
        state = new BoardState(Castling, EpSquare, HalfmoveClock, Piece.None, zobristKey, PawnKey, WhiteNonPawnKey, BlackNonPawnKey);

        if (EpSquare != Square.None)
        {
            zobristKey ^= Zobrist.GetEpFile((int)EpSquare & 7);
            EpSquare = Square.None;
        }

        SideToMove = SideToMove.Opponent();
        zobristKey ^= Zobrist.BlackToMove;
        ZobristKey = zobristKey;
        HalfmoveClock++;

        if ((uint)_gamePly < 1024u)
        {
            Unsafe.Add(ref Unsafe.As<RepetitionTable, ulong>(ref _history), _gamePly) = zobristKey;
        }
        _gamePly++;

        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void UnmakeNullMove(in BoardState state)
    {
        if (_gamePly > 0)
        {
            _gamePly--;
        }

        SideToMove = SideToMove.Opponent();
        Castling = state.Castling;
        EpSquare = state.EpSquare;
        HalfmoveClock = state.HalfmoveClock;
        ZobristKey = state.ZobristKey;
        PawnKey = state.PawnKey;
        WhiteNonPawnKey = state.WhiteNonPawnKey;
        BlackNonPawnKey = state.BlackNonPawnKey;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly int RepetitionCount()
    {
        if (HalfmoveClock < 4) return 0;
        int count = 0;
        int start = Math.Max(0, (_gamePly - 1) - HalfmoveClock);
        int firstCheck = _gamePly - 5;
        if (firstCheck >= 1024)
        {
            firstCheck -= ((firstCheck - 1023 + 1) & ~1);
        }
        ulong key = ZobristKey;
        ref ulong hist = ref Unsafe.As<RepetitionTable, ulong>(ref Unsafe.AsRef(in _history));
        for (int i = firstCheck; i >= start; i -= 2)
        {
            if (Unsafe.Add(ref hist, i) == key)
            {
                count++;
            }
        }
        return count;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly bool IsThreefoldRepetition()
    {
        return RepetitionCount() >= 2;
    }

    /// <summary>
    /// Checks for a repetition draw in search.
    /// Within the active search tree (i >= rootIndex), a 2-fold repetition (1 prior occurrence)
    /// is an immediate draw because the move cycle can be repeated indefinitely.
    /// For occurrences predating the search root (i < rootIndex), 2 prior occurrences
    /// (3-fold repetition total) are required to avoid false draw declarations on game history.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly bool IsRepetition(int searchPly) => IsRepetition(searchPly, out _);

    /// <summary>
    /// Checks for draw by repetition and reports whether a single prior occurrence exists
    /// before the search root (<paramref name="hasPriorOccurrence"/>), indicating a 2nd occurrence
    /// where TT cutoffs are vulnerable to Graph History Interaction (GHI).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly bool IsRepetition(int searchPly, out bool hasPriorOccurrence)
    {
        hasPriorOccurrence = false;
        if (HalfmoveClock < 4) return false;
        int count = 0;
        int start = Math.Max(0, (_gamePly - 1) - HalfmoveClock);
        int rootIndex = (_gamePly - 1) - searchPly;
        int firstCheck = _gamePly - 5;
        if (firstCheck >= 1024)
        {
            firstCheck -= ((firstCheck - 1023 + 1) & ~1);
        }

        ulong key = ZobristKey;
        ref ulong hist = ref Unsafe.As<RepetitionTable, ulong>(ref Unsafe.AsRef(in _history));
        for (int i = firstCheck; i >= start; i -= 2)
        {
            if (Unsafe.Add(ref hist, i) == key)
            {
                if (i >= rootIndex)
                {
                    return true;
                }

                count++;
                if (count >= 2)
                {
                    return true;
                }
            }
        }

        hasPriorOccurrence = count == 1;
        return false;
    }

    /// <summary>
    /// Detects whether the current position can repeat a prior search-tree position in 1 reversible move
    /// using Marcel van Kervinck's Cuckoo hash table.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly bool HasUpcomingRepetition(int searchPly)
    {
        if (HalfmoveClock < 3 || searchPly < 3) return false;

        int end = Math.Max(0, (_gamePly - 1) - HalfmoveClock);
        int rootIndex = (_gamePly - 1) - searchPly;
        int start = Math.Max(end, rootIndex);

        int firstCheck = _gamePly - 4;
        if (firstCheck >= 1024)
        {
            firstCheck -= ((firstCheck - 1023 + 1) & ~1);
        }

        ulong key = ZobristKey;
        ulong occ = Occupied;
        Color side = SideToMove;
        ref ulong hist = ref Unsafe.As<RepetitionTable, ulong>(ref Unsafe.AsRef(in _history));

        for (int i = firstCheck; i >= start; i -= 2)
        {
            ulong diff = key ^ Unsafe.Add(ref hist, i);
            int slot = CuckooRepetition.H1(diff);
            if (CuckooRepetition.Keys[slot] != diff)
            {
                slot = CuckooRepetition.H2(diff);
                if (CuckooRepetition.Keys[slot] != diff)
                {
                    continue;
                }
            }

            ushort packed = CuckooRepetition.Moves[slot];
            int s1 = packed >> 6;
            int s2 = packed & 63;
            if ((Bitboard.Between[s1, s2] & occ) != 0)
            {
                continue;
            }

            Piece p1 = GetPieceAt((Square)s1);
            Piece p2 = GetPieceAt((Square)s2);
            Move candidate;
            if (p1 != Piece.None && p2 == Piece.None && p1.Color() == side)
            {
                candidate = new Move((Square)s1, (Square)s2);
            }
            else if (p2 != Piece.None && p1 == Piece.None && p2.Color() == side)
            {
                candidate = new Move((Square)s2, (Square)s1);
            }
            else
            {
                continue;
            }

            if (IsLegal(candidate))
            {
                return true;
            }
        }

        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsFiftyMoveRule() => HalfmoveClock >= 100;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool HasInsufficientMaterial()
    {
        if ((Pawns | Rooks | Queens) != 0) return false;

        ulong minors = Knights | Bishops;
        if ((minors & (minors - 1)) == 0) return true; // 0 or 1 minor total
        if (Knights != 0) return false;

        ulong wb = Bishops & White;
        ulong bb = Bishops & Black;
        if (wb != 0 && bb != 0 && (wb & (wb - 1)) == 0 && (bb & (bb - 1)) == 0)
        {
            const ulong lightSquares = 0x55AA55AA55AA55AAUL;
            return ((wb & lightSquares) != 0) == ((bb & lightSquares) != 0);
        }

        return false;
    }

    public bool IsGameOver(out GameResult result)
    {
        if (IsThreefoldRepetition())
        {
            result = GameResult.ThreefoldRepetition;
            return true;
        }

        if (IsFiftyMoveRule())
        {
            result = GameResult.FiftyMoveRule;
            return true;
        }

        if (HasInsufficientMaterial())
        {
            result = GameResult.InsufficientMaterial;
            return true;
        }

        MoveList moves = default;
        GenerateLegalMoves(ref moves);

        if (moves.Count == 0)
        {
            if (IsInCheck())
            {
                result = GameResult.Checkmate;
                return true;
            }
            else
            {
                result = GameResult.Stalemate;
                return true;
            }
        }

        result = GameResult.Ongoing;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void GenerateLegalMoves(ref MoveList moveList)
    {
        MoveGenerator.GenerateLegalMoves(in this, ref moveList);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void GenerateLegalCaptures(ref MoveList moveList)
    {
        MoveGenerator.GenerateLegalCaptures(in this, ref moveList);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void GenerateLegalQuiets(ref MoveList moveList)
    {
        MoveGenerator.GenerateLegalQuiets(in this, ref moveList);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public MoveList GenerateLegalMoves()
    {
        MoveList list = default;
        GenerateLegalMoves(ref list);
        return list;
    }

    /// <summary>
    /// Fast single-candidate move legality validation for lazy move generation.
    /// Validates piece color, destination square, piece-specific movement attacks, and king safety.
    /// Castling falls back to legal move check.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public readonly bool IsLegal(in Move move)
    {
        if (move.IsNull) return false;

        Square from = move.From;
        Square to = move.To;
        if (from == to) return false;

        Color us = SideToMove;
        Color them = us.Opponent();

        // Fast O(1) castling legality check without generating moves
        if (move.IsCastling)
        {
            ulong occ = Occupied;

            if (us == Color.White)
            {
                if (move.Type == MoveType.KingCastle)
                {
                    const ulong emptyMask = (1UL << (int)Square.F1) | (1UL << (int)Square.G1);
                    return from == Square.E1 && to == Square.G1 &&
                           (Castling & CastlingRights.WhiteKingside) != 0 &&
                           (occ & emptyMask) == 0 &&
                           !IsInCheck() &&
                           !IsSquareAttacked(Square.F1, Color.Black) &&
                           !IsSquareAttacked(Square.G1, Color.Black);
                }
                if (move.Type == MoveType.QueenCastle)
                {
                    const ulong emptyMask = (1UL << (int)Square.B1) | (1UL << (int)Square.C1) | (1UL << (int)Square.D1);
                    return from == Square.E1 && to == Square.C1 &&
                           (Castling & CastlingRights.WhiteQueenside) != 0 &&
                           (occ & emptyMask) == 0 &&
                           !IsInCheck() &&
                           !IsSquareAttacked(Square.D1, Color.Black) &&
                           !IsSquareAttacked(Square.C1, Color.Black);
                }
            }
            else
            {
                if (move.Type == MoveType.KingCastle)
                {
                    const ulong emptyMask = (1UL << (int)Square.F8) | (1UL << (int)Square.G8);
                    return from == Square.E8 && to == Square.G8 &&
                           (Castling & CastlingRights.BlackKingside) != 0 &&
                           (occ & emptyMask) == 0 &&
                           !IsInCheck() &&
                           !IsSquareAttacked(Square.F8, Color.White) &&
                           !IsSquareAttacked(Square.G8, Color.White);
                }
                if (move.Type == MoveType.QueenCastle)
                {
                    const ulong emptyMask = (1UL << (int)Square.B8) | (1UL << (int)Square.C8) | (1UL << (int)Square.D8);
                    return from == Square.E8 && to == Square.C8 &&
                           (Castling & CastlingRights.BlackQueenside) != 0 &&
                           (occ & emptyMask) == 0 &&
                           !IsInCheck() &&
                           !IsSquareAttacked(Square.D8, Color.White) &&
                           !IsSquareAttacked(Square.C8, Color.White);
                }
            }
            return false;
        }

        Piece piece = GetPieceAt(from);
        if (piece == Piece.None || piece.Color() != us) return false;

        ulong toBit = 1UL << (int)to;
        ulong ourPieces = GetPieces(us);
        if ((ourPieces & toBit) != 0) return false;

        PieceType pt = piece.Type();
        ulong enemyPieces = GetPieces(them);
        ulong occupied = Occupied;
        bool isCaptureDest = (enemyPieces & toBit) != 0;

        switch (pt)
        {
            case PieceType.Pawn:
                {
                    int rDiff = (int)to.Rank() - (int)from.Rank();
                    int fDiff = (int)to.File() - (int)from.File();

                    if (us == Color.White)
                    {
                        if (fDiff == 0)
                        {
                            // Push
                            if (isCaptureDest || move.IsCapture) return false;

                            if (rDiff == 1)
                            {
                                if ((occupied & toBit) != 0) return false;
                                if (to.Rank() == Rank.Rank8)
                                {
                                    if (!move.IsPromotion || move.PromotionPieceType == PieceType.None) return false;
                                }
                                else
                                {
                                    if (move.IsPromotion || move.Type != MoveType.Quiet) return false;
                                }
                            }
                            else if (rDiff == 2)
                            {
                                if (from.Rank() != Rank.Rank2) return false;
                                if (move.Type != MoveType.DoublePawnPush) return false;
                                Square intermediate = (Square)((int)from + 8);
                                if ((occupied & ((1UL << (int)intermediate) | toBit)) != 0) return false;
                            }
                            else
                            {
                                return false;
                            }
                        }
                        else if (fDiff == 1 || fDiff == -1)
                        {
                            // Capture or En Passant
                            if (rDiff != 1) return false;

                            if (move.Type == MoveType.EnPassant)
                            {
                                if (EpSquare == Square.None || to != EpSquare) return false;
                                Square capSq = (Square)((int)to - 8);
                                if ((Pawns & enemyPieces & (1UL << (int)capSq)) == 0) return false;
                            }
                            else
                            {
                                if (!isCaptureDest) return false;
                                if (to.Rank() == Rank.Rank8)
                                {
                                    if (!move.IsPromotion || !move.IsCapture || move.PromotionPieceType == PieceType.None) return false;
                                }
                                else
                                {
                                    if (move.Type != MoveType.Capture) return false;
                                }
                            }
                        }
                        else
                        {
                            return false;
                        }
                    }
                    else // Black
                    {
                        if (fDiff == 0)
                        {
                            // Push
                            if (isCaptureDest || move.IsCapture) return false;

                            if (rDiff == -1)
                            {
                                if ((occupied & toBit) != 0) return false;
                                if (to.Rank() == Rank.Rank1)
                                {
                                    if (!move.IsPromotion || move.PromotionPieceType == PieceType.None) return false;
                                }
                                else
                                {
                                    if (move.IsPromotion || move.Type != MoveType.Quiet) return false;
                                }
                            }
                            else if (rDiff == -2)
                            {
                                if (from.Rank() != Rank.Rank7) return false;
                                if (move.Type != MoveType.DoublePawnPush) return false;
                                Square intermediate = (Square)((int)from - 8);
                                if ((occupied & ((1UL << (int)intermediate) | toBit)) != 0) return false;
                            }
                            else
                            {
                                return false;
                            }
                        }
                        else if (fDiff == 1 || fDiff == -1)
                        {
                            // Capture or En Passant
                            if (rDiff != -1) return false;

                            if (move.Type == MoveType.EnPassant)
                            {
                                if (EpSquare == Square.None || to != EpSquare) return false;
                                Square capSq = (Square)((int)to + 8);
                                if ((Pawns & enemyPieces & (1UL << (int)capSq)) == 0) return false;
                            }
                            else
                            {
                                if (!isCaptureDest) return false;
                                if (to.Rank() == Rank.Rank1)
                                {
                                    if (!move.IsPromotion || !move.IsCapture || move.PromotionPieceType == PieceType.None) return false;
                                }
                                else
                                {
                                    if (move.Type != MoveType.Capture) return false;
                                }
                            }
                        }
                        else
                        {
                            return false;
                        }
                    }
                    break;
                }

            case PieceType.Knight:
                {
                    if (move.Type != (isCaptureDest ? MoveType.Capture : MoveType.Quiet)) return false;
                    if ((Bitboard.GetKnightAttacks((int)from) & toBit) == 0) return false;
                    break;
                }

            case PieceType.Bishop:
                {
                    if (move.Type != (isCaptureDest ? MoveType.Capture : MoveType.Quiet)) return false;
                    if ((Bitboard.GetBishopRays(from) & toBit) == 0 || (Bitboard.Between[(int)from, (int)to] & occupied) != 0) return false;
                    break;
                }

            case PieceType.Rook:
                {
                    if (move.Type != (isCaptureDest ? MoveType.Capture : MoveType.Quiet)) return false;
                    if ((Bitboard.GetRookRays(from) & toBit) == 0 || (Bitboard.Between[(int)from, (int)to] & occupied) != 0) return false;
                    break;
                }

            case PieceType.Queen:
                {
                    if (move.Type != (isCaptureDest ? MoveType.Capture : MoveType.Quiet)) return false;
                    if (((Bitboard.GetBishopRays(from) | Bitboard.GetRookRays(from)) & toBit) == 0 || (Bitboard.Between[(int)from, (int)to] & occupied) != 0) return false;
                    break;
                }

            case PieceType.King:
                {
                    if (move.Type != (isCaptureDest ? MoveType.Capture : MoveType.Quiet)) return false;
                    if ((Bitboard.GetKingAttacks((int)from) & toBit) == 0) return false;
                    break;
                }

            default:
                return false;
        }

        // King safety: verify our king is not left in check on post-move bitboards without mutating Board
        Square kingSq;
        if (pt == PieceType.King)
        {
            kingSq = to;
        }
        else
        {
            ulong kingBb = Kings & ourPieces;
            if (kingBb == 0) return true;
            kingSq = Bitboard.Lsb(kingBb);
        }

        ulong fromBit = 1UL << (int)from;
        ulong occAfter;
        ulong enemyAfter;

        if (move.Type == MoveType.EnPassant)
        {
            int capSq = (int)to ^ 8;
            ulong capBit = 1UL << capSq;
            occAfter = (occupied ^ fromBit ^ capBit) | toBit;
            enemyAfter = enemyPieces ^ capBit;
        }
        else
        {
            occAfter = (occupied ^ fromBit) | toBit;
            enemyAfter = enemyPieces & ~toBit;
        }

        int k = (byte)kingSq;
        ulong pawnAttacks = Bitboard.GetPawnAttacks(k, us);
        if ((pawnAttacks & Pawns & enemyAfter) != 0) return false;
        if ((Bitboard.GetKnightAttacks(k) & Knights & enemyAfter) != 0) return false;
        if ((Bitboard.GetKingAttacks(k) & Kings & enemyAfter) != 0) return false;
        ulong bq = (Bishops | Queens) & enemyAfter & Bitboard.GetBishopRays(kingSq);
        if (bq != 0 && (MagicBitboards.GetBishopAttacks(kingSq, occAfter) & bq) != 0) return false;
        ulong rq = (Rooks | Queens) & enemyAfter & Bitboard.GetRookRays(kingSq);
        if (rq != 0 && (MagicBitboards.GetRookAttacks(kingSq, occAfter) & rq) != 0) return false;

        return true;
    }

    public void PushHistory(ulong key)
    {
        if (_gamePly < 1024)
        {
            _history[_gamePly++] = key;
        }
    }

    public void ClearHistory()
    {
        _gamePly = 0;
    }

    /// <summary>
    /// Copies the board state without copying unused entries of the 8 KB repetition history buffer.
    /// Copies the hot header fields plus only the active <see cref="GamePly"/> history entries.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void CopyShallow(in Board src, out Board dst)
    {
        Unsafe.SkipInit(out dst);
        ref byte srcRef = ref Unsafe.As<Board, byte>(ref Unsafe.AsRef(in src));
        ref byte dstRef = ref Unsafe.As<Board, byte>(ref dst);
        int historyCount = Math.Clamp(src._gamePly, 0, 1024);
        nuint headerBytes = (nuint)Unsafe.ByteOffset(
            ref Unsafe.As<Board, byte>(ref dst),
            ref Unsafe.As<RepetitionTable, byte>(ref dst._history));
        nuint totalBytes = headerBytes + (nuint)(historyCount * sizeof(ulong));
        Unsafe.CopyBlockUnaligned(ref dstRef, ref srcRef, (uint)totalBytes);
    }

    public bool Equals(Board other)
    {
        return White == other.White &&
               Black == other.Black &&
               Pawns == other.Pawns &&
               Knights == other.Knights &&
               Bishops == other.Bishops &&
               Rooks == other.Rooks &&
               Queens == other.Queens &&
               Kings == other.Kings &&
               SideToMove == other.SideToMove &&
               Castling == other.Castling &&
               EpSquare == other.EpSquare &&
               HalfmoveClock == other.HalfmoveClock &&
               FullmoveNumber == other.FullmoveNumber &&
               ZobristKey == other.ZobristKey;
    }

    public override bool Equals(object? obj) => obj is Board other && Equals(other);

    public override int GetHashCode() => (int)ZobristKey;

    public override string ToString() => Fen.ToFen(in this);

    public static bool operator ==(Board left, Board right) => left.Equals(right);
    public static bool operator !=(Board left, Board right) => !left.Equals(right);
}
