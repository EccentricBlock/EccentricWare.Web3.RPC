namespace EccentricWare.Web3.RPC;

/// <summary>The blockchain protocol a payload belongs to. The parser requires a value other than <see cref="Unknown"/>.</summary>
public enum RpcProtocol : byte
{
    /// <summary>No protocol. The parser rejects a context with this value.</summary>
    Unknown = 0,

    /// <summary>Ethereum and EVM-compatible chains.</summary>
    Evm = 1,

    /// <summary>Solana. Reserved: the library defines no Solana methods yet.</summary>
    Solana = 2,
}
