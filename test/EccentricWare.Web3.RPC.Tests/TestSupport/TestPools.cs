using System.Buffers;
using EccentricWare.Web3.RPC.Buffers;

namespace EccentricWare.Web3.RPC.Tests.TestSupport;

/// <summary>Buffer pools for tests. Imported statically into every test file by the project.</summary>
internal static class TestPools
{
    public static RpcBufferPool NewPool(ArrayPool<byte>? smallPool = null, long budget = long.MaxValue, int capacity = 8, bool poison = true) =>
        new(poisonReturnedBuffers: poison, smallPool: smallPool, maxOutstandingBytes: budget, envelopeStateCapacity: capacity);

    /// <summary>
    /// Brings <paramref name="pool"/>'s small byte pool to a peak of <paramref name="count"/> buffers in every class from
    /// 16 bytes to <paramref name="maxLength"/>: rents them all through the budgeted pool, then returns them. The pools
    /// are exact, so they allocate only on a new peak of concurrent rents; warm-up rounds force the peak of the payload
    /// buffers (every read is live at once) but not of the shorter-lived rents inside a walk, whose overlap is up to
    /// the scheduler. Pre-filling past that peak makes the steady state deterministic.
    /// </summary>
    /// <param name="pool">The pool; its budget must cover the rents.</param>
    /// <param name="count">Buffers per class: at least the most a class is rented at once.</param>
    /// <param name="maxLength">The largest class, a power of two up to 1 MiB.</param>
    public static void Prefill(RpcBufferPool pool, int count, int maxLength)
    {
        byte[][] held = new byte[count][];
        for (int length = 16; length <= maxLength; length <<= 1)
        {
            for (int i = 0; i < count; i++)
            {
                Assert.IsTrue(pool.TryRent(length, out byte[]? array), "the budget must cover the prefill");
                held[i] = array;
            }

            for (int i = 0; i < count; i++)
            {
                pool.Return(held[i], 0);
                held[i] = null!;
            }
        }
    }
}
