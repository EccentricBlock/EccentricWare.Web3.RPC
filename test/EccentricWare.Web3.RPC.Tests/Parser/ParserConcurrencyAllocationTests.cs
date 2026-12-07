using System.Buffers;
using System.Runtime.CompilerServices;
using EccentricWare.Web3.RPC.Buffers;
using EccentricWare.Web3.RPC.Diagnostics;
using EccentricWare.Web3.RPC.Parsing;
using EccentricWare.Web3.RPC.Tests.Ingest;

namespace EccentricWare.Web3.RPC.Tests.Parser;

/// <summary>
/// §17.2 async allocation rows through the public <see cref="RpcParser.ParseRequestAsync"/> with the real walk: a single
/// call, a batch of 100 and malformed JSON at concurrency 1, <see cref="Environment.ProcessorCount"/> and 1,000, with
/// every event delivered to a no-op sink, plus selected rows with events off (the data rows list the matrix). Measured by
/// <see cref="ConcurrentReadRounds"/>: the asserted count is what the work-loop threads and the test thread allocate inside
/// their brackets, and allocations on any other thread are held to a small allowance by the process-wide cross-check. §20 DR3: the rows raise the state pool's
/// capacity above the concurrency, and every row passes a small array pool (the public <c>smallPool</c> argument) that
/// retains a buffer for every live read. With the default <see cref="System.Buffers.ArrayPool{T}.Shared"/>, which keeps
/// about 32 arrays per size per core, the 1,000 row is not expected to reach 0 B; consumers who need the 1,000 gate must
/// size both pools. A separate run at the default state capacity asserts at most one state allocated per excess
/// envelope. The harness follows <see cref="IngestAllocationTests"/>.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class ParserConcurrencyAllocationTests
{
    private const int ProcessorCountMarker = -1;
    private static readonly TimeSpan RoundTimeout = TimeSpan.FromSeconds(120);

    // ExchangeId 0 asks the hub for the next id, the production path.
    private static readonly RpcParseContext Context = ParserKit.Context with { ExchangeId = 0 };

    public enum Payload
    {
        /// <summary>An <c>eth_call</c> request.</summary>
        Call,

        /// <summary>A batch of 100 <c>eth_getBalance</c> requests.</summary>
        BatchOf100,

        /// <summary>An <c>eth_call</c> request truncated inside a string: <c>InvalidJson</c>.</summary>
        Malformed,
    }

    [TestMethod]
    [TestCategory(Allocations.Category)]
    [DataRow(1, true, Payload.Call, false)]
    [DataRow(1, true, Payload.Call, true)]
    [DataRow(1, true, Payload.BatchOf100, false)]
    [DataRow(1, true, Payload.BatchOf100, true)]
    [DataRow(1, true, Payload.Malformed, true)]
    [DataRow(ProcessorCountMarker, true, Payload.Call, false)]
    [DataRow(ProcessorCountMarker, true, Payload.Call, true)]
    [DataRow(ProcessorCountMarker, false, Payload.Call, true)]
    [DataRow(ProcessorCountMarker, true, Payload.BatchOf100, true)]
    [DataRow(ProcessorCountMarker, true, Payload.Malformed, true)]
    [DataRow(1000, true, Payload.Call, false)]
    [DataRow(1000, true, Payload.Call, true)]
    [DataRow(1000, false, Payload.Call, true)]
    [DataRow(1000, true, Payload.BatchOf100, true)]
    [DataRow(1000, true, Payload.Malformed, true)]
    public void ParseRequestAsync_AllocatesNothingAfterWarmUp(int concurrency, bool yieldEachRead, Payload payload, bool events)
    {
        if (concurrency == ProcessorCountMarker)
        {
            concurrency = Environment.ProcessorCount;
        }

        int capacity = Math.Max(4 * Environment.ProcessorCount, concurrency + 24);
        Assert.IsGreaterThanOrEqualTo(concurrency, capacity, "§20 DR3: live envelopes stay within the state pool");
        int iterations = Iterations(concurrency, payload);

        Run run = Measure(concurrency, yieldEachRead, iterations, capacity, payload, events, parallel: concurrency > 1);

        if (yieldEachRead)
        {
            Assert.IsGreaterThanOrEqualTo(concurrency, run.StatesAfterGate, "every worker held a live state at once");
        }

        Allocations.Check(() => Assert.IsTrue(run.Measured.All(bytes => bytes == 0), $"bytes allocated by {concurrency} x {iterations} parses ({payload}, yield: {yieldEachRead}, events: {events}); rounds: {string.Join(", ", run.Measured)}"));

        // shortcut: in parallel the pools allocate in some rounds under contention (ConcurrentReadRounds.ParallelLoops), so
        // this phase fails only on an allocation in every round, such as a per-parse one; assert every parallel round once
        // the state and array pools are contention-free, or §5.7 states the contention allowance.
        Allocations.Check(() => Assert.IsTrue(run.Parallel.Count == 0 || run.Parallel[^1] == 0, $"in parallel, every round allocated: {string.Join(", ", run.Parallel)}"));
        Assert.AreEqual(0, run.Pool.OutstandingBytes);
        Assert.AreEqual(run.ExpectedParses, Volatile.Read(ref run.Parses.Value), "every parse ran and reached its expected status");
        Assert.AreEqual(events, Interlocked.Read(ref run.Sink.Count) > 0, "the events path ran");
    }

    [TestMethod]
    [TestCategory(Allocations.Category)]
    public void ParseRequestAsync_BeyondTheDefaultStateCapacity_AllocatesAtMostOneStatePerExcessEnvelope()
    {
        // §20 DR3 default-capacity gate (default state capacity; the small array pool is still sized for the run, so only
        // states are counted). One parse per worker, every first read held pending, so exactly `concurrency` envelopes
        // are live at once and `concurrency - capacity` of them need a state the pool cannot supply.
        int capacity = new RpcBufferPool().EnvelopeStateCapacity;
        Assert.AreEqual(4 * Environment.ProcessorCount, capacity, "the default capacity (§5.3)");
        const int Concurrency = 1000;
        Assert.IsGreaterThan(capacity, Concurrency, "the run must exceed the default capacity");

        // What one new state costs on this path, without any fixed per-round cost: the difference between rounds with
        // two excess envelopes and with one. The fixed cost is what the one-excess round allocates beyond that.
        Run one = Measure(capacity + 1, yieldEachRead: true, iterations: 1, capacity: null, Payload.Call, events: false, parallel: false);
        Run two = Measure(capacity + 2, yieldEachRead: true, iterations: 1, capacity: null, Payload.Call, events: false, parallel: false);
        Run many = Measure(Concurrency, yieldEachRead: true, iterations: 1, capacity: null, Payload.Call, events: false, parallel: false);

        // Exact counts make every round of a run allocate the same: the same envelopes overflow the pool each time.
        string rounds = $"one: {string.Join(", ", one.Measured)}; two: {string.Join(", ", two.Measured)}; many: {string.Join(", ", many.Measured)}";
        Allocations.Check(() => Assert.AreEqual(1, one.Measured.Distinct().Count(), rounds));
        Allocations.Check(() => Assert.AreEqual(1, two.Measured.Distinct().Count(), rounds));
        long perState = two.Measured[0] - one.Measured[0];
        long fixedCost = one.Measured[0] - perState;
        Allocations.Check(() => Assert.IsGreaterThan(0, perState, $"each excess envelope needs a new state; {rounds}"));
        Allocations.Check(() => Assert.IsGreaterThanOrEqualTo(0, fixedCost, rounds));
        int excess = Concurrency - capacity;

        // shortcut: the bound absorbs an allocation on every rent miss, as it charges each excess envelope a whole state;
        // tighten it once a pool rent miss no longer allocates.
        Allocations.Check(() => Assert.IsTrue(
            many.Measured.All(bytes => bytes <= fixedCost + (excess * perState)),
            $"{excess} excess envelopes at {perState} B per state plus {fixedCost} B per round; {rounds}"));
        Assert.AreEqual(0, many.Pool.OutstandingBytes);
        Assert.AreEqual(capacity, many.Pool.EnvelopeStates.Count, "the pool keeps its capacity and drops the excess states");
    }

    private static int Iterations(int concurrency, Payload payload) => (concurrency, payload) switch
    {
        (1, Payload.BatchOf100) => 100,
        (1, _) => 1000,
        (1000, Payload.BatchOf100) => 2,
        (1000, _) => 5,
        (_, Payload.BatchOf100) => 20,
        _ => 200,
    };

    private static byte[] Bytes(Payload payload) => payload switch
    {
        Payload.Call => TestPayloads.Utf8("""{"jsonrpc":"2.0","id":1,"method":"eth_call","params":[{"from":"0x0000000000000000000000000000000000000002","to":"0x0000000000000000000000000000000000000001","gas":"0x5208","data":"0x70a082310000000000000000000000000000000000000000000000000000000000000001"},"latest"]}"""),
        Payload.BatchOf100 => TestPayloads.Utf8(ParserKit.Batch(100, i => $$"""{"jsonrpc":"2.0","id":{{i}},"method":"eth_getBalance","params":["0x0000000000000000000000000000000000000001","latest"]}""")),
        _ => TestPayloads.Utf8("""{"jsonrpc":"2.0","id":1,"method":"eth_call","params":[{"to":"0x00000000000000000000"""),
    };

    private static Run Measure(int concurrency, bool yieldEachRead, int iterations, int? capacity, Payload payload, bool events, bool parallel)
    {
        // A small pool that retains a buffer for every live read; ArrayPool<byte>.Shared keeps about 32 per size per core.
        ArrayPool<byte> small = ArrayPool<byte>.Create(1 << 20, Math.Max(64, 4 * concurrency));
        RpcBufferPool pool = new(poisonReturnedBuffers: false, smallPool: small, envelopeStateCapacity: capacity);
        CountingSink sink = new();
        RpcEventHub.Builder? hub = events ? new RpcEventHub.Builder().AddSink(sink).SetRateLimit(0) : null;
        RpcParser parser = ParserKit.Parser(TestProfiles.Strict, pool, hub);
        byte[] body = Bytes(payload);
        ScriptedStream[] streams = new ScriptedStream[concurrency];
        for (int i = 0; i < concurrency; i++)
        {
            streams[i] = new ScriptedStream(body, chunk: 1024, yieldEachRead);
        }

        StrongBox<int> parses = new();
        YieldLatch? latch = yieldEachRead ? new YieldLatch(concurrency) : null;
        Func<int, ValueTask<RpcParseResult>> read = i => parser.ParseRequestAsync(streams[i], null, Context, CancellationToken.None);
        Func<int, RpcParseResult, bool> accept = (_, result) =>
        {
            bool expected = payload switch
            {
                Payload.Call => result.IsPayloadSuccess && result.Envelope.Count == 1 && result.Envelope[0].Status == RpcMessageStatus.Success,
                Payload.BatchOf100 => result.IsPayloadSuccess && result.Envelope.IsBatch && result.Envelope.Count == 100,
                _ => result.Status == RpcParseStatus.InvalidJson,
            };
            if (result.Envelope.IsValid)
            {
                result.Envelope.Dispose();
            }

            Interlocked.Increment(ref parses.Value);
            return expected;
        };

        // Every round asserted, after three warm-up rounds, as in IngestAllocationTests; the workers interleave on one
        // thread. Then, for concurrency above 1, the same workload in parallel.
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

        return new Run(measured, inParallel, pool, statesAfterGate, reads, parses, sink);
    }

    private sealed record Run(
        IReadOnlyList<long> Measured, IReadOnlyList<long> Parallel, RpcBufferPool Pool, int StatesAfterGate, int ExpectedParses, StrongBox<int> Parses, CountingSink Sink);
}
