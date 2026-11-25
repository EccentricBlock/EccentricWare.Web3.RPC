using System.Diagnostics.CodeAnalysis;

namespace EccentricWare.Web3.RPC.Methods;

/// <summary>
/// A method's 16-bit id. The registry assigns ids when it is built, so an id means something only within that registry.
/// Persist method names, never ids. <see cref="None"/> (0) means no descriptor matched.
/// </summary>
public readonly struct RpcMethodId : IEquatable<RpcMethodId>
{
    private readonly ushort _value;

    internal RpcMethodId(ushort value) => _value = value;

    /// <summary>The id of a message that matched no descriptor (0).</summary>
    public static RpcMethodId None => default;

    /// <summary>The 16-bit value.</summary>
    public ushort Value => _value;

    /// <summary>Tests two ids for equality.</summary>
    /// <param name="left">The first id.</param>
    /// <param name="right">The second id.</param>
    /// <returns><see langword="true"/> when the values match.</returns>
    public static bool operator ==(RpcMethodId left, RpcMethodId right) => left._value == right._value;

    /// <summary>Tests two ids for inequality.</summary>
    /// <param name="left">The first id.</param>
    /// <param name="right">The second id.</param>
    /// <returns><see langword="true"/> when the values differ.</returns>
    public static bool operator !=(RpcMethodId left, RpcMethodId right) => left._value != right._value;

    /// <inheritdoc/>
    public bool Equals(RpcMethodId other) => _value == other._value;

    /// <inheritdoc/>
    public override bool Equals([NotNullWhen(true)] object? obj) => obj is RpcMethodId other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() => _value;
}
