using EccentricWare.Web3.RPC.Evm;

namespace EccentricWare.Web3.RPC.Parsing;

/// <summary>
/// The parser settings for one direction (§4.6): profile, dialect and limits. <see cref="RpcOptions.Request"/> and
/// <see cref="RpcOptions.Response"/> each hold one. Start from <see cref="Default"/> or <see cref="ResponseDefault"/> and
/// change members with a <see langword="with"/> expression. Instances are immutable and safe to share.
/// </summary>
/// <remarks>
/// <c>TypedDataLimits</c> (§9.7) joins this record in P4. For responses, <see cref="Profile"/> holds the request-side
/// §6.5 rows.
/// shortcut: responses use the request-side profile rows instead of the §10.1 response profile, switch to that profile in
/// P5 when the response parser lands.
/// </remarks>
public sealed record RpcParserOptions
{
    /// <summary>The request defaults: <see cref="RpcProfile.Strict"/>, <see cref="RpcDialect.Unknown"/> and <see cref="RpcParserLimits.Default"/>.</summary>
    public static RpcParserOptions Default { get; } = new();

    /// <summary>The response defaults: <see cref="RpcProfile.Strict"/>, <see cref="RpcDialect.Unknown"/> and <see cref="RpcParserLimits.ResponseDefault"/>.</summary>
    public static RpcParserOptions ResponseDefault { get; } = new() { Limits = RpcParserLimits.ResponseDefault };

    /// <summary>The profile (§6.5). Defaults to <see cref="RpcProfile.Strict"/>.</summary>
    public RpcProfile Profile { get; init; } = RpcProfile.Strict;

    /// <summary>The node that raw-forwarded bytes go to (§6.6). Defaults to <see cref="RpcDialect.Unknown"/>.</summary>
    public RpcDialect Dialect { get; init; } = RpcDialect.Unknown;

    /// <summary>The size and count limits (§6.2). Defaults to <see cref="RpcParserLimits.Default"/>.</summary>
    public RpcParserLimits Limits { get; init; } = RpcParserLimits.Default;

    /// <summary>
    /// The EVM nested-list limits (§6.2). Defaults to <see cref="EvmLimits.Default"/>.
    /// Not enforced in 0.1.0; enforced from P3 (§9.4).
    /// </summary>
    public EvmLimits Evm { get; init; } = EvmLimits.Default;

    /// <summary>Whether the profile is set, the dialect is defined, and both sets of limits are valid. Allocates nothing.</summary>
    public bool IsValid => Validate(null, nameof(RpcParserOptions));

    /// <summary>Checks every member, adding one message per failure to <paramref name="errors"/>.</summary>
    /// <param name="errors">Receives the messages, or null to only test.</param>
    /// <param name="path">The option path that prefixes each message, such as <c>Request</c>.</param>
    /// <returns>Whether every member passed.</returns>
    internal bool Validate(List<string>? errors, string path)
    {
        // Profile is non-nullable, but callers without nullable checks can still pass null.
        // Messages are built only when collected (errors?.Add skips its argument), so IsValid allocates nothing.
        bool valid = true;
        if (Profile is null)
        {
            valid = false;
            errors?.Add($"{path}.Profile is null.");
        }

        if (!Enum.IsDefined(Dialect))
        {
            valid = false;
            errors?.Add($"{path}.Dialect is undefined ({(byte)Dialect}).");
        }

        valid &= Limits.Validate(errors, errors is null ? path : $"{path}.Limits");
        valid &= Evm.Validate(errors, errors is null ? path : $"{path}.Evm");
        return valid;
    }
}
