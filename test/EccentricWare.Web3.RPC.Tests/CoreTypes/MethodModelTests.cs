using EccentricWare.Web3.RPC.Methods;

namespace EccentricWare.Web3.RPC.Tests.CoreTypes;

[TestClass]
public sealed class MethodModelTests
{
    [TestMethod]
    public void ParamSchema_Empty_HasNoPositions()
    {
        RpcParamSchema schema = new();

        Assert.AreEqual(0, schema.MinCount);
        Assert.AreEqual(0, schema.MaxCount);
        Assert.IsTrue(schema.Entries.IsEmpty);
    }

    [TestMethod]
    public void ParamSchema_AllRequired_MinEqualsMax()
    {
        RpcParamSchema schema = new(new RpcParamEntry(RpcParamKind.Address), new RpcParamEntry(RpcParamKind.BlockId));

        Assert.AreEqual(2, schema.MinCount);
        Assert.AreEqual(2, schema.MaxCount);
        Assert.AreEqual(RpcParamKind.Address, schema.Entries[0].Kind);
        Assert.AreEqual(RpcParamKind.BlockId, schema.Entries[1].Kind);
    }

    [TestMethod]
    public void ParamSchema_TrailingOptional_CountsLeadingRequired()
    {
        // eth_call: [CallObject, BlockId?, StateOverride?, BlockOverrides?]
        RpcParamSchema schema = new(
            new RpcParamEntry(RpcParamKind.CallObject),
            new RpcParamEntry(RpcParamKind.BlockId, Optional: true),
            new RpcParamEntry(RpcParamKind.StateOverride, Optional: true),
            new RpcParamEntry(RpcParamKind.BlockOverrides, Optional: true));

        Assert.AreEqual(1, schema.MinCount);
        Assert.AreEqual(4, schema.MaxCount);
    }

    [TestMethod]
    public void ParamSchema_AllOptional_MinIsZero()
    {
        RpcParamSchema schema = new(new RpcParamEntry(RpcParamKind.Opaque, Optional: true), new RpcParamEntry(RpcParamKind.Opaque, Optional: true));

        Assert.AreEqual(0, schema.MinCount);
        Assert.AreEqual(2, schema.MaxCount);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    public void ParamSchema_RequiredAfterOptional_Throws(int optionalIndex)
    {
        RpcParamEntry[] entries =
        [
            new(RpcParamKind.Address, Optional: optionalIndex == 0),
            new(RpcParamKind.Hash32, Optional: optionalIndex == 1),
            new(RpcParamKind.Bool),
        ];

        ArgumentException exception = Assert.ThrowsExactly<ArgumentException>(() => new RpcParamSchema(entries));

        Assert.AreEqual("entries", exception.ParamName);
    }

    [TestMethod]
    [DataRow((byte)34)]
    [DataRow((byte)199)]
    [DataRow((byte)240)]
    [DataRow((byte)255)]
    public void ParamSchema_UndefinedKind_Throws(byte kind)
    {
        ArgumentOutOfRangeException exception = Assert.ThrowsExactly<ArgumentOutOfRangeException>(
            () => new RpcParamSchema(new RpcParamEntry(RpcParamKind.Address), new RpcParamEntry((RpcParamKind)kind)));

        Assert.AreEqual("entries", exception.ParamName);
    }

    [TestMethod]
    [DataRow((byte)0)]
    [DataRow((byte)33)]
    [DataRow((byte)200)]
    [DataRow((byte)239)]
    public void ParamSchema_DefinedOrReservedSolanaKind_IsAccepted(byte kind)
    {
        RpcParamSchema schema = new(new RpcParamEntry((RpcParamKind)kind));

        Assert.AreEqual((RpcParamKind)kind, schema.Entries[0].Kind);
    }

    [TestMethod]
    public void ParamSchema_255Positions_IsTheMaximum()
    {
        // ParamIndex is a byte and 255 means "not positional", so positions run from 0 to 254.
        RpcParamEntry[] entries = Enumerable.Repeat(new RpcParamEntry(RpcParamKind.Opaque), 255).ToArray();

        Assert.AreEqual(255, new RpcParamSchema(entries).MaxCount);

        RpcParamEntry[] tooMany = Enumerable.Repeat(new RpcParamEntry(RpcParamKind.Opaque), 256).ToArray();
        ArgumentOutOfRangeException exception = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new RpcParamSchema(tooMany));
        Assert.AreEqual("entries", exception.ParamName);
    }

    [TestMethod]
    public void ParamSchema_CopiesEntries()
    {
        RpcParamEntry[] entries = [new(RpcParamKind.Address)];
        RpcParamSchema schema = new(entries);

        entries[0] = new RpcParamEntry(RpcParamKind.Secret);

        Assert.AreEqual(RpcParamKind.Address, schema.Entries[0].Kind);
    }

    [TestMethod]
    public void ParamSchema_Equality_ComparesEntriesInOrder()
    {
        RpcParamSchema a = new(new RpcParamEntry(RpcParamKind.Address), new RpcParamEntry(RpcParamKind.BlockId, true));
        RpcParamSchema same = new(new RpcParamEntry(RpcParamKind.Address), new RpcParamEntry(RpcParamKind.BlockId, true));
        RpcParamSchema reordered = new(new RpcParamEntry(RpcParamKind.BlockId), new RpcParamEntry(RpcParamKind.Address, true));
        RpcParamSchema requiredInstead = new(new RpcParamEntry(RpcParamKind.Address), new RpcParamEntry(RpcParamKind.BlockId));

        Assert.IsTrue(a.Equals(same));
        Assert.IsTrue(a.Equals((object)same));
        Assert.AreEqual(a.GetHashCode(), same.GetHashCode());
        Assert.IsFalse(a.Equals(reordered));
        Assert.IsFalse(a.Equals(requiredInstead));
        Assert.IsFalse(a.Equals(null));
        Assert.IsFalse(a.Equals((object)"schema"));
        Assert.IsTrue(new RpcParamSchema().Equals(new RpcParamSchema()));
    }

    [TestMethod]
    public void ResultSchema_IsValueRecord()
    {
        RpcResultSchema trace = new(RpcResultSchemaKind.Trace, nullable: false, maxDepth: 2100);

        Assert.AreEqual(RpcResultSchemaKind.Trace, trace.Kind);
        Assert.IsFalse(trace.Nullable);
        Assert.AreEqual(2100, trace.MaxDepth);
        Assert.AreEqual(new RpcResultSchema(RpcResultSchemaKind.Trace, false, 2100), trace);
        Assert.AreEqual(new RpcResultSchema(RpcResultSchemaKind.Trace, false, 2100).GetHashCode(), trace.GetHashCode());
        Assert.AreNotEqual(new RpcResultSchema(RpcResultSchemaKind.Trace, true, 2100), trace);
        Assert.AreNotEqual(new RpcResultSchema(RpcResultSchemaKind.Trace, false, 2101), trace);
        Assert.AreNotEqual(new RpcResultSchema(RpcResultSchemaKind.Block, false, 2100), trace);
    }

    [TestMethod]
    [DataRow((byte)0, 1)]
    [DataRow((byte)28, 1)]
    [DataRow((byte)11, 4096)]
    [DataRow((byte)25, int.MaxValue)]
    public void ResultSchema_DefinedKindAndPositiveDepth_IsAccepted(byte kind, int maxDepth)
    {
        RpcResultSchema schema = new((RpcResultSchemaKind)kind, nullable: true, maxDepth);

        Assert.AreEqual((RpcResultSchemaKind)kind, schema.Kind);
        Assert.IsTrue(schema.Nullable);
        Assert.AreEqual(maxDepth, schema.MaxDepth);
    }

    [TestMethod]
    [DataRow((byte)29)]
    [DataRow((byte)200)]
    [DataRow((byte)255)]
    public void ResultSchema_UndefinedKind_Throws(byte kind)
    {
        ArgumentOutOfRangeException exception = Assert.ThrowsExactly<ArgumentOutOfRangeException>(
            () => new RpcResultSchema((RpcResultSchemaKind)kind, nullable: false, maxDepth: 1));

        Assert.AreEqual("kind", exception.ParamName);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(-1)]
    [DataRow(int.MinValue)]
    public void ResultSchema_DepthBelowOne_Throws(int maxDepth)
    {
        ArgumentOutOfRangeException exception = Assert.ThrowsExactly<ArgumentOutOfRangeException>(
            () => new RpcResultSchema(RpcResultSchemaKind.Opaque, nullable: false, maxDepth));

        Assert.AreEqual("maxDepth", exception.ParamName);
    }

    [TestMethod]
    public void SubscriptionInfo_Equality_UsesSchemaValues()
    {
        RpcSubscriptionInfo a = NewHeads();
        RpcSubscriptionInfo b = NewHeads();

        Assert.AreNotSame(a.Options, b.Options);
        Assert.AreEqual(a, b);
        Assert.AreEqual(a.GetHashCode(), b.GetHashCode());
        Assert.AreNotEqual(a, b with { Kind = "logs" });
        Assert.AreEqual("eth", a.Namespace);
        Assert.AreEqual("eth_subscription", a.NotificationMethod);
    }

    private static RpcSubscriptionInfo NewHeads() => new(
        Namespace: "eth",
        Kind: "newHeads",
        SubscribeMethod: "eth_subscribe",
        UnsubscribeMethod: "eth_unsubscribe",
        NotificationMethod: "eth_subscription",
        Options: new RpcParamSchema(),
        NotificationResult: new RpcResultSchema(RpcResultSchemaKind.Header, nullable: false, maxDepth: 2));
}
