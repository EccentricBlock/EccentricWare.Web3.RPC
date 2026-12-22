using System.Text;
using EccentricWare.Web3.RPC.Methods;

namespace EccentricWare.Web3.RPC.Tests.Options;

[TestClass]
public sealed class RpcMethodRegistryTests
{
    public static IEnumerable<object[]> Names =>
    [
        ["eth_call"],
        ["eth_sendRawTransaction"],
        ["eth_subscribe"],
        ["debug_traceTransaction"],
        ["engine_newPayloadV4"],
        ["Eth_Call"],
        [""],
        ["ſomething"],
        [new string('x', 4096)],
    ];

    [TestMethod]
    public void Build_ReturnsEmptyRegistry_WithDistinctIdentity()
    {
        RpcMethodRegistryBuilder builder = new();
        RpcMethodRegistry first = builder.Build();
        RpcMethodRegistry second = builder.Build();

        Assert.AreEqual(0, first.Count);
        Assert.AreNotSame(first, second);
    }

    [TestMethod]
    [DynamicData(nameof(Names))]
    public void Lookup_MissesEveryName_AndReturnsTheUnmatchedRow(string name)
    {
        RpcMethodRegistry registry = new RpcMethodRegistryBuilder().Build();

        bool found = registry.TryLookup(Encoding.UTF8.GetBytes(name), out RpcMethodMatch match);

        Assert.IsFalse(found);
        Assert.AreEqual(RpcMethodMatch.Unmatched, match);
    }

    [TestMethod]
    public void UnmatchedRow_MatchesSpecNoneRow()
    {
        // §8.3, row (none): Unknown | High | High | MethodId 0, no descriptor. Every §8.3 row carries Unlisted.
        // Unmatched methods also get OpaqueParams: with no descriptor, no schema checks their params.
        RpcMethodMatch match = RpcMethodMatch.Unmatched;

        Assert.AreEqual(RpcMethodId.None, match.Id);
        Assert.AreEqual(0, match.Id.Value);
        Assert.AreEqual(RpcIntent.Unknown, match.Intent);
        Assert.AreEqual(RpcCost.High, match.Cost);
        Assert.AreEqual(RpcRiskLevel.High, match.RiskLevel);
        Assert.AreEqual(RpcMethodFlags.Unlisted, match.MethodFlags);
        Assert.AreEqual(RpcMessageFlags.OpaqueParams, match.MessageFlags);
        Assert.AreEqual(RpcMessageFlags.OpaqueParams, match.MessageFlags & RpcFlagSets.InspectionIncomplete);
    }

    [TestMethod]
    [TestCategory(Allocations.Category)]
    [DoNotParallelize]
    public void Lookup_OnSpanSlices_AllocatesNothing()
    {
        RpcMethodRegistry registry = new RpcMethodRegistryBuilder().Build();
        byte[] payload = "{\"method\":\"eth_call\"}"u8.ToArray();
        _ = registry.TryLookup(payload.AsSpan(11, 8), out _);

        long allocated = Allocations.OnThisThread(() =>
        {
            for (int i = 0; i < 1_000; i++)
            {
                _ = registry.TryLookup(payload.AsSpan(11, 8), out _);
            }
        });

        Allocations.Check(() => Assert.AreEqual(0, allocated));
    }
}
