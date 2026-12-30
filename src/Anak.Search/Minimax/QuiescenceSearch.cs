using System.Numerics;
using System.Runtime.CompilerServices;
using Anak.Core;

namespace Anak.Search;

/// <summary>
/// Quiescence Search (QS) to resolve tactical captures and promotions at leaf nodes.
/// Features:
/// - Fast stand-pat evaluation with correction history
/// - Delta pruning to eliminate futile captures
/// - SEE (Static Exchange Evaluation) filtering to prune losing captures
/// - MVV-LVA move ordering
/// - Transposition Table probing and recording
/// </summary>
[SkipLocalsInit]
public sealed class QuiescenceSearch
{
    private readonly IEvaluator _evaluator;
    private readonly TranspositionTable? _tt;
    private readonly CorrectionHistory? _correctionHistory;
    private readonly IIncrementalEvaluator? _incEval;
    private readonly Func<bool>? _isTimeUp;
    private readonly AlphaBetaEngine? _engine;
    private readonly HistoryTable? _history;
    private readonly CaptureHistory? _captureHistory;
    private readonly ContinuationHistory? _continuationHistory;
    private ulong _qsNodes;
    private bool _aborted;
    public ulong Nodes { get => _qsNodes; set => _qsNodes = value; }
    public bool IsAborted => _aborted;
    public SearchTraceWriter? SearchTrace { get; set; }
    internal ulong CheckMask { get; set; } = 511UL;

    private interface IQsRoot { static abstract bool IsRoot { get; } }
    private readonly struct QsRoot : IQsRoot { public static bool IsRoot => true; }
    private readonly struct QsInner : IQsRoot { public static bool IsRoot => false; }

    public const int MaxQsDepth = 128;
    public const int DeltaMargin = 900;
    public int DeltaSafetyMargin { get; set; } = SearchHeuristics.TunedQsDeltaMargin;
    public int SeeHistDiv { get; set; } = SearchHeuristics.TunedQsSeeHistDiv;
    public bool EnableQsChecks { get; set; } = true;

    public QuiescenceSearch(
        IEvaluator evaluator,
        TranspositionTable? tt = null,
        CorrectionHistory? correctionHistory = null,
        IIncrementalEvaluator? incEval = null,
        Func<bool>? isTimeUp = null,
        AlphaBetaEngine? engine = null,
        HistoryTable? history = null,
        CaptureHistory? captureHistory = null,
        ContinuationHistory? continuationHistory = null)
    {
        _evaluator = evaluator;
        _tt = tt;
        _correctionHistory = correctionHistory;
        _incEval = incEval ?? (evaluator as IIncrementalEvaluator);
        _isTimeUp = isTimeUp;
        _engine = engine;
        _history = history;
        _captureHistory = captureHistory;
        _continuationHistory = continuationHistory;
    }

    /// <summary>
    /// Searches captures and promotions until a quiet position is reached.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int Search(ref Board board, int alpha, int beta, int ply = 0, int qsDepth = 0, int knownInCheck = -1, Piece prev1Piece = Piece.None, Square prev1To = Square.None)
    {
        return qsDepth == 0
            ? SearchCore<QsRoot>(ref board, alpha, beta, ply, qsDepth, knownInCheck, prev1Piece, prev1To)
            : SearchCore<QsInner>(ref board, alpha, beta, ply, qsDepth, knownInCheck, prev1Piece, prev1To);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private int SearchCore<TIsRoot>(ref Board board, int alpha, int beta, int ply, int qsDepth, int knownInCheck, Piece prev1Piece, Square prev1To)
        where TIsRoot : struct, IQsRoot
    {
        if (TIsRoot.IsRoot)
        {
            _aborted = _engine != null && _engine._stopped;
            if (_aborted)
            {
                return 0;
            }
            if (_engine == null && _isTimeUp != null && _isTimeUp())
            {
                _aborted = true;
                return 0;
            }
        }
        else if (_aborted || (_engine != null && _engine._stopped))
        {
            _aborted = true;
            return 0;
        }

        // Periodic hard-time check at QS root entry (recursive qsDepth > 0 already checked before recursing)
        ulong checkMask = _engine != null ? CheckMask : 511UL;
        if (TIsRoot.IsRoot && _engine != null && (_qsNodes & checkMask) == 0 && _engine.IsTimeUp())
        {
            _aborted = true;
            return 0;
        }

        bool hasPriorOccurrence = false;
        if (board.HalfmoveClock >= 4)
        {
            bool isRep = board.IsRepetition(ply, out hasPriorOccurrence);
            if (!TIsRoot.IsRoot && (board.IsFiftyMoveRule() || isRep))
            {
                return 0;
            }
        }

        ulong key = board.ZobristKey;
        int originalAlpha = alpha;

        // 1. Transposition Table probe
        TTEntry entry = default;
        bool ttHit = _tt != null && _tt.TryGet(key, out entry);
        Move ttMove = ttHit ? entry.BestMove : Move.Null;
        if (ttHit && !hasPriorOccurrence)
        {
            int ttScore = TTEntry.ScoreFromTt(entry.Score, ply);
            if (entry.Flags == TTFlags.Exact) return ttScore;
            if (entry.Flags == TTFlags.LowerBound && ttScore >= beta) return ttScore;
            if (entry.Flags == TTFlags.UpperBound && ttScore <= alpha) return ttScore;
        }

        bool inCheck = knownInCheck >= 0 ? knownInCheck != 0 : board.IsInCheck();

        // 2. Stand-pat evaluation (only when not in check)
        int rawEval = -Value.InfiniteValue;
        int standPat = -Value.InfiniteValue;
        if (!inCheck)
        {
            if (ttHit && entry.StaticEval != short.MinValue)
            {
                rawEval = entry.StaticEval;
            }
            else
            {
                rawEval = _evaluator.Evaluate(in board).Raw;
            }

            standPat = _correctionHistory != null
                ? _correctionHistory.GetAdjustedEval(in board, prev1Piece, prev1To, rawEval)
                : rawEval;

            if (ttHit && entry.Flags == TTFlags.LowerBound)
            {
                int ttScore = TTEntry.ScoreFromTt(entry.Score, ply);
                if (ttScore > standPat)
                {
                    standPat = ttScore;
                }
            }

            if (standPat >= beta)
            {
                return standPat;
            }

            if (standPat > alpha)
            {
                alpha = standPat;
            }

            // 3. Big Delta Pruning:
            // If stand-pat + Queen (900) < alpha and no pawns are about to promote and opponent has no queen to capture,
            // even the greatest capture cannot bridge the gap.
            if (standPat + DeltaMargin < alpha)
            {
                Color us = board.SideToMove;
                Color them = us.Opponent();
                ulong promoRank = us == Color.White ? Bitboard.Rank7 : Bitboard.Rank2;
                ulong ourPawns = board.Pawns & (us == Color.White ? board.White : board.Black);
                bool hasPromotingPawn = (ourPawns & promoRank) != 0;
                ulong enemyQueens = board.Queens & (them == Color.White ? board.White : board.Black);

                if (!hasPromotingPawn && enemyQueens == 0)
                {
                    return alpha;
                }
            }
        }

        // Safety cutoff on maximum QS depth
        if (ply >= MaxQsDepth)
        {
            return inCheck ? 0 : standPat;
        }

        Move bestMove = Move.Null;
        // 4. Generate legal moves
        Unsafe.SkipInit(out MoveList moves);
        moves.Clear();

        bool genAll = inCheck || (TIsRoot.IsRoot && EnableQsChecks);
        if (genAll)
        {
            MoveGenerator.GenerateLegalMoves(in board, ref moves);
            if (moves.Count == 0)
            {
                // If in check and no moves exist, it is checkmate; if not in check, stalemate
                return inCheck ? -(Value.MateValue - ply) : 0;
            }
        }
        else
        {
            MoveGenerator.GenerateLegalCaptures(in board, ref moves);
        }

        // 5. Filter and score candidate moves into compact arrays
        Unsafe.SkipInit(out IndexBuffer128 candidateIndices);
        Unsafe.SkipInit(out ScoreBuffer128 candidateScores);
        int candidateCount = 0;

        // Precompute direct-check target masks and discovered-check blocker mask once for QS root quiet-check filtering
        ulong checkPawn = 0UL, checkKnight = 0UL, checkBishop = 0UL, checkRook = 0UL, dcCandidateMask = 0UL;
        bool checkMasksReady = false;
        if (!inCheck && EnableQsChecks && TIsRoot.IsRoot)
        {
            Color us = board.SideToMove;
            Color them = us.Opponent();
            ulong enemyKingBb = board.Kings & (them == Color.White ? board.White : board.Black);
            if (enemyKingBb != 0)
            {
                Square ekSq = Bitboard.Lsb(enemyKingBb);
                int ek = (byte)ekSq;
                ulong occ = board.Occupied;
                ulong usPieces = us == Color.White ? board.White : board.Black;

                checkPawn = us == Color.White ? Bitboard.BlackPawnAttacks[ek] : Bitboard.WhitePawnAttacks[ek];
                checkKnight = Bitboard.KnightAttacks[ek];
                checkBishop = MagicBitboards.GetBishopAttacks(ekSq, occ);
                checkRook = MagicBitboards.GetRookAttacks(ekSq, occ);

                if ((usPieces & (board.Bishops | board.Queens) & Bitboard.GetBishopRays(ekSq)) != 0)
                {
                    dcCandidateMask |= checkBishop;
                }
                if ((usPieces & (board.Rooks | board.Queens) & Bitboard.GetRookRays(ekSq)) != 0)
                {
                    dcCandidateMask |= checkRook;
                }
                checkMasksReady = true;
            }
        }

        int deltaSafetyMargin = DeltaSafetyMargin;
        int seeHistDiv = SeeHistDiv;
        int contBase1 = (inCheck && _continuationHistory != null && prev1Piece != Piece.None && prev1To != Square.None)
            ? ContinuationHistory.GetBaseOffset(prev1Piece, prev1To)
            : -1;

        for (int i = 0; i < moves.Count; i++)
        {
            Move m = moves[i];
            int moveScore;

            if (!inCheck)
            {
                if (!m.IsCapture && !m.IsPromotion)
                {
                    // Checks in Quiescence Search: only at QS root (qsDepth == 0) with non-negative SEE
                    if (!EnableQsChecks || !TIsRoot.IsRoot) continue;

                    if (checkMasksReady && !m.IsCastling)
                    {
                        ulong toBit = 1UL << (byte)m.To;
                        PieceType pt = board.GetPieceAt(m.From).Type();
                        bool directCheck = pt switch
                        {
                            PieceType.Pawn => (checkPawn & toBit) != 0,
                            PieceType.Knight => (checkKnight & toBit) != 0,
                            PieceType.Bishop => (checkBishop & toBit) != 0,
                            PieceType.Rook => (checkRook & toBit) != 0,
                            PieceType.Queen => ((checkBishop | checkRook) & toBit) != 0,
                            _ => false
                        };
                        if (!directCheck)
                        {
                            if ((dcCandidateMask & (1UL << (byte)m.From)) == 0 || !GivesCheck(ref board, m))
                            {
                                continue;
                            }
                        }
                    }
                    else if (!GivesCheck(ref board, m))
                    {
                        continue;
                    }

                    int see = StaticExchangeEvaluator.Evaluate(in board, m);
                    if (see < 0) continue;

                    moveScore = 1000 + see;
                }
                else
                {
                    Piece moved = board.GetPieceAt(m.From);
                    Piece captured = m.Type == MoveType.EnPassant
                        ? PieceExtensions.Create(board.SideToMove.Opponent(), PieceType.Pawn)
                        : board.GetPieceAt(m.To);

                    // Move-level Delta Pruning
                    if (!m.IsPromotion)
                    {
                        int victimVal = captured != Piece.None
                            ? StaticExchangeEvaluator.GetPieceValue(captured.Type())
                            : 0;

                        if (standPat + victimVal + deltaSafetyMargin < alpha)
                        {
                            continue;
                        }
                    }

                    // SEE pruning: discard losing captures in quiescence (with tiny CaptureHistory adjustment)
                    int capHist = _captureHistory != null ? _captureHistory.GetScore(moved, m.To, captured) : 0;
                    int see = StaticExchangeEvaluator.Evaluate(in board, m);
                    int seeHistAdj = seeHistDiv == 64 ? (capHist >> 6) : (capHist / seeHistDiv);
                    if (see < -seeHistAdj) continue;

                    moveScore = MovePicker.GetMvvLva(moved, captured, m) + see;
                }
            }
            else
            {
                // In check: search all legal evasions, ordering captures by MVV-LVA + CaptureHistory
                // and quiet evasions by Butterfly + 1-ply Continuation History.
                Piece moved = board.GetPieceAt(m.From);
                if (m.IsCapture)
                {
                    Piece captured = m.Type == MoveType.EnPassant
                        ? PieceExtensions.Create(board.SideToMove.Opponent(), PieceType.Pawn)
                        : board.GetPieceAt(m.To);
                    int capHist = _captureHistory != null ? _captureHistory.GetScore(moved, m.To, captured) : 0;
                    moveScore = MovePicker.GetMvvLva(moved, captured, m) + 50_000 + capHist;
                }
                else
                {
                    int hist = _history != null ? _history.GetScore(board.SideToMove, m, 0UL) : 0;
                    int cont = contBase1 >= 0
                        ? _continuationHistory!.Get1PlyAt(contBase1, moved, m.To)
                        : 0;
                    moveScore = hist + cont;
                }
            }

            if (m == ttMove)
            {
                moveScore = 1_000_000;
            }

            Unsafe.Add(ref Unsafe.As<IndexBuffer128, byte>(ref candidateIndices), candidateCount) = (byte)i;
            Unsafe.Add(ref Unsafe.As<ScoreBuffer128, int>(ref candidateScores), candidateCount) = (moveScore << 8) | (255 - candidateCount);
            candidateCount++;
        }

        if (candidateCount == 0)
        {
            return !inCheck ? standPat : alpha;
        }

        // 6. Search candidates in MVV-LVA order using tie-preserving swap-to-front selection sort
        ref byte idxRef = ref Unsafe.As<IndexBuffer128, byte>(ref candidateIndices);
        ref int scoreRef = ref Unsafe.As<ScoreBuffer128, int>(ref candidateScores);
        for (int step = 0; step < candidateCount; step++)
        {
            int bestSlot = step;
            int bestScore = Unsafe.Add(ref scoreRef, step);

            for (int i = step + 1; i < candidateCount; i++)
            {
                int sc = Unsafe.Add(ref scoreRef, i);
                if (sc > bestScore)
                {
                    bestScore = sc;
                    bestSlot = i;
                }
            }

            if (bestSlot != step)
            {
                Unsafe.Add(ref scoreRef, bestSlot) = Unsafe.Add(ref scoreRef, step);
                byte tmpIdx = Unsafe.Add(ref idxRef, bestSlot);
                Unsafe.Add(ref idxRef, bestSlot) = Unsafe.Add(ref idxRef, step);
                Unsafe.Add(ref idxRef, step) = tmpIdx;
            }

            if (((++_qsNodes) & checkMask) == 0)
            {
                if (_engine != null ? _engine.IsTimeUp() : (_isTimeUp != null && _isTimeUp()))
                {
                    _aborted = true;
                    return 0;
                }
            }

            Move move = moves[Unsafe.Add(ref idxRef, step)];

            Piece movedPiece = board.GetPieceAt(move.From);
            board.MakeMove(move, out BoardState state, movedPiece);
            SearchTrace?.WriteEdge(key, board.ZobristKey, move);
            _tt?.Prefetch(board.ZobristKey);
            _incEval?.PushMove(move, movedPiece, state.CapturedPiece, in board);

            int score = -SearchCore<QsInner>(ref board, -beta, -alpha, ply + 1, qsDepth + 1, -1, movedPiece, move.To);

            board.UnmakeMove(move, in state, movedPiece);
            _incEval?.RollbackTo(ply);

            if (_aborted || (_engine != null && _engine._stopped))
            {
                _aborted = true;
                return 0;
            }

            if (score >= beta)
            {
                short evalShort = TTEntry.ClampEval(rawEval);
                _tt?.Store(key, move, 0, TTEntry.ScoreToTt(beta, ply), _tt.CurrentAge, TTFlags.LowerBound, evalShort);
                return beta;
            }

            if (score > alpha)
            {
                alpha = score;
                bestMove = move;
            }
        }

        TTFlags flag = (alpha > originalAlpha) ? TTFlags.Exact : TTFlags.UpperBound;
        short finalEvalShort = TTEntry.ClampEval(rawEval);
        _tt?.Store(key, bestMove, 0, TTEntry.ScoreToTt(alpha, ply), _tt.CurrentAge, flag, finalEvalShort);
        return alpha;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool GivesCheck(ref Board board, Move m) => board.GivesCheck(m);
}
