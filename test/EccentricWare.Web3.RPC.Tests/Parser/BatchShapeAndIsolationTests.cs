using EccentricWare.Web3.RPC.Diagnostics;
using EccentricWare.Web3.RPC.Parsing;
using EccentricWare.Web3.RPC.Tests.Envelope;

namespace EccentricWare.Web3.RPC.Tests.Parser;

/// <summary>
/// I10 shapes (§20 DR24: <c>MixedBatch</c> needs a request-shaped and a response-shaped item), the two isolation options
/// (§20 DR23: <see cref="RpcProfile.IsolateNonObjectBatchItems"/> for the §6.5 non-object row,
/// <see cref="RpcProfile.IsolateFailingBatchItems"/> for §6.8), and the id-table refusal (§20 DR22).
/// </summary>
[TestClass]
public sealed class BatchShapeAndIsolationTests
{
    private const string Call = """{"jsonrpc":"2.0","id":1,"method":"eth_blockNumber"}""";
    private const string Result = """{"jsonrpc":"2.0","id":2,"result":"0x1"}""";
    private const string Error = """{"jsonrpc":"2.0","id":3,"error":{"code":-32000,"message":"x"}}""";
    private const string MethodAndResult = """{"jsonrpc":"2.0","id":4,"method":"a","result":1}""";

    [TestMethod]
    [DataRow("Strict", RpcParseStatus.InvalidItem)]
    [DataRow("Compatible", RpcParseStatus.Success)]
    [DataRow("Permissive", RpcParseStatus.Success)]
    public void ResponseShapedItemsOnly_AreNotMixed_AndFailOnTheirOwn(string profile, RpcParseStatus expected)
    {
        using Parsed p = ParserKit.Parse("[" + Result + "," + Error + "," + MethodAndResult + "]", ParserKit.Profile(profile));
        Assert.AreEqual(expected, p.Status);
        Assert.AreEqual(3, p.Count);

        // MissingMethod (14) outranks ForbiddenMember (33) when there is no method; with a method, I12 is all that fails.
        Assert.AreEqual(RpcMessageStatus.MissingMethod, p[0].Status);
        Assert.AreEqual(RpcMessageStatus.MissingMethod, p[1].Status);
        Assert.AreEqual(RpcMessageStatus.ForbiddenMember, p[2].Status);
        if (expected == RpcParseStatus.InvalidItem)
        {
            Assert.AreEqual(0, p.Error.MessageIndex);
        }
    }

    [TestMethod]
    [DataRow("[" + Call + "," + Result + "]", 1, "\"result\"")]
    [DataRow("[" + Result + "," + Call + "]", 0, "\"result\"")]
    [DataRow("[{\"jsonrpc\":\"2.0\",\"method\":\"n\"}," + Error + "]", 1, "\"error\"")]
    [DataRow("[" + MethodAndResult + "," + Call + "]", 0, "\"result\"")]
    public void RequestAndResponseShapedItems_AreMixed(string json, int index, string member)
    {
        foreach (string profile in new[] { "Compatible", "Permissive" })
        {
            using Parsed p = ParserKit.Parse(json, ParserKit.Profile(profile));
            p.AssertBatchStatus(RpcParseStatus.MixedBatch, index, p.OffsetOf(member), 2);
        }

        // Strict: the failing response item makes InvalidItem, which outranks MixedBatch (§6.8).
        using Parsed strict = ParserKit.Parse(json);
        Assert.AreEqual(RpcParseStatus.InvalidItem, strict.Status);
    }

    [TestMethod]
    public void ItemsWithNeitherShape_DoNotMakeABatchMixed()
    {
        // A method-less, result-less item and a non-object item are neither requests nor responses.
        using Parsed p = ParserKit.Parse("[" + Result + ",{\"jsonrpc\":\"2.0\",\"id\":5},7]", ParserKit.Compatible);
        Assert.AreEqual(RpcParseStatus.Success, p.Status);
    }

    [TestMethod]
    public void FailingObjectItem_FollowsIsolateFailingBatchItems_Only()
    {
        const string Json = "[" + Call + """,{"jsonrpc":"2.0","id":2,"method":5}]""";
        RpcParserOptions strictIsolating = ParserKit.Strict with { Profile = RpcProfile.Strict with { IsolateFailingBatchItems = true } };
        RpcParserOptions compatibleRejecting = ParserKit.Compatible with { Profile = RpcProfile.Compatible with { IsolateFailingBatchItems = false } };
        RpcParserOptions compatibleNoNonObject = ParserKit.Compatible with { Profile = RpcProfile.Compatible with { IsolateNonObjectBatchItems = false } };

        using (Parsed p = ParserKit.Parse(Json, strictIsolating))
        {
            Assert.AreEqual(RpcParseStatus.Success, p.Status);
            Assert.AreEqual(RpcMessageStatus.InvalidMethod, p[1].Status);
        }

        using (Parsed p = ParserKit.Parse(Json, compatibleRejecting))
        {
            p.AssertBatchStatus(RpcParseStatus.InvalidItem, 1, p.OffsetOf("5"), 2);
        }

        using (Parsed p = ParserKit.Parse(Json, compatibleNoNonObject))
        {
            Assert.AreEqual(RpcParseStatus.Success, p.Status, "the non-object row does not govern object items");
        }
    }

    [TestMethod]
    public void NonObjectItem_FollowsIsolateNonObjectBatchItems_Only()
    {
        const string Json = "[" + Call + ",null]";
        RpcParserOptions strictIsolatingNonObjects = ParserKit.Strict with { Profile = RpcProfile.Strict with { IsolateNonObjectBatchItems = true } };
        RpcParserOptions compatibleNoNonObject = ParserKit.Compatible with { Profile = RpcProfile.Compatible with { IsolateNonObjectBatchItems = false } };
        RpcParserOptions compatibleRejectingFailures = ParserKit.Compatible with { Profile = RpcProfile.Compatible with { IsolateFailingBatchItems = false } };

        using (Parsed p = ParserKit.Parse(Json, strictIsolatingNonObjects))
        {
            Assert.AreEqual(RpcParseStatus.Success, p.Status);
            Assert.AreEqual(RpcMessageStatus.NotAnObject, p[1].Status);
        }

        using (Parsed p = ParserKit.Parse(Json, compatibleNoNonObject))
        {
            p.AssertBatchStatus(RpcParseStatus.InvalidItem, 1, p.OffsetOf("null"), 2);
        }

        using (Parsed p = ParserKit.Parse(Json, compatibleRejectingFailures))
        {
            Assert.AreEqual(RpcParseStatus.Success, p.Status, "the §6.8 option does not govern non-object items");
        }
    }

    [TestMethod]
    public void Presets_MatchSection68()
    {
        Assert.IsFalse(RpcProfile.Strict.IsolateFailingBatchItems, "Strict: any failing item makes InvalidItem");
        Assert.IsFalse(RpcProfile.Strict.IsolateNonObjectBatchItems);
        Assert.IsTrue(RpcProfile.Compatible.IsolateFailingBatchItems);
        Assert.IsTrue(RpcProfile.Compatible.IsolateNonObjectBatchItems);
        Assert.IsTrue(RpcProfile.Permissive.IsolateFailingBatchItems);
        Assert.IsTrue(RpcProfile.Permissive.IsolateNonObjectBatchItems);
    }

    [TestMethod]
    public void IdTableRefusal_GivesResourceExhaustedWithNoEnvelope_OnEveryEntryPoint()
    {
        // Sweep the budget so some run passes ingest and is refused only the batch id table; every refusal, wherever
        // it happens, must come with a default envelope and leave nothing charged.
        byte[] payload = ParserKit.Utf8("""[{"jsonrpc":"2.0","id":1,"method":"a"},{"jsonrpc":"2.0","id":1,"method":"b"}]""");

        // The same length as one object, which needs no id table: where it ingests and the batch does not parse, the
        // refusal came from the walk.
        string single = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"a\",\"x\":\"";
        byte[] probe = ParserKit.Utf8(single + new string('p', payload.Length - single.Length - 2) + "\"}");
        Assert.HasCount(payload.Length, probe);
        foreach (Entry entry in ParserKit.AllEntries)
        {
            bool walkRefusalSeen = false;
            for (long budget = 64; budget <= 40_000; budget += budget < 1_024 ? 8 : 512)
            {
                var sink = new ParseEventSink();
                global::EccentricWare.Web3.RPC.Buffers.RpcBufferPool pool = EnvelopeTestKit.NewPool(budget: budget);
                RpcParser parser = ParserKit.Parser(pool: pool, events: ParseEventSink.Hub(sink));
                using (Parsed p = ParserKit.Parse(parser, payload, entry))
                {
                    if (p.Status != RpcParseStatus.ResourceExhausted)
                    {
                        continue;
                    }

                    Assert.AreEqual(default, p.Envelope, $"{entry} at {budget}");
                    Assert.AreEqual(1, sink.Events.Count(e => e.Id == RpcEventId.ResourceExhausted), "1006 still fires once");
                }

                using (Parsed ingestOnly = ParserKit.Parse(ParserKit.Parser(pool: EnvelopeTestKit.NewPool(budget: budget)), probe, entry))
                {
                    walkRefusalSeen |= ingestOnly.Status == RpcParseStatus.Success;
                }

                Assert.AreEqual(0, pool.OutstandingBytes, $"{entry} at {budget}");
            }

            Assert.IsTrue(walkRefusalSeen, $"{entry}: no budget reached the id-table refusal");
        }
    }
}
