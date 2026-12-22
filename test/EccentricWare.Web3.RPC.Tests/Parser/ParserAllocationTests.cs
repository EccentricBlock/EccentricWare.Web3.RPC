using System.Buffers;
using System.Runtime.ExceptionServices;
using EccentricWare.Web3.RPC.Buffers;
using EccentricWare.Web3.RPC.Diagnostics;
using EccentricWare.Web3.RPC.Parsing;
using EccentricWare.Web3.RPC.Tests.Ingest;

namespace EccentricWare.Web3.RPC.Tests.Parser;

/// <summary>
/// §5.7 and G5 through the public parser: after warm-up, a single call and a batch of 100 allocate nothing on every
/// entry point, with events off and with every event delivered to a sink; and no input raises a first-chance exception.
/// The class runs alone; every measurement is a GC-free window (<see cref="Allocations"/>).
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
        ("single", TestPayloads.Utf8("""{"jsonrpc":"2.0","id":1,"method":"eth_call","params":[{"to":"0x0000000000000000000000000000000000000001","data":"0x70a08231"},"latest"]}""")),
        ("batch of 100", TestPayloads.Utf8(ParserKit.Batch(100, i => $$"""{"jsonrpc":"2.0","id":{{i}},"method":"eth_getBalance","params":["0x0000000000000000000000000000000000000001","latest"]}"""))),
        ("batch of 100, duplicate and string ids", TestPayloads.Utf8(ParserKit.Batch(100, i => $$"""{"jsonrpc":"2.0","id":"r{{i % 50}}","method":"eth_chainId"}"""))),
        ("batch with invalid, response and non-object items", TestPayloads.Utf8("""[{"jsonrpc":"2.0","id":1,"method":5},{"jsonrpc":"2.0","id":2,"result":1},null,{"jsonrpc":"2.0","params":[1],"method":"a"}]""")),
        ("batch over the limit", TestPayloads.Utf8(ParserKit.Batch(101))),
        ("malformed batch", TestPayloads.Utf8("[{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"a\"},{\"jsonrpc\":")),
        ("trailing content", TestPayloads.Utf8("""[{"jsonrpc":"2.0","id":1,"method":"a"}] x""")),
        ("empty", []),

        // §5.7 malformed row (R1: 0 B) and the §17.6 MalformedInput classes, through every entry point.
        ("truncated mid-string", TestPayloads.Utf8("""{"jsonrpc":"2.0","id":1,"method":"eth_call","params":[{"to":"0x00000000000000""")),
        ("truncated after a colon", TestPayloads.Utf8("""{"jsonrpc":"2.0","id":1,"method":""")),
        ("truncated before the final brace", TestPayloads.Utf8("""{"jsonrpc":"2.0","id":1,"method":"eth_blockNumber","params":[]""")),
        ("trailing object", TestPayloads.Utf8("""{"jsonrpc":"2.0","id":1,"method":"a"}{"jsonrpc":"2.0","id":2,"method":"a"}""")),
        ("bad utf-8 FF", [.. TestPayloads.Utf8("""{"jsonrpc":"2.0","id":1,"method":"a"""), 0xFF, .. TestPayloads.Utf8("\"}")]),
        ("overlong utf-8 C0 AF", [.. TestPayloads.Utf8("""{"jsonrpc":"2.0","id":1,"method":"a"""), 0xC0, 0xAF, .. TestPayloads.Utf8("\"}")]),
        ("depth 33", TestPayloads.Utf8("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"a\",\"params\":" + Walk.WalkKit.Nest(32) + "}")),
        ("depth 1000", TestPayloads.Utf8("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"a\",\"params\":" + Walk.WalkKit.Nest(999) + "}")),
        ("syntax error in item 100", TestPayloads.Utf8(ParserKit.Batch(99)[..^1] + ",{\"jsonrpc\":\"2.0\",\"id\":100,\"method\":}]")),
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
    // from the large pool. Measured on this thread: every entry completes synchronously here (the stream never yields,
    // and ParseOnce fails otherwise), and the library queues no work of its own, so all of the parse runs on this thread.
    [TestMethod]
    [TestCategory(Allocations.Category)]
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
        byte[] payload = TestPayloads.Utf8(Prefix + new string('a', digits) + Suffix);
        Assert.HasCount(4 << 20, payload, "exactly the default request limit");
        RpcBufferPool pool = NewPool(capacity: 4, poison: false);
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

        // Five rounds of ten parses in one window: 0 B in total means 0 B in every round.
        long allocated = Allocations.OnThisThread(() =>
        {
            for (int i = 0; i < 50; i++)
            {
                ParseFourMiB(parser, entry, payload, sequence, stream, declared);
            }
        });

        Allocations.Check(() => Assert.AreEqual(0, allocated));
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
    [TestCategory(Allocations.Category)]
    [DynamicData(nameof(Modes))]
    public void SyncEntryPoints_AllocateNothingAfterWarmUp(bool events)
    {
        var sink = new CountingSink();
        RpcBufferPool pool = NewPool(capacity: 4);
        RpcParser parser = Parser(pool, events ? sink : null);
        ReadOnlySequence<byte>[] segmented = [.. Vectors.Select(v => Sequences.Segmented(v.Payload, 64))];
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
                // Three rounds of four parses in one window: 0 B in total means 0 B in every round.
                (byte[] payload, ReadOnlySequence<byte> sequence, ScriptedStream stream) = (Vectors[v].Payload, segmented[v], streams[v]);
                long allocated = Allocations.OnThisThread(() =>
                {
                    for (int i = 0; i < 12; i++)
                    {
                        ParseOnce(parser, entry, payload, sequence, stream);
                    }
                });

                if (allocated != 0)
                {
                    failures.Add($"{Vectors[v].Name} via {entry}: {allocated} B");
                }
            }
        }

        Allocations.Check(() => Assert.IsEmpty(failures, string.Join("; ", failures)));
        Assert.AreEqual(0, pool.OutstandingBytes);
        Assert.AreEqual(events, Interlocked.Read(ref sink.Count) > 0, "the events path ran");
    }

    [TestMethod]
    [TestCategory(Allocations.Category)]
    [DynamicData(nameof(Modes))]
    public void YieldingStream_AllocatesNothingAfterWarmUp(bool events)
    {
        var sink = new CountingSink();
        RpcBufferPool pool = NewPool(capacity: 4);
        RpcParser parser = Parser(pool, events ? sink : null);
        foreach ((string name, byte[] payload) in Vectors[..2])
        {
            ScriptedStream[] stream = [new ScriptedStream(payload, chunk: 1024, yieldEachRead: true)];
            using ConcurrentReadRounds rounds = new(
                stream,
                latch: null,
                iterations: name == "single" ? 200 : 40,
                _ => parser.ParseRequestAsync(stream[0], null, Allocating, CancellationToken.None),
                (_, result) =>
                {
                    bool success = result.IsPayloadSuccess;
                    if (success)
                    {
                        result.Envelope.Dispose();
                    }

                    return success;
                },
                IngestTestKit.HangTimeout);

            IReadOnlyList<long> measured = rounds.Run(warmUp: 3, measured: 3);

            Allocations.Check(() => Assert.IsTrue(measured.All(bytes => bytes == 0), $"{name}: bytes per round {string.Join(", ", measured)}"));
        }

        Assert.AreEqual(0, pool.OutstandingBytes);
    }

    [TestMethod]
    public void NoInput_RaisesAFirstChanceException()
    {
        var sink = new CountingSink();
        RpcParser strict = Parser(NewPool(), sink);
        RpcParser compatible = new(ParserKit.Options(TestProfiles.Compatible, NewPool(), ParseEventSink.Hub(new ParseEventSink())), ParserKit.Registry);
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

    private static RpcParser Parser(RpcBufferPool pool, CountingSink? sink)
    {
        RpcEventHub.Builder? hub = sink is null ? null : new RpcEventHub.Builder().AddSink(sink).SetRateLimit(0);
        return new RpcParser(ParserKit.Options(TestProfiles.Strict, pool, hub), ParserKit.Registry);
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

    private static void Count(object? sender, FirstChanceExceptionEventArgs e) => _exceptionsOnThisThread++;
}
