using EccentricWare.Web3.RPC.Buffers;
using EccentricWare.Web3.RPC.Diagnostics;
using EccentricWare.Web3.RPC.Ingest;
using EccentricWare.Web3.RPC.Methods;
using EccentricWare.Web3.RPC.Parsing;
using EccentricWare.Web3.RPC.Tests.Envelope;
using EccentricWare.Web3.RPC.Tests.Ingest;

namespace EccentricWare.Web3.RPC.Tests.Parser;

/// <summary>
/// Parse events 1001-1006 and 2001 (§13.4): emitted once per subject, after the walk, with their fields; unlisted names
/// per §13.5; ingest failures on the sync paths and through <see cref="IRpcPayloadParseStep.OnIngestFailed"/>.
/// </summary>
[TestClass]
public sealed class ParseEventsTests
{
    private static readonly TimeSpan Step = TimeSpan.FromMilliseconds(5);

    private const string Call = """{"jsonrpc":"2.0","id":1,"method":"eth_blockNumber"}""";

    [TestMethod]
    public void SingleValidCall_EmitsUnlistedThenParsed()
    {
        var sink = new ParseEventSink();
        RpcParser parser = ParserKit.Parser(events: ParseEventSink.Hub(sink), time: new SteppingTimeProvider(Step));
        byte[] payload = ParserKit.Utf8(Call);
        using Parsed p = ParserKit.Parse(parser, payload);

        AssertIds(sink, (2001, 0), (1004, -1));
        ParseEvent unlisted = sink.Events[0];
        Assert.AreEqual(RpcEventCategory.Classification, unlisted.Category);
        Assert.AreEqual(RpcEventLevel.Information, unlisted.Level);
        Assert.AreEqual(RpcMethodId.None, unlisted.MethodId);
        Assert.AreEqual(string.Empty, unlisted.MethodName, "unlisted names stay out unless IncludeUnlistedMethodNames (§13.5)");
        Assert.AreEqual(p[0].Flags, unlisted.Flags);

        ParseEvent parsed = sink.Events[1];
        Assert.AreEqual(RpcEventCategory.Parse, parsed.Category);
        Assert.AreEqual(RpcEventLevel.Debug, parsed.Level);
        Assert.AreEqual(1, parsed.Count, "message count");
        Assert.AreEqual(payload.Length, parsed.Bytes);
        Assert.AreEqual(Step, parsed.Duration, "the walk's duration from the options' clock");
        Assert.AreEqual((int)RpcParseStatus.Success, parsed.Status);
        Assert.AreEqual(RpcStatusKind.Parse, parsed.StatusKind);
        foreach (ParseEvent e in sink.Events)
        {
            Assert.AreEqual(ParserKit.Context.ExchangeId, e.ExchangeId);
            Assert.AreEqual(ParserKit.Context.ConnectionId, e.ConnectionId);
        }
    }

    [TestMethod]
    public void Batch_EmitsPerMessageEventsInOrder_ThenRejectedAndParsed()
    {
        // Item 1 fails (InvalidMethod); item 2 has an escaped method, a Suspicious flag in Compatible.
        string json = "[" + Call + ",{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":5},{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"\\u0061\"}]";
        byte[] payload = ParserKit.Utf8(json);

        var sink = new ParseEventSink();
        RpcParser compatible = ParserKit.Parser(ParserKit.Compatible, events: ParseEventSink.Hub(sink), time: new SteppingTimeProvider(Step));
        using (Parsed p = ParserKit.Parse(compatible, payload))
        {
            Assert.AreEqual(RpcParseStatus.Success, p.Status);
            // 2001 only for a decoded method (§13.4): item 1's method is not a string, so it has none.
            AssertIds(sink, (2001, 0), (1002, 1), (2001, 2), (1003, 2), (1004, -1));
            ParseEvent rejected = sink.Events[1];
            Assert.AreEqual((int)RpcMessageStatus.InvalidMethod, rejected.Status);
            Assert.AreEqual(RpcStatusKind.Message, rejected.StatusKind);
            Assert.AreEqual(-32600, rejected.ErrorCode);
            Assert.AreEqual(RpcEventLevel.Information, rejected.Level);
            ParseEvent suspicious = sink.Events[3];
            Assert.AreEqual(RpcEventLevel.Warning, suspicious.Level);
            Assert.AreEqual(RpcMessageFlags.MethodEscaped, suspicious.Flags & RpcMessageFlags.MethodEscaped);
            Assert.AreEqual(3, sink.Events[4].Count);
        }

        sink.Clear();
        RpcParser strict = ParserKit.Parser(ParserKit.Strict, events: ParseEventSink.Hub(sink), time: new SteppingTimeProvider(Step));
        using (Parsed p = ParserKit.Parse(strict, payload))
        {
            Assert.AreEqual(RpcParseStatus.InvalidItem, p.Status);
            // Item 2 fails in Strict (MethodEscaped), so it exposes no method and raises no 2001.
            AssertIds(sink, (2001, 0), (1002, 1), (1002, 2), (1001, -1), (1004, -1));
            ParseEvent payloadRejected = sink.Events[3];
            Assert.AreEqual(RpcEventCategory.Ingest, payloadRejected.Category);
            Assert.AreEqual(RpcEventLevel.Warning, payloadRejected.Level);
            Assert.AreEqual((int)RpcParseStatus.InvalidItem, payloadRejected.Status);
            Assert.AreEqual(-32600, payloadRejected.ErrorCode);
            Assert.AreEqual(200, payloadRejected.HttpStatus);
            Assert.AreEqual(payload.Length, payloadRejected.Bytes);
            Assert.AreEqual(3, payloadRejected.Count);
            Assert.AreEqual(Step, payloadRejected.Duration);
        }
    }

    [TestMethod]
    public void PayloadLevelFailure_EmitsRejectedAndParsed_WithNoMessageEvents()
    {
        var sink = new ParseEventSink();
        RpcParser parser = ParserKit.Parser(events: ParseEventSink.Hub(sink));
        byte[] payload = ParserKit.Utf8("[" + Call + "] x");
        using Parsed p = ParserKit.Parse(parser, payload);
        AssertIds(sink, (1001, -1), (1004, -1));
        Assert.AreEqual((int)RpcParseStatus.TrailingContent, sink.Events[0].Status);
        Assert.AreEqual(-32700, sink.Events[0].ErrorCode);
        Assert.AreEqual(400, sink.Events[0].HttpStatus);
        Assert.AreEqual(0, sink.Events[1].Count);
        Assert.AreEqual((int)RpcParseStatus.TrailingContent, sink.Events[1].Status);
    }

    [TestMethod]
    public void SyncIngestFailures_EmitRejectedOnce_AndResourceExhaustedFirst()
    {
        var sink = new ParseEventSink();
        RpcParser parser = ParserKit.Parser(events: ParseEventSink.Hub(sink));
        using (Parsed p = ParserKit.Parse(parser, []))
        {
            Assert.AreEqual(RpcParseStatus.PayloadEmpty, p.Returned);
            AssertIds(sink, (1001, -1), (1004, -1));
            Assert.AreEqual((int)RpcParseStatus.PayloadEmpty, sink.Events[0].Status);
            ParseEvent parsed = sink.Events[1];
            Assert.AreEqual((int)RpcParseStatus.PayloadEmpty, parsed.Status);
            Assert.AreEqual(0, parsed.Count);
            Assert.AreEqual(TimeSpan.Zero, parsed.Duration, "no walk ran");
        }

        sink.Clear();
        RpcParser small = ParserKit.Parser(ParserKit.WithLimits(ParserKit.Strict, l => l with { MaxPayloadBytes = 8 }), events: ParseEventSink.Hub(sink));
        using (Parsed p = ParserKit.Parse(small, ParserKit.Utf8(Call), Entry.Sequence))
        {
            Assert.AreEqual(RpcParseStatus.PayloadTooLarge, p.Returned);
            Assert.AreEqual(8, p.Error.Offset);
            AssertIds(sink, (1001, -1), (1004, -1));
            Assert.AreEqual(Call.Length, sink.Events[0].Bytes);
            Assert.AreEqual(413, sink.Events[0].HttpStatus);
        }

        sink.Clear();
        RpcParser starved = ParserKit.Parser(pool: EnvelopeTestKit.NewPool(budget: 16), events: ParseEventSink.Hub(sink));
        using (Parsed p = ParserKit.Parse(starved, ParserKit.Utf8(Call)))
        {
            Assert.AreEqual(RpcParseStatus.ResourceExhausted, p.Returned);
            AssertIds(sink, (1006, -1), (1001, -1), (1004, -1));
            Assert.AreEqual(RpcEventCategory.Resources, sink.Events[0].Category);
            Assert.AreEqual(503, sink.Events[0].HttpStatus);
        }
    }

    [TestMethod]
    public void StreamIngestFailure_EmitsThroughTheHook_Once()
    {
        var sink = new ParseEventSink();
        RpcParser parser = ParserKit.Parser(events: ParseEventSink.Hub(sink));
        var stream = new ScriptedStream(ParserKit.Utf8("{}"), chunk: 1, yieldEachRead: true);
        RpcParseResult result = parser.ParseRequestAsync(stream, 10, ParserKit.Context, CancellationToken.None).AsTask().GetAwaiter().GetResult();
        Assert.AreEqual(RpcParseStatus.PayloadTruncated, result.Status);
        Assert.IsFalse(result.Envelope.IsValid);
        AssertIds(sink, (1001, -1), (1004, -1));
        Assert.AreEqual(2, sink.Events[0].Bytes, "the bytes read before the failure");

        sink.Clear();
        IRpcPayloadParseStep step = parser;
        step.OnIngestFailed(ParserKit.Context, new RpcParseError(RpcParseStatus.PayloadTimeout, 40, -1));
        AssertIds(sink, (1005, -1), (1001, -1), (1004, -1));
        Assert.AreEqual(RpcEventCategory.Ingest, sink.Events[0].Category);
        Assert.AreEqual(408, sink.Events[0].HttpStatus);
        Assert.AreEqual(40, sink.Events[0].Bytes);

        sink.Clear();
        step.OnIngestFailed(ParserKit.Context, new RpcParseError(RpcParseStatus.ResourceExhausted, 0, -1));
        AssertIds(sink, (1006, -1), (1001, -1), (1004, -1));
    }

    [TestMethod]
    public void DuplicateCheckBudgetRefusal_IsResourceExhausted_WithNoMessages()
    {
        // The payload fits the budget; the canonical-id buffer of the duplicate check does not.
        var sink = new ParseEventSink();
        global::EccentricWare.Web3.RPC.Buffers.RpcBufferPool pool = EnvelopeTestKit.NewPool(budget: 200);
        RpcParser parser = ParserKit.Parser(pool: pool, events: ParseEventSink.Hub(sink));
        byte[] payload = ParserKit.Utf8("""[{"jsonrpc":"2.0","id":1,"method":"a"},{"jsonrpc":"2.0","id":1,"method":"b"}]""");
        using (Parsed p = ParserKit.Parse(parser, payload))
        {
            // §5.5: treated like an ingest refusal, so no envelope and the state is already released.
            Assert.AreEqual(RpcParseStatus.ResourceExhausted, p.Returned);
            Assert.AreEqual(new RpcParseError(RpcParseStatus.ResourceExhausted, 0, -1), p.Error);
            Assert.AreEqual(default, p.Envelope);
            Assert.AreEqual(0, pool.OutstandingBytes, "the payload and the state went back before the parser returned");
        }

        AssertIds(sink, (1006, -1), (1001, -1), (1004, -1));
        Assert.AreEqual((int)RpcParseStatus.ResourceExhausted, sink.Events[0].Status);
        Assert.AreEqual(RpcStatusKind.Parse, sink.Events[0].StatusKind);

        // With room for the buffer, the same payload is a DuplicateId batch.
        using Parsed roomy = ParserKit.Parse(ParserKit.Parser(pool: EnvelopeTestKit.NewPool(budget: 1024)), payload);
        Assert.AreEqual(RpcParseStatus.DuplicateId, roomy.Status);
    }

    [TestMethod]
    public void ArenaExhaustedMessages_EmitOneResourceEvent()
    {
        var sink = new ParseEventSink();
        RpcParserOptions noArena = ParserKit.WithLimits(ParserKit.Compatible, l => l with { MaxArenaBytes = 0 });
        RpcParser parser = ParserKit.Parser(noArena, events: ParseEventSink.Hub(sink));
        string escaped = "{" + "\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"\\u0061\"}";
        using Parsed p = ParserKit.Parse(parser, ParserKit.Utf8("[" + escaped + "," + escaped.Replace("\"id\":1", "\"id\":2", StringComparison.Ordinal) + "]"));
        Assert.AreEqual(RpcMessageStatus.ArenaExhausted, p[0].Status);
        Assert.AreEqual(RpcMessageStatus.ArenaExhausted, p[1].Status);
        ParseEvent[] resources = [.. sink.Events.Where(e => e.Id == RpcEventId.ResourceExhausted)];
        Assert.HasCount(1, resources);
        Assert.AreEqual(0, resources[0].MessageIndex);
        Assert.AreEqual(2, resources[0].Count);
        Assert.AreEqual(RpcStatusKind.Message, resources[0].StatusKind);
        Assert.AreEqual((int)RpcMessageStatus.ArenaExhausted, resources[0].Status);
    }

    [TestMethod]
    public void UnlistedNames_AreEscapedAndTruncated_OnlyWhenIncluded()
    {
        string longName = new('m', 100);
        string json = $$"""[{"jsonrpc":"2.0","id":1,"method":"a\"b"},{"jsonrpc":"2.0","id":2,"method":"{{longName}}"}]""";
        var sink = new ParseEventSink();
        RpcParser parser = ParserKit.Parser(ParserKit.Compatible, events: ParseEventSink.Hub(sink, includeUnlistedNames: true));
        using (Parsed p = ParserKit.Parse(parser, ParserKit.Utf8(json)))
        {
            ParseEvent[] unlisted = [.. sink.Events.Where(e => e.Id == RpcEventId.UnlistedMethod)];
            Assert.AreEqual("a\\\"b", unlisted[0].MethodName);
            Assert.AreEqual(new string('m', 64), unlisted[1].MethodName);
        }

        var hidden = new ParseEventSink();
        RpcParser quiet = ParserKit.Parser(ParserKit.Compatible, events: ParseEventSink.Hub(hidden));
        using (Parsed p = ParserKit.Parse(quiet, ParserKit.Utf8(json)))
        {
            Assert.IsTrue(hidden.Events.All(e => e.MethodName.Length == 0));
        }
    }

    [TestMethod]
    public async Task EveryEntryPoint_EmitsTheSameEventsExactlyOnce()
    {
        string json = "[" + Call + """,{"jsonrpc":"2.0","id":2,"method":5},1]""";
        byte[] payload = ParserKit.Utf8(json);
        string? expected = null;
        foreach (Entry entry in ParserKit.AllEntries)
        {
            var sink = new ParseEventSink();
            RpcParser parser = ParserKit.Parser(ParserKit.Compatible, events: ParseEventSink.Hub(sink));
            using Parsed p = await ParserKit.ParseAsync(parser, payload, entry, ParserKit.Context with { ExchangeId = 0 });
            string actual = string.Join(",", sink.Events.Select(e => $"{e.Id.Value}@{e.MessageIndex}"));
            expected ??= actual;
            Assert.AreEqual(expected, actual, entry.ToString());
            Assert.AreEqual("2001@0,1002@1,1002@2,1004@-1", actual, "no 2001 for an item without a decoded method or for a non-object item");
            Assert.IsTrue(sink.Events.All(e => e.ExchangeId == p.Envelope.ExchangeId && e.ExchangeId > 0), "events carry the allocated exchange id");
        }
    }

    [TestMethod]
    public void NoSink_EmitsNothingAndStillParses()
    {
        RpcParser parser = ParserKit.Parser(events: new RpcEventHub.Builder());
        using Parsed p = ParserKit.Parse(parser, ParserKit.Utf8("[" + Call + "]"));
        Assert.AreEqual(RpcParseStatus.Success, p.Status);
    }

    // Review finding: the arena's first chunk (4 KiB) does not fit a 1,000-byte budget, so unescaping this method is
    // refused. Every message below is walked with that refusal, whatever status it ends up reporting.
    private static readonly string EscapedMethod = string.Concat(Enumerable.Repeat("\\u0061", 20));

    [TestMethod]
    public void RefusalMaskedByALowerMessageStatus_StillEmitsOneResourceEvent()
    {
        var sink = new ParseEventSink();
        RpcBufferPool pool = EnvelopeTestKit.NewPool(budget: 1_000);
        RpcParser parser = ParserKit.Parser(ParserKit.Compatible, pool, ParseEventSink.Hub(sink));
        string json = "{\"jsonrpc\":\"2.0\",\"id\":1,\"id\":2,\"method\":\"" + EscapedMethod + "\"}";
        using (Parsed p = ParserKit.Parse(parser, ParserKit.Utf8(json)))
        {
            Assert.AreEqual(RpcParseStatus.Success, p.Status);
            Assert.AreEqual(RpcMessageStatus.DuplicateMember, p[0].Status, "DuplicateMember (5) outranks ArenaExhausted (32)");
        }

        AssertIds(sink, (1002, 0), (1003, 0), (1006, 0), (1004, -1));
        ParseEvent resources = sink.Events[2];
        Assert.AreEqual((int)RpcMessageStatus.ArenaExhausted, resources.Status);
        Assert.AreEqual(RpcStatusKind.Message, resources.StatusKind);
        Assert.AreEqual(1, resources.Count);
        Assert.AreEqual(RpcEventCategory.Resources, resources.Category);
        Assert.AreEqual(0, pool.OutstandingBytes);
    }

    [TestMethod]
    public void RefusalInABatchThatEndsInTrailingContent_StillEmitsOneResourceEvent()
    {
        var sink = new ParseEventSink();
        RpcParser parser = ParserKit.Parser(ParserKit.Compatible, EnvelopeTestKit.NewPool(budget: 1_000), ParseEventSink.Hub(sink));
        string item = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"" + EscapedMethod + "\"}";
        using (Parsed p = ParserKit.Parse(parser, ParserKit.Utf8("[" + item + "," + item.Replace("\"id\":1", "\"id\":2", StringComparison.Ordinal) + "] x")))
        {
            p.AssertSingleErrorObject(RpcParseStatus.TrailingContent, p.OffsetOf("x"));
        }

        // The messages are gone (§7.1), so the event names no message; it still fires, once, before 1001 and 1004.
        AssertIds(sink, (1006, -1), (1001, -1), (1004, -1));
        Assert.AreEqual((int)RpcMessageStatus.ArenaExhausted, sink.Events[0].Status);
        Assert.AreEqual(0, sink.Events[0].Count);
    }

    [TestMethod]
    public void RefusalsInSeveralMessages_EmitOneEvent_CountingThem()
    {
        // Item 0 is refused but reports DuplicateMember; item 1 is clean; item 2 reports ArenaExhausted.
        var sink = new ParseEventSink();
        RpcParser parser = ParserKit.Parser(ParserKit.Compatible, EnvelopeTestKit.NewPool(budget: 1_000), ParseEventSink.Hub(sink));
        string masked = "{\"jsonrpc\":\"2.0\",\"id\":1,\"id\":5,\"method\":\"" + EscapedMethod + "\"}";
        string clean = """{"jsonrpc":"2.0","id":2,"method":"m"}""";
        string refused = "{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"" + EscapedMethod + "\"}";
        using (Parsed p = ParserKit.Parse(parser, ParserKit.Utf8("[" + masked + "," + clean + "," + refused + "]")))
        {
            Assert.AreEqual(RpcMessageStatus.DuplicateMember, p[0].Status);
            Assert.AreEqual(RpcMessageStatus.Success, p[1].Status);
            Assert.AreEqual(RpcMessageStatus.ArenaExhausted, p[2].Status);
        }

        ParseEvent[] resources = [.. sink.Events.Where(e => e.Id == RpcEventId.ResourceExhausted)];
        Assert.HasCount(1, resources);
        Assert.AreEqual(0, resources[0].MessageIndex, "the first refused message, even though it reports another status");
        Assert.AreEqual(2, resources[0].Count);
    }

    [TestMethod]
    public void NoRefusal_EmitsNoResourceEvent_AndAPooledStateForgetsAnEarlierOne()
    {
        var sink = new ParseEventSink();
        RpcBufferPool pool = EnvelopeTestKit.NewPool(budget: 1_000, capacity: 1);
        RpcParser parser = ParserKit.Parser(ParserKit.Compatible, pool, ParseEventSink.Hub(sink));
        using (ParserKit.Parse(parser, ParserKit.Utf8("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"" + EscapedMethod + "\"}")))
        {
        }

        Assert.AreEqual(1, sink.Events.Count(e => e.Id == RpcEventId.ResourceExhausted));
        sink.Clear();

        // The same pooled state, reused: its refusal record was reset.
        using (Parsed p = ParserKit.Parse(parser, ParserKit.Utf8("""{"jsonrpc":"2.0","id":1,"id":2,"method":"m"}""")))
        {
            Assert.AreEqual(RpcMessageStatus.DuplicateMember, p[0].Status);
        }

        Assert.AreEqual(0, sink.Events.Count(e => e.Id == RpcEventId.ResourceExhausted));
    }

    private static void AssertIds(ParseEventSink sink, params (int Id, int MessageIndex)[] expected)
    {
        string actual = string.Join(",", sink.Events.Select(e => $"{e.Id.Value}@{e.MessageIndex}"));
        Assert.AreEqual(string.Join(",", expected.Select(e => $"{e.Id}@{e.MessageIndex}")), actual);
    }
}
