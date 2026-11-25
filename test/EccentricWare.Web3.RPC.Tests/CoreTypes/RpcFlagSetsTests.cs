using EccentricWare.Web3.RPC.Parsing;

namespace EccentricWare.Web3.RPC.Tests.CoreTypes;

// Spec §15.3 table (L1839-1843), transcribed as flag names. AppendixFEnumTests pins each name's bit.
[TestClass]
public sealed class RpcFlagSetsTests
{
    private static readonly string[] InspectionIncompleteNames =
    [
        "ParamsNotExtracted", "OpaqueParams", "OpaqueFoldDuplicate", "ExtraParams", "MissingParams", "ParamsScalar",
        "GrammarLenient", "TypedDataLegacy", "TypedDataDomainPrimary", "WebSocketOnlyOverHttp",
    ];

    private static readonly string[] RawForwardingUnsafeNames = ["KeyFoldVariant", "UnknownKeys", "UnknownMembers"];

    private static readonly string[] SuspiciousNames =
    [
        "MethodEscaped", "MethodFoldVariant", "MethodNotAscii", "HexPrefixUpper", "DuplicateIdInBatch", "JsonRpcInvalid",
        "TypedDataExtraMessageFields", "TypedDataImpreciseNumber", "TypedDataNoChainId", "TypedDataNoVerifyingContract",
        "AuthorizationAnyChain",
    ];

    private static readonly string[] ResourceIntensiveNames = ["CustomTracer", "TraceTimeoutOverride"];

    private static readonly string[] TenantSensitiveNames = ["TenantBoundId"];

    [TestMethod]
    public void InspectionIncomplete_MatchesSpec() => AssertSet(InspectionIncompleteNames, RpcFlagSets.InspectionIncomplete);

    [TestMethod]
    public void Suspicious_MatchesSpec() => AssertSet(SuspiciousNames, RpcFlagSets.Suspicious);

    [TestMethod]
    public void ResourceIntensive_MatchesSpec() => AssertSet(ResourceIntensiveNames, RpcFlagSets.ResourceIntensive);

    [TestMethod]
    public void TenantSensitive_MatchesSpec() => AssertSet(TenantSensitiveNames, RpcFlagSets.TenantSensitive);

    [TestMethod]
    public void RawForwardingUnsafe_WithoutDialect_MatchesSpec()
    {
        AssertSet(RawForwardingUnsafeNames, RpcFlagSets.RawForwardingUnsafe());
        Assert.AreEqual(RpcFlagSets.RawForwardingUnsafe(RpcDialect.Unknown), RpcFlagSets.RawForwardingUnsafe());
    }

    [TestMethod]
    public void RawForwardingUnsafe_Geth_OmitsKeyFoldVariantOnly()
    {
        RpcMessageFlags geth = RpcFlagSets.RawForwardingUnsafe(RpcDialect.Geth);

        AssertSet(["UnknownKeys", "UnknownMembers"], geth);
        Assert.AreEqual(RpcMessageFlags.None, geth & RpcMessageFlags.KeyFoldVariant);
        Assert.AreEqual(RpcFlagSets.RawForwardingUnsafe() & ~RpcMessageFlags.KeyFoldVariant, geth);
    }

    [TestMethod]
    [DataRow(RpcDialect.Unknown)]
    [DataRow(RpcDialect.Nethermind)]
    [DataRow(RpcDialect.Reth)]
    [DataRow(RpcDialect.Erigon)]
    [DataRow(RpcDialect.Besu)]
    [DataRow((RpcDialect)6)]
    [DataRow((RpcDialect)255)]
    public void RawForwardingUnsafe_OtherOrUndefinedDialect_KeepsFullSet(RpcDialect dialect)
    {
        // §6.6: only Geth is relaxed; an undefined value fails closed to the full set.
        AssertSet(RawForwardingUnsafeNames, RpcFlagSets.RawForwardingUnsafe(dialect));
    }

    [TestMethod]
    public void Sets_UseOnlyDefinedFlags()
    {
        RpcMessageFlags defined = Enum.GetValues<RpcMessageFlags>().Aggregate(RpcMessageFlags.None, (all, flag) => all | flag);
        RpcMessageFlags union = RpcFlagSets.InspectionIncomplete | RpcFlagSets.Suspicious | RpcFlagSets.ResourceIntensive
            | RpcFlagSets.TenantSensitive | RpcFlagSets.RawForwardingUnsafe();

        Assert.AreEqual(RpcMessageFlags.None, union & ~defined);
    }

    private static void AssertSet(string[] expectedNames, RpcMessageFlags actual)
    {
        RpcMessageFlags expected = RpcMessageFlags.None;
        foreach (string name in expectedNames)
        {
            expected |= Enum.Parse<RpcMessageFlags>(name);
        }

        Assert.AreEqual(expected, actual, $"expected {expected}, got {actual}");
        Assert.AreEqual(expectedNames.Length, (int)ulong.PopCount((ulong)actual), "flag count");
    }
}
