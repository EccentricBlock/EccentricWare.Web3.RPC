using EccentricWare.Web3.RPC.Buffers;

namespace EccentricWare.Web3.RPC.Tests.Buffers;

/// <summary>
/// Steady-state allocation checks (§5.7). Each test warms up, then measures the current thread with
/// <see cref="GC.GetAllocatedBytesForCurrentThread"/>. The class runs alone so other tests cannot disturb the timing
/// of tier-up or pool warm-up.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class BufferAllocationTests
{
    [TestMethod]
    [TestCategory(Allocations.Category)]
    public void SmallRentAndReturn_AllocateNothingAfterWarmUp()
    {
        // A dedicated pool: ArrayPool<byte>.Shared trims its per-thread arrays after Gen2 collections that other
        // tests trigger, and a refill would show up here as an allocation that is not this library's.
        RpcBufferPool pool = new(poisonReturnedBuffers: true, smallPool: System.Buffers.ArrayPool<byte>.Create(), maxOutstandingBytes: 1 << 20);
        RentAndReturn(pool, 100);

        long allocated = Allocations.OnThisThread(() => RentAndReturn(pool, 10_000));

        Allocations.Check(() => Assert.AreEqual(0, allocated));
        Assert.AreEqual(0, pool.OutstandingBytes);
    }

    [TestMethod]
    [TestCategory(Allocations.Category)]
    public void LargeRentAndReturn_AllocateNothingAfterWarmUp()
    {
        RpcBufferPool pool = new(poisonReturnedBuffers: false);
        LargeCycle(pool, 2);

        long allocated = Allocations.OnThisThread(() => LargeCycle(pool, 50));

        Allocations.Check(() => Assert.AreEqual(0, allocated));
        Assert.AreEqual(0, pool.OutstandingBytes);
    }

    [TestMethod]
    [TestCategory(Allocations.Category)]
    public void RefusedRent_AllocatesNothing()
    {
        RpcBufferPool pool = new(poisonReturnedBuffers: false, maxOutstandingBytes: 100);
        Refuse(pool, 10);

        long allocated = Allocations.OnThisThread(() => Refuse(pool, 10_000));

        Allocations.Check(() => Assert.AreEqual(0, allocated));
        Assert.AreEqual(0, pool.OutstandingBytes);
    }

    [TestMethod]
    [TestCategory(Allocations.Category)]
    public void ObjectPoolRentAndReturn_AllocateNothing()
    {
        BoundedObjectPool<object> pool = new(8);
        object item = new();
        pool.Return(item);
        ObjectPoolCycle(pool, 10);

        long allocated = Allocations.OnThisThread(() => ObjectPoolCycle(pool, 10_000));

        Allocations.Check(() => Assert.AreEqual(0, allocated));
        Assert.AreEqual(1, pool.Count);
    }

    [TestMethod]
    [TestCategory(Allocations.Category)]
    public void PooledListAddAndClear_AllocateNothingAfterWarmUp()
    {
        using PooledList<long> list = new();
        ListCycle(list, 2);

        long allocated = Allocations.OnThisThread(() => ListCycle(list, 1000));

        Allocations.Check(() => Assert.AreEqual(0, allocated));
    }

    [TestMethod]
    [TestCategory(Allocations.Category)]
    public void PooledBufferWriter_10kWrites_AllocateNothingAfterWarmUp()
    {
        RpcBufferPool pool = new(poisonReturnedBuffers: true);
        using PooledBufferWriter writer = new(pool);
        WriteMany(writer, 10_000);

        long allocated = Allocations.OnThisThread(() => WriteMany(writer, 10_000));

        Allocations.Check(() => Assert.AreEqual(0, allocated));
        writer.Dispose();
        Assert.AreEqual(0, pool.OutstandingBytes, "outgrown buffers were returned as the writer grew");
    }


    private static void RentAndReturn(RpcBufferPool pool, int iterations)
    {
        for (int i = 0; i < iterations; i++)
        {
            int length = 16 << (i % 12);
            if (!pool.TryRent(length, out byte[]? array))
            {
                throw new InvalidOperationException("Unexpected refusal.");
            }

            array[0] = 1;
            pool.Return(array, 1);
        }
    }

    private static void LargeCycle(RpcBufferPool pool, int iterations)
    {
        for (int i = 0; i < iterations; i++)
        {
            if (!pool.TryRent(2 << 20, out byte[]? array))
            {
                throw new InvalidOperationException("Unexpected refusal.");
            }

            array[0] = 1;
            pool.Return(array, 1);
        }
    }

    private static void Refuse(RpcBufferPool pool, int iterations)
    {
        for (int i = 0; i < iterations; i++)
        {
            if (pool.TryRent(1000, out _))
            {
                throw new InvalidOperationException("Unexpected rent.");
            }
        }
    }

    private static void ObjectPoolCycle(BoundedObjectPool<object> pool, int iterations)
    {
        for (int i = 0; i < iterations; i++)
        {
            if (!pool.TryRent(out object? item))
            {
                throw new InvalidOperationException("Unexpected empty pool.");
            }

            pool.Return(item);
        }
    }

    private static void ListCycle(PooledList<long> list, int iterations)
    {
        for (int i = 0; i < iterations; i++)
        {
            for (int j = 0; j < 64; j++)
            {
                list.Add(j);
            }

            list.Clear();
        }
    }

    private static void WriteMany(PooledBufferWriter writer, int writes)
    {
        for (int i = 0; i < writes; i++)
        {
            Span<byte> span = writer.GetSpan(16);
            "0123456789abcdef"u8.CopyTo(span);
            writer.Advance(16);
            if (writer.WrittenCount >= 64 * 1024)
            {
                writer.Reset();
            }
        }
    }
}
