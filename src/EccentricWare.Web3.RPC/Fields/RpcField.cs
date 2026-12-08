using System.Runtime.InteropServices;
using EccentricWare.Web3.RPC.Methods;

namespace EccentricWare.Web3.RPC.Fields;

/// <summary>
/// One extracted protocol field of a message: a range into the payload plus its id and kind.
/// The layout is fixed at 16 bytes (§5.4).
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public readonly struct RpcField
{
    /// <summary>The <see cref="ParamIndex"/> value of a field that is not a positional parameter.</summary>
    public const byte NotPositional = 255;

    // Field order is the normative layout (§5.4); LayoutTests asserts every offset.
    internal readonly JsonRange _range;
    internal readonly RpcFieldId _id;
    internal readonly RpcFieldFlags _flags;
    internal readonly ushort _factIndex;
    internal readonly byte _paramIndex;
    internal readonly RpcTokenKind _tokenKind;

    internal RpcField(JsonRange range, RpcFieldId id, RpcFieldFlags flags, ushort factIndex, byte paramIndex, RpcTokenKind tokenKind)
    {
        _range = range;
        _id = id;
        _flags = flags;
        _factIndex = factIndex;
        _paramIndex = paramIndex;
        _tokenKind = tokenKind;
    }

    /// <summary>The field's value token.</summary>
    public JsonRange Range => _range;

    /// <summary>The field's protocol id.</summary>
    public RpcFieldId Id => _id;

    /// <summary>The field's flags, including the parameter kind in <see cref="RpcFieldFlags.KindCode"/>.</summary>
    public RpcFieldFlags Flags => _flags;

    /// <summary>The index of the field's cached fact, or 0 when no fact exists yet.</summary>
    public ushort FactIndex => _factIndex;

    /// <summary>The field's position in the <c>params</c> array, or <see cref="NotPositional"/>.</summary>
    public byte ParamIndex => _paramIndex;

    /// <summary>The JSON type of the field's value token.</summary>
    public RpcTokenKind TokenKind => _tokenKind;

    /// <summary>The parameter kind held in <see cref="RpcFieldFlags.KindCode"/>.</summary>
    public RpcParamKind ParamKind => (RpcParamKind)(_flags & RpcFieldFlags.KindCode);
}
