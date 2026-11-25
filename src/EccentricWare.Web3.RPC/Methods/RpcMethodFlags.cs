using System.Diagnostics.CodeAnalysis;

namespace EccentricWare.Web3.RPC.Methods;

/// <summary>What a method can affect, plus retry semantics (§8.1). Reject any message carrying <see cref="Unlisted"/> unless you allow it explicitly.</summary>
[SuppressMessage("Naming", "CA1711:Identifiers should not have incorrect suffix", Justification = "Normative name from spec Appendix F.")]
[Flags]
public enum RpcMethodFlags : uint
{
    /// <summary>No flags.</summary>
    None = 0,

    /// <summary>The method changes node or chain state.</summary>
    Mutating = 1 << 0,

    /// <summary>The method submits a transaction.</summary>
    SubmitsTransaction = 1 << 1,

    /// <summary>The method uses keys held by the node.</summary>
    UsesNodeKeys = 1 << 2,

    /// <summary>The method produces a signature.</summary>
    Signing = 1 << 3,

    /// <summary>The parameters can contain secrets, such as passwords or private keys.</summary>
    MayContainSecrets = 1 << 4,

    /// <summary>The method needs administrative privilege.</summary>
    Privileged = 1 << 5,

    /// <summary>The result can reveal private information.</summary>
    PrivacySensitive = 1 << 6,

    /// <summary>The method can read or write files on the node.</summary>
    FileSystemAccess = 1 << 7,

    /// <summary>The method creates or depends on per-connection or node state, such as a filter.</summary>
    Stateful = 1 << 8,

    /// <summary>The method works only over WebSocket.</summary>
    RequiresWebSocket = 1 << 9,

    /// <summary>Repeating the call has no further effect, so a retry is safe.</summary>
    Idempotent = 1 << 10,

    /// <summary>The method executes calls without committing them.</summary>
    Simulation = 1 << 11,

    /// <summary>The method is deprecated.</summary>
    Deprecated = 1 << 12,

    /// <summary>The method is not part of the standard Ethereum JSON-RPC API.</summary>
    NonStandard = 1 << 13,

    /// <summary>Only wallets implement the method.</summary>
    WalletOnly = 1 << 14,

    /// <summary>A provider adds the method as an extension.</summary>
    ProviderExtension = 1 << 15,

    /// <summary>The registry has no named entry for the method: it matched a prefix rule or nothing.</summary>
    Unlisted = 1 << 16,
}
