using System.Globalization;

namespace EccentricWare.Web3.RPC.Parsing;

/// <summary>
/// The size and count limits for one direction (§6.2). Use <see cref="Default"/> for requests and
/// <see cref="ResponseDefault"/> for responses, and change single limits with a <see langword="with"/> expression.
/// <c>default(RpcParserLimits)</c> is all zeros and fails <see cref="IsValid"/>.
/// </summary>
/// <remarks>
/// Cells marked n/a in the §6.2 table hold valid values the walk does not read in that direction: for responses,
/// <see cref="MaxMapEntries"/>, <see cref="MaxNestedDocuments"/>, <see cref="MaxParams"/> and
/// <see cref="MaxFieldsPerMessage"/> copy the request values; for requests, <see cref="MaxDepthCeiling"/> equals
/// <see cref="MaxDepth"/>. Raising <see cref="MaxDepth"/> alone is valid: <see cref="EffectiveDepthCeiling"/> never
/// falls below it.
/// </remarks>
public readonly record struct RpcParserLimits
{
    /// <summary>
    /// The exclusive upper bound on <see cref="MaxPayloadBytes"/> + <see cref="MaxArenaBytes"/>: 2³⁰ (§5.2). It keeps
    /// every offset in the unified payload and arena space well inside <see cref="int"/>.
    /// </summary>
    public const int MaxAddressSpaceBytes = 1 << 30;

    /// <summary>The request defaults from the §6.2 table.</summary>
    public static RpcParserLimits Default { get; } = new()
    {
        MaxPayloadBytes = 4 << 20,
        MaxArenaBytes = 8 << 20,
        MaxDepth = 32,
        MaxDepthCeiling = 32,
        MaxBatchItems = 100,
        MaxMembersPerObject = 64,
        MaxMapEntries = 1_024,
        MaxNestedDocuments = 8,
        MaxInjectedJsonBytes = 1 << 20,
        MaxIdBytes = 128,
        MaxMethodBytes = 128,
        MaxParams = 16,
        MaxFieldsPerMessage = 64,
        MaxKeyBytes = 1_024,
    };

    /// <summary>The response defaults from the §6.2 table.</summary>
    public static RpcParserLimits ResponseDefault { get; } = new()
    {
        MaxPayloadBytes = 32 << 20,
        MaxArenaBytes = 16 << 20,
        MaxDepth = 64,
        MaxDepthCeiling = 4_096,
        MaxBatchItems = 1_000,
        MaxMembersPerObject = 65_536,
        MaxMapEntries = 1_024,
        MaxNestedDocuments = 8,
        MaxInjectedJsonBytes = 1 << 20,
        MaxIdBytes = 128,
        MaxMethodBytes = 128,
        MaxParams = 16,
        MaxFieldsPerMessage = 64,
        MaxKeyBytes = 1_024,
    };

    /// <summary>The largest payload, in bytes. A larger one gives <c>PayloadTooLarge</c>.</summary>
    public int MaxPayloadBytes { get; init; }

    /// <summary>The most arena bytes one envelope may use (§5.2). Exceeding it gives <c>ArenaExhausted</c>.</summary>
    public int MaxArenaBytes { get; init; }

    /// <summary>The deepest nesting allowed, from 1 to 4,096. Exceeding it gives <c>DepthExceeded</c>.</summary>
    public int MaxDepth { get; init; }

    /// <summary>
    /// The upper bound for depth raised by a result schema, from 1 to 4,096. Requests do not read it. Read
    /// <see cref="EffectiveDepthCeiling"/>, which also covers a <see cref="MaxDepth"/> set above this value.
    /// Not enforced in 0.1.0; enforced from P5, with the response parser (§6.1).
    /// </summary>
    public int MaxDepthCeiling { get; init; }

    /// <summary>
    /// The depth bound a reader may raise to: the larger of <see cref="MaxDepth"/> and <see cref="MaxDepthCeiling"/>.
    /// Not enforced in 0.1.0; enforced from P5, with the response parser (§6.1).
    /// </summary>
    public int EffectiveDepthCeiling => Math.Max(MaxDepth, MaxDepthCeiling);

    /// <summary>The most items in a batch. The walk stops at item <see cref="MaxBatchItems"/> + 1.</summary>
    public int MaxBatchItems { get; init; }

    /// <summary>The most members in any object, opaque regions included. Exceeding it gives <c>TooManyMembers</c>.</summary>
    public int MaxMembersPerObject { get; init; }

    /// <summary>
    /// The most entries in an address- or slot-keyed map. Exceeding it gives <c>NestedLimitExceeded</c>.
    /// Not enforced in 0.1.0; enforced from P3, with EVM extraction and deep validation (§9.4).
    /// </summary>
    public int MaxMapEntries { get; init; }

    /// <summary>
    /// The most nested typed-data documents in one payload. 0 allows none.
    /// Not enforced in 0.1.0; enforced from P4, with EIP-712 parsing (§9.11).
    /// </summary>
    public int MaxNestedDocuments { get; init; }

    /// <summary>
    /// The largest JSON supplied through a disposition or response action (§7.2), in bytes.
    /// Not enforced in 0.1.0; enforced from P5, with dispositions and response actions (§11.3, §12.3).
    /// </summary>
    public int MaxInjectedJsonBytes { get; init; }

    /// <summary>The longest raw <c>id</c> token, in bytes.</summary>
    public int MaxIdBytes { get; init; }

    /// <summary>The longest <c>method</c>, in bytes after unescaping. On responses it applies to server notifications.</summary>
    public int MaxMethodBytes { get; init; }

    /// <summary>The most <c>params</c> array elements for any method. Exceeding it gives <c>ParamsLimitExceeded</c>.</summary>
    public int MaxParams { get; init; }

    /// <summary>
    /// The most extracted fields per message.
    /// Not enforced in 0.1.0, which extracts no fields; enforced from P3, with EVM extraction (§9.4).
    /// </summary>
    public int MaxFieldsPerMessage { get; init; }

    /// <summary>The longest raw member name, in bytes. Exceeding it gives <c>KeyTooLong</c>.</summary>
    public int MaxKeyBytes { get; init; }

    /// <summary>
    /// Whether the limits can work together. Limits that every message consumes (payload, depth, batch items, members,
    /// id, method and key bytes) must be at least 1. Limits on optional content (arena, map entries, nested documents,
    /// injected JSON, params and fields) must be at least 0, where 0 allows none. <see cref="MaxDepthCeiling"/> must be
    /// at least 1; it may sit below <see cref="MaxDepth"/>. Neither <see cref="MaxDepth"/> nor <see cref="MaxDepthCeiling"/>
    /// may exceed 4,096, the deepest nesting the tokeniser tracks. <see cref="MaxPayloadBytes"/> + <see cref="MaxArenaBytes"/>
    /// must be below <see cref="MaxAddressSpaceBytes"/>. Allocates nothing, valid or not.
    /// </summary>
    public bool IsValid => Validate(null, nameof(RpcParserLimits));

    /// <summary>Checks every rule in <see cref="IsValid"/>, adding one message per failure to <paramref name="errors"/>.</summary>
    /// <param name="errors">Receives the messages, or null to only test.</param>
    /// <param name="path">The option path that prefixes each message, such as <c>Request.Limits</c>.</param>
    /// <returns>Whether every rule passed.</returns>
    internal bool Validate(List<string>? errors, string path)
    {
        bool valid = OptionsValidation.AtLeast(errors, path, nameof(MaxPayloadBytes), MaxPayloadBytes, 1);
        valid &= OptionsValidation.AtLeast(errors, path, nameof(MaxArenaBytes), MaxArenaBytes, 0);
        valid &= OptionsValidation.AtLeast(errors, path, nameof(MaxDepth), MaxDepth, 1);
        valid &= OptionsValidation.AtLeast(errors, path, nameof(MaxDepthCeiling), MaxDepthCeiling, 1);

        // §6.2 (MaxDepthCeiling): depth is capped at 4,096, and the tokeniser clamps anything above it silently.
        valid &= OptionsValidation.AtMost(errors, path, nameof(MaxDepth), MaxDepth, JsonTokenizer.MaxDepthCeiling);
        valid &= OptionsValidation.AtMost(errors, path, nameof(MaxDepthCeiling), MaxDepthCeiling, JsonTokenizer.MaxDepthCeiling);
        valid &= OptionsValidation.AtLeast(errors, path, nameof(MaxBatchItems), MaxBatchItems, 1);
        valid &= OptionsValidation.AtLeast(errors, path, nameof(MaxMembersPerObject), MaxMembersPerObject, 1);
        valid &= OptionsValidation.AtLeast(errors, path, nameof(MaxMapEntries), MaxMapEntries, 0);
        valid &= OptionsValidation.AtLeast(errors, path, nameof(MaxNestedDocuments), MaxNestedDocuments, 0);
        valid &= OptionsValidation.AtLeast(errors, path, nameof(MaxInjectedJsonBytes), MaxInjectedJsonBytes, 0);
        valid &= OptionsValidation.AtLeast(errors, path, nameof(MaxIdBytes), MaxIdBytes, 1);
        valid &= OptionsValidation.AtLeast(errors, path, nameof(MaxMethodBytes), MaxMethodBytes, 1);
        valid &= OptionsValidation.AtLeast(errors, path, nameof(MaxParams), MaxParams, 0);
        valid &= OptionsValidation.AtLeast(errors, path, nameof(MaxFieldsPerMessage), MaxFieldsPerMessage, 0);
        valid &= OptionsValidation.AtLeast(errors, path, nameof(MaxKeyBytes), MaxKeyBytes, 1);

        // Summed in long: two int limits near int.MaxValue would wrap in int and pass.
        long addressSpace = (long)MaxPayloadBytes + MaxArenaBytes;
        if (addressSpace >= MaxAddressSpaceBytes)
        {
            valid = false;
            errors?.Add(string.Create(
                CultureInfo.InvariantCulture,
                $"{path}.MaxPayloadBytes + MaxArenaBytes must be below 2^30 ({MaxAddressSpaceBytes}); it is {addressSpace}."));
        }

        return valid;
    }
}
