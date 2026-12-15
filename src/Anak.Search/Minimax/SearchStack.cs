using System.Runtime.CompilerServices;
using Anak.Core;

namespace Anak.Search;

/// <summary>
/// Per-ply search information stored on the search stack.
/// Contains move history, killer moves, singular extension exclusions, and static evaluations.
/// </summary>
public struct SearchStack
{
    /// <summary>
    /// Static evaluation of the position before move making.
    /// </summary>
    public int StaticEval;

    /// <summary>
    /// Current move being searched at this ply.
    /// </summary>
    public Move CurrentMove;

    /// <summary>
    /// Move excluded from search at this node (used for Singular Extensions).
    /// </summary>
    public Move ExcludedMove;

    /// <summary>
    /// Primary killer move at this ply (quiet move that caused a beta cutoff).
    /// </summary>
    public Move Killer0;

    /// <summary>
    /// Secondary killer move at this ply.
    /// </summary>
    public Move Killer1;

    /// <summary>
    /// Number of legal moves played/searched at this ply.
    /// </summary>
    public short MoveCount;

    /// <summary>
    /// Piece being moved by CurrentMove.
    /// </summary>
    public Piece MovedPiece;

    /// <summary>
    /// Indicates whether the side to move is in check at this ply.
    /// </summary>
    public bool InCheck;

    /// <summary>
    /// LMR reduction applied to the current move at this ply (for hindsight adjustments).
    /// </summary>
    public byte LmrReduction;

    /// <summary>
    /// Consecutive first-move ("heavy edge") chain length leading into this ply.
    /// </summary>
    public byte CriticalChain;

    /// <summary>
    /// Resets all fields in the stack frame.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Reset()
    {
        StaticEval = -Value.InfiniteValue;
        CurrentMove = Move.Null;
        ExcludedMove = Move.Null;
        Killer0 = Move.Null;
        Killer1 = Move.Null;
        MoveCount = 0;
        MovedPiece = Piece.None;
        InCheck = false;
        LmrReduction = 0;
        CriticalChain = 0;
    }

    /// <summary>
    /// Adds a quiet move as a killer move, shifting the primary killer to secondary.
    /// </summary>
    /// <param name="move">The quiet move that caused a beta cutoff.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void AddKiller(Move move)
    {
        if (Killer0 != move)
        {
            Killer1 = Killer0;
            Killer0 = move;
        }
    }
}
