using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using EccentricWare.Web3.RPC.Fields;

namespace EccentricWare.Web3.RPC.Buffers;

/// <summary>
/// An append-only table that keeps its first elements in <typeparamref name="TInline"/> storage inside the owning object
/// and moves everything to a <see cref="PooledList{T}"/> when that fills (§5.4 inline storage). A single message
/// therefore rents no table arrays. Once spilled, the pooled list holds every element, so the table stays contiguous.
/// </summary>
/// <remarks>
/// A mutable struct: keep it in a field of a class and call it through that field, never through a copy. One owner
/// writes it. <see cref="Snapshot"/> is the only member that tolerates a concurrent writer.
/// </remarks>
/// <typeparam name="T">The element type.</typeparam>
/// <typeparam name="TInline">
/// Inline storage: <typeparamref name="T"/> itself for one element, or an <see cref="InlineArrayAttribute"/> struct of
/// <typeparamref name="T"/>.
/// </typeparam>
internal struct SpillTable<T, TInline>
    where TInline : struct
{
    private readonly bool _clearOnReset;
    private readonly RpcBufferPool? _retention;
    private TInline _inline;
    private PooledList<T>? _list;
    private int _count;
    private bool _spilled;

    /// <summary>Creates an empty table.</summary>
    /// <param name="clearOnReset">
    /// Whether <see cref="Reset"/> zeroes the inline storage and the pooled list zeroes its slots on return (§5.5: fact
    /// tables yes, offset-only tables no).
    /// </param>
    /// <param name="retention">The pool whose table budget a kept array is charged to (§5.4), or <see langword="null"/> to keep none.</param>
    public SpillTable(bool clearOnReset, RpcBufferPool? retention = null)
    {
        _clearOnReset = clearOnReset;
        _retention = retention;
    }

    /// <summary>The number of inline elements.</summary>
    public static int InlineCapacity => Unsafe.SizeOf<TInline>() / Unsafe.SizeOf<T>();

    /// <summary>The number of elements.</summary>
    public readonly int Count => _count;

    /// <summary>
    /// The whole current storage, for seqlock readers: the inline span, or the pooled list's backing array. Its length
    /// is the storage capacity, not <see cref="Count"/>; bound-check each index against both. Under a concurrent writer
    /// the span may belong to an older or newer storage, so validate whatever you read before trusting it.
    /// </summary>
    [UnscopedRef]
    public ReadOnlySpan<T> Snapshot
    {
        get
        {
            // Read the list once: Spill sets it before _spilled, but a reader on another core may see the reverse order.
            PooledList<T>? list = _list;
            return _spilled && list is not null ? list.RawItems : Inline;
        }
    }

    /// <summary>
    /// Finds element <paramref name="index"/> in the current storage without throwing, for callers that tolerate a
    /// concurrent writer. Bounded by both <see cref="Count"/> and the snapshot's length.
    /// </summary>
    /// <param name="index">The element index.</param>
    /// <returns>A reference to the element, or a null reference (<see cref="Unsafe.IsNullRef{T}(ref readonly T)"/>) when out of range.</returns>
    [UnscopedRef]
    public ref readonly T Find(int index)
    {
        ReadOnlySpan<T> storage = Snapshot;
        if ((uint)index >= (uint)_count || (uint)index >= (uint)storage.Length)
        {
            return ref Unsafe.NullRef<T>();
        }

        return ref storage[index];
    }

    [UnscopedRef]
    private Span<T> Inline => MemoryMarshal.CreateSpan(ref Unsafe.As<TInline, T>(ref _inline), InlineCapacity);

    /// <summary>Gets a reference to the element at <paramref name="index"/>, for the owner.</summary>
    /// <param name="index">From 0 to <see cref="Count"/> - 1.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is outside the table.</exception>
    [UnscopedRef]
    public ref T this[int index]
    {
        get
        {
            if ((uint)index >= (uint)_count)
            {
                ThrowIndexOutOfRange(index);
            }

            return ref _spilled ? ref _list![index] : ref Inline[index];
        }
    }

    /// <summary>The elements as a span, for the owner. A later <see cref="Add"/> may move them.</summary>
    /// <returns>A span over the first <see cref="Count"/> elements.</returns>
    [UnscopedRef]
    public Span<T> AsSpan() => _spilled ? _list!.AsSpan() : Inline[.._count];

    /// <summary>Appends an element, spilling to the pooled list when the inline storage is full.</summary>
    /// <param name="item">The element.</param>
    /// <returns>The element's index.</returns>
    public int Add(in T item)
    {
        int index = _count;
        if (!_spilled)
        {
            if (index < InlineCapacity)
            {
                Inline[index] = item;
                _count = index + 1;
                return index;
            }

            Spill();
        }

        _list!.Add(item);
        _count = index + 1;
        return index;
    }

    /// <summary>
    /// Empties the table. The list object stays for reuse, so a pooled owner allocates it at most once. With
    /// <paramref name="keepArray"/>, a spilled array stays with the table for its next use when the table budget allows
    /// (§5.4, <see cref="PooledList{T}.Retain"/>); without it, any array goes back to the array pool and its charge is released.
    /// </summary>
    /// <param name="keepArray">Whether the owner stays in use (a state going back to its pool) rather than being dropped.</param>
    public void Reset(bool keepArray)
    {
        if (_clearOnReset)
        {
            Inline.Clear();
        }

        if (!keepArray)
        {
            _list?.Dispose();
        }
        else if (_spilled)
        {
            _list!.Retain();
        }

        _spilled = false;
        _count = 0;
    }

    private void Spill()
    {
        PooledList<T> list = _list ??= new PooledList<T>(clearOnReturn: _clearOnReset, retention: _retention);
        foreach (T item in Inline[.._count])
        {
            list.Add(item);
        }

        _spilled = true;
        if (_clearOnReset)
        {
            // The list now holds the only live copy; zero the inline one so cleared tables keep no stray values.
            Inline.Clear();
        }
    }

    private static void ThrowIndexOutOfRange(int index) =>
        throw new ArgumentOutOfRangeException(nameof(index), index, "The index must be within the table.");
}

/// <summary>Inline storage for 24 fields (§5.4).</summary>
[InlineArray(EnvelopeState.InlineFieldCount)]
internal struct InlineFields
{
    private RpcField _element;
}

/// <summary>Inline storage for 4 facts (§5.4).</summary>
[InlineArray(EnvelopeState.InlineFactCount)]
internal struct InlineFacts
{
    private RpcFact _element;
}
