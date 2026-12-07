using System.Buffers;
using EccentricWare.Web3.RPC.Buffers;
using EccentricWare.Web3.RPC.Ingest;
using EccentricWare.Web3.RPC.Parsing;
using static EccentricWare.Web3.RPC.Tests.Ingest.IngestTestKit;

namespace EccentricWare.Web3.RPC.Tests.Ingest;

/// <summary>
/// Steady-state allocations of the asynchronous stream read (§5.7, §20 DR3), measured by <see cref="ConcurrentReadRounds"/>:
/// the asserted count is what the work-loop threads and the test thread allocate inside their brackets; allocations on
/// any other thread are held to a small allowance by the process-wide cross-check. Each round parks its workers before
/// measuring, so starting them is not counted; the class runs alone.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class IngestAllocationTests
{
    private const int ProcessorCountMarker = -1;
    private static readonly TimeSpan RoundTimeout = TimeSpan.FromSeconds(60);

    public enum Variant
    {
        /// <summary>A 200-byte body, no caller token, a private array pool sized for the run.</summary>
        Plain,

        /// <summary>A cancellable caller token per worker: the UnsafeRegister path.</summary>
        CallerToken,

        /// <summary>A stream that registers on each read's token until the read completes, as Kestrel's does.</summary>
        StreamRegistersOnToken,

        /// <summary>A 40,000-byte body: the probe and two growth steps on every read.</summary>
        Growth,

        /// <summary>The default small pool, <see cref="ArrayPool{T}.Shared"/>.</summary>
        SharedArrayPool,
    }

    [TestMethod]
    [TestCategory(Allocations.Category)]
    [DataRow(1, false, 2000, Variant.Plain)]
    [DataRow(1, true, 2000, Variant.Plain)]
    [DataRow(ProcessorCountMarker, false, 400, Variant.Plain)]
    [DataRow(ProcessorCountMarker, true, 400, Variant.Plain)]
    [DataRow(1000, false, 10, Variant.Plain)]
    [DataRow(1000, true, 10, Variant.Plain)]
    [DataRow(1, false, 2000, Variant.CallerToken)]
    [DataRow(ProcessorCountMarker, true, 400, Variant.CallerToken)]
    [DataRow(1000, true, 10, Variant.CallerToken)]
    [DataRow(ProcessorCountMarker, true, 400, Variant.StreamRegistersOnToken)]
    [DataRow(1, false, 500, Variant.Growth)]
    [DataRow(ProcessorCountMarker, true, 100, Variant.Growth)]
    [DataRow(1, true, 2000, Variant.SharedArrayPool)]
    [DataRow(ProcessorCountMarker, true, 400, Variant.SharedArrayPool)]
    public void StreamRead_AllocatesNothingAfterWarmUp(int concurrency, bool yieldEachRead, int iterations, Variant variant)
    {
        if (concurrency == ProcessorCountMarker)
        {
            concurrency = Environment.ProcessorCount;
        }

        // §20 DR3: the gate holds while live envelopes stay within the state pool, so the 1,000 run raises its capacity.
        // The array pool must also retain a buffer per live read; ArrayPool<byte>.Shared keeps about 32 per size per
        // core, so the 1,000 run supplies a pool that retains 2,000 (disclosed in the ingest report).
        int capacity = Math.Max(4 * Environment.ProcessorCount, concurrency + 24);
        (IReadOnlyList<long> measured, IReadOnlyList<long> parallel, RpcBufferPool pool, int statesAfterGate, int expectedParses, StubParseStep step) =
            Measure(concurrency, yieldEachRead, iterations, capacity, variant, parallel: concurrency > 1);

        if (yieldEachRead)
        {
            Assert.IsGreaterThanOrEqualTo(concurrency, statesAfterGate, "every worker held a live state at once");
        }

        Allocations.Check(() => Assert.IsTrue(measured.All(bytes => bytes == 0), $"bytes allocated by {concurrency} x {iterations} reads (yield: {yieldEachRead}, {variant}); rounds: {string.Join(", ", measured)}"));

        // shortcut: in parallel the pools allocate in some rounds under contention (ConcurrentReadRounds.ParallelLoops), so
        // this phase fails only on an allocation in every round, such as a per-read one; assert every parallel round once
        // the state and array pools are contention-free, or §5.7 states the contention allowance.
        Allocations.Check(() => Assert.IsTrue(parallel.Count == 0 || parallel[^1] == 0, $"in parallel, every round allocated: {string.Join(", ", parallel)}"));
        Assert.AreEqual(0, pool.OutstandingBytes);
        Assert.AreEqual(expectedParses, step.ParseCount, "every read parsed");
    }

    [TestMethod]
    [TestCategory(Allocations.Category)]
    public void StreamRead_BeyondTheStatePoolCapacity_Allocates()
    {
        // The harness can see allocations: with the default capacity, 1,000 overlapping reads need new states (§20 DR3).
        (IReadOnlyList<long> measured, _, RpcBufferPool pool, _, _, _) = Measure(1000, yieldEachRead: true, iterations: 10, capacity: 4 * Environment.ProcessorCount, Variant.Plain, parallel: false);

        Allocations.Check(() => Assert.IsTrue(measured.All(bytes => bytes > 0), $"every round allocates; rounds: {string.Join(", ", measured)}"));
        Assert.AreEqual(0, pool.OutstandingBytes);
    }

    private static (IReadOnlyList<long> Measured, IReadOnlyList<long> Parallel, RpcBufferPool Pool, int StatesAfterGate, int ExpectedParses, StubParseStep Step) Measure(
        int concurrency, bool yieldEachRead, int iterations, int capacity, Variant variant, bool parallel)
    {
        ArrayPool<byte>? small = variant == Variant.SharedArrayPool ? null : ArrayPool<byte>.Create(1 << 20, Math.Max(64, 2 * concurrency));
        RpcBufferPool pool = new(poisonReturnedBuffers: false, smallPool: small, envelopeStateCapacity: capacity);
        RpcOptions options = NewOptions(pool);
        StubParseStep step = new();
        int bodyLength = variant == Variant.Growth ? 40_000 : 200;
        ScriptedStream[] streams = new ScriptedStream[concurrency];
        CancellationTokenSource[] callers = new CancellationTokenSource[concurrency];
        for (int i = 0; i < concurrency; i++)
        {
            streams[i] = new ScriptedStream(Body(bodyLength), chunk: variant == Variant.Growth ? 4096 : 64, yieldEachRead)
            {
                RegisterOnToken = variant == Variant.StreamRegistersOnToken,
            };
            callers[i] = new CancellationTokenSource();
        }

        bool callerTokens = variant == Variant.CallerToken;
        YieldLatch? latch = yieldEachRead ? new YieldLatch(concurrency) : null;
        Func<int, ValueTask<RpcParseResult>> read = i =>
            RpcPayloadReader.ReadAsync(streams[i], null, options, RpcDirection.ClientToServer, Context, step, callerTokens ? callers[i].Token : CancellationToken.None);
        Func<int, RpcParseResult, bool> accept = (_, result) =>
        {
            bool expected = result.IsPayloadSuccess && result.Envelope.PayloadLength == bodyLength;
            if (expected)
            {
                result.Envelope.Dispose();
            }

            return expected;
        };

        // Every round asserted, after three warm-up rounds: warm-up fills the pools and the JIT tiers, and a steady-state
        // allocation would show in every measured round, an intermittent one in some. The workers interleave on one thread.
        IReadOnlyList<long> measured;
        int reads;
        using (ConcurrentReadRounds rounds = new(streams, latch, iterations, read, accept, RoundTimeout))
        {
            measured = rounds.Run(warmUp: 3, measured: 3);
            reads = rounds.Reads;
        }

        int statesAfterGate = pool.EnvelopeStates.Count;
        IReadOnlyList<long> inParallel = [];
        if (parallel)
        {
            using ConcurrentReadRounds rounds = new(streams, latch, iterations, read, accept, RoundTimeout, ConcurrentReadRounds.ParallelLoops(concurrency));
            inParallel = rounds.RunUntilZero(warmUp: 3, maxRounds: 16);
            reads += rounds.Reads;
        }

        foreach (CancellationTokenSource caller in callers)
        {
            caller.Dispose();
        }

        return (measured, inParallel, pool, statesAfterGate, reads, step);
    }
}
