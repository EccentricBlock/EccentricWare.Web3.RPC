using EccentricWare.Web3.RPC.Buffers;

namespace EccentricWare.Web3.RPC.Tests.Buffers;

/// <summary>
/// The stripes of <see cref="BoundedObjectPool{T}"/> (§5.3): S = min(ProcessorCount, capacity) stripes share exactly
/// <c>capacity</c> slots; a rent or return that finds its own stripe empty takes from another, and misses or drops only
/// when a double collect shows every stripe empty at once. The internal overloads that take a home stripe stand in for a
/// thread moving cores. The class runs alone: the stress tests use every core.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class StripedPoolTests
{
    private static readonly TimeSpan StressTime = TimeSpan.FromMilliseconds(600);

    public static IEnumerable<object[]> StripeShapes()
    {
        int cores = Environment.ProcessorCount;

        // (capacity, maxStripes): S = 1, 2, ProcessorCount, and capacity below ProcessorCount (C = 1 and 2 included).
        yield return [8, 1];
        yield return [8, 2];
        yield return [4 * cores, cores];
        yield return [1, cores];
        yield return [2, cores];
        yield return [Math.Max(1, cores / 2), cores];
        yield return [(3 * cores) + 1, cores];
    }

    [TestMethod]
    [DynamicData(nameof(StripeShapes))]
    public void Stripes_ShareExactlyTheCapacity(int capacity, int maxStripes)
    {
        int dropped = 0;
        BoundedObjectPool<Item> pool = new(capacity, _ => dropped++, maxStripes);
        Assert.AreEqual(Math.Min(capacity, maxStripes), pool.StripeCount);

        // Every return lands on stripe 0, so all but its own share must come from other stripes' free slots.
        for (int i = 0; i < capacity; i++)
        {
            pool.Return(new Item(), home: 0);
        }

        Assert.AreEqual(0, dropped, "every slot, on whichever stripe, takes a return");
        Assert.AreEqual(capacity, pool.Count);
        pool.Return(new Item(), home: pool.StripeCount - 1);
        Assert.AreEqual(1, dropped, "one more than the capacity is dropped");

        // Every rent comes from the last stripe, which holds none of them: the scan finds all, then a real miss.
        for (int i = 0; i < capacity; i++)
        {
            Assert.IsTrue(pool.TryRent(pool.StripeCount - 1, out _), $"rent {i} of {capacity}");
        }

        Assert.IsFalse(pool.TryRent(0, out _));
        Assert.AreEqual(0, pool.CorruptSlots);
    }

    [TestMethod]
    [DynamicData(nameof(StripeShapes))]
    public void HomeTable_MapsEveryProcessorToItsStripe(int capacity, int maxStripes)
    {
        // The hot path reads the home stripe from a table instead of dividing; it must equal id % S for every processor
        // id the table covers. Ids past ProcessorCount fall back to the division, which only a host that numbers
        // processors sparsely reaches; no test can force that.
        BoundedObjectPool<Item> pool = new(capacity, null, maxStripes);
        int[] map = (int[])typeof(BoundedObjectPool<Item>).GetField("_homeByProcessor", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(pool)!;

        if (pool.StripeCount <= 1)
        {
            Assert.IsEmpty(map, "one stripe needs no table: every thread's home is stripe 0");
            return;
        }

        Assert.HasCount(Environment.ProcessorCount, map);
        for (int id = 0; id < map.Length; id++)
        {
            Assert.AreEqual(id % pool.StripeCount, map[id]);
        }
    }

    [TestMethod]
    [DataRow(-1)]
    [DataRow(int.MinValue)]
    [DataRow(int.MaxValue)]
    [DataRow(1 << 20)]
    public void StripeOf_AnyProcessorId_GivesAValidStripe(int processorId)
    {
        // Some hosts report ids past ProcessorCount, or negative ones; each must map to a stripe, never index out of range.
        foreach ((int capacity, int stripes) in new[] { (1, 1), (2, 2), (7, 3), (64, Math.Max(2, Environment.ProcessorCount)) })
        {
            BoundedObjectPool<Item> pool = new(capacity, null, stripes);
            int stripe = pool.StripeOf(processorId);
            int expected = pool.StripeCount <= 1 ? 0 : (int)((uint)processorId % (uint)pool.StripeCount);
            Assert.AreEqual(expected, stripe, $"capacity {capacity}, {pool.StripeCount} stripes");
            pool.Return(new Item(), stripe);
            Assert.IsTrue(pool.TryRent(stripe, out _));
        }
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void MalformedHead_IsCountedAsCorrupt_AndTreatedAsEmpty(bool full)
    {
        // A head whose index is past the capacity can only follow a bug. It must not hang the caller: it is counted and
        // read as an empty stack, so a rent misses on Full and a return drops on Free.
        int dropped = 0;
        BoundedObjectPool<Item> pool = new(4, _ => dropped++, maxStripes: 1);
        SetHead(pool, stripe: 0, full, word: 0x1F_FFFF);

        Task done = Task.Run(() =>
        {
            if (full)
            {
                Assert.IsFalse(pool.TryRent(0, out _), "a miss, not a spin");
            }
            else
            {
                pool.Return(new Item(), 0);
            }
        });

        Assert.IsTrue(done.Wait(TimeSpan.FromSeconds(10)), "the pool spun on a malformed head");
        Assert.IsGreaterThanOrEqualTo(1, pool.CorruptSlots);
        Assert.AreEqual(full ? 0 : 1, dropped);
    }

    [TestMethod]
    public void MalformedHeadOnAnotherStripe_DoesNotHangTheScan()
    {
        // The double collect re-reads a malformed head unchanged, so the scan ends with a miss instead of retrying for ever.
        BoundedObjectPool<Item> pool = new(4, null, maxStripes: 2);
        SetHead(pool, stripe: 1, full: true, word: 0x1F_FFFF);

        Task<bool> rent = Task.Run(() => pool.TryRent(0, out _));

        Assert.IsTrue(rent.Wait(TimeSpan.FromSeconds(10)), "the scan spun on a malformed head");
        Assert.IsFalse(rent.Result);
        Assert.IsGreaterThanOrEqualTo(1, pool.CorruptSlots);
    }

    [TestMethod]
    public void Imbalance_ReturnsOnOneStripeRentsOnAnother_NeverMissWhileAnythingIsPooled()
    {
        int stripes = Math.Max(2, Environment.ProcessorCount);
        BoundedObjectPool<Item> pool = new(4 * stripes, null, stripes);
        for (int lap = 0; lap < 50; lap++)
        {
            int pooled = 1 + (lap % (4 * stripes));
            for (int i = 0; i < pooled; i++)
            {
                pool.Return(new Item(), home: 1);
            }

            for (int i = 0; i < pooled; i++)
            {
                Assert.IsTrue(pool.TryRent(0, out _), $"lap {lap}: rent {i} with {pooled - i} pooled on stripe 1");
            }

            Assert.IsFalse(pool.TryRent(0, out _), "empty now");
        }
    }

    [TestMethod]
    public void Migration_RentOnOneStripeReturnOnAnother_KeepsTheObjectsAndTheBound()
    {
        int stripes = Math.Max(2, Environment.ProcessorCount);
        int dropped = 0;
        BoundedObjectPool<Item> pool = new(stripes, _ => dropped++, stripes);
        Item[] items = new Item[stripes];
        for (int i = 0; i < stripes; i++)
        {
            items[i] = new Item();
            pool.Return(items[i], home: i);
        }

        // Each lap moves every object from stripe k to stripe k + 1, as threads that change cores would.
        for (int lap = 0; lap < 200; lap++)
        {
            for (int k = 0; k < stripes; k++)
            {
                Assert.IsTrue(pool.TryRent(k, out Item? item));
                pool.Return(item, home: (k + 1 + lap) % stripes);
            }
        }

        Assert.AreEqual(0, dropped);
        HashSet<Item> seen = new(ReferenceEqualityComparer.Instance);
        while (pool.TryRent(0, out Item? item))
        {
            Assert.IsTrue(seen.Add(item));
        }

        Assert.IsTrue(seen.SetEquals(items), "the same objects, each once");
        Assert.AreEqual(0, pool.CorruptSlots);
    }

    [TestMethod]
    [DynamicData(nameof(StripeShapes))]
    public void Stress_WithMigration_WithinCapacity_NeverMissesNorDrops(int capacity, int maxStripes)
    {
        // One object per thread, at most `capacity` threads, and every rent and return on a random stripe: any miss or
        // drop would be spurious.
        int threads = Math.Min(capacity, Environment.ProcessorCount);
        long dropped = 0;
        BoundedObjectPool<Item> pool = new(capacity, _ => Interlocked.Increment(ref dropped), maxStripes);
        for (int i = 0; i < threads; i++)
        {
            pool.Return(new Item(), home: i % pool.StripeCount);
        }

        (long misses, long created, long violations) = Hammer(pool, threads);

        Assert.AreEqual(0, misses, "spurious misses");
        Assert.AreEqual(0, dropped, "spurious drops");
        Assert.AreEqual(0, violations, "an object was handed to two renters at once");
        Assert.AreEqual(0, created);
        Assert.AreEqual(0, pool.CorruptSlots);
        Assert.AreEqual(threads, Drain(pool), "every object is back");
    }

    [TestMethod]
    [DynamicData(nameof(StripeShapes))]
    public void Stress_OverCapacity_WithMigration_ConservesObjects(int capacity, int maxStripes)
    {
        // Three objects per slot in circulation: misses and drops are legitimate. Pooled + held + dropped = created; the
        // threads hold nothing at the end.
        int threads = Environment.ProcessorCount;
        long dropped = 0;
        BoundedObjectPool<Item> pool = new(capacity, _ => Interlocked.Increment(ref dropped), maxStripes);

        long createdBefore = Item.Created;
        (long misses, _, long violations) = Hammer(pool, threads);
        long created = Item.Created - createdBefore;

        int pooled = Drain(pool);
        Assert.AreEqual(created, misses, "an object is made only on a miss");
        Assert.AreEqual(created, pooled + dropped, $"pooled {pooled} + dropped {dropped} = created {created} (the threads hold none at the end)");
        Assert.IsLessThanOrEqualTo(capacity, pooled);
        Assert.AreEqual(0, violations);
        Assert.AreEqual(0, pool.CorruptSlots);
    }

    [TestMethod]
    public void PublicOverloads_UseTheThreadsOwnStripe_AndStayExactAcrossCores()
    {
        // The public overloads pick the stripe from the current processor; threads that the scheduler moves around
        // exercise real migration. One object per thread, capacity per thread: no miss, no drop.
        int threads = Environment.ProcessorCount;
        long dropped = 0, misses = 0;
        BoundedObjectPool<Item> pool = new(threads, _ => Interlocked.Increment(ref dropped));
        for (int i = 0; i < threads; i++)
        {
            pool.Return(new Item());
        }

        long end = Environment.TickCount64 + (long)StressTime.TotalMilliseconds;
        Parallel.For(0, threads, new ParallelOptions { MaxDegreeOfParallelism = threads }, _ =>
        {
            long m = 0;
            for (int k = 0; Environment.TickCount64 < end; k++)
            {
                if (!pool.TryRent(out Item? item))
                {
                    m++;
                    item = new Item();
                }

                if (k % 5 == 0)
                {
                    Thread.Sleep(0);
                }

                pool.Return(item);
            }

            Interlocked.Add(ref misses, m);
        });

        Assert.AreEqual(0, misses);
        Assert.AreEqual(0, dropped);
        Assert.AreEqual(threads, Drain(pool));
    }

    // Each thread rents and returns on random stripes (the internal overloads), checks it is the only holder, and
    // sometimes yields between the two.
    private static (long Misses, long Created, long Violations) Hammer(BoundedObjectPool<Item> pool, int threads)
    {
        long misses = 0, violations = 0;
        long end = Environment.TickCount64 + (long)StressTime.TotalMilliseconds;
        using Barrier start = new(threads);
        Thread[] workers = new Thread[threads];
        for (int t = 0; t < threads; t++)
        {
            int seed = t;
            workers[t] = new Thread(() =>
            {
                Random random = new(seed);
                start.SignalAndWait();
                long m = 0, v = 0;
                while (Environment.TickCount64 < end)
                {
                    for (int k = 0; k < 128; k++)
                    {
                        if (!pool.TryRent(random.Next(pool.StripeCount), out Item? item))
                        {
                            m++;
                            item = new Item();
                        }

                        if (Interlocked.Exchange(ref item.Holders, 1) != 0)
                        {
                            v++;
                        }

                        if (k % 7 == 0)
                        {
                            Thread.Yield();
                        }

                        Volatile.Write(ref item.Holders, 0);
                        pool.Return(item, random.Next(pool.StripeCount));
                    }
                }

                Interlocked.Add(ref misses, m);
                Interlocked.Add(ref violations, v);
            });
            workers[t].Start();
        }

        foreach (Thread worker in workers)
        {
            worker.Join();
        }

        return (misses, misses, violations);
    }

    private static int Drain(BoundedObjectPool<Item> pool)
    {
        int counted = pool.Count;
        HashSet<Item> seen = new(ReferenceEqualityComparer.Instance);
        while (pool.TryRent(0, out Item? item))
        {
            Assert.IsTrue(seen.Add(item), "an object was pooled twice");
        }

        Assert.HasCount(counted, seen, "Count matches the retained objects when quiescent");
        return seen.Count;
    }

    // Writes one head word of one stripe, as a bug might leave it. PoolHeads is a struct, so the element is boxed,
    // changed and stored back.
    private static void SetHead(BoundedObjectPool<Item> pool, int stripe, bool full, long word)
    {
        Array stripes = (Array)typeof(BoundedObjectPool<Item>).GetField("_stripes", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(pool)!;
        object heads = stripes.GetValue(stripe)!;
        heads.GetType().GetField(full ? "Full" : "Free")!.SetValue(heads, word);
        stripes.SetValue(heads, stripe);
    }

    private sealed class Item
    {
        private static long _created;

        public int Holders;

        public Item() => Interlocked.Increment(ref _created);

        // Every Item ever made, counted at construction: independent of how a test counts misses.
        public static long Created => Interlocked.Read(ref _created);
    }
}
