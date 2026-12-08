using System.Diagnostics.CodeAnalysis;

namespace EccentricWare.Web3.RPC;

/// <summary>
/// Notable facts about one message that the parser accepted. <see cref="RpcFlagSets"/> groups them for policy.
/// Test flags with bitwise operations, never by numeric order.
/// </summary>
[SuppressMessage("Naming", "CA1711:Identifiers should not have incorrect suffix", Justification = "Normative name from spec Appendix F.")]
[Flags]
public enum RpcMessageFlags : ulong
{
    /// <summary>No flags.</summary>
    None = 0,

    /// <summary>The message is a notification (a request with no <c>id</c>).</summary>
    Notification = 1UL << 0,

    /// <summary>The profile tolerated a missing <c>jsonrpc</c> member.</summary>
    JsonRpcMissing = 1UL << 1,

    /// <summary>The message has envelope members the parser ignored.</summary>
    UnknownMembers = 1UL << 2,

    /// <summary>The method name contained an escape; the parser unescaped it into the arena.</summary>
    MethodEscaped = 1UL << 3,

    /// <summary>The method name folds to a registered name without being identical to it. It matches no method.</summary>
    MethodFoldVariant = 1UL << 4,

    /// <summary>The method name has a byte outside 0x21 to 0x7E.</summary>
    MethodNotAscii = 1UL << 5,

    /// <summary><c>params</c> was <c>null</c>, and the parser treated it as absent.</summary>
    ParamsNull = 1UL << 6,

    /// <summary>The parser did not extract parameters for this message.</summary>
    ParamsNotExtracted = 1UL << 7,

    /// <summary>The <c>params</c> array has elements beyond the schema's <c>MaxCount</c>. The parser did not scan them.</summary>
    ExtraParams = 1UL << 8,

    /// <summary>The method's schema is opaque, so the parser checked the parameters for syntax only.</summary>
    OpaqueParams = 1UL << 9,

    /// <summary>A validated object has keys its grammar does not define.</summary>
    UnknownKeys = 1UL << 10,

    /// <summary>A validated object has a key that folds to a known key without being identical to it.</summary>
    KeyFoldVariant = 1UL << 11,

    /// <summary>A validated string value contained an escape; the parser unescaped it.</summary>
    EscapedValue = 1UL << 12,

    /// <summary>The <c>Permissive</c> profile accepted a value that failed its grammar. The value's fact is <c>Invalid</c>.</summary>
    GrammarLenient = 1UL << 13,

    /// <summary>A hex value uses the <c>0X</c> prefix.</summary>
    HexPrefixUpper = 1UL << 14,

    /// <summary>An EVM call object has both <c>data</c> and <c>input</c>.</summary>
    InputDataBothPresent = 1UL << 15,

    /// <summary>The <c>id</c> is <c>null</c>.</summary>
    IdNull = 1UL << 16,

    /// <summary>The numeric <c>id</c> has a fraction or an exponent.</summary>
    IdNotIntegral = 1UL << 17,

    /// <summary>Another request in the batch has the same <c>id</c>.</summary>
    DuplicateIdInBatch = 1UL << 18,

    /// <summary><c>params</c> came before <c>method</c>, so the parser extracted the parameters in a second pass.</summary>
    DeferredExtraction = 1UL << 19,

    /// <summary>An EVM call object has <c>to: null</c>.</summary>
    ToNull = 1UL << 20,

    /// <summary>The message uses a WebSocket-only method on HTTP.</summary>
    WebSocketOnlyOverHttp = 1UL << 21,

    /// <summary>The message has an EIP-712 typed-data parameter, whether or not it parsed.</summary>
    TypedDataPresent = 1UL << 22,

    /// <summary>The typed data uses a legacy format.</summary>
    TypedDataLegacy = 1UL << 23,

    /// <summary>The typed-data message has fields its type does not declare.</summary>
    TypedDataExtraMessageFields = 1UL << 24,

    /// <summary>A typed-data integer is a JSON number above 2^53 - 1, which some wallets read imprecisely.</summary>
    TypedDataImpreciseNumber = 1UL << 25,

    /// <summary>The <c>Permissive</c> profile tolerated a <c>jsonrpc</c> value other than <c>"2.0"</c>.</summary>
    JsonRpcInvalid = 1UL << 26,

    /// <summary>The <c>Permissive</c> profile tolerated fewer parameters than the schema requires.</summary>
    MissingParams = 1UL << 27,

    /// <summary>The <c>Permissive</c> profile tolerated a scalar <c>params</c> and did not extract it.</summary>
    ParamsScalar = 1UL << 28,

    /// <summary>The typed-data domain gives <c>chainId</c> as a string.</summary>
    TypedDataChainIdString = 1UL << 29,

    /// <summary>The typed-data domain has no <c>chainId</c>.</summary>
    TypedDataNoChainId = 1UL << 30,

    /// <summary>The typed-data domain has no <c>verifyingContract</c>.</summary>
    TypedDataNoVerifyingContract = 1UL << 31,

    /// <summary>The response is part of a contiguous tail of geth timeout or size-limit errors.</summary>
    UpstreamTruncated = 1UL << 32,

    /// <summary>The response had both <c>result</c> and <c>error</c>, one of them <c>null</c>; the parser used the other.</summary>
    ResultOrErrorNull = 1UL << 33,

    /// <summary>The node rejected the whole batch, so this entry has no answer of its own.</summary>
    UpstreamBatchRejected = 1UL << 34,

    /// <summary>A response action changed this message.</summary>
    Mutated = 1UL << 35,

    /// <summary>The library answered this message without forwarding it.</summary>
    LocallyAnswered = 1UL << 36,

    /// <summary>The typed data's <c>primaryType</c> is <c>EIP712Domain</c>, so wallets sign only the domain separator.</summary>
    TypedDataDomainPrimary = 1UL << 37,

    /// <summary>A trace config names a tracer that is not built in. It may be JavaScript the node runs.</summary>
    CustomTracer = 1UL << 38,

    /// <summary>A trace config sets a timeout above <c>EvmLimits.MaxTraceTimeout</c>.</summary>
    TraceTimeoutOverride = 1UL << 39,

    /// <summary>An EIP-7702 authorisation has <c>chainId</c> 0, which makes it valid on every chain.</summary>
    AuthorizationAnyChain = 1UL << 40,

    /// <summary>The message addresses node-global state by id, such as a filter or subscription.</summary>
    TenantBoundId = 1UL << 41,

    /// <summary>An opaque region has two keys that are equal after Go case folding.</summary>
    OpaqueFoldDuplicate = 1UL << 42,

    /// <summary>The <c>Permissive</c> profile tolerated an <c>error.code</c> that is not an integer within <see cref="int"/>.</summary>
    ErrorCodeInvalid = 1UL << 43,

    /// <summary><c>error.message</c> is missing or not a string.</summary>
    ErrorMessageMissing = 1UL << 44,

    /// <summary>A response object has duplicate member names.</summary>
    DuplicateKeysInResult = 1UL << 45,

    /// <summary>The <c>Permissive</c> profile tolerated a server notification over HTTP.</summary>
    ServerNotificationOverHttp = 1UL << 46,
}
