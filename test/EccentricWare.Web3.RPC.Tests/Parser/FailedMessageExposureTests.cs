using System.Text;
using EccentricWare.Web3.RPC.Diagnostics;
using EccentricWare.Web3.RPC.Fields;
using EccentricWare.Web3.RPC.Methods;
using EccentricWare.Web3.RPC.Parsing;
using EccentricWare.Web3.RPC.Tests.Envelope;
using EccentricWare.Web3.RPC.Tests.Writing;
using EccentricWare.Web3.RPC.Writing;
using static EccentricWare.Web3.RPC.Tests.Writing.RejectionKit;

namespace EccentricWare.Web3.RPC.Tests.Parser;

/// <summary>
/// §20 DR17 ("hide and rename"): a message whose status is not <c>Success</c> exposes no method and no params on any
/// public path, while a valid id is still exposed for the error reply (§7.1). geth takes the last duplicate member
/// (F10), so the method a failed message recorded may be a decoy. Also <see cref="RpcParseResult.AllMessagesSucceeded"/>,
/// the 2001 and method-name rules for events (§20 DR25, §13.5), and the registry identity on the envelope (§4.6).
/// </summary>
[TestClass]
public sealed class FailedMessageExposureTests
{
    private const string DuplicateMethod = """{"jsonrpc":"2.0","id":1,"method":"eth_blockNumber","method":"debug_setHead","params":["0x0"]}""";
    private const string DuplicateParams = """{"jsonrpc":"2.0","id":1,"method":"eth_call","params":["0x01"],"params":["0x02","latest"]}""";
    private const string FoldVariantMethod = """{"jsonrpc":"2.0","id":1,"method":"eth_blockNumber","Method":"debug_setHead","params":["0x0"]}""";

    // Six members against a limit of five: the second method is past the limit, so it is never interpreted.
    private const string MethodPastTheMemberLimit = """{"jsonrpc":"2.0","id":1,"method":"eth_blockNumber","params":["0x0"],"a":1,"method":"debug_setHead"}""";

    private static readonly string[] Decoys = ["eth_blockNumber", "debug_setHead", "eth_call"];

    public static IEnumerable<object[]> Repros =>
    [
        [DuplicateMethod, RpcMessageStatus.DuplicateMember, "\"method\"", 1],
        [DuplicateParams, RpcMessageStatus.DuplicateMember, "\"params\"", 1],
        [FoldVariantMethod, RpcMessageStatus.FoldedMemberName, "\"Method\"", 0],
        [MethodPastTheMemberLimit, RpcMessageStatus.TooManyMembers, "\"method\"", 1],
    ];

    [TestMethod]
    [DynamicData(nameof(Repros))]
    public async Task SingleFailedMessage_ExposesNoMethodOrParams_OnAnyPath(string json, RpcMessageStatus status, string faultAt, int occurrence)
    {
        foreach (string profile in new[] { "Strict", "Compatible", "Permissive" })
        {
            RpcParser parser = ParserKit.Parser(Limited(TestProfiles.ByName(profile)));
            foreach (Entry entry in ParserKit.AllEntries)
            {
                using Parsed parsed = await ParserKit.ParseAsync(parser, TestPayloads.Utf8(json), entry);
                string context = $"{profile} via {entry}";
                Assert.AreEqual(RpcParseStatus.Success, parsed.Status, context);
                Assert.AreEqual((status, parsed.OffsetOf(faultAt, occurrence)), parsed.Envelope.GetMessageError(0), context);
                AssertHidden(parsed, 0, "1", context);

                // The writer still answers with the message's own error and its id.
                Rejection rejection = Write(parsed);
                Assert.IsTrue(rejection.Rejected, context);
                string expected = E("1", RpcErrorMapping.GetCode(status, inMemberName: false), Encoding.UTF8.GetString(RpcErrorMapping.Default.GetMessageUtf8(status, inMemberName: false)));
                WriterAssert.Golden(expected, Encoding.UTF8.GetBytes(rejection.Body));
                Assert.IsFalse(rejection.Body.Contains("debug_setHead", StringComparison.Ordinal), context);
            }
        }
    }

    [TestMethod]
    public void CompatibleBatch_HidesTheFailedItem_AndKeepsTheValidOnes()
    {
        string json = "[" + """{"jsonrpc":"2.0","id":7,"method":"eth_chainId"}""" + "," + DuplicateMethod + "," + FoldVariantMethod.Replace("\"id\":1", "\"id\":3", StringComparison.Ordinal) + "]";
        foreach (string profile in new[] { "Compatible", "Permissive" })
        {
            RpcParser parser = ParserKit.Parser(TestProfiles.ByName(profile));
            foreach (Entry entry in ParserKit.AllEntries)
            {
                using Parsed parsed = ParserKit.Parse(parser, TestPayloads.Utf8(json), entry);
                string context = $"{profile} via {entry}";
                Assert.AreEqual(RpcParseStatus.Success, parsed.Status, context);
                Assert.AreEqual(3, parsed.Count);
                Assert.AreEqual(RpcMessageStatus.Success, parsed[0].Status);
                Assert.AreEqual("eth_chainId", parsed.Method(0));
                Assert.AreEqual(RpcMessageStatus.DuplicateMember, parsed[1].Status);
                Assert.AreEqual(RpcMessageStatus.FoldedMemberName, parsed[2].Status);
                AssertHidden(parsed, 1, "1", context);
                AssertHidden(parsed, 2, "3", context);

                // TryWriteRejection says "not rejected" (a valid message survives), so the caller must re-frame: the
                // payload holds failed messages and is never forwarded raw.
                Assert.IsFalse(Write(parsed).Rejected, context);
            }
        }
    }

    [TestMethod]
    public void StrictBatch_WithADecoyItem_IsInvalidItem_AndHidesIt()
    {
        string json = "[" + """{"jsonrpc":"2.0","id":7,"method":"eth_chainId"}""" + "," + DuplicateMethod + "]";
        using Parsed parsed = ParserKit.Parse(json);
        Assert.AreEqual(RpcParseStatus.InvalidItem, parsed.Status);
        Assert.AreEqual(1, parsed.Error.MessageIndex);
        AssertHidden(parsed, 1, "1", "Strict");
        WriterAssert.Golden(
            "[" + E("7", -32600, "Batch rejected") + "," + E("1", -32600, "Invalid Request") + "]",
            Encoding.UTF8.GetBytes(Write(parsed).Body));
    }

    [TestMethod]
    public void InvalidEscapeInAMemberName_StillMapsToInvalidRequest_AfterHiding()
    {
        // The member-name context table survives the hiding: -32600, not -32602 (§7.4).
        using Parsed parsed = ParserKit.Parse("{\"jsonrpc\":\"2.0\",\"id\":4,\"method\":\"eth_call\",\"\\ud800\":1}", TestProfiles.Compatible);
        Assert.AreEqual(RpcMessageStatus.InvalidEscape, parsed[0].Status);
        AssertHidden(parsed, 0, "4", "Compatible");
        WriterAssert.Golden(E("4", -32600, "Invalid Request"), Encoding.UTF8.GetBytes(Write(parsed).Body));
    }

    [TestMethod]
    public void SuccessfulMessage_StillExposesMethodAndParams()
    {
        using Parsed parsed = ParserKit.Parse("""{"jsonrpc":"2.0","id":1,"method":"eth_call","params":["0x01","latest"]}""");
        Assert.AreEqual(RpcMessageStatus.Success, parsed[0].Status);
        Assert.AreEqual("eth_call", parsed.Method(0));
        Assert.AreEqual("[\"0x01\",\"latest\"]", Encoding.UTF8.GetString(parsed.Envelope.Slice(parsed[0].ValueRange)));
        Assert.AreEqual(RpcValueKind.Params, parsed[0].ValueKind);
        Assert.AreEqual(RpcParamsShape.Array, parsed[0].ParamsShape);
    }

    [TestMethod]
    public async Task AllMessagesSucceeded_IsTrueOnlyForAValidPayloadWhoseMessagesAllSucceeded()
    {
        Assert.IsFalse(default(RpcParseResult).AllMessagesSucceeded, "default result");
        Assert.IsFalse(default(RpcParseResult).IsPayloadSuccess);

        (string Json, string Profile, bool PayloadSuccess, bool AllSucceeded)[] cases =
        [
            ("""{"jsonrpc":"2.0","id":1,"method":"a"}""", "Strict", true, true),
            ("""[{"jsonrpc":"2.0","id":1,"method":"a"},{"jsonrpc":"2.0","method":"n"}]""", "Strict", true, true),
            ("""{"jsonrpc":"2.0","id":1,"method":"a"} x""", "Strict", false, false),
            ("[]", "Strict", false, false),
            (DuplicateMethod, "Strict", true, false),
            (DuplicateMethod, "Permissive", true, false),
            ("""[{"jsonrpc":"2.0","id":1,"method":"a"},1]""", "Compatible", true, false),
            ("""[{"jsonrpc":"2.0","id":1,"method":"a"},1]""", "Strict", false, false),
        ];

        foreach ((string json, string profile, bool payloadSuccess, bool allSucceeded) in cases)
        {
            RpcParser parser = ParserKit.Parser(TestProfiles.ByName(profile));
            using var body = new MemoryStream(TestPayloads.Utf8(json));
            RpcParseResult result = await parser.ParseRequestAsync(body, null, ParserKit.Context, CancellationToken.None);
            try
            {
                Assert.AreEqual(payloadSuccess, result.IsPayloadSuccess, $"{json} ({profile})");
                Assert.AreEqual(allSucceeded, result.AllMessagesSucceeded, $"{json} ({profile})");
            }
            finally
            {
                result.Envelope.Dispose();
            }

            Assert.IsFalse(result.AllMessagesSucceeded, "a disposed envelope never reads as all good");
        }
    }

    [TestMethod]
    public void Events_NeverCarryTheMethodOfAFailedMessage_EvenWithUnlistedNamesIncluded()
    {
        string json = "[" + """{"jsonrpc":"2.0","id":7,"method":"eth_chainId"}""" + "," + DuplicateMethod + "," + FoldVariantMethod.Replace("\"id\":1", "\"id\":3", StringComparison.Ordinal) + ",1,{\"jsonrpc\":\"2.0\",\"id\":9}]";
        foreach (string profile in new[] { "Strict", "Compatible", "Permissive" })
        {
            var sink = new ParseEventSink();
            RpcParser parser = ParserKit.Parser(TestProfiles.ByName(profile), events: ParseEventSink.Hub(sink, includeUnlistedNames: true));
            using Parsed parsed = ParserKit.Parse(parser, TestPayloads.Utf8(json));

            ParseEvent[] unlisted = [.. sink.Events.Where(e => e.Id == RpcEventId.UnlistedMethod)];
            Assert.HasCount(1, unlisted, $"2001 only for the successful message ({profile})");
            Assert.AreEqual(0, unlisted[0].MessageIndex);
            Assert.AreEqual("eth_chainId", unlisted[0].MethodName, "a decoded, successful method is named when included");
            foreach (ParseEvent e in sink.Events.Where(e => e.MessageIndex > 0))
            {
                Assert.AreEqual(string.Empty, e.MethodName, $"{e.Id} for message {e.MessageIndex} ({profile})");
                Assert.AreEqual(RpcMethodId.None, e.MethodId);
            }

            Assert.AreEqual(4, sink.Events.Count(e => e.Id == RpcEventId.MessageRejected), profile);
            Assert.IsFalse(sink.Events.Any(e => Decoys.Skip(1).Contains(e.MethodName)), profile);
        }
    }

    [TestMethod]
    public void Envelope_RecordsTheRegistryThatParsedIt()
    {
        RpcMethodRegistry first = new RpcMethodRegistryBuilder().Build();
        RpcMethodRegistry second = new RpcMethodRegistryBuilder().Build();
        global::EccentricWare.Web3.RPC.Buffers.RpcBufferPool pool = NewPool(capacity: 1);
        RpcOptions options = ParserKit.Options(pool: pool);
        foreach (Entry entry in ParserKit.AllEntries)
        {
            foreach (RpcMethodRegistry registry in new[] { first, second })
            {
                using Parsed parsed = ParserKit.Parse(new RpcParser(options, registry), TestPayloads.Utf8("""{"jsonrpc":"2.0","id":1,"method":"a"}"""), entry);
                Assert.AreSame(registry, parsed.Envelope.Registry, entry.ToString());
            }

            using (Parsed failed = ParserKit.Parse(new RpcParser(options, second), TestPayloads.Utf8("{} x"), entry))
            {
                Assert.AreSame(second, failed.Envelope.Registry, "a payload-level failure records it too");
            }
        }

        // A released state forgets it, so a recycled state can never claim another parse's registry.
        Assert.IsTrue(pool.EnvelopeStates.TryRent(out global::EccentricWare.Web3.RPC.Buffers.EnvelopeState? state));
        Assert.IsNull(state.Registry);
        pool.EnvelopeStates.Return(state);
    }

    // Five members per object, so MethodPastTheMemberLimit trips TooManyMembers; the other repros have five or fewer.
    private static RpcParserOptions Limited(RpcParserOptions options) =>
        TestProfiles.WithLimits(options, l => l with { MaxMembersPerObject = 5 });

    private static void AssertHidden(Parsed parsed, int index, string id, string context)
    {
        RpcEnvelope envelope = parsed.Envelope;
        foreach (RpcMessage message in new[] { envelope[index], envelope.GetRef(index) })
        {
            Assert.AreNotEqual(RpcMessageStatus.Success, message.Status, context);
            Assert.AreEqual(RpcMessageKind.Invalid, message.Kind, context);
            Assert.AreEqual(default, message.MethodRange, context);
            Assert.AreEqual(default, message.ValueRange, context);
            Assert.AreEqual(RpcValueKind.None, message.ValueKind, context);
            Assert.AreEqual(RpcParamsShape.Absent, message.ParamsShape, context);
            Assert.AreEqual(RpcMethodId.None, message.MethodId, context);
            Assert.AreEqual(RpcMethodFlags.Unlisted, message.MethodFlags, "the constant unmatched classification, never a descriptor's");
            Assert.AreEqual(RpcIntent.Unknown, message.Intent, context);
            Assert.AreEqual(0, message.FieldStart, context);
            Assert.AreEqual(0, message.FieldCount, context);
            Assert.AreEqual(0UL, message.FieldPresence, context);
        }

        Assert.IsTrue(envelope.GetMethodName(index).IsEmpty, context);
        Assert.IsTrue(envelope.GetFields(index).IsEmpty, context);
        Assert.IsFalse(envelope.TryGetField(index, EnvelopeTestKit.CallObjectField, out _), context);
        Assert.IsFalse(envelope.TryGetParam(index, 0, out _), context);
        Assert.AreEqual(id, parsed.Id(index), "a valid id is still exposed for the error reply (§7.1)");
        Assert.IsTrue(envelope.TryGetIdInt64(index, out long value) && value.ToString(System.Globalization.CultureInfo.InvariantCulture) == id, context);

        // The whole item is still addressable (it is raw input, for logs and for re-framing only Success items).
        string item = Encoding.UTF8.GetString(envelope.Slice(envelope[index].Range));
        Assert.IsTrue(item.StartsWith('{') && item.EndsWith('}'), context);
    }
}
