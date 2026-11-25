using System.Diagnostics.CodeAnalysis;

namespace EccentricWare.Web3.RPC.Fields;

/// <summary>
/// Identifies a protocol field: <c>(protocol &lt;&lt; 8) | ordinal</c> in 16 bits (§5.4).
/// Ordinals below 64 also have a presence bit in <see cref="RpcMessage.FieldPresence"/>.
/// <c>default</c> (value 0) names no field.
/// </summary>
public readonly struct RpcFieldId : IEquatable<RpcFieldId>
{
    private readonly ushort _value;

    /// <summary>Creates the id of field <paramref name="ordinal"/> in <paramref name="protocol"/>'s field space.</summary>
    /// <param name="protocol">The protocol. Must be <see cref="RpcProtocol.Evm"/> or <see cref="RpcProtocol.Solana"/>.</param>
    /// <param name="ordinal">The field's ordinal within the protocol.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="protocol"/> is <see cref="RpcProtocol.Unknown"/> or undefined.</exception>
    public RpcFieldId(RpcProtocol protocol, byte ordinal)
    {
        if (protocol is not (RpcProtocol.Evm or RpcProtocol.Solana))
        {
            ThrowInvalidProtocol(protocol);
        }

        _value = (ushort)(((int)protocol << 8) | ordinal);
    }

    /// <summary>The 16-bit value: <c>(protocol &lt;&lt; 8) | ordinal</c>.</summary>
    public ushort Value => _value;

    /// <summary>The protocol that owns the field (the high byte).</summary>
    public RpcProtocol Protocol => (RpcProtocol)(_value >> 8);

    /// <summary>The field's ordinal within its protocol (the low byte).</summary>
    public byte Ordinal => (byte)_value;

    /// <summary>Tests two ids for equality.</summary>
    /// <param name="left">The first id.</param>
    /// <param name="right">The second id.</param>
    /// <returns><see langword="true"/> when the values match.</returns>
    public static bool operator ==(RpcFieldId left, RpcFieldId right) => left._value == right._value;

    /// <summary>Tests two ids for inequality.</summary>
    /// <param name="left">The first id.</param>
    /// <param name="right">The second id.</param>
    /// <returns><see langword="true"/> when the values differ.</returns>
    public static bool operator !=(RpcFieldId left, RpcFieldId right) => left._value != right._value;

    /// <inheritdoc/>
    public bool Equals(RpcFieldId other) => _value == other._value;

    /// <inheritdoc/>
    public override bool Equals([NotNullWhen(true)] object? obj) => obj is RpcFieldId other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() => _value;

    [DoesNotReturn]
    private static void ThrowInvalidProtocol(RpcProtocol protocol) =>
        throw new ArgumentOutOfRangeException(nameof(protocol), protocol, "A field id needs the Evm or Solana protocol.");
}
