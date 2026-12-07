using EccentricWare.Web3.RPC.Methods;
using EccentricWare.Web3.RPC.Parsing;

namespace EccentricWare.Web3.RPC.Tests.Walk;

/// <summary>
/// §6.5 envelope-level rows (leading BOM to object params, notifications, null and non-integral ids, plus the §6.1
/// opaque fold duplicate rule) for each preset, and each row's override. Method-level rows (method folding, param
/// counts, validated objects and values, grammar, typed data, 0X prefix) and the batch rows belong to later packages. A
/// row that rejects leaves a failed message, which exposes no method and no params (§20 DR17).
/// </summary>
[TestClass]
public sealed class RequestWalkProfileTests
{
    [TestMethod]
    [DataRow("Strict", RpcParseStatus.BomNotAllowed)]
    [DataRow("Compatible", RpcParseStatus.Success)]
    [DataRow("Permissive", RpcParseStatus.Success)]
    public void LeadingBom_ProfileRow(string profile, RpcParseStatus expected)
    {
        byte[] payload = [0xEF, 0xBB, 0xBF, .. TestPayloads.Utf8("""{"jsonrpc":"2.0","id":5,"method":"eth_call"}""")];
        using WalkResult r = WalkKit.Walk(payload, TestProfiles.ByName(profile));
        if (expected != RpcParseStatus.Success)
        {
            r.AssertPayloadFailure(expected, 0);
            return;
        }

        r.AssertSuccess();
        Assert.IsTrue(r.Envelope.Flags.HasFlag(RpcEnvelopeFlags.BomStripped));
        Assert.AreEqual(new JsonRange(3, payload.Length - 3), r.Message.Range, "Offsets stay absolute after stripping.");
        Assert.AreEqual("5", r.Id);
    }

    [TestMethod]
    [DataRow("Strict", RpcMessageStatus.MissingJsonRpc)]
    [DataRow("Compatible", RpcMessageStatus.Success)]
    [DataRow("Permissive", RpcMessageStatus.Success)]
    public void JsonRpcMissing_ProfileRow(string profile, RpcMessageStatus expected) =>
        AssertRow("""{"id":1,"method":"eth_call"}""", profile, expected, RpcMessageFlags.JsonRpcMissing, offset: 0);

    [TestMethod]
    [DataRow("Strict", "\"1.0\"", RpcMessageStatus.InvalidJsonRpc)]
    [DataRow("Compatible", "\"1.0\"", RpcMessageStatus.InvalidJsonRpc)]
    [DataRow("Permissive", "\"1.0\"", RpcMessageStatus.Success)]
    [DataRow("Strict", "2.0", RpcMessageStatus.InvalidJsonRpc)]
    [DataRow("Compatible", "null", RpcMessageStatus.InvalidJsonRpc)]
    [DataRow("Permissive", "{\"v\":2}", RpcMessageStatus.Success)]
    [DataRow("Compatible", "\"2.0 \"", RpcMessageStatus.InvalidJsonRpc)]
    public void JsonRpcNotTwoPointZero_ProfileRow(string profile, string value, RpcMessageStatus expected)
    {
        string json = "{\"jsonrpc\":" + value + ",\"id\":1,\"method\":\"eth_call\"}";
        AssertRow(json, profile, expected, RpcMessageFlags.JsonRpcInvalid, offset: TestPayloads.OffsetOf(TestPayloads.Utf8(json), value));
    }

    [TestMethod]
    public void JsonRpcEscaped_ComparesAfterUnescaping()
    {
        using WalkResult r = WalkKit.Walk("{\"jsonrpc\":\"2\\u002e0\",\"id\":1,\"method\":\"eth_call\"}");
        r.AssertSuccess();
        Assert.AreEqual(RpcMessageFlags.None, r.Flags & RpcMessageFlags.JsonRpcInvalid);
    }

    [TestMethod]
    [DataRow("Strict", RpcMessageStatus.UnknownMember)]
    [DataRow("Compatible", RpcMessageStatus.Success)]
    [DataRow("Permissive", RpcMessageStatus.Success)]
    public void UnknownEnvelopeMember_ProfileRow(string profile, RpcMessageStatus expected)
    {
        const string Json = """{"jsonrpc":"2.0","id":1,"method":"eth_call","extra":{"method":"eth_sendRawTransaction"}}""";
        AssertRow(Json, profile, expected, RpcMessageFlags.UnknownMembers, offset: TestPayloads.OffsetOf(TestPayloads.Utf8(Json), "\"extra\""));
        using WalkResult r = WalkKit.Walk(Json, TestProfiles.ByName(profile));
        Assert.AreEqual(expected == RpcMessageStatus.Success ? "eth_call" : string.Empty, r.Method, "An unknown member's contents never reach the envelope.");
        Assert.AreNotEqual(RpcMessageFlags.None, RpcFlagSets.RawForwardingUnsafe() & RpcMessageFlags.UnknownMembers);
    }

    [TestMethod]
    [DataRow("Strict", RpcMessageStatus.MethodEscaped)]
    [DataRow("Compatible", RpcMessageStatus.Success)]
    [DataRow("Permissive", RpcMessageStatus.Success)]
    public void EscapedMethod_IsUnescapedIntoTheArena(string profile, RpcMessageStatus expected)
    {
        const string Json = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"eth_s\\u0065ndRawTransaction\"}";
        AssertRow(Json, profile, expected, RpcMessageFlags.MethodEscaped, offset: TestPayloads.OffsetOf(TestPayloads.Utf8(Json), "\"eth_s"));
        using WalkResult r = WalkKit.Walk(Json, TestProfiles.ByName(profile));
        if (expected != RpcMessageStatus.Success)
        {
            Assert.IsTrue(r.Message.MethodRange.IsEmpty, "a failed message exposes no method");
            return;
        }

        Assert.AreEqual("eth_sendRawTransaction", r.Method);
        Assert.IsGreaterThanOrEqualTo(r.Envelope.PayloadLength, r.Message.MethodRange.Offset, "The unescaped name lives in the arena (§5.4).");
    }

    [TestMethod]
    [DataRow("Strict", "eth call", RpcMessageStatus.MethodNotAscii)]
    [DataRow("Compatible", "eth call", RpcMessageStatus.Success)]
    [DataRow("Permissive", "eth_cälL", RpcMessageStatus.Success)]
    [DataRow("Strict", "eth_\\u007f", RpcMessageStatus.MethodNotAscii)]
    [DataRow("Compatible", "eth_cälL", RpcMessageStatus.Success)]
    public void MethodNotPrintableAscii_ProfileRow(string profile, string method, RpcMessageStatus expected)
    {
        string json = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"" + method + "\"}";
        AssertRow(json, profile, expected, RpcMessageFlags.MethodNotAscii, offset: TestPayloads.OffsetOf(TestPayloads.Utf8(json), "\"" + method));
        using WalkResult r = WalkKit.Walk(json, TestProfiles.ByName(profile));
        Assert.AreEqual(RpcMethodId.None, r.Message.MethodId);
        Assert.AreEqual(RpcMethodFlags.Unlisted, r.Message.MethodFlags);
    }

    [TestMethod]
    [DataRow("Strict", RpcMessageStatus.InvalidParamsShape)]
    [DataRow("Compatible", RpcMessageStatus.Success)]
    [DataRow("Permissive", RpcMessageStatus.Success)]
    public void ParamsNull_ProfileRow(string profile, RpcMessageStatus expected)
    {
        const string Json = """{"jsonrpc":"2.0","id":1,"method":"eth_blockNumber","params":null}""";
        AssertRow(Json, profile, expected, RpcMessageFlags.ParamsNull, offset: TestPayloads.OffsetOf(TestPayloads.Utf8(Json), "null"));
        using WalkResult r = WalkKit.Walk(Json, TestProfiles.ByName(profile));
        Assert.AreEqual(expected == RpcMessageStatus.Success ? RpcParamsShape.Null : RpcParamsShape.Absent, r.Message.ParamsShape);
    }

    [TestMethod]
    [DataRow("Strict", "\"0x1\"", RpcMessageStatus.InvalidParamsShape)]
    [DataRow("Compatible", "5", RpcMessageStatus.InvalidParamsShape)]
    [DataRow("Permissive", "true", RpcMessageStatus.Success)]
    [DataRow("Permissive", "\"x\"", RpcMessageStatus.Success)]
    public void ParamsScalar_ProfileRow(string profile, string value, RpcMessageStatus expected)
    {
        string json = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"eth_call\",\"params\":" + value + "}";
        AssertRow(json, profile, expected, RpcMessageFlags.ParamsScalar, offset: TestPayloads.OffsetOf(TestPayloads.Utf8(json), value));
        using WalkResult r = WalkKit.Walk(json, TestProfiles.ByName(profile));
        Assert.AreEqual(expected == RpcMessageStatus.Success ? RpcParamsShape.Scalar : RpcParamsShape.Absent, r.Message.ParamsShape);
        Assert.AreNotEqual(RpcMessageFlags.None, RpcFlagSets.InspectionIncomplete & RpcMessageFlags.ParamsScalar);
    }

    [TestMethod]
    [DataRow("Strict", "{\"to\":\"0x01\"}", RpcMessageStatus.InvalidParamsShape)]
    [DataRow("Compatible", "{\"to\":\"0x01\"}", RpcMessageStatus.Success)]
    [DataRow("Permissive", "{\"to\":\"0x01\"}", RpcMessageStatus.Success)]
    [DataRow("Strict", "{}", RpcMessageStatus.InvalidParamsShape)]
    [DataRow("Compatible", "{}", RpcMessageStatus.Success)]
    public void ObjectParams_ForEvm(string profile, string value, RpcMessageStatus expected)
    {
        // EVM methods take positional params only (F11): Strict rejects by-name params; the others accept the message
        // without extracting anything and flag it as not fully inspected.
        string json = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"eth_call\",\"params\":" + value + "}";
        AssertRow(json, profile, expected, RpcMessageFlags.ParamsNotExtracted, offset: TestPayloads.OffsetOf(TestPayloads.Utf8(json), value));
        using WalkResult r = WalkKit.Walk(json, TestProfiles.ByName(profile));
        Assert.AreEqual(expected == RpcMessageStatus.Success ? RpcParamsShape.Object : RpcParamsShape.Absent, r.Message.ParamsShape);
        Assert.AreEqual(expected == RpcMessageStatus.Success ? value : string.Empty, r.Text(r.Message.ValueRange));
        Assert.AreNotEqual(RpcMessageFlags.None, RpcFlagSets.InspectionIncomplete & RpcMessageFlags.ParamsNotExtracted);
    }

    [TestMethod]
    public void ObjectParams_InABatchAndAfterADeferredMethod()
    {
        // The rule follows params wherever the message sits: a batch item, and params before method.
        using WalkResult batch = WalkKit.Walk("""[{"jsonrpc":"2.0","id":1,"method":"a","params":[1]},{"params":{"a":1},"jsonrpc":"2.0","id":2,"method":"b"}]""", TestProfiles.Compatible);
        Assert.AreEqual(RpcParseStatus.Success, batch.Error.Status);
        Assert.AreEqual(RpcMessageFlags.None, batch.Envelope[0].Flags & RpcMessageFlags.ParamsNotExtracted);
        Assert.AreEqual(RpcMessageFlags.ParamsNotExtracted, batch.Envelope[1].Flags & RpcMessageFlags.ParamsNotExtracted);

        using WalkResult strict = WalkKit.Walk("""[{"jsonrpc":"2.0","id":1,"method":"a","params":[1]},{"params":{"a":1},"jsonrpc":"2.0","id":2,"method":"b"}]""");
        Assert.AreEqual(RpcParseStatus.InvalidItem, strict.Error.Status);
        Assert.AreEqual(1, strict.Error.MessageIndex);
        Assert.AreEqual(RpcMessageStatus.InvalidParamsShape, strict.Envelope[1].Status);
    }

    [TestMethod]
    public void ObjectParams_DoNotApplyToOtherProtocols()
    {
        // Only EVM is positional-only (F11); Solana is a placeholder protocol in 0.1.0 and keeps object params.
        byte[] payload = TestPayloads.Utf8("""{"jsonrpc":"2.0","id":1,"method":"getAccountInfo","params":{"a":1}}""");
        global::EccentricWare.Web3.RPC.Buffers.RpcBufferPool pool = NewPool();
        global::EccentricWare.Web3.RPC.Buffers.EnvelopeState state = global::EccentricWare.Web3.RPC.Buffers.EnvelopeState.Rent(pool, RpcDirection.ClientToServer, new RpcParseContext(RpcProtocol.Solana, RpcTransportKind.Http), TestProfiles.Strict.Limits.MaxArenaBytes);
        state.AttachBorrowedPayload(payload, 0, payload.Length);
        RpcRequestWalk.Walk(state, TestProfiles.Strict, WalkKit.Registry);
        using WalkResult r = new(state, state.CreateEnvelope(), new RpcParseError(state.Status, 0, -1), payload);
        r.AssertSuccess();
        Assert.AreEqual(RpcMessageFlags.None, r.Flags & RpcMessageFlags.ParamsNotExtracted);
        Assert.AreEqual(RpcParamsShape.Object, r.Message.ParamsShape);
    }

    [TestMethod]
    [DataRow("Strict")]
    [DataRow("Compatible")]
    [DataRow("Permissive")]
    public void Notification_IsAllowedAndFlaggedEverywhere(string profile)
    {
        using WalkResult r = WalkKit.Walk("""{"jsonrpc":"2.0","method":"eth_subscribe","params":["newHeads"]}""", TestProfiles.ByName(profile));
        r.AssertSuccess(RpcMessageFlags.Notification);
        Assert.AreEqual(RpcMessageKind.Notification, r.Message.Kind);
        Assert.AreEqual(RpcIdKind.None, r.Message.IdKind);
        Assert.AreEqual(string.Empty, r.Id);
    }

    [TestMethod]
    [DataRow("Strict")]
    [DataRow("Compatible")]
    [DataRow("Permissive")]
    public void InvalidIdLessMessage_IsInvalidNotNotification(string profile)
    {
        using WalkResult r = WalkKit.Walk("""{"jsonrpc":"2.0","method":"a","result":1}""", TestProfiles.ByName(profile));
        Assert.AreEqual(RpcMessageStatus.ForbiddenMember, r.Status);
        Assert.AreEqual(RpcMessageKind.Invalid, r.Message.Kind, "Only valid id-less requests are notifications (§6.7).");
        Assert.AreEqual(RpcMessageFlags.None, r.Flags & RpcMessageFlags.Notification, "The flag follows Kind.");
    }

    [TestMethod]
    [DataRow("Strict", RpcMessageStatus.NullId)]
    [DataRow("Compatible", RpcMessageStatus.Success)]
    [DataRow("Permissive", RpcMessageStatus.Success)]
    public void IdNull_ProfileRow(string profile, RpcMessageStatus expected)
    {
        const string Json = """{"jsonrpc":"2.0","id":null,"method":"eth_call"}""";
        AssertRow(Json, profile, expected, RpcMessageFlags.IdNull, offset: TestPayloads.OffsetOf(TestPayloads.Utf8(Json), "null"));
        using WalkResult r = WalkKit.Walk(Json, TestProfiles.ByName(profile));
        Assert.AreEqual(RpcIdKind.Null, r.Message.IdKind);
        Assert.AreEqual(expected == RpcMessageStatus.Success ? "null" : string.Empty, r.Id);
        Assert.AreEqual(expected == RpcMessageStatus.Success ? RpcMessageKind.Request : RpcMessageKind.Invalid, r.Message.Kind);
    }

    [TestMethod]
    [DataRow("Strict", "1.5", RpcMessageStatus.IdNotIntegral)]
    [DataRow("Compatible", "1.5", RpcMessageStatus.Success)]
    [DataRow("Permissive", "1.5", RpcMessageStatus.Success)]
    [DataRow("Strict", "1e3", RpcMessageStatus.IdNotIntegral)]
    [DataRow("Compatible", "-2E-1", RpcMessageStatus.Success)]
    public void IdNotIntegral_ProfileRow(string profile, string id, RpcMessageStatus expected)
    {
        string json = "{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"method\":\"eth_call\"}";
        AssertRow(json, profile, expected, RpcMessageFlags.IdNotIntegral, offset: TestPayloads.OffsetOf(TestPayloads.Utf8(json), id));
        using WalkResult r = WalkKit.Walk(json, TestProfiles.ByName(profile));
        Assert.AreEqual(RpcIdKind.Number, r.Message.IdKind);
        Assert.AreEqual(expected == RpcMessageStatus.Success ? id : string.Empty, r.Id, "Echoed byte for byte when exposed (§7.3).");
    }

    [TestMethod]
    [DataRow("Strict", RpcMessageStatus.DuplicateKey)]
    [DataRow("Compatible", RpcMessageStatus.Success)]
    [DataRow("Permissive", RpcMessageStatus.Success)]
    public void OpaqueFoldDuplicate_FlaggedInEveryProfile(string profile, RpcMessageStatus expected)
    {
        const string Json = """{"jsonrpc":"2.0","id":1,"method":"x_y","params":[{"tracer":"a","TRACER":"b"}]}""";
        AssertRow(Json, profile, expected, RpcMessageFlags.OpaqueFoldDuplicate, offset: TestPayloads.OffsetOf(TestPayloads.Utf8(Json), "\"TRACER\""), flagEvenWhenRejected: true);
    }

    [TestMethod]
    public void EveryRow_CanBeOverriddenAlone()
    {
        (string Json, Func<RpcProfile, RpcProfile> Allow, RpcMessageFlags Flag)[] rows =
        [
            ("""{"id":1,"method":"a"}""", p => p with { AllowMissingJsonRpc = true }, RpcMessageFlags.JsonRpcMissing),
            ("""{"jsonrpc":"1.0","id":1,"method":"a"}""", p => p with { AllowNonStandardJsonRpc = true }, RpcMessageFlags.JsonRpcInvalid),
            ("""{"jsonrpc":"2.0","id":1,"method":"a","x":1}""", p => p with { AllowUnknownEnvelopeMembers = true }, RpcMessageFlags.UnknownMembers),
            ("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"\\u0061\"}", p => p with { AllowEscapedMethod = true }, RpcMessageFlags.MethodEscaped),
            ("""{"jsonrpc":"2.0","id":1,"method":"a b"}""", p => p with { AllowNonAsciiMethod = true }, RpcMessageFlags.MethodNotAscii),
            ("""{"jsonrpc":"2.0","id":1,"method":"a","params":null}""", p => p with { AllowNullParams = true }, RpcMessageFlags.ParamsNull),
            ("""{"jsonrpc":"2.0","id":1,"method":"a","params":1}""", p => p with { AllowScalarParams = true }, RpcMessageFlags.ParamsScalar),
            ("""{"jsonrpc":"2.0","id":1,"method":"a","params":{"k":1}}""", p => p with { AllowObjectParams = true }, RpcMessageFlags.ParamsNotExtracted),
            ("""{"jsonrpc":"2.0","id":null,"method":"a"}""", p => p with { AllowNullId = true }, RpcMessageFlags.IdNull),
            ("""{"jsonrpc":"2.0","id":1.5,"method":"a"}""", p => p with { AllowNonIntegralId = true }, RpcMessageFlags.IdNotIntegral),
            ("""{"jsonrpc":"2.0","id":1,"method":"a","params":[{"k":1,"K":2}]}""", p => p with { AllowOpaqueFoldDuplicates = true }, RpcMessageFlags.OpaqueFoldDuplicate),
        ];

        foreach ((string json, Func<RpcProfile, RpcProfile> allow, RpcMessageFlags flag) in rows)
        {
            using (WalkResult strict = WalkKit.Walk(json))
            {
                Assert.AreNotEqual(RpcMessageStatus.Success, strict.Status, json);
            }

            using WalkResult relaxed = WalkKit.Walk(json, TestProfiles.Strict with { Profile = allow(RpcProfile.Strict) });
            Assert.AreEqual(RpcMessageStatus.Success, relaxed.Status, json);
            Assert.AreEqual(flag, relaxed.Flags & flag, json);

            using WalkResult tightened = WalkKit.Walk(json, TestProfiles.Strict with { Profile = InvertRow(allow) });
            Assert.AreNotEqual(RpcMessageStatus.Success, tightened.Status, "Permissive with only this row turned off: " + json);
        }

        byte[] bom = [0xEF, 0xBB, 0xBF, .. TestPayloads.Utf8("""{"jsonrpc":"2.0","id":1,"method":"a"}""")];
        using WalkResult bomAllowed = WalkKit.Walk(bom, TestProfiles.Strict with { Profile = RpcProfile.Strict with { AllowLeadingBom = true } });
        bomAllowed.AssertSuccess();
        using WalkResult bomRejected = WalkKit.Walk(bom, TestProfiles.Strict with { Profile = RpcProfile.Permissive with { AllowLeadingBom = false } });
        bomRejected.AssertPayloadFailure(RpcParseStatus.BomNotAllowed, 0);
    }

    // Permissive with the given row switched back off: find the row by applying it to Strict and copying it back.
    private static RpcProfile InvertRow(Func<RpcProfile, RpcProfile> allow)
    {
        RpcProfile only = allow(RpcProfile.Strict);
        RpcProfile p = RpcProfile.Permissive;
        return p with
        {
            AllowMissingJsonRpc = p.AllowMissingJsonRpc && !only.AllowMissingJsonRpc,
            AllowNonStandardJsonRpc = p.AllowNonStandardJsonRpc && !only.AllowNonStandardJsonRpc,
            AllowUnknownEnvelopeMembers = p.AllowUnknownEnvelopeMembers && !only.AllowUnknownEnvelopeMembers,
            AllowEscapedMethod = p.AllowEscapedMethod && !only.AllowEscapedMethod,
            AllowNonAsciiMethod = p.AllowNonAsciiMethod && !only.AllowNonAsciiMethod,
            AllowNullParams = p.AllowNullParams && !only.AllowNullParams,
            AllowScalarParams = p.AllowScalarParams && !only.AllowScalarParams,
            AllowObjectParams = p.AllowObjectParams && !only.AllowObjectParams,
            AllowNullId = p.AllowNullId && !only.AllowNullId,
            AllowNonIntegralId = p.AllowNonIntegralId && !only.AllowNonIntegralId,
            AllowOpaqueFoldDuplicates = p.AllowOpaqueFoldDuplicates && !only.AllowOpaqueFoldDuplicates,
        };
    }

    private static void AssertRow(string json, string profile, RpcMessageStatus expected, RpcMessageFlags flag, int offset, bool flagEvenWhenRejected = false)
    {
        using WalkResult r = WalkKit.Walk(json, TestProfiles.ByName(profile));
        if (expected == RpcMessageStatus.Success)
        {
            r.AssertSuccess(flag);
            return;
        }

        r.AssertMessage(expected, offset);
        Assert.AreEqual(flagEvenWhenRejected ? flag : RpcMessageFlags.None, r.Flags & flag, "A rejected row sets no allow flag.");
    }
}
