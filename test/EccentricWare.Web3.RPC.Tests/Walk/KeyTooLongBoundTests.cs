using EccentricWare.Web3.RPC.Buffers;
using EccentricWare.Web3.RPC.Tests.Envelope;

namespace EccentricWare.Web3.RPC.Tests.Walk;

/// <summary>
/// §6.2 bounds the super-linear duplicate check: once a message records <c>KeyTooLong</c>, no later key is stored or
/// compared, because nothing the check finds can outrank it (§6.8). Long fold-equal keys would otherwise cost
/// comparisons quadratic in the member count times the key length, and storage charged to the budget.
/// </summary>
[TestClass]
public sealed class KeyTooLongBoundTests
{
    // 60 keys of 2 KiB that fold to the same name: "aaa…", "Aaa…", "aAa…", …
    private static string FoldEqualLongKeys(int count, int length) =>
        "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"m\",\"params\":[{" +
        string.Join(",", Enumerable.Range(0, count).Select(i => "\"" + Variant(i, length) + "\":" + i)) + "}]}";

    private static string Variant(int i, int length)
    {
        char[] key = new string('a', length).ToCharArray();
        for (int bit = 0; bit < 8; bit++)
        {
            if ((i & (1 << bit)) != 0)
            {
                key[bit] = 'A';
            }
        }

        return new string(key);
    }

    [TestMethod]
    public void LongKeysAfterKeyTooLong_AreNeitherStoredNorCharged()
    {
        byte[] payload = WalkKit.Utf8(FoldEqualLongKeys(60, 2_048));
        RpcBufferPool pool = EnvelopeTestKit.NewPool(budget: 16 * 1_024);

        using WalkResult r = WalkKit.Walk(payload, WalkKit.Compatible, pool, borrowed: true);

        r.AssertMessage(RpcMessageStatus.KeyTooLong, "\"aaaa");
        Assert.IsFalse(r.State.BudgetRefused, "storing 60 long keys would have needed far more than the budget");
        Assert.AreEqual(0, pool.OutstandingBytes);
    }

    [TestMethod]
    public void StatusesStayFailClosed_AfterTheCheckStops()
    {
        // A later exact duplicate is not looked for; the message still fails, with the higher-precedence KeyTooLong.
        string longKey = new('k', 1_025);
        using (WalkResult r = WalkKit.Walk("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"m\",\"params\":[{\"" + longKey + "\":1,\"a\":1,\"a\":2}]}", WalkKit.Permissive))
        {
            r.AssertMessage(RpcMessageStatus.KeyTooLong, "\"kkk");
        }

        // Members are still counted, so TooManyMembers, which outranks KeyTooLong, is still found.
        string many = string.Join(",", Enumerable.Range(0, 70).Select(i => $"\"k{i}\":{i}"));
        using (WalkResult r = WalkKit.Walk("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"m\",\"params\":[{\"" + longKey + "\":0," + many + "}]}", WalkKit.Permissive))
        {
            r.AssertMessage(RpcMessageStatus.TooManyMembers, "\"k63\"");
        }

        // The envelope members are still interpreted after the stop, and the message stays failed and hidden.
        using (WalkResult r = WalkKit.Walk("{\"" + longKey + "\":1,\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"a\",\"method\":\"b\"}", WalkKit.Permissive))
        {
            r.AssertMessage(RpcMessageStatus.KeyTooLong, 1);
            Assert.AreEqual(string.Empty, r.Method);
            Assert.AreEqual("1", r.Id);
        }
    }
}
