using EccentricWare.Web3.RPC.Diagnostics;
using EccentricWare.Web3.RPC.Methods;

namespace EccentricWare.Web3.RPC.Tests.Diagnostics;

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

/// <summary>An owned copy of an event, for assertions after delivery.</summary>
internal sealed record RecordedEvent(
    string Sink,
    RpcEventId Id,
    RpcEventLevel Level,
    RpcEventCategory Category,
    DateTimeOffset Timestamp,
    long ExchangeId,
    int MessageIndex,
    RpcMethodId MethodId,
    byte[] MethodName,
    byte[] Excerpt,
    long Count,
    RpcEventId RelatedId,
    Exception? Exception);

/// <summary>Records every event it accepts into a log that several sinks may share.</summary>
internal class RecordingSink(string name, List<RecordedEvent> log, RpcEventLevel minimumLevel = RpcEventLevel.Trace,
    RpcEventCategory categories = (RpcEventCategory)ushort.MaxValue) : IRpcEventSink
{
    public string Name { get; } = name;

    public List<RecordedEvent> Log { get; } = log;

    public RecordingSink(string name)
        : this(name, [])
    {
    }

    public IEnumerable<RecordedEvent> Received => Log.Where(e => e.Sink == Name);

    public virtual bool IsEnabled(RpcEventLevel level, RpcEventCategory category) =>
        level >= minimumLevel && (category & categories) != 0;

    public virtual void OnEvent(in RpcEvent e)
    {
        lock (Log)
        {
            Log.Add(new RecordedEvent(
                Name, e.Id, e.Level, e.Category, e.Timestamp, e.ExchangeId, e.MessageIndex, e.MethodId,
                e.MethodName.ToArray(), e.Excerpt.ToArray(), e.Count, e.RelatedId, e.Exception));
        }
    }
}

/// <summary>Accepts every event and throws from <see cref="OnEvent"/>.</summary>
internal sealed class ThrowingSink : IRpcEventSink
{
    public int Calls;

    public InvalidOperationException Fault { get; } = new("sink fault");

    public bool IsEnabled(RpcEventLevel level, RpcEventCategory category) => true;

    public void OnEvent(in RpcEvent e)
    {
        Interlocked.Increment(ref Calls);
        throw Fault;
    }
}

/// <summary>Accepts everything at build time and throws from <see cref="IsEnabled"/> afterwards.</summary>
internal sealed class ThrowingFilterSink : IRpcEventSink
{
    public bool Armed;

    public bool IsEnabled(RpcEventLevel level, RpcEventCategory category) =>
        Armed ? throw new InvalidOperationException("filter fault") : true;

    public void OnEvent(in RpcEvent e)
    {
    }
}

/// <summary>Counts events without allocating.</summary>
internal sealed class CountingSink(RpcEventLevel minimumLevel = RpcEventLevel.Trace) : IRpcEventSink
{
    public long Count;

    public bool IsEnabled(RpcEventLevel level, RpcEventCategory category) => level >= minimumLevel;

    public void OnEvent(in RpcEvent e) => Interlocked.Increment(ref Count);
}

/// <summary>A sink whose interest can change after the hub is built.</summary>
internal sealed class SwitchableSink(string name, List<RecordedEvent> log) : RecordingSink(name, log)
{
    public bool Enabled { get; set; } = true;

    public override bool IsEnabled(RpcEventLevel level, RpcEventCategory category) => Enabled;
}

internal static class EventFactory
{
    public static RpcEvent Consumer(int id = 60001, RpcEventLevel level = RpcEventLevel.Warning) =>
        new(new RpcEventId(id), level, RpcEventCategory.Consumer);

    /// <summary>Publishes a catalogue event through the library path, as the parser will.</summary>
    public static void PublishLibrary(this RpcEventHub hub, RpcEventId id, long exchangeId = 0)
    {
        if (hub.IsEnabled(id, out RpcEventLevel level))
        {
            int index = RpcEventCatalogue.IndexOf(id.Value);
            hub.Publish(new RpcEvent(id, level, RpcEventCatalogue.CategoryAt(index)) { ExchangeId = exchangeId });
        }
    }
}

internal static class ConcurrentRun
{
    /// <summary>
    /// Runs the body on dedicated threads released together by a barrier. Dedicated threads, unlike Parallel.For, never
    /// leave a barrier participant unscheduled, so the start cannot deadlock.
    /// </summary>
    public static void OnThreads(int count, Action<int> body)
    {
        using var start = new Barrier(count);
        Exception? failure = null;
        Thread[] threads = new Thread[count];
        for (int t = 0; t < count; t++)
        {
            int index = t;
            threads[t] = new Thread(() =>
            {
                try
                {
                    start.SignalAndWait();
                    body(index);
                }
                catch (Exception exception)
                {
                    Interlocked.CompareExchange(ref failure, exception, null);
                }
            });
            threads[t].IsBackground = true;
            threads[t].Start();
        }

        foreach (Thread thread in threads)
        {
            Assert.IsTrue(thread.Join(TimeSpan.FromMinutes(1)), "worker thread did not finish");
        }

        if (failure is not null)
        {
            throw new AssertFailedException("worker thread failed", failure);
        }
    }
}
