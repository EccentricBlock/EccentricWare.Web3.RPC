namespace EccentricWare.Web3.RPC.Solana;

/// <summary>
/// The Solana field-id space, reserved (§9.13). Solana field ids are <c>(2 &lt;&lt; 8) | ordinal</c>.
/// The library defines no Solana fields yet.
/// </summary>
public static class SolanaFieldIds
{
    /// <summary>The protocol that owns this field space.</summary>
    public const RpcProtocol Protocol = RpcProtocol.Solana;
}
