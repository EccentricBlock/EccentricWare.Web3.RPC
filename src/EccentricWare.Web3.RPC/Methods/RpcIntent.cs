namespace EccentricWare.Web3.RPC.Methods;

/// <summary>What a method does (§8.1). Policy tests intents for equality; the order carries no meaning.</summary>
public enum RpcIntent : byte
{
    /// <summary>The library does not know the method's purpose.</summary>
    Unknown = 0,

    /// <summary>Reads node or API metadata, such as <c>web3_clientVersion</c>.</summary>
    Metadata = 1,

    /// <summary>Reads network facts, such as the chain id or peer count.</summary>
    NetworkInfo = 2,

    /// <summary>Reads account or contract state.</summary>
    ReadState = 3,

    /// <summary>Reads blocks or headers.</summary>
    QueryBlocks = 4,

    /// <summary>Reads transactions.</summary>
    QueryTransactions = 5,

    /// <summary>Reads receipts.</summary>
    QueryReceipts = 6,

    /// <summary>Reads logs.</summary>
    QueryLogs = 7,

    /// <summary>Estimates gas or fees.</summary>
    FeeEstimate = 8,

    /// <summary>Executes calls without committing them, such as <c>eth_call</c>.</summary>
    Simulate = 9,

    /// <summary>Opens a subscription.</summary>
    Subscribe = 10,

    /// <summary>Closes a subscription.</summary>
    Unsubscribe = 11,

    /// <summary>Creates, polls or removes a filter.</summary>
    ManageFilters = 12,

    /// <summary>Submits a transaction.</summary>
    SubmitTransaction = 13,

    /// <summary>Asks the node to sign data.</summary>
    Sign = 14,

    /// <summary>Manages accounts held by the node.</summary>
    AccountManagement = 15,

    /// <summary>Reads the transaction pool.</summary>
    Mempool = 16,

    /// <summary>Traces execution.</summary>
    Trace = 17,

    /// <summary>Administers the node.</summary>
    NodeAdmin = 18,

    /// <summary>Changes node or development-chain state, such as <c>anvil_</c> or <c>evm_</c> methods.</summary>
    NodeMaintenance = 19,

    /// <summary>Controls mining.</summary>
    Mining = 20,

    /// <summary>Talks to the consensus engine, such as <c>engine_</c> methods.</summary>
    ConsensusEngine = 21,

    /// <summary>A wallet method, such as <c>wallet_</c> methods.</summary>
    Wallet = 22,

    /// <summary>A message the node pushes, such as a subscription notification.</summary>
    ServerPush = 23,
}
