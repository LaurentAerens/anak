using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Anak.Core;

[InlineArray(256)]
public struct MoveBuffer
{
    private Move _element0;
}

public ref struct MoveList
{
    public const int MaxMoves = 256;
    private MoveBuffer _buffer;
    private int _count;

    public int Count
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _count;
    }

    public Move this[int index]
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => Unsafe.Add(ref Unsafe.As<MoveBuffer, Move>(ref _buffer), index);
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        set => Unsafe.Add(ref Unsafe.As<MoveBuffer, Move>(ref _buffer), index) = value;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Add(Move move)
    {
        Unsafe.Add(ref Unsafe.As<MoveBuffer, Move>(ref _buffer), _count++) = move;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Clear()
    {
        _count = 0;
    }

    [UnscopedRef]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Span<Move> AsSpan() => MemoryMarshal.CreateSpan(ref Unsafe.As<MoveBuffer, Move>(ref _buffer), _count);

    [UnscopedRef]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ReadOnlySpan<Move> AsReadOnlySpan() => MemoryMarshal.CreateReadOnlySpan(ref Unsafe.As<MoveBuffer, Move>(ref _buffer), _count);

    [UnscopedRef]
    public Span<Move>.Enumerator GetEnumerator() => AsSpan().GetEnumerator();
}
