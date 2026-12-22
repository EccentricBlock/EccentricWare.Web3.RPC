using System.Buffers;
using System.Runtime.CompilerServices;

namespace EccentricWare.Web3.RPC.Buffers;

/// <summary>
/// A growable list over a pooled array, for the tables an envelope owns (messages, fields, error offsets, arena chunks,
/// facts). It rents from <see cref="ArrayPool{T}"/>.
/// </summary>
/// <remarks>
/// <para>
/// A class, not a struct: a struct copy would share the array and a second <see cref="Dispose"/> would return it twice.
/// The list is not thread-safe; one owner uses it.
/// </para>
/// <para>
/// Clearing (§5.5): with <c>clearOnReturn</c>, the list zeroes the used slots before an array goes back and on
/// <see cref="Clear"/>, whatever <typeparamref name="T"/> is; fact tables need this. Offset-only tables (messages,
/// fields, error offsets, chunks) leave it off. When <typeparamref name="T"/> holds references, the list clears the used
/// slots in either mode, so the pool does not keep those objects alive.
/// </para>
/// <para>
/// Retention (§5.4): a list owned by a pooled state can keep its array for the state's next tenant (<see cref="Retain"/>)
/// instead of returning it, so a warm state rents no table again and its tables never meet the shared pool's contention.
/// A kept array is charged once to the owning <see cref="RpcBufferPool"/>'s table budget, when first kept, and released
/// when it is replaced or returned; arrays over <see cref="RpcBufferPool.MaxRetainedTableBytes"/> or past the budget go
/// back to the array pool as before. A kept array is emptied as a return would empty it (above); the next tenant writes
/// over its stale slots, and every reader is bounded by <see cref="Count"/>.
/// </para>
/// </remarks>
/// <typeparam name="T">The element type.</typeparam>
internal sealed class PooledList<T> : IDisposable
{
    private const int FirstCapacity = 4;

    // Not charged to the RpcBufferPool budget: parser limits (MaxBatchItems, MaxFieldsPerMessage, …) bound every table.
    private readonly ArrayPool<T> _pool;
    private readonly bool _clearOnReturn;
    private readonly RpcBufferPool? _retention;
    private T[] _items = [];
    private int _count;

    // Whether _items is charged to _retention's table budget.
    private bool _retained;

    /// <summary>Creates an empty list. It rents nothing until the first <see cref="Add"/>.</summary>
    /// <param name="pool">The array pool. Defaults to <see cref="ArrayPool{T}.Shared"/>.</param>
    /// <param name="clearOnReturn">Whether to zero used slots on return and on <see cref="Clear"/> for every element type.</param>
    /// <param name="retention">The pool whose table budget <see cref="Retain"/> charges, or <see langword="null"/> to never keep an array.</param>
    public PooledList(ArrayPool<T>? pool = null, bool clearOnReturn = false, RpcBufferPool? retention = null)
    {
        _pool = pool ?? ArrayPool<T>.Shared;
        _clearOnReturn = clearOnReturn;
        _retention = retention;
    }


    /// <summary>The number of elements.</summary>
    public int Count => _count;

    /// <summary>Gets a reference to the element at <paramref name="index"/>.</summary>
    /// <param name="index">From 0 to <see cref="Count"/> - 1.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is outside the list.</exception>
    public ref T this[int index]
    {
        get
        {
            if ((uint)index >= (uint)_count)
            {
                ThrowIndexOutOfRange(index);
            }

            return ref _items[index];
        }
    }

    /// <summary>
    /// The backing array, for readers that must not throw on a torn read (the envelope's seqlock, §5.3). Its length can
    /// differ from <see cref="Count"/>, and slots at or past <see cref="Count"/> hold stale data, so bound-check every
    /// index against both. <see cref="Add"/> and <see cref="Dispose"/> may replace the array.
    /// </summary>
    public T[] RawItems => _items;

    /// <summary>The elements as a span. A later <see cref="Add"/> may move them, so do not keep the span across one.</summary>
    /// <returns>A span over the first <see cref="Count"/> slots.</returns>
    public Span<T> AsSpan() => _items.AsSpan(0, _count);

    /// <summary>Appends an element, growing the array by doubling.</summary>
    /// <param name="item">The element.</param>
    public void Add(T item)
    {
        if (_count == _items.Length)
        {
            Grow();
        }

        _items[_count++] = item;
    }

    /// <summary>
    /// Empties the list and keeps the array for reuse. Zeroes the used slots when the list clears on return, so a later
    /// return never carries stale elements past <see cref="Count"/>.
    /// </summary>
    public void Clear()
    {
        ClearUsed(_items, _count);
        _count = 0;
    }

    /// <summary>
    /// Empties the list and keeps the array for the owner's next use when it fits <see cref="RpcBufferPool.MaxRetainedTableBytes"/>
    /// and the table budget; otherwise returns it, as <see cref="Dispose"/> does. Only a newly kept array is charged.
    /// </summary>
    public void Retain()
    {
        if (_items.Length != 0
            && (_retained || (_retention is not null && ArrayBytes(_items) <= RpcBufferPool.MaxRetainedTableBytes && _retention.TryRetainTable(ArrayBytes(_items)))))
        {
            _retained = true;
            Clear();
            return;
        }

        Dispose();
    }

    /// <summary>Empties the list and returns the array. The list stays usable and rents again on the next <see cref="Add"/>.</summary>
    public void Dispose()
    {
        T[] items = _items;
        int count = _count;
        ReleaseCharge();
        _items = [];
        _count = 0;
        ReturnArray(items, count);
    }

    private void ClearUsed(T[] items, int count)
    {
        if (_clearOnReturn || RuntimeHelpers.IsReferenceOrContainsReferences<T>())
        {
            items.AsSpan(0, count).Clear();
        }
    }

    private static void ThrowIndexOutOfRange(int index) =>
        throw new ArgumentOutOfRangeException(nameof(index), index, "The index must be within the list.");

    private void Grow()
    {
        T[] grown = _pool.Rent(_items.Length == 0 ? FirstCapacity : _items.Length * 2);
        _items.AsSpan(0, _count).CopyTo(grown);
        T[] old = _items;
        ReleaseCharge();
        _items = grown;
        ReturnArray(old, _count);
    }

    private static long ArrayBytes(T[] items) => (long)items.Length * Unsafe.SizeOf<T>();

    private void ReleaseCharge()
    {
        if (_retained)
        {
            _retained = false;
            _retention!.ReleaseTable(ArrayBytes(_items));
        }
    }

    private void ReturnArray(T[] items, int count)
    {
        if (items.Length == 0)
        {
            return;
        }

        ClearUsed(items, count);
        _pool.Return(items);
    }
}
