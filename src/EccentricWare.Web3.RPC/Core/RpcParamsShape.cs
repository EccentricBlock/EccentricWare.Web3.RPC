using System.Diagnostics.CodeAnalysis;

namespace EccentricWare.Web3.RPC;

/// <summary>The JSON shape of a request's <c>params</c> member.</summary>
public enum RpcParamsShape : byte
{
    /// <summary>The request has no <c>params</c> member.</summary>
    Absent = 0,

    /// <summary><c>params</c> is JSON <c>null</c>.</summary>
    Null = 1,

    /// <summary><c>params</c> is an array (positional parameters).</summary>
    Array = 2,

    /// <summary><c>params</c> is an object (named parameters).</summary>
    [SuppressMessage("Naming", "CA1720:Identifier contains type name", Justification = "Normative member name from spec Appendix F.")]
    Object = 3,

    /// <summary><c>params</c> is a string, number or boolean.</summary>
    Scalar = 4,
}
