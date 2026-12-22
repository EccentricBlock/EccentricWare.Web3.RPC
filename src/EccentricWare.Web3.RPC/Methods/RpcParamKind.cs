using System.Diagnostics.CodeAnalysis;

namespace EccentricWare.Web3.RPC.Methods;

/// <summary>
/// The kind of one positional parameter (§9.1). Each kind names a grammar or a validated structure.
/// Codes 200 to 239 are reserved for Solana.
/// </summary>
public enum RpcParamKind : byte
{
    /// <summary>Checked for syntax and duplicates only.</summary>
    Opaque = 0,

    /// <summary>An <c>ADDRESS</c>: <c>0x</c> and 40 hex digits.</summary>
    Address = 1,

    /// <summary>A <c>QUANTITY64</c>: <c>0x</c> and 1 to 16 hex digits.</summary>
    Quantity64 = 2,

    /// <summary>A <c>QUANTITY256</c>: <c>0x</c> and 1 to 64 hex digits.</summary>
    Quantity256 = 3,

    /// <summary>A <c>QUANTITY_OR_DECIMAL</c>: a <c>QUANTITY64</c>, a bare non-negative JSON integer or a decimal string, all at most 2^64 - 1, with no escapes.</summary>
    QuantityOrDecimal = 4,

    /// <summary>A <c>JSON_UINT</c>: a bare non-negative JSON integer up to 2^64 - 1.</summary>
    JsonUInt = 5,

    /// <summary>A <c>JSON_INT</c>: a bare JSON integer within <see cref="int"/>.</summary>
    JsonInt = 6,

    /// <summary>A <c>DATA</c> byte string: <c>0x</c> and an even number of hex digits.</summary>
    Data = 7,

    /// <summary>A <c>HASH32</c>: <c>0x</c> and 64 hex digits.</summary>
    Hash32 = 8,

    /// <summary>A <c>STORAGE_SLOT</c>: <c>0x</c> and 1 to 64 hex digits.</summary>
    StorageSlot = 9,

    /// <summary>A JSON boolean.</summary>
    Bool = 10,

    /// <summary>A string of at most 1 KiB.</summary>
    [SuppressMessage("Naming", "CA1720:Identifier contains type name", Justification = "Normative member name from spec Appendix F.")]
    String = 11,

    /// <summary>A secret, such as a password. The library records its range only and never decodes, caches or logs it.</summary>
    Secret = 12,

    /// <summary>A <c>BLOCK_TAG</c>: a named tag or a <c>QUANTITY64</c>.</summary>
    BlockTag = 13,

    /// <summary>A <c>BLOCK_ID</c>: a block tag, a block hash or a block-id object.</summary>
    BlockId = 14,

    /// <summary>An array of <c>STORAGE_SLOT</c>.</summary>
    StorageSlotArray = 15,

    /// <summary>An array of <c>HASH32</c>.</summary>
    Hash32Array = 16,

    /// <summary>A <c>FLOAT_ARRAY</c>: up to 100 strictly increasing numbers in [0, 100].</summary>
    FloatArray = 17,

    /// <summary>An array of trace type names.</summary>
    TraceTypes = 18,

    /// <summary>An EVM call object.</summary>
    CallObject = 19,

    /// <summary>A log filter object.</summary>
    FilterObject = 20,

    /// <summary>A state override map.</summary>
    StateOverride = 21,

    /// <summary>A block overrides object.</summary>
    BlockOverrides = 22,

    /// <summary>An <c>eth_simulateV1</c> payload.</summary>
    SimulatePayload = 23,

    /// <summary>A storage-values request: a map from address to an array of slots.</summary>
    StorageValuesRequest = 24,

    /// <summary>A signed raw transaction in <c>DATA</c> form.</summary>
    RawTransaction = 25,

    /// <summary>An EIP-712 typed-data document.</summary>
    TypedData = 26,

    /// <summary>A subscription kind name, such as <c>newHeads</c>.</summary>
    SubscriptionKind = 27,

    /// <summary>The options object of a subscription.</summary>
    SubscriptionOptions = 28,

    /// <summary>A <c>SUBSCRIPTION_ID</c>.</summary>
    SubscriptionId = 29,

    /// <summary>A <c>FILTER_ID</c>.</summary>
    FilterId = 30,

    /// <summary>A trace config object.</summary>
    TraceConfig = 31,

    /// <summary>A trace-call config object, which can also carry state and block overrides.</summary>
    TraceCallConfig = 32,

    /// <summary>The <c>params</c> object of a subscription notification.</summary>
    SubscriptionNotification = 33,
}
