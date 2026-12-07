using EccentricWare.Web3.RPC.Parsing;

namespace EccentricWare.Web3.RPC.Tests.Walk;

/// <summary>§6.4: accept and reject cases for I1-I10, I12 and I13 (I11 belongs to P3). Limits (I4) are in <see cref="RequestWalkLimitTests"/>.</summary>
[TestClass]
public sealed class RequestWalkInvariantTests
{
    private const string Call = """{"jsonrpc":"2.0","id":1,"method":"eth_call","params":[{"to":"0x01"},"latest"]}""";

    [TestMethod]
    public void I1_ValidUtf8_IncludingNonAsciiValues_IsAccepted()
    {
        using WalkResult r = WalkKit.Walk("""{"jsonrpc":"2.0","id":"é€😀","method":"eth_call","params":["é"]}""");
        r.AssertSuccess();
        Assert.AreEqual("\"é€😀\"", r.Id);
    }

    [TestMethod]
    [DataRow(new byte[] { 0xFF })]
    [DataRow(new byte[] { 0xC0, 0xAF })]
    [DataRow(new byte[] { 0xED, 0xA0, 0x80 })]
    [DataRow(new byte[] { 0xE2, 0x82 })]
    public void I1_InvalidUtf8_InsideAString_IsInvalidUtf8AtTheFirstBadByte(byte[] bad)
    {
        byte[] head = TestPayloads.Utf8("""{"jsonrpc":"2.0","id":1,"method":"eth_call","params":["ab""");
        byte[] payload = [.. head, .. bad, .. TestPayloads.Utf8("\"]}")];
        using WalkResult r = WalkKit.Walk(payload);
        r.AssertPayloadFailure(RpcParseStatus.InvalidUtf8, head.Length);
    }

    [TestMethod]
    public void I1_InvalidUtf8_AfterAStrippedBom_KeepsAbsoluteOffsets()
    {
        byte[] head = [0xEF, 0xBB, 0xBF, .. TestPayloads.Utf8("""{"id":1,"method":"a""")];
        byte[] payload = [.. head, 0xFF, .. TestPayloads.Utf8("\"}")];
        using WalkResult r = WalkKit.Walk(payload, TestProfiles.Compatible);
        r.AssertPayloadFailure(RpcParseStatus.InvalidUtf8, head.Length);
    }

    [TestMethod]
    public void I2_WellFormedJson_IsAccepted()
    {
        using WalkResult r = WalkKit.Walk(" \r\n\t" + Call + " \n");
        r.AssertSuccess();
    }

    [TestMethod]
    [DataRow("""{"jsonrpc":"2.0","id":1 "method":"a"}""", "\"method\"")]
    [DataRow("""{"jsonrpc":"2.0","id":1,"method":"a",}""", "}")]
    [DataRow("""{"jsonrpc":"2.0","id":01,"method":"a"}""", "1,")]
    [DataRow("""{"jsonrpc":"2.0","id":tru,"method":"a"}""", ",\"method")]
    [DataRow("""{"jsonrpc" "2.0","id":1,"method":"a"}""", "\"2.0\"")]
    [DataRow("""{"jsonrpc":"2.0","id":1,"method":"a"/*c*/}""", "/*")]
    [DataRow("""{"jsonrpc":"2.0","id":1,"method":"a","params":[1,2}""", "}")]
    [DataRow("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"a\\x\"}", "x\"}")]
    [DataRow("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"a\\u12G4\"}", "G4")]
    public void I2_MalformedJson_IsInvalidJsonAtTheOffendingByte(string json, string at)
    {
        using WalkResult r = WalkKit.Walk(json);
        r.AssertPayloadFailure(RpcParseStatus.InvalidJson, r.OffsetOf(at));
    }

    [TestMethod]
    public void I2_ControlCharacterInString_IsInvalidJson()
    {
        using WalkResult r = WalkKit.Walk("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"a\u0001b\"}");
        r.AssertPayloadFailure(RpcParseStatus.InvalidJson, r.OffsetOf("\u0001"));
    }

    [TestMethod]
    public void I2_Truncation_IsInvalidJsonAtTheEnd()
    {
        string json = Call[..^5];
        using WalkResult r = WalkKit.Walk(json);
        r.AssertPayloadFailure(RpcParseStatus.InvalidJson, json.Length);
    }

    [TestMethod]
    public void I3_TrailingWhitespace_IsAccepted()
    {
        using WalkResult r = WalkKit.Walk(Call + " \t\r\n ");
        r.AssertSuccess();
    }

    [TestMethod]
    [DataRow("x")]
    [DataRow("{}")]
    [DataRow(" \n[1]")]
    [DataRow("\u00a0")]
    public void I3_TrailingContent_IsRejectedAtItsFirstByte(string tail)
    {
        using WalkResult r = WalkKit.Walk(Call + tail);
        int expected = TestPayloads.Utf8(Call).Length + TestPayloads.Utf8(tail).AsSpan().IndexOfAnyExcept(" \t\r\n"u8);
        r.AssertPayloadFailure(RpcParseStatus.TrailingContent, expected);
    }

    [TestMethod]
    public void I5_DistinctMembers_AreAccepted()
    {
        using WalkResult r = WalkKit.Walk("""{"jsonrpc":"2.0","id":1,"method":"a","params":[{"a":1,"b":{"a":2},"c":[{"a":3}]}]}""");
        r.AssertSuccess();
    }

    [TestMethod]
    public void I5_DuplicateEnvelopeMember_IsDuplicateMember()
    {
        using WalkResult r = WalkKit.Walk("""{"jsonrpc":"2.0","id":1,"method":"a","id":2}""");
        r.AssertMessage(RpcMessageStatus.DuplicateMember, "\"id\"", 1);
        Assert.AreEqual(string.Empty, r.Id, "An ambiguous id is not echoed.");
    }

    [TestMethod]
    public void I5_DuplicateInNestedObject_IsDuplicateKey()
    {
        using WalkResult r = WalkKit.Walk("""{"jsonrpc":"2.0","id":1,"method":"a","params":[{"to":"0x01","to":"0x02"}]}""");
        r.AssertMessage(RpcMessageStatus.DuplicateKey, "\"to\"", 1);
    }

    [TestMethod]
    public void I5_DuplicateAfterUnescaping_IsDetected()
    {
        using WalkResult r = WalkKit.Walk("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"a\",\"params\":[{\"to\":1,\"t\\u006f\":2}]}");
        r.AssertMessage(RpcMessageStatus.DuplicateKey, "\"t\\u006f\"");
    }

    [TestMethod]
    [DataRow("Method")]
    [DataRow("METHOD")]
    [DataRow("ID")]
    [DataRow("Id")]
    [DataRow("JsonRpc")]
    [DataRow("Params")]
    [DataRow("paramſ")]
    [DataRow("jſonrpc")]
    [DataRow("\\u004dethod")]
    [DataRow("param\\u017f")]
    public void I6_FoldedEnvelopeName_IsFoldedMemberNameInEveryProfileAndDialect(string key)
    {
        string json = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"a\",\"" + key + "\":1}";
        foreach (RpcParserOptions profile in new[] { TestProfiles.Strict, TestProfiles.Compatible, TestProfiles.Permissive })
        {
            foreach (RpcDialect dialect in new[] { RpcDialect.Unknown, RpcDialect.Geth })
            {
                using WalkResult r = WalkKit.Walk(json, profile with { Dialect = dialect });
                r.AssertMessage(RpcMessageStatus.FoldedMemberName, "\"" + key + "\"");
            }
        }
    }

    [TestMethod]
    public void I6_EscapedExactName_IsTheMemberItself()
    {
        using WalkResult r = WalkKit.Walk("{\"jsonrpc\":\"2.0\",\"id\":1,\"\\u006dethod\":\"eth_call\"}");
        r.AssertSuccess();
        Assert.AreEqual("eth_call", r.Method);
    }

    [TestMethod]
    public void I7_OpaqueFoldDuplicate_IsFlaggedEverywhereAndRejectedInStrict()
    {
        string json = """{"jsonrpc":"2.0","id":1,"method":"debug_traceCall","params":[{},"latest",{"tracer":"callTracer","Tracer":"x"}]}""";
        using (WalkResult strict = WalkKit.Walk(json))
        {
            strict.AssertMessage(RpcMessageStatus.DuplicateKey, "\"Tracer\"");
            Assert.IsTrue(strict.Flags.HasFlag(RpcMessageFlags.OpaqueFoldDuplicate));
        }

        foreach (RpcParserOptions options in new[] { TestProfiles.Compatible, TestProfiles.Permissive })
        {
            using WalkResult r = WalkKit.Walk(json, options);
            r.AssertSuccess(RpcMessageFlags.OpaqueFoldDuplicate);
            Assert.AreNotEqual(RpcMessageFlags.None, r.Flags & RpcFlagSets.InspectionIncomplete);
        }
    }

    [TestMethod]
    public void I8_ValidSurrogatePairsInKeysAndInterpretedStrings_AreAccepted()
    {
        using WalkResult r = WalkKit.Walk("{\"jsonrpc\":\"2.0\",\"id\":\"\\ud83d\\ude00\",\"method\":\"a\",\"params\":[{\"\\uD83D\\uDE00\":1}]}");
        r.AssertSuccess();
        Assert.AreEqual("\"\\ud83d\\ude00\"", r.Id);
    }

    [TestMethod]
    [DataRow("{\"\\uDC00abc\":1,\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"a\"}", "\"\\uDC00abc\"")]
    [DataRow("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"a\",\"params\":[{\"\\uD800\":1}]}", "\"\\uD800\"")]
    [DataRow("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"a\",\"params\":[[{\"a\\uDBFF\\u0041\":1}]]}", "\"a\\uDBFF")]
    public void I8_InvalidEscapeInAMemberName_IsInvalidEscapeInNameContext(string json, string at)
    {
        using WalkResult r = WalkKit.Walk(json, TestProfiles.Permissive);
        r.AssertMessage(RpcMessageStatus.InvalidEscape, at);
        Assert.IsTrue(r.State.IsMessageErrorInMemberName(0), "-32600 context (§7.4)");
        Assert.AreEqual("1", r.Id);
    }

    [TestMethod]
    public void I8_InvalidEscapeInAKeyTheMatcherSkipsOnLength_IsStillDetected()
    {
        // 100 bytes is past the envelope matcher's 54-byte escaped limit, so only the duplicate set unescapes it.
        string key = new string('k', 100) + "\\uDC00";
        using (WalkResult envelope = WalkKit.Walk("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"a\",\"" + key + "\":1}", TestProfiles.Permissive))
        {
            envelope.AssertMessage(RpcMessageStatus.InvalidEscape, "\"kkk");
            Assert.IsTrue(envelope.State.IsMessageErrorInMemberName(0));
        }

        using WalkResult nested = WalkKit.Walk("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"a\",\"params\":[{\"" + key + "\":1}]}", TestProfiles.Permissive);
        nested.AssertMessage(RpcMessageStatus.InvalidEscape, "\"kkk");
    }

    [TestMethod]
    public void I8_InvalidEscapeInAKeyOverMaxKeyBytes_IsOutrankedByKeyTooLong()
    {
        string key = new string('k', 1100) + "\\uDC00";
        string json = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"a\",\"params\":[{\"" + key + "\":1}]}";
        using WalkResult r = WalkKit.Walk(json, TestProfiles.Permissive);
        r.AssertMessage(RpcMessageStatus.KeyTooLong, "\"kkk");
        using WalkResult raised = WalkKit.Walk(json, TestProfiles.WithLimits(TestProfiles.Permissive, l => l with { MaxKeyBytes = 2048 }));
        raised.AssertMessage(RpcMessageStatus.InvalidEscape, "\"kkk");
    }

    [TestMethod]
    [DataRow("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"eth_\\uD800call\"}", "\"eth_")]
    [DataRow("{\"jsonrpc\":\"2.0\",\"id\":\"\\uDC00\",\"method\":\"a\"}", "\"\\uDC00\"")]
    [DataRow("{\"jsonrpc\":\"2\\uD800.0\",\"id\":1,\"method\":\"a\"}", "\"2\\uD800")]
    public void I8_InvalidEscapeInAnInterpretedValue_IsInvalidEscapeInValueContext(string json, string at)
    {
        using WalkResult r = WalkKit.Walk(json, TestProfiles.Permissive);
        r.AssertMessage(RpcMessageStatus.InvalidEscape, at);
        Assert.IsFalse(r.State.IsMessageErrorInMemberName(0), "-32602 context (§7.4)");
    }

    [TestMethod]
    public void I8_LoneSurrogateInAnOpaqueValue_IsNotInterpreted()
    {
        using WalkResult r = WalkKit.Walk("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"a\",\"params\":[\"\\uDC00\"]}");
        r.AssertSuccess();
    }

    [TestMethod]
    [DataRow("\"abc\"", RpcIdKind.String)]
    [DataRow("-12", RpcIdKind.Integer)]
    [DataRow("9223372036854775807", RpcIdKind.Integer)]
    [DataRow("9223372036854775808", RpcIdKind.Number)]
    public void I9_StringAndNumberIds_AreAccepted(string id, RpcIdKind kind)
    {
        using WalkResult r = WalkKit.Walk("{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"method\":\"a\"}");
        r.AssertSuccess();
        Assert.AreEqual(kind, r.Message.IdKind);
        Assert.AreEqual(id, r.Id);
    }

    [TestMethod]
    [DataRow("{}")]
    [DataRow("[1]")]
    [DataRow("true")]
    [DataRow("false")]
    public void I9_NonScalarOrBooleanId_IsInvalidId(string id)
    {
        using WalkResult r = WalkKit.Walk("{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"method\":\"a\"}", TestProfiles.Permissive);
        r.AssertMessage(RpcMessageStatus.InvalidId, id);
        Assert.AreEqual(string.Empty, r.Id);
        Assert.AreEqual(RpcMessageKind.Invalid, r.Message.Kind);
    }

    [TestMethod]
    [DataRow("1")]
    [DataRow("null")]
    [DataRow("true")]
    [DataRow("{\"method\":\"eth_call\"}")]
    [DataRow("[\"eth_call\"]")]
    public void I9_NonStringMethod_IsInvalidMethod(string method)
    {
        using WalkResult r = WalkKit.Walk("{\"jsonrpc\":\"2.0\",\"id\":7,\"method\":" + method + "}", TestProfiles.Permissive);
        r.AssertMessage(RpcMessageStatus.InvalidMethod, r.OffsetOf(method));
        Assert.AreEqual(string.Empty, r.Method);
        Assert.AreEqual("7", r.Id, "The id's own token is valid, so it is exposed (§7.1).");
    }

    [TestMethod]
    [DataRow("{\"jsonrpc\":\"2.0\",\"method\":\"\"}")]
    [DataRow("{\"jsonrpc\":\"2.0\",\"id\":-5,\"method\":\"\"}")]
    [DataRow("{\"jsonrpc\":\"2.0\",\"id\":-5,\"\\u006dethod\":\"\"}")]
    public void I9_EmptyMethod_IsInvalidMethodInEveryProfile(string json)
    {
        // §20 DR9: geth rejects an empty method. The third row reaches the member through an escaped name; a non-empty
        // escaped value always decodes to at least one byte, so the check runs on the decoded name.
        foreach (RpcParserOptions options in new[] { TestProfiles.Strict, TestProfiles.Compatible, TestProfiles.Permissive })
        {
            using WalkResult r = WalkKit.Walk(json, options);
            r.AssertMessage(RpcMessageStatus.InvalidMethod, "\"\"");
            Assert.AreEqual(RpcMessageKind.Invalid, r.Message.Kind);
            Assert.AreEqual(RpcMessageFlags.None, r.Flags & RpcMessageFlags.Notification);
            Assert.AreEqual(json.Contains("-5", StringComparison.Ordinal) ? "-5" : string.Empty, r.Id, "The id's own token is valid (§7.1).");
        }
    }

    [TestMethod]
    public void I9_EmptyMethod_PrecedenceAgainstOtherDefects()
    {
        // Lower values win: FoldedMemberName (6) and MissingJsonRpc (8) outrank InvalidMethod (15); it outranks
        // InvalidParamsShape (20) and ForbiddenMember (33).
        using (WalkResult folded = WalkKit.Walk("""{"jsonrpc":"2.0","id":1,"method":"","ID":2}"""))
        {
            folded.AssertMessage(RpcMessageStatus.FoldedMemberName, "\"ID\"");
        }

        using (WalkResult missing = WalkKit.Walk("""{"id":1,"method":""}"""))
        {
            missing.AssertMessage(RpcMessageStatus.MissingJsonRpc, 0);
        }

        using (WalkResult compatible = WalkKit.Walk("""{"id":1,"method":""}""", TestProfiles.Compatible))
        {
            compatible.AssertMessage(RpcMessageStatus.InvalidMethod, "\"\"");
        }

        using WalkResult lower = WalkKit.Walk("""{"jsonrpc":"2.0","id":1,"method":"","params":5,"result":1}""");
        lower.AssertMessage(RpcMessageStatus.InvalidMethod, "\"\"");
    }

    [TestMethod]
    public void I10_SingleMessage_IsNeverMixed_AndAMixedBatchIsRejected()
    {
        using (WalkResult single = WalkKit.Walk(Call))
        {
            single.AssertSuccess();
            Assert.IsFalse(single.Envelope.IsBatch);
        }

        const string Mixed = """[{"jsonrpc":"2.0","id":1,"method":"a"},{"jsonrpc":"2.0","id":2,"result":"0x1"}]""";
        using (WalkResult strict = WalkKit.Walk(Mixed))
        {
            // Strict: the response item fails (I12), and InvalidItem (30) outranks MixedBatch (31).
            Assert.IsTrue(strict.Envelope.IsBatch);
            Assert.AreEqual(RpcParseStatus.InvalidItem, strict.Error.Status);
            Assert.AreEqual(1, strict.Error.MessageIndex);
            Assert.AreEqual(2, strict.Envelope.Count);
        }

        using WalkResult compatible = WalkKit.Walk(Mixed, TestProfiles.Compatible);
        Assert.AreEqual(RpcParseStatus.MixedBatch, compatible.Error.Status);
        Assert.AreEqual(RpcParseStatus.MixedBatch, compatible.Envelope.Status);
        Assert.AreEqual(1, compatible.Error.MessageIndex);
        Assert.AreEqual(compatible.OffsetOf("\"result\""), compatible.Error.Offset);
        // MissingMethod (14) outranks ForbiddenMember (33) on the item, yet the batch still sees the response member.
        Assert.AreEqual(RpcMessageStatus.MissingMethod, compatible.Envelope[1].Status);
    }

    [TestMethod]
    [DataRow("result", "\"0x1\"")]
    [DataRow("error", "{\"code\":-32000,\"message\":\"x\"}")]
    [DataRow("result", "null")]
    public void I12_ResultOrErrorInARequest_IsForbiddenMemberInEveryProfile(string member, string value)
    {
        string json = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"eth_call\",\"" + member + "\":" + value + "}";
        foreach (RpcParserOptions options in new[] { TestProfiles.Strict, TestProfiles.Compatible, TestProfiles.Permissive })
        {
            using WalkResult r = WalkKit.Walk(json, options);
            r.AssertMessage(RpcMessageStatus.ForbiddenMember, "\"" + member + "\"");
        }
    }

    [TestMethod]
    public void I12_MissingMethod_IsMissingMethodAtTheMessageStart()
    {
        using WalkResult r = WalkKit.Walk("""  {"jsonrpc":"2.0","id":1}""");
        r.AssertMessage(RpcMessageStatus.MissingMethod, 2);
        Assert.AreEqual("1", r.Id);
    }

    [TestMethod]
    public void I13_AsciiEnvelopeKeys_AreAcceptedUnderUnknown()
    {
        using WalkResult r = WalkKit.Walk("""{"jsonrpc":"2.0","id":1,"method":"a","x-trace":1}""", TestProfiles.Compatible);
        r.AssertSuccess(RpcMessageFlags.UnknownMembers);
    }

    [TestMethod]
    [DataRow("xé")]
    [DataRow("xſ")]
    [DataRow("x\\u00e9")]
    [DataRow("x\\u017f")]
    public void I13_NonAsciiEnvelopeKey_IsNonAsciiKeyUnderUnknownInEveryProfile(string key)
    {
        string json = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"a\",\"" + key + "\":1}";
        using (WalkResult compatible = WalkKit.Walk(json, TestProfiles.Compatible))
        {
            compatible.AssertMessage(RpcMessageStatus.NonAsciiKey, "\"" + key + "\"");
        }

        using WalkResult strict = WalkKit.Walk(json);
        Assert.AreEqual(RpcMessageStatus.UnknownMember, strict.Status, "UnknownMember (7) outranks NonAsciiKey (34).");
    }

    [TestMethod]
    public void I13_NonAsciiKeysInOpaqueParams_AreNotEnvelopeKeys()
    {
        using WalkResult r = WalkKit.Walk("""{"jsonrpc":"2.0","id":1,"method":"a","params":[{"é":1}]}""");
        r.AssertSuccess();
    }
}
