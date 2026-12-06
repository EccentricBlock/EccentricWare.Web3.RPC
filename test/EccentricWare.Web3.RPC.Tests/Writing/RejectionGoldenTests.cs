using System.Text;
using EccentricWare.Web3.RPC.Buffers;
using EccentricWare.Web3.RPC.Parsing;
using EccentricWare.Web3.RPC.Tests.Envelope;
using EccentricWare.Web3.RPC.Tests.Ingest;
using EccentricWare.Web3.RPC.Tests.Parser;
using EccentricWare.Web3.RPC.Writing;
using static EccentricWare.Web3.RPC.Tests.Writing.RejectionKit;

namespace EccentricWare.Web3.RPC.Tests.Writing;

/// <summary>
/// Golden bytes from real parses (p1-plan §2 <c>e2e-writers</c>): <see cref="RpcParser"/> parses each payload through every
/// entry point, then <see cref="RpcErrorWriter.TryWriteRejection"/> writes the response. Covers the seven §6.7 rows, the
/// §20 Q2 rows, every payload-level status, each code family the request parser can produce, both
/// <c>InvalidEscape</c> contexts, and the profile variants whose output differs. JSON escapes in payloads are written
/// <c>\\u</c>, so the payload holds a backslash.
/// </summary>
[TestClass]
public sealed class RejectionGoldenTests
{
    private const string InvalidRequest = "Invalid Request";
    private const string InvalidParams = "Invalid params";
    private const string ParseError = "Parse error";
    private const string LimitExceeded = "Limit exceeded";
    private const string BatchRejected = "Batch rejected";

    private static readonly RpcParserOptions S = ParserKit.Strict;
    private static readonly RpcParserOptions C = ParserKit.Compatible;
    private static readonly RpcParserOptions P = ParserKit.Permissive;
    private static readonly RpcParserOptions CompatibleNoDuplicates = C with { Profile = RpcProfile.Compatible with { AllowDuplicateBatchIds = false } };
    private static readonly RpcParserOptions TwoItems = ParserKit.WithLimits(S, l => l with { MaxBatchItems = 2 });
    private static readonly RpcParserOptions Small = ParserKit.WithLimits(S, l => l with { MaxPayloadBytes = 64 });
    private static readonly RpcParserOptions NoArena = ParserKit.WithLimits(C, l => l with { MaxArenaBytes = 0 });

    private static readonly string NullInvalidRequest = E("null", -32600, InvalidRequest);
    private static readonly string NullParseError = E("null", -32700, ParseError);

    private static readonly IReadOnlyList<GoldenCase> Cases = BuildCases();

    public static IEnumerable<object[]> CaseNames => Cases.Select(c => new object[] { c.Name });

    [TestMethod]
    [DynamicData(nameof(CaseNames))]
    public void RealParse_ThenRejection_MatchesGoldenBytes(string name)
    {
        GoldenCase golden = Cases.Single(c => c.Name == name);
        RpcParser parser = ParserKit.Parser(golden.Options);
        foreach (Entry entry in ParserKit.AllEntries)
        {
            using Parsed parsed = ParserKit.Parse(parser, golden.Payload, entry);
            Assert.AreEqual(golden.ParseStatus, parsed.Status, $"{name} via {entry}: the parse reaches the intended status");
            Rejection rejection = Write(parsed);
            AssertGolden(golden.Expected, golden.HttpStatus, rejection, $"{name} via {entry}");
            AssertConsistent(parsed, rejection, name);
        }
    }

    // §6.7 L648 with the writer's view: an all-notification envelope is fully successful, so there is nothing to
    // reject. The response frame for it, built from the same parse with the batch writer, has no body.
    [TestMethod]
    [DataRow("Strict")]
    [DataRow("Compatible")]
    public void OnlyValidNotifications_AreNotARejection_AndFrameToNoBody(string profile)
    {
        using Parsed parsed = ParserKit.Parse("""[{"jsonrpc":"2.0","method":"a"},{"jsonrpc":"2.0","method":"b","params":[1]}]""", ParserKit.Profile(profile));
        Assert.AreEqual(RpcParseStatus.Success, parsed.Status);
        Assert.AreEqual(RpcMessageKind.Notification, parsed[0].Kind);
        Assert.AreEqual(RpcMessageKind.Notification, parsed[1].Kind);

        Rejection rejection = Write(parsed);
        Assert.AreEqual(new Rejection(RpcWriteStatus.Success, string.Empty, false, 0), rejection);

        System.Buffers.ArrayBufferWriter<byte> output = new();
        RpcBatchWriter writer = new(output, parsed.Envelope.IsBatch);
        for (int i = 0; i < parsed.Count; i++)
        {
            if (parsed[i].Kind != RpcMessageKind.Notification)
            {
                Assert.AreEqual(RpcWriteStatus.Success, writer.TryWriteError(parsed.Envelope.GetIdToken(i), -32600, "x"u8));
            }
        }

        Assert.AreEqual(RpcWriteStatus.Success, writer.TryComplete(out bool hasBody));
        Assert.IsFalse(hasBody);
        Assert.AreEqual(0, output.WrittenCount);
    }

    [TestMethod]
    public async Task PayloadAborted_FromAStreamThatThrowsIOException_GivesOneErrorObject()
    {
        RpcParser parser = ParserKit.Parser();
        ScriptedStream stream = new(ParserKit.Utf8("""{"jsonrpc":"2.0","id":1,"method":"m"}"""), chunk: 8) { Fail = read => read == 1 ? new IOException("reset") : null };

        RpcParseResult result = await parser.ParseRequestAsync(stream, null, ParserKit.Context, CancellationToken.None);
        using Parsed parsed = new(result.Status, result.Envelope, result.Error, []);

        Assert.AreEqual(RpcParseStatus.PayloadAborted, parsed.Status);
        Assert.IsFalse(parsed.Envelope.IsValid, "ingest failure: default envelope (§7.1)");
        AssertGolden(NullInvalidRequest, 400, Write(parsed), "PayloadAborted");
    }

    [TestMethod]
    public async Task PayloadTimeout_FromAStalledStream_GivesOneErrorObject()
    {
        FakeTimeProvider time = new();
        RpcParser parser = ParserKit.Parser(time: time);
        ScriptedStream stream = new(ParserKit.Utf8("""{"jsonrpc":"2.0","id":1,"method":"m"}"""), chunk: 8) { StallAt = 1 };

        ValueTask<RpcParseResult> pending = parser.ParseRequestAsync(stream, null, ParserKit.Context, CancellationToken.None);
        time.Advance(TimeSpan.FromSeconds(31));
        RpcParseResult result = await pending.AsTask().WaitAsync(IngestTestKit.HangTimeout);
        using Parsed parsed = new(result.Status, result.Envelope, result.Error, []);

        Assert.AreEqual(RpcParseStatus.PayloadTimeout, parsed.Status);
        Assert.IsFalse(parsed.Envelope.IsValid);
        AssertGolden(E("null", -32005, LimitExceeded), 408, Write(parsed), "PayloadTimeout");
    }

    [TestMethod]
    [DataRow(10L, RpcParseStatus.PayloadTooLong, -32005, LimitExceeded, 413)]
    [DataRow(100L, RpcParseStatus.PayloadTruncated, -32600, InvalidRequest, 400)]
    public async Task DeclaredLengthMismatch_FromAStream_GivesOneErrorObject(long declared, RpcParseStatus status, int code, string message, int http)
    {
        RpcParser parser = ParserKit.Parser();
        ScriptedStream stream = new(ParserKit.Utf8("""{"jsonrpc":"2.0","id":1,"method":"m"}"""), chunk: 8);

        RpcParseResult result = await parser.ParseRequestAsync(stream, declared, ParserKit.Context, CancellationToken.None);
        using Parsed parsed = new(result.Status, result.Envelope, result.Error, []);

        Assert.AreEqual(status, parsed.Status);
        AssertGolden(E("null", code, message), http, Write(parsed), status.ToString());
    }

    [TestMethod]
    [DataRow(nameof(Entry.Span))]
    [DataRow(nameof(Entry.Stream))]
    public void ResourceExhausted_FromARefusingPool_GivesOneInternalError(string entry)
    {
        RpcBufferPool refusing = EnvelopeTestKit.NewPool(budget: 8);
        RpcParser parser = ParserKit.Parser(pool: refusing);

        using Parsed parsed = ParserKit.Parse(parser, ParserKit.Utf8("""{"jsonrpc":"2.0","id":1,"method":"m"}"""), Enum.Parse<Entry>(entry));

        Assert.AreEqual(RpcParseStatus.ResourceExhausted, parsed.Status);
        AssertGolden(E("null", -32603, "Internal error"), 503, Write(parsed), "ResourceExhausted");
    }

    // RpcErrorMapping.WithMessages changes the messages the rejection writes, never the codes (§7.4).
    [TestMethod]
    public void CustomMessages_AreWritten_WithUnchangedCodes()
    {
        RpcErrorMapping mapping = RpcErrorMapping.Default.WithMessages(
            [KeyValuePair.Create(RpcParseStatus.InvalidJson, "bad \"json\""), KeyValuePair.Create(RpcParseStatus.DuplicateId, "duplicate id")],
            [KeyValuePair.Create(RpcMessageStatus.InvalidEscape, "bad escape")]);

        using (Parsed parsed = ParserKit.Parse("""{"jsonrpc":"2.0","id":1,"method":"m",}"""))
        {
            AssertGolden(E("null", -32700, "bad \\\"json\\\""), 400, Write(parsed, mapping), "InvalidJson");
        }

        using (Parsed parsed = ParserKit.Parse("""[{"jsonrpc":"2.0","id":1,"method":"m"},{"jsonrpc":"2.0","id":1,"method":"m"},{"jsonrpc":"2.0","id":2,"method":"m"}]"""))
        {
            string expected = "[" + E("1", -32600, "duplicate id") + "," + E("1", -32600, "duplicate id") + "," + E("2", -32600, BatchRejected) + "]";
            AssertGolden(expected, 200, Write(parsed, mapping), "DuplicateId");
        }

        using (Parsed parsed = ParserKit.Parse("[{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"\\uD800\"},{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"m\",\"params\":[{\"\\uD800\":1}]}]", C))
        {
            string expected = "[" + E("1", -32602, "bad escape") + "," + E("2", -32600, "bad escape") + "]";
            AssertGolden(expected, 200, Write(parsed, mapping), "InvalidEscape");
        }
    }

    private static void AssertGolden(string? expected, int httpStatus, Rejection rejection, string context)
    {
        if (expected is null)
        {
            Assert.AreEqual(new Rejection(RpcWriteStatus.Success, string.Empty, false, 0), rejection, $"not a rejection: {context}");
            return;
        }

        Assert.AreEqual(RpcWriteStatus.Success, rejection.Status, context);
        Assert.IsTrue(rejection.Rejected, context);
        Assert.AreEqual(httpStatus, rejection.HttpStatus, $"suggested HTTP status: {context}");
        WriterAssert.Golden(expected, Encoding.UTF8.GetBytes(rejection.Body));
    }

    private static List<GoldenCase> BuildCases()
    {
        var list = new List<GoldenCase>();
        void Add(string name, RpcParserOptions options, string json, RpcParseStatus status, string? expected, int http = 200) =>
            list.Add(new(name, options, ParserKit.Utf8(json), status, expected, http));
        void AddBytes(string name, RpcParserOptions options, byte[] payload, RpcParseStatus status, string? expected, int http) =>
            list.Add(new(name, options, payload, status, expected, http));
        static string Items(params string[] entries) => "[" + string.Join(",", entries) + "]";

        // §6.7 L644: [] gives one error object.
        Add("6.7 empty batch", S, "[]", RpcParseStatus.EmptyBatch, NullInvalidRequest);
        Add("6.7 empty batch with whitespace, Compatible", C, "[ \n ]", RpcParseStatus.EmptyBatch, NullInvalidRequest);

        // §6.7 L645: invalid JSON gives one error object; the id the walk passed over is not echoed (§7.1).
        Add("6.7 invalid json", S, """{"jsonrpc":"2.0","id":1,"method":"m",}""", RpcParseStatus.InvalidJson, NullParseError, 400);
        Add("6.7 invalid json after a whole batch item", C, """[{"jsonrpc":"2.0","id":1,"method":"m"},{"jsonrpc":"2.0","id":2""", RpcParseStatus.InvalidJson, NullParseError, 400);

        // §6.7 L646: [1, "a"] non-Strict gives two id-null errors. Strict gives the same bytes through InvalidItem.
        Add("6.7 non-objects, Compatible", C, """[1, "a"]""", RpcParseStatus.Success, Items(NullInvalidRequest, NullInvalidRequest));
        Add("6.7 non-objects, Permissive", P, """[1, "a"]""", RpcParseStatus.Success, Items(NullInvalidRequest, NullInvalidRequest));
        Add("6.7 non-objects, Strict", S, """[1, "a"]""", RpcParseStatus.InvalidItem, Items(NullInvalidRequest, NullInvalidRequest));

        // §6.7 L647: a one-item batch is still an array. A valid item needs an upstream answer, so it is no rejection.
        Add("6.7 one-item batch, Strict", S, """[{"jsonrpc":"2.0","id":7}]""", RpcParseStatus.InvalidItem, Items(E("7", -32600, InvalidRequest)));
        Add("6.7 one-item batch, Compatible", C, """[{"jsonrpc":"2.0","id":7}]""", RpcParseStatus.Success, Items(E("7", -32600, InvalidRequest)));
        Add("6.7 one valid item", S, """[{"jsonrpc":"2.0","id":7,"method":"m"}]""", RpcParseStatus.Success, null);

        // §6.7 L648: only valid notifications. Nothing is rejected (see the dedicated test for the frame).
        Add("6.7 only notifications", S, """[{"jsonrpc":"2.0","method":"a"},{"jsonrpc":"2.0","method":"b"}]""", RpcParseStatus.Success, null);

        // §6.7 L649: more than MaxBatchItems gives one -32005 error object.
        Add("6.7 batch too large", TwoItems, """[{"jsonrpc":"2.0","id":1,"method":"m"},{"jsonrpc":"2.0","id":2,"method":"m"},{"jsonrpc":"2.0","id":3,"method":"m"}]""", RpcParseStatus.BatchTooLarge, E("null", -32005, LimitExceeded));

        // §6.7 L650: Strict batch with invalid items. Valid request: Batch rejected. Valid notification: nothing.
        // Invalid items: their own error, with the id as exposed or null (an id-less invalid item included).
        Add(
            "6.7 strict invalid item",
            S,
            "[" +
            """{"jsonrpc":"2.0","id":1,"method":"eth_blockNumber"},""" +
            """{"jsonrpc":"2.0","method":"eth_subscription","params":["0x1"]},""" +
            """{"jsonrpc":"2.0","id":"a","method":""},""" +
            "2," +
            """{"jsonrpc":"2.0"},""" +
            """{"jsonrpc":"2.0","id":3,"method":"m","params":"x"},""" +
            "{\"jsonrpc\":\"2.0\",\"id\":4,\"method\":\"\\uD800\"}," +
            "{\"jsonrpc\":\"2.0\",\"id\":5,\"method\":\"m\",\"params\":[{\"\\uD800\":1}]}," +
            "null]",
            RpcParseStatus.InvalidItem,
            Items(
                E("1", -32600, BatchRejected),
                E("\"a\"", -32600, InvalidRequest),
                NullInvalidRequest,
                NullInvalidRequest,
                E("3", -32602, InvalidParams),
                E("4", -32602, InvalidParams),
                E("5", -32600, InvalidRequest),
                NullInvalidRequest));
        Add("6.7 same batch, Compatible keeps the valid items", C, """[{"jsonrpc":"2.0","id":1,"method":"m"},{"jsonrpc":"2.0","id":2}]""", RpcParseStatus.Success, null);
        Add("6.7 strict invalid item with duplicate ids", S, """[{"jsonrpc":"2.0","id":1,"method":"m"},{"jsonrpc":"2.0","id":1,"method":"m"},{"jsonrpc":"2.0","id":2}]""", RpcParseStatus.InvalidItem, Items(E("1", -32600, BatchRejected), E("1", -32600, BatchRejected), E("2", -32600, InvalidRequest)));

        // §20 Q2 DuplicateId: the items sharing an id get the DuplicateId error with their ids, byte for byte.
        Add(
            "Q2 duplicate id, Strict",
            S,
            "[{\"jsonrpc\":\"2.0\",\"id\":\"a\",\"method\":\"m\"},{\"jsonrpc\":\"2.0\",\"id\":\"\\u0061\",\"method\":\"m\"},{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"m\"},{\"jsonrpc\":\"2.0\",\"method\":\"n\"}]",
            RpcParseStatus.DuplicateId,
            Items(E("\"a\"", -32600, InvalidRequest), E("\"\\u0061\"", -32600, InvalidRequest), E("2", -32600, BatchRejected)));
        Add(
            "Q2 duplicate id by value, Compatible without duplicates",
            CompatibleNoDuplicates,
            """[{"jsonrpc":"2.0","id":10,"method":"m"},{"jsonrpc":"2.0","id":3,"method":"m"},{"jsonrpc":"2.0","id":1e1,"method":"m"},3]""",
            RpcParseStatus.DuplicateId,
            Items(E("10", -32600, InvalidRequest), E("3", -32600, BatchRejected), E("1e1", -32600, InvalidRequest), NullInvalidRequest));
        Add("Q2 duplicate ids allowed, Compatible", C, """[{"jsonrpc":"2.0","id":1,"method":"m"},{"jsonrpc":"2.0","id":1,"method":"m"}]""", RpcParseStatus.Success, null);

        // §20 Q2 MixedBatch: the response-shaped items fail on their own (I12), so they get their own error.
        string mixed =
            "[" +
            """{"jsonrpc":"2.0","id":1,"method":"m"},""" +
            """{"jsonrpc":"2.0","id":2,"result":"0x1"},""" +
            """{"jsonrpc":"2.0","method":"n"},""" +
            "1," +
            """{"jsonrpc":"2.0","id":3,"error":{"code":1,"message":"x"}}""" +
            "]";
        string mixedExpected = Items(E("1", -32600, BatchRejected), E("2", -32600, InvalidRequest), NullInvalidRequest, E("3", -32600, InvalidRequest));
        Add("Q2 mixed batch, Compatible", C, mixed, RpcParseStatus.MixedBatch, mixedExpected);
        Add("Q2 mixed batch, Permissive", P, mixed, RpcParseStatus.MixedBatch, mixedExpected);
        Add("Q2 mixed batch is InvalidItem in Strict", S, mixed, RpcParseStatus.InvalidItem, mixedExpected);
        Add(
            "Q2 mixed batch outranks duplicate ids",
            CompatibleNoDuplicates,
            """[{"jsonrpc":"2.0","id":1,"method":"m"},{"jsonrpc":"2.0","id":1,"method":"m"},{"jsonrpc":"2.0","id":2,"result":null}]""",
            RpcParseStatus.MixedBatch,
            Items(E("1", -32600, BatchRejected), E("1", -32600, BatchRejected), E("2", -32600, InvalidRequest)));

        // Every other payload-level status: one error object with id null (§7.1), and its §7.4 HTTP status.
        Add("payload empty", S, string.Empty, RpcParseStatus.PayloadEmpty, NullInvalidRequest, 400);
        Add("payload whitespace only", S, " \r\n\t", RpcParseStatus.PayloadEmpty, NullInvalidRequest, 400);
        AddBytes("payload bom only", C, [0xEF, 0xBB, 0xBF], RpcParseStatus.PayloadEmpty, NullInvalidRequest, 400);
        AddBytes("invalid utf-8", S, [.. ParserKit.Utf8("""{"jsonrpc":"2.0","id":1,"method":"""), 0x22, 0xFF, 0x22, 0x7D], RpcParseStatus.InvalidUtf8, NullParseError, 400);
        Add("depth exceeded", S, "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"m\",\"params\":" + Walk.WalkKit.Nest(32) + "}", RpcParseStatus.DepthExceeded, NullParseError, 400);
        Add("trailing content", C, """{"jsonrpc":"2.0","id":1,"method":"m"}x""", RpcParseStatus.TrailingContent, NullParseError, 400);
        Add("trailing content after a batch", P, """[{"jsonrpc":"2.0","id":1,"method":"m"}][]""", RpcParseStatus.TrailingContent, NullParseError, 400);
        AddBytes("bom, Strict", S, [0xEF, 0xBB, 0xBF, .. ParserKit.Utf8("""{"jsonrpc":"2.0","id":1,"method":"m"}""")], RpcParseStatus.BomNotAllowed, NullParseError, 400);
        AddBytes("bom, Compatible strips it", C, [0xEF, 0xBB, 0xBF, .. ParserKit.Utf8("""{"jsonrpc":"2.0","id":1,"method":"m"}""")], RpcParseStatus.Success, null, 0);
        Add("invalid root", S, "\"eth_call\"", RpcParseStatus.InvalidRoot, NullInvalidRequest);
        Add("payload too large", Small, """{"jsonrpc":"2.0","id":1,"method":"m","params":[1,2,3,4,5,6,7,8,9]}""", RpcParseStatus.PayloadTooLarge, E("null", -32005, LimitExceeded), 413);

        // Message level, single message: the envelope stays Success and the message carries the failure (§6.8).
        // One case per code family the request parser produces in P1; -32601 needs a registry (P2) and message-level
        // -32603 is response-side (P5).
        Add("message -32600 missing method", S, """{"jsonrpc":"2.0","id":1}""", RpcParseStatus.Success, E("1", -32600, InvalidRequest));
        Add("message -32600 missing method, string id", S, """{"jsonrpc":"2.0","id":"x\"y"}""", RpcParseStatus.Success, E("\"x\\\"y\"", -32600, InvalidRequest));
        Add("message -32600 id-less", S, """{"jsonrpc":"2.0","method":"m","x":1}""", RpcParseStatus.Success, NullInvalidRequest);
        Add("message -32602 params shape", S, """{"jsonrpc":"2.0","id":2,"method":"m","params":"0x1"}""", RpcParseStatus.Success, E("2", -32602, InvalidParams));
        Add("message -32602 duplicate key", S, """{"jsonrpc":"2.0","id":2,"method":"m","params":[{"a":1,"a":2}]}""", RpcParseStatus.Success, E("2", -32602, InvalidParams));
        Add("message -32005 key too long", S, "{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"m\",\"params\":[{\"" + new string('k', 1025) + "\":1}]}", RpcParseStatus.Success, E("3", -32005, LimitExceeded));
        Add("message -32005 id too long", S, "{\"jsonrpc\":\"2.0\",\"id\":\"" + new string('i', 200) + "\",\"method\":\"m\"}", RpcParseStatus.Success, E("null", -32005, LimitExceeded));
        Add("message -32005 arena exhausted", NoArena, "{\"jsonrpc\":\"2.0\",\"id\":4,\"method\":\"\\u0061\"}", RpcParseStatus.Success, E("4", -32005, LimitExceeded));

        // InvalidEscape: -32600 in a member name (any depth), -32602 in a value (the method included).
        Add("escape in envelope member name", S, "{\"jsonrpc\":\"2.0\",\"id\":5,\"\\uDC00\":1,\"method\":\"m\"}", RpcParseStatus.Success, E("5", -32600, InvalidRequest));
        Add("escape in nested member name", S, "{\"jsonrpc\":\"2.0\",\"id\":5,\"method\":\"m\",\"params\":[{\"\\uD800\":1}]}", RpcParseStatus.Success, E("5", -32600, InvalidRequest));
        Add("escape in method value, Strict", S, "{\"jsonrpc\":\"2.0\",\"id\":6,\"method\":\"\\uD800\"}", RpcParseStatus.Success, E("6", -32602, InvalidParams));
        Add("escape in method value, Compatible", C, "{\"jsonrpc\":\"2.0\",\"id\":6,\"method\":\"\\uD800\"}", RpcParseStatus.Success, E("6", -32602, InvalidParams));
        Add("escape in jsonrpc value", S, "{\"jsonrpc\":\"\\uDC00\",\"id\":6,\"method\":\"m\"}", RpcParseStatus.Success, E("6", -32602, InvalidParams));
        Add("escape in id value", S, "{\"jsonrpc\":\"2.0\",\"id\":\"\\uDC00\",\"method\":\"m\"}", RpcParseStatus.Success, E("null", -32602, InvalidParams));

        // Profile variants whose output differs.
        Add("missing jsonrpc, Strict", S, """{"id":1,"method":"m"}""", RpcParseStatus.Success, E("1", -32600, InvalidRequest));
        Add("missing jsonrpc, Compatible", C, """{"id":1,"method":"m"}""", RpcParseStatus.Success, null);
        Add("jsonrpc 1.0, Compatible", C, """{"jsonrpc":"1.0","id":1,"method":"m"}""", RpcParseStatus.Success, E("1", -32600, InvalidRequest));
        Add("jsonrpc 1.0, Permissive", P, """{"jsonrpc":"1.0","id":1,"method":"m"}""", RpcParseStatus.Success, null);
        Add("scalar params, Compatible", C, """{"jsonrpc":"2.0","id":1,"method":"m","params":5}""", RpcParseStatus.Success, E("1", -32602, InvalidParams));
        Add("scalar params, Permissive", P, """{"jsonrpc":"2.0","id":1,"method":"m","params":5}""", RpcParseStatus.Success, null);
        Add("unknown member, Strict", S, """{"jsonrpc":"2.0","id":1,"method":"m","x":1}""", RpcParseStatus.Success, E("1", -32600, InvalidRequest));
        Add("unknown member, Compatible", C, """{"jsonrpc":"2.0","id":1,"method":"m","x":1}""", RpcParseStatus.Success, null);
        Add("null id, Strict", S, """{"jsonrpc":"2.0","id":null,"method":"m"}""", RpcParseStatus.Success, NullInvalidRequest);
        // The id's own token failed (IdNotIntegral), so it is not exposed and the error carries id null (§7.1).
        Add("non-integral id, Strict", S, """{"jsonrpc":"2.0","id":1.5,"method":"m"}""", RpcParseStatus.Success, NullInvalidRequest);
        Add("non-integral id, Compatible", C, """{"jsonrpc":"2.0","id":1.5,"method":"m"}""", RpcParseStatus.Success, null);
        Add("non-object items, Strict", S, """[null,{"jsonrpc":"2.0","method":"n"}]""", RpcParseStatus.InvalidItem, Items(NullInvalidRequest));
        Add("non-object items keep the notification, Compatible", C, """[null,{"jsonrpc":"2.0","method":"n"}]""", RpcParseStatus.Success, null);
        Add("single valid request", S, """{"jsonrpc":"2.0","id":1,"method":"eth_blockNumber","params":[]}""", RpcParseStatus.Success, null);
        Add("single valid notification", S, """{"jsonrpc":"2.0","method":"eth_subscription"}""", RpcParseStatus.Success, null);
        return list;
    }

    private sealed record GoldenCase(string Name, RpcParserOptions Options, byte[] Payload, RpcParseStatus ParseStatus, string? Expected, int HttpStatus);
}
