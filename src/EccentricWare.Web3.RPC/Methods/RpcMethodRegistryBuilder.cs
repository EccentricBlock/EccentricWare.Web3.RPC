using System.Diagnostics.CodeAnalysis;

namespace EccentricWare.Web3.RPC.Methods;

/// <summary>
/// Collects method descriptors and builds an <see cref="RpcMethodRegistry"/> (§8.2). A builder is not thread-safe.
/// </summary>
/// <remarks>shortcut: P1 builds empty registries only; descriptors, <c>Add</c>, <c>Replace</c> and the built-in tables arrive in P2.</remarks>
public sealed class RpcMethodRegistryBuilder
{
    /// <summary>Builds a registry. Each call returns a new instance with its own identity.</summary>
    /// <returns>The registry.</returns>
    [SuppressMessage("Performance", "CA1822:Mark members as static", Justification = "P2 builds from the descriptors this instance collects.")]
    public RpcMethodRegistry Build() => new();
}
