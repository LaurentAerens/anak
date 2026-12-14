using System.Runtime.CompilerServices;
using Anak.Core;

namespace Anak.Search;

[InlineArray(256)]
public struct ScoreBuffer
{
    private int _element0;
}

[InlineArray(128)]
public struct ScoreBuffer128
{
    private int _element0;
}

[InlineArray(256)]
public struct ShortBuffer256
{
    private short _element0;
}

[InlineArray(32)]
public struct MoveBuffer32
{
    private Move _element0;
}

[InlineArray(64)]
public struct MoveBuffer64
{
    private Move _element0;
}

[InlineArray(64)]
public struct ShortBuffer64
{
    private short _element0;
}

[InlineArray(128)]
public struct IndexBuffer128
{
    private byte _element0;
}

[InlineArray(4)]
public struct PickedBitmask
{
    private ulong _element0;
}

public enum MovePickerStage : byte
{
    TtMove = 0,
    GoodCaptures = 1,
    Killer0 = 2,
    Killer1 = 3,
    CounterMove = 4,
    ContinuationMoves = 5,
    QuietMoves = 6,
    BadCaptures = 7,
    Done = 8
}

/// <summary>
/// Zero-allocation staged move picker.
/// Orders moves progressively across 6 distinct stages:
/// 1. TT Move (Hash move)
/// 2. Good Captures (SEE >= 0, sorted by MVV-LVA score + CaptureHistory)
/// 3. Killer 0 and Killer 1
/// 4. Countermove & 1-ply/2-ply Continuation History moves
/// 5. Quiet moves (sorted by Butterfly History)
/// 6. Bad Captures (SEE < 0)
/// </summary>
[SkipLocalsInit]
public ref struct MovePicker
{
    private readonly ref readonly Board _board;
    private readonly Move _ttMove;
    private readonly Move _killer0;
    private readonly Move _killer1;
    private readonly Move _counterMove;
    private readonly HistoryTable? _history;
    private readonly CaptureHistory? _captureHistory;
    private readonly ContinuationHistory? _continuationHistory;
    private readonly int _prev1Offset;
    private readonly int _prev2Offset;
    private readonly int _prev4Offset;
    private readonly bool _inCheck;

    private MoveList _legalMoves;
    private ScoreBuffer _scores;
    private ShortBuffer256 _seeScores;
    private IndexBuffer128 _goodCaptureIndices;
    private int _goodCaptureCount;
    private int _goodCaptureCursor;
    private MoveBuffer64 _badCaptureMoves;
    private ShortBuffer64 _badCaptureSee;
    private int _badCaptureCount;
    private IndexBuffer128 _quietIndices;
    private int _quietCount;
    private int _quietCursor;
    private MovePickerStage _stage;
    private bool _capturesScored;
    private bool _contScored;
    private bool _quietsScored;
    private bool _capturesGenerated;
    private bool _allMovesGenerated;
    private bool _ttMovePicked;
    private bool _killer0Picked;
    private bool _killer1Picked;
    private bool _counterMovePicked;
    private ulong _enemyThreats;
    private bool _threatsComputed;

    /// <summary>
    /// Gets the stage in which the current move was picked.
    /// </summary>
    public MovePickerStage CurrentStage { get; private set; }

    /// <summary>
    /// Gets the Static Exchange Evaluation (SEE) score of the current picked move, if evaluated.
    /// </summary>
    public int CurrentSee { get; private set; }

    // 256-bit bitmask tracking picked moves
    private PickedBitmask _picked;

    public MovePicker(
        in Board board,
        Move ttMove,
        Move killer0,
        Move killer1,
        Move counterMove,
        HistoryTable? history,
        CaptureHistory? captureHistory,
        ContinuationHistory? continuationHistory,
        Piece prev1Piece = Piece.None,
        Square prev1To = Square.None,
        Piece prev2Piece = Piece.None,
        Square prev2To = Square.None,
        bool? inCheck = null)
    {
        _board = ref board;
        _ttMove = ttMove;
        _killer0 = killer0;
        _killer1 = killer1;
        _counterMove = counterMove;
        _history = history;
        _captureHistory = captureHistory;
        _continuationHistory = continuationHistory;
        _prev1Offset = ContinuationHistory.GetBaseOffset(prev1Piece, prev1To);
        _prev2Offset = ContinuationHistory.GetBaseOffset(prev2Piece, prev2To);
        _prev4Offset = -1;
        _inCheck = inCheck ?? board.IsInCheck();

        Unsafe.SkipInit(out _legalMoves);
        _legalMoves.Clear();
        _capturesGenerated = false;
        _allMovesGenerated = false;
        _ttMovePicked = false;

        Unsafe.SkipInit(out _scores);
        Unsafe.SkipInit(out _seeScores);
        Unsafe.SkipInit(out _goodCaptureIndices);
        _goodCaptureCount = 0;
        _goodCaptureCursor = 0;
        Unsafe.SkipInit(out _badCaptureMoves);
        Unsafe.SkipInit(out _badCaptureSee);
        _badCaptureCount = 0;
        Unsafe.SkipInit(out _quietIndices);
        _quietCount = 0;
        _quietCursor = 0;
        _stage = MovePickerStage.TtMove;
        _capturesScored = false;
        _contScored = false;
        _quietsScored = false;
        _picked = default;
        CurrentStage = MovePickerStage.TtMove;
        CurrentSee = int.MinValue;
        _enemyThreats = 0UL;
        _threatsComputed = false;
    }

    public MovePicker(
        in Board board,
        Move ttMove,
        Move killer0,
        Move killer1,
        Move counterMove,
        HistoryTable? history,
        CaptureHistory? captureHistory,
        ContinuationHistory? continuationHistory,
        int prev1Offset,
        int prev2Offset,
        bool inCheck,
        int prev4Offset = -1)
    {
        _board = ref board;
        _ttMove = ttMove;
        _killer0 = killer0;
        _killer1 = killer1;
        _counterMove = counterMove;
        _history = history;
        _captureHistory = captureHistory;
        _continuationHistory = continuationHistory;
        _prev1Offset = prev1Offset;
        _prev2Offset = prev2Offset;
        _prev4Offset = prev4Offset;
        _inCheck = inCheck;

        Unsafe.SkipInit(out _legalMoves);
        _legalMoves.Clear();
        _capturesGenerated = false;
        _allMovesGenerated = false;
        _ttMovePicked = false;

        Unsafe.SkipInit(out _scores);
        Unsafe.SkipInit(out _seeScores);
        Unsafe.SkipInit(out _goodCaptureIndices);
        _goodCaptureCount = 0;
        _goodCaptureCursor = 0;
        Unsafe.SkipInit(out _badCaptureMoves);
        Unsafe.SkipInit(out _badCaptureSee);
        _badCaptureCount = 0;
        Unsafe.SkipInit(out _quietIndices);
        _quietCount = 0;
        _quietCursor = 0;
        _stage = MovePickerStage.TtMove;
        _capturesScored = false;
        _contScored = false;
        _quietsScored = false;
        _picked = default;
        CurrentStage = MovePickerStage.TtMove;
        CurrentSee = int.MinValue;
        _enemyThreats = 0UL;
        _threatsComputed = false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ulong GetEnemyThreats()
    {
        if (!_threatsComputed)
        {
            _enemyThreats = HistoryTable.ComputeEnemyPawnThreats(in _board);
            _threatsComputed = true;
        }
        return _enemyThreats;
    }

    public MovePicker(
        in Board board,
        Move ttMove = default,
        Move killer0 = default,
        Move killer1 = default,
        HistoryTable? history = null)
        : this(in board, ttMove, killer0, killer1, Move.Null, history, null, null)
    {
    }

    public int MoveCount
    {
        get
        {
            EnsureAllMovesGenerated();
            return _legalMoves.Count;
        }
    }

    public readonly MovePickerStage Stage => _stage;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void EnsureCapturesGenerated()
    {
        if (_capturesGenerated || _allMovesGenerated) return;
        if (_inCheck)
        {
            EnsureAllMovesGenerated();
            return;
        }
        _capturesGenerated = true;
        _legalMoves.Clear();
        MoveGenerator.GenerateLegalCaptures(in _board, ref _legalMoves);
        MarkSpecialMovesPicked();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void EnsureAllMovesGenerated()
    {
        if (_allMovesGenerated) return;
        _allMovesGenerated = true;

        if (_capturesGenerated)
        {
            MoveGenerator.GenerateLegalQuiets(in _board, ref _legalMoves);
        }
        else
        {
            _legalMoves.Clear();
            MoveGenerator.GenerateLegalMoves(in _board, ref _legalMoves);
            _picked = default;
        }

        MarkSpecialMovesPicked();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void MarkSpecialMovesPicked()
    {
        if (_ttMovePicked && !_ttMove.IsNull)
        {
            int ttIdx = FindMove(_ttMove);
            if (ttIdx >= 0) MarkPicked(ttIdx);
        }
        if (_killer0Picked && !_killer0.IsNull)
        {
            int k0Idx = FindMove(_killer0);
            if (k0Idx >= 0) MarkPicked(k0Idx);
        }
        if (_killer1Picked && !_killer1.IsNull)
        {
            int k1Idx = FindMove(_killer1);
            if (k1Idx >= 0) MarkPicked(k1Idx);
        }
        if (_counterMovePicked && !_counterMove.IsNull)
        {
            int cmIdx = FindMove(_counterMove);
            if (cmIdx >= 0) MarkPicked(cmIdx);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private readonly bool IsPicked(int index)
    {
        return (Unsafe.Add(ref Unsafe.As<PickedBitmask, ulong>(ref Unsafe.AsRef(in _picked)), index >> 6) & (1UL << (index & 63))) != 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void MarkPicked(int index)
    {
        Unsafe.Add(ref Unsafe.As<PickedBitmask, ulong>(ref _picked), index >> 6) |= 1UL << (index & 63);
    }

    /// <summary>
    /// Gets the next move in the staged move ordering.
    /// Returns true if a move was picked, false if no more moves.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public bool Next(out Move move)
    {
        while (_stage != MovePickerStage.Done)
        {
            switch (_stage)
            {
                case MovePickerStage.TtMove:
                    _stage = MovePickerStage.GoodCaptures;
                    if (!_ttMove.IsNull && _board.IsLegal(_ttMove))
                    {
                        _ttMovePicked = true;
                        if (_allMovesGenerated || _capturesGenerated)
                        {
                            int ttIdx = FindMove(_ttMove);
                            if (ttIdx >= 0) MarkPicked(ttIdx);
                        }
                        CurrentStage = MovePickerStage.TtMove;
                        CurrentSee = int.MinValue;
                        move = _ttMove;
                        return true;
                    }
                    break;

                case MovePickerStage.GoodCaptures:
                    EnsureCapturesGenerated();
                    if (!_capturesScored)
                    {
                        ScoreCaptures();
                        _capturesScored = true;
                    }

                    int bestCapIdx = PickBestGoodCapture();
                    if (bestCapIdx >= 0)
                    {
                        MarkPicked(bestCapIdx);
                        CurrentStage = MovePickerStage.GoodCaptures;
                        CurrentSee = _seeScores[bestCapIdx];
                        move = _legalMoves[bestCapIdx];
                        return true;
                    }

                    _stage = MovePickerStage.Killer0;
                    break;

                case MovePickerStage.Killer0:
                    _stage = MovePickerStage.Killer1;
                    if (!_killer0.IsNull && !_killer0.IsCapture && !_killer0.IsPromotion && _killer0 != _ttMove && _board.IsLegal(_killer0))
                    {
                        _killer0Picked = true;
                        if (_allMovesGenerated)
                        {
                            int k0Idx = FindMove(_killer0);
                            if (k0Idx >= 0) MarkPicked(k0Idx);
                        }
                        CurrentStage = MovePickerStage.Killer0;
                        CurrentSee = int.MinValue;
                        move = _killer0;
                        return true;
                    }
                    break;

                case MovePickerStage.Killer1:
                    _stage = MovePickerStage.CounterMove;
                    if (!_killer1.IsNull && !_killer1.IsCapture && !_killer1.IsPromotion && _killer1 != _ttMove && _killer1 != _killer0 && _board.IsLegal(_killer1))
                    {
                        _killer1Picked = true;
                        if (_allMovesGenerated)
                        {
                            int k1Idx = FindMove(_killer1);
                            if (k1Idx >= 0) MarkPicked(k1Idx);
                        }
                        CurrentStage = MovePickerStage.Killer1;
                        CurrentSee = int.MinValue;
                        move = _killer1;
                        return true;
                    }
                    break;

                case MovePickerStage.CounterMove:
                    _stage = MovePickerStage.ContinuationMoves;
                    if (!_counterMove.IsNull && !_counterMove.IsCapture && !_counterMove.IsPromotion &&
                        _counterMove != _ttMove && _counterMove != _killer0 && _counterMove != _killer1 && _board.IsLegal(_counterMove))
                    {
                        _counterMovePicked = true;
                        if (_allMovesGenerated)
                        {
                            int cmIdx = FindMove(_counterMove);
                            if (cmIdx >= 0) MarkPicked(cmIdx);
                        }
                        CurrentStage = MovePickerStage.CounterMove;
                        CurrentSee = int.MinValue;
                        move = _counterMove;
                        return true;
                    }
                    break;

                case MovePickerStage.ContinuationMoves:
                    EnsureAllMovesGenerated();
                    int bestContIdx = PickBestContinuationMove();
                    if (bestContIdx >= 0)
                    {
                        MarkPicked(bestContIdx);
                        CurrentStage = MovePickerStage.ContinuationMoves;
                        CurrentSee = int.MinValue;
                        move = _legalMoves[bestContIdx];
                        return true;
                    }

                    _stage = MovePickerStage.QuietMoves;
                    break;

                case MovePickerStage.QuietMoves:
                    EnsureAllMovesGenerated();
                    if (!_quietsScored)
                    {
                        ScoreQuiets();
                        _quietsScored = true;
                    }

                    int bestQuietIdx = PickBestQuiet();
                    if (bestQuietIdx >= 0)
                    {
                        MarkPicked(bestQuietIdx);
                        CurrentStage = MovePickerStage.QuietMoves;
                        CurrentSee = int.MinValue;
                        move = _legalMoves[bestQuietIdx];
                        return true;
                    }

                    _stage = MovePickerStage.BadCaptures;
                    break;

                case MovePickerStage.BadCaptures:
                    if (!_capturesScored)
                    {
                        EnsureCapturesGenerated();
                        ScoreCaptures();
                        _capturesScored = true;
                    }

                    int bestBadSlot = PickBestBadCaptureSlot();
                    if (bestBadSlot >= 0)
                    {
                        CurrentStage = MovePickerStage.BadCaptures;
                        CurrentSee = _badCaptureSee[bestBadSlot];
                        _badCaptureSee[bestBadSlot] = short.MinValue;
                        move = _badCaptureMoves[bestBadSlot];
                        return true;
                    }

                    _stage = MovePickerStage.Done;
                    break;
            }
        }

        CurrentStage = MovePickerStage.Done;
        CurrentSee = int.MinValue;
        move = Move.Null;
        return false;
    }

    /// <summary>
    /// Gets the next move, returning <see cref="Move.Null"/> if no more moves remain.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Move Next()
    {
        return Next(out Move move) ? move : Move.Null;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private readonly int FindMove(Move move)
    {
        for (int i = 0; i < _legalMoves.Count; i++)
        {
            if (_legalMoves[i] == move) return i;
        }
        return -1;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void ScoreCaptures()
    {
        _goodCaptureCount = 0;
        _goodCaptureCursor = 0;
        _badCaptureCount = 0;
        CaptureHistory? capHist = _captureHistory;
        ref int scoresRef = ref Unsafe.As<ScoreBuffer, int>(ref _scores);
        ref short seeRef = ref Unsafe.As<ShortBuffer256, short>(ref _seeScores);
        ref byte goodIdxRef = ref Unsafe.As<IndexBuffer128, byte>(ref _goodCaptureIndices);
        ref Move badMovesRef = ref Unsafe.As<MoveBuffer64, Move>(ref _badCaptureMoves);
        ref short badSeeRef = ref Unsafe.As<ShortBuffer64, short>(ref _badCaptureSee);
        int count = _legalMoves.Count;

        for (int i = 0; i < count; i++)
        {
            if (IsPicked(i)) continue;
            Move m = _legalMoves[i];
            if (m.IsQuiet) continue;

            Piece moved = _board.GetPieceAt(m.From);
            Piece captured = m.Type == MoveType.EnPassant
                ? PieceExtensions.Create(_board.SideToMove.Opponent(), PieceType.Pawn)
                : _board.GetPieceAt(m.To);

            int see = StaticExchangeEvaluator.Evaluate(in _board, m);
            Unsafe.Add(ref seeRef, i) = (short)see;
            if (see >= 0)
            {
                int score = GetMvvLva(moved, captured, m);
                if (capHist != null)
                {
                    score += capHist.GetScore(moved, m.To, captured) / 16;
                }
                int slot = _goodCaptureCount++;
                Unsafe.Add(ref scoresRef, i) = (Math.Max(0, score) << 8) | (255 - slot);
                Unsafe.Add(ref goodIdxRef, slot) = (byte)i;
            }
            else if (_badCaptureCount < 64)
            {
                int badSlot = _badCaptureCount++;
                Unsafe.Add(ref badMovesRef, badSlot) = m;
                Unsafe.Add(ref badSeeRef, badSlot) = (short)see;
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int PickBestGoodCapture()
    {
        int cursor = _goodCaptureCursor;
        int count = _goodCaptureCount;
        if (cursor >= count) return -1;

        ref byte goodIdxRef = ref Unsafe.As<IndexBuffer128, byte>(ref _goodCaptureIndices);
        ref int scoresRef = ref Unsafe.As<ScoreBuffer, int>(ref _scores);

        int bestJ = cursor;
        int bestIdx = Unsafe.Add(ref goodIdxRef, cursor);
        int bestScore = Unsafe.Add(ref scoresRef, bestIdx);

        for (int j = cursor + 1; j < count; j++)
        {
            int i = Unsafe.Add(ref goodIdxRef, j);
            int score = Unsafe.Add(ref scoresRef, i);
            if (score > bestScore)
            {
                bestScore = score;
                bestIdx = i;
                bestJ = j;
            }
        }

        if (bestJ != cursor)
        {
            Unsafe.Add(ref goodIdxRef, bestJ) = Unsafe.Add(ref goodIdxRef, cursor);
            Unsafe.Add(ref goodIdxRef, cursor) = (byte)bestIdx;
        }
        _goodCaptureCursor = cursor + 1;
        return bestIdx;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int PickBestContinuationMove()
    {
        ContinuationHistory? contHist = _continuationHistory;
        if (contHist == null || (_prev1Offset < 0 && _prev2Offset < 0 && _prev4Offset < 0))
        {
            return -1;
        }

        ref byte quietIdxRef = ref Unsafe.As<IndexBuffer128, byte>(ref _quietIndices);
        ref int scoresRef = ref Unsafe.As<ScoreBuffer, int>(ref _scores);

        if (!_contScored)
        {
            _contScored = true;
            _quietCount = 0;
            _quietCursor = 0;
            ref short s1 = ref contHist.Get1PlySliceOrZero(_prev1Offset);
            ref short s2 = ref contHist.Get2PlySliceOrZero(_prev2Offset);
            ref short s4 = ref contHist.Get4PlySliceOrZero(_prev4Offset);
            int count = _legalMoves.Count;
            for (int i = 0; i < count; i++)
            {
                if (IsPicked(i)) continue;
                Move m = _legalMoves[i];
                if (m.IsTactical) continue;

                Piece moved = _board.GetPieceAt(m.From);
                int idx = ((int)moved << 6) | (int)m.To;
                int contScore = Unsafe.Add(ref s1, idx) + Unsafe.Add(ref s2, idx) + (Unsafe.Add(ref s4, idx) >> 1);
                if (contScore > 0)
                {
                    int slot = _quietCount++;
                    Unsafe.Add(ref scoresRef, i) = (contScore << 8) | (255 - slot);
                    Unsafe.Add(ref quietIdxRef, slot) = (byte)i;
                }
            }
        }

        int cursor = _quietCursor;
        int qCount = _quietCount;
        if (cursor >= qCount) return -1;

        int bestJ = cursor;
        int bestIdx = Unsafe.Add(ref quietIdxRef, cursor);
        int bestScore = Unsafe.Add(ref scoresRef, bestIdx);

        for (int j = cursor + 1; j < qCount; j++)
        {
            int i = Unsafe.Add(ref quietIdxRef, j);
            int contScore = Unsafe.Add(ref scoresRef, i);
            if (contScore > bestScore)
            {
                bestScore = contScore;
                bestIdx = i;
                bestJ = j;
            }
        }

        if (bestJ != cursor)
        {
            Unsafe.Add(ref quietIdxRef, bestJ) = Unsafe.Add(ref quietIdxRef, cursor);
            Unsafe.Add(ref quietIdxRef, cursor) = (byte)bestIdx;
        }
        _quietCursor = cursor + 1;
        return bestIdx;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void ScoreQuiets()
    {
        _quietCount = 0;
        _quietCursor = 0;
        Color side = _board.SideToMove;
        HistoryTable? history = _history;
        ulong enemyThreats = history != null ? GetEnemyThreats() : 0UL;
        ContinuationHistory? contHist = (_prev1Offset >= 0 || _prev2Offset >= 0 || _prev4Offset >= 0) ? _continuationHistory : null;
        ref byte quietIdxRef = ref Unsafe.As<IndexBuffer128, byte>(ref _quietIndices);
        ref int scoresRef = ref Unsafe.As<ScoreBuffer, int>(ref _scores);
        int count = _legalMoves.Count;

        if (contHist != null)
        {
            ref short s1 = ref contHist.Get1PlySliceOrZero(_prev1Offset);
            ref short s2 = ref contHist.Get2PlySliceOrZero(_prev2Offset);
            ref short s4 = ref contHist.Get4PlySliceOrZero(_prev4Offset);
            for (int i = 0; i < count; i++)
            {
                if (IsPicked(i)) continue;
                Move m = _legalMoves[i];
                if (m.IsTactical) continue;

                int score = history != null ? history.GetScore(side, m, enemyThreats) : 0;
                Piece moved = _board.GetPieceAt(m.From);
                int idx = ((int)moved << 6) | (int)m.To;
                score += Unsafe.Add(ref s1, idx) + Unsafe.Add(ref s2, idx) + (Unsafe.Add(ref s4, idx) >> 1);
                int slot = _quietCount++;
                Unsafe.Add(ref scoresRef, i) = (score << 8) | (255 - slot);
                Unsafe.Add(ref quietIdxRef, slot) = (byte)i;
            }
        }
        else
        {
            for (int i = 0; i < count; i++)
            {
                if (IsPicked(i)) continue;
                Move m = _legalMoves[i];
                if (m.IsTactical) continue;

                int score = history != null ? history.GetScore(side, m, enemyThreats) : 0;
                int slot = _quietCount++;
                Unsafe.Add(ref scoresRef, i) = (score << 8) | (255 - slot);
                Unsafe.Add(ref quietIdxRef, slot) = (byte)i;
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int PickBestQuiet()
    {
        int cursor = _quietCursor;
        int qCount = _quietCount;
        if (cursor >= qCount) return -1;

        ref byte quietIdxRef = ref Unsafe.As<IndexBuffer128, byte>(ref _quietIndices);
        ref int scoresRef = ref Unsafe.As<ScoreBuffer, int>(ref _scores);

        int bestJ = cursor;
        int bestIdx = Unsafe.Add(ref quietIdxRef, cursor);
        int bestScore = Unsafe.Add(ref scoresRef, bestIdx);

        for (int j = cursor + 1; j < qCount; j++)
        {
            int i = Unsafe.Add(ref quietIdxRef, j);
            int score = Unsafe.Add(ref scoresRef, i);
            if (score > bestScore)
            {
                bestScore = score;
                bestIdx = i;
                bestJ = j;
            }
        }

        if (bestJ != cursor)
        {
            Unsafe.Add(ref quietIdxRef, bestJ) = Unsafe.Add(ref quietIdxRef, cursor);
            Unsafe.Add(ref quietIdxRef, cursor) = (byte)bestIdx;
        }
        _quietCursor = cursor + 1;
        return bestIdx;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private readonly int PickBestBadCaptureSlot()
    {
        int bestSlot = -1;
        int bestSee = short.MinValue;
        ref short badSeeRef = ref Unsafe.As<ShortBuffer64, short>(ref Unsafe.AsRef(in _badCaptureSee));

        for (int j = 0; j < _badCaptureCount; j++)
        {
            int see = Unsafe.Add(ref badSeeRef, j);
            if (see > bestSee)
            {
                bestSee = see;
                bestSlot = j;
            }
        }

        return bestSlot;
    }

    /// <summary>
    /// Computes MVV-LVA score for a capture or promotion move using pre-retrieved pieces.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int GetMvvLva(Piece movedPiece, Piece capturedPiece, Move move)
    {
        int victimVal = capturedPiece != Piece.None
            ? StaticExchangeEvaluator.GetPieceValue(capturedPiece.Type())
            : 0;

        int attackerVal = movedPiece != Piece.None
            ? StaticExchangeEvaluator.GetPieceValue(movedPiece.Type())
            : 0;

        int score = (victimVal * 100) - attackerVal;

        if (move.IsPromotion)
        {
            score += StaticExchangeEvaluator.GetPieceValue(move.PromotionPieceType) * 100;
        }

        return score;
    }

    /// <summary>
    /// Computes MVV-LVA score for a capture or promotion move.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int GetMvvLva(in Board board, Move move)
    {
        Piece movedPiece = board.GetPieceAt(move.From);
        Piece capturedPiece = move.Type == MoveType.EnPassant
            ? PieceExtensions.Create(board.SideToMove.Opponent(), PieceType.Pawn)
            : board.GetPieceAt(move.To);

        return GetMvvLva(movedPiece, capturedPiece, move);
    }
}
