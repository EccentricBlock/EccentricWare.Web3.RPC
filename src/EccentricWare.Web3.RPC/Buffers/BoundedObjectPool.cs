using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace EccentricWare.Web3.RPC.Buffers;

/// <summary>
/// A bounded, exact, lock-free pool of reference objects (§5.3, §5.5). <see cref="TryRent(out T)"/> fails only when no
/// object is pooled, so the caller allocates. <see cref="Return(T)"/> drops the object, and passes it to the drop
/// callback, only when every slot is taken.
/// </summary>
/// <remarks>
/// <para>
/// <b>Structure.</b> A fixed array of <c>capacity</c> slots, and S = min(<see cref="Environment.ProcessorCount"/>,
/// capacity) stripes, each with two Treiber stacks of slot indexes: <c>Full</c> (slots that hold a pooled object) and
/// <c>Free</c> (empty slots). Stripe i starts with <c>capacity / S</c> free slots, plus one more for each of the first
/// <c>capacity % S</c> stripes, so the stripes hold exactly <c>capacity</c> slots between them. Slots then move between
/// stripes as objects do; their number never changes. Each head is one 64-bit word, <c>tag:43 | index + 1:21</c>
/// (0 = empty), on its own cache line; every successful compare-and-swap on a head adds 1 to its tag.
/// </para>
/// <para>
/// <b>Operations.</b> A thread works on its home stripe, <c>Thread.GetCurrentProcessorId() % S</c>, so on a hit both
/// compare-and-swaps touch lines its own core mostly holds. A rent pops a <c>Full</c> stack, home first and then the
/// other stripes in turn, takes the object, and pushes the slot onto home's <c>Free</c>. A return pops a <c>Free</c>
/// stack the same way, stores the object, and pushes the slot onto home's <c>Full</c>. Within a stripe, rents are last in,
/// first out. A thread that changes cores between a rent and its return only moves a slot between stripes.
/// </para>
/// <para>
/// <b>Exactness (double collect).</b> When a scan finds every <c>Full</c> head empty, it has recorded each head's word
/// as its failed pop read it (collect 1). It then reads every head again (collect 2). If every word is unchanged, the
/// rent misses; if any differs, it scans again. Every successful operation on a head increments its tag, so an unchanged
/// word means no operation on that head succeeded between its two reads (no ABA). Each head was therefore empty
/// throughout its own interval between the two reads, and every such interval contains the instant between the last read
/// of collect 1 and the first read of collect 2: at that instant all stripes were empty at once, so a miss is a
/// linearisable "pool empty". Returns do the same on the <c>Free</c> heads before any drop, so a drop is a linearisable
/// "every slot taken": each slot is then full, or in transit with a renter or returner between its two stack operations,
/// and each of those holds a distinct object, so with the dropped one more than <c>capacity</c> objects are in
/// circulation. The narrow window this leaves: near a full pool, a renter that has popped <c>Full</c> but not yet pushed
/// <c>Free</c> can make a concurrent return drop while the pool momentarily holds fewer than <c>capacity</c> objects. It
/// needs more objects than slots, so it never happens while live objects stay within the capacity (the §20 DR3
/// condition). A scan that keeps seeing changes retries; each change is another operation's success, so the pool stays
/// lock-free.
/// </para>
/// <para>
/// <b>Ordering, including ARM64.</b> Every head read in both collects is a <see cref="Volatile.Read(ref readonly long)"/>,
/// an acquire: no later read in program order is satisfied before it, so collect 2's reads follow collect 1's. Reads of
/// one location by one thread never go back in its modification order (read-read coherence, which ARM64 and x86-64 both
/// guarantee), so two equal words bound an interval in which that head took no successful swap.
/// <see cref="Interlocked.CompareExchange(ref long, long, long)"/> is a full fence on both architectures, so the writes a
/// returner makes to the object and its slot before the push are visible to the thread whose pop takes that slot.
/// </para>
/// <para>
/// <b>ABA and torn reads.</b> A pop reads <c>(tag, index)</c>, then <c>next[index]</c>, then compare-and-swaps the head to
/// <c>(tag + 1, next)</c>. If the index was popped and pushed again in between, onto this stripe or another, the tag has
/// moved and the swap fails. A false success needs exactly 2⁴³ (8.8 × 10¹²) successful swaps on one head while one
/// thread is suspended between two instructions: more than a day at 10⁸ swaps per second. A stale <c>next</c> read for an
/// index that has since moved to another stack is harmless for the same reason. <see cref="Volatile.Read(ref readonly long)"/>
/// is atomic on 32-bit platforms too (§5.3 relies on the same for the generation), and a popped index is range-checked.
/// </para>
/// <para>
/// <b>Corruption.</b> Slots are filled with <see cref="Interlocked.CompareExchange{T}(ref T, T, T)"/> against
/// <see langword="null"/> and emptied with <see cref="Interlocked.Exchange{T}(ref T, T)"/>. A slot that is not as its
/// stack says (a pop that finds no object, or a push onto an occupied slot), or a head whose index is out of range, can
/// only follow a bug; it is counted in <see cref="CorruptSlots"/> and treated as a miss or a drop, never thrown or spun
/// on. The pool does not detect one object returned twice: that fills two slots with it, and two renters would share
/// it. Envelope states are protected by their lease (<see cref="EnvelopeState"/>), which lets one release per rent
/// through; byte arrays rely on their callers returning each array once, as <see cref="System.Buffers.ArrayPool{T}.Shared"/>
/// does.
/// </para>
/// <para>Nothing blocks or waits on another thread. Every member is thread-safe, and the pool never allocates after
/// construction.</para>
/// </remarks>
/// <typeparam name="T">The pooled type.</typeparam>
internal sealed class BoundedObjectPool<T>
    where T : class
{
    /// <summary>The largest capacity: an index plus one must fit the head's 21 index bits.</summary>
    internal const int MaxCapacity = (1 << IndexBits) - 1;

    private const int IndexBits = 21;
    private const long IndexMask = (1L << IndexBits) - 1;
    private const long TagOne = 1L << IndexBits;

    private readonly T?[] _slots;
    private readonly int[] _next;
    private readonly PoolHeads[] _stripes;

    // Home stripe per processor id (id % S), so the hot path does a table read instead of an integer division.
    private readonly int[] _homeByProcessor;
    private readonly Action<T>? _onDrop;
    private long _corruptSlots;

    /// <summary>Creates a pool that holds at most <paramref name="capacity"/> objects.</summary>
    /// <param name="capacity">The maximum number of retained objects, up to <see cref="MaxCapacity"/>. Zero makes every rent fail and every return drop.</param>
    /// <param name="onDrop">Called with each object the pool drops, such as a state that must suppress its finaliser.</param>
    public BoundedObjectPool(int capacity, Action<T>? onDrop = null)
        : this(capacity, onDrop, Environment.ProcessorCount)
    {
    }

    /// <summary>Creates a pool with at most <paramref name="maxStripes"/> stripes. Tests use it to fix the stripe count.</summary>
    /// <param name="capacity">As for the public constructor.</param>
    /// <param name="onDrop">As for the public constructor.</param>
    /// <param name="maxStripes">The most stripes; the pool uses min(<paramref name="maxStripes"/>, <paramref name="capacity"/>).</param>
    internal BoundedObjectPool(int capacity, Action<T>? onDrop, int maxStripes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(capacity);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(capacity, MaxCapacity);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxStripes);

        _slots = new T?[capacity];
        _next = new int[capacity];
        _stripes = new PoolHeads[Math.Min(maxStripes, capacity)];
        _homeByProcessor = new int[_stripes.Length <= 1 ? 0 : Environment.ProcessorCount];
        for (int id = 0; id < _homeByProcessor.Length; id++)
        {
            _homeByProcessor[id] = (int)((uint)id % (uint)_stripes.Length);
        }

        _onDrop = onDrop;

        // Stripe i gets the next run of capacity / S slots, one more for each of the first capacity % S stripes, chained as
        // its Free stack: the runs cover every slot exactly once.
        int stripes = _stripes.Length;
        int start = 0;
        for (int i = 0; i < stripes; i++)
        {
            int length = (capacity / stripes) + (i < capacity % stripes ? 1 : 0);
            for (int s = start; s < start + length; s++)
            {
                _next[s] = s + 1 < start + length ? s + 2 : 0;
            }

            _stripes[i].Free = start + 1;
            start += length;
        }
    }

    /// <summary>The maximum number of retained objects.</summary>
    public int Capacity => _slots.Length;

    /// <summary>The number of stripes: min(<see cref="Environment.ProcessorCount"/>, capacity) unless a test fixed it.</summary>
    internal int StripeCount => _stripes.Length;

    // Test seam: no production code reads the retained count. Tests read it directly and through
    // SmallBufferPool.Retained, always while the pool is quiescent. It walks every stripe's Full stack one after another,
    // so under concurrent use the sum is a racy estimate, not a snapshot; none of those callers needs one.
    /// <summary>The number of retained objects. Exact only while the pool is quiescent.</summary>
    public int Count
    {
        get
        {
            int count = 0;
            for (int i = 0; i < _stripes.Length; i++)
            {
                int top = (int)(Volatile.Read(ref _stripes[i].Full) & IndexMask);
                while (top != 0 && top <= _slots.Length && count < _slots.Length)
                {
                    count++;
                    top = Volatile.Read(ref _next[top - 1]);
                }
            }

            return count;
        }
    }

    // Test seam: slots, or heads, found inconsistent with their stack (see the remarks); 0 unless a bug corrupted the pool.
    // A double return of one object is not counted: it fills two consistent slots.
    /// <summary>The number of inconsistent slots seen.</summary>
    public long CorruptSlots => Interlocked.Read(ref _corruptSlots);

    /// <summary>Takes a retained object.</summary>
    /// <param name="item">The object, or <see langword="null"/> when the pool is empty.</param>
    /// <returns><see langword="true"/> when the pool supplied an object.</returns>
    public bool TryRent([NotNullWhen(true)] out T? item) => TryRent(Home(), out item);

    /// <summary>Returns an object to the pool. A full pool drops it and calls the drop callback.</summary>
    /// <param name="item">The object. The caller must not use it afterwards.</param>
    public void Return(T item) => Return(item, Home());

    /// <summary>
    /// <see cref="TryRent(out T)"/> as if the calling thread's home were stripe <paramref name="home"/>. Test seam for
    /// moving a thread between stripes; the public overload passes the thread's own stripe, so it costs nothing there.
    /// </summary>
    /// <param name="home">A stripe index, from 0 to <see cref="StripeCount"/> - 1.</param>
    /// <param name="item">The object, or <see langword="null"/> when the pool is empty.</param>
    /// <returns><see langword="true"/> when the pool supplied an object.</returns>
    internal bool TryRent(int home, [NotNullWhen(true)] out T? item)
    {
        int index = PopAny(full: true, home);
        if (index < 0)
        {
            item = null;
            return false;
        }

        item = Interlocked.Exchange(ref _slots[index], null);
        Push(ref _stripes[home].Free, index);
        if (item is null)
        {
            Interlocked.Increment(ref _corruptSlots);
            return false;
        }

        return true;
    }

    /// <summary><see cref="Return(T)"/> as if the calling thread's home were stripe <paramref name="home"/>; see <see cref="TryRent(int, out T)"/>.</summary>
    /// <param name="item">The object. The caller must not use it afterwards.</param>
    /// <param name="home">A stripe index, from 0 to <see cref="StripeCount"/> - 1.</param>
    internal void Return(T item, int home)
    {
        ArgumentNullException.ThrowIfNull(item);

        int index = PopAny(full: false, home);
        if (index < 0)
        {
            _onDrop?.Invoke(item);
            return;
        }

        if (Interlocked.CompareExchange(ref _slots[index], item, null) is not null)
        {
            // An occupied free slot: leave it alone (the index is lost, one slot of capacity with it) and drop the object.
            Interlocked.Increment(ref _corruptSlots);
            _onDrop?.Invoke(item);
            return;
        }

        Push(ref _stripes[home].Full, index);
    }

    private static ref long Head(ref PoolHeads stripe, bool full) => ref full ? ref stripe.Full : ref stripe.Free;

    private int Home() => _homeByProcessor.Length == 0 ? 0 : StripeOf(Thread.GetCurrentProcessorId());

    /// <summary>
    /// The stripe for processor <paramref name="processorId"/>: the table entry, or, for an id the table does not cover
    /// (at or past <see cref="Environment.ProcessorCount"/>, or negative, which some hosts report), the id as unsigned
    /// modulo S, so the result is always a valid stripe index. Internal so tests can pass any id.
    /// </summary>
    /// <param name="processorId">A processor id as <see cref="Thread.GetCurrentProcessorId"/> reports it.</param>
    /// <returns>A stripe index from 0 to <see cref="StripeCount"/> - 1; 0 when the pool has at most one stripe.</returns>
    internal int StripeOf(int processorId)
    {
        int[] map = _homeByProcessor;
        if (map.Length == 0)
        {
            return 0;
        }

        return (uint)processorId < (uint)map.Length ? map[processorId] : (int)((uint)processorId % (uint)_stripes.Length);
    }

    // Pops one index from the Full (or Free) stacks, home first, or returns -1 once a double collect shows all of them
    // empty at one instant.
    private int PopAny(bool full, int home)
    {
        if (_stripes.Length == 0)
        {
            return -1;
        }

        if (TryPop(ref Head(ref _stripes[home], full), out int index, out _))
        {
            return index;
        }

        return _stripes.Length == 1 ? -1 : PopAnyScanning(full, home);
    }

    // One stripe needs no second collect: its failed pop read the empty head itself, a linearisable "empty".
    [MethodImpl(MethodImplOptions.NoInlining)]
    private int PopAnyScanning(bool full, int home)
    {
        int stripes = _stripes.Length;

        // S is at most ProcessorCount, so this stays a few KB even on the largest machines.
        Span<long> seen = stackalloc long[stripes];
        while (true)
        {
            // Collect 1: try every stripe from home; an empty stripe records the word its failed pop read.
            for (int k = 0; k < stripes; k++)
            {
                int i = (home + k) % stripes;
                if (TryPop(ref Head(ref _stripes[i], full), out int index, out long empty))
                {
                    return index;
                }

                seen[i] = empty;
            }

            // Collect 2: every word unchanged means every stack was empty at one instant (see the remarks).
            bool unchanged = true;
            for (int i = 0; i < stripes && unchanged; i++)
            {
                unchanged = Volatile.Read(ref Head(ref _stripes[i], full)) == seen[i];
            }

            if (unchanged)
            {
                return -1;
            }
        }
    }

    // Pops one index. On failure, `empty` is the head word whose empty top it read.
    private bool TryPop(ref long head, out int index, out long empty)
    {
        long current = Volatile.Read(ref head);
        while (true)
        {
            int top = (int)(current & IndexMask);
            if (top == 0)
            {
                index = -1;
                empty = current;
                return false;
            }

            if (top > _slots.Length)
            {
                // A head whose index is out of range can only follow a bug (Volatile.Read does not tear). Spinning on
                // it would hang every caller, so count it and report the stack empty: a miss or a drop.
                Interlocked.Increment(ref _corruptSlots);
                index = -1;
                empty = current;
                return false;
            }

            int next = Volatile.Read(ref _next[top - 1]);
            long seen = Interlocked.CompareExchange(ref head, ((current & ~IndexMask) + TagOne) | (uint)next, current);
            if (seen == current)
            {
                index = top - 1;
                empty = 0;
                return true;
            }

            current = seen;
        }
    }

    private void Push(ref long head, int index)
    {
        long current = Volatile.Read(ref head);
        while (true)
        {
            // The pusher owns the index, so no other thread writes next[index]; the swap publishes it.
            _next[index] = (int)(current & IndexMask);
            long seen = Interlocked.CompareExchange(ref head, ((current & ~IndexMask) + TagOne) | (uint)(index + 1), current);
            if (seen == current)
            {
                return;
            }

            current = seen;
        }
    }
}

/// <summary>
/// The two stack heads of one <see cref="BoundedObjectPool{T}"/> stripe, each on its own cache line and apart from the
/// neighbouring stripes' heads; 128 bytes also covers adjacent-line prefetch. A separate type because a generic type
/// cannot have explicit layout.
/// </summary>
[StructLayout(LayoutKind.Explicit, Size = 384)]
internal struct PoolHeads
{
    [FieldOffset(128)]
    public long Full;

    [FieldOffset(256)]
    public long Free;
}
