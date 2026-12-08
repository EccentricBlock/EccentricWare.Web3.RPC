using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using EccentricWare.Web3.DataTypes;
using EccentricWare.Web3.RPC.Fields;
using EccentricWare.Web3.RPC.Methods;

namespace EccentricWare.Web3.RPC.Tests.CoreTypes;

// Spec §5.4 layouts. Offsets are taken with Unsafe.ByteOffset on the backing fields, and a second check
// writes sentinel bytes at the spec offsets and reads them back through the public properties.
[TestClass]
public sealed class LayoutTests
{
    [TestMethod]
    public void Sizes_MatchSpec()
    {
        Assert.AreEqual(8, Unsafe.SizeOf<JsonRange>(), nameof(JsonRange));
        Assert.AreEqual(72, Unsafe.SizeOf<RpcMessage>(), nameof(RpcMessage));
        Assert.AreEqual(16, Unsafe.SizeOf<RpcField>(), nameof(RpcField));
        Assert.AreEqual(48, Unsafe.SizeOf<RpcFact>(), nameof(RpcFact));
        Assert.AreEqual(2, Unsafe.SizeOf<RpcFieldId>(), nameof(RpcFieldId));
        Assert.AreEqual(2, Unsafe.SizeOf<RpcMethodId>(), nameof(RpcMethodId));
    }

    [TestMethod]
    public void LayoutTypes_HoldNoReferences()
    {
        Assert.IsFalse(RuntimeHelpers.IsReferenceOrContainsReferences<JsonRange>());
        Assert.IsFalse(RuntimeHelpers.IsReferenceOrContainsReferences<RpcMessage>());
        Assert.IsFalse(RuntimeHelpers.IsReferenceOrContainsReferences<RpcField>());
        Assert.IsFalse(RuntimeHelpers.IsReferenceOrContainsReferences<RpcFact>());
    }

    [TestMethod]
    public void JsonRange_Bytes_AreOffsetThenLength()
    {
        // JsonRange has no named fields to take a ByteOffset of; its 8 bytes are int Offset, then int Length.
        JsonRange range = new(0x0102_0304, 0x0506_0708);

        ReadOnlySpan<byte> bytes = MemoryMarshal.AsBytes(new ReadOnlySpan<JsonRange>(in range));

        Assert.AreEqual(0x0102_0304, MemoryMarshal.Read<int>(bytes));
        Assert.AreEqual(0x0506_0708, MemoryMarshal.Read<int>(bytes[4..]));
    }

    [TestMethod]
    public void RpcMessage_FieldOffsets_MatchSpecTable()
    {
        RpcMessage message = default;
        ref RpcMessage m = ref message;

        Assert.AreEqual(0, OffsetOf(ref m, in m._range), "Range");
        Assert.AreEqual(8, OffsetOf(ref m, in m._methodRange), "MethodRange");
        Assert.AreEqual(16, OffsetOf(ref m, in m._valueRange), "ValueRange");
        Assert.AreEqual(24, OffsetOf(ref m, in m._idRange), "IdRange");
        Assert.AreEqual(32, OffsetOf(ref m, in m._fieldPresence), "FieldPresence");
        Assert.AreEqual(40, OffsetOf(ref m, in m._flags), "Flags");
        Assert.AreEqual(48, OffsetOf(ref m, in m._fieldStart), "FieldStart");
        Assert.AreEqual(52, OffsetOf(ref m, in m._errorCode), "ErrorCode");
        Assert.AreEqual(56, OffsetOf(ref m, in m._methodFlags), "MethodFlags");
        Assert.AreEqual(60, OffsetOf(ref m, in m._methodId), "MethodId");
        Assert.AreEqual(62, OffsetOf(ref m, in m._fieldCount), "FieldCount");
        Assert.AreEqual(64, OffsetOf(ref m, in m._kind), "Kind");
        Assert.AreEqual(65, OffsetOf(ref m, in m._idKind), "IdKind");
        Assert.AreEqual(66, OffsetOf(ref m, in m._valueKind), "ValueKind");
        Assert.AreEqual(67, OffsetOf(ref m, in m._paramsShape), "ParamsShape");
        Assert.AreEqual(68, OffsetOf(ref m, in m._intent), "Intent");
        Assert.AreEqual(69, OffsetOf(ref m, in m._cost), "Cost");
        Assert.AreEqual(70, OffsetOf(ref m, in m._riskLevel), "RiskLevel");
        Assert.AreEqual(71, OffsetOf(ref m, in m._status), "Status");
    }

    [TestMethod]
    public void RpcMessage_FieldTypeSizes_MatchSpecTable()
    {
        Assert.AreEqual(8, Unsafe.SizeOf<RpcMessageFlags>());
        Assert.AreEqual(4, Unsafe.SizeOf<RpcMethodFlags>());
        Assert.AreEqual(1, Unsafe.SizeOf<RpcMessageKind>());
        Assert.AreEqual(1, Unsafe.SizeOf<RpcIdKind>());
        Assert.AreEqual(1, Unsafe.SizeOf<RpcValueKind>());
        Assert.AreEqual(1, Unsafe.SizeOf<RpcParamsShape>());
        Assert.AreEqual(1, Unsafe.SizeOf<RpcIntent>());
        Assert.AreEqual(1, Unsafe.SizeOf<RpcCost>());
        Assert.AreEqual(1, Unsafe.SizeOf<RpcRiskLevel>());
        Assert.AreEqual(1, Unsafe.SizeOf<RpcMessageStatus>());
    }

    [TestMethod]
    public void RpcMessage_Properties_ReadSpecOffsets()
    {
        byte[] bytes = new byte[72];
        Write(bytes, 0, 0x0101_0101);
        Write(bytes, 4, 0x0202_0202);
        Write(bytes, 8, 0x0303_0303);
        Write(bytes, 12, 0x0404_0404);
        Write(bytes, 16, 0x0505_0505);
        Write(bytes, 20, 0x0606_0606);
        Write(bytes, 24, 0x0707_0707);
        Write(bytes, 28, 0x0808_0808);
        Write(bytes, 32, 0x1112_1314_1516_1718UL);
        Write(bytes, 40, 0x8000_4000_0000_0001UL);
        Write(bytes, 48, 0x0909_0909);
        Write(bytes, 52, -32_603);
        Write(bytes, 56, 1u << 16);
        Write(bytes, 60, (ushort)0xBEEF);
        Write(bytes, 62, (ushort)0xCAFE);
        for (int offset = 64; offset < 72; offset++)
        {
            bytes[offset] = (byte)(offset - 60); // 4..11, distinct per byte
        }

        RpcMessage message = MemoryMarshal.Read<RpcMessage>(bytes);

        Assert.AreEqual(new JsonRange(0x0101_0101, 0x0202_0202), message.Range);
        Assert.AreEqual(new JsonRange(0x0303_0303, 0x0404_0404), message.MethodRange);
        Assert.AreEqual(new JsonRange(0x0505_0505, 0x0606_0606), message.ValueRange);
        Assert.AreEqual(new JsonRange(0x0707_0707, 0x0808_0808), message.IdRange);
        Assert.AreEqual(0x1112_1314_1516_1718UL, message.FieldPresence);
        Assert.AreEqual((RpcMessageFlags)0x8000_4000_0000_0001UL, message.Flags);
        Assert.AreEqual(0x0909_0909, message.FieldStart);
        Assert.AreEqual(-32_603, message.ErrorCode);
        Assert.AreEqual(RpcMethodFlags.Unlisted, message.MethodFlags);
        Assert.AreEqual((ushort)0xBEEF, message.MethodId.Value);
        Assert.AreEqual((ushort)0xCAFE, message.FieldCount);
        Assert.AreEqual((RpcMessageKind)4, message.Kind);
        Assert.AreEqual((RpcIdKind)5, message.IdKind);
        Assert.AreEqual((RpcValueKind)6, message.ValueKind);
        Assert.AreEqual((RpcParamsShape)7, message.ParamsShape);
        Assert.AreEqual((RpcIntent)8, message.Intent);
        Assert.AreEqual((RpcCost)9, message.Cost);
        Assert.AreEqual((RpcRiskLevel)10, message.RiskLevel);
        Assert.AreEqual((RpcMessageStatus)11, message.Status);
    }

    [TestMethod]
    public void RpcMessage_Constructor_AssignsEveryField()
    {
        RpcMessage message = new(
            range: new JsonRange(1, 2),
            methodRange: new JsonRange(3, 4),
            valueRange: new JsonRange(5, 6),
            idRange: new JsonRange(7, 8),
            fieldPresence: 1UL << 63,
            flags: RpcMessageFlags.ServerNotificationOverHttp,
            fieldStart: 9,
            errorCode: -32_700,
            methodFlags: RpcMethodFlags.Privileged,
            methodId: new RpcMethodId(10),
            fieldCount: 11,
            kind: RpcMessageKind.ServerNotification,
            idKind: RpcIdKind.String,
            valueKind: RpcValueKind.Error,
            paramsShape: RpcParamsShape.Scalar,
            intent: RpcIntent.ServerPush,
            cost: RpcCost.Unbounded,
            riskLevel: RpcRiskLevel.Critical,
            status: RpcMessageStatus.UnexpectedServerNotification);

        Assert.AreEqual(new JsonRange(1, 2), message.Range);
        Assert.AreEqual(new JsonRange(3, 4), message.MethodRange);
        Assert.AreEqual(new JsonRange(5, 6), message.ValueRange);
        Assert.AreEqual(new JsonRange(7, 8), message.IdRange);
        Assert.AreEqual(1UL << 63, message.FieldPresence);
        Assert.AreEqual(RpcMessageFlags.ServerNotificationOverHttp, message.Flags);
        Assert.AreEqual(9, message.FieldStart);
        Assert.AreEqual(-32_700, message.ErrorCode);
        Assert.AreEqual(RpcMethodFlags.Privileged, message.MethodFlags);
        Assert.AreEqual(new RpcMethodId(10), message.MethodId);
        Assert.AreEqual((ushort)11, message.FieldCount);
        Assert.AreEqual(RpcMessageKind.ServerNotification, message.Kind);
        Assert.AreEqual(RpcIdKind.String, message.IdKind);
        Assert.AreEqual(RpcValueKind.Error, message.ValueKind);
        Assert.AreEqual(RpcParamsShape.Scalar, message.ParamsShape);
        Assert.AreEqual(RpcIntent.ServerPush, message.Intent);
        Assert.AreEqual(RpcCost.Unbounded, message.Cost);
        Assert.AreEqual(RpcRiskLevel.Critical, message.RiskLevel);
        Assert.AreEqual(RpcMessageStatus.UnexpectedServerNotification, message.Status);
    }

    [TestMethod]
    public void RpcMessage_Default_IsAllZero()
    {
        RpcMessage message = default;

        ReadOnlySpan<byte> bytes = MemoryMarshal.AsBytes(new ReadOnlySpan<RpcMessage>(in message));

        Assert.AreEqual(72, bytes.Length);
        Assert.IsFalse(bytes.ContainsAnyExcept((byte)0), "every byte of default(RpcMessage) is zero");
        Assert.AreEqual(RpcMethodId.None, message.MethodId);
        Assert.AreEqual(RpcMessageKind.Invalid, message.Kind);
        Assert.AreEqual(RpcMessageStatus.Success, message.Status);
    }

    [TestMethod]
    public void RpcField_FieldOffsets_MatchSpecTable()
    {
        RpcField field = default;
        ref RpcField f = ref field;

        Assert.AreEqual(0, OffsetOf(ref f, in f._range), "Range");
        Assert.AreEqual(8, OffsetOf(ref f, in f._id), "Id");
        Assert.AreEqual(10, OffsetOf(ref f, in f._flags), "Flags");
        Assert.AreEqual(12, OffsetOf(ref f, in f._factIndex), "FactIndex");
        Assert.AreEqual(14, OffsetOf(ref f, in f._paramIndex), "ParamIndex");
        Assert.AreEqual(15, OffsetOf(ref f, in f._tokenKind), "TokenKind");
        Assert.AreEqual(2, Unsafe.SizeOf<RpcFieldFlags>());
        Assert.AreEqual(1, Unsafe.SizeOf<RpcTokenKind>());
    }

    [TestMethod]
    public void RpcField_Properties_ReadSpecOffsets()
    {
        byte[] bytes = new byte[16];
        Write(bytes, 0, 0x0101_0101);
        Write(bytes, 4, 0x0202_0202);
        Write(bytes, 8, (ushort)0x0123);
        Write(bytes, 10, (ushort)0x8013);
        Write(bytes, 12, (ushort)0xFFFE);
        bytes[14] = 0xFE;
        bytes[15] = 7;

        RpcField field = MemoryMarshal.Read<RpcField>(bytes);

        Assert.AreEqual(new JsonRange(0x0101_0101, 0x0202_0202), field.Range);
        Assert.AreEqual((ushort)0x0123, field.Id.Value);
        Assert.AreEqual((RpcFieldFlags)0x8013, field.Flags);
        Assert.AreEqual((ushort)0xFFFE, field.FactIndex);
        Assert.AreEqual((byte)0xFE, field.ParamIndex);
        Assert.AreEqual(RpcTokenKind.Array, field.TokenKind);
    }

    [TestMethod]
    public void RpcFact_HeaderAndPayloadOffsets_MatchSpec()
    {
        RpcFact fact = default;
        ref RpcFact f = ref fact;

        Assert.AreEqual(0, OffsetOf(ref f, in f._kind), "Kind");
        Assert.AreEqual(1, OffsetOf(ref f, in f._status), "Status");
        Assert.AreEqual(2, OffsetOf(ref f, in f._header2), "header bytes 2-3");
        Assert.AreEqual(4, OffsetOf(ref f, in f._header4), "header bytes 4-7");
        Assert.AreEqual(8, OffsetOf(ref f, in f._address), "Address payload");
        Assert.AreEqual(8, OffsetOf(ref f, in f._uint256), "uint256 payload");
        Assert.AreEqual(8, OffsetOf(ref f, in f._hash32), "Hash32 payload");
        Assert.AreEqual(8, OffsetOf(ref f, in f._selector), "FunctionSelector payload");
        Assert.AreEqual(8, OffsetOf(ref f, in f._uint64), "ulong payload");
        Assert.AreEqual(8, OffsetOf(ref f, in f._arenaRange), "arena range payload");
    }

    [TestMethod]
    public void DataTypes_OverlappedPayloadTypes_HaveSpecSizes()
    {
        Assert.AreEqual(40, Unsafe.SizeOf<Address>(), nameof(Address));
        Assert.AreEqual(32, Unsafe.SizeOf<uint256>(), nameof(uint256));
        Assert.AreEqual(32, Unsafe.SizeOf<Hash32>(), nameof(Hash32));
        Assert.AreEqual(4, Unsafe.SizeOf<FunctionSelector>(), nameof(FunctionSelector));
    }

    [TestMethod]
    public void DataTypes_OverlappedPayloadTypes_HoldNoReferences()
    {
        // F17: an overlapped field holding a reference would make RpcFact fail to load.
        Assert.IsFalse(RuntimeHelpers.IsReferenceOrContainsReferences<Address>(), nameof(Address));
        Assert.IsFalse(RuntimeHelpers.IsReferenceOrContainsReferences<uint256>(), nameof(uint256));
        Assert.IsFalse(RuntimeHelpers.IsReferenceOrContainsReferences<Hash32>(), nameof(Hash32));
        Assert.IsFalse(RuntimeHelpers.IsReferenceOrContainsReferences<FunctionSelector>(), nameof(FunctionSelector));
    }

    [TestMethod]
    public void RpcFact_PayloadFactories_StoreValueAtPayloadOffset()
    {
        byte[] evm = Enumerable.Range(1, Address.EvmByteLength).Select(i => (byte)i).ToArray();
        Address address = Address.FromEvmBytes(evm);
        uint256 number = new(0x0102030405060708UL, 0x1112131415161718UL, 0x2122232425262728UL, 0x3132333435363738UL);
        Hash32 hash = new(0xA1A2A3A4A5A6A7A8UL, 0xB1B2B3B4B5B6B7B8UL, 0xC1C2C3C4C5C6C7C8UL, 0xD1D2D3D4D5D6D7D8UL);
        FunctionSelector selector = new(0xA9059CBBu);

        AssertPayload(RpcFact.FromAddress(address), RpcFactKind.Address, address);
        AssertPayload(RpcFact.FromUInt256(number), RpcFactKind.UInt256, number);
        AssertPayload(RpcFact.FromHash32(hash), RpcFactKind.Hash32, hash);
        AssertPayload(RpcFact.FromSelector(selector), RpcFactKind.Selector, selector);
        AssertPayload(RpcFact.FromUInt64(ulong.MaxValue), RpcFactKind.UInt64, ulong.MaxValue);
        AssertPayload(RpcFact.FromArenaRange(new JsonRange(5, 6)), RpcFactKind.ArenaRange, new JsonRange(5, 6));

        Assert.AreEqual(address, RpcFact.FromAddress(address)._address);
        Assert.AreEqual(number, RpcFact.FromUInt256(number)._uint256);
        Assert.AreEqual(hash, RpcFact.FromHash32(hash)._hash32);
        Assert.AreEqual(selector, RpcFact.FromSelector(selector)._selector);
        Assert.AreEqual(ulong.MaxValue, RpcFact.FromUInt64(ulong.MaxValue)._uint64);
        Assert.AreEqual(new JsonRange(5, 6), RpcFact.FromArenaRange(new JsonRange(5, 6))._arenaRange);
    }

    [TestMethod]
    [DataRow(RpcFactKind.None, RpcFactStatus.NotComputed)]
    [DataRow(RpcFactKind.Address, RpcFactStatus.Absent)]
    [DataRow(RpcFactKind.UInt256, RpcFactStatus.Null)]
    [DataRow(RpcFactKind.ArenaRange, RpcFactStatus.Invalid)]
    [DataRow(RpcFactKind.None, RpcFactStatus.NotApplicable)]
    public void RpcFact_WithoutPayload_HasZeroPayloadAndHeader(RpcFactKind kind, RpcFactStatus status)
    {
        RpcFact fact = new(kind, status);

        Assert.AreEqual(kind, fact.Kind);
        Assert.AreEqual(status, fact.Status);
        ReadOnlySpan<byte> bytes = MemoryMarshal.AsBytes(new ReadOnlySpan<RpcFact>(in fact));
        Assert.IsFalse(bytes[2..].ContainsAnyExcept((byte)0), "header bytes 2-7 and the payload stay zero");
    }

    [TestMethod]
    public void RpcFact_Default_IsNotComputed()
    {
        RpcFact fact = default;

        Assert.AreEqual(RpcFactKind.None, fact.Kind);
        Assert.AreEqual(RpcFactStatus.NotComputed, fact.Status);
    }

    private static void AssertPayload<T>(RpcFact fact, RpcFactKind kind, T value)
        where T : unmanaged
    {
        Assert.AreEqual(kind, fact.Kind);
        Assert.AreEqual(RpcFactStatus.Present, fact.Status);

        ReadOnlySpan<byte> factBytes = MemoryMarshal.AsBytes(new ReadOnlySpan<RpcFact>(in fact));
        ReadOnlySpan<byte> valueBytes = MemoryMarshal.AsBytes(new ReadOnlySpan<T>(in value));
        Assert.IsTrue(factBytes.Slice(RpcFact.PayloadOffset, valueBytes.Length).SequenceEqual(valueBytes), $"{kind} payload bytes");
        Assert.IsFalse(factBytes[2..RpcFact.PayloadOffset].ContainsAnyExcept((byte)0), "header bytes 2-7 stay zero");
        Assert.IsFalse(factBytes[(RpcFact.PayloadOffset + valueBytes.Length)..].ContainsAnyExcept((byte)0), "bytes after the payload stay zero");
    }

    private static int OffsetOf<TStruct, TField>(ref TStruct origin, ref readonly TField field)
        where TStruct : struct =>
        (int)Unsafe.ByteOffset(ref Unsafe.As<TStruct, byte>(ref origin), ref Unsafe.As<TField, byte>(ref Unsafe.AsRef(in field)));

    private static void Write<T>(byte[] destination, int offset, T value)
        where T : unmanaged =>
        MemoryMarshal.Write(destination.AsSpan(offset), in value);
}
