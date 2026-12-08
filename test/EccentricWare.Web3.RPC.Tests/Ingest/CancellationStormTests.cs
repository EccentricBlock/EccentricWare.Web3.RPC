using System.Buffers;
using EccentricWare.Web3.RPC.Buffers;
using EccentricWare.Web3.RPC.Ingest;
using EccentricWare.Web3.RPC.Parsing;
using static EccentricWare.Web3.RPC.Tests.Ingest.IngestTestKit;

namespace EccentricWare.Web3.RPC.Tests.Ingest;

/// <summary>
/// Many concurrent stream reads, about half cancelled by their callers at arbitrary points (§5.6, §20 DR1, DR19): every
/// read ends in its result or the caller's cancellation, no state is released or pooled twice, every buffer and charge
/// comes back, and once the storm stops the same pool reads allocation-free again. A cancelled read replaces its token
/// source on the state's next read (F35), so the storm itself is not an allocation-free row. The class runs alone.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class CancellationStormTests
{
    [TestMethod]
    [TestCategory(Allocations.Category)]
    public async Task CancellationStorm_KeepsThePoolsConsistent_AndTheSteadyStateAllocationFree()
    {
        int workers = 4 * Environment.ProcessorCount;
        RpcBufferPool pool = new(poisonReturnedBuffers: true, smallPool: ArrayPool<byte>.Create(1 << 20, 4 * workers), envelopeStateCapacity: workers + 8);
        RpcOptions options = NewOptions(pool);
        StubParseStep step = new();
        long completed = 0, cancelled = 0;
        const int Rounds = 30;

        for (int round = 0; round < Rounds; round++)
        {
            CancellationTokenSource[] callers = new CancellationTokenSource[workers];
            Task[] reads = new Task[workers];
            for (int i = 0; i < workers; i++)
            {
                callers[i] = new CancellationTokenSource();
                ScriptedStream stream = new(Body(3_000), chunk: 97, yieldEachRead: true) { RegisterOnToken = (i & 1) == 0 };
                CancellationToken token = callers[i].Token;
                reads[i] = Task.Run(async () =>
                {
                    try
                    {
                        RpcParseResult result = await Read(stream, null, options, step, token);
                        Assert.IsTrue(result.IsPayloadSuccess, $"{result.Status}");
                        Assert.AreEqual(3_000, result.Envelope.PayloadLength);
                        result.Envelope.Dispose();
                        Interlocked.Increment(ref completed);
                    }
                    catch (OperationCanceledException)
                    {
                        Interlocked.Increment(ref cancelled);
                    }
                });
            }

            // Cancel every other caller at staggered points: before, during and after its read.
            for (int i = round % 2; i < workers; i += 2)
            {
                if (i % 3 == 0)
                {
                    await Task.Yield();
                }

                await callers[i].CancelAsync();
            }

            Assert.IsTrue(Task.WaitAll(reads, HangTimeout), "a read hung");
            foreach (CancellationTokenSource caller in callers)
            {
                caller.Dispose();
            }
        }

        Assert.AreEqual(Rounds * workers, completed + cancelled, "every read ended");
        Assert.IsGreaterThan(0, cancelled);
        Assert.IsGreaterThan(0, completed);
        Assert.AreEqual(0, pool.OutstandingBytes, "every buffer and charge came back");
        Assert.AreEqual(0, Interlocked.Read(ref pool.DuplicateStateReleases));
        Assert.AreEqual(0, pool.EnvelopeStates.CorruptSlots);
        Assert.IsLessThanOrEqualTo(workers + 8, pool.EnvelopeStates.Count);

        // The storm is over: the same pool, warmed again, reads allocation-free (cancelled sources are replaced in warm-up).
        ScriptedStream[] streams = new ScriptedStream[workers];
        for (int i = 0; i < workers; i++)
        {
            streams[i] = new ScriptedStream(Body(200), chunk: 64, yieldEachRead: true);
        }

        YieldLatch latch = new(workers);
        Func<int, ValueTask<RpcParseResult>> read = i => RpcPayloadReader.ReadAsync(streams[i], null, options, RpcDirection.ClientToServer, Context, step, CancellationToken.None);
        Func<int, RpcParseResult, bool> accept = (_, result) =>
        {
            bool ok = result.IsPayloadSuccess;
            result.Envelope.Dispose();
            return ok;
        };
        TestPools.Prefill(pool, 2 * workers, 16 * 1024);
        IReadOnlyList<long> measured;
        using (ConcurrentReadRounds rounds = new(streams, latch, 20, read, accept, TimeSpan.FromSeconds(60), ConcurrentReadRounds.ParallelLoops(workers)))
        {
            measured = rounds.Run(warmUp: 3, measured: 4);
        }

        Allocations.Check(() => Assert.IsTrue(measured.All(bytes => bytes == 0), $"after the storm: {string.Join(", ", measured)}"));
        Assert.AreEqual(0, pool.OutstandingBytes);
    }
}
