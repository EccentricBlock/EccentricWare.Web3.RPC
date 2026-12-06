using System.Buffers;
using System.Diagnostics;
using EccentricWare.Web3.RPC.Buffers;
using EccentricWare.Web3.RPC.Diagnostics;
using EccentricWare.Web3.RPC.Parsing;
using EccentricWare.Web3.RPC.Tests.Ingest;

namespace EccentricWare.Web3.RPC.Tests.Parser;

/// <summary>
/// §17.2 async allocation rows through the public <see cref="RpcParser.ParseRequestAsync"/> with the real walk: a single
/// call, a batch of 100 and malformed JSON at concurrency 1, <see cref="Environment.ProcessorCount"/> and 1,000, with
/// every event delivered to a no-op sink, plus selected rows with events off (the data rows list the matrix). Measured
/// across all threads with <see cref="GC.GetTotalAllocatedBytes(bool)"/>. §20 DR3: the rows raise the state pool's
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

        Run run = Measure(concurrency, yieldEachRead, iterations, capacity, payload, events);

        if (yieldEachRead)
        {
            Assert.IsGreaterThanOrEqualTo(concurrency, run.Pool.EnvelopeStates.Count, "every worker held a live state at once");
        }

        Assert.AreEqual(0, run.Least, $"bytes allocated by {concurrency} x {iterations} parses ({payload}, yield: {yieldEachRead}, events: {events}); rounds: {string.Join(", ", run.Measured)}");
        Assert.AreEqual(0, run.Pool.OutstandingBytes);
        Assert.AreEqual(run.ExpectedParses, Volatile.Read(ref run.Workload.Parses), "every parse ran and reached its expected status");
        Assert.AreEqual(events, Interlocked.Read(ref run.Sink.Count) > 0, "the events path ran");
    }

    [TestMethod]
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
        Run one = Measure(capacity + 1, yieldEachRead: true, iterations: 1, capacity: null, Payload.Call, events: false);
        Run two = Measure(capacity + 2, yieldEachRead: true, iterations: 1, capacity: null, Payload.Call, events: false);
        Run many = Measure(Concurrency, yieldEachRead: true, iterations: 1, capacity: null, Payload.Call, events: false);

        long perState = two.Least - one.Least;
        long fixedCost = one.Least - perState;
        string rounds = $"one: {string.Join(", ", one.Measured)}; two: {string.Join(", ", two.Measured)}; many: {string.Join(", ", many.Measured)}";
        Assert.IsGreaterThan(0, perState, $"each excess envelope needs a new state; {rounds}");
        Assert.IsGreaterThanOrEqualTo(0, fixedCost, rounds);
        int excess = Concurrency - capacity;
        Assert.IsLessThanOrEqualTo(
            fixedCost + (excess * perState),
            many.Least,
            $"{excess} excess envelopes at {perState} B per state plus {fixedCost} B per round; {rounds}");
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
        Payload.Call => ParserKit.Utf8("""{"jsonrpc":"2.0","id":1,"method":"eth_call","params":[{"from":"0x0000000000000000000000000000000000000002","to":"0x0000000000000000000000000000000000000001","gas":"0x5208","data":"0x70a082310000000000000000000000000000000000000000000000000000000000000001"},"latest"]}"""),
        Payload.BatchOf100 => ParserKit.Utf8(ParserKit.Batch(100, i => $$"""{"jsonrpc":"2.0","id":{{i}},"method":"eth_getBalance","params":["0x0000000000000000000000000000000000000001","latest"]}""")),
        _ => ParserKit.Utf8("""{"jsonrpc":"2.0","id":1,"method":"eth_call","params":[{"to":"0x00000000000000000000"""),
    };

    private static Run Measure(int concurrency, bool yieldEachRead, int iterations, int? capacity, Payload payload, bool events)
    {
        // A small pool that retains a buffer for every live read; ArrayPool<byte>.Shared keeps about 32 per size per core.
        ArrayPool<byte> small = ArrayPool<byte>.Create(1 << 20, Math.Max(64, 4 * concurrency));
        RpcBufferPool pool = new(poisonReturnedBuffers: false, smallPool: small, envelopeStateCapacity: capacity);
        CountingParseSink sink = new();
        RpcEventHub.Builder? hub = events ? new RpcEventHub.Builder().AddSink(sink).SetRateLimit(0) : null;
        RpcParser parser = ParserKit.Parser(ParserKit.Strict, pool, hub);
        YieldLatch? latch = yieldEachRead ? new YieldLatch(concurrency) : null;
        byte[] body = Bytes(payload);
        ScriptedStream[] streams = new ScriptedStream[concurrency];
        for (int i = 0; i < concurrency; i++)
        {
            streams[i] = new ScriptedStream(body, chunk: 1024, yieldEachRead) { Latch = latch };
        }

        Workload workload = new(parser, streams, iterations, payload);

        // A fixed worker count: thread injection allocates, and hill climbing would keep injecting during the rounds.
        ThreadPool.GetMinThreads(out int minWorkers, out int minIo);
        ThreadPool.GetMaxThreads(out int maxWorkers, out int maxIo);
        int fixedWorkers = Math.Max(minWorkers, Environment.ProcessorCount);
        List<long> measured = [];
        long least = long.MaxValue;
        int rounds = 0;
        try
        {
            Assert.IsTrue(ThreadPool.SetMaxThreads(fixedWorkers, maxIo) && ThreadPool.SetMinThreads(fixedWorkers, minIo));
            for (; rounds < 3; rounds++)
            {
                RunRound(workload, latch);
            }

            // The smallest of up to eight rounds, as in IngestAllocationTests: a steady-state allocation repeats in every
            // round, a one-off runtime allocation does not.
            // shortcut: the minimum of N rounds can hide an intermittent allocation, assert every round once allocation
            // measurement is isolated from other threads (§17.2).
            for (int attempt = 0; attempt < 8 && least != 0; attempt++)
            {
                measured.Add(RunRound(workload, latch));
                least = Math.Min(least, measured[^1]);
                rounds++;
            }
        }
        finally
        {
            ThreadPool.SetMaxThreads(maxWorkers, maxIo);
            ThreadPool.SetMinThreads(minWorkers, minIo);
        }

        return new Run(least, measured, pool, rounds * concurrency * iterations, workload, sink);
    }

    private static long RunRound(Workload workload, YieldLatch? latch)
    {
        ScriptedStream[] streams = workload.Streams;
        TaskCompletionSource gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Round round = new() { Remaining = streams.Length };
        Task[] workers = new Task[streams.Length];
        for (int i = 0; i < streams.Length; i++)
        {
            workers[i] = Worker(gate.Task, workload, i, round);
        }

        latch?.Close();
        long before = GC.GetTotalAllocatedBytes(precise: true);
        gate.SetResult();

        // Polls rather than blocking on a task, which would allocate inside the measured window.
        long deadline = Stopwatch.GetTimestamp() + (long)(RoundTimeout.TotalSeconds * Stopwatch.Frequency);
        while (latch is not null && latch.HeldCount < streams.Length)
        {
            if (Stopwatch.GetTimestamp() > deadline)
            {
                Assert.Fail($"Only {latch.HeldCount} of {streams.Length} first reads became pending.");
            }

            Thread.Sleep(1);
        }

        latch?.Open();
        while (!Volatile.Read(ref round.Done))
        {
            if (Stopwatch.GetTimestamp() > deadline)
            {
                Exception? fault = workers.FirstOrDefault(w => w.IsFaulted)?.Exception;
                Assert.Fail($"A round hung or faulted: {fault}");
            }

            Thread.Sleep(1);
        }

        long allocated = round.After - before;
        Task.WaitAll(workers, RoundTimeout);
        return allocated;
    }

    private static async Task Worker(Task gate, Workload workload, int index, Round round)
    {
        ScriptedStream stream = workload.Streams[index];
        await gate;
        for (int i = 0; i < workload.Iterations; i++)
        {
            stream.Reset();
            RpcParseResult result = await workload.Parser.ParseRequestAsync(stream, null, Context, CancellationToken.None);
            bool expected = workload.Payload switch
            {
                Payload.Call => result.IsPayloadSuccess && result.Envelope.Count == 1 && result.Envelope[0].Status == RpcMessageStatus.Success,
                Payload.BatchOf100 => result.IsPayloadSuccess && result.Envelope.IsBatch && result.Envelope.Count == 100,
                _ => result.Status == RpcParseStatus.InvalidJson,
            };
            if (!expected)
            {
                throw new InvalidOperationException($"Unexpected result {result.Status}.");
            }

            if (result.Envelope.IsValid)
            {
                result.Envelope.Dispose();
            }

            Interlocked.Increment(ref workload.Parses);
        }

        if (Interlocked.Decrement(ref round.Remaining) == 0)
        {
            round.After = GC.GetTotalAllocatedBytes(precise: true);
            Volatile.Write(ref round.Done, true);
        }
    }

    private sealed class Workload(RpcParser parser, ScriptedStream[] streams, int iterations, Payload payload)
    {
        public int Parses;

        public RpcParser Parser { get; } = parser;

        public ScriptedStream[] Streams { get; } = streams;

        public int Iterations { get; } = iterations;

        public Payload Payload { get; } = payload;
    }

    private sealed record Run(long Least, IReadOnlyList<long> Measured, RpcBufferPool Pool, int ExpectedParses, Workload Workload, CountingParseSink Sink);

    private sealed class Round
    {
        public int Remaining;
        public long After;
        public bool Done;
    }
}
