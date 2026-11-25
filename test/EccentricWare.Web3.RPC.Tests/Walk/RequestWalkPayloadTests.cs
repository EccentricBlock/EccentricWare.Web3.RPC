using EccentricWare.Web3.RPC.Methods;
using EccentricWare.Web3.RPC.Parsing;
using EccentricWare.Web3.RPC.Tests.Envelope;

namespace EccentricWare.Web3.RPC.Tests.Walk;

/// <summary>
/// Payload-level outcomes: BOM and trailing content per profile, empty bodies, roots, syntax errors with absolute
/// offsets, no ids after syntax errors (§7.1), status precedence (§6.8) and the batch root's fail-closed marker.
/// </summary>
[TestClass]
public sealed class RequestWalkPayloadTests
{
    private const string Request = """{"jsonrpc":"2.0","id":"req-1","method":"eth_call","params":[]}""";

    [TestMethod]
    [DataRow("Strict")]
    [DataRow("Compatible")]
    [DataRow("Permissive")]
    public void TrailingContent_IsRejectedInEveryProfile(string profile)
    {
        foreach (string tail in new[] { "x", "{}", Request, "\0", ",", "]" })
        {
            using WalkResult r = WalkKit.Walk(Request + "\n" + tail, WalkKit.Profile(profile));
            r.AssertPayloadFailure(RpcParseStatus.TrailingContent, Request.Length + 1);
        }
    }

    [TestMethod]
    [DataRow("Strict")]
    [DataRow("Compatible")]
    [DataRow("Permissive")]
    public void BomOnlyBody_IsPayloadEmptyInEveryProfile(string profile)
    {
        // PayloadEmpty (1) outranks BomNotAllowed (10), §6.8.
        using WalkResult bomOnly = WalkKit.Walk([0xEF, 0xBB, 0xBF], WalkKit.Profile(profile));
        bomOnly.AssertPayloadFailure(RpcParseStatus.PayloadEmpty, 0);
        using WalkResult bomSpace = WalkKit.Walk([0xEF, 0xBB, 0xBF, (byte)' ', (byte)'\n'], WalkKit.Profile(profile));
        bomSpace.AssertPayloadFailure(RpcParseStatus.PayloadEmpty, 0);
    }

    [TestMethod]
    [DataRow("Strict")]
    [DataRow("Compatible")]
    public void BomTwice_TheSecondIsInvalidJson(string profile)
    {
        byte[] payload = [0xEF, 0xBB, 0xBF, 0xEF, 0xBB, 0xBF, .. WalkKit.Utf8(Request)];
        using WalkResult r = WalkKit.Walk(payload, WalkKit.Profile(profile));
        r.AssertPayloadFailure(profile == "Strict" ? RpcParseStatus.BomNotAllowed : RpcParseStatus.InvalidJson, profile == "Strict" ? 0 : 3);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow(" ")]
    [DataRow(" \t\r\n ")]
    public void EmptyOrWhitespaceBody_IsPayloadEmpty(string json)
    {
        using WalkResult r = WalkKit.Walk(json);
        r.AssertPayloadFailure(RpcParseStatus.PayloadEmpty, 0);
    }

    [TestMethod]
    [DataRow("\"eth_call\"")]
    [DataRow("1")]
    [DataRow("true")]
    [DataRow("null")]
    [DataRow("  -0.5e1 x")]
    public void ScalarRoot_IsInvalidRoot(string json)
    {
        using WalkResult r = WalkKit.Walk(json);
        r.AssertPayloadFailure(RpcParseStatus.InvalidRoot, json.Length - json.TrimStart().Length);
        Assert.AreEqual(RequestWalkOutcome.Completed, r.Outcome);
    }

    [TestMethod]
    [DataRow("[]")]
    [DataRow(" [" + Request + "]")]
    [DataRow("[1,\"a\"]")]
    [DataRow("[{\"id\":{\"method\":\"eth_call\"},\"method\":\"eth_sendRawTransaction\",\"params\":[\"0x02\"]}]")]
    public void BatchRoot_FailsClosedUntilTheBatchWalkLands(string json)
    {
        // shortcut: batch roots are refused until walk-batch-events; this test changes with it.
        using WalkResult r = WalkKit.Walk(json, WalkKit.Permissive);
        Assert.AreEqual(RequestWalkOutcome.BatchRootNotSupported, r.Outcome);
        Assert.IsTrue(r.Envelope.IsBatch);
        r.AssertPayloadFailure(RpcParseStatus.InvalidRoot, json.IndexOf('[', StringComparison.Ordinal));
    }

    [TestMethod]
    [DataRow("[{\"jsonrpc\":\"2.0\"", RpcParseStatus.InvalidJson)]
    [DataRow("[1,]", RpcParseStatus.InvalidJson)]
    [DataRow("[1] x", RpcParseStatus.TrailingContent)]
    public void BatchRoot_StillGetsItsSyntaxStatus(string json, RpcParseStatus status)
    {
        using WalkResult r = WalkKit.Walk(json, WalkKit.Permissive);
        Assert.AreEqual(RequestWalkOutcome.BatchRootNotSupported, r.Outcome);
        int offset = status == RpcParseStatus.TrailingContent ? json.IndexOf('x', StringComparison.Ordinal)
            : json.EndsWith(']') ? json.Length - 1 : json.Length;
        r.AssertPayloadFailure(status, offset);
    }

    [TestMethod]
    public void BatchRoot_TooDeepIsDepthExceeded()
    {
        using WalkResult r = WalkKit.Walk(WalkKit.Nest(33));
        r.AssertPayloadFailure(RpcParseStatus.DepthExceeded, 32);
    }

    [TestMethod]
    public void SyntaxErrors_ExposeNoMessageAndNoId()
    {
        byte[] badUtf8 = [.. WalkKit.Utf8("{\"jsonrpc\":\"2.0\",\"id\":7,\"method\":\"a\",\"params\":[\""), 0xFF, .. WalkKit.Utf8("\"]}")];
        (byte[] Payload, RpcParseStatus Status)[] vectors =
        [
            (badUtf8, RpcParseStatus.InvalidUtf8),
            (WalkKit.Utf8("""{"jsonrpc":"2.0","id":7,"method":"a","params":[1,}"""), RpcParseStatus.InvalidJson),
            (WalkKit.Utf8("""{"jsonrpc":"2.0","id":7,"method":"a","params":[1"""), RpcParseStatus.InvalidJson),
            (WalkKit.Utf8("{\"jsonrpc\":\"2.0\",\"id\":7,\"method\":\"a\",\"params\":" + WalkKit.Nest(40) + "}"), RpcParseStatus.DepthExceeded),
            (WalkKit.Utf8("""{"jsonrpc":"2.0","id":7,"method":"a"} 7"""), RpcParseStatus.TrailingContent),
            ([0xEF, 0xBB, 0xBF, .. WalkKit.Utf8("""{"jsonrpc":"2.0","id":7,"method":"a"}""")], RpcParseStatus.BomNotAllowed),
        ];

        foreach ((byte[] payload, RpcParseStatus status) in vectors)
        {
            foreach (RpcParserOptions options in new[] { WalkKit.Strict, WalkKit.Compatible, WalkKit.Permissive })
            {
                if (status == RpcParseStatus.BomNotAllowed && options != WalkKit.Strict)
                {
                    continue;
                }

                using WalkResult r = WalkKit.Walk(payload, options);
                Assert.AreEqual(status, r.Envelope.Status);
                Assert.AreEqual(0, r.Envelope.Count, $"{status}: no message, so no id (§7.1)");
                Assert.AreEqual(-1, r.Error.MessageIndex);
            }
        }
    }

    [TestMethod]
    public void InvalidJsonOffsets_AreAbsoluteAfterABomAndLeadingWhitespace()
    {
        byte[] payload = [0xEF, 0xBB, 0xBF, .. WalkKit.Utf8("""  {"jsonrpc":"2.0","id":1,"method":"a","params":[01]}""")];
        using WalkResult r = WalkKit.Walk(payload, WalkKit.Compatible);
        r.AssertPayloadFailure(RpcParseStatus.InvalidJson, WalkKit.OffsetOf(payload, "01") + 1);
    }

    [TestMethod]
    public void Precedence_TheLowestStatusWinsAsDefectsAreRemovedOneByOne()
    {
        (string Json, RpcMessageStatus Expected, string At)[] steps =
        [
            ("{\"\\uDC00\":1,\"Method\":2,\"x\":3,\"id\":null,\"method\":\"a b\",\"params\":5,\"result\":1}", RpcMessageStatus.InvalidEscape, "\"\\uDC00\""),
            ("""{"Method":2,"x":3,"id":null,"method":"a b","params":5,"result":1}""", RpcMessageStatus.FoldedMemberName, "\"Method\""),
            ("""{"x":3,"id":null,"method":"a b","params":5,"result":1}""", RpcMessageStatus.UnknownMember, "\"x\""),
            ("""{"id":null,"method":"a b","params":5,"result":1}""", RpcMessageStatus.MissingJsonRpc, "{"),
            ("""{"jsonrpc":"1","id":null,"method":"a b","params":5,"result":1}""", RpcMessageStatus.InvalidJsonRpc, "\"1\""),
            ("""{"jsonrpc":"2.0","id":null,"method":"a b","params":5,"result":1}""", RpcMessageStatus.NullId, "null"),
            ("""{"jsonrpc":"2.0","id":1,"method":"a b","params":5,"result":1}""", RpcMessageStatus.MethodNotAscii, "\"a b\""),
            ("""{"jsonrpc":"2.0","id":1,"method":"ab","params":5,"result":1}""", RpcMessageStatus.InvalidParamsShape, "5"),
            ("""{"jsonrpc":"2.0","id":1,"method":"ab","params":[],"result":1}""", RpcMessageStatus.ForbiddenMember, "\"result\""),
            ("""{"jsonrpc":"2.0","id":1,"method":"ab","params":[]}""", RpcMessageStatus.Success, string.Empty),
        ];

        foreach ((string json, RpcMessageStatus expected, string at) in steps)
        {
            using WalkResult r = WalkKit.Walk(json);
            if (expected == RpcMessageStatus.Success)
            {
                r.AssertSuccess();
                continue;
            }

            r.AssertMessage(expected, at);
        }
    }

    [TestMethod]
    public void Precedence_EqualStatusesReportTheEarliestOffset()
    {
        using WalkResult r = WalkKit.Walk("""{"jsonrpc":"2.0","id":1,"method":"m","params":[{"a":1,"a":2},{"b":1,"b":2}]}""");
        r.AssertMessage(RpcMessageStatus.DuplicateKey, "\"a\"", 1);
    }

    [TestMethod]
    public void Precedence_PayloadFailuresOutrankEveryMessageDefect()
    {
        using (WalkResult syntax = WalkKit.Walk("""{"Method":1,"id":{},"params":5"""))
        {
            syntax.AssertPayloadFailure(RpcParseStatus.InvalidJson, syntax.Payload.Length);
        }

        using WalkResult trailing = WalkKit.Walk("""{"Method":1,"id":{}} x""");
        trailing.AssertPayloadFailure(RpcParseStatus.TrailingContent, trailing.OffsetOf("x"));
    }

    [TestMethod]
    public void BorrowedPayload_WalksInPlace()
    {
        using WalkResult r = WalkKit.Walk(Request, borrowed: true);
        r.AssertSuccess();
        Assert.IsTrue(r.Envelope.Flags.HasFlag(RpcEnvelopeFlags.Borrowed));
        Assert.AreEqual("\"req-1\"", r.Id);
    }

    [TestMethod]
    public void ValidRequest_PopulatesEveryMessageMember()
    {
        using WalkResult r = WalkKit.Walk(" " + Request);
        RpcMessage m = r.Message;
        Assert.AreEqual(new JsonRange(1, Request.Length), m.Range);
        Assert.AreEqual("eth_call", r.Method);
        Assert.AreEqual("\"req-1\"", r.Id);
        Assert.AreEqual("[]", r.Text(m.ValueRange));
        Assert.AreEqual(RpcMessageKind.Request, m.Kind);
        Assert.AreEqual(RpcIdKind.String, m.IdKind);
        Assert.AreEqual(RpcValueKind.Params, m.ValueKind);
        Assert.AreEqual(RpcParamsShape.Array, m.ParamsShape);
        Assert.AreEqual(RpcMessageFlags.OpaqueParams, m.Flags);
        Assert.AreEqual(RpcMethodFlags.Unlisted, m.MethodFlags);
        Assert.AreEqual(RpcMethodId.None, m.MethodId);
        Assert.AreEqual(RpcIntent.Unknown, m.Intent);
        Assert.AreEqual(RpcCost.High, m.Cost);
        Assert.AreEqual(RpcRiskLevel.High, m.RiskLevel);
        Assert.AreEqual(0, m.FieldCount);
        Assert.AreEqual(0UL, m.FieldPresence);
        Assert.AreEqual(0, m.ErrorCode);
        Assert.IsFalse(r.Envelope.TryGetIdInt64(0, out _));
    }

    [TestMethod]
    public void WalkLeavesNoRentedStorageAndTheBudgetReturnsToZero()
    {
        var pool = EnvelopeTestKit.NewPool();
        string keys = string.Join(",", Enumerable.Range(0, 60).Select(i => $"\"{new string('k', 200)}{i}\":0"));
        using (WalkResult r = WalkKit.Walk("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"\\u0061\",\"params\":[{" + keys + "}]}", WalkKit.Compatible, pool))
        {
            r.AssertSuccess();
            Assert.IsGreaterThan(0L, pool.OutstandingBytes, "payload and arena are held until disposal");
        }

        Assert.AreEqual(0, pool.OutstandingBytes);
    }
}
