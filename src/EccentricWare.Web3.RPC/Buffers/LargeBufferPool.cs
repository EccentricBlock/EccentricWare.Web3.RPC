using System.Buffers;
using System.Numerics;

namespace EccentricWare.Web3.RPC.Buffers;

/// <summary>
/// The bounded pool for buffers over 1 MiB (§5.5). It serves power-of-two size classes from 2 MiB to 1 GiB, keeps at
/// most a fixed number of arrays in each class up to a retention cap, and drops returns beyond that. Classes above the
/// cap are allocated on every rent and never kept. <see cref="ArrayPool{T}.Shared"/> would keep several
/// arrays per class per core and trim them only under memory pressure.
/// </summary>
/// <remarks>Every member is thread-safe.</remarks>
internal sealed class LargeBufferPool
{
    /// <summary>log2 of the smallest class: 2 MiB, the first power of two above the small-pool limit.</summary>
    internal const int SmallestClassLog2 = 21;

    /// <summary>log2 of the largest class: 1 GiB, <see cref="RpcBufferPool.MaxBufferLength"/>.</summary>
    internal const int LargestClassLog2 = 30;

    // One pool per retained class, from 2 MiB up to the largest class at or below the cap.
    private readonly BoundedObjectPool<byte[]>[] _classes;

    /// <summary>Creates a pool that keeps up to <paramref name="retention"/> arrays per size class.</summary>
    /// <param name="retention">Arrays kept per class. Zero keeps none.</param>
    /// <param name="maxRetainedLength">The largest array length the pool keeps, from 2 MiB to 1 GiB.</param>
    public LargeBufferPool(int retention, long maxRetainedLength = 1L << LargestClassLog2)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxRetainedLength, 1L << SmallestClassLog2);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maxRetainedLength, 1L << LargestClassLog2);

        // A cap between two classes keeps the class below it.
        _classes = new BoundedObjectPool<byte[]>[BitOperations.Log2((ulong)maxRetainedLength) - SmallestClassLog2 + 1];
        for (int i = 0; i < _classes.Length; i++)
        {
            _classes[i] = new BoundedObjectPool<byte[]>(retention);
        }
    }

    /// <summary>Tests whether <paramref name="length"/> is a size class of this pool.</summary>
    /// <param name="length">An array length.</param>
    /// <returns><see langword="true"/> for a power of two from 2 MiB to 1 GiB.</returns>
    public static bool IsSizeClass(int length) =>
        BitOperations.IsPow2(length) && length >= 1 << SmallestClassLog2 && length <= 1 << LargestClassLog2;

    /// <summary>Takes a retained array of exactly <paramref name="length"/> bytes, or allocates one.</summary>
    /// <param name="length">A size class (<see cref="IsSizeClass"/>).</param>
    /// <returns>An array of exactly <paramref name="length"/> bytes. A retained array holds whatever its last return left.</returns>
    public byte[] Rent(int length)
    {
        if (!IsSizeClass(length))
        {
            throw new ArgumentOutOfRangeException(nameof(length), length, "The length must be a power of two from 2 MiB to 1 GiB.");
        }

        // A fresh array is zeroed. The cost falls only on a miss, and a new array never exposes old process memory.
        int index = ClassIndex(length);
        return index < _classes.Length && _classes[index].TryRent(out byte[]? array) ? array : new byte[length];
    }

    /// <summary>Keeps <paramref name="array"/> if its class is retained and has room; otherwise drops it for the GC.</summary>
    /// <param name="array">An array the caller has already cleared or poisoned.</param>
    public void Return(byte[] array)
    {
        if (IsSizeClass(array.Length))
        {
            int index = ClassIndex(array.Length);
            if (index < _classes.Length)
            {
                _classes[index].Return(array);
            }
        }
    }

    /// <summary>The number of arrays the class of <paramref name="length"/> holds.</summary>
    /// <param name="length">A size class.</param>
    /// <returns>The retained count.</returns>
    internal int RetainedCount(int length)
    {
        int index = ClassIndex(length);
        return index < _classes.Length ? _classes[index].Count : 0;
    }

    private static int ClassIndex(int length) => BitOperations.Log2((uint)length) - SmallestClassLog2;
}
