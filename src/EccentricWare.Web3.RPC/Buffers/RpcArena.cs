using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Runtime.ExceptionServices;

namespace EccentricWare.Web3.RPC.Buffers;

/// <summary>
/// An envelope's scratch space for derived bytes, such as unescaped strings and decoded byte strings (§5.2). Arena bytes
/// share the envelope's address space with the payload: offsets from <see cref="BaseOffset"/> (the payload length)
/// upwards belong to the arena, so a <see cref="JsonRange"/> can point at either.
/// </summary>
/// <remarks>
/// <para>
/// Chunks are rented from the envelope's <see cref="RpcBufferPool"/> and charged to its budget. Regular chunks start at
/// 4 KiB and double up to 256 KiB. An item over 64 KiB gets a dedicated chunk of exactly its length, and small items
/// keep filling the current regular chunk afterwards. Each chunk owns a block of virtual addresses as long as its
/// capacity, so chunks never overlap and never move, and a span into one stays valid until the envelope is disposed.
/// </para>
/// <para>
/// <see cref="Reserved"/> counts that virtual space, and it never exceeds <c>MaxArenaBytes</c>. The limit therefore
/// bounds reserved chunk capacity, not committed bytes: the unused tail of each abandoned chunk counts against it, so
/// usable bytes can be up to about a quarter lower than <c>MaxArenaBytes</c>. This is deliberate: it fails closed and
/// bounds the memory actually held. The arena also keeps
/// <c>BaseOffset + Reserved</c> below 2³⁰ (§5.2), so range arithmetic cannot overflow <see cref="int"/> even with
/// unvalidated limits. A rent beyond either limit, or a budget refusal, gives
/// <see cref="RpcMessageStatus.ArenaExhausted"/>. Nothing on the allocation path throws.
/// </para>
/// <para>
/// Writing is two-phase: <see cref="TryReserve"/> hands out a span, and <see cref="Commit"/> keeps the bytes actually
/// written, so an unescaper can reserve the raw length and keep the shorter result. One owner writes the arena.
/// <see cref="TryResolve"/> tolerates a concurrent writer and never throws.
/// </para>
/// </remarks>
[SuppressMessage("Reliability", "CA2213:Disposable fields should be disposed", Justification = "Release returns the chunk table; the arena lives as long as its pooled envelope state.")]
[SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable", Justification = "Release returns the chunk table; the arena lives as long as its pooled envelope state.")]
internal sealed class RpcArena
{
    /// <summary>The first regular chunk's capacity: 4 KiB.</summary>
    internal const int FirstChunkBytes = 4 * 1024;

    /// <summary>The largest regular chunk's capacity: 256 KiB.</summary>
    internal const int MaxChunkBytes = 256 * 1024;

    /// <summary>Items longer than this (64 KiB) get a dedicated chunk.</summary>
    internal const int DedicatedThreshold = 64 * 1024;

    /// <summary>Payload plus arena stays below 2³⁰ (§5.2), so every end offset is at most this value.</summary>
    internal const int AddressSpaceEnd = (1 << 30) - 1;

    private readonly RpcBufferPool _pool;
    private readonly PooledList<Chunk> _chunks = new();
    private int _baseOffset;
    private int _limit;
    private int _reserved;
    private int _current = -1;
    private int _nextChunkBytes = FirstChunkBytes;
    private int _pendingChunk = -1;
    private int _pendingLength;

    /// <summary>Creates an empty arena that rents from <paramref name="pool"/>.</summary>
    /// <param name="pool">The pool that supplies and charges chunks.</param>
    internal RpcArena(RpcBufferPool pool)
    {
        _pool = pool;
    }

    /// <summary>The first virtual address of the arena: the payload length.</summary>
    internal int BaseOffset => _baseOffset;

    /// <summary>The virtual bytes reserved by chunks so far: the sum of their capacities.</summary>
    internal int Reserved => _reserved;

    /// <summary>The bytes <see cref="Reserved"/> may reach: <c>MaxArenaBytes</c>, less any excess over the 2³⁰ space.</summary>
    internal int Limit => _limit;

    /// <summary>The number of chunks.</summary>
    internal int ChunkCount => _chunks.Count;

    /// <summary>Sets the base offset and the limit. Call it only while the arena holds no chunks.</summary>
    /// <param name="baseOffset">The payload length.</param>
    /// <param name="maxArenaBytes">The <c>MaxArenaBytes</c> limit (§6.2).</param>
    /// <exception cref="InvalidOperationException">The arena already holds chunks.</exception>
    internal void Configure(int baseOffset, int maxArenaBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(baseOffset);
        ArgumentOutOfRangeException.ThrowIfNegative(maxArenaBytes);
        if (_chunks.Count != 0)
        {
            throw new InvalidOperationException("The arena base cannot move once chunks exist.");
        }

        _baseOffset = baseOffset;
        _limit = (int)Math.Clamp((long)AddressSpaceEnd - baseOffset, 0, maxArenaBytes);
    }

    /// <summary>Describes chunk <paramref name="index"/>, for tests.</summary>
    /// <param name="index">From 0 to <see cref="ChunkCount"/> - 1.</param>
    /// <returns>A copy of the chunk entry.</returns>
    internal Chunk GetChunk(int index) => _chunks[index];

    /// <summary>
    /// Reserves <paramref name="length"/> contiguous bytes and returns them for writing. Follow with
    /// <see cref="Commit"/>; a later reservation abandons this one.
    /// </summary>
    /// <param name="length">The bytes needed. Zero reserves nothing and succeeds.</param>
    /// <param name="destination">The writable bytes, exactly <paramref name="length"/> long; empty on failure.</param>
    /// <returns>
    /// <see cref="RpcMessageStatus.Success"/>, or <see cref="RpcMessageStatus.ArenaExhausted"/> when the limit or the
    /// budget refuses a chunk, or <paramref name="length"/> is negative.
    /// </returns>
    internal RpcMessageStatus TryReserve(int length, out Span<byte> destination)
    {
        destination = default;
        _pendingChunk = -1;
        _pendingLength = 0;
        if (length <= 0)
        {
            return length == 0 ? RpcMessageStatus.Success : RpcMessageStatus.ArenaExhausted;
        }

        if (length > DedicatedThreshold)
        {
            return TryAddChunk(length, out int dedicated)
                ? Reserve(dedicated, length, out destination)
                : RpcMessageStatus.ArenaExhausted;
        }

        if (_current >= 0)
        {
            ref Chunk current = ref _chunks[_current];
            if (current.Capacity - current.Used >= length)
            {
                return Reserve(_current, length, out destination);
            }
        }

        return TryAddRegularChunk(length)
            ? Reserve(_current, length, out destination)
            : RpcMessageStatus.ArenaExhausted;
    }

    /// <summary>Keeps the first <paramref name="length"/> bytes of the last reservation.</summary>
    /// <param name="length">From 0 to the reserved length.</param>
    /// <returns>The committed range in the envelope's address space. Empty when <paramref name="length"/> is 0.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="length"/> exceeds the reservation (a caller bug, not input).</exception>
    internal JsonRange Commit(int length)
    {
        if ((uint)length > (uint)_pendingLength)
        {
            throw new ArgumentOutOfRangeException(nameof(length), length, "The length must be within the last reservation.");
        }

        if (_pendingChunk < 0)
        {
            return default;
        }

        ref Chunk chunk = ref _chunks[_pendingChunk];
        JsonRange range = new(chunk.VirtualStart + chunk.Used, length);
        chunk.Used += length;
        _pendingChunk = -1;
        _pendingLength = 0;
        return range;
    }

    /// <summary>Copies <paramref name="bytes"/> into the arena.</summary>
    /// <param name="bytes">The bytes to keep.</param>
    /// <param name="range">The range of the copy; empty on failure or for empty input.</param>
    /// <returns><see cref="RpcMessageStatus.Success"/> or <see cref="RpcMessageStatus.ArenaExhausted"/>.</returns>
    internal RpcMessageStatus TryAppend(ReadOnlySpan<byte> bytes, out JsonRange range)
    {
        RpcMessageStatus status = TryReserve(bytes.Length, out Span<byte> destination);
        if (status != RpcMessageStatus.Success)
        {
            range = default;
            return status;
        }

        bytes.CopyTo(destination);
        range = Commit(bytes.Length);
        return RpcMessageStatus.Success;
    }

    /// <summary>
    /// Finds the committed bytes at an arena address. The range must lie inside the committed part of one chunk.
    /// Never throws, even when another thread is rewriting the arena: a torn read only yields <see langword="false"/>
    /// or bytes that the caller's generation check then discards.
    /// </summary>
    /// <param name="offset">The first virtual address, at or above <see cref="BaseOffset"/>.</param>
    /// <param name="length">The byte count, zero or more.</param>
    /// <param name="bytes">The bytes, or empty when the range is rejected.</param>
    /// <returns><see langword="false"/> for a range outside every chunk, past a chunk's committed bytes, or across chunks.</returns>
    internal bool TryResolve(int offset, int length, out ReadOnlySpan<byte> bytes)
    {
        bytes = default;
        if (offset < 0 || length < 0)
        {
            return false;
        }

        // Snapshot the array once and bound the count by its length: Add and Release can swap it under a stale reader.
        Chunk[] chunks = _chunks.RawItems;
        int count = Math.Min(_chunks.Count, chunks.Length);

        // Binary search for the last chunk that starts at or before the offset (§5.2); starts rise with the index.
        int low = 0;
        int high = count - 1;
        int found = -1;
        while (low <= high)
        {
            int middle = low + ((high - low) >> 1);
            if (chunks[middle].VirtualStart <= offset)
            {
                found = middle;
                low = middle + 1;
            }
            else
            {
                high = middle - 1;
            }
        }

        if (found < 0)
        {
            return false;
        }

        // A struct copy can tear under a concurrent writer, and this copy is a second read of the entry the search
        // saw, so every field is checked again, including that the chunk still starts at or before the offset.
        Chunk chunk = chunks[found];
        byte[]? array = chunk.Array;
        long start = (long)offset - chunk.VirtualStart;
        if (array is null || start < 0 || (uint)chunk.Used > (uint)array.Length || start + length > chunk.Used)
        {
            return false;
        }

        bytes = new ReadOnlySpan<byte>(array, (int)start, length);
        return true;
    }

    /// <summary>
    /// Returns every chunk to the pool, clearing (or poisoning) the bytes ever handed out, and empties the arena.
    /// Each chunk is detached before its return and every chunk is attempted, so a throwing pool strands no budget and
    /// a repeat call returns no chunk twice.
    /// </summary>
    /// <exception cref="Exception">The first exception a supplied pool threw, rethrown after every chunk was handed back.</exception>
    internal void Release()
    {
        // A throwing pool must not strand the remaining chunks: their budget would stay charged for good. Each chunk is
        // detached, then handed back once; RpcBufferPool.Return releases its budget in a finally block even if it throws.
        Exception? first = null;
        Span<Chunk> chunks = _chunks.AsSpan();
        for (int i = 0; i < chunks.Length; i++)
        {
            byte[]? array = chunks[i].Array;
            chunks[i].Array = null;
            if (array is not null)
            {
                try
                {
                    _pool.Return(array, chunks[i].HighWater);
                }
#pragma warning disable CA1031 // Collected and rethrown below, after the other chunks are back.
                catch (Exception ex)
#pragma warning restore CA1031
                {
                    first ??= ex;
                }
            }
        }

        _chunks.Dispose();
        _reserved = 0;
        _current = -1;
        _nextChunkBytes = FirstChunkBytes;
        _pendingChunk = -1;
        _pendingLength = 0;
        if (first is not null)
        {
            ExceptionDispatchInfo.Throw(first);
        }
    }

    private RpcMessageStatus Reserve(int index, int length, out Span<byte> destination)
    {
        ref Chunk chunk = ref _chunks[index];
        destination = chunk.Array.AsSpan(chunk.Used, length);

        // Track every byte handed out, committed or not, so the return clears all of them (§5.5).
        chunk.HighWater = Math.Max(chunk.HighWater, chunk.Used + length);
        _pendingChunk = index;
        _pendingLength = length;
        return RpcMessageStatus.Success;
    }

    private bool TryAddRegularChunk(int length)
    {
        // A first item larger than the next size starts the doubling from its own power of two (at most 64 KiB).
        int size = Math.Max(_nextChunkBytes, (int)BitOperations.RoundUpToPowerOf2((uint)length));
        int capacity = Math.Min(size, _limit - _reserved);
        if (capacity < length || !TryAddChunk(capacity, out int index))
        {
            return false;
        }

        _current = index;
        _nextChunkBytes = Math.Min(size * 2, MaxChunkBytes);
        return true;
    }

    private bool TryAddChunk(int capacity, out int index)
    {
        index = -1;
        if (capacity > _limit - _reserved || !_pool.TryRent(capacity, out byte[]? array))
        {
            return false;
        }

        index = _chunks.Count;
        _chunks.Add(new Chunk(_baseOffset + _reserved, capacity, array));
        _reserved += capacity;
        return true;
    }

    /// <summary>One entry of the chunk table: <c>(virtualStart, array, used)</c> (§5.2), plus bookkeeping.</summary>
    internal struct Chunk
    {
        /// <summary>The chunk's first virtual address.</summary>
        public int VirtualStart;

        /// <summary>The usable bytes: the virtual space this chunk owns. The rented array can be longer.</summary>
        public int Capacity;

        /// <summary>The committed bytes. Ranges must end at or before <c>VirtualStart + Used</c>.</summary>
        public int Used;

        /// <summary>The most bytes ever handed out for writing; the return clears this many.</summary>
        public int HighWater;

        /// <summary>The rented array; <see langword="null"/> once returned.</summary>
        public byte[]? Array;

        public Chunk(int virtualStart, int capacity, byte[] array)
        {
            VirtualStart = virtualStart;
            Capacity = capacity;
            Array = array;
        }
    }
}
