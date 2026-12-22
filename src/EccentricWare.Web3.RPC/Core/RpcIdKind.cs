using System.Diagnostics.CodeAnalysis;

namespace EccentricWare.Web3.RPC;

/// <summary>The JSON type of a message's <c>id</c> token.</summary>
public enum RpcIdKind : byte
{
    /// <summary>The message has no <c>id</c>, or the parser does not expose it.</summary>
    None = 0,

    /// <summary>The <c>id</c> is JSON <c>null</c>.</summary>
    Null = 1,

    /// <summary>A JSON integer that fits in <see cref="long"/>.</summary>
    [SuppressMessage("Naming", "CA1720:Identifier contains type name", Justification = "Normative member name from spec Appendix F.")]
    Integer = 2,

    /// <summary>Any other JSON number, such as one with a fraction, an exponent, or a value outside <see cref="long"/>.</summary>
    Number = 3,

    /// <summary>A JSON string.</summary>
    [SuppressMessage("Naming", "CA1720:Identifier contains type name", Justification = "Normative member name from spec Appendix F.")]
    String = 4,
}
