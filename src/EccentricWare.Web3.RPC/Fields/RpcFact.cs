using System.Diagnostics;
using System.Runtime.InteropServices;
using EccentricWare.Web3.DataTypes;

namespace EccentricWare.Web3.RPC.Fields;

/// <summary>
/// A decoded field value, cached per envelope. The layout is fixed at 48 bytes (§5.4): kind at offset 0, status at 1,
/// kind-specific header bytes at 2 to 7, and an overlapped payload at 8. Every payload type is unmanaged, which makes the overlap legal.
/// </summary>
[StructLayout(LayoutKind.Explicit, Size = 48)]
public readonly struct RpcFact
{
    /// <summary>The offset of the overlapped payload.</summary>
    internal const int PayloadOffset = 8;

    [FieldOffset(0)]
    internal readonly RpcFactKind _kind;

    [FieldOffset(1)]
    internal readonly RpcFactStatus _status;

    // Header bytes 2 to 7 are kind-specific (EvmBlockId: kind, tag, requireCanonical). P3 defines their meaning;
    // until then every constructor writes them as zero.
    [FieldOffset(2)]
    internal readonly ushort _header2;

    [FieldOffset(4)]
    internal readonly uint _header4;

    [FieldOffset(PayloadOffset)]
    internal readonly Address _address;

    [FieldOffset(PayloadOffset)]
    internal readonly uint256 _uint256;

    [FieldOffset(PayloadOffset)]
    internal readonly Hash32 _hash32;

    [FieldOffset(PayloadOffset)]
    internal readonly FunctionSelector _selector;

    [FieldOffset(PayloadOffset)]
    internal readonly ulong _uint64;

    [FieldOffset(PayloadOffset)]
    internal readonly JsonRange _arenaRange;

    /// <summary>Creates a fact with no payload. Use the <c>From*</c> factories for a <see cref="RpcFactStatus.Present"/> fact.</summary>
    internal RpcFact(RpcFactKind kind, RpcFactStatus status)
    {
        Debug.Assert(status != RpcFactStatus.Present, "A present fact needs a payload; use a From* factory.");
        _kind = kind;
        _status = status;
        _header2 = 0;
        _header4 = 0;
    }

    private RpcFact(RpcFactKind kind)
    {
        _kind = kind;
        _status = RpcFactStatus.Present;
        _header2 = 0;
        _header4 = 0;
    }

    private RpcFact(in Address value) : this(RpcFactKind.Address) => _address = value;

    private RpcFact(in uint256 value) : this(RpcFactKind.UInt256) => _uint256 = value;

    private RpcFact(in Hash32 value) : this(RpcFactKind.Hash32) => _hash32 = value;

    private RpcFact(FunctionSelector value) : this(RpcFactKind.Selector) => _selector = value;

    private RpcFact(ulong value) : this(RpcFactKind.UInt64) => _uint64 = value;

    private RpcFact(JsonRange value) : this(RpcFactKind.ArenaRange) => _arenaRange = value;

    /// <summary>The type of value in the payload.</summary>
    public RpcFactKind Kind => _kind;

    /// <summary>
    /// The state of the value. The payload holds a value only when this is <see cref="RpcFactStatus.Present"/>.
    /// Public payload accessors arrive in P3.
    /// </summary>
    public RpcFactStatus Status => _status;

    internal static RpcFact FromAddress(in Address value) => new(value);

    internal static RpcFact FromUInt256(in uint256 value) => new(value);

    internal static RpcFact FromHash32(in Hash32 value) => new(value);

    internal static RpcFact FromSelector(FunctionSelector value) => new(value);

    internal static RpcFact FromUInt64(ulong value) => new(value);

    internal static RpcFact FromArenaRange(JsonRange value) => new(value);
}
