using System.Diagnostics;

namespace EccentricWare.Web3.RPC.Tests.TestSupport;

/// <summary>
/// Measures the allocations of synchronous work run on several threads at once (§5.7 rows at concurrency above 1: the
/// span, sequence and borrowed parse entry points and the writers). Each of <c>threads</c> workers runs
/// <c>iterations</c> operations on its own <see cref="WorkLoop"/> thread, inside one ledger bracket, and a round reports
/// what the brackets allocated in a <see cref="GcFreeWindow"/>, with the same process-wide cross-check and re-measuring
/// of disturbed rounds as <see cref="ConcurrentReadRounds"/>. Every measured round is returned for the caller to assert.
/// </summary>
/// <remarks>
/// The pools are exact, so they allocate only on a new peak of concurrent demand. <see cref="Prime"/> forces the state
/// pool's peak: every worker takes one envelope and holds it until all have, so the pool ends up with one warm state per
/// worker. The caller pre-fills the byte pool for shorter-lived rents (<see cref="TestPools.Prefill"/>).
/// </remarks>
internal sealed class ParallelSyncRounds : IDisposable
{
    private readonly AllocationLedger _ledger = new();
    private readonly WorkLoop[] _loops;
    private readonly Worker[] _workers;
    private readonly TimeSpan _timeout;
    private int _remaining;

    /// <param name="threads">Workers, each on its own loop thread.</param>
    /// <param name="iterations">Operations per worker per round.</param>
    /// <param name="operation">Runs one operation for worker <c>i</c>; must not allocate in steady state.</param>
    /// <param name="timeout">How long a round may run before the test fails as hung.</param>
    public ParallelSyncRounds(int threads, int iterations, Action<int> operation, TimeSpan timeout)
    {
        _timeout = timeout;
        _loops = new WorkLoop[threads];
        _workers = new Worker[threads];
        for (int i = 0; i < threads; i++)
        {
            _loops[i] = new WorkLoop(_ledger, 2);
            _workers[i] = new Worker(this, i, iterations, operation);
        }
    }

    /// <summary>
    /// One unmeasured round in which every worker calls <paramref name="acquire"/>, waits until every worker has, then
    /// calls <paramref name="release"/>: all acquisitions are live at once.
    /// </summary>
    /// <param name="acquire">Takes and holds one resource (for example an envelope) for worker <c>i</c>.</param>
    /// <param name="release">Releases worker <c>i</c>'s resource.</param>
    public void Prime(Action<int> acquire, Action<int> release)
    {
        using Barrier barrier = new(_workers.Length);
        foreach (Worker worker in _workers)
        {
            worker.PrimeWith(acquire, release, barrier);
        }

        _ = RunRound(measure: false);
        foreach (Worker worker in _workers)
        {
            worker.PrimeWith(null, null, null);
        }
    }

    /// <summary>Runs <paramref name="warmUp"/> unmeasured rounds, then <paramref name="measured"/> rounds in GC-free windows.</summary>
    /// <returns>The bytes each measured round allocated.</returns>
    public IReadOnlyList<long> Run(int warmUp, int measured)
    {
        for (int i = 0; i < warmUp; i++)
        {
            _ = RunRound(measure: false);
        }

        // shortcut: an off-thread allocation in only some rounds passes when any of the MaxAttempts rounds is clean, while
        // the bracketed count is asserted in every held round; assert the unattributed bytes of every held round once the
        // test host's sporadic result serialisation can be kept out of measured rounds or attributed to its own threads.
        List<long> bytes = [];
        for (int i = 0; i < measured; i++)
        {
            string last = "";
            for (int attempt = 1; ; attempt++)
            {
                (long? counted, long unattributed) = RunRound(measure: true);
                if (counted is long allocated)
                {
                    bytes.Add(allocated);
                    if (!Allocations.UnattributedOverAllowance(allocated + unattributed, allocated))
                    {
                        break;
                    }

                    last = $"{unattributed} B were allocated outside the loops and the test thread (counted {allocated} B)";
                }
                else
                {
                    last = "a collection ran";
                }

                if (attempt == Allocations.MaxAttempts)
                {
                    Assert.Fail($"No clean round in {Allocations.MaxAttempts} attempts; in the last, {last}.");
                }
            }
        }

        return bytes;
    }

    public void Dispose()
    {
        foreach (WorkLoop loop in _loops)
        {
            loop.Dispose();
        }
    }

    private (long? Counted, long Unattributed) RunRound(bool measure)
    {
        _ledger.Reset();
        Volatile.Write(ref _remaining, _workers.Length);
        long? measuredBytes;
        long process;
        using (GcFreeWindow? window = measure ? GcFreeWindow.Open() : null)
        {
            long entered = _ledger.Enter();
            for (int i = 0; i < _workers.Length; i++)
            {
                _loops[i].Post(_workers[i]);
            }

            // Polls rather than blocking, which could allocate inside the window.
            long deadline = Stopwatch.GetTimestamp() + (long)(_timeout.TotalSeconds * Stopwatch.Frequency);
            while (Volatile.Read(ref _remaining) != 0 || _ledger.Open != 1)
            {
                if (Stopwatch.GetTimestamp() > deadline)
                {
                    Assert.Fail($"A round hung or faulted. {_loops.Select(l => l.Fault).FirstOrDefault(f => f is not null)}");
                }

                Thread.Sleep(1);
            }

            process = window?.ProcessAllocated() ?? 0;
            _ledger.Exit(entered);
            measuredBytes = window is null || window.Close() ? _ledger.Bytes : null;
        }

        Assert.IsNull(_loops.Select(l => l.Fault).FirstOrDefault(f => f is not null), "a work item threw");
        Assert.AreEqual(0, _ledger.Violations, "a bracket nested");
        return (measuredBytes, measuredBytes is long counted ? process - counted : 0);
    }

    private sealed class Worker(ParallelSyncRounds owner, int index, int iterations, Action<int> operation) : IThreadPoolWorkItem
    {
        private Action<int>? _acquire;
        private Action<int>? _release;
        private Barrier? _barrier;

        public void PrimeWith(Action<int>? acquire, Action<int>? release, Barrier? barrier)
        {
            _acquire = acquire;
            _release = release;
            _barrier = barrier;
        }

        public void Execute()
        {
            try
            {
                if (_barrier is not null)
                {
                    _acquire!(index);
                    _barrier.SignalAndWait();
                    _release!(index);
                    return;
                }

                for (int i = 0; i < iterations; i++)
                {
                    operation(index);
                }
            }
            finally
            {
                Interlocked.Decrement(ref owner._remaining);
            }
        }
    }
}
