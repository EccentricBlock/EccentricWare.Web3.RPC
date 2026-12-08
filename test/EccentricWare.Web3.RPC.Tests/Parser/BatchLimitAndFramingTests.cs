using EccentricWare.Web3.RPC.Parsing;

namespace EccentricWare.Web3.RPC.Tests.Parser;

/// <summary>
/// The item limit (§6.2: stop at item MaxBatchItems + 1), the §20 DR2 statuses (<c>DuplicateId</c> per §10.3,
/// <c>MixedBatch</c> per I10), their precedence (§6.8), and no ids after a payload-level failure (§7.1).
/// </summary>
[TestClass]
public sealed class BatchLimitAndFramingTests
{
    private const string Call = """{"jsonrpc":"2.0","id":1,"method":"eth_blockNumber"}""";

    public static IEnumerable<object[]> Garbage =>
    [
        [""""{"jsonrpc":"2.0","id":101,"method":"a"}]""""],
        ["{\"jsonrpc\":"],
        ["\"unterminated"],
        ["]]]]]]"],
        [",,,,"],
        ["x"],
        ["\u0001"],
        [new string('[', 5000)],
        ["{\"a\":1,\"a\":2}] trailing"],
        [""],
        ["   "],
    ];

    [TestMethod]
    [DynamicData(nameof(Garbage))]
    public void ItemOneHundredAndOne_StopsTheWalk_AndNothingAfterItIsExamined(string after)
    {
        string json = ParserKit.Batch(100)[..^1] + ", " + after;
        foreach (string profile in new[] { "Strict", "Compatible", "Permissive" })
        {
            using Parsed p = ParserKit.Parse(json, TestProfiles.ByName(profile));
            int expected = after.Trim().Length == 0 ? json.Length : json.Length - after.Length;
            Assert.IsTrue(p.Envelope.IsBatch);
            p.AssertSingleErrorObject(RpcParseStatus.BatchTooLarge, expected);
        }
    }

    [TestMethod]
    public void ExactlyMaxBatchItems_IsAccepted()
    {
        using Parsed p = ParserKit.Parse(ParserKit.Batch(100));
        Assert.AreEqual(RpcParseStatus.Success, p.Status);
        Assert.AreEqual(100, p.Count);
        Assert.AreEqual("100", p.Id(99));
    }

    [TestMethod]
    public void LimitIsTheOption_AndNonObjectItemsCount()
    {
        RpcParserOptions three = TestProfiles.WithLimits(TestProfiles.Compatible, l => l with { MaxBatchItems = 3 });
        using (Parsed p = ParserKit.Parse("[1,2,3]", three))
        {
            Assert.AreEqual(RpcParseStatus.Success, p.Status);
            Assert.AreEqual(3, p.Count);
        }

        using (Parsed p = ParserKit.Parse("[1,2,3 ,\n 4 x", three))
        {
            p.AssertSingleErrorObject(RpcParseStatus.BatchTooLarge, p.OffsetOf("4"));
        }

        using (Parsed p = ParserKit.Parse("[[1],{\"a\":[]},null,{}]", three))
        {
            p.AssertSingleErrorObject(RpcParseStatus.BatchTooLarge, p.OffsetOf("{}"));
        }
    }

    [TestMethod]
    public void InvalidUtf8AfterTheLimit_IsStillInvalidUtf8()
    {
        // I1 runs over the whole body before the walk (§6.1 pipeline), so only the tokeniser stops at the limit.
        byte[] payload = [.. TestPayloads.Utf8(ParserKit.Batch(100)[..^1] + ", \""), 0xFF, .. TestPayloads.Utf8("\"]")];
        using Parsed p = ParserKit.Parse(ParserKit.Parser(), payload);
        p.AssertSingleErrorObject(RpcParseStatus.InvalidUtf8, payload.Length - 3);
    }

    [TestMethod]
    [DataRow("1", "1.0")]
    [DataRow("1", "1e0")]
    [DataRow("1", "10E-1")]
    [DataRow("1", "0.1e1")]
    [DataRow("1", "100e-2")]
    [DataRow("0", "-0")]
    [DataRow("0", "-0.0e7")]
    [DataRow("18446744073709551616", "1.8446744073709551616e19")]
    [DataRow("-12.5", "-125e-1")]
    [DataRow("1e100000000000000000000", "10e99999999999999999999")]
    [DataRow("1e-100000000000000000000", "0.1e-99999999999999999999")]
    [DataRow("123e999999999999999999", "1.23e1000000000000000001")]
    [DataRow("\"a\"", "\"\\u0061\"")]
    [DataRow("\"a/b\"", "\"a\\/b\"")]
    [DataRow("\"é\"", "\"\\u00e9\"")]
    [DataRow("\"😀\"", "\"\\ud83d\\ude00\"")]
    [DataRow("\"\"", "\"\"")]
    public void EqualIds_AreDuplicateId_InStrict_AndFlaggedEverywhere(string first, string second)
    {
        string json = $$"""[{"jsonrpc":"2.0","id":{{first}},"method":"a"},{"jsonrpc":"2.0","id":2.5,"method":"b"},{"jsonrpc":"2.0","method":"n"},{"jsonrpc":"2.0","id":{{second}},"method":"c"}]""";
        RpcParserOptions strict = RpcParserOptions.Default with { Profile = RpcProfile.Strict with { AllowNonIntegralId = true } };
        using (Parsed p = ParserKit.Parse(json, strict))
        {
            p.AssertBatchStatus(RpcParseStatus.DuplicateId, 3, p.OffsetOf(second, first == second ? 1 : 0), 4);
            AssertDuplicateFlags(p, 0, 3);
            for (int i = 0; i < 4; i++)
            {
                Assert.AreEqual(RpcMessageStatus.Success, p[i].Status, "DuplicateId keeps every item valid (§20 DR2)");
            }

            Assert.AreEqual(second, p.Id(3), "an offending item keeps its id");
        }

        foreach (string profile in new[] { "Compatible", "Permissive" })
        {
            using Parsed p = ParserKit.Parse(json, TestProfiles.ByName(profile));
            Assert.AreEqual(RpcParseStatus.Success, p.Status, profile);
            AssertDuplicateFlags(p, 0, 3);
        }
    }

    [TestMethod]
    [DataRow("1", "-1")]
    [DataRow("1", "\"1\"")]
    [DataRow("10", "1")]
    [DataRow("1e1", "1e2")]
    [DataRow("1e100000000000000000000", "1e100000000000000000001")]
    [DataRow("1e-100000000000000000000", "1e100000000000000000000")]
    [DataRow("0.5", "5")]
    [DataRow("\"a\"", "\"A\"")]
    [DataRow("\"a\"", "\"a \"")]
    [DataRow("\"1\"", "1")]
    public void DifferentIds_AreNotDuplicates(string first, string second)
    {
        string json = $$"""[{"jsonrpc":"2.0","id":{{first}},"method":"a"},{"jsonrpc":"2.0","id":{{second}},"method":"c"}]""";
        RpcParserOptions strict = RpcParserOptions.Default with { Profile = RpcProfile.Strict with { AllowNonIntegralId = true } };
        using Parsed p = ParserKit.Parse(json, strict);
        Assert.AreEqual(RpcParseStatus.Success, p.Status);
        AssertDuplicateFlags(p);
    }

    [TestMethod]
    public void NullIds_AreEqual_AndUnexposedIdsTakeNoPart()
    {
        using (Parsed p = ParserKit.Parse("""[{"jsonrpc":"2.0","id":null,"method":"a"},{"jsonrpc":"2.0","id":null,"method":"b"}]""", TestProfiles.Compatible))
        {
            Assert.AreEqual(RpcParseStatus.Success, p.Status);
            AssertDuplicateFlags(p, 0, 1);
        }

        RpcParserOptions rejecting = TestProfiles.Compatible with { Profile = RpcProfile.Compatible with { AllowDuplicateBatchIds = false } };
        using (Parsed p = ParserKit.Parse("""[{"jsonrpc":"2.0","id":null,"method":"a"},{"jsonrpc":"2.0","id":null,"method":"b"}]""", rejecting))
        {
            p.AssertBatchStatus(RpcParseStatus.DuplicateId, 1, p.OffsetOf("null", 1), 2);
        }

        // Ids that failed their own checks are not echoed, so they cannot collide (I9, §7.1).
        using (Parsed p = ParserKit.Parse("""[{"jsonrpc":"2.0","id":[1],"method":"a"},{"jsonrpc":"2.0","id":[1],"method":"b"},{"jsonrpc":"2.0","id":7,"id":7,"method":"c"},{"jsonrpc":"2.0","id":7,"method":"d"}]""", rejecting))
        {
            Assert.AreEqual(RpcParseStatus.Success, p.Status);
            AssertDuplicateFlags(p);
        }
    }

    [TestMethod]
    public void ManyEqualIds_FlagEveryItem_AndReportTheFirstRepeat()
    {
        string json = ParserKit.Batch(100, i => $$"""{"jsonrpc":"2.0","id":{{(i % 2 == 0 ? "\"x\"" : "\"y\"")}},"method":"m"}""");
        using Parsed p = ParserKit.Parse(json);
        p.AssertBatchStatus(RpcParseStatus.DuplicateId, 2, p.OffsetOf("\"y\"", 1), 100);
        AssertDuplicateFlags(p, [.. Enumerable.Range(0, 100)]);
    }

    [TestMethod]
    [DataRow("Strict", RpcParseStatus.InvalidItem)]
    [DataRow("Compatible", RpcParseStatus.MixedBatch)]
    [DataRow("Permissive", RpcParseStatus.MixedBatch)]
    public void ResponseItem_IsMixedBatch_AlongsideI12(string profile, RpcParseStatus expected)
    {
        const string Json = "[" + Call + """,{"jsonrpc":"2.0","id":2,"method":"a","error":{"code":1,"message":"x"}},{"jsonrpc":"2.0","method":"n"}]""";
        using Parsed p = ParserKit.Parse(Json, TestProfiles.ByName(profile));
        int offset = p.OffsetOf("\"error\"");
        p.AssertBatchStatus(expected, 1, offset, 3);
        Assert.AreEqual((RpcMessageStatus.ForbiddenMember, offset), p.Envelope.GetMessageError(1));
        Assert.AreEqual(RpcMessageStatus.Success, p[0].Status);
        Assert.AreEqual(RpcMessageKind.Notification, p[2].Kind);
    }

    [TestMethod]
    public void BatchStatuses_FollowPrecedence()
    {
        // Strict: an invalid item (30) outranks a mixed batch (31) and duplicate ids (32).
        const string Mixed = "[" + Call + "," + Call + """,{"jsonrpc":"2.0","id":3,"result":1}]""";
        using (Parsed p = ParserKit.Parse(Mixed))
        {
            p.AssertBatchStatus(RpcParseStatus.InvalidItem, 2, p.OffsetOf("{\"jsonrpc\"", 2), 3);
            AssertDuplicateFlags(p, 0, 1);
        }

        // Compatible rejecting duplicates: MixedBatch (31) outranks DuplicateId (32).
        RpcParserOptions rejecting = TestProfiles.Compatible with { Profile = RpcProfile.Compatible with { AllowDuplicateBatchIds = false } };
        using (Parsed p = ParserKit.Parse(Mixed, rejecting))
        {
            p.AssertBatchStatus(RpcParseStatus.MixedBatch, 2, p.OffsetOf("\"result\""), 3);
        }

        using (Parsed p = ParserKit.Parse("[" + Call + "," + Call + "]", rejecting))
        {
            p.AssertBatchStatus(RpcParseStatus.DuplicateId, 1, p.OffsetOf("1,", 1), 2);
        }
    }

    [TestMethod]
    [DataRow("[" + Call + "] x", "x")]
    [DataRow("[" + Call + "]{}", "{}")]
    [DataRow("[" + Call + "," + Call + "]\n[]", "[]")]
    [DataRow("[" + Call + ",1] 7", "7")]
    public void TrailingContent_StripsEveryWalkedId(string json, string trailing)
    {
        foreach (string profile in new[] { "Strict", "Compatible", "Permissive" })
        {
            using Parsed p = ParserKit.Parse(json, TestProfiles.ByName(profile));
            p.AssertSingleErrorObject(RpcParseStatus.TrailingContent, json.Length - trailing.Length);
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => p.Envelope.GetIdToken(0));
        }
    }

    [TestMethod]
    [TestCategory(Allocations.Category)]
    [DoNotParallelize]
    public void IdScratch_IsClearedAfterTheWalk()
    {
        // §5.5: nothing derived from the request stays on the pooled state.
        global::EccentricWare.Web3.RPC.Buffers.RpcBufferPool pool = NewPool(capacity: 1);
        RpcParser parser = ParserKit.Parser(pool: pool);
        using (Parsed p = ParserKit.Parse(parser, TestPayloads.Utf8(ParserKit.Batch(20, i => $$"""{"jsonrpc":"2.0","id":{{i % 3}},"method":"m"}"""))))
        {
            Assert.AreEqual(RpcParseStatus.DuplicateId, p.Status);
        }

        // The hash slots, read through the accessor the walk uses, which does not clear them and allocates only when
        // the slots are fewer than asked for. The table holds only message indices, and IdTable clears it on every use.
        Assert.IsTrue(pool.EnvelopeStates.TryRent(out global::EccentricWare.Web3.RPC.Buffers.EnvelopeState? state));
        long allocated;
        Span<int> hashes;
        using (GcFreeWindow window = GcFreeWindow.Open())
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            hashes = state.WalkScratch!.IdHashes(20);
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            window.AssertHeld("IdHashes");
        }

        Allocations.Check(() => Assert.AreEqual(0, allocated, "the walk used the id hash slots for its 20 items"));
        Assert.AreEqual(-1, hashes.IndexOfAnyExcept(0), "id hashes left on the pooled state");
        pool.EnvelopeStates.Return(state);
    }

    private static void AssertDuplicateFlags(Parsed p, params int[] flagged)
    {
        for (int i = 0; i < p.Count; i++)
        {
            bool expected = flagged.Contains(i);
            Assert.AreEqual(expected, (p[i].Flags & RpcMessageFlags.DuplicateIdInBatch) != 0, $"DuplicateIdInBatch on message {i}");
        }
    }
}
