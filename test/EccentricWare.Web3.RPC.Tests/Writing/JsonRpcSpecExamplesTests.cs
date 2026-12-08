using System.Text;
using EccentricWare.Web3.RPC.Methods;
using EccentricWare.Web3.RPC.Parsing;
using EccentricWare.Web3.RPC.Tests.Parser;
using EccentricWare.Web3.RPC.Writing;
using static EccentricWare.Web3.RPC.Tests.Writing.RejectionKit;

namespace EccentricWare.Web3.RPC.Tests.Writing;

/// <summary>
/// §17.1 "JSON-RPC 2.0 examples": the request examples of the JSON-RPC 2.0 specification, section 7
/// (https://www.jsonrpc.org/specification), copied with their whitespace, parsed through every entry point and answered
/// with <see cref="RpcErrorWriter.TryWriteRejection"/>. Where the specification answers -32700 or -32600, the codec
/// writes the same code and <c>id</c>. Four differences are deliberate: the <c>foobar</c> call with id "1" is forwarded,
/// because -32601 needs the method registry (P2, §7.4); a Strict batch with an invalid item is rejected whole (§6.7);
/// a Compatible or Permissive batch with valid items is forwarded, with the invalid items answered when the response is
/// merged (P5, §11.5); and the parse context is EVM, whose methods take positional params only (F11), so by-name
/// params are rejected in Strict with -32602 and accepted unextracted, with <c>ParamsNotExtracted</c>, otherwise (§6.5
/// object-params row).
/// </summary>
[TestClass]
public sealed class JsonRpcSpecExamplesTests
{
    private const string MixedBatch = """
        [
                {"jsonrpc": "2.0", "method": "sum", "params": [1,2,4], "id": "1"},
                {"jsonrpc": "2.0", "method": "notify_hello", "params": [7]},
                {"jsonrpc": "2.0", "method": "subtract", "params": [42,23], "id": "2"},
                {"foo": "boo"},
                {"jsonrpc": "2.0", "method": "foo.get", "params": {"name": "myself"}, "id": "5"},
                {"jsonrpc": "2.0", "method": "get_data", "id": "9"}
            ]
        """;

    private static readonly string NullInvalidRequest = E("null", -32600, "Invalid Request");
    private static readonly string NullParseError = E("null", -32700, "Parse error");

    [TestMethod]
    [DataRow("""{"jsonrpc": "2.0", "method": "subtract", "params": [42, 23], "id": 1}""", "subtract", "1", RpcParamsShape.Array)]
    [DataRow("""{"jsonrpc": "2.0", "method": "subtract", "params": [23, 42], "id": 2}""", "subtract", "2", RpcParamsShape.Array)]
    [DataRow("""{"jsonrpc": "2.0", "method": "foobar", "id": "1"}""", "foobar", "\"1\"", RpcParamsShape.Absent)]
    public void Calls_AreValidRequests_AndNotRejected(string json, string method, string id, RpcParamsShape shape)
    {
        // The "non-existent method" example (foobar) is a valid request; -32601 needs the registry (P2), and an
        // unlisted method is flagged, not rejected.
        foreach ((string _, RpcParser parser) in Parsers())
        {
            foreach (Entry entry in ParserKit.AllEntries)
            {
                using Parsed parsed = ParserKit.Parse(parser, TestPayloads.Utf8(json), entry);
                Assert.AreEqual(RpcParseStatus.Success, parsed.Status, $"{json} via {entry}");
                Assert.IsFalse(parsed.Envelope.IsBatch);
                Assert.AreEqual(1, parsed.Count);
                Assert.AreEqual(RpcMessageStatus.Success, parsed[0].Status);
                Assert.AreEqual(RpcMessageKind.Request, parsed[0].Kind);
                Assert.AreEqual(method, parsed.Method(0));
                Assert.AreEqual(id, parsed.Id(0));
                Assert.AreEqual(shape, parsed[0].ParamsShape);
                Assert.AreEqual(RpcMethodFlags.Unlisted, parsed[0].MethodFlags, "empty registry in P1");
                Assert.AreEqual(new Rejection(RpcWriteStatus.Success, string.Empty, false, 0), Write(parsed));
            }
        }
    }

    [TestMethod]
    [DataRow("""{"jsonrpc": "2.0", "method": "subtract", "params": {"subtrahend": 23, "minuend": 42}, "id": 3}""", "3")]
    [DataRow("""{"jsonrpc": "2.0", "method": "subtract", "params": {"minuend": 42, "subtrahend": 23}, "id": 4}""", "4")]
    public void NamedParams_UnderEvm_AreRejectedInStrict_AndFlaggedOtherwise(string json, string id)
    {
        foreach ((string profile, RpcParser parser) in Parsers())
        {
            foreach (Entry entry in ParserKit.AllEntries)
            {
                using Parsed parsed = ParserKit.Parse(parser, TestPayloads.Utf8(json), entry);
                string context = $"{profile} via {entry}";
                Assert.AreEqual(RpcParseStatus.Success, parsed.Status, context);
                if (profile == "Strict")
                {
                    Assert.AreEqual(RpcMessageStatus.InvalidParamsShape, parsed[0].Status, context);
                    Assert.AreEqual(string.Empty, parsed.Method(0), "a failed message exposes no method");
                    Assert.AreEqual(id, parsed.Id(0), "its valid id is still exposed (§7.1)");
                    Rejection rejection = Write(parsed);
                    WriterAssert.Golden(E(id, -32602, "Invalid params"), Encoding.UTF8.GetBytes(rejection.Body));
                    AssertConsistent(parsed, rejection, context);
                    continue;
                }

                Assert.AreEqual(RpcMessageStatus.Success, parsed[0].Status, context);
                Assert.AreEqual("subtract", parsed.Method(0));
                Assert.AreEqual(RpcParamsShape.Object, parsed[0].ParamsShape);
                Assert.AreEqual(RpcMessageFlags.ParamsNotExtracted, parsed[0].Flags & RpcMessageFlags.ParamsNotExtracted);
                Assert.AreEqual(new Rejection(RpcWriteStatus.Success, string.Empty, false, 0), Write(parsed));
            }
        }
    }

    [TestMethod]
    [DataRow("""{"jsonrpc": "2.0", "method": "update", "params": [1,2,3,4,5]}""", "update", RpcParamsShape.Array)]
    [DataRow("""{"jsonrpc": "2.0", "method": "foobar"}""", "foobar", RpcParamsShape.Absent)]
    public void Notifications_AreValid_AndNeverAnswered(string json, string method, RpcParamsShape shape)
    {
        foreach ((string _, RpcParser parser) in Parsers())
        {
            foreach (Entry entry in ParserKit.AllEntries)
            {
                using Parsed parsed = ParserKit.Parse(parser, TestPayloads.Utf8(json), entry);
                Assert.AreEqual(RpcParseStatus.Success, parsed.Status);
                Assert.AreEqual(RpcMessageKind.Notification, parsed[0].Kind);
                Assert.AreEqual(RpcMessageStatus.Success, parsed[0].Status);
                Assert.AreEqual(method, parsed.Method(0));
                Assert.AreEqual(shape, parsed[0].ParamsShape);
                Assert.IsTrue(parsed.Envelope.GetIdToken(0).IsEmpty, "a notification has no id");
                Assert.AreEqual(new Rejection(RpcWriteStatus.Success, string.Empty, false, 0), Write(parsed));
            }
        }
    }

    [TestMethod]
    public void InvalidJson_GivesParseErrorWithNullId()
    {
        const string Json = """{"jsonrpc": "2.0", "method": "foobar, "params": "bar", "baz]""";
        AssertEveryProfile(Json, RpcParseStatus.InvalidJson, NullParseError, 400);
    }

    [TestMethod]
    public void InvalidRequestObject_GivesInvalidRequestWithNullId()
    {
        // The specification's answer: -32600 with id null (the request has no id).
        const string Json = """{"jsonrpc": "2.0", "method": 1, "params": "bar"}""";
        foreach ((string profile, RpcParser parser) in Parsers())
        {
            foreach (Entry entry in ParserKit.AllEntries)
            {
                using Parsed parsed = ParserKit.Parse(parser, TestPayloads.Utf8(Json), entry);
                Assert.AreEqual(RpcParseStatus.Success, parsed.Status, "§6.8: a single message carries its own failure");
                Assert.AreNotEqual(RpcMessageStatus.Success, parsed[0].Status, $"{profile} via {entry}");
                Rejection rejection = Write(parsed);
                Assert.IsTrue(rejection.Rejected);
                WriterAssert.Golden(NullInvalidRequest, Encoding.UTF8.GetBytes(rejection.Body));
                AssertConsistent(parsed, rejection, $"{profile} via {entry}");
            }
        }
    }

    [TestMethod]
    public void BatchWithInvalidJson_GivesOneParseError()
    {
        const string Json = """
            [
              {"jsonrpc": "2.0", "method": "sum", "params": [1,2,4], "id": "1"},
              {"jsonrpc": "2.0", "method"
            ]
            """;
        AssertEveryProfile(Json, RpcParseStatus.InvalidJson, NullParseError, 400);
    }

    [TestMethod]
    public void EmptyArray_GivesOneInvalidRequest() => AssertEveryProfile("[]", RpcParseStatus.EmptyBatch, NullInvalidRequest, 200);

    [TestMethod]
    [DataRow("[1]", 1)]
    [DataRow("[1,2,3]", 3)]
    public void InvalidBatch_GivesOneInvalidRequestPerItem(string json, int items)
    {
        string expected = "[" + string.Join(",", Enumerable.Repeat(NullInvalidRequest, items)) + "]";
        foreach ((string profile, RpcParser parser) in Parsers())
        {
            foreach (Entry entry in ParserKit.AllEntries)
            {
                using Parsed parsed = ParserKit.Parse(parser, TestPayloads.Utf8(json), entry);
                Assert.AreEqual(profile == "Strict" ? RpcParseStatus.InvalidItem : RpcParseStatus.Success, parsed.Status, $"{profile} via {entry}");
                Assert.AreEqual(items, parsed.Count);
                Rejection rejection = Write(parsed);
                Assert.AreEqual(200, rejection.HttpStatus);
                WriterAssert.Golden(expected, Encoding.UTF8.GetBytes(rejection.Body));
                AssertConsistent(parsed, rejection, $"{profile} via {entry}");
            }
        }
    }

    [TestMethod]
    public void MixedBatch_Strict_RejectsTheWholeBatchPerSection67()
    {
        string expected = "[" +
            E("\"1\"", -32600, "Batch rejected") + "," +
            E("\"2\"", -32600, "Batch rejected") + "," +
            NullInvalidRequest + "," +
            E("\"5\"", -32602, "Invalid params") + "," +
            E("\"9\"", -32600, "Batch rejected") + "]";
        RpcParser parser = ParserKit.Parser(TestProfiles.Strict);
        foreach (Entry entry in ParserKit.AllEntries)
        {
            using Parsed parsed = ParserKit.Parse(parser, TestPayloads.Utf8(MixedBatch), entry);
            Assert.AreEqual(RpcParseStatus.InvalidItem, parsed.Status);
            Assert.AreEqual(3, parsed.Error.MessageIndex, "the {\"foo\": \"boo\"} item");
            Assert.AreEqual(RpcMessageStatus.InvalidParamsShape, parsed[4].Status, "foo.get's by-name params under EVM (§6.5 object-params row)");
            Rejection rejection = Write(parsed);
            Assert.AreEqual(200, rejection.HttpStatus);
            WriterAssert.Golden(expected, Encoding.UTF8.GetBytes(rejection.Body));
            AssertConsistent(parsed, rejection, $"Strict via {entry}");
        }
    }

    [TestMethod]
    [DataRow("Compatible")]
    [DataRow("Permissive")]
    public void MixedBatch_NonStrict_KeepsTheValidItems(string profile)
    {
        RpcParser parser = ParserKit.Parser(TestProfiles.ByName(profile));
        foreach (Entry entry in ParserKit.AllEntries)
        {
            using Parsed parsed = ParserKit.Parse(parser, TestPayloads.Utf8(MixedBatch), entry);
            Assert.AreEqual(RpcParseStatus.Success, parsed.Status);
            Assert.AreEqual(6, parsed.Count);
            string[] ids = ["\"1\"", string.Empty, "\"2\"", string.Empty, "\"5\"", "\"9\""];
            RpcMessageKind[] kinds = [RpcMessageKind.Request, RpcMessageKind.Notification, RpcMessageKind.Request, RpcMessageKind.Invalid, RpcMessageKind.Request, RpcMessageKind.Request];
            for (int i = 0; i < 6; i++)
            {
                Assert.AreEqual(kinds[i], parsed[i].Kind, $"item {i} via {entry}");
                Assert.AreEqual(i == 3, parsed[i].Status != RpcMessageStatus.Success, $"item {i} via {entry}");
                Assert.AreEqual(ids[i], parsed.Id(i), $"item {i} via {entry}");
            }

            Assert.AreEqual(-32600, RpcErrorMapping.GetCode(parsed[3].Status, inMemberName: false), "{\"foo\": \"boo\"} is an invalid request");
            Assert.AreEqual(RpcMessageFlags.ParamsNotExtracted, parsed[4].Flags & RpcMessageFlags.ParamsNotExtracted, "foo.get's by-name params are accepted unextracted");
            Assert.AreEqual(new Rejection(RpcWriteStatus.Success, string.Empty, false, 0), Write(parsed), "valid items survive and are forwarded");
        }
    }

    [TestMethod]
    public void AllNotificationBatch_IsValid_AndHasNoResponse()
    {
        const string Json = """
            [
                    {"jsonrpc": "2.0", "method": "notify_sum", "params": [1,2,4]},
                    {"jsonrpc": "2.0", "method": "notify_hello", "params": [7]}
                ]
            """;
        foreach ((string _, RpcParser parser) in Parsers())
        {
            foreach (Entry entry in ParserKit.AllEntries)
            {
                using Parsed parsed = ParserKit.Parse(parser, TestPayloads.Utf8(Json), entry);
                Assert.AreEqual(RpcParseStatus.Success, parsed.Status);
                Assert.AreEqual(2, parsed.Count);
                Assert.AreEqual(RpcMessageKind.Notification, parsed[0].Kind);
                Assert.AreEqual(RpcMessageKind.Notification, parsed[1].Kind);
                Assert.AreEqual(new Rejection(RpcWriteStatus.Success, string.Empty, false, 0), Write(parsed));
            }
        }
    }

    private static IEnumerable<(string Profile, RpcParser Parser)> Parsers() =>
        [("Strict", ParserKit.Parser(TestProfiles.Strict)), ("Compatible", ParserKit.Parser(TestProfiles.Compatible)), ("Permissive", ParserKit.Parser(TestProfiles.Permissive))];

    private static void AssertEveryProfile(string json, RpcParseStatus status, string expected, int httpStatus)
    {
        foreach ((string profile, RpcParser parser) in Parsers())
        {
            foreach (Entry entry in ParserKit.AllEntries)
            {
                using Parsed parsed = ParserKit.Parse(parser, TestPayloads.Utf8(json), entry);
                Assert.AreEqual(status, parsed.Status, $"{profile} via {entry}");
                Assert.AreEqual(0, parsed.Count, "a payload-level failure exposes no message and no id (§7.1)");
                Rejection rejection = Write(parsed);
                Assert.IsTrue(rejection.Rejected);
                Assert.AreEqual(httpStatus, rejection.HttpStatus);
                WriterAssert.Golden(expected, Encoding.UTF8.GetBytes(rejection.Body));
                AssertConsistent(parsed, rejection, $"{profile} via {entry}");
            }
        }
    }
}
