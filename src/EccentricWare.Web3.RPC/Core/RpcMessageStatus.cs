namespace EccentricWare.Web3.RPC;

/// <summary>
/// The result of validating one message. When a message has several faults, the walk reports the lowest value,
/// so a lower value means higher precedence. Use equality tests: the order carries no other meaning.
/// </summary>
public enum RpcMessageStatus : byte
{
    /// <summary>The message is valid.</summary>
    Success = 0,

    /// <summary>A batch item is not a JSON object.</summary>
    NotAnObject = 1,

    /// <summary>An object has more than <c>MaxMembersPerObject</c> members.</summary>
    TooManyMembers = 2,

    /// <summary>A raw key is longer than <c>MaxKeyBytes</c>.</summary>
    KeyTooLong = 3,

    /// <summary>A member name or an interpreted string has an invalid escape, such as a lone surrogate.</summary>
    InvalidEscape = 4,

    /// <summary>Two members of the message object are equal after unescaping.</summary>
    DuplicateMember = 5,

    /// <summary>A member name folds to <c>jsonrpc</c>, <c>id</c>, <c>method</c>, <c>params</c>, <c>result</c> or <c>error</c> without being identical to it.</summary>
    FoldedMemberName = 6,

    /// <summary>The message has a member the profile does not allow.</summary>
    UnknownMember = 7,

    /// <summary>The <c>jsonrpc</c> member is missing.</summary>
    MissingJsonRpc = 8,

    /// <summary>The <c>jsonrpc</c> member is not the string <c>"2.0"</c>.</summary>
    InvalidJsonRpc = 9,

    /// <summary>The <c>id</c> is not a string, number or <c>null</c>.</summary>
    InvalidId = 10,

    /// <summary>The raw <c>id</c> token is longer than <c>MaxIdBytes</c>.</summary>
    IdTooLong = 11,

    /// <summary>The <c>id</c> is <c>null</c> and the profile rejects it.</summary>
    NullId = 12,

    /// <summary>The numeric <c>id</c> has a fraction or an exponent and the profile rejects it.</summary>
    IdNotIntegral = 13,

    /// <summary>A request has no <c>method</c> member.</summary>
    MissingMethod = 14,

    /// <summary>The <c>method</c> member is not a string.</summary>
    InvalidMethod = 15,

    /// <summary>The unescaped method name is longer than <c>MaxMethodBytes</c>.</summary>
    MethodTooLong = 16,

    /// <summary>The method name has a byte outside 0x21 to 0x7E and the profile rejects it.</summary>
    MethodNotAscii = 17,

    /// <summary>The method name contains an escape and the profile rejects it.</summary>
    MethodEscaped = 18,

    /// <summary>The method name folds to a registered name without being identical to it.</summary>
    MethodFoldVariant = 19,

    /// <summary><c>params</c> has a shape the method or profile does not accept.</summary>
    InvalidParamsShape = 20,

    /// <summary>The <c>params</c> array has more than <c>MaxParams</c> elements.</summary>
    ParamsLimitExceeded = 21,

    /// <summary>The request has fewer parameters than its schema requires.</summary>
    TooFewParams = 22,

    /// <summary>The request has more parameters than its schema declares.</summary>
    TooManyParams = 23,

    /// <summary>Two keys in an object other than the message object are equal, fold to the same known key, or decode to the same map key.</summary>
    DuplicateKey = 24,

    /// <summary>A key in a validated object folds to a known key without being identical to it.</summary>
    FoldVariantKey = 25,

    /// <summary>A validated object has a key its grammar does not define.</summary>
    UnknownKey = 26,

    /// <summary>A validated string value contains an escape and the profile rejects it.</summary>
    EscapedValue = 27,

    /// <summary>A parameter value fails its grammar.</summary>
    InvalidValue = 28,

    /// <summary>EVM call object: <c>data</c> and <c>input</c> are both non-null and decode to different bytes.</summary>
    InputDataMismatch = 29,

    /// <summary>A nested limit, such as <c>MaxMapEntries</c> or an <c>EvmLimits</c> value, is exceeded.</summary>
    NestedLimitExceeded = 30,

    /// <summary>The message has more than <c>MaxFieldsPerMessage</c> fields.</summary>
    TooManyFields = 31,

    /// <summary>The arena exceeded <c>MaxArenaBytes</c>, or the pool refused an arena rent.</summary>
    ArenaExhausted = 32,

    /// <summary>A request-direction message carries <c>result</c> or <c>error</c>.</summary>
    ForbiddenMember = 33,

    /// <summary>A key of the envelope or of a validated object has a byte the dialect does not allow (0x80 or above).</summary>
    NonAsciiKey = 34,

    /// <summary>A response does not have exactly one of <c>result</c> and <c>error</c>.</summary>
    InvalidResponseShape = 40,

    /// <summary>A response's <c>error</c> member is not a valid JSON-RPC error object.</summary>
    InvalidErrorObject = 41,

    /// <summary>A server notification arrived where none was expected.</summary>
    UnexpectedServerNotification = 42,
}
