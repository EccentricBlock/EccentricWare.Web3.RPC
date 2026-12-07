using EccentricWare.Web3.RPC.Parsing;

namespace EccentricWare.Web3.RPC.Tests.Walk;

/// <summary>§6.1 duplicates at every depth (I5, I7), F10, and §6.6 dialects for non-ASCII keys (I13).</summary>
[TestClass]
public sealed class RequestWalkDuplicateAndDialectTests
{
    [TestMethod]
    [DataRow("jsonrpc", "\"2.0\"")]
    [DataRow("id", "2")]
    [DataRow("method", "\"eth_call\"")]
    [DataRow("params", "[]")]
    public void EnvelopeDuplicate_OfEachKnownMember_IsDuplicateMember(string member, string value)
    {
        string json = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"eth_call\",\"params\":[]," + "\"" + member + "\":" + value + "}";
        foreach (RpcParserOptions options in new[] { TestProfiles.Strict, TestProfiles.Compatible, TestProfiles.Permissive })
        {
            using WalkResult r = WalkKit.Walk(json, options);
            r.AssertMessage(RpcMessageStatus.DuplicateMember, "\"" + member + "\"", 1);
        }
    }

    [TestMethod]
    public void EnvelopeDuplicate_OfAnUnknownMember_IsDuplicateMemberEvenWhenUnknownMembersAreAllowed()
    {
        using WalkResult r = WalkKit.Walk("""{"jsonrpc":"2.0","id":1,"method":"a","x":1,"x":2}""", TestProfiles.Permissive);
        r.AssertMessage(RpcMessageStatus.DuplicateMember, "\"x\"", 1);
    }

    [TestMethod]
    public void F10_NullDuplicateOfMethod_IsDuplicateMember()
    {
        foreach (RpcParserOptions options in new[] { TestProfiles.Strict, TestProfiles.Compatible, TestProfiles.Permissive })
        {
            using WalkResult r = WalkKit.Walk("""{"method":"eth_sendRawTransaction","method":null}""", options);
            r.AssertMessage(RpcMessageStatus.DuplicateMember, "\"method\"", 1);
            Assert.AreEqual(RpcMessageKind.Invalid, r.Message.Kind);
        }
    }

    [TestMethod]
    public void F10_DuplicateParams_IsDuplicateMemberAndKeepsOneRange()
    {
        using WalkResult r = WalkKit.Walk("""{"jsonrpc":"2.0","id":1,"method":"eth_call","params":["0x01"],"params":["0x02","x"]}""", TestProfiles.Permissive);
        r.AssertMessage(RpcMessageStatus.DuplicateMember, "\"params\"", 1);

        // geth takes the last duplicate (F10), so neither params may be exposed; nor the method of a failed message.
        Assert.IsTrue(r.Message.ValueRange.IsEmpty, "a failed message exposes no params");
        Assert.AreEqual(RpcParamsShape.Absent, r.Message.ParamsShape);
        Assert.AreEqual(string.Empty, r.Method);
        Assert.AreEqual("1", r.Id, "a valid id is still exposed for the error reply (§7.1)");
    }

    [TestMethod]
    public void NestedDuplicate_AtEveryDepthTheLimitAllows_IsDuplicateKeyAtItsOffset()
    {
        // The object's '{' sits at depth d (root = 0), so depth 31 is the 32nd container: the deepest allowed.
        for (int depth = 1; depth <= 31; depth++)
        {
            // A child object reuses the name; at depth 31 there is no room for the child.
            string inner = depth < 31 ? "{\"a\":1,\"b\":{\"a\":0},\"a\":2}" : "{\"a\":1,\"b\":0,\"a\":2}";
            string value = string.Concat(Enumerable.Repeat("[", depth - 1)) + inner + string.Concat(Enumerable.Repeat("]", depth - 1));
            string json = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"m\",\"params\":" + value + "}";
            foreach (RpcParserOptions options in new[] { WalkKit.StrictObjectParams, TestProfiles.Permissive })
            {
                using WalkResult r = WalkKit.Walk(json, options);
                Assert.AreEqual(RpcParseStatus.Success, r.Error.Status, $"depth {depth}");
                r.AssertMessage(RpcMessageStatus.DuplicateKey, "\"a\"", depth < 31 ? 2 : 1);
            }
        }
    }

    [TestMethod]
    public void NestedDuplicate_InAChainOfObjects_IsFoundAtEachLevel()
    {
        // {"x":{"x":{ ... {"a":1,"a":2} ... }}}: equal names in different objects are fine; only the innermost pair clashes.
        for (int depth = 1; depth <= 31; depth++)
        {
            string open = string.Concat(Enumerable.Repeat("{\"x\":", depth - 1));
            string close = new('}', depth - 1);
            string json = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"m\",\"params\":" + open + "{\"x\":1,\"a\":1,\"a\":2}" + close + "}";
            using WalkResult r = WalkKit.Walk(json, WalkKit.StrictObjectParams);
            r.AssertMessage(RpcMessageStatus.DuplicateKey, "\"a\"", 1);
        }
    }

    [TestMethod]
    public void SiblingAndParentObjects_DoNotShareTheirSets()
    {
        using (WalkResult siblings = WalkKit.Walk("""{"jsonrpc":"2.0","id":1,"method":"m","params":[{"a":1},{"a":1},[{"a":1}]]}"""))
        {
            siblings.AssertSuccess();
        }

        using (WalkResult parentAfterChild = WalkKit.Walk("""{"jsonrpc":"2.0","id":1,"method":"m","params":[{"a":{"b":1},"b":2}]}"""))
        {
            parentAfterChild.AssertSuccess();
        }

        using WalkResult duplicateAfterChild = WalkKit.Walk("""{"jsonrpc":"2.0","id":1,"method":"m","params":[{"a":{"a":1,"b":{"c":1}},"a":2}]}""");
        duplicateAfterChild.AssertMessage(RpcMessageStatus.DuplicateKey, "\"a\"", 2);
    }

    [TestMethod]
    public void HashedPath_FindsDuplicatesPastTheLinearLimit()
    {
        string keys = string.Join(",", Enumerable.Range(0, 30).Select(i => $"\"k{i}\":{i}"));
        string json = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"a\",\"params\":[{" + keys + ",\"k20\":0}]}";
        using WalkResult r = WalkKit.Walk(json);
        r.AssertMessage(RpcMessageStatus.DuplicateKey, "\"k20\"", 1);

        using WalkResult fold = WalkKit.Walk(json.Replace(",\"k20\":0", ",\"K20\":0", StringComparison.Ordinal), TestProfiles.Compatible);
        fold.AssertSuccess(RpcMessageFlags.OpaqueFoldDuplicate);
    }

    [TestMethod]
    [DataRow("x", "Compatible")]
    [DataRow("result", "Strict")]
    [DataRow("error", "Strict")]
    public void DuplicatesInsideOtherOpaqueRegions_AreDetected(string member, string profile)
    {
        string json = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"a\",\"" + member + "\":{\"q\":[{\"z\":1,\"z\":2}]}}";
        using WalkResult r = WalkKit.Walk(json, TestProfiles.ByName(profile));
        r.AssertMessage(RpcMessageStatus.DuplicateKey, "\"z\"", 1);
    }

    [TestMethod]
    public void DuplicateInsideParams_BeforeMethod_IsStillDetected()
    {
        using WalkResult r = WalkKit.Walk("""{"params":[{"a":1,"a":2}],"jsonrpc":"2.0","id":1,"method":"m"}""");
        r.AssertMessage(RpcMessageStatus.DuplicateKey, "\"a\"", 1);
    }

    [TestMethod]
    [DataRow("xſ")]
    [DataRow("x<KELVIN>")]
    [DataRow("x\\u017f")]
    [DataRow("x\\u212a")]
    public void GoFoldRunesInAnUnknownKey_AreNonAsciiUnderUnknownButAcceptedUnderGeth(string key)
    {
        // Built at run time: editors normalise U+212A KELVIN SIGN to an ASCII K.
        key = key.Replace("<KELVIN>", "\u212A", StringComparison.Ordinal);
        string json = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"a\",\"" + key + "\":1}";
        using (WalkResult unknown = WalkKit.Walk(json, TestProfiles.Compatible))
        {
            unknown.AssertMessage(RpcMessageStatus.NonAsciiKey, "\"" + key + "\"");
        }

        using WalkResult geth = WalkKit.Walk(json, TestProfiles.Compatible with { Dialect = RpcDialect.Geth });
        geth.AssertSuccess(RpcMessageFlags.UnknownMembers);
    }

    [TestMethod]
    [DataRow("xé")]
    [DataRow("x\\u00e9")]
    [DataRow("xı")]
    [DataRow("xİ")]
    [DataRow("x\\ud83d\\ude00")]
    public void OtherNonAsciiKeys_AreNonAsciiUnderEveryDialect(string key)
    {
        string json = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"a\",\"" + key + "\":1}";
        foreach (RpcDialect dialect in Enum.GetValues<RpcDialect>())
        {
            using WalkResult r = WalkKit.Walk(json, TestProfiles.Compatible with { Dialect = dialect });
            r.AssertMessage(RpcMessageStatus.NonAsciiKey, "\"" + key + "\"");
        }
    }

    [TestMethod]
    public void Dialects_NeverRelaxInvariants()
    {
        string[] vectors =
        [
            """{"jsonrpc":"2.0","id":1,"method":"a","paramſ":[]}""",
            """{"jsonrpc":"2.0","id":1,"method":"a","Method":"b"}""",
            """{"jsonrpc":"2.0","id":1,"method":"a","params":[{"k":1,"k":2}]}""",
            """{"jsonrpc":"2.0","id":1,"method":"a","result":1}""",
        ];

        foreach (string json in vectors)
        {
            using WalkResult baseline = WalkKit.Walk(json, TestProfiles.Permissive);
            foreach (RpcDialect dialect in Enum.GetValues<RpcDialect>())
            {
                using WalkResult r = WalkKit.Walk(json, TestProfiles.Permissive with { Dialect = dialect });
                Assert.AreEqual(baseline.Status, r.Status, $"{dialect}: {json}");
                Assert.AreNotEqual(RpcMessageStatus.Success, r.Status);
            }
        }
    }
}
