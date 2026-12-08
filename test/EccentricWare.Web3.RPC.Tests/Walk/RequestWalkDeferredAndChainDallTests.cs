using EccentricWare.Web3.RPC.Parsing;
using EccentricWare.Web3.RPC.Writing;

namespace EccentricWare.Web3.RPC.Tests.Walk;

/// <summary>
/// Deferred params (F31: the second reader rebases offsets and depth), the ChainDall desync and crash vectors
/// (defects found in the ChainDall review, §3.2), and the id contract with the writers (§7.1, §7.3).
/// </summary>
[TestClass]
public sealed class RequestWalkDeferredAndChainDallTests
{
    private static string Params(int count) => "[" + string.Join(",", Enumerable.Range(100, count).Select(i => $"\"p{i}\"")) + "]";

    [TestMethod]
    public void DeferredParams_ReportTheSameAbsoluteOffsetAsInlineParams()
    {
        string inline = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"m\",\"params\":" + Params(17) + "}";
        string deferred = "{\"params\":" + Params(17) + ",\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"m\"}";
        using (WalkResult r = WalkKit.Walk(inline))
        {
            r.AssertMessage(RpcMessageStatus.ParamsLimitExceeded, "\"p116\"");
            Assert.AreEqual(RpcMessageFlags.None, r.Flags & RpcMessageFlags.DeferredExtraction);
        }

        using (WalkResult r = WalkKit.Walk(deferred))
        {
            r.AssertMessage(RpcMessageStatus.ParamsLimitExceeded, "\"p116\"");
            Assert.IsTrue(r.Flags.HasFlag(RpcMessageFlags.DeferredExtraction));
        }

        // A BOM and leading whitespace shift the payload; offsets stay absolute.
        byte[] shifted = [0xEF, 0xBB, 0xBF, .. TestPayloads.Utf8(" \n " + deferred)];
        using WalkResult s = WalkKit.Walk(shifted, TestProfiles.Compatible);
        s.AssertMessage(RpcMessageStatus.ParamsLimitExceeded, "\"p116\"");
    }

    [TestMethod]
    public void DeferredParams_CountOnlyTopLevelElements()
    {
        // Twenty values one level down are a single element. A reader without the depth bias would count them.
        string inner = "[[" + string.Join(",", Enumerable.Range(0, 20)) + "],{\"a\":[1,2,3,4,5,6,7,8,9,10,11,12,13,14,15,16,17]}]";
        using (WalkResult r = WalkKit.Walk("{\"params\":" + inner + ",\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"m\"}"))
        {
            r.AssertSuccess(RpcMessageFlags.DeferredExtraction);
        }

        using WalkResult atLimit = WalkKit.Walk("{\"params\":" + Params(16) + ",\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"m\"}");
        atLimit.AssertSuccess(RpcMessageFlags.DeferredExtraction);
    }

    [TestMethod]
    public void DeferredParams_ReaderStartsAtTheParamsOffsetAndDepth()
    {
        // The same construction the walk uses: absolute offsets and the params depth (1 inside a root object).
        byte[] payload = TestPayloads.Utf8("""{"params":[{"a":[1]}],"method":"m"}""");
        int start = TestPayloads.OffsetOf(payload, "[{");
        int end = TestPayloads.OffsetOf(payload, "}]") + 2;
        var reader = new JsonTokenizer(payload.AsSpan(start, end - start), 32, default, baseOffset: start, depthBias: 1);
        Assert.IsTrue(reader.Read());
        Assert.AreEqual(start, reader.TokenStart);
        Assert.AreEqual(1, reader.CurrentDepth);
        Assert.IsTrue(reader.Read());
        Assert.AreEqual(start + 1, reader.TokenStart);
        Assert.AreEqual(2, reader.CurrentDepth);
    }

    [TestMethod]
    public void DeferredParams_RunWhenMethodIsMissingOrInvalid()
    {
        using (WalkResult missing = WalkKit.Walk("{\"jsonrpc\":\"2.0\",\"id\":1,\"params\":" + Params(17) + "}"))
        {
            missing.AssertMessage(RpcMessageStatus.MissingMethod, 0);
            Assert.IsTrue(missing.Flags.HasFlag(RpcMessageFlags.DeferredExtraction));
        }

        using WalkResult notArray = WalkKit.Walk("""{"params":{"a":1},"jsonrpc":"2.0","id":1,"method":"m"}""", WalkKit.StrictObjectParams);
        notArray.AssertSuccess(RpcMessageFlags.ParamsNotExtracted);
        Assert.AreEqual(RpcMessageFlags.None, notArray.Flags & RpcMessageFlags.DeferredExtraction, "Only arrays are extracted positionally.");
    }

    [TestMethod]
    public void ChainDall_ObjectValuedId_DoesNotDesyncTheMethod()
    {
        foreach (RpcParserOptions options in new[] { TestProfiles.Strict, TestProfiles.Compatible, TestProfiles.Permissive })
        {
            using WalkResult r = WalkKit.Walk("""{"jsonrpc":"2.0","id":{"method":"eth_call"},"method":"eth_sendRawTransaction","params":["0x02"]}""", options);
            r.AssertMessage(RpcMessageStatus.InvalidId, "{\"method\"");

            // The failed message exposes neither method nor params, so the id's inner "method" cannot surface either.
            Assert.AreEqual(string.Empty, r.Method);
            Assert.IsTrue(r.Message.ValueRange.IsEmpty);
            Assert.AreEqual(string.Empty, r.Id);
            Assert.AreEqual(new JsonRange(0, r.Payload.Length), r.Message.Range);
        }

        // A message that succeeds shows the walk did not desync: an object-valued unknown member holding "method" does
        // not replace the real method.
        foreach (RpcParserOptions options in new[] { TestProfiles.Compatible, TestProfiles.Permissive })
        {
            using WalkResult ok = WalkKit.Walk("""{"jsonrpc":"2.0","id":1,"x":{"method":"eth_call"},"method":"eth_sendRawTransaction","params":["0x02"]}""", options);
            ok.AssertSuccess(RpcMessageFlags.UnknownMembers);
            Assert.AreEqual("eth_sendRawTransaction", ok.Method);
            Assert.AreEqual("[\"0x02\"]", ok.Text(ok.Message.ValueRange));
        }

        // The batch form walks each item the same way; it never classifies eth_call.
        using WalkResult batch = WalkKit.Walk("""[{"id":{"method":"eth_call"},"method":"eth_sendRawTransaction","params":["0x02"]}]""", TestProfiles.Permissive);
        Assert.AreEqual(RpcParseStatus.Success, batch.Error.Status);
        Assert.AreEqual(1, batch.Envelope.Count);
        Assert.AreEqual(RpcMessageStatus.InvalidId, batch.Envelope[0].Status);
        Assert.IsTrue(batch.Envelope[0].MethodRange.IsEmpty, "a failed item exposes no method");
        Assert.AreEqual(0, batch.Envelope.GetIdToken(0).Length);
    }

    [TestMethod]
    public void ChainDall_ObjectValuedMethod_IsInvalidMethodNotTheInnerName()
    {
        using (WalkResult compatible = WalkKit.Walk("""{"method":{"method":"eth_call"},"id":1}""", TestProfiles.Compatible))
        {
            compatible.AssertMessage(RpcMessageStatus.InvalidMethod, "{\"method\":\"eth");
            Assert.AreEqual(string.Empty, compatible.Method);
            Assert.AreEqual("1", compatible.Id);
        }

        using WalkResult strict = WalkKit.Walk("""{"method":{"method":"eth_call"},"id":1}""");
        strict.AssertMessage(RpcMessageStatus.MissingJsonRpc, 0);
        Assert.AreEqual(string.Empty, strict.Method);
    }

    [TestMethod]
    public void ChainDall_ErrorWithStringCode_IsForbiddenMember()
    {
        using WalkResult r = WalkKit.Walk("""{"jsonrpc":"2.0","id":1,"method":"eth_call","error":{"code":"1"}}""");
        r.AssertMessage(RpcMessageStatus.ForbiddenMember, "\"error\"");
    }

    [TestMethod]
    public void ChainDall_LoneSurrogateKey_IsInvalidEscapeWithoutThrowing()
    {
        using WalkResult r = WalkKit.Walk("{\"\\uDC00abc\":1}");
        r.AssertMessage(RpcMessageStatus.InvalidEscape, 1);
        Assert.IsTrue(r.State.IsMessageErrorInMemberName(0));
    }

    [TestMethod]
    public void ChainDall_DuplicateParams_IsDuplicateMember()
    {
        using WalkResult r = WalkKit.Walk("""{"jsonrpc":"2.0","id":1,"method":"eth_call","params":[{"to":"0x01"}],"params":[{"to":"0x02"}]}""", TestProfiles.Permissive);
        r.AssertMessage(RpcMessageStatus.DuplicateMember, "\"params\"", 1);
    }

    [TestMethod]
    [DataRow("Strict", "1.5", "")]
    [DataRow("Compatible", "1.5", "1.5")]
    [DataRow("Permissive", "1.5", "1.5")]
    [DataRow("Strict", "18446744073709551616", "18446744073709551616")]
    [DataRow("Compatible", "18446744073709551616", "18446744073709551616")]
    [DataRow("Strict", "-0", "-0")]
    [DataRow("Strict", "\"x\\u0041\"", "\"x\\u0041\"")]
    public void ChainDall_IdsAreEchoedByteForByte(string profile, string id, string exposed)
    {
        using WalkResult r = WalkKit.Walk("{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"method\":\"eth_call\"}", TestProfiles.ByName(profile));
        Assert.AreEqual(exposed, r.Id);
        Assert.IsTrue(JsonGrammar.IsValidIdToken(r.Envelope.GetIdToken(0)));
        if (id == "18446744073709551616")
        {
            Assert.AreEqual(RpcIdKind.Number, r.Message.IdKind);
            Assert.IsFalse(r.Envelope.TryGetIdInt64(0, out _));
        }
    }

    [TestMethod]
    public void D1_EscapedMethod_IsClassifiedByItsUnescapedName()
    {
        using WalkResult r = WalkKit.Walk("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"eth_s\\u0065ndRawTransaction\",\"params\":[\"0x02\"]}", TestProfiles.Compatible);
        r.AssertSuccess(RpcMessageFlags.MethodEscaped);
        Assert.AreEqual("eth_sendRawTransaction", r.Method);
        Assert.AreNotEqual(RpcMessageFlags.None, r.Flags & RpcFlagSets.Suspicious);
    }

    [TestMethod]
    public void EveryExposedId_PassesTheWritersIdValidator()
    {
        int exposed = 0;
        foreach (WalkVector vector in WalkVectors.All)
        {
            using WalkResult r = WalkKit.Walk(vector.Payload, vector.Options);
            for (int i = 0; i < r.Envelope.Count; i++)
            {
                ReadOnlySpan<byte> id = r.Envelope.GetIdToken(i);
                Assert.IsTrue(JsonGrammar.IsValidIdToken(id), vector.Name);
                if (!id.IsEmpty)
                {
                    exposed++;
                    Assert.IsGreaterThanOrEqualTo(0, r.Payload.AsSpan().IndexOf(id), $"{vector.Name}: an exposed id is the raw token");
                }
            }
        }

        Assert.IsGreaterThan(20, exposed);
    }
}
