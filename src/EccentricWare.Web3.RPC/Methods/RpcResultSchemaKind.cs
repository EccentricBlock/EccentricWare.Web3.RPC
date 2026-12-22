using System.Diagnostics.CodeAnalysis;

namespace EccentricWare.Web3.RPC.Methods;

/// <summary>The expected shape of a method's <c>result</c>.</summary>
public enum RpcResultSchemaKind : byte
{
    /// <summary>Any JSON value, unchecked.</summary>
    Opaque = 0,

    /// <summary>Always <c>null</c>.</summary>
    Null = 1,

    /// <summary>A boolean.</summary>
    Bool = 2,

    /// <summary>A string.</summary>
    [SuppressMessage("Naming", "CA1720:Identifier contains type name", Justification = "Normative member name from spec Appendix F.")]
    String = 3,

    /// <summary>A hex quantity.</summary>
    Quantity = 4,

    /// <summary>A hex byte string.</summary>
    Data = 5,

    /// <summary>A 32-byte hash.</summary>
    Hash = 6,

    /// <summary>An address.</summary>
    Address = 7,

    /// <summary>An array of addresses.</summary>
    AddressArray = 8,

    /// <summary>An array of byte strings.</summary>
    DataArray = 9,

    /// <summary>An array of hashes.</summary>
    HashArray = 10,

    /// <summary>A block object.</summary>
    Block = 11,

    /// <summary>A block header object.</summary>
    Header = 12,

    /// <summary>A transaction object.</summary>
    Transaction = 13,

    /// <summary>An array of transaction objects.</summary>
    TransactionArray = 14,

    /// <summary>A receipt object.</summary>
    Receipt = 15,

    /// <summary>An array of receipt objects.</summary>
    ReceiptArray = 16,

    /// <summary>A log object.</summary>
    Log = 17,

    /// <summary>An array of log objects.</summary>
    LogArray = 18,

    /// <summary>An array of hashes or an array of logs, as filter changes return.</summary>
    HashOrLogArray = 19,

    /// <summary>An <c>eth_feeHistory</c> result.</summary>
    FeeHistory = 20,

    /// <summary>An <c>eth_getProof</c> result.</summary>
    AccountProof = 21,

    /// <summary>An <c>eth_syncing</c> result: <c>false</c> or a status object.</summary>
    SyncStatus = 22,

    /// <summary>An <c>eth_createAccessList</c> result.</summary>
    AccessListResult = 23,

    /// <summary>An <c>eth_simulateV1</c> result.</summary>
    SimulateResult = 24,

    /// <summary>A trace result.</summary>
    Trace = 25,

    /// <summary>A filter id.</summary>
    FilterId = 26,

    /// <summary>A subscription id.</summary>
    SubscriptionId = 27,

    /// <summary>An array of strings.</summary>
    StringArray = 28,
}
