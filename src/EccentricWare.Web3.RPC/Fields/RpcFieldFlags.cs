using System.Diagnostics.CodeAnalysis;

namespace EccentricWare.Web3.RPC.Fields;

/// <summary>
/// Per-field flags (16 bits). The low byte, <see cref="KindCode"/>, holds a parameter's <see cref="Methods.RpcParamKind"/>.
/// The high byte is reserved for flags.
/// </summary>
[SuppressMessage("Naming", "CA1711:Identifiers should not have incorrect suffix", Justification = "Normative name from spec section 5.4.")]
[Flags]
public enum RpcFieldFlags : ushort
{
    /// <summary>No flags, and parameter kind <see cref="Methods.RpcParamKind.Opaque"/>.</summary>
    None = 0,

    /// <summary>The mask of the low byte, which holds the parameter kind. Read it through <see cref="RpcField.ParamKind"/>.</summary>
    KindCode = 0x00FF,
}
