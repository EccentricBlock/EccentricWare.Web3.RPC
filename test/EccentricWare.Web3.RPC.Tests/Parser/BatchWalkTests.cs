using EccentricWare.Web3.RPC.Methods;
using EccentricWare.Web3.RPC.Parsing;

namespace EccentricWare.Web3.RPC.Tests.Parser;

/// <summary>
/// Batches through the public parser: every §6.7 row, the §20 DR2 framing inputs (<c>DuplicateId</c>, <c>MixedBatch</c>),
/// the item limit, the §6.5 batch rows, precedence (§6.8) and id stripping after payload failures (§7.1).
/// </summary>
[TestClass]
public sealed class BatchWalkTests
{
    private const string Call1 = """{"jsonrpc":"2.0","id":1,"method":"eth_blockNumber"}""";
    private const string Call2 = """{"jsonrpc":"2.0","id":2,"method":"eth_chainId"}""";
    private const string Note = """{"jsonrpc":"2.0","method":"eth_subscription","params":["0x1"]}""";
    private const string BadMethod = """{"jsonrpc":"2.0","id":3,"method":5}""";

    public static IEnumerable<object[]> Profiles => [["Strict"], ["Compatible"], ["Permissive"]];

    // §6.7 row 1: [] is EmptyBatch, one error object.
    [TestMethod]
    [DynamicData(nameof(Profiles))]
    public void EmptyBatch_IsASingleErrorObject(string profile)
    {
        foreach (string json in new[] { "[]", "  [ \n ]  ", "[] x" })
        {
            using Parsed p = ParserKit.Parse(json, TestProfiles.ByName(profile));
            Assert.IsTrue(p.Envelope.IsBatch);

            // EmptyBatch (21) outranks TrailingContent (23) (§6.8).
            p.AssertSingleErrorObject(RpcParseStatus.EmptyBatch, json.IndexOf('[', StringComparison.Ordinal));
        }
    }

    // §6.7 row 2: invalid JSON in a batch is InvalidJson with no messages, even after valid items.
    [TestMethod]
    [DataRow("[" + Call1 + ",", RpcParseStatus.InvalidJson)]
    [DataRow("[" + Call1 + "," + Call2 + ",]", RpcParseStatus.InvalidJson)]
    [DataRow("[" + Call1 + "," + Call2, RpcParseStatus.InvalidJson)]
    [DataRow("[" + Call1 + "," + """{"jsonrpc":"2.0","id":9,"method":"a","params":[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[1]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]}""" + "]", RpcParseStatus.DepthExceeded)]
    public void SyntaxErrorAfterValidItems_ExposesNoMessage(string json, RpcParseStatus status)
    {
        foreach (string profile in new[] { "Strict", "Compatible", "Permissive" })
        {
            using Parsed p = ParserKit.Parse(json, TestProfiles.ByName(profile));
            Assert.AreEqual(status, p.Status);
            Assert.AreEqual(0, p.Count, "walked items are dropped: no id after a syntax error (§7.1)");
        }
    }

    // §6.7 row 3 and the §6.5 non-object row: non-object items are NotAnObject items outside Strict.
    [TestMethod]
    [DataRow("Compatible")]
    [DataRow("Permissive")]
    public void NonObjectItems_AreNotAnObjectItems_OutsideStrict(string profile)
    {
        const string Json = """[1, "a", null, true, [{"a":1,"a":2}], {"jsonrpc":"2.0","id":7,"method":"eth_chainId"}]""";
        using Parsed p = ParserKit.Parse(Json, TestProfiles.ByName(profile));
        Assert.AreEqual(RpcParseStatus.Success, p.Returned);
        Assert.AreEqual(RpcParseStatus.Success, p.Envelope.Status);
        Assert.AreEqual(6, p.Count);
        string[] items = ["1", "\"a\"", "null", "true", "[{\"a\":1,\"a\":2}]"];
        for (int i = 0; i < items.Length; i++)
        {
            RpcMessage m = p[i];
            Assert.AreEqual(RpcMessageStatus.NotAnObject, m.Status);
            Assert.AreEqual(RpcMessageKind.Invalid, m.Kind);
            Assert.AreEqual(0, m.IdRange.Length, "no id: writers answer with id null");
            Assert.AreEqual(items[i], System.Text.Encoding.UTF8.GetString(p.Envelope.Slice(m.Range)));
            Assert.AreEqual((RpcMessageStatus.NotAnObject, p.OffsetOf(items[i])), p.Envelope.GetMessageError(i));
        }

        Assert.AreEqual(RpcMessageStatus.Success, p[5].Status);
        Assert.AreEqual("7", p.Id(5));
    }

    // §6.5 non-object row, Strict: a non-object item rejects the payload, and every item stays for the per-item framing.
    [TestMethod]
    [DataRow("[null]", 0)]
    [DataRow("[" + Call1 + ", 1]", 1)]
    [DataRow("[" + Call1 + ", [" + Call2 + "]]", 1)]
    [DataRow("[" + Call1 + ", \"x\", " + Call2 + "]", 1)]
    public void NonObjectItem_InStrict_IsInvalidItem(string json, int index)
    {
        using Parsed p = ParserKit.Parse(json, TestProfiles.Strict);
        int itemStart = p.Envelope.GetMessageError(index).Offset;
        p.AssertBatchStatus(RpcParseStatus.InvalidItem, index, itemStart, p.Count);
        Assert.AreEqual(RpcMessageStatus.NotAnObject, p[index].Status);
    }

    [TestMethod]
    public void IsolateRow_IsOverridableBothWays()
    {
        const string Json = "[" + Call1 + ", 2]";
        RpcParserOptions strictIsolating = RpcParserOptions.Default with { Profile = RpcProfile.Strict with { IsolateNonObjectBatchItems = true } };
        using (Parsed p = ParserKit.Parse(Json, strictIsolating))
        {
            Assert.AreEqual(RpcParseStatus.Success, p.Status);
            Assert.AreEqual(RpcMessageStatus.NotAnObject, p[1].Status);
        }

        RpcParserOptions compatibleRejecting = TestProfiles.Compatible with { Profile = RpcProfile.Compatible with { IsolateNonObjectBatchItems = false } };
        using (Parsed p = ParserKit.Parse(Json, compatibleRejecting))
        {
            p.AssertBatchStatus(RpcParseStatus.InvalidItem, 1, p.OffsetOf("2]"), 2);
        }
    }

    // §6.7 row 4: [{…}] is a batch with one message.
    [TestMethod]
    [DynamicData(nameof(Profiles))]
    public void SingleItemBatch_IsABatchWithOneMessage(string profile)
    {
        using Parsed p = ParserKit.Parse("[" + Call1 + "]", TestProfiles.ByName(profile));
        Assert.AreEqual(RpcParseStatus.Success, p.Status);
        Assert.IsTrue(p.Envelope.IsBatch);
        Assert.AreEqual(1, p.Count);
        Assert.AreEqual(RpcMessageKind.Request, p[0].Kind);
        Assert.AreEqual("1", p.Id(0));
        Assert.AreEqual("eth_blockNumber", p.Method(0));
        Assert.AreEqual(new JsonRange(1, Call1.Length), p[0].Range);
    }

    // §6.7 row 5: only valid notifications.
    [TestMethod]
    [DynamicData(nameof(Profiles))]
    public void NotificationOnlyBatch_IsAllNotifications(string profile)
    {
        using Parsed p = ParserKit.Parse("[" + Note + "," + Note + "]", TestProfiles.ByName(profile));
        Assert.AreEqual(RpcParseStatus.Success, p.Status);
        Assert.AreEqual(2, p.Count);
        for (int i = 0; i < 2; i++)
        {
            Assert.AreEqual(RpcMessageKind.Notification, p[i].Kind);
            Assert.AreEqual(RpcMessageFlags.Notification, p[i].Flags & RpcMessageFlags.Notification);
            Assert.AreEqual(0, p.Envelope.GetIdToken(i).Length);
        }
    }

    // §6.7 row 7 and §6.8: Strict with an invalid item; other profiles keep Success and the failure on the item.
    [TestMethod]
    [DynamicData(nameof(Profiles))]
    public void InvalidItem_FailsTheEnvelopeOnlyInStrict(string profile)
    {
        const string Json = "[" + Call1 + "," + BadMethod + "," + Note + "]";
        using Parsed p = ParserKit.Parse(Json, TestProfiles.ByName(profile));
        int badOffset = p.OffsetOf("5}");
        if (profile == "Strict")
        {
            p.AssertBatchStatus(RpcParseStatus.InvalidItem, 1, badOffset, 3);
        }
        else
        {
            Assert.AreEqual(RpcParseStatus.Success, p.Status);
            Assert.AreEqual(3, p.Count);
        }

        Assert.AreEqual(RpcMessageStatus.Success, p[0].Status);
        Assert.AreEqual("1", p.Id(0), "valid requests keep their ids for 'Batch rejected'");
        Assert.AreEqual((RpcMessageStatus.InvalidMethod, badOffset), p.Envelope.GetMessageError(1));
        Assert.AreEqual("3", p.Id(1), "an invalid item's own valid id is exposed");
        Assert.AreEqual(RpcMessageKind.Notification, p[2].Kind);
    }

    [TestMethod]
    public void ItemsShareNoDuplicateState_AndDuplicatesAreFoundInsideEachItem()
    {
        // The same envelope keys in consecutive items are not duplicates; a repeat inside one item, at any depth, is.
        const string Json = "[" + Call1 + "," + Call2 + """,{"jsonrpc":"2.0","id":3,"method":"a","params":[{"x":1,"y":{"z":1,"z":2}}]}""" + "]";
        using Parsed p = ParserKit.Parse(Json, TestProfiles.Compatible);
        Assert.AreEqual(RpcParseStatus.Success, p.Status);
        Assert.AreEqual(RpcMessageStatus.Success, p[0].Status);
        Assert.AreEqual(RpcMessageStatus.Success, p[1].Status);
        Assert.AreEqual((RpcMessageStatus.DuplicateKey, p.OffsetOf("\"z\"", 1)), p.Envelope.GetMessageError(2));

        using Parsed member = ParserKit.Parse("""[{"jsonrpc":"2.0","id":1,"method":"a","method":"b"}]""", TestProfiles.Compatible);
        Assert.AreEqual(RpcMessageStatus.DuplicateMember, member[0].Status);
    }

    [TestMethod]
    public void DeferredParamsInAnItem_AreCountedWithAbsoluteOffsets()
    {
        string paramsArray = "[" + string.Join(",", Enumerable.Range(0, 17)) + "]";
        string json = "[" + Call1 + """,{"jsonrpc":"2.0","id":2,"params":""" + paramsArray + ""","method":"a"}]""";
        using Parsed p = ParserKit.Parse(json, TestProfiles.Compatible);
        Assert.AreEqual(RpcMessageFlags.DeferredExtraction, p[1].Flags & RpcMessageFlags.DeferredExtraction);
        Assert.AreEqual((RpcMessageStatus.ParamsLimitExceeded, p.OffsetOf("16]")), p.Envelope.GetMessageError(1));
        Assert.AreEqual(RpcMessageFlags.None, p[0].Flags & RpcMessageFlags.DeferredExtraction);
    }

    [TestMethod]
    public void BatchDepth_CountsTheArray()
    {
        // The root array is depth 0, so an item's params sit one level deeper than in a single message.
        string ok = "[{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"a\",\"params\":" + new string('[', 30) + new string(']', 30) + "}]";
        using (Parsed p = ParserKit.Parse(ok))
        {
            Assert.AreEqual(RpcParseStatus.Success, p.Status);
        }

        string deep = "[{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"a\",\"params\":" + new string('[', 31) + new string(']', 31) + "}]";
        using (Parsed p = ParserKit.Parse(deep))
        {
            Assert.AreEqual(RpcParseStatus.DepthExceeded, p.Status);
            Assert.AreEqual(0, p.Count);
        }
    }

    [TestMethod]
    public void BomStrippedBatch_KeepsAbsoluteOffsets()
    {
        byte[] payload = [0xEF, 0xBB, 0xBF, .. TestPayloads.Utf8("[" + Call1 + "," + BadMethod + "]")];
        using Parsed p = ParserKit.Parse(ParserKit.Parser(TestProfiles.Compatible), payload);
        Assert.AreEqual(RpcEnvelopeFlags.BomStripped, p.Envelope.Flags & RpcEnvelopeFlags.BomStripped);
        Assert.AreEqual(new JsonRange(4, Call1.Length), p[0].Range);
        Assert.AreEqual((RpcMessageStatus.InvalidMethod, p.OffsetOf("5}")), p.Envelope.GetMessageError(1));
    }

    [TestMethod]
    public void EveryMessage_IsUnlistedWithTheEmptyRegistry()
    {
        const string Json = "[" + Call1 + "," + BadMethod + ",1," + Note + """,{"id":4},{"jsonrpc":"2.0","id":5,"result":1}]""";
        foreach (string profile in new[] { "Strict", "Compatible", "Permissive" })
        {
            using Parsed p = ParserKit.Parse(Json, TestProfiles.ByName(profile));
            Assert.AreEqual(6, p.Count);
            for (int i = 0; i < p.Count; i++)
            {
                Assert.AreEqual(RpcMethodFlags.Unlisted, p[i].MethodFlags, $"message {i}");
                Assert.AreEqual(RpcMethodId.None, p[i].MethodId);
            }
        }
    }
}
