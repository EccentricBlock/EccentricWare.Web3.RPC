namespace EccentricWare.Web3.RPC.Fields;

/// <summary>The state of a decoded value. Treat <see cref="Invalid"/> as deny wherever a decision depends on the value (§15.3).</summary>
public enum RpcFactStatus : byte
{
    /// <summary>The library has not decoded the value yet.</summary>
    NotComputed = 0,

    /// <summary>The value is present and decoded.</summary>
    Present = 1,

    /// <summary>The field is absent.</summary>
    Absent = 2,

    /// <summary>The field is JSON <c>null</c>.</summary>
    Null = 3,

    /// <summary>The value failed its grammar.</summary>
    Invalid = 4,

    /// <summary>The value does not apply to this message.</summary>
    NotApplicable = 5,
}
