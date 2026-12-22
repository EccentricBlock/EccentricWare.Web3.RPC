using EccentricWare.Web3.RPC.Fields;
using EccentricWare.Web3.RPC.Methods;
using EccentricWare.Web3.RPC.Solana;

namespace EccentricWare.Web3.RPC.Tests.CoreTypes;

[TestClass]
public sealed class RpcFieldIdTests
{
    [TestMethod]
    [DataRow(RpcProtocol.Evm, (byte)0, (ushort)0x0100)]
    [DataRow(RpcProtocol.Evm, (byte)26, (ushort)0x011A)]
    [DataRow(RpcProtocol.Evm, (byte)63, (ushort)0x013F)]
    [DataRow(RpcProtocol.Evm, (byte)64, (ushort)0x0140)]
    [DataRow(RpcProtocol.Evm, (byte)255, (ushort)0x01FF)]
    [DataRow(RpcProtocol.Solana, (byte)0, (ushort)0x0200)]
    [DataRow(RpcProtocol.Solana, (byte)255, (ushort)0x02FF)]
    public void Constructor_ComposesProtocolAndOrdinal(RpcProtocol protocol, byte ordinal, ushort expected)
    {
        RpcFieldId id = new(protocol, ordinal);

        Assert.AreEqual(expected, id.Value);
        Assert.AreEqual(((int)protocol << 8) | ordinal, id.Value);
        Assert.AreEqual(protocol, id.Protocol);
        Assert.AreEqual(ordinal, id.Ordinal);
    }

    [TestMethod]
    public void Constructor_EveryOrdinal_RoundTripsForBothProtocols()
    {
        var seen = new HashSet<ushort>();
        foreach (RpcProtocol protocol in new[] { RpcProtocol.Evm, RpcProtocol.Solana })
        {
            for (int ordinal = 0; ordinal <= byte.MaxValue; ordinal++)
            {
                RpcFieldId id = new(protocol, (byte)ordinal);

                Assert.AreEqual(protocol, id.Protocol);
                Assert.AreEqual(ordinal, id.Ordinal);
                Assert.IsTrue(seen.Add(id.Value), $"{protocol}/{ordinal} collides");
            }
        }
    }

    [TestMethod]
    [DataRow((byte)0)]
    [DataRow((byte)3)]
    [DataRow((byte)128)]
    [DataRow((byte)255)]
    public void Constructor_RejectsUnknownOrUndefinedProtocol(byte protocol)
    {
        ArgumentOutOfRangeException exception = Assert.ThrowsExactly<ArgumentOutOfRangeException>(
            () => new RpcFieldId((RpcProtocol)protocol, 1));

        Assert.AreEqual("protocol", exception.ParamName);
    }

    [TestMethod]
    public void Default_NamesNoField()
    {
        RpcFieldId id = default;

        Assert.AreEqual((ushort)0, id.Value);
        Assert.AreEqual(RpcProtocol.Unknown, id.Protocol);
        Assert.AreEqual((byte)0, id.Ordinal);
        Assert.AreNotEqual(new RpcFieldId(RpcProtocol.Evm, 0), id);
    }

    [TestMethod]
    public void Equality_ComparesValue()
    {
        RpcFieldId a = new(RpcProtocol.Evm, 9);
        RpcFieldId same = new(RpcProtocol.Evm, 9);
        RpcFieldId otherProtocol = new(RpcProtocol.Solana, 9);
        RpcFieldId otherOrdinal = new(RpcProtocol.Evm, 10);

        Assert.IsTrue(a == same);
        Assert.IsFalse(a != same);
        Assert.IsTrue(a.Equals((object)same));
        Assert.AreEqual(a.GetHashCode(), same.GetHashCode());
        Assert.IsTrue(a != otherProtocol);
        Assert.IsTrue(a != otherOrdinal);
        Assert.IsFalse(a.Equals(null));
        Assert.IsFalse(a.Equals((object)(ushort)0x0109));
    }

    [TestMethod]
    public void SolanaFieldIds_ReservesProtocolTwo()
    {
        object? protocol = typeof(SolanaFieldIds).GetField(nameof(SolanaFieldIds.Protocol))!.GetRawConstantValue();
        Assert.AreEqual((byte)2, protocol);
        Assert.AreEqual((ushort)0x0205, new RpcFieldId(SolanaFieldIds.Protocol, 5).Value);
    }

    [TestMethod]
    [DataRow((ushort)0x0000, RpcParamKind.Opaque)]
    [DataRow((ushort)0x0019, RpcParamKind.RawTransaction)]
    [DataRow((ushort)0xFF21, RpcParamKind.SubscriptionNotification)]
    [DataRow((ushort)0x80C8, (RpcParamKind)200)]
    [DataRow((ushort)0xFFFF, (RpcParamKind)255)]
    public void RpcField_ParamKind_ReadsLowByteOnly(ushort flags, RpcParamKind expected)
    {
        RpcField field = new(new JsonRange(1, 2), new RpcFieldId(RpcProtocol.Evm, 26), (RpcFieldFlags)flags, 0, 0, RpcTokenKind.String);

        Assert.AreEqual(expected, field.ParamKind);
        Assert.AreEqual((RpcFieldFlags)flags, field.Flags);
    }

    [TestMethod]
    public void RpcField_Constructor_AssignsEveryField()
    {
        RpcFieldId id = new(RpcProtocol.Evm, 1);
        RpcField field = new(new JsonRange(3, 42), id, (RpcFieldFlags)RpcParamKind.Address, 7, RpcField.NotPositional, RpcTokenKind.String);

        Assert.AreEqual(new JsonRange(3, 42), field.Range);
        Assert.AreEqual(id, field.Id);
        Assert.AreEqual(RpcParamKind.Address, field.ParamKind);
        Assert.AreEqual((ushort)7, field.FactIndex);
        Assert.AreEqual((byte)255, field.ParamIndex);
        Assert.AreEqual(RpcTokenKind.String, field.TokenKind);
    }

    [TestMethod]
    public void RpcFieldFlags_KindCode_CoversTheLowByte()
    {
        // §9.3: the kind code holds RpcParamKind, including the reserved Solana codes 200 to 239.
        Assert.AreEqual((ushort)0x00FF, (ushort)Enum.Parse<RpcFieldFlags>("KindCode"));
        Assert.AreEqual((ushort)0, (ushort)Enum.Parse<RpcFieldFlags>("None"));
        Assert.AreEqual(typeof(ushort), Enum.GetUnderlyingType(typeof(RpcFieldFlags)));
        Assert.HasCount(2, Enum.GetValues<RpcFieldFlags>());
    }

    [TestMethod]
    public void RpcMethodId_None_IsZeroAndDefault()
    {
        Assert.AreEqual((ushort)0, RpcMethodId.None.Value);
        Assert.AreEqual(default, RpcMethodId.None);
        Assert.IsTrue(new RpcMethodId(0) == RpcMethodId.None);
    }

    [TestMethod]
    [DataRow((ushort)1)]
    [DataRow((ushort)0x8000)]
    [DataRow(ushort.MaxValue)]
    public void RpcMethodId_Equality_ComparesValue(ushort value)
    {
        RpcMethodId id = new(value);

        Assert.AreEqual(value, id.Value);
        Assert.IsTrue(id == new RpcMethodId(value));
        Assert.IsTrue(id != RpcMethodId.None);
        Assert.IsTrue(id.Equals((object)new RpcMethodId(value)));
        Assert.IsFalse(id.Equals((object)value));
        Assert.AreEqual(new RpcMethodId(value).GetHashCode(), id.GetHashCode());
    }
}
