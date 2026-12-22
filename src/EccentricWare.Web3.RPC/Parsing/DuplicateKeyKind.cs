namespace EccentricWare.Web3.RPC.Parsing;

/// <summary>How a key added to <see cref="DuplicateKeySet"/> relates to the keys already in the object.</summary>
internal enum DuplicateKeyKind : byte
{
    /// <summary>No earlier key folds to this one.</summary>
    None = 0,

    /// <summary>An earlier key is byte-equal after unescaping (I5).</summary>
    Exact = 1,

    /// <summary>An earlier key folds to this one, and none is byte-equal (I7, or <c>OpaqueFoldDuplicate</c> in opaque regions).</summary>
    FoldOnly = 2,
}
