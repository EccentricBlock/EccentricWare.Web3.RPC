using System.Diagnostics.CodeAnalysis;

namespace EccentricWare.Web3.RPC;

/// <summary>The JSON type of a token.</summary>
public enum RpcTokenKind : byte
{
    /// <summary>No token.</summary>
    None = 0,

    /// <summary>A string.</summary>
    [SuppressMessage("Naming", "CA1720:Identifier contains type name", Justification = "Normative member name from spec Appendix F.")]
    String = 1,

    /// <summary>A number.</summary>
    Number = 2,

    /// <summary>The literal <c>true</c>.</summary>
    True = 3,

    /// <summary>The literal <c>false</c>.</summary>
    False = 4,

    /// <summary>The literal <c>null</c>.</summary>
    Null = 5,

    /// <summary>An object.</summary>
    [SuppressMessage("Naming", "CA1720:Identifier contains type name", Justification = "Normative member name from spec Appendix F.")]
    Object = 6,

    /// <summary>An array.</summary>
    Array = 7,
}
