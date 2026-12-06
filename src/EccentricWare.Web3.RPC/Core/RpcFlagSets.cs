// Core depends on Parsing by design: the flag sets are chosen by RpcDialect (Appendix F), which §4.2 places in Parsing.
using EccentricWare.Web3.RPC.Parsing;

namespace EccentricWare.Web3.RPC;

/// <summary>Groups of <see cref="RpcMessageFlags"/> that consumer policy acts on (§15.3).</summary>
public static class RpcFlagSets
{
    /// <summary>The library could not interpret everything a node would act on. Reject these messages or handle them specially.</summary>
    public static readonly RpcMessageFlags InspectionIncomplete =
        RpcMessageFlags.ParamsNotExtracted
        | RpcMessageFlags.OpaqueParams
        | RpcMessageFlags.OpaqueFoldDuplicate
        | RpcMessageFlags.ExtraParams
        | RpcMessageFlags.MissingParams
        | RpcMessageFlags.ParamsScalar
        | RpcMessageFlags.GrammarLenient
        | RpcMessageFlags.TypedDataLegacy
        | RpcMessageFlags.TypedDataDomainPrimary
        | RpcMessageFlags.WebSocketOnlyOverHttp;

    /// <summary>Legitimate clients rarely produce these. Several point to phishing or replay risk.</summary>
    public static readonly RpcMessageFlags Suspicious =
        RpcMessageFlags.MethodEscaped
        | RpcMessageFlags.MethodFoldVariant
        | RpcMessageFlags.MethodNotAscii
        | RpcMessageFlags.HexPrefixUpper
        | RpcMessageFlags.DuplicateIdInBatch
        | RpcMessageFlags.JsonRpcInvalid
        | RpcMessageFlags.TypedDataExtraMessageFields
        | RpcMessageFlags.TypedDataImpreciseNumber
        | RpcMessageFlags.TypedDataNoChainId
        | RpcMessageFlags.TypedDataNoVerifyingContract
        | RpcMessageFlags.AuthorizationAnyChain;

    /// <summary>Requests that can consume large node resources.</summary>
    public static readonly RpcMessageFlags ResourceIntensive =
        RpcMessageFlags.CustomTracer
        | RpcMessageFlags.TraceTimeoutOverride;

    /// <summary>Requests that address node-global state by id. Route them through tenant maps or reject them.</summary>
    public static readonly RpcMessageFlags TenantSensitive = RpcMessageFlags.TenantBoundId;

    private const RpcMessageFlags RawForwardingUnsafeAll =
        RpcMessageFlags.KeyFoldVariant
        | RpcMessageFlags.UnknownKeys
        | RpcMessageFlags.UnknownMembers;

    /// <summary>
    /// Flags whose raw bytes some node may read differently from the library. Forward these messages canonically, never raw.
    /// </summary>
    /// <param name="dialect">
    /// The node dialect raw bytes go to. <see cref="RpcDialect.Geth"/> drops <see cref="RpcMessageFlags.KeyFoldVariant"/>,
    /// because Go folds keys the way the library does. Every other value, including an undefined one, returns the full set.
    /// </param>
    /// <returns>The mask for <paramref name="dialect"/>.</returns>
    public static RpcMessageFlags RawForwardingUnsafe(RpcDialect dialect = RpcDialect.Unknown) =>
        dialect == RpcDialect.Geth
            ? RawForwardingUnsafeAll & ~RpcMessageFlags.KeyFoldVariant
            : RawForwardingUnsafeAll;
}
