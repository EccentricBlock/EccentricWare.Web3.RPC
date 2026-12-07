using EccentricWare.Web3.RPC.Parsing;

namespace EccentricWare.Web3.RPC.Tests.Walk;

/// <summary>
/// I4: one test per limit the single-message walk reads (§6.2), at the boundary and one past it. MaxBatchItems belongs
/// to the batch walk; MaxMapEntries, MaxNestedDocuments and MaxFieldsPerMessage to extraction (P3, P4);
/// MaxInjectedJsonBytes to dispositions (P5); MaxDepthCeiling to responses.
/// </summary>
[TestClass]
public sealed class RequestWalkLimitTests
{
    [TestMethod]
    public void MaxPayloadBytes_ExactlyTheLimitPasses_OneMoreIsPayloadTooLarge()
    {
        RpcParserOptions options = TestProfiles.WithLimits(TestProfiles.Strict, l => l with { MaxPayloadBytes = 64 });
        string json = """{"jsonrpc":"2.0","id":1,"method":"eth_call"}""";
        string atLimit = json + new string(' ', 64 - json.Length);
        using (WalkResult ok = WalkKit.Walk(atLimit, options))
        {
            ok.AssertSuccess();
        }

        using WalkResult over = WalkKit.Walk(atLimit + " ", options);
        over.AssertPayloadFailure(RpcParseStatus.PayloadTooLarge, 64);
    }

    [TestMethod]
    public void MaxDepth_32ContainersPass_33IsDepthExceededAtTheOffendingBracket()
    {
        // The root object is container 1, so 31 nested arrays make 32.
        using (WalkResult ok = WalkKit.Walk("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"m\",\"params\":" + WalkKit.Nest(31) + "}"))
        {
            ok.AssertSuccess();
        }

        using WalkResult deep = WalkKit.Walk("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"m\",\"params\":" + WalkKit.Nest(32) + "}");
        deep.AssertPayloadFailure(RpcParseStatus.DepthExceeded, deep.OffsetOf("[") + 31);
    }

    [TestMethod]
    public void MaxDepth_ObjectsCountTheSameAsArrays()
    {
        string open = string.Concat(Enumerable.Repeat("{\"a\":", 32));
        using WalkResult deep = WalkKit.Walk("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"m\",\"x\":" + open + "1" + new string('}', 32) + "}", TestProfiles.Compatible);
        deep.AssertPayloadFailure(RpcParseStatus.DepthExceeded, deep.OffsetOf("{\"a\":") + (31 * 5));
    }

    [TestMethod]
    public void MaxDepth_AboveTheInlineStack_UsesSeparateScratchForBothReaders()
    {
        RpcParserOptions options = TestProfiles.WithLimits(TestProfiles.Strict, l => l with { MaxDepth = 100, MaxDepthCeiling = 100 });
        foreach (string order in new[] { "method-first", "params-first" })
        {
            for (int nest = 98; nest <= 99; nest++)
            {
                string json = order == "method-first"
                    ? "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"m\",\"params\":[{\"a\":1}," + WalkKit.Nest(nest - 1) + "]}"
                    : "{\"params\":[{\"a\":1}," + WalkKit.Nest(nest - 1) + "],\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"m\"}";
                using WalkResult r = WalkKit.Walk(json, options);
                r.AssertSuccess();
            }

            string tooDeep = order == "method-first"
                ? "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"m\",\"params\":" + WalkKit.Nest(100) + "}"
                : "{\"params\":" + WalkKit.Nest(100) + ",\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"m\"}";
            using WalkResult deep = WalkKit.Walk(tooDeep, options);
            deep.AssertPayloadFailure(RpcParseStatus.DepthExceeded, deep.OffsetOf("[") + 99);
        }
    }

    [TestMethod]
    public void MaxMembersPerObject_64EnvelopeMembersPass_65IsTooManyMembers()
    {
        string Members(int unknown) => string.Concat(Enumerable.Range(0, unknown).Select(i => $",\"u{i}\":0"));
        using (WalkResult ok = WalkKit.Walk("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"m\"" + Members(61) + "}", TestProfiles.Compatible))
        {
            ok.AssertSuccess(RpcMessageFlags.UnknownMembers);
        }

        using WalkResult over = WalkKit.Walk("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"m\"" + Members(62) + "}", TestProfiles.Compatible);
        over.AssertMessage(RpcMessageStatus.TooManyMembers, "\"u61\"");
    }

    [TestMethod]
    public void MaxMembersPerObject_MembersPastTheLimitAreNotInterpreted()
    {
        string junk = string.Concat(Enumerable.Range(0, 62).Select(i => $"\"u{i}\":0,"));
        using WalkResult r = WalkKit.Walk("{\"jsonrpc\":\"2.0\",\"method\":\"m\"," + junk + "\"id\":1}", TestProfiles.Compatible);
        r.AssertMessage(RpcMessageStatus.TooManyMembers, "\"id\"");
        Assert.AreEqual(string.Empty, r.Id);
        Assert.AreEqual(RpcMessageFlags.None, r.Flags & RpcMessageFlags.Notification, "An unread id does not make a notification.");
    }

    [TestMethod]
    public void MaxMembersPerObject_AppliesToNestedOpaqueObjects()
    {
        string Object(int count) => "{" + string.Join(",", Enumerable.Range(0, count).Select(i => $"\"k{i}\":0")) + "}";
        using (WalkResult ok = WalkKit.Walk("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"m\",\"params\":[" + Object(64) + "]}"))
        {
            ok.AssertSuccess();
        }

        using WalkResult over = WalkKit.Walk("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"m\",\"params\":[" + Object(65) + "]}");
        over.AssertMessage(RpcMessageStatus.TooManyMembers, "\"k64\"");
    }

    [TestMethod]
    public void MaxIdBytes_128ByteTokenPasses_129IsIdTooLong()
    {
        string id128 = "\"" + new string('i', 126) + "\"";
        using (WalkResult ok = WalkKit.Walk("{\"jsonrpc\":\"2.0\",\"id\":" + id128 + ",\"method\":\"m\"}"))
        {
            ok.AssertSuccess();
            Assert.AreEqual(id128, ok.Id);
        }

        string id129 = "\"" + new string('i', 127) + "\"";
        using (WalkResult over = WalkKit.Walk("{\"jsonrpc\":\"2.0\",\"id\":" + id129 + ",\"method\":\"m\"}"))
        {
            over.AssertMessage(RpcMessageStatus.IdTooLong, id129);
            Assert.AreEqual(string.Empty, over.Id);
        }

        string number = new('7', 129);
        using WalkResult digits = WalkKit.Walk("{\"jsonrpc\":\"2.0\",\"id\":" + number + ",\"method\":\"m\"}");
        digits.AssertMessage(RpcMessageStatus.IdTooLong, number);
        Assert.AreEqual(RpcIdKind.Number, digits.Message.IdKind);
    }

    [TestMethod]
    public void MaxMethodBytes_128Passes_129IsMethodTooLong_CountedAfterUnescaping()
    {
        string name128 = new('m', 128);
        using (WalkResult ok = WalkKit.Walk("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"" + name128 + "\"}"))
        {
            ok.AssertSuccess();
            Assert.AreEqual(name128, ok.Method);
        }

        using (WalkResult over = WalkKit.Walk("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"" + name128 + "m\"}"))
        {
            over.AssertMessage(RpcMessageStatus.MethodTooLong, "\"mmm");
        }

        // 128 escapes of six bytes each decode to 128 bytes: within the limit although the raw token is 768 bytes.
        string escaped128 = string.Concat(Enumerable.Repeat("\\u006d", 128));
        using (WalkResult escapedOk = WalkKit.Walk("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"" + escaped128 + "\"}", TestProfiles.Compatible))
        {
            escapedOk.AssertSuccess(RpcMessageFlags.MethodEscaped);
            Assert.AreEqual(name128, escapedOk.Method);
        }

        using (WalkResult escapedOver = WalkKit.Walk("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"" + escaped128 + "m\"}", TestProfiles.Compatible))
        {
            escapedOver.AssertMessage(RpcMessageStatus.MethodTooLong, "\"\\u006d");
        }

        // Past 6 × 128 raw bytes the name is too long without decoding it, but its escapes are still checked (I8).
        string huge = string.Concat(Enumerable.Repeat("\\u006d", 129)) + "\\uDC00";
        using WalkResult hugeBad = WalkKit.Walk("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"" + huge + "\"}", TestProfiles.Compatible);
        hugeBad.AssertMessage(RpcMessageStatus.InvalidEscape, "\"\\u006d");
    }

    [TestMethod]
    public void MaxParams_16ElementsPass_17IsParamsLimitExceededAtThe17th()
    {
        string Params(int count) => "[" + string.Join(",", Enumerable.Range(100, count).Select(i => $"{{\"p\":{i}}}")) + "]";
        using (WalkResult ok = WalkKit.Walk("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"m\",\"params\":" + Params(16) + "}"))
        {
            ok.AssertSuccess();
        }

        using (WalkResult nested = WalkKit.Walk("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"m\",\"params\":[[" + string.Join(",", Enumerable.Range(0, 40)) + "]]}"))
        {
            nested.AssertSuccess();
        }

        using WalkResult over = WalkKit.Walk("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"m\",\"params\":" + Params(17) + "}");
        over.AssertMessage(RpcMessageStatus.ParamsLimitExceeded, "{\"p\":116}");
    }

    [TestMethod]
    public void MaxKeyBytes_1024Passes_1025IsKeyTooLong()
    {
        string key1024 = new('k', 1024);
        using (WalkResult ok = WalkKit.Walk("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"m\",\"params\":[{\"" + key1024 + "\":1}]}"))
        {
            ok.AssertSuccess();
        }

        using (WalkResult nested = WalkKit.Walk("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"m\",\"params\":[{\"" + key1024 + "k\":1}]}"))
        {
            nested.AssertMessage(RpcMessageStatus.KeyTooLong, "\"kkk");
        }

        using WalkResult envelope = WalkKit.Walk("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"m\",\"" + key1024 + "k\":1}", TestProfiles.Compatible);
        envelope.AssertMessage(RpcMessageStatus.KeyTooLong, "\"kkk");
    }

    [TestMethod]
    public void MaxArenaBytes_EscapedMethodThatDoesNotFit_IsArenaExhausted()
    {
        const string Json = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"eth_c\\u0061ll\"}";
        using (WalkResult ok = WalkKit.Walk(Json, TestProfiles.Compatible))
        {
            ok.AssertSuccess(RpcMessageFlags.MethodEscaped);
        }

        using WalkResult none = WalkKit.Walk(Json, TestProfiles.WithLimits(TestProfiles.Compatible, l => l with { MaxArenaBytes = 0 }));
        none.AssertMessage(RpcMessageStatus.ArenaExhausted, "\"eth_c");
        Assert.AreEqual(string.Empty, none.Method);
    }

    [TestMethod]
    public void BudgetRefusalForDuplicateKeyStorage_IsArenaExhausted()
    {
        // Two 600-byte keys need more than the set's 2,048-byte baseline; a 1-byte budget refuses the rent.
        string a = new('a', 600);
        string b = new('b', 600);
        string json = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"m\",\"params\":[{\"" + a + "\":1,\"" + b + "\":2}]}";
        using (WalkResult ok = WalkKit.Walk(json, borrowed: true))
        {
            ok.AssertSuccess();
        }

        var pool = NewPool(budget: 1);
        using (WalkResult refused = WalkKit.Walk(json, pool: pool, borrowed: true))
        {
            refused.AssertMessage(RpcMessageStatus.ArenaExhausted, "\"bbb");
        }

        Assert.AreEqual(0, pool.OutstandingBytes);
    }
}
