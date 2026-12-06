using System.Diagnostics.CodeAnalysis;

namespace EccentricWare.Web3.RPC.Buffers;

/// <summary>
/// A bounded, non-blocking pool of reference objects (§5.3). <see cref="TryRent"/> fails on an empty pool, so the caller
/// allocates. <see cref="Return"/> drops the object on a full pool and passes it to the drop callback.
/// </summary>
/// <remarks>
/// The slots form a fixed ring (Vyukov's bounded multi-producer, multi-consumer queue). Each slot carries a sequence
/// number that tells a renter the slot holds an object and tells a returner the slot is free. Nothing blocks or spins
/// on another thread: if a thread is preempted mid-operation, the others see a spurious empty or full pool, which
/// costs one allocation or one drop. The ring needs at least two slots, because with one slot a full slot and a free
/// slot carry the same sequence number; a capacity of 1 uses a single compare-and-swap slot instead. The pool never
/// allocates after construction. Every member is thread-safe.
/// </remarks>
/// <typeparam name="T">The pooled type.</typeparam>
internal sealed class BoundedObjectPool<T>
    where T : class
{
    private readonly int _capacity;
    private readonly Slot[] _slots;
    private readonly Action<T>? _onDrop;

    // Capacity 1 only.
    private T? _single;

    // Positions are 64-bit and only grow, so they do not wrap in practice; the slot index is position % capacity.
    // shortcut: both positions share a cache line, pad them apart if pool contention shows up in profiles.
    private long _returnPosition;
    private long _rentPosition;

    /// <summary>Creates a pool that holds at most <paramref name="capacity"/> objects.</summary>
    /// <param name="capacity">The maximum number of retained objects. Zero makes every rent fail and every return drop.</param>
    /// <param name="onDrop">Called with each object a full pool drops, such as a state that must suppress its finaliser.</param>
    public BoundedObjectPool(int capacity, Action<T>? onDrop = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(capacity);

        _capacity = capacity;
        _slots = capacity >= 2 ? new Slot[capacity] : [];
        for (int i = 0; i < _slots.Length; i++)
        {
            _slots[i].Sequence = i;
        }

        _onDrop = onDrop;
    }

    // Test seam: no production code reads the retained count; the pool, state-pool and leak tests observe retention
    // through it.
    /// <summary>The number of retained objects. Under concurrent use the value is a snapshot and may be stale.</summary>
    public int Count
    {
        get
        {
            if (_capacity == 1)
            {
                return Volatile.Read(ref _single) is null ? 0 : 1;
            }

            long count = Volatile.Read(ref _returnPosition) - Volatile.Read(ref _rentPosition);
            return (int)Math.Clamp(count, 0, _slots.Length);
        }
    }

    /// <summary>Takes a retained object.</summary>
    /// <param name="item">The object, or <see langword="null"/> when the pool is empty.</param>
    /// <returns><see langword="true"/> when the pool supplied an object.</returns>
    public bool TryRent([NotNullWhen(true)] out T? item)
    {
        if (_capacity == 1)
        {
            // Interlocked.Exchange is a full fence: it pairs with the CompareExchange in TryAdd, so the object's state is visible.
            item = Interlocked.Exchange(ref _single, null);
            return item is not null;
        }

        Slot[] slots = _slots;
        if (slots.Length == 0)
        {
            item = null;
            return false;
        }

        long position = Volatile.Read(ref _rentPosition);
        while (true)
        {
            ref Slot slot = ref slots[(int)(position % slots.Length)];

            // Acquire: pairs with the release in Return, so a sequence of position + 1 guarantees Item is visible.
            long sequence = Volatile.Read(ref slot.Sequence);
            long lag = sequence - (position + 1);
            if (lag == 0)
            {
                // Interlocked.CompareExchange is a full fence, so only one renter claims this position.
                long seen = Interlocked.CompareExchange(ref _rentPosition, position + 1, position);
                if (seen == position)
                {
                    item = slot.Item!;
                    slot.Item = null;

                    // Release: the cleared Item is written before the slot reopens for the return one lap later.
                    Volatile.Write(ref slot.Sequence, position + slots.Length);
                    return true;
                }

                position = seen;
            }
            else if (lag < 0)
            {
                // The slot is empty, or a returner claimed it and has not yet published.
                item = null;
                return false;
            }
            else
            {
                position = Volatile.Read(ref _rentPosition);
            }
        }
    }

    /// <summary>Returns an object to the pool. A full pool drops it and calls the drop callback.</summary>
    /// <param name="item">The object. The caller must not use it afterwards.</param>
    public void Return(T item)
    {
        ArgumentNullException.ThrowIfNull(item);

        if (!TryAdd(item))
        {
            _onDrop?.Invoke(item);
        }
    }

    private bool TryAdd(T item)
    {
        if (_capacity == 1)
        {
            // Full fence: publishes the caller's writes to the object before a renter can take it.
            return Interlocked.CompareExchange(ref _single, item, null) is null;
        }

        Slot[] slots = _slots;
        if (slots.Length == 0)
        {
            return false;
        }

        long position = Volatile.Read(ref _returnPosition);
        while (true)
        {
            ref Slot slot = ref slots[(int)(position % slots.Length)];

            // Acquire: pairs with the release in TryRent, so the renter has finished with this slot.
            long sequence = Volatile.Read(ref slot.Sequence);
            long lag = sequence - position;
            if (lag == 0)
            {
                long seen = Interlocked.CompareExchange(ref _returnPosition, position + 1, position);
                if (seen == position)
                {
                    slot.Item = item;

                    // Release: publishes Item (and every write the caller made to the object) before a renter sees it.
                    Volatile.Write(ref slot.Sequence, position + 1);
                    return true;
                }

                position = seen;
            }
            else if (lag < 0)
            {
                // The slot still holds an object from the previous lap, or a renter has not yet released it.
                return false;
            }
            else
            {
                position = Volatile.Read(ref _returnPosition);
            }
        }
    }

    private struct Slot
    {
        public T? Item;
        public long Sequence;
    }
}
