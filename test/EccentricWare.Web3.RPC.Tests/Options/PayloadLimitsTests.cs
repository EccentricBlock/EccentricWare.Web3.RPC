namespace EccentricWare.Web3.RPC.Tests.Options;

/// <summary>The per-direction limits ingest takes from the options (§5.6, §6.2).</summary>
[TestClass]
public sealed class PayloadLimitsTests
{
    [TestMethod]
    public void PayloadLimits_FollowTheDirection()
    {
        RpcOptions options = RpcOptions.Default;

        Assert.AreEqual((options.Request.Limits.MaxPayloadBytes, options.Request.Limits.MaxArenaBytes), options.PayloadLimits(RpcDirection.ClientToServer));
        Assert.AreEqual((options.Response.Limits.MaxPayloadBytes, options.Response.Limits.MaxArenaBytes), options.PayloadLimits(RpcDirection.ServerToClient));
        Assert.AreNotEqual(options.PayloadLimits(RpcDirection.ClientToServer), options.PayloadLimits(RpcDirection.ServerToClient), "the defaults differ, so a swap would show");
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => options.PayloadLimits((RpcDirection)0));
    }
}
