namespace EccentricWare.Web3.RPC.Ingest;

/// <summary>
/// The time limits of one stream read (§5.6, §20 DR18) as arithmetic on elapsed ticks and byte counts:
/// <c>MaxReadDuration</c> and, after the grace period, the minimum data rate. The rate is checked as the average since the
/// start and over a sliding window of <see cref="RateWindowTicks"/> (2 s), measured in <see cref="RateBucketTicks"/>
/// (250 ms) steps. <see cref="StreamReadOperation"/> supplies the clock, the timer and the locking.
/// </summary>
/// <remarks>Each operation owns one for its lifetime. The window members run under the operation's gate.</remarks>
internal sealed class ReadTimeLimits
{
    /// <summary>The step of the sliding rate window: 250 ms.</summary>
    internal const long RateBucketTicks = 250 * TimeSpan.TicksPerMillisecond;

    /// <summary>The steps in the sliding rate window.</summary>
    internal const int RateBuckets = 8;

    /// <summary>The sliding rate window: 2 s.</summary>
    internal const long RateWindowTicks = RateBucketTicks * RateBuckets;

    // Bytes received per 250 ms step; slot (step % RateBuckets).
    private readonly long[] _buckets = new long[RateBuckets];
    private long _head;
    private long _maxReadTicks;
    private long _graceTicks;
    private int _minRate;

    /// <summary>Takes the limits for the next read from <paramref name="ingest"/>.</summary>
    public void Configure(RpcIngestOptions ingest)
    {
        _maxReadTicks = ingest.MaxReadDuration.Ticks;
        _graceTicks = ingest.DataRateGracePeriod.Ticks;
        _minRate = ingest.MinDataRateBytesPerSecond;
    }

    /// <summary>Empties the sliding window for the next read.</summary>
    public void ResetWindow()
    {
        Array.Clear(_buckets);
        _head = 0;
    }

    /// <summary>Whether <paramref name="elapsed"/> ticks reach <c>MaxReadDuration</c>.</summary>
    public bool DurationExceeded(long elapsed) => elapsed >= _maxReadTicks;

    /// <summary>
    /// The elapsed time, in ticks, at which the read breaches a limit if no more bytes arrive: <c>MaxReadDuration</c>,
    /// or, after the grace period, the moment the average rate <c>bytes / elapsed</c> falls below the minimum.
    /// </summary>
    /// <param name="bytes">The bytes read so far.</param>
    /// <returns>The breach time from the start of the read.</returns>
    public long BreachTicks(long bytes)
    {
        long breach = _maxReadTicks;
        if (_minRate > 0)
        {
            Int128 rateBreach = ((Int128)bytes * TimeSpan.TicksPerSecond / _minRate) + 1;
            if (rateBreach < breach)
            {
                breach = Math.Max(_graceTicks, (long)rateBreach);
                breach = Math.Min(breach, _maxReadTicks);
            }
        }

        return breach;
    }

    /// <summary>
    /// The elapsed time, in ticks, at which the sliding rate window breaches if no more bytes arrive. Window <c>j</c>
    /// covers the steps <c>j - 8</c> to <c>j - 1</c> and closes at <c>j × 250 ms</c>; it is checked when it closes at or
    /// after the grace period (and after the first full window), and breaches when it holds fewer than
    /// <c>minimum × 2 s</c> bytes. Windows up to the latest step with data were checked as they closed.
    /// </summary>
    /// <returns>The breach time from the start of the read, or <see cref="long.MaxValue"/> when the rate is not checked.</returns>
    public long WindowBreachTicks()
    {
        if (_minRate <= 0)
        {
            return long.MaxValue;
        }

        long required = (long)_minRate * RateWindowTicks / TimeSpan.TicksPerSecond;
        long firstWindow = Math.Max(RateBuckets, (_graceTicks + RateBucketTicks - 1) / RateBucketTicks);
        for (long window = Math.Max(_head + 1, firstWindow); ; window++)
        {
            // Steps after _head hold nothing yet, so the window's bytes are those from its first step to _head.
            long bytes = 0;
            for (long step = window - RateBuckets; step <= _head; step++)
            {
                bytes += _buckets[step % RateBuckets];
            }

            if (bytes < required)
            {
                return window * RateBucketTicks;
            }
        }
    }

    /// <summary>Adds <paramref name="count"/> bytes to the step that holds <paramref name="elapsed"/>.</summary>
    public void RecordRate(long elapsed, int count)
    {
        long step = Math.Max(elapsed / RateBucketTicks, _head);
        long cleared = Math.Min(step - _head, RateBuckets);
        for (long i = 1; i <= cleared; i++)
        {
            _buckets[(_head + i) % RateBuckets] = 0;
        }

        _head = step;
        _buckets[step % RateBuckets] += count;
    }
}
