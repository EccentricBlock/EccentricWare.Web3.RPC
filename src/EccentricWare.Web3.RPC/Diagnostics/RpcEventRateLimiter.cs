using System.Runtime.InteropServices;

namespace EccentricWare.Web3.RPC.Diagnostics;

/// <summary>
/// One token bucket per catalogue id plus one shared bucket for consumer ids (§13.3). Each bucket holds
/// <c>perSecond</c> tokens and refills at <c>perSecond</c> per second. It is implemented as a virtual-scheduling
/// cell-rate check on a single <see langword="long"/>, so acquiring a token is one compare-and-swap.
/// Times are wall-clock ticks (<see cref="DateTimeOffset.UtcTicks"/>), so the hub reads its clock once per event.
/// The wall clock can step backwards; the guards below then grant at most one extra burst and never delay a summary.
/// Each guard allows <see cref="ClockStepTolerance"/> of slack, because a thread can hold a reading that is slightly
/// older than one another thread has already used.
/// </summary>
internal sealed class RpcEventRateLimiter
{
    /// <summary>How far, in ticks, a reading may lag the newest one before a guard treats it as a clock step (1 s).</summary>
    internal const long ClockStepTolerance = TimeSpan.TicksPerSecond;

    private const long NotScheduled = long.MaxValue;

    private readonly Bucket[] _buckets;
    private readonly long _interval;
    private readonly long _burstWindow;
    private readonly long _summaryPeriod;
    private long _summaryDue = NotScheduled;

    internal RpcEventRateLimiter(int perSecond, int bucketCount, TimeSpan summaryPeriod)
    {
        _interval = Math.Max(1, TimeSpan.TicksPerSecond / perSecond);
        _burstWindow = _interval * perSecond;
        _summaryPeriod = summaryPeriod.Ticks;
        _buckets = new Bucket[bucketCount];
    }

    internal int BucketCount => _buckets.Length;

    /// <summary>Takes a token from a bucket. Returns false when the bucket is empty.</summary>
    internal bool TryAcquire(int bucket, long now)
    {
        ref long due = ref _buckets[bucket].Due;
        while (true)
        {
            // Due is when the bucket's last granted token is paid off; a grant leaves it at most one burst window ahead.
            // Further ahead than that, beyond the tolerance, means the clock stepped back, so the bucket restarts from now.
            long current = Volatile.Read(ref due);
            long start = current - now > _burstWindow + ClockStepTolerance ? now : Math.Max(current, now);
            long next = start + _interval;
            if (next - now > _burstWindow)
            {
                return false;
            }

            if (Interlocked.CompareExchange(ref due, next, current) == current)
            {
                return true;
            }
        }
    }

    /// <summary>Counts a suppressed event and schedules a summary one period from now if none is pending.</summary>
    internal void RecordSuppressed(int bucket, long now)
    {
        Interlocked.Increment(ref _buckets[bucket].Suppressed);
        if (Volatile.Read(ref _summaryDue) == NotScheduled)
        {
            Interlocked.CompareExchange(ref _summaryDue, now + _summaryPeriod, NotScheduled);
        }
    }

    /// <summary>Returns true to exactly one caller once the scheduled summary is due, or the clock stepped back past it.</summary>
    internal bool TryBeginSummary(long now)
    {
        long due = Volatile.Read(ref _summaryDue);
        return due != NotScheduled
            && (now >= due || due - now > _summaryPeriod + ClockStepTolerance)
            && Interlocked.CompareExchange(ref _summaryDue, NotScheduled, due) == due;
    }

    /// <summary>Returns and resets a bucket's suppressed count.</summary>
    internal long TakeSuppressed(int bucket) => Interlocked.Exchange(ref _buckets[bucket].Suppressed, 0);

    // One cache line per bucket, so threads hammering different ids do not share a line.
    [StructLayout(LayoutKind.Explicit, Size = 64)]
    private struct Bucket
    {
        [FieldOffset(0)]
        public long Due;

        [FieldOffset(8)]
        public long Suppressed;
    }
}
