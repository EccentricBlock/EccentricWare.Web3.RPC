using System.Buffers;
using System.Runtime.ExceptionServices;
using EccentricWare.Web3.RPC.Buffers;
using EccentricWare.Web3.RPC.Diagnostics;
using EccentricWare.Web3.RPC.Parsing;
using EccentricWare.Web3.RPC.Tests.Envelope;
using EccentricWare.Web3.RPC.Tests.Ingest;

namespace EccentricWare.Web3.RPC.Tests.Parser;

/// <summary>
/// §5.7 and G5 through the public parser: after warm-up, a single call and a batch of 100 allocate nothing on every
/// entry point, with events off and with every event delivered to a sink; and no input raises a first-chance exception.
/// The class runs alone so the counters see only this work.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class ParserAllocationTests
{
    private static readonly RpcParseContext Allocating = ParserKit.Context with { ExchangeId = 0 };

    [ThreadStatic]
    private static int _exceptionsOnThisThread;

    private static readonly (string Name, byte[] Payload)[] Vectors =
    [
        ("single", ParserKit.Utf8("""{"jsonrpc":"2.0","id":1,"method":"eth_call","params":[{"to":"0x0000000000000000000000000000000000000001","data":"0x70a08231"},"latest"]}""")),
        ("batch of 100", ParserKit.Utf8(ParserKit.Batch(100, i => $$"""{"jsonrpc":"2.0","id":{{i}},"method":"eth_getBalance","params":["0x0000000000000000000000000000000000000001","latest"]}"""))),
        ("batch of 100, duplicate and string ids", ParserKit.Utf8(ParserKit.Batch(100, i => $$"""{"jsonrpc":"2.0","id":"r{{i % 50}}","method":"eth_chainId"}"""))),
        ("batch with invalid, response and non-object items", ParserKit.Utf8("""[{"jsonrpc":"2.0","id":1,"method":5},{"jsonrpc":"2.0","id":2,"result":1},null,{"jsonrpc":"2.0","params":[1],"method":"a"}]""")),
        ("batch over the limit", ParserKit.Utf8(ParserKit.Batch(101))),
        ("malformed batch", ParserKit.Utf8("[{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"a\"},{\"jsonrpc\":")),
        ("trailing content", ParserKit.Utf8("""[{"jsonrpc":"2.0","id":1,"method":"a"}] x""")),
        ("empty", []),

        // §5.7 malformed row (R1: 0 B) and the §17.6 MalformedInput classes, through every entry point.
        ("truncated mid-string", ParserKit.Utf8("""{"jsonrpc":"2.0","id":1,"method":"eth_call","params":[{"to":"0x00000000000000""")),
        ("truncated after a colon", ParserKit.Utf8("""{"jsonrpc":"2.0","id":1,"method":""")),
        ("truncated before the final brace", ParserKit.Utf8("""{"jsonrpc":"2.0","id":1,"method":"eth_blockNumber","params":[]""")),
        ("trailing object", ParserKit.Utf8("""{"jsonrpc":"2.0","id":1,"method":"a"}{"jsonrpc":"2.0","id":2,"method":"a"}""")),
        ("bad utf-8 FF", [.. ParserKit.Utf8("""{"jsonrpc":"2.0","id":1,"method":"a"""), 0xFF, .. ParserKit.Utf8("\"}")]),
        ("overlong utf-8 C0 AF", [.. ParserKit.Utf8("""{"jsonrpc":"2.0","id":1,"method":"a"""), 0xC0, 0xAF, .. ParserKit.Utf8("\"}")]),
        ("depth 33", ParserKit.Utf8("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"a\",\"params\":" + Walk.WalkKit.Nest(32) + "}")),
        ("depth 1000", ParserKit.Utf8("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"a\",\"params\":" + Walk.WalkKit.Nest(999) + "}")),
        ("syntax error in item 100", ParserKit.Utf8(ParserKit.Batch(99)[..^1] + ",{\"jsonrpc\":\"2.0\",\"id\":100,\"method\":}]")),
    ];

    // The status each malformed vector must reach, so the allocation rows above measure the rejection path.
    private static readonly (string Name, RpcParseStatus Status)[] MalformedStatuses =
    [
        ("malformed batch", RpcParseStatus.InvalidJson),
        ("trailing content", RpcParseStatus.TrailingContent),
        ("truncated mid-string", RpcParseStatus.InvalidJson),
        ("truncated after a colon", RpcParseStatus.InvalidJson),
        ("truncated before the final brace", RpcParseStatus.InvalidJson),
        ("trailing object", RpcParseStatus.TrailingContent),
        ("bad utf-8 FF", RpcParseStatus.InvalidUtf8),
        ("overlong utf-8 C0 AF", RpcParseStatus.InvalidUtf8),
        ("depth 33", RpcParseStatus.DepthExceeded),
        ("depth 1000", RpcParseStatus.DepthExceeded),
        ("syntax error in item 100", RpcParseStatus.InvalidJson),
    ];

    public static IEnumerable<object[]> Modes => [[false], [true]];

    // §18 4 MiB raw transaction through the stream entry point: progressive growth up to the limit, every growth buffer
    // from the large pool. Measured across all threads, so a deadline timer or pool work elsewhere would count.
    [TestMethod]
    [DataRow(nameof(Entry.Span))]
    [DataRow(nameof(Entry.Borrowed))]
    [DataRow(nameof(Entry.Stream))]
    [DataRow("StreamWithDeclaredLength")]
    public void FourMiBRawTransaction_AllocatesNothingAfterWarmUp(string entryName)
    {
        bool declared = entryName == "StreamWithDeclaredLength";
        entryName = declared ? nameof(Entry.Stream) : entryName;
        Entry entry = Enum.Parse<Entry>(entryName);
        const string Prefix = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"eth_sendRawTransaction\",\"params\":[\"0x";
        const string Suffix = "\"]}";
        int digits = ((4 << 20) - Prefix.Length - Suffix.Length) & ~1;
        byte[] payload = ParserKit.Utf8(Prefix + new string('a', digits) + Suffix);
        Assert.HasCount(4 << 20, payload, "exactly the default request limit");
        RpcBufferPool pool = EnvelopeTestKit.NewPool(capacity: 4, poison: false);
        RpcParser parser = Parser(pool, sink: null);
        ScriptedStream stream = new(payload, chunk: 64 * 1024);
        ReadOnlySequence<byte> sequence = new(payload);
        using (Parsed check = ParserKit.Parse(parser, payload, entry))
        {
            Assert.AreEqual(RpcParseStatus.Success, check.Status);
            Assert.AreEqual(RpcMessageStatus.Success, check[0].Status);
        }

        for (int i = 0; i < 5; i++)
        {
            ParseFourMiB(parser, entry, payload, sequence, stream, declared);
        }

        // shortcut: the minimum of N rounds can hide an intermittent allocation, assert every round once allocation
        // measurement is isolated from other threads (§17.2).
        long least = long.MaxValue;
        for (int round = 0; round < 5 && least != 0; round++)
        {
            long before = GC.GetTotalAllocatedBytes(precise: true);
            for (int i = 0; i < 10; i++)
            {
                ParseFourMiB(parser, entry, payload, sequence, stream, declared);
            }

            least = Math.Min(least, GC.GetTotalAllocatedBytes(precise: true) - before);
        }

        Assert.AreEqual(0, least);
        Assert.AreEqual(0, pool.OutstandingBytes);
    }

    [TestMethod]
    public void MalformedVectors_ReachTheirStatus_OnEveryEntryPoint()
    {
        RpcParser parser = ParserKit.Parser();
        foreach ((string name, RpcParseStatus status) in MalformedStatuses)
        {
            byte[] payload = Vectors.Single(v => v.Name == name).Payload;
            foreach (Entry entry in ParserKit.AllEntries)
            {
                using Parsed parsed = ParserKit.Parse(parser, payload, entry);
                Assert.AreEqual(status, parsed.Status, $"{name} via {entry}");
            }
        }
    }

    [TestMethod]
    [DynamicData(nameof(Modes))]
    public void SyncEntryPoints_AllocateNothingAfterWarmUp(bool events)
    {
        var sink = new CountingParseSink();
        RpcBufferPool pool = EnvelopeTestKit.NewPool(capacity: 4);
        RpcParser parser = Parser(pool, events ? sink : null);
        ReadOnlySequence<byte>[] segmented = [.. Vectors.Select(v => ParserKit.Segmented(v.Payload, 64))];
        Entry[] entries = [Entry.Span, Entry.Sequence, Entry.MultiSegmentSequence, Entry.Borrowed, Entry.Stream];
        ScriptedStream[] streams = [.. Vectors.Select(v => new ScriptedStream(v.Payload, chunk: 4096))];
        for (int pass = 0; pass < 3; pass++)
        {
            for (int v = 0; v < Vectors.Length; v++)
            {
                foreach (Entry entry in entries)
                {
                    ParseOnce(parser, entry, Vectors[v].Payload, segmented[v], streams[v]);
                }
            }
        }

        var failures = new List<string>();
        for (int v = 0; v < Vectors.Length; v++)
        {
            foreach (Entry entry in entries)
            {
                // shortcut: the minimum of N rounds can hide an intermittent allocation, assert every round once allocation
                // measurement is isolated from other threads (§17.2).
                long least = long.MaxValue;
                for (int round = 0; round < 3 && least != 0; round++)
                {
                    long before = GC.GetAllocatedBytesForCurrentThread();
                    for (int i = 0; i < 4; i++)
                    {
                        ParseOnce(parser, entry, Vectors[v].Payload, segmented[v], streams[v]);
                    }

                    least = Math.Min(least, GC.GetAllocatedBytesForCurrentThread() - before);
                }

                if (least != 0)
                {
                    failures.Add($"{Vectors[v].Name} via {entry}: {least} B");
                }
            }
        }

        Assert.IsEmpty(failures, string.Join("; ", failures));
        Assert.AreEqual(0, pool.OutstandingBytes);
        Assert.AreEqual(events, Interlocked.Read(ref sink.Count) > 0, "the events path ran");
    }

    [TestMethod]
    [DynamicData(nameof(Modes))]
    public void YieldingStream_AllocatesNothingAfterWarmUp(bool events)
    {
        var sink = new CountingParseSink();
        RpcBufferPool pool = EnvelopeTestKit.NewPool(capacity: 4);
        RpcParser parser = Parser(pool, events ? sink : null);
        // A fixed worker count, as in IngestAllocationTests: thread injection allocates (the thread, its queues and
        // its thread-static storage), and would land inside the measured window.
        ThreadPool.GetMinThreads(out int minWorkers, out int minIo);
        ThreadPool.GetMaxThreads(out int maxWorkers, out int maxIo);
        int fixedWorkers = Math.Max(minWorkers, Environment.ProcessorCount);
        try
        {
            Assert.IsTrue(ThreadPool.SetMaxThreads(fixedWorkers, maxIo) && ThreadPool.SetMinThreads(fixedWorkers, minIo));
            foreach ((string name, byte[] payload) in Vectors[..2])
            {
                var stream = new ScriptedStream(payload, chunk: 1024, yieldEachRead: true);
                for (int warm = 0; warm < 3; warm++)
                {
                    _ = Await(MeasureYielding(parser, stream, 20));
                }

                var rounds = new List<long>();
                for (int round = 0; round < 8 && !rounds.Contains(0); round++)
                {
                    rounds.Add(Await(MeasureYielding(parser, stream, name == "single" ? 200 : 40)));
                }

                Assert.Contains(0L, rounds, $"{name}: bytes per round {string.Join(", ", rounds)}");
            }
        }
        finally
        {
            ThreadPool.SetMaxThreads(maxWorkers, maxIo);
            ThreadPool.SetMinThreads(minWorkers, minIo);
        }

        Assert.AreEqual(0, pool.OutstandingBytes);
    }

    [TestMethod]
    public void NoInput_RaisesAFirstChanceException()
    {
        var sink = new CountingParseSink();
        RpcParser strict = Parser(EnvelopeTestKit.NewPool(), sink);
        RpcParser compatible = new(ParserKit.Options(ParserKit.Compatible, EnvelopeTestKit.NewPool(), ParseEventSink.Hub(new ParseEventSink())), ParserKit.Registry);
        _exceptionsOnThisThread = 0;
        AppDomain.CurrentDomain.FirstChanceException += Count;
        try
        {
            foreach ((string _, byte[] payload) in Vectors)
            {
                foreach (RpcParser parser in new[] { strict, compatible })
                {
                    ParseOnce(parser, Entry.Span, payload, new ReadOnlySequence<byte>(payload), new ScriptedStream(payload));
                    ParseOnce(parser, Entry.Borrowed, payload, default, null!);
                    ParseOnce(parser, Entry.Stream, payload, default, new ScriptedStream(payload, chunk: 3));
                }
            }

            foreach (byte[] mutation in BatchFuzzTests.Mutations(seed: 11, count: 5_000))
            {
                ParseOnce(compatible, Entry.Span, mutation, default, null!);
                ParseOnce(strict, Entry.Borrowed, mutation, default, null!);
            }
        }
        finally
        {
            AppDomain.CurrentDomain.FirstChanceException -= Count;
        }

        Assert.AreEqual(0, _exceptionsOnThisThread);
    }

    private static RpcParser Parser(RpcBufferPool pool, CountingParseSink? sink)
    {
        RpcEventHub.Builder? hub = sink is null ? null : new RpcEventHub.Builder().AddSink(sink).SetRateLimit(0);
        return new RpcParser(ParserKit.Options(ParserKit.Strict, pool, hub), ParserKit.Registry);
    }

    private static void ParseFourMiB(RpcParser parser, Entry entry, byte[] payload, in ReadOnlySequence<byte> sequence, ScriptedStream stream, bool declared)
    {
        if (!declared)
        {
            ParseOnce(parser, entry, payload, sequence, stream);
            return;
        }

        stream.Reset();
        ValueTask<RpcParseResult> read = parser.ParseRequestAsync(stream, payload.Length, Allocating, CancellationToken.None);
        if (!read.IsCompletedSuccessfully)
        {
            throw new InvalidOperationException("A declared-length read of a stream that never yields must complete synchronously.");
        }

        RpcParseResult result = read.Result;
        if (!result.IsPayloadSuccess)
        {
            throw new InvalidOperationException($"Unexpected result {result.Status}.");
        }

        result.Envelope.Dispose();
    }

    // Parse and dispose, with nothing allocated on the test side.
    private static void ParseOnce(RpcParser parser, Entry entry, byte[] payload, in ReadOnlySequence<byte> sequence, ScriptedStream stream)
    {
        RpcEnvelope envelope;
        switch (entry)
        {
            case Entry.Span:
                parser.TryParseRequest(payload, in Allocating, out envelope, out _);
                break;
            case Entry.Sequence:
                parser.TryParseRequest(new ReadOnlySequence<byte>(payload), in Allocating, out envelope, out _);
                break;
            case Entry.MultiSegmentSequence:
                parser.TryParseRequest(in sequence, in Allocating, out envelope, out _);
                break;
            case Entry.Borrowed:
                parser.TryParseRequestBorrowed(payload, in Allocating, out envelope, out _);
                break;
            default:
                stream.Reset();
                ValueTask<RpcParseResult> read = parser.ParseRequestAsync(stream, null, Allocating, CancellationToken.None);
                if (!read.IsCompletedSuccessfully)
                {
                    throw new InvalidOperationException("A stream that never yields must complete synchronously.");
                }

                envelope = read.Result.Envelope;
                break;
        }

        if (envelope.IsValid)
        {
            envelope.Dispose();
        }
    }

    // The first await yields and allocates the method's box; only the loop after it is measured.
    private static async Task<long> MeasureYielding(RpcParser parser, ScriptedStream stream, int iterations)
    {
        stream.Reset();
        (await parser.ParseRequestAsync(stream, null, Allocating, CancellationToken.None)).Envelope.Dispose();
        long before = GC.GetTotalAllocatedBytes(precise: true);
        for (int i = 0; i < iterations; i++)
        {
            stream.Reset();
            RpcParseResult result = await parser.ParseRequestAsync(stream, null, Allocating, CancellationToken.None);
            result.Envelope.Dispose();
        }

        return GC.GetTotalAllocatedBytes(precise: true) - before;
    }

    // Polls rather than blocking: a blocking wait on an unfinished task allocates its wait event, which can land inside
    // the window the worker is measuring.
    private static long Await(Task<long> task)
    {
        long deadline = Environment.TickCount64 + (long)IngestTestKit.HangTimeout.TotalMilliseconds;
        while (!task.IsCompleted)
        {
            Assert.IsLessThan(deadline, Environment.TickCount64, "the measured loop hung");
            Thread.Sleep(1);
        }

        return task.GetAwaiter().GetResult();
    }

    private static void Count(object? sender, FirstChanceExceptionEventArgs e) => _exceptionsOnThisThread++;
}
