namespace EccentricWare.Web3.RPC.Ingest;

/// <summary>
/// How the payload reader buffers and times a body stream (§5.6). The reader measures time with
/// <see cref="RpcOptions.Time"/>. Change members with a <see langword="with"/> expression on <see cref="Default"/>.
/// Instances are immutable and safe to share.
/// </summary>
public sealed record RpcIngestOptions
{
    // The longest due time a TimeProvider timer accepts: 4,294,967,294 ms (about 49.7 days). The reader could not arm
    // a longer deadline; the timer would throw.
    internal static readonly TimeSpan MaxTimerDuration = TimeSpan.FromMilliseconds(uint.MaxValue - 1.0);

    /// <summary>The defaults from §5.6.</summary>
    public static RpcIngestOptions Default { get; } = new();

    /// <summary>
    /// The first buffer size, in bytes, for a stream with no declared length. Defaults to 16 KiB. The reader never
    /// allocates more than <c>MaxPayloadBytes</c>.
    /// </summary>
    public int InitialBufferBytes { get; init; } = 16 * 1024;

    /// <summary>
    /// The largest declared length, in bytes, the reader allocates up front. Defaults to 64 KiB. Above it the buffer
    /// grows as bytes arrive, so a false declared length cannot reserve memory.
    /// </summary>
    public int TrustDeclaredLengthUpTo { get; init; } = 64 * 1024;

    /// <summary>The longest a body read may take. Defaults to 30 seconds. Exceeding it gives <c>PayloadTimeout</c>.</summary>
    public TimeSpan MaxReadDuration { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// The slowest data rate allowed after <see cref="DataRateGracePeriod"/>, in bytes per second. Defaults to 4 KiB/s.
    /// It applies to the average since the start of the read and to every sliding 2 s window that closes after the
    /// grace period (measured in 250 ms steps), so a body that sends a burst and then stalls breaches it about 2 s after
    /// its last bytes. The window moves in 250 ms steps and ignores the step in progress, so a sender can stay up to about
    /// 11% under the nominal rate for a moment without breaching it. A bursty sender whose bytes over any 2 s window fall
    /// below the rate is rejected, even when its average since the start is above it (§20 DR18). A slower body gives
    /// <c>PayloadTimeout</c>; 0 turns the check off.
    /// </summary>
    public int MinDataRateBytesPerSecond { get; init; } = 4 * 1024;

    /// <summary>How long a read runs before <see cref="MinDataRateBytesPerSecond"/> applies. Defaults to 2 seconds.</summary>
    public TimeSpan DataRateGracePeriod { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Whether the settings can work: both buffer sizes at least 1, <see cref="MaxReadDuration"/> above zero and at
    /// most 4,294,967,294 ms (the longest <see cref="TimeProvider"/> timer, about 49.7 days),
    /// <see cref="MinDataRateBytesPerSecond"/> at least 0, and <see cref="DataRateGracePeriod"/> from zero to the same
    /// maximum.
    /// </summary>
    public bool IsValid => Validate(null, nameof(RpcIngestOptions));

    /// <summary>Checks every rule in <see cref="IsValid"/>, adding one message per failure to <paramref name="errors"/>.</summary>
    /// <param name="errors">Receives the messages, or null to only test.</param>
    /// <param name="path">The option path that prefixes each message, such as <c>Ingest</c>.</param>
    /// <returns>Whether every rule passed.</returns>
    internal bool Validate(List<string>? errors, string path)
    {
        bool valid = OptionsValidation.AtLeast(errors, path, nameof(InitialBufferBytes), InitialBufferBytes, 1);
        valid &= OptionsValidation.AtLeast(errors, path, nameof(TrustDeclaredLengthUpTo), TrustDeclaredLengthUpTo, 1);
        valid &= OptionsValidation.InRange(errors, path, nameof(MaxReadDuration), MaxReadDuration, TimeSpan.FromTicks(1), MaxTimerDuration);
        valid &= OptionsValidation.AtLeast(errors, path, nameof(MinDataRateBytesPerSecond), MinDataRateBytesPerSecond, 0);
        valid &= OptionsValidation.InRange(errors, path, nameof(DataRateGracePeriod), DataRateGracePeriod, TimeSpan.Zero, MaxTimerDuration);
        return valid;
    }
}
