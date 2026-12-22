namespace EccentricWare.Web3.RPC.Parsing;

/// <summary>
/// The node that raw-forwarded bytes go to (§6.6). A dialect changes which flags make raw forwarding unsafe; it never relaxes an invariant.
/// Each pinned dialect describes the latest stable release of its node. Use <see cref="Unknown"/> for older releases.
/// </summary>
public enum RpcDialect : byte
{
    /// <summary>Any node. Nothing is relaxed, and non-ASCII keys are rejected.</summary>
    Unknown = 0,

    /// <summary>geth. Key fold variants are safe to forward raw, because Go folds keys the same way.</summary>
    Geth = 1,

    /// <summary>Nethermind. No relaxation until verified.</summary>
    Nethermind = 2,

    /// <summary>reth. No relaxation until verified.</summary>
    Reth = 3,

    /// <summary>Erigon. No relaxation until verified.</summary>
    Erigon = 4,

    /// <summary>Besu. No relaxation until verified.</summary>
    Besu = 5,
}
