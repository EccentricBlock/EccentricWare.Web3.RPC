using EccentricWare.Web3.RPC.Buffers;

namespace EccentricWare.Web3.RPC.Tests.Buffers;

/// <summary>Stress tests for the thread-safety guarantees (§4.5, §5.3, §5.5). They run alone to get the full core count.</summary>
[TestClass]
[DoNotParallelize]
public sealed class BufferConcurrencyTests
{
    private const int MiB = 1 << 20;
    private static readonly TimeSpan JoinTimeout = TimeSpan.FromSeconds(30);
    private static readonly int ThreadCount = Math.Max(4, Environment.ProcessorCount);

    [TestMethod]
    [DataRow(32L * MiB)]
    [DataRow(long.MaxValue)]
    public void RpcBufferPool_Stress_NeverSharesAnArrayOrExceedsBudgetAndEndsAtZero(long budget)
    {
        RpcBufferPool pool = new(poisonReturnedBuffers: true, maxOutstandingBytes: budget);
        int[] lengths = [1, 100, 5000, 70_000, MiB, MiB + 1, 3 * MiB];
        long violations = 0;
        long refusals = 0;

        RunOnThreads(thread =>
        {
            Random random = new(thread);
            byte mark = (byte)(thread + 1);
            for (int i = 0; i < 4000; i++)
            {
                int index = random.Next(100) < 97 ? random.Next(4) : 4 + random.Next(3);
                int length = lengths[index];
                if (!pool.TryRent(length, out byte[]? array))
                {
                    Interlocked.Increment(ref refusals);
                    continue;
                }

                if (array.Length < length || pool.OutstandingBytes > budget)
                {
                    Interlocked.Increment(ref violations);
                }

                // Another thread holding the same array would overwrite or poison the mark.
                int used = Math.Min(length, 4096);
                array.AsSpan(0, used).Fill(mark);
                Thread.SpinWait(random.Next(50));
                if (array.AsSpan(0, used).IndexOfAnyExcept(mark) >= 0)
                {
                    Interlocked.Increment(ref violations);
                }

                pool.Return(array, used);
            }
        });

        Assert.AreEqual(0, Interlocked.Read(ref violations));
        Assert.AreEqual(0, pool.OutstandingBytes);
        if (budget == long.MaxValue)
        {
            Assert.AreEqual(0, Interlocked.Read(ref refusals));
        }
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    [DataRow(16)]
    public void BoundedObjectPool_Stress_NeverHandsOutAnObjectTwiceAndStaysBounded(int capacity)
    {
        long dropped = 0;
        long created = 0;
        long violations = 0;
        BoundedObjectPool<Item> pool = new(capacity, _ => Interlocked.Increment(ref dropped));

        RunOnThreads(thread =>
        {
            Random random = new(thread);
            Stack<Item> held = new();
            for (int i = 0; i < 50_000; i++)
            {
                if (held.Count < 8 && random.Next(2) == 0)
                {
                    if (!pool.TryRent(out Item? item))
                    {
                        item = new Item();
                        Interlocked.Increment(ref created);
                    }

                    if (Interlocked.Exchange(ref item.InUse, 1) != 0)
                    {
                        Interlocked.Increment(ref violations);
                    }

                    held.Push(item);
                }
                else if (held.Count > 0)
                {
                    Item item = held.Pop();
                    Volatile.Write(ref item.InUse, 0);
                    pool.Return(item);
                }
            }

            while (held.Count > 0)
            {
                Item item = held.Pop();
                Volatile.Write(ref item.InUse, 0);
                pool.Return(item);
            }
        });

        Assert.AreEqual(0, Interlocked.Read(ref violations));
        Assert.IsLessThanOrEqualTo(capacity, pool.Count);
        Assert.AreEqual(Interlocked.Read(ref created), pool.Count + Interlocked.Read(ref dropped), "Every object is either retained or dropped.");
    }

    [TestMethod]
    public void PooledBufferWriter_ConcurrentDispose_ReturnsBufferOnce()
    {
        RecordingArrayPool<byte> small = new();
        RpcBufferPool pool = new(poisonReturnedBuffers: false, smallPool: small);
        const int Iterations = 1000;
        int threads = Math.Min(ThreadCount, 8);
        PooledBufferWriter[] writers = new PooledBufferWriter[Iterations];
        for (int i = 0; i < Iterations; i++)
        {
            writers[i] = new PooledBufferWriter(pool);
            writers[i].GetSpan(10);
        }

        using Barrier barrier = new(threads);
        Thread[] workers = new Thread[threads];
        for (int t = 0; t < threads; t++)
        {
            workers[t] = new Thread(() =>
            {
                for (int i = 0; i < Iterations; i++)
                {
                    barrier.SignalAndWait();
                    writers[i].Dispose();
                }
            });
            workers[t].IsBackground = true;
            workers[t].Start();
        }

        foreach (Thread worker in workers)
        {
            Assert.IsTrue(worker.Join(JoinTimeout), "A worker thread hung.");
        }

        Assert.AreEqual(0, pool.OutstandingBytes);
        Assert.HasCount(Iterations, small.Returns);
        Assert.AreEqual(Iterations, small.Returns.Select(r => r.Array).Distinct().Count());
    }

    private static void RunOnThreads(Action<int> body)
    {
        Exception? failure = null;
        Thread[] threads = new Thread[ThreadCount];
        for (int t = 0; t < threads.Length; t++)
        {
            int id = t;
            threads[t] = new Thread(() =>
            {
                try
                {
                    body(id);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    Interlocked.CompareExchange(ref failure, ex, null);
                }
            });
            threads[t].IsBackground = true;
            threads[t].Start();
        }

        foreach (Thread thread in threads)
        {
            Assert.IsTrue(thread.Join(JoinTimeout), "A worker thread hung.");
        }

        if (failure is not null)
        {
            throw new AssertFailedException("A worker thread threw.", failure);
        }
    }

    private sealed class Item
    {
        public int InUse;
    }
}
