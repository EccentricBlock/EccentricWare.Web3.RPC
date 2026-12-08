using EccentricWare.Web3.RPC.Parsing;

namespace EccentricWare.Web3.RPC.Tests.TestSupport;

/// <summary>The request parser options for each built-in profile, shared by the walk and parser tests.</summary>
internal static class TestProfiles
{
    public static readonly RpcParserOptions Strict = RpcParserOptions.Default;

    public static readonly RpcParserOptions Compatible = RpcParserOptions.Default with { Profile = RpcProfile.Compatible };

    public static readonly RpcParserOptions Permissive = RpcParserOptions.Default with { Profile = RpcProfile.Permissive };

    /// <summary>The options for a profile named in a data row.</summary>
    public static RpcParserOptions ByName(string name) => name switch
    {
        "Strict" => Strict,
        "Compatible" => Compatible,
        "Permissive" => Permissive,
        _ => throw new ArgumentException(name, nameof(name)),
    };

    public static RpcParserOptions WithLimits(RpcParserOptions options, Func<RpcParserLimits, RpcParserLimits> limits) =>
        options with { Limits = limits(options.Limits) };
}
