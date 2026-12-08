using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;

namespace EccentricWare.Web3.RPC.Buffers;

/// <summary>
/// Rents byte buffers for payloads, arenas, writers and transports under a budget of live bytes (§5.5).
/// </summary>
/// <remarks>
/// <para>
/// Buffers up to 1 MiB come from a small pool: unless you supply one, a pool owned by this instance with one exact,
/// bounded, striped stack per power-of-two size class from 16 bytes to 1 MiB. With C = <see cref="EnvelopeStateCapacity"/>,
/// each class keeps at most <c>max(C, min(4C, 4 MiB / length))</c> arrays: at least one buffer per pooled state, so C
/// live envelopes reuse their buffers whatever the payload size. While demand stays within that, a rent never allocates,
/// however many threads contend (§5.7).
/// </para>
/// <para>
/// Retention is per instance and never trims: retained memory is the historical peak of buffers live at the same time.
/// Its worst case is about C × 2 MiB of array data for the classes from 32 KiB to 1 MiB, plus the smaller classes: 136 MiB
/// at C = 64 (the default on 16 cores) and 2,056 MiB at C = 1,024. With a budget (<see cref="MaxOutstandingBytes"/>), the
/// small pool also never keeps more than the budget. Create one pool per process or per listener, never one per
/// connection or request.
/// </para>
/// <para>
/// Larger buffers come from a bounded pool with one power-of-two size class per length from 2 MiB to 1 GiB, keeping
/// <see cref="LargeBufferRetention"/> arrays per class for classes up to <see cref="MaxRetainedBufferBytes"/>. Larger
/// buffers are still served, up to 1 GiB, but never kept after return. A rent of exactly a power of two, such as 4 MiB, gets an array
/// of exactly that length.
/// </para>
/// <para>
/// The budget charges each rent by the length of the array handed out, not the length asked for: a 5,000-byte rent
/// from the shared pool charges 8,192 bytes. When a rent would push <see cref="OutstandingBytes"/> past
/// <see cref="MaxOutstandingBytes"/>, the pool refuses it and the library reports <c>ResourceExhausted</c> or
/// <c>ArenaExhausted</c>.
/// </para>
/// <para>
/// On return the pool zeroes the region the caller used, when <see cref="ClearOnReturn"/> is set. When the AppContext
/// switch <c>EccentricWare.Web3.RPC.PoisonReturnedBuffers</c> is on, it fills the whole array with <c>0xDB</c> instead,
/// so a read through a stale span shows up as poison. The switch defaults to on in Debug builds of the library and to
/// off in Release builds. Each pool reads it once, when constructed.
/// </para>
/// <para>Every member is thread-safe. Share one instance across parsers, writers and transports.</para>
/// </remarks>
public sealed class RpcBufferPool
{
    /// <summary>The largest buffer the small pool serves: 1 MiB (§5.5).</summary>
    internal const int SmallBufferMaxLength = 1 << 20;

    /// <summary>
    /// The largest buffer the pool rents: 1 GiB. Options keep <c>MaxPayloadBytes + MaxArenaBytes</c> below 2³⁰ (§5.2),
    /// so no single buffer needs more. A larger rent is refused.
    /// </summary>
    internal const int MaxBufferLength = 1 << 30;

    /// <summary>The byte that fills a returned buffer when poisoning is on (§5.3).</summary>
    internal const byte PoisonByte = 0xDB;

    /// <summary>The AppContext switch that turns on poisoning (§5.3).</summary>
    internal const string PoisonSwitchName = "EccentricWare.Web3.RPC.PoisonReturnedBuffers";

    private const long DefaultMaxOutstandingBytes = long.MaxValue;
    private const int DefaultLargeBufferRetention = 4;
    private const int MaxLargeBufferRetention = 1024;

    // §5.5: retain classes "up to the largest limit"; the largest default limit is the response MaxPayloadBytes (§6.2).
    private const long DefaultMaxRetainedBufferBytes = 32L << 20;
    private const int MaxEnvelopeStateCapacity = 1 << 20;

    // The default small pool and ArrayPool<byte>.Shared hand out at least 16 bytes; the prediction below assumes the same floor.
    private const int SmallestPooledLength = 16;

    // §5.4: a pooled state keeps a spilled table array of at most this many bytes for its next tenant, within the
    // retention budget below; a larger array goes back to ArrayPool<T>.Shared. 128 KiB covers every table the request
    // limits allow (100 messages of up to 64 fields: 6,400 × 16 B = 100 KiB of fields).
    internal const int MaxRetainedTableBytes = 128 << 10;

    // §5.4: the most table bytes all pooled states keep together. 32 MiB covers the default capacity at the worst case per
    // state (about 300 KiB: messages 72 KiB, fields 128 KiB, facts 96 KiB, about 11 KiB other; 64 states on 16 cores need
    // 19 MiB) and 1,024 states holding a batch of 100 each (about 14 KiB, so 14 MiB). Past it, tables go back to
    // ArrayPool<T>.Shared, as every table did before: still pooled, just not exact.
    internal const long TableRetentionLimit = 32L << 20;

    private readonly ArrayPool<byte> _smallPool;
    private long _retainedTableBytes;
    private readonly LargeBufferPool _largePool;
    private BoundedObjectPool<EnvelopeState>? _envelopeStates;

    // Test seam: a finaliser that runs on a state with nothing left to release, or that a dropped state suppressed,
    // has no other observable effect; the leak tests read this count.
    internal long FinalisedEnvelopeStates;

    // Test seams: releases ignored because the state's lease was already released (a bug in a caller, §5.3), and states
    // dropped instead of pooled because the collector had found them unreachable (a consumer finaliser disposed them).
    internal long DuplicateStateReleases;
    internal long ResurrectedEnvelopeStates;
    private long _outstandingBytes;

    /// <summary>
    /// Creates a pool. Every parameter has a default, so <c>new RpcBufferPool()</c> matches <see cref="Shared"/>.
    /// </summary>
    /// <param name="smallPool">
    /// The pool for buffers up to 1 MiB. Defaults to a bounded, exact pool owned by this instance (see the remarks). A
    /// supplied pool keeps the zero-allocation guarantee only if its rents never allocate while it holds a buffer of the
    /// size asked for; <see cref="ArrayPool{T}.Create(int, int)"/> pools do, and <see cref="ArrayPool{T}.Shared"/> does not.
    /// </param>
    /// <param name="maxOutstandingBytes">The budget of live rented bytes. Defaults to <see cref="long.MaxValue"/> (unlimited). Must be positive.</param>
    /// <param name="largeBufferRetention">Arrays kept per large size class. Defaults to 4. Must be from 0 to 1,024.</param>
    /// <param name="maxRetainedBufferBytes">
    /// The largest buffer the large-buffer pool keeps after return. Defaults to 32 MiB, the largest default payload limit.
    /// Must be from 2 MiB to 1 GiB. Raise it if you raise <c>MaxPayloadBytes</c> or <c>MaxArenaBytes</c> above it.
    /// </param>
    /// <param name="clearOnReturn">Whether returns zero the used region. Defaults to <see langword="true"/>.</param>
    /// <param name="envelopeStateCapacity">
    /// The number of pooled envelope states (§20 DR3). Defaults to 4 × <see cref="Environment.ProcessorCount"/>. Must be
    /// from 1 to 1,048,576. Parsing allocates nothing while live envelopes stay at or below this number.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException">A numeric argument is outside its range.</exception>
    public RpcBufferPool(
        ArrayPool<byte>? smallPool = null,
        long maxOutstandingBytes = DefaultMaxOutstandingBytes,
        int largeBufferRetention = DefaultLargeBufferRetention,
        long maxRetainedBufferBytes = DefaultMaxRetainedBufferBytes,
        bool clearOnReturn = true,
        int? envelopeStateCapacity = null)
        : this(ReadPoisonSwitch(), smallPool, maxOutstandingBytes, largeBufferRetention, maxRetainedBufferBytes, clearOnReturn, envelopeStateCapacity)
    {
    }

    /// <summary>Creates a pool with poisoning set explicitly, ignoring the AppContext switch. Tests use it to cover both states.</summary>
    internal RpcBufferPool(
        bool poisonReturnedBuffers,
        ArrayPool<byte>? smallPool = null,
        long maxOutstandingBytes = DefaultMaxOutstandingBytes,
        int largeBufferRetention = DefaultLargeBufferRetention,
        long maxRetainedBufferBytes = DefaultMaxRetainedBufferBytes,
        bool clearOnReturn = true,
        int? envelopeStateCapacity = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxOutstandingBytes);
        ArgumentOutOfRangeException.ThrowIfNegative(largeBufferRetention);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(largeBufferRetention, MaxLargeBufferRetention);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxRetainedBufferBytes, 2L * SmallBufferMaxLength);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maxRetainedBufferBytes, MaxBufferLength);

        int stateCapacity = envelopeStateCapacity ?? 4 * Environment.ProcessorCount;
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(stateCapacity, nameof(envelopeStateCapacity));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(stateCapacity, MaxEnvelopeStateCapacity, nameof(envelopeStateCapacity));

        _smallPool = smallPool ?? new SmallBufferPool(stateCapacity, maxOutstandingBytes);
        _largePool = new LargeBufferPool(largeBufferRetention, maxRetainedBufferBytes);
        MaxOutstandingBytes = maxOutstandingBytes;
        LargeBufferRetention = largeBufferRetention;
        MaxRetainedBufferBytes = maxRetainedBufferBytes;
        ClearOnReturn = clearOnReturn;
        EnvelopeStateCapacity = stateCapacity;
        PoisonReturnedBuffers = poisonReturnedBuffers;
    }

    /// <summary>A process-wide pool with the default settings and an unlimited budget.</summary>
    public static RpcBufferPool Shared { get; } = new();

    /// <summary>The budget of live rented bytes. A rent that would exceed it is refused.</summary>
    public long MaxOutstandingBytes { get; }

    /// <summary>The bytes currently rented and not yet returned, counted by array length.</summary>
    public long OutstandingBytes => Volatile.Read(ref _outstandingBytes);

    /// <summary>Whether a return zeroes the region the caller used.</summary>
    public bool ClearOnReturn { get; }

    /// <summary>The number of arrays the large-buffer pool keeps per power-of-two size class.</summary>
    public int LargeBufferRetention { get; }

    /// <summary>The largest buffer the large-buffer pool keeps after return. Larger buffers are dropped for the GC.</summary>
    public long MaxRetainedBufferBytes { get; }

    /// <summary>The capacity of the pool of envelope states (§5.3, §20 DR3).</summary>
    public int EnvelopeStateCapacity { get; }

    /// <summary>Whether a return fills the whole array with <see cref="PoisonByte"/>.</summary>
    internal bool PoisonReturnedBuffers { get; }

    /// <summary>The pool for buffers up to 1 MiB: the one supplied, or this instance's <see cref="SmallBufferPool"/>.</summary>
    internal ArrayPool<byte> SmallPool => _smallPool;

    /// <summary>The table bytes pooled states keep, charged against <see cref="TableRetentionLimit"/> (§5.4).</summary>
    internal long RetainedTableBytes => Volatile.Read(ref _retainedTableBytes);

    /// <summary>Charges a table array a pooled state is about to keep. Called only when an array is first kept.</summary>
    /// <param name="bytes">The array's size in bytes.</param>
    /// <returns><see langword="false"/> when keeping it would pass <see cref="TableRetentionLimit"/>; nothing is charged then.</returns>
    internal bool TryRetainTable(long bytes)
    {
        long current = Volatile.Read(ref _retainedTableBytes);
        while (true)
        {
            if (bytes > TableRetentionLimit - current)
            {
                return false;
            }

            long seen = Interlocked.CompareExchange(ref _retainedTableBytes, current + bytes, current);
            if (seen == current)
            {
                return true;
            }

            current = seen;
        }
    }

    /// <summary>Releases the charge of a kept table array that is replaced or goes back to the shared pool.</summary>
    /// <param name="bytes">The bytes <see cref="TryRetainTable"/> charged.</param>
    internal void ReleaseTable(long bytes) => Interlocked.Add(ref _retainedTableBytes, -bytes);

    /// <summary>
    /// The pool of envelope states, holding up to <see cref="EnvelopeStateCapacity"/> (§5.3). Created on first use, so
    /// a pool that never parses does not pay for a capacity of up to 2²⁰ slots. A dropped state suppresses its
    /// finaliser: its buffers are already back, so the finaliser would have nothing to do.
    /// </summary>
    internal BoundedObjectPool<EnvelopeState> EnvelopeStates =>
        Volatile.Read(ref _envelopeStates) ?? CreateEnvelopeStates();

    private BoundedObjectPool<EnvelopeState> CreateEnvelopeStates()
    {
        // A racing creator loses the CompareExchange and adopts the winner's pool; the loser's pool is empty garbage.
        BoundedObjectPool<EnvelopeState> created = new(EnvelopeStateCapacity, static state => state.SuppressFinalizer());
        return Interlocked.CompareExchange(ref _envelopeStates, created, null) ?? created;
    }

    /// <summary>Reads the poisoning switch. When the switch is absent, Debug builds poison and Release builds do not.</summary>
    /// <returns>The effective setting.</returns>
    internal static bool ReadPoisonSwitch()
    {
#if DEBUG
        const bool Default = true;
#else
        const bool Default = false;
#endif
        return AppContext.TryGetSwitch(PoisonSwitchName, out bool enabled) ? enabled : Default;
    }

    /// <summary>
    /// Rents an array of at least <paramref name="minimumLength"/> bytes and charges its length to the budget.
    /// Never throws because of the length or the budget.
    /// </summary>
    /// <param name="minimumLength">The bytes needed. Zero yields an empty array and charges nothing.</param>
    /// <param name="array">The rented array, or <see langword="null"/> on refusal. Its contents are unspecified.</param>
    /// <returns>
    /// <see langword="false"/> when the budget cannot cover the array, when <paramref name="minimumLength"/> is negative
    /// or above 1 GiB, or when a supplied small pool returns a short array. A refusal leaves <see cref="OutstandingBytes"/> unchanged.
    /// </returns>
    internal bool TryRent(int minimumLength, [NotNullWhen(true)] out byte[]? array)
    {
        if ((uint)minimumLength > MaxBufferLength)
        {
            array = null;
            return false;
        }

        if (minimumLength == 0)
        {
            array = [];
            return true;
        }

        return minimumLength > SmallBufferMaxLength
            ? TryRentLarge(minimumLength, out array)
            : TryRentSmall(minimumLength, out array);
    }

    /// <summary>
    /// Returns an array that <see cref="TryRent"/> supplied, clears or poisons it, and releases its charge.
    /// The caller must not touch the array afterwards and must return each array exactly once.
    /// </summary>
    /// <param name="array">The array. <see langword="null"/> and empty arrays are ignored.</param>
    /// <param name="usedLength">
    /// The bytes the caller may have written, from index 0. A value outside 0 to <c>array.Length</c> clears the whole array.
    /// </param>
    internal void Return(byte[]? array, int usedLength)
    {
        if (array is null || array.Length == 0)
        {
            return;
        }

        if (PoisonReturnedBuffers)
        {
            array.AsSpan().Fill(PoisonByte);
        }
        else if (ClearOnReturn)
        {
            int clearLength = (uint)usedLength <= (uint)array.Length ? usedLength : array.Length;
            array.AsSpan(0, clearLength).Clear();
        }

        try
        {
            if (array.Length <= SmallBufferMaxLength)
            {
                _smallPool.Return(array);
            }
            else
            {
                _largePool.Return(array);
            }
        }
        finally
        {
            // Released after the hand-back so OutstandingBytes never under-reports. Interlocked.Add is atomic and a
            // full fence; the counter publishes no other data, so nothing else depends on its ordering.
            Interlocked.Add(ref _outstandingBytes, -array.Length);
        }
    }

    private bool TryRentLarge(int minimumLength, [NotNullWhen(true)] out byte[]? array)
    {
        int length = (int)BitOperations.RoundUpToPowerOf2((uint)minimumLength);
        if (!TryCharge(length))
        {
            array = null;
            return false;
        }

        try
        {
            array = _largePool.Rent(length);
        }
        catch
        {
            Release(length);
            throw;
        }

        return true;
    }

    private bool TryRentSmall(int minimumLength, [NotNullWhen(true)] out byte[]? array)
    {
        // Reserve the length the shared pool will hand out, so concurrent renters cannot overshoot the budget,
        // then settle the difference once the real array is known. A supplied pool may round differently.
        long reserved = BitOperations.RoundUpToPowerOf2((uint)Math.Max(minimumLength, SmallestPooledLength));
        if (!TryCharge(reserved))
        {
            array = null;
            return false;
        }

        byte[] rented;
        try
        {
            rented = _smallPool.Rent(minimumLength);
        }
        catch
        {
            Release(reserved);
            throw;
        }

        long extra = rented.Length - reserved;
        if (rented.Length < minimumLength || (extra > 0 && !TryCharge(extra)))
        {
            // The array is untouched, so it goes back without clearing.
            _smallPool.Return(rented);
            Release(reserved);
            array = null;
            return false;
        }

        if (extra < 0)
        {
            Release(-extra);
        }

        array = rented;
        return true;
    }

    private bool TryCharge(long bytes)
    {
        if (MaxOutstandingBytes == long.MaxValue)
        {
            Interlocked.Add(ref _outstandingBytes, bytes);
            return true;
        }

        // Compare-and-swap loop: the check and the charge must be one atomic step, or two renters could each see room
        // for one buffer and both take it. Each failed swap means another thread moved the counter, so progress is global.
        long current = Volatile.Read(ref _outstandingBytes);
        while (true)
        {
            if (bytes > MaxOutstandingBytes - current)
            {
                return false;
            }

            long seen = Interlocked.CompareExchange(ref _outstandingBytes, current + bytes, current);
            if (seen == current)
            {
                return true;
            }

            current = seen;
        }
    }

    private void Release(long bytes) => Interlocked.Add(ref _outstandingBytes, -bytes);
}
