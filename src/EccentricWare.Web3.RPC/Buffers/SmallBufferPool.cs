using System.Buffers;
using System.Numerics;

namespace EccentricWare.Web3.RPC.Buffers;

/// <summary>
/// The default pool for buffers up to 1 MiB (§5.5): one exact <see cref="BoundedObjectPool{T}"/> per power-of-two size
/// class from 16 bytes to 1 MiB. It replaces <see cref="ArrayPool{T}.Shared"/>, which is not exact under contention: its
/// per-thread slots strand arrays on threads that do not need them, its per-core stacks drop arrays when full and are
/// scanned without a lock, and a buffer returned on another thread can make a later rent allocate.
/// </summary>
/// <remarks>
/// <para>
/// <b>Retention per class.</b> With C = <c>EnvelopeStateCapacity</c>, each class keeps at most
/// <c>max(C, min(4C, 4 MiB / length))</c> arrays. Every class keeps at least one buffer per pooled state, so C live
/// envelopes with payloads of any size up to 1 MiB reuse their buffers; small classes keep up to four per state, within
/// <see cref="ClassRetentionBytes"/> (4 MiB) for the class. Each class's slots are split exactly across its stripes
/// (<see cref="BoundedObjectPool{T}"/>), so this holds however the threads that return buffers are spread over cores.
/// </para>
/// <para>
/// <b>Worst case.</b> Retained array data for the classes from 32 KiB to 1 MiB is about C × 2 MiB: exactly C × 2,016 KiB
/// from C = 128, and a little more below that, where the 32 KiB class keeps up to 128 arrays. The classes up to 16 KiB
/// keep up to 4 MiB each, or C arrays once that is more (the 16 KiB class from C = 256, the 8 KiB class from C = 512,
/// and so on). At C = 64 (the default on 16 cores): 128 MiB plus 8.0 MiB, 142,602,240 B in all.
/// At C = 1,024: 2,016 MiB plus 39.9 MiB, 2,155,806,720 B. Object headers (24 B per array) and slots (12 B per slot) come on
/// top. When the <see cref="RpcBufferPool"/> has a budget (<c>MaxOutstandingBytes</c> below <see cref="long.MaxValue"/>),
/// retained bytes never exceed that budget either: a return that would pass it drops the array.
/// </para>
/// <para>
/// <b>A peak, not a target, and no trimming.</b> A class only keeps arrays that came back to it, so retained memory is the
/// historical peak of buffers that were live at the same time, within the bounds above. It stays until the
/// <see cref="RpcBufferPool"/> is collected; the pool does not shrink under memory pressure as
/// <see cref="ArrayPool{T}.Shared"/> does. That is the price of a rent that never allocates while demand stays within the
/// bounds. A consumer that needs a different trade supplies its own pool.
/// </para>
/// <para>
/// <b>Budget accounting.</b> With a budget, a return charges the array's length before keeping it (a compare-and-swap that
/// refuses past the budget) and a rent that takes a kept array refunds it; a return the class drops refunds too. Without a
/// budget there is no accounting at all, so the hot path has no extra atomic.
/// </para>
/// <para>
/// A miss allocates a zeroed array of the class length, so a new array never exposes old process memory. Each class's
/// slots are created on its first return. The caller (<see cref="RpcBufferPool.Return"/>) clears or poisons an array
/// before it comes back; this pool never touches contents. Every member is thread-safe.
/// </para>
/// </remarks>
internal sealed class SmallBufferPool : ArrayPool<byte>
{
    /// <summary>The bytes up to which a small class keeps more than one buffer per state.</summary>
    internal const int ClassRetentionBytes = 4 << 20;

    /// <summary>The largest array a class can hold, in bytes.</summary>
    internal const int MaxLength = RpcBufferPool.SmallBufferMaxLength;

    private const int MinLengthLog2 = 4;
    private const int ClassCount = 17; // 2⁴ to 2²⁰ bytes.

    private readonly BoundedObjectPool<byte[]>?[] _classes = new BoundedObjectPool<byte[]>?[ClassCount];
    private readonly int _stateCapacity;

    // long.MaxValue when the owning pool has no budget: then nothing below is touched.
    private readonly long _retentionLimit;
    private readonly Action<byte[]>? _refundDropped;
    private long _retainedBytes;

    /// <summary>Creates a pool sized for <paramref name="envelopeStateCapacity"/> pooled states.</summary>
    /// <param name="envelopeStateCapacity">The state pool's capacity C; each class keeps at least C arrays.</param>
    /// <param name="retentionLimit">
    /// The most bytes all classes may keep together: the owning pool's <c>MaxOutstandingBytes</c>, or
    /// <see cref="long.MaxValue"/> for no limit beyond the per-class rule.
    /// </param>
    public SmallBufferPool(int envelopeStateCapacity, long retentionLimit = long.MaxValue)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(envelopeStateCapacity);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(retentionLimit);
        _stateCapacity = envelopeStateCapacity;
        _retentionLimit = retentionLimit;
        if (retentionLimit != long.MaxValue)
        {
            _refundDropped = array => Interlocked.Add(ref _retainedBytes, -array.Length);
        }
    }

    /// <summary>The number of arrays class <paramref name="length"/> keeps at most: <c>max(C, min(4C, 4 MiB / length))</c>.</summary>
    /// <param name="length">A class length: a power of two from 16 bytes to 1 MiB.</param>
    /// <returns>The class capacity; at most 2²⁰, within <see cref="BoundedObjectPool{T}.MaxCapacity"/>.</returns>
    internal int ClassCapacity(int length) => (int)Math.Max(_stateCapacity, Math.Min(4L * _stateCapacity, ClassRetentionBytes / length));

    // Test seams, exact only while the pool is quiescent: the arrays class `length` retains, and the bytes charged to the
    // retention limit (always 0 without one).
    internal int Retained(int length) => _classes[ClassIndex(length)]?.Count ?? 0;

    internal long RetainedBytes => Interlocked.Read(ref _retainedBytes);

    /// <inheritdoc/>
    public override byte[] Rent(int minimumLength)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(minimumLength);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(minimumLength, MaxLength);
        if (minimumLength == 0)
        {
            return [];
        }

        int length = (int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(minimumLength, 1 << MinLengthLog2));
        BoundedObjectPool<byte[]>? pool = Volatile.Read(ref _classes[ClassIndex(length)]);
        if (pool is not null && pool.TryRent(out byte[]? array))
        {
            if (_refundDropped is not null)
            {
                Interlocked.Add(ref _retainedBytes, -array.Length);
            }

            return array;
        }

        return new byte[length];
    }

    /// <inheritdoc/>
    /// <remarks>Arrays that are not a class length are ignored, and <paramref name="clearArray"/> is honoured.</remarks>
    public override void Return(byte[] array, bool clearArray = false)
    {
        ArgumentNullException.ThrowIfNull(array);
        int length = array.Length;
        if (length < 1 << MinLengthLog2 || length > MaxLength || !BitOperations.IsPow2(length))
        {
            return;
        }

        if (clearArray)
        {
            array.AsSpan().Clear();
        }

        if (_refundDropped is not null && !TryCharge(length))
        {
            // Keeping it would pass the budget: drop it for the GC.
            return;
        }

        int index = ClassIndex(length);
        BoundedObjectPool<byte[]> pool = Volatile.Read(ref _classes[index]) ?? CreateClass(index, length);
        pool.Return(array);
    }

    private static int ClassIndex(int length) => BitOperations.Log2((uint)length) - MinLengthLog2;

    private bool TryCharge(int length)
    {
        long current = Volatile.Read(ref _retainedBytes);
        while (true)
        {
            if (length > _retentionLimit - current)
            {
                return false;
            }

            long seen = Interlocked.CompareExchange(ref _retainedBytes, current + length, current);
            if (seen == current)
            {
                return true;
            }

            current = seen;
        }
    }

    private BoundedObjectPool<byte[]> CreateClass(int index, int length)
    {
        // A racing creator loses the swap and adopts the winner's class; the loser's slots are empty garbage. A full class
        // drops a charged array, so its drop callback refunds the charge.
        BoundedObjectPool<byte[]> created = new(ClassCapacity(length), _refundDropped);
        return Interlocked.CompareExchange(ref _classes[index], created, null) ?? created;
    }
}
