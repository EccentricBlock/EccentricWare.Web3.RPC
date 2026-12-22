namespace EccentricWare.Web3.RPC.Tests.TestSupport;

// Three clocks, kept apart because their semantics differ: ManualTimeProvider starts its timestamp at 1,000,
// keeps an independent wall clock and leaves timers to the base (real) implementation; FakeTimeProvider starts at zero,
// derives the wall clock from the timestamp and fires its own timers on the advancing thread; SteppingTimeProvider
// advances on every read.

/// <summary>A clock that moves only when a test advances it. Timestamps tick at <see cref="TimeSpan.TicksPerSecond"/>.</summary>
internal sealed class ManualTimeProvider : TimeProvider
{
    private long _timestamp = 1_000;
    private long _utcTicks = new DateTimeOffset(2026, 11, 25, 12, 0, 0, TimeSpan.Zero).UtcTicks;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp() => Interlocked.Read(ref _timestamp);

    public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref _utcTicks), TimeSpan.Zero);

    public void Advance(TimeSpan by)
    {
        Interlocked.Add(ref _timestamp, by.Ticks);
        Interlocked.Add(ref _utcTicks, by.Ticks);
    }

    /// <summary>Moves only the wall clock, as an NTP step or a manual clock change does.</summary>
    public void StepWallClock(TimeSpan by) => Interlocked.Add(ref _utcTicks, by.Ticks);
}

/// <summary>
/// A clock that moves only when a test advances it, with timers that fire during <see cref="Advance"/> on the advancing
/// thread. Timestamps tick at <see cref="TimeSpan.TicksPerSecond"/>.
/// </summary>
internal sealed class FakeTimeProvider : TimeProvider
{
    private static readonly DateTimeOffset Epoch = new(2026, 11, 25, 0, 0, 0, TimeSpan.Zero);
    private readonly Lock _gate = new();
    private readonly List<FakeTimer> _timers = [];
    private long _now;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public int TimersCreated { get; private set; }

    /// <summary>The timers created and not yet disposed.</summary>
    public int LiveTimers
    {
        get
        {
            lock (_gate)
            {
                return _timers.Count;
            }
        }
    }

    /// <summary>When set, <see cref="CreateTimer"/> throws it.</summary>
    public Exception? CreateTimerFailure { get; set; }

    /// <summary>When set, every <see cref="ITimer.Change"/> on this clock's timers throws it.</summary>
    public Exception? ChangeFailure { get; set; }

    /// <summary>When set, every <see cref="ITimer.Dispose"/> on this clock's timers throws it, after removing the timer.</summary>
    public Exception? DisposeFailure { get; set; }

    /// <summary>When set, <see cref="GetTimestamp"/> throws it.</summary>
    public Exception? TimestampFailure { get; set; }

    public override long GetTimestamp() => TimestampFailure is null ? Interlocked.Read(ref _now) : throw TimestampFailure;

    public override DateTimeOffset GetUtcNow() => Epoch.AddTicks(Interlocked.Read(ref _now));

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        if (CreateTimerFailure is not null)
        {
            throw CreateTimerFailure;
        }

        FakeTimer timer = new(this, callback, state);
        lock (_gate)
        {
            _timers.Add(timer);
            TimersCreated++;
        }

        Set(timer, dueTime, period);
        return timer;
    }

    /// <summary>Moves the clock on, firing each timer at its due time, in due order.</summary>
    public void Advance(TimeSpan by)
    {
        long target = Interlocked.Read(ref _now) + by.Ticks;
        while (true)
        {
            FakeTimer? next = null;
            lock (_gate)
            {
                foreach (FakeTimer timer in _timers)
                {
                    if (timer.Due >= 0 && timer.Due <= target && (next is null || timer.Due < next.Due))
                    {
                        next = timer;
                    }
                }

                if (next is null)
                {
                    Interlocked.Exchange(ref _now, target);
                    return;
                }

                Interlocked.Exchange(ref _now, Math.Max(next.Due, Interlocked.Read(ref _now)));
                next.Due = next.Period > 0 ? next.Due + next.Period : -1;
            }

            next.Fire();
        }
    }

    /// <summary>Moves the clock on without firing any timer, as when timer callbacks are starved.</summary>
    public void AdvanceWithoutTimers(TimeSpan by) => Interlocked.Add(ref _now, by.Ticks);

    /// <summary>Runs the callback of every live timer now, armed or not, as a late or stale firing would.</summary>
    public void FireAllNow()
    {
        FakeTimer[] timers;
        lock (_gate)
        {
            timers = [.. _timers];
        }

        foreach (FakeTimer timer in timers)
        {
            timer.Fire();
        }
    }

    internal void Remove(FakeTimer timer)
    {
        lock (_gate)
        {
            _timers.Remove(timer);
        }
    }

    internal void Set(FakeTimer timer, TimeSpan dueTime, TimeSpan period)
    {
        lock (_gate)
        {
            timer.Due = dueTime == Timeout.InfiniteTimeSpan ? -1 : Interlocked.Read(ref _now) + dueTime.Ticks;
            timer.Period = period == Timeout.InfiniteTimeSpan ? 0 : period.Ticks;
        }
    }

    internal sealed class FakeTimer(FakeTimeProvider owner, TimerCallback callback, object? state) : ITimer
    {
        public long Due { get; set; } = -1;

        public long Period { get; set; }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            if (owner.ChangeFailure is not null)
            {
                throw owner.ChangeFailure;
            }

            owner.Set(this, dueTime, period);
            return true;
        }

        public void Fire() => callback(state);

        public void Dispose()
        {
            owner.Remove(this);
            if (owner.DisposeFailure is not null)
            {
                throw owner.DisposeFailure;
            }
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}

/// <summary>A clock whose timestamp moves by a fixed step on every read, so a measured duration is exactly one step.</summary>
internal sealed class SteppingTimeProvider(TimeSpan step) : TimeProvider
{
    private long _timestamp;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp() => Interlocked.Add(ref _timestamp, step.Ticks);
}
