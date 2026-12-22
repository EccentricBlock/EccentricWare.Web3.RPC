using System.Diagnostics.CodeAnalysis;

namespace EccentricWare.Web3.RPC.Fields;

/// <summary>The type of value an <see cref="RpcFact"/> holds in its payload.</summary>
public enum RpcFactKind : byte
{
    /// <summary>No payload.</summary>
    None = 0,

    /// <summary>An <c>Address</c>.</summary>
    Address = 1,

    /// <summary>A <c>uint256</c>.</summary>
    UInt256 = 2,

    /// <summary>A <c>Hash32</c>.</summary>
    Hash32 = 3,

    /// <summary>A <c>FunctionSelector</c>.</summary>
    Selector = 4,

    /// <summary>A <see cref="ulong"/>.</summary>
    [SuppressMessage("Naming", "CA1720:Identifier contains type name", Justification = "Normative member name from spec Appendix F.")]
    UInt64 = 5,

    /// <summary>A <see cref="JsonRange"/> into the arena, used for every byte string.</summary>
    ArenaRange = 6,
}
