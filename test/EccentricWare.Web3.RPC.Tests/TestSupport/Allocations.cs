using System.Reflection;
using System.Runtime;

namespace EccentricWare.Web3.RPC.Tests.TestSupport;

/// <summary>
/// Allocation measurement for the §5.7 and §17.2 gates. Every measured window runs inside a no-GC region and is used
/// only if no collection ran during it: a collection, even one another thread triggers, resets the allocation context of
/// every thread, and <see cref="GC.GetAllocatedBytesForCurrentThread"/> can then report up to one allocation quantum
/// (about 8 KB) on a thread that allocated nothing. A disturbed window is measured again, never ignored; after
/// <see cref="MaxAttempts"/> disturbed windows the test fails.
/// </summary>
/// <remarks>
/// Two counts per window. The asserted count is per thread (or per bracket, <see cref="AllocationLedger"/>), because the
/// test host allocates on its own threads. The process-wide precise count is a cross-check: what the process allocated
/// beyond the asserted count must stay within <see cref="HostAllowanceBytes"/>, so work the measured code hands to
/// another thread (a thread-pool item, a timer callback) cannot allocate unseen.
/// </remarks>
internal static class Allocations
{
    /// <summary>
    /// The category of every test that asserts on an allocation counter. The guarantees hold for Release builds (§5.7);
    /// see <see cref="Enforced"/> for the Debug CI job.
    /// </summary>
    public const string Category = "AllocationGuarantee";

    /// <summary>How many disturbed windows a measurement tolerates before it fails.</summary>
    public const int MaxAttempts = 5;

    /// <summary>
    /// The no-GC region's size. It covers what every thread allocates during a window: the measured code allocates
    /// nothing or a bounded amount, and the test host only a few hundred bytes. Code that overruns it ends the region,
    /// which marks the window disturbed, so an overrun fails the test rather than passing it.
    /// </summary>
    public const long RegionBytes = 64L << 20;

    /// <summary>
    /// What a window may allocate outside the asserted threads or brackets: nothing. Any unattributed byte makes the
    /// window unclean, and an unclean window is measured again; the measurement fails when all <see cref="MaxAttempts"/>
    /// windows are unclean. This catches off-thread work the measured code causes in every window, even a single small
    /// allocation per window. With the test host's parent-process poll off, clean runs show 0 B outside the counted
    /// threads in almost every window; the exceptions are the test host serialising earlier results (sporadic, up to
    /// hundreds of KB), which the next window does not repeat.
    /// </summary>
    public const long HostAllowanceBytes = 0;

    /// <summary>
    /// Whether allocation counts are asserted. Only a Debug build honours <c>EW_RPC_ALLOCATION_ASSERTS=off</c>, which
    /// the Debug CI job sets: §5.7 sets the guarantees for Release builds, and the allocation tests still run in Debug for
    /// their other assertions and the library's <c>Debug.Assert</c> invariants.
    /// </summary>
#if DEBUG
    public static bool Enforced { get; } = Environment.GetEnvironmentVariable("EW_RPC_ALLOCATION_ASSERTS") != "off";
#else
    public static bool Enforced => true;
#endif

    /// <summary>Runs an assertion on allocation counts, unless <see cref="Enforced"/> is off.</summary>
    /// <param name="assertion">The assertion.</param>
    public static void Check(Action assertion)
    {
        if (Enforced)
        {
            assertion();
        }
    }

    /// <summary>Whether the process allocated more during a window than was counted, beyond <see cref="HostAllowanceBytes"/>.</summary>
    /// <param name="processBytes">The process-wide precise delta over the window.</param>
    /// <param name="countedBytes">What the per-thread counters or brackets counted.</param>
    /// <returns>True when the excess is over the allowance.</returns>
    public static bool UnattributedOverAllowance(long processBytes, long countedBytes) =>
        Enforced && processBytes - countedBytes > HostAllowanceBytes;

    /// <summary>
    /// Runs <paramref name="action"/> in a GC-free window and returns the bytes it allocated on this thread: the most
    /// any held window counted, so a window measured again never hides a count. The action may run more than once (once
    /// per disturbed window), so it must give the same result each time.
    /// </summary>
    /// <param name="action">The measured code; allocate its closure before calling.</param>
    /// <returns>The bytes allocated on this thread while the action ran.</returns>
    // shortcut: an off-thread allocation in only some windows passes when any of the MaxAttempts windows is clean,
    // while the on-thread count is asserted in every held window; assert the unattributed bytes of every held window once
    // the test host's sporadic result serialisation can be kept out of measured windows or attributed to its own threads.
    public static long OnThisThread(Action action)
    {
        long most = -1;
        string last = "";
        for (int attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            using GcFreeWindow window = GcFreeWindow.Open();
            long before = GC.GetAllocatedBytesForCurrentThread();
            action();
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            long process = window.ProcessAllocated();
            if (!window.Close())
            {
                last = $"a collection ran (counted {allocated} B)";
                continue;
            }

            most = Math.Max(most, allocated);
            if (!UnattributedOverAllowance(process, allocated))
            {
                return most;
            }

            last = $"{process - allocated} B were allocated outside this thread (counted {allocated} B)";
        }

        Assert.Fail($"No clean window in {MaxAttempts} attempts; in the last, {last}. Collections mean the code may allocate more than {RegionBytes} B; allocations outside the thread mean the measured code handed work to another thread.");
        return most;
    }
}

/// <summary>
/// A window in which no collection runs: a no-GC region started after the finalisers drain. <see cref="Close"/> reports
/// whether the window held. Dispose ends the region if it is still open, so a failing test leaves none behind.
/// </summary>
internal sealed class GcFreeWindow : IDisposable
{
    private readonly int _collections;
    private long _processStart;
    private bool _closed;

    private GcFreeWindow(int collections) => _collections = collections;

    /// <summary>Starts a no-GC region of <see cref="Allocations.RegionBytes"/>.</summary>
    /// <returns>The open window.</returns>
    public static GcFreeWindow Open()
    {
        RuntimeWarmUp.TimerQueueLocks();
        EndRegionIfOpen();
        GC.WaitForPendingFinalizers();

        // An ephemeral collection where it suffices: a full one would run the Gen2GcCallback trims of ArrayPool<T>.Shared,
        // which drop pooled arrays the measured code would then have to allocate again.
        if (!GC.TryStartNoGCRegion(Allocations.RegionBytes, disallowFullBlockingGC: true))
        {
            Assert.IsTrue(GC.TryStartNoGCRegion(Allocations.RegionBytes), "a no-GC region could not start");
        }

        // The process-wide start is read last, so creating the window object is not counted.
        GcFreeWindow window = new(CollectionCount());
        window._processStart = GC.GetTotalAllocatedBytes(precise: true);
        return window;
    }

    /// <summary>What the whole process allocated since <see cref="Open"/>, every thread included.</summary>
    /// <returns>The precise process-wide delta.</returns>
    public long ProcessAllocated() => GC.GetTotalAllocatedBytes(precise: true) - _processStart;

    /// <summary>Ends the region.</summary>
    /// <returns>Whether no collection ran since <see cref="Open"/>: only then are the window's counters exact.</returns>
    public bool Close()
    {
        _closed = true;
        bool held = GCSettings.LatencyMode == GCLatencyMode.NoGCRegion && CollectionCount() == _collections;
        try
        {
            EndRegionIfOpen();
        }
        catch (InvalidOperationException)
        {
            // The runtime reports that a collection was induced or the region's size was exceeded.
            held = false;
        }

        return held;
    }

    // shortcut: no process-wide cross-check here, because a measurement written as a single window cannot be taken again
    // when the test host's sporadic work lands in it; apply it once these few call sites retry setup and measurement together.
    /// <summary>Fails the test unless the window held. For measurements written as a single window.</summary>
    /// <param name="what">Names the measurement in the failure message.</param>
    public void AssertHeld(string what) =>
        Assert.IsTrue(Close(), $"{what}: a collection ran during the measured window, so the per-thread counter is not exact");

    public void Dispose()
    {
        if (!_closed)
        {
            _closed = true;
            try
            {
                EndRegionIfOpen();
            }
            catch (InvalidOperationException)
            {
                // Already ended by a collection.
            }
        }
    }

    // A gen1 or gen2 collection counts as a gen0 collection too.
    private static int CollectionCount() => GC.CollectionCount(0);

    private static void EndRegionIfOpen()
    {
        if (GCSettings.LatencyMode == GCLatencyMode.NoGCRegion)
        {
            GC.EndNoGCRegion();
        }
    }
}

/// <summary>One-time runtime initialisation that would otherwise land inside a measured window.</summary>
internal static class RuntimeWarmUp
{
    private static readonly TimeSpan WaitEventTimeout = TimeSpan.FromSeconds(10);
    private static int _timerQueueLocksWarmed;

    /// <summary>
    /// Makes every runtime timer-queue <see cref="Lock"/> create its wait event now. A <see cref="Lock"/> allocates that
    /// event (280 B on .NET 10) the first time a thread has to wait for it, and the library's per-read
    /// <see cref="ITimer.Change"/> takes the lock of a per-processor timer queue (<c>TimerQueue.SharedLock</c>); the timer
    /// thread takes <c>s_timerEventLock</c>. Without this, the first contended wait on each lock lands as a one-time
    /// allocation in whichever measured round it happens. For every such lock, found by reflection, one thread holds it
    /// while another enters, and the holder lets go only once the lock's <c>_waitEvent</c> exists. A missing member
    /// (a runtime that changed shape) or an event that never appears fails the test, never passes it.
    /// </summary>
    public static void TimerQueueLocks()
    {
        if (Interlocked.Exchange(ref _timerQueueLocksWarmed, 1) != 0)
        {
            return;
        }

        const BindingFlags Any = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance;
        Type queueType = typeof(Timer).Assembly.GetType("System.Threading.TimerQueue", throwOnError: true)!;
        PropertyInfo instances = Require(queueType.GetProperty("Instances", Any), "TimerQueue.Instances");
        PropertyInfo sharedLock = Require(queueType.GetProperty("SharedLock", Any), "TimerQueue.SharedLock");
        FieldInfo eventLock = Require(queueType.GetField("s_timerEventLock", Any), "TimerQueue.s_timerEventLock");
        FieldInfo waitEvent = Require(typeof(Lock).GetField("_waitEvent", Any), "Lock._waitEvent");

        // Kept as the objects reflection returns: converting a Lock to object is what CS9216 warns about.
        List<object> locks = [];
        foreach (object queue in (Array)instances.GetValue(null)!)
        {
            locks.Add(sharedLock.GetValue(queue)!);
        }

        locks.Add(eventLock.GetValue(null)!);
        Assert.IsGreaterThan(1, locks.Count, "at least one timer queue plus the timer-event lock");
        foreach (object gate in locks)
        {
            Assert.IsInstanceOfType<Lock>(gate);
            ForceWaitEvent(gate, waitEvent);
        }
    }

    private static T Require<T>(T? member, string name)
        where T : MemberInfo
    {
        Assert.IsNotNull(member, $"{name} is missing: the runtime changed shape, so the timer-lock warm-up cannot run.");
        return member;
    }

    // Holds the lock until a second thread, blocked on Enter, has made the lock create its wait event.
    private static void ForceWaitEvent(object reflected, FieldInfo waitEvent)
    {
        if (waitEvent.GetValue(reflected) is not null)
        {
            return;
        }

        Lock gate = (Lock)reflected;
        Thread? waiter = null;
        gate.Enter();
        try
        {
            waiter = new Thread(() =>
            {
                gate.Enter();
                gate.Exit();
            });
            waiter.Start();
            long deadline = Environment.TickCount64 + (long)WaitEventTimeout.TotalMilliseconds;
            while (waitEvent.GetValue(reflected) is null)
            {
                if (Environment.TickCount64 > deadline)
                {
                    Assert.Fail("A timer-queue lock never created its wait event.");
                }

                Thread.Sleep(1);
            }
        }
        finally
        {
            gate.Exit();
        }

        Assert.IsTrue(waiter!.Join(WaitEventTimeout), "the waiting thread did not finish");
    }
}
