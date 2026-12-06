namespace EccentricWare.Web3.RPC.Parsing;

/// <summary>
/// How leniently the parser treats constructs that the invariants (§6.4) leave open: the envelope-level rows of §6.5.
/// Start from <see cref="Strict"/> (the default), <see cref="Compatible"/> or <see cref="Permissive"/>, and override
/// single rows with a <see langword="with"/> expression, for example
/// <c>RpcProfile.Compatible with { AllowDuplicateBatchIds = false }</c>. Instances are immutable and safe to share.
/// </summary>
/// <remarks>
/// <para>
/// Each row is a <see cref="bool"/>. <see langword="false"/> rejects the construct. <see langword="true"/> accepts it
/// with the handling the row describes (strip, ignore, unescape, treat as absent, or skip extraction) and sets the
/// row's flag. Every row the presets allow either cannot be read differently by any node, or sets a flag in
/// <see cref="RpcFlagSets.RawForwardingUnsafe"/>. A profile never relaxes an invariant.
/// </para>
/// <para>
/// Notifications (§6.5 notification row) are not a row: every profile allows and flags them, and consumers block them through
/// dispositions (§6.7, §20 DR8).
/// </para>
/// <para>
/// The method-level rows of §6.5 (fold-variant methods, parameter counts, validated objects, grammars, typed-data
/// numbers and the <c>0X</c> prefix) arrive with the registry and extraction in P2 and P3. The object-<c>params</c> row
/// (<see cref="AllowObjectParams"/>) depends only on the protocol, so it applies from 0.1.0.
/// </para>
/// </remarks>
public sealed record RpcProfile
{
    private RpcProfile()
    {
    }

    /// <summary>The default profile: rejects every row.</summary>
    public static RpcProfile Strict { get; } = new();

    /// <summary>Accepts what geth accepts and flags it, except a <c>jsonrpc</c> other than <c>"2.0"</c> and scalar <c>params</c>.</summary>
    public static RpcProfile Compatible { get; } = new()
    {
        AllowLeadingBom = true,
        AllowMissingJsonRpc = true,
        AllowUnknownEnvelopeMembers = true,
        AllowEscapedMethod = true,
        AllowNonAsciiMethod = true,
        AllowNullParams = true,
        AllowObjectParams = true,
        IsolateNonObjectBatchItems = true,
        IsolateFailingBatchItems = true,
        AllowDuplicateBatchIds = true,
        AllowNullId = true,
        AllowNonIntegralId = true,
        AllowOpaqueFoldDuplicates = true,
    };

    /// <summary>Allows and flags every row, and isolates every failing batch item.</summary>
    public static RpcProfile Permissive { get; } = Compatible with
    {
        AllowNonStandardJsonRpc = true,
        AllowScalarParams = true,
    };

    /// <summary>A UTF-8 byte order mark before the JSON. False gives <c>BomNotAllowed</c>; true strips it and sets <c>BomStripped</c>.</summary>
    public bool AllowLeadingBom { get; init; }

    /// <summary>No <c>jsonrpc</c> member (geth rejects it, F10). False gives <c>MissingJsonRpc</c>; true sets <c>JsonRpcMissing</c>.</summary>
    public bool AllowMissingJsonRpc { get; init; }

    /// <summary>A <c>jsonrpc</c> other than <c>"2.0"</c>. False gives <c>InvalidJsonRpc</c>; true sets <c>JsonRpcInvalid</c>.</summary>
    public bool AllowNonStandardJsonRpc { get; init; }

    /// <summary>A message member outside the JSON-RPC 2.0 set. False gives <c>UnknownMember</c>; true ignores it and sets <c>UnknownMembers</c>.</summary>
    public bool AllowUnknownEnvelopeMembers { get; init; }

    /// <summary>A <c>method</c> string containing escapes. False gives <c>MethodEscaped</c>; true unescapes it and sets <c>MethodEscaped</c>.</summary>
    public bool AllowEscapedMethod { get; init; }

    /// <summary>A <c>method</c> byte outside 0x21 to 0x7E. False gives <c>MethodNotAscii</c>; true sets <c>MethodNotAscii</c>, and the method matches nothing.</summary>
    public bool AllowNonAsciiMethod { get; init; }

    /// <summary><c>"params": null</c>. False gives <c>InvalidParamsShape</c>; true treats it as absent, as geth does, and sets <c>ParamsNull</c>.</summary>
    public bool AllowNullParams { get; init; }

    /// <summary><c>params</c> that is neither an array nor an object. False gives <c>InvalidParamsShape</c>; true skips extraction and sets <c>ParamsScalar</c>.</summary>
    public bool AllowScalarParams { get; init; }

    /// <summary>
    /// <c>params</c> that is an object, for a protocol whose methods take positional parameters only (§6.5 object-params
    /// row): EVM, whose node reads params positionally (F11). False gives <c>InvalidParamsShape</c>; true accepts the
    /// message without extracting anything and sets <c>ParamsNotExtracted</c> (part of
    /// <see cref="RpcFlagSets.InspectionIncomplete"/>). Other protocols are not affected.
    /// </summary>
    public bool AllowObjectParams { get; init; }

    /// <summary>
    /// A batch item that is not an object, or is <c>null</c> (§6.5 non-object batch item row). The item is a message
    /// with <c>NotAnObject</c> either way. False rejects the whole payload with <c>InvalidItem</c>; true leaves the
    /// failure on that item and parses the others. Items that fail any other check follow
    /// <see cref="IsolateFailingBatchItems"/> (§20 DR23). The envelope keeps every item, so writers answer each one (§6.7).
    /// </summary>
    public bool IsolateNonObjectBatchItems { get; init; }

    /// <summary>
    /// A batch item that is an object but fails any message check (§6.8). False rejects the whole payload with
    /// <c>InvalidItem</c>, as <c>Strict</c> requires; true leaves the failure on that item, so the payload status can
    /// stay <c>Success</c> beside failed items (<c>Compatible</c> and <c>Permissive</c>). Non-object items follow
    /// <see cref="IsolateNonObjectBatchItems"/>. The envelope keeps every item, so writers answer each one (§6.7).
    /// </summary>
    public bool IsolateFailingBatchItems { get; init; }

    /// <summary>
    /// Two items in one batch with equal ids under §10.3 (strings after unescaping, numbers by value). Every such item
    /// gets <c>DuplicateIdInBatch</c> in every profile, so writers can find them; false also rejects the payload with
    /// <c>DuplicateId</c>.
    /// </summary>
    public bool AllowDuplicateBatchIds { get; init; }

    /// <summary><c>"id": null</c>. False gives <c>NullId</c>; true sets <c>IdNull</c>.</summary>
    public bool AllowNullId { get; init; }

    /// <summary>A numeric <c>id</c> with a fraction or exponent. False gives <c>IdNotIntegral</c>; true sets <c>IdNotIntegral</c>.</summary>
    public bool AllowNonIntegralId { get; init; }

    /// <summary>
    /// Two keys in an opaque region that fold to the same name, which Go would resolve last-wins (§6.1). The parser
    /// sets <c>OpaqueFoldDuplicate</c> in every profile, Strict included, so <c>InspectionIncomplete</c> always reports
    /// it; this row decides only whether the message is also rejected with <c>DuplicateKey</c> (false, §20 DR11) or accepted
    /// (true). Not a §6.5 table row: §6.1 gives the per-profile rule.
    /// </summary>
    public bool AllowOpaqueFoldDuplicates { get; init; }
}
