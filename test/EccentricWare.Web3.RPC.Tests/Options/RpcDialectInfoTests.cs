using EccentricWare.Web3.RPC.Parsing;

namespace EccentricWare.Web3.RPC.Tests.Options;

[TestClass]
public sealed class RpcDialectInfoTests
{
    public static IEnumerable<object[]> Dialects => Enum.GetValues<RpcDialect>().Select(d => new object[] { d });

    [TestMethod]
    public void Geth_IsVerifiedAgainstV1_17_10()
    {
        // Spec F10-F36, §8.2 and the Draft 0.5 corrections in Appendix E verify every geth claim against v1.17.10.
        Assert.AreEqual("geth v1.17.10", RpcDialectInfo.For(RpcDialect.Geth).VerifiedAgainst);
    }

    [TestMethod]
    public void Geth_RelaxesKeyFoldVariantOnly_AndAcceptsGoFoldKeyBytes()
    {
        RpcDialectInfo geth = RpcDialectInfo.For(RpcDialect.Geth);

        Assert.AreEqual(RpcDialect.Geth, geth.Dialect);
        Assert.AreEqual(RpcMessageFlags.KeyFoldVariant, geth.RawForwardingSafeFlags);
        Assert.IsTrue(geth.AcceptsGoFoldKeyBytes);
    }

    [TestMethod]
    [DataRow(RpcDialect.Unknown)]
    [DataRow(RpcDialect.Nethermind)]
    [DataRow(RpcDialect.Reth)]
    [DataRow(RpcDialect.Erigon)]
    [DataRow(RpcDialect.Besu)]
    public void OtherDialects_RelaxNothing_AndAreUnverified(RpcDialect dialect)
    {
        RpcDialectInfo info = RpcDialectInfo.For(dialect);

        Assert.AreEqual(dialect, info.Dialect);
        Assert.AreEqual(RpcMessageFlags.None, info.RawForwardingSafeFlags);
        Assert.IsFalse(info.AcceptsGoFoldKeyBytes);
        Assert.IsNull(info.VerifiedAgainst);
    }

    [TestMethod]
    [DynamicData(nameof(Dialects))]
    public void SafeFlags_AgreeWithRawForwardingUnsafe(RpcDialect dialect)
    {
        RpcMessageFlags full = RpcFlagSets.RawForwardingUnsafe(RpcDialect.Unknown);
        RpcDialectInfo info = RpcDialectInfo.For(dialect);

        Assert.AreEqual(info.RawForwardingSafeFlags, info.RawForwardingSafeFlags & full, "Relaxed flags must come from the unsafe set.");
        Assert.AreEqual(full & ~info.RawForwardingSafeFlags, RpcFlagSets.RawForwardingUnsafe(dialect));
    }

    [TestMethod]
    [DynamicData(nameof(Dialects))]
    public void For_ReturnsTheSameInstance(RpcDialect dialect) =>
        Assert.AreSame(RpcDialectInfo.For(dialect), RpcDialectInfo.For(dialect));

    [TestMethod]
    [DataRow((byte)6)]
    [DataRow((byte)255)]
    public void For_UndefinedDialect_FallsBackToUnknown(byte value) =>
        Assert.AreSame(RpcDialectInfo.For(RpcDialect.Unknown), RpcDialectInfo.For((RpcDialect)value));

    [TestMethod]
    [TestCategory(Allocations.Category)]
    [DoNotParallelize]
    public void For_AllocatesNothing()
    {
        _ = RpcDialectInfo.For(RpcDialect.Geth);

        long allocated = Allocations.OnThisThread(() =>
        {
            for (int i = 0; i < 1_000; i++)
            {
                _ = RpcDialectInfo.For((RpcDialect)(i % 8));
            }
        });

        Allocations.Check(() => Assert.AreEqual(0, allocated));
    }
}
