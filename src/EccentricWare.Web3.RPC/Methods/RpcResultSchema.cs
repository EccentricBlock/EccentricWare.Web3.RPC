namespace EccentricWare.Web3.RPC.Methods;

/// <summary>The expected <c>result</c> of a method. Two schemas are equal when all three properties match.</summary>
public sealed record RpcResultSchema
{
    /// <summary>Creates a result schema.</summary>
    /// <param name="kind">The result's shape. Must be a defined <see cref="RpcResultSchemaKind"/>.</param>
    /// <param name="nullable"><see langword="true"/> when the result may be <c>null</c>.</param>
    /// <param name="maxDepth">The deepest JSON nesting the result may have. Must be 1 or more.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="kind"/> is undefined, or <paramref name="maxDepth"/> is less than 1.</exception>
    public RpcResultSchema(RpcResultSchemaKind kind, bool nullable, int maxDepth)
    {
        if (!Enum.IsDefined(kind))
        {
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "The result kind is undefined.");
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(maxDepth, 1);

        Kind = kind;
        Nullable = nullable;
        MaxDepth = maxDepth;
    }

    /// <summary>The result's shape.</summary>
    public RpcResultSchemaKind Kind { get; }

    /// <summary><see langword="true"/> when the result may be <c>null</c>.</summary>
    public bool Nullable { get; }

    /// <summary>
    /// The deepest JSON nesting the result may have. The response reader raises its depth limit to this value,
    /// capped by <c>EffectiveDepthCeiling</c>.
    /// </summary>
    public int MaxDepth { get; }
}
