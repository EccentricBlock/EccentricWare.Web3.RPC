namespace EccentricWare.Web3.RPC.Evm;

/// <summary>
/// Limits on the nested lists inside EVM parameters (§6.2). Exceeding any of them gives <c>NestedLimitExceeded</c>.
/// Change single limits with a <see langword="with"/> expression on <see cref="Default"/>.
/// <c>default(EvmLimits)</c> is all zeros and fails <see cref="IsValid"/>.
/// Not enforced in 0.1.0, which extracts no parameters; enforced from P3, with EVM extraction and deep validation
/// (§9.4, §9.5). 0.1.0 checks only that each limit is valid.
/// </summary>
public readonly record struct EvmLimits
{
    /// <summary>The defaults from the §6.2 table.</summary>
    public static EvmLimits Default { get; } = new()
    {
        MaxAccessListEntries = 1_024,
        MaxStorageKeysPerEntry = 1_024,
        MaxAuthorizations = 256,
        MaxBlobs = 6,
        MaxFilterAddresses = 1_000,
        MaxTopicAlternatives = 1_000,
        MaxSimulateBlocks = 16,
        MaxSimulateCallsPerBlock = 256,
        MaxSimulateCallsTotal = 1_024,
        MaxAuthorizationsPerSimulateCall = 64,
        MaxWithdrawals = 16,
    };

    /// <summary>The most entries in an access list.</summary>
    public int MaxAccessListEntries { get; init; }

    /// <summary>The most storage keys in one access-list entry.</summary>
    public int MaxStorageKeysPerEntry { get; init; }

    /// <summary>The most EIP-7702 authorisations in one transaction.</summary>
    public int MaxAuthorizations { get; init; }

    /// <summary>The most blobs in one transaction: 6 by default, the EIP-7594 per-transaction cap (F37).</summary>
    public int MaxBlobs { get; init; }

    /// <summary>The most addresses in a log filter.</summary>
    public int MaxFilterAddresses { get; init; }

    /// <summary>The most alternatives in one topic position: 1,000 by default, geth's cap (F27).</summary>
    public int MaxTopicAlternatives { get; init; }

    /// <summary>The most blocks in one <c>eth_simulateV1</c> call. geth allows 256 (F33).</summary>
    public int MaxSimulateBlocks { get; init; }

    /// <summary>The most calls in one simulated block. geth allows 5,000.</summary>
    public int MaxSimulateCallsPerBlock { get; init; }

    /// <summary>The most calls across one <c>eth_simulateV1</c> call. geth allows 10,000.</summary>
    public int MaxSimulateCallsTotal { get; init; }

    /// <summary>The most authorisations in one simulated call.</summary>
    public int MaxAuthorizationsPerSimulateCall { get; init; }

    /// <summary>The most withdrawals in a block override.</summary>
    public int MaxWithdrawals { get; init; }

    /// <summary>Whether every limit is at least 1.</summary>
    public bool IsValid => Validate(null, nameof(EvmLimits));

    /// <summary>Checks that every limit is at least 1, adding one message per failure to <paramref name="errors"/>.</summary>
    /// <param name="errors">Receives the messages, or null to only test.</param>
    /// <param name="path">The option path that prefixes each message, such as <c>Request.Evm</c>.</param>
    /// <returns>Whether every limit passed.</returns>
    internal bool Validate(List<string>? errors, string path)
    {
        bool valid = OptionsValidation.AtLeast(errors, path, nameof(MaxAccessListEntries), MaxAccessListEntries, 1);
        valid &= OptionsValidation.AtLeast(errors, path, nameof(MaxStorageKeysPerEntry), MaxStorageKeysPerEntry, 1);
        valid &= OptionsValidation.AtLeast(errors, path, nameof(MaxAuthorizations), MaxAuthorizations, 1);
        valid &= OptionsValidation.AtLeast(errors, path, nameof(MaxBlobs), MaxBlobs, 1);
        valid &= OptionsValidation.AtLeast(errors, path, nameof(MaxFilterAddresses), MaxFilterAddresses, 1);
        valid &= OptionsValidation.AtLeast(errors, path, nameof(MaxTopicAlternatives), MaxTopicAlternatives, 1);
        valid &= OptionsValidation.AtLeast(errors, path, nameof(MaxSimulateBlocks), MaxSimulateBlocks, 1);
        valid &= OptionsValidation.AtLeast(errors, path, nameof(MaxSimulateCallsPerBlock), MaxSimulateCallsPerBlock, 1);
        valid &= OptionsValidation.AtLeast(errors, path, nameof(MaxSimulateCallsTotal), MaxSimulateCallsTotal, 1);
        valid &= OptionsValidation.AtLeast(errors, path, nameof(MaxAuthorizationsPerSimulateCall), MaxAuthorizationsPerSimulateCall, 1);
        valid &= OptionsValidation.AtLeast(errors, path, nameof(MaxWithdrawals), MaxWithdrawals, 1);
        return valid;
    }
}
