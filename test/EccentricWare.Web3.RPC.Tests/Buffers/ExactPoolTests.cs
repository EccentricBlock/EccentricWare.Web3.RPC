using System.Buffers;
using System.Reflection;
using EccentricWare.Web3.RPC.Buffers;

namespace EccentricWare.Web3.RPC.Tests.Buffers;

/// <summary>
/// The exact pools (§5.3, §5.5): <see cref="BoundedObjectPool{T}"/> never misses or drops while the objects in
/// circulation fit its capacity, however threads interleave; over capacity it conserves objects and keeps its bound; a
/// corrupt slot is counted, never thrown. <see cref="SmallBufferPool"/> rounds, bounds and reuses as documented. The
/// class runs alone: the stress tests use every core.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class ExactPoolTests
{
    private const int MiB = 1 << 20;
    private static readonly TimeSpan StressTime = TimeSpan.FromMilliseconds(700);

    [TestMethod]
    public void Constructor_CapacityAboveTheIndexBits_Throws()
    {
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new BoundedObjectPool<object>(BoundedObjectPool<object>.MaxCapacity + 1));
        Assert.IsGreaterThanOrEqualTo(1 << 20, BoundedObjectPool<object>.MaxCapacity, "the largest EnvelopeStateCapacity fits");
    }

    [TestMethod]
    [DataRow(1, 1)]
    [DataRow(2, 2)]
    [DataRow(4, 4)]
    [DataRow(16, 16)]
    [DataRow(16, 64)]
    [DataRow(64, 64)]
    public void Stress_PopulationWithinCapacity_NeverMissesNorDrops(int threads, int capacity)
    {
        // One object per thread, so the population equals the thread count and never exceeds the capacity: any miss
        // or drop is spurious. Yields mid-operation widen the windows a preempted thread leaves open.
        int drops = 0;
        BoundedObjectPool<Item> pool = new(capacity, _ => Interlocked.Increment(ref drops));
        for (int i = 0; i < threads; i++)
        {
            pool.Return(new Item());
        }

        (long misses, long violations, long operations) = Hammer(pool, threads, yieldEvery: 7);

        Assert.AreEqual(0, misses, $"spurious misses in {operations} rents");
        Assert.AreEqual(0, drops, "spurious drops");
        Assert.AreEqual(0, violations, "an object was handed to two renters at once");
        Assert.AreEqual(0, pool.CorruptSlots);
        AssertDistinctAndCount(pool, threads);
    }

    [TestMethod]
    [DataRow(4, 2)]
    [DataRow(16, 4)]
    [DataRow(32, 16)]
    public void Stress_OverCapacity_ConservesObjectsAndKeepsTheBound(int threads, int capacity)
    {
        // More objects than slots: misses and drops are legitimate, including the documented drop near a full pool
        // while a renter is between its two stack operations. Every object is either retained, dropped or newly made.
        long drops = 0;
        BoundedObjectPool<Item> pool = new(capacity, _ => Interlocked.Increment(ref drops));
        (long misses, long violations, _) = Hammer(pool, threads, yieldEvery: 3);

        int retained = AssertDistinctAndCount(pool, expected: null);
        Assert.IsLessThanOrEqualTo(capacity, retained);
        Assert.AreEqual(misses, retained + drops, "every object made on a miss is retained or dropped");
        Assert.AreEqual(0, violations);
        Assert.AreEqual(0, pool.CorruptSlots);
    }

    [TestMethod]
    public void DropsOnlyWhenEverySlotIsTaken_Sequentially()
    {
        List<Item> dropped = [];
        BoundedObjectPool<Item> pool = new(2, dropped.Add, maxStripes: 1);
        Item a = new(), b = new(), c = new();

        pool.Return(a);
        pool.Return(b);
        pool.Return(c);
        Assert.HasCount(1, dropped);
        Assert.AreSame(c, dropped[0]);

        Assert.IsTrue(pool.TryRent(out Item? first));
        pool.Return(c);
        Assert.HasCount(1, dropped, "a freed slot takes the next return");
        Assert.AreSame(b, first, "last in, first out");
    }

    [TestMethod]
    public void EmptiedFullSlot_IsCountedAsCorruptAndTreatedAsAMiss()
    {
        BoundedObjectPool<Item> pool = new(2, null, maxStripes: 1);
        Item a = new();
        pool.Return(a);

        // Simulate the effect of a bug: the slot the Full stack points at no longer holds its object.
        object?[] slots = (object?[])typeof(BoundedObjectPool<Item>).GetField("_slots", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(pool)!;
        slots[0] = null;

        Assert.IsFalse(pool.TryRent(out Item? missing), "a corrupt slot is a miss, never a throw or a null object");
        Assert.IsNull(missing);
        Assert.AreEqual(1, pool.CorruptSlots);

        pool.Return(a);
        Assert.IsTrue(pool.TryRent(out Item? again), "the slot went back to the free stack and works");
        Assert.AreSame(a, again);
    }

    [TestMethod]
    public void OccupiedFreeSlot_IsCountedAsCorruptAndTheObjectDropped()
    {
        List<Item> dropped = [];
        BoundedObjectPool<Item> pool = new(1, dropped.Add);
        object?[] slots = (object?[])typeof(BoundedObjectPool<Item>).GetField("_slots", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(pool)!;
        slots[0] = new Item();
        Item b = new();

        pool.Return(b);

        Assert.AreEqual(1, pool.CorruptSlots);
        Assert.HasCount(1, dropped);
        Assert.AreSame(b, dropped[0], "the occupied slot is left alone");
        Assert.IsFalse(pool.TryRent(out _), "the lost slot is not in the full stack");
    }

    [TestMethod]
    public void DefaultSmallPool_IsTheBoundedExactPool_AndASuppliedPoolIsKept()
    {
        ArrayPool<byte> supplied = ArrayPool<byte>.Create();

        Assert.IsInstanceOfType<SmallBufferPool>(new RpcBufferPool().SmallPool);
        Assert.AreSame(supplied, new RpcBufferPool(smallPool: supplied).SmallPool);
    }

    [TestMethod]
    [DataRow(16, 16, 64)]
    [DataRow(16, 1024, 64)]
    [DataRow(16, 16 * 1024, 64)]
    [DataRow(16, 64 * 1024, 64)]
    [DataRow(16, 256 * 1024, 16)]
    [DataRow(16, MiB, 16)]
    [DataRow(64, 128 * 1024, 64)]
    [DataRow(64, MiB, 64)]
    [DataRow(1 << 20, 16, 1 << 20)]
    [DataRow(1, 16, 4)]
    [DataRow(1, MiB, 4)]
    [DataRow(2, 512 * 1024, 8)]
    [DataRow(2, MiB, 4)]
    public void ClassCapacity_IsAtLeastOnePerState_AndUpToFourWithinFourMiB(int stateCapacity, int length, int expected)
    {
        Assert.AreEqual(expected, new SmallBufferPool(stateCapacity).ClassCapacity(length));
    }

    [TestMethod]
    [DataRow(1, 8_388_544L)]
    [DataRow(2, 12_582_784L)]
    [DataRow(64, 142_602_240L)]
    [DataRow(1024, 2_155_806_720L)]
    public void WorstCaseRetention_IsAboutTwoMiBPerStateForTheLargeClasses(int stateCapacity, long expected)
    {
        // The figures the docs quote. From C = 128 every class from 32 KiB to 1 MiB keeps exactly C arrays, C × 2,016 KiB;
        // below that the 32 KiB class keeps up to 128. The classes up to 16 KiB come on top.
        SmallBufferPool pool = new(stateCapacity);
        long small = 0, large = 0;
        for (int length = 16; length <= MiB; length <<= 1)
        {
            long bytes = (long)pool.ClassCapacity(length) * length;
            if (length <= 16 * 1024)
            {
                small += bytes;
            }
            else
            {
                large += bytes;
            }
        }

        Assert.AreEqual(expected, small + large);
        if (stateCapacity >= 128)
        {
            Assert.AreEqual(stateCapacity * 2_016L * 1024, large, "C × 2,016 KiB for 32 KiB to 1 MiB");
        }
    }

    [TestMethod]
    public void Rent_RoundsUpToAClass_AndRejectsOutOfRange()
    {
        SmallBufferPool pool = new(4);

        Assert.IsEmpty(pool.Rent(0));
        Assert.HasCount(16, pool.Rent(1));
        Assert.HasCount(32, pool.Rent(17));
        Assert.HasCount(MiB, pool.Rent(MiB));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => pool.Rent(MiB + 1));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => pool.Rent(-1));
    }

    [TestMethod]
    public void Return_IgnoresForeignLengths_AndHonoursClearArray()
    {
        SmallBufferPool pool = new(4);
        pool.Return(new byte[100]);
        pool.Return(new byte[8]);
        pool.Return(new byte[2 * MiB]);
        Assert.AreEqual(0, pool.Retained(128));

        byte[] array = pool.Rent(64);
        array.AsSpan().Fill(0x5A);
        pool.Return(array, clearArray: true);
        byte[] again = pool.Rent(64);

        Assert.AreSame(array, again);
        Assert.IsLessThan(0, again.AsSpan().IndexOfAnyExcept((byte)0), "cleared on return");
    }

    [TestMethod]
    public void Class_RetainsUpToItsCapacity_ThenDrops()
    {
        SmallBufferPool pool = new(16);
        int capacity = pool.ClassCapacity(MiB);
        byte[][] arrays = new byte[capacity + 3][];
        for (int i = 0; i < arrays.Length; i++)
        {
            arrays[i] = pool.Rent(MiB);
        }

        foreach (byte[] array in arrays)
        {
            pool.Return(array);
        }

        Assert.AreEqual(capacity, pool.Retained(MiB));
        HashSet<byte[]> kept = new(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < capacity; i++)
        {
            Assert.IsTrue(kept.Add(pool.Rent(MiB)));
        }

        Assert.IsTrue(kept.SetEquals(arrays.Take(capacity)), "the first returns were kept, the extra ones dropped");
        Assert.DoesNotContain(pool.Rent(MiB), kept, "an empty class allocates");
    }

    [TestMethod]
    public void RetentionLimit_SmallerThanOneClassNeeds_KeepsOnlyWhatFits_AndRentsRefund()
    {
        // The 128 KiB class would keep 64 arrays at this capacity; a 256 KiB limit lets it keep two.
        const int Length = 128 * 1024;
        SmallBufferPool pool = new(64, retentionLimit: 2 * Length);
        byte[][] arrays = [new byte[Length], new byte[Length], new byte[Length], new byte[Length]];
        foreach (byte[] array in arrays)
        {
            pool.Return(array);
        }

        Assert.AreEqual(2, pool.Retained(Length), "past the limit, returns are dropped");
        Assert.AreEqual(2 * Length, pool.RetainedBytes);

        byte[] rented = pool.Rent(Length);
        Assert.IsTrue(arrays.Take(2).Contains(rented), "a kept array");
        Assert.AreEqual(Length, pool.RetainedBytes, "a rent refunds its charge");
        pool.Return(arrays[2]);
        Assert.AreEqual(2, pool.Retained(Length), "the refund makes room again");
        Assert.AreEqual(2 * Length, pool.RetainedBytes);
    }

    [TestMethod]
    public void RetentionLimit_FullClassDropRefunds()
    {
        // At C = 1 the 1 MiB class keeps max(1, min(4, 4)) = 4 arrays. A fifth return is charged, then dropped by the
        // full class, and must be refunded.
        SmallBufferPool pool = new(1, retentionLimit: 64L * MiB);
        for (int i = 0; i < 5; i++)
        {
            pool.Return(new byte[MiB]);
        }

        Assert.AreEqual(4, pool.Retained(MiB));
        Assert.AreEqual(4L * MiB, pool.RetainedBytes, "the dropped fifth array's charge was refunded");
    }

    [TestMethod]
    public void RetentionLimit_UnderContention_NeverPassesTheLimit()
    {
        const long Limit = 3L * MiB;
        SmallBufferPool pool = new(64, retentionLimit: Limit);
        long over = 0;
        long end = Environment.TickCount64 + 600;
        Parallel.For(0, Environment.ProcessorCount, t =>
        {
            Random random = new(t);
            while (Environment.TickCount64 < end)
            {
                int length = 16 << random.Next(17);
                byte[] array = pool.Rent(length);
                if (pool.RetainedBytes > Limit)
                {
                    Interlocked.Increment(ref over);
                }

                pool.Return(array);
            }
        });

        Assert.AreEqual(0, over, "retained bytes passed the limit");
        long retained = 0;
        for (int length = 16; length <= MiB; length <<= 1)
        {
            retained += (long)pool.Retained(length) * length;
        }

        Assert.AreEqual(retained, pool.RetainedBytes, "the charge matches the kept arrays when quiescent");
        Assert.IsLessThanOrEqualTo(Limit, retained);
    }

    [TestMethod]
    public void RpcBufferPool_WithABudget_KeepsNoMoreSmallBuffersThanTheBudget()
    {
        RpcBufferPool limited = new(poisonReturnedBuffers: false, maxOutstandingBytes: MiB);
        SmallBufferPool small = (SmallBufferPool)limited.SmallPool;
        byte[][] held = new byte[8][];
        for (int i = 0; i < held.Length; i++)
        {
            Assert.IsTrue(limited.TryRent(128 * 1024, out held[i]!));
        }

        foreach (byte[] array in held)
        {
            limited.Return(array, 0);
        }

        Assert.AreEqual(8, small.Retained(128 * 1024));
        Assert.AreEqual(MiB, small.RetainedBytes);
        Assert.IsLessThanOrEqualTo(limited.MaxOutstandingBytes, small.RetainedBytes);
        Assert.AreEqual(0, ((SmallBufferPool)new RpcBufferPool().SmallPool).RetainedBytes, "no budget, no accounting");
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    public void SmallCapacity_ClassBelowTheStripeCount_KeepsItsCapacityFromAnyCore(int stateCapacity)
    {
        // The 1 MiB class keeps 4 arrays here, fewer than the stripes on most machines: returns from many threads
        // (cores) still land in the class's few slots, and every one is reused.
        SmallBufferPool pool = new(stateCapacity);
        int capacity = pool.ClassCapacity(MiB);
        byte[][] arrays = Enumerable.Range(0, capacity + 1).Select(_ => new byte[MiB]).ToArray();
        Parallel.ForEach(arrays, new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount }, array => pool.Return(array));

        Assert.AreEqual(capacity, pool.Retained(MiB));
        HashSet<byte[]> rented = new(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < capacity; i++)
        {
            Assert.IsTrue(rented.Add(pool.Rent(MiB)));
        }

        Assert.IsTrue(rented.IsSubsetOf(arrays), "every kept array is reused");
        Assert.DoesNotContain(pool.Rent(MiB), arrays, "an empty class allocates");
    }

    [TestMethod]
    public void DefaultPool_PoisonsAndClearsThroughTheBudgetedPool()
    {
        RpcBufferPool poisoning = new(poisonReturnedBuffers: true);
        Assert.IsTrue(poisoning.TryRent(1000, out byte[]? poisoned));
        poisoned.AsSpan().Fill(0x11);
        poisoning.Return(poisoned, 10);
        Assert.IsTrue(poisoning.TryRent(1000, out byte[]? again));
        Assert.AreSame(poisoned, again);
        BufferAssert.All(again, RpcBufferPool.PoisonByte);

        RpcBufferPool clearing = new(poisonReturnedBuffers: false);
        Assert.IsTrue(clearing.TryRent(1000, out byte[]? used));
        used.AsSpan().Fill(0x22);
        clearing.Return(used, 10);
        Assert.IsTrue(clearing.TryRent(1000, out byte[]? reused));
        Assert.AreSame(used, reused);
        Assert.IsLessThan(0, reused.AsSpan(0, 10).IndexOfAnyExcept((byte)0), "the used region is cleared");
        Assert.AreEqual((byte)0x22, reused[10], "only the used region is cleared");
        clearing.Return(reused, reused.Length);
    }

    [TestMethod]
    public void DefaultPool_BudgetRefusalLeavesNothingCharged()
    {
        RpcBufferPool pool = new(poisonReturnedBuffers: false, maxOutstandingBytes: 32 * 1024);
        Assert.IsTrue(pool.TryRent(16 * 1024, out byte[]? a));
        Assert.IsTrue(pool.TryRent(16 * 1024, out byte[]? b));

        Assert.IsFalse(pool.TryRent(1, out byte[]? refused));
        Assert.IsNull(refused);
        Assert.AreEqual(32 * 1024, pool.OutstandingBytes);

        pool.Return(a, 0);
        pool.Return(b, 0);
        Assert.AreEqual(0, pool.OutstandingBytes);
        Assert.IsTrue(pool.TryRent(16 * 1024, out byte[]? c));
        Assert.IsTrue(ReferenceEquals(c, a) || ReferenceEquals(c, b), "the pool reuses a returned buffer");
        pool.Return(c, 0);
    }

    [TestMethod]
    [TestCategory(Allocations.Category)]
    public void DefaultPool_UnderContention_AllocatesNothingAfterWarmUp()
    {
        // At most 32 threads, each holding one buffer at a time; the default pool keeps at least one per pooled state in
        // every class (64 at this capacity on 16 cores), so the run stays within the documented bound.
        int threads = Math.Min(Environment.ProcessorCount, 32);
        RpcBufferPool pool = new(poisonReturnedBuffers: false);
        TestPools.Prefill(pool, 2 * threads, 64 * 1024);
        void Cycle(int i)
        {
            int length = 1024 << (i % 7);
            if (!pool.TryRent(length, out byte[]? array))
            {
                throw new InvalidOperationException("refused");
            }

            if (i % 3 == 0)
            {
                Thread.Yield();
            }

            pool.Return(array, 64);
        }

        IReadOnlyList<long> rounds;
        using (ParallelSyncRounds run = new(threads, 20_000, Cycle, TimeSpan.FromSeconds(60)))
        {
            rounds = run.Run(warmUp: 2, measured: 6);
        }

        Allocations.Check(() => Assert.IsTrue(rounds.All(bytes => bytes == 0), string.Join(", ", rounds)));
        Assert.AreEqual(0, pool.OutstandingBytes);
    }

    // Each thread rents (making a new object on a miss), checks it is the only holder, sometimes yields, and returns.
    private static (long Misses, long Violations, long Operations) Hammer(BoundedObjectPool<Item> pool, int threads, int yieldEvery)
    {
        long misses = 0, violations = 0, operations = 0;
        long end = Environment.TickCount64 + (long)StressTime.TotalMilliseconds;
        using Barrier start = new(threads);
        Thread[] workers = new Thread[threads];
        for (int t = 0; t < threads; t++)
        {
            workers[t] = new Thread(() =>
            {
                start.SignalAndWait();
                long m = 0, v = 0, n = 0;
                while (Environment.TickCount64 < end)
                {
                    for (int k = 0; k < 256; k++, n++)
                    {
                        if (!pool.TryRent(out Item? item))
                        {
                            m++;
                            item = new Item();
                        }

                        if (Interlocked.Exchange(ref item.Holders, 1) != 0)
                        {
                            v++;
                        }

                        if (k % yieldEvery == 0)
                        {
                            Thread.Yield();
                        }

                        Volatile.Write(ref item.Holders, 0);
                        pool.Return(item);
                    }
                }

                Interlocked.Add(ref misses, m);
                Interlocked.Add(ref violations, v);
                Interlocked.Add(ref operations, n);
            });
            workers[t].Start();
        }

        foreach (Thread worker in workers)
        {
            worker.Join();
        }

        return (misses, violations, operations);
    }

    private static int AssertDistinctAndCount(BoundedObjectPool<Item> pool, int? expected)
    {
        int counted = pool.Count;
        HashSet<Item> seen = new(ReferenceEqualityComparer.Instance);
        while (pool.TryRent(out Item? item))
        {
            Assert.IsTrue(seen.Add(item), "an object was pooled twice");
        }

        Assert.HasCount(counted, seen, "Count matches the retained objects when quiescent");
        if (expected is int count)
        {
            Assert.HasCount(count, seen);
        }

        return seen.Count;
    }

    private sealed class Item
    {
        public int Holders;
    }
}
