using System.Runtime.InteropServices;
using EccentricWare.Web3.RPC.Methods;

namespace EccentricWare.Web3.RPC;

/// <summary>
/// One parsed JSON-RPC message: ranges into the payload, classification and validation results.
/// The layout is fixed at 72 bytes (§5.4). Ranges are offsets into the envelope that produced the message,
/// so read their bytes through that envelope.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public readonly struct RpcMessage
{
    // Field order is the normative layout (§5.4); LayoutTests asserts every offset.
    internal readonly JsonRange _range;
    internal readonly JsonRange _methodRange;
    internal readonly JsonRange _valueRange;
    internal readonly JsonRange _idRange;
    internal readonly ulong _fieldPresence;
    internal readonly RpcMessageFlags _flags;
    internal readonly int _fieldStart;
    internal readonly int _errorCode;
    internal readonly RpcMethodFlags _methodFlags;
    internal readonly RpcMethodId _methodId;
    internal readonly ushort _fieldCount;
    internal readonly RpcMessageKind _kind;
    internal readonly RpcIdKind _idKind;
    internal readonly RpcValueKind _valueKind;
    internal readonly RpcParamsShape _paramsShape;
    internal readonly RpcIntent _intent;
    internal readonly RpcCost _cost;
    internal readonly RpcRiskLevel _riskLevel;
    internal readonly RpcMessageStatus _status;

    internal RpcMessage(
        JsonRange range,
        JsonRange methodRange,
        JsonRange valueRange,
        JsonRange idRange,
        ulong fieldPresence,
        RpcMessageFlags flags,
        int fieldStart,
        int errorCode,
        RpcMethodFlags methodFlags,
        RpcMethodId methodId,
        ushort fieldCount,
        RpcMessageKind kind,
        RpcIdKind idKind,
        RpcValueKind valueKind,
        RpcParamsShape paramsShape,
        RpcIntent intent,
        RpcCost cost,
        RpcRiskLevel riskLevel,
        RpcMessageStatus status)
    {
        _range = range;
        _methodRange = methodRange;
        _valueRange = valueRange;
        _idRange = idRange;
        _fieldPresence = fieldPresence;
        _flags = flags;
        _fieldStart = fieldStart;
        _errorCode = errorCode;
        _methodFlags = methodFlags;
        _methodId = methodId;
        _fieldCount = fieldCount;
        _kind = kind;
        _idKind = idKind;
        _valueKind = valueKind;
        _paramsShape = paramsShape;
        _intent = intent;
        _cost = cost;
        _riskLevel = riskLevel;
        _status = status;
    }

    /// <summary>A copy with <paramref name="flags"/> added, for batch checks that run after the message was stored.</summary>
    /// <param name="flags">The flags to add.</param>
    /// <returns>The copy.</returns>
    internal RpcMessage WithAddedFlags(RpcMessageFlags flags) => new(
        _range, _methodRange, _valueRange, _idRange, _fieldPresence, _flags | flags, _fieldStart, _errorCode, _methodFlags, _methodId,
        _fieldCount, _kind, _idKind, _valueKind, _paramsShape, _intent, _cost, _riskLevel, _status);

    /// <summary>
    /// The whole message object, as raw bytes. A failed message (<see cref="Status"/> not <c>Success</c>) keeps it, but its
    /// bytes may hold a decoy (a duplicate or fold-variant <c>method</c> a node would run instead): use it for logs, never
    /// forward it (§20 DR17).
    /// </summary>
    public JsonRange Range => _range;

    /// <summary>
    /// The unescaped method name. It points into the arena when the name contained an escape. Empty for a failed
    /// message, whatever method it carried (§20 DR17).
    /// </summary>
    public JsonRange MethodRange => _methodRange;

    /// <summary>
    /// The <c>params</c>, <c>result</c> or <c>error</c> token. <see cref="ValueKind"/> says which. Empty for a failed
    /// message (§20 DR17).
    /// </summary>
    public JsonRange ValueRange => _valueRange;

    /// <summary>The raw <c>id</c> token. Empty when the message has no <c>id</c> or the parser does not expose it (§7.1).</summary>
    public JsonRange IdRange => _idRange;

    /// <summary>Bit n is set when the protocol field with ordinal n (below 64) is present and not <c>null</c>.</summary>
    public ulong FieldPresence => _fieldPresence;

    /// <summary>Notable input the parser accepted.</summary>
    public RpcMessageFlags Flags => _flags;

    /// <summary>The index of this message's first field in the envelope's field table.</summary>
    public int FieldStart => _fieldStart;

    /// <summary>The <c>error.code</c> value of an error response; 0 otherwise.</summary>
    public int ErrorCode => _errorCode;

    /// <summary>The capability flags copied from the method's descriptor.</summary>
    public RpcMethodFlags MethodFlags => _methodFlags;

    /// <summary>The registry-local method id. <see cref="RpcMethodId.None"/> when no descriptor matched.</summary>
    public RpcMethodId MethodId => _methodId;

    /// <summary>The number of fields this message has in the envelope's field table, starting at <see cref="FieldStart"/>.</summary>
    public ushort FieldCount => _fieldCount;

    /// <summary>The JSON-RPC role of the message.</summary>
    public RpcMessageKind Kind => _kind;

    /// <summary>The JSON type of the <c>id</c> token.</summary>
    public RpcIdKind IdKind => _idKind;

    /// <summary>The member <see cref="ValueRange"/> points at.</summary>
    public RpcValueKind ValueKind => _valueKind;

    /// <summary>The JSON shape of <c>params</c>.</summary>
    public RpcParamsShape ParamsShape => _paramsShape;

    /// <summary>What the method does.</summary>
    public RpcIntent Intent => _intent;

    /// <summary>The method's operational load on the node.</summary>
    public RpcCost Cost => _cost;

    /// <summary>The method's default risk level.</summary>
    public RpcRiskLevel RiskLevel => _riskLevel;

    /// <summary>The validation result for this message.</summary>
    public RpcMessageStatus Status => _status;
}
