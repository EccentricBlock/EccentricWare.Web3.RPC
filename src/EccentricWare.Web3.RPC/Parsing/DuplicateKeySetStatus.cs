namespace EccentricWare.Web3.RPC.Parsing;

/// <summary>The outcome of <see cref="DuplicateKeySet.Add"/>.</summary>
internal enum DuplicateKeySetStatus : byte
{
    /// <summary>The key was classified, and stored unless it was an exact duplicate.</summary>
    Success = 0,

    /// <summary>The key has an invalid escape (I8). The set is unchanged.</summary>
    InvalidEscape = 1,

    /// <summary>
    /// The buffer pool refused the storage the key needs. The set is unchanged, apart from storage it may already have
    /// rented. The walk maps this status to <c>ArenaExhausted</c> (§5.5).
    /// </summary>
    BudgetExhausted = 2,
}
