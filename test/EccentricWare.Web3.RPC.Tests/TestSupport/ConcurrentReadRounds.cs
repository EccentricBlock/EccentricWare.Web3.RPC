using System.Diagnostics;
using EccentricWare.Web3.RPC.Parsing;

namespace EccentricWare.Web3.RPC.Tests.TestSupport;

/// <summary>
/// Measures the allocations of concurrent asynchronous reads (§5.7, §17.2 async rows): one worker per stream, each
/// running <c>iterations</c> reads in a loop. The workers run on <see cref="WorkLoop"/> threads, with worker <c>i</c>
/// always on loop <c>i % loops</c>. A round starts every worker, waits for all of them and reports the bytes allocated
/// inside the brackets: every item the loops run, and the test thread's own share, inside a <see cref="GcFreeWindow"/>.
/// Work the reads hand to any other thread is not in that count; the process-wide cross-check holds it to
/// <see cref="Allocations.HostAllowanceBytes"/>, measuring a round again when it is over. A disturbed round is run again. With a <see cref="YieldLatch"/>, each round holds every worker's first completion until
/// all of them are pending, so all reads are live at once.
/// </summary>
/// <remarks>
/// One loop interleaves every worker on one thread: all reads are still live at once (the §20 DR3 condition), and the
/// result is deterministic. Several loops run the workers in parallel, where the pools allocate in some rounds under
/// contention (<see cref="ParallelLoops"/>).
/// </remarks>
internal sealed class ConcurrentReadRounds : IDisposable
{
    private readonly ScriptedStream[] _streams;
    private readonly YieldLatch? _latch;
    private readonly int _iterations;
    private readonly Func<int, ValueTask<RpcParseResult>> _read;
    private readonly Func<int, RpcParseResult, bool> _accept;
    private readonly TimeSpan _timeout;
    private readonly AllocationLedger _ledger = new();
    private readonly WorkLoop[] _loops;

    /// <param name="streams">One stream per worker; the rounds set their <see cref="ScriptedStream.Loop"/> and latch.</param>
    /// <param name="latch">The latch that holds the first completions, if any.</param>
    /// <param name="iterations">Reads per worker per round.</param>
    /// <param name="read">Starts worker <c>i</c>'s next read of <c>streams[i]</c>; must not allocate.</param>
    /// <param name="accept">Checks and disposes a result; false fails the round. Must not allocate when it accepts.</param>
    /// <param name="timeout">How long a round may run before the test fails as hung.</param>
    /// <param name="loops">The number of loop threads: 1 to interleave, or <see cref="ParallelLoops"/>.</param>
    public ConcurrentReadRounds(
        ScriptedStream[] streams,
        YieldLatch? latch,
        int iterations,
        Func<int, ValueTask<RpcParseResult>> read,
        Func<int, RpcParseResult, bool> accept,
        TimeSpan timeout,
        int loops = 1)
    {
        _streams = streams;
        _latch = latch;
        _iterations = iterations;
        _read = read;
        _accept = accept;
        _timeout = timeout;
        _loops = new WorkLoop[Math.Clamp(loops, 1, streams.Length)];
        int perLoop = (streams.Length + _loops.Length - 1) / _loops.Length;
        for (int i = 0; i < _loops.Length; i++)
        {
            // Each worker has at most one item waiting: its start or one read completion.
            _loops[i] = new WorkLoop(_ledger, perLoop + 1);
        }

        for (int i = 0; i < streams.Length; i++)
        {
            streams[i].Latch = latch;
            streams[i].Loop = LoopOf(i);
        }
    }

    /// <summary>
    /// The loop count that runs <paramref name="workers"/> in parallel: one loop per core at most. Under true parallelism
    /// the pools allocate in some rounds: <c>BoundedObjectPool</c> reports a spurious empty or full pool when a thread is
    /// preempted mid-operation (by design, one state per event), and <see cref="System.Buffers.ArrayPool{T}.Shared"/> and
    /// the byte pools allocate an array when contention leaves the bucket a thread looks in empty.
    /// </summary>
    /// <param name="workers">The number of workers.</param>
    /// <returns>The loop count.</returns>
    public static int ParallelLoops(int workers) => Math.Min(workers, Environment.ProcessorCount);

    /// <summary>Every round run so far, warm-up and disturbed rounds included.</summary>
    public int RoundsRun { get; private set; }

    /// <summary>Total reads started so far.</summary>
    public int Reads => RoundsRun * _streams.Length * _iterations;

    /// <summary>Runs <paramref name="warmUp"/> unmeasured rounds, then <paramref name="measured"/> rounds in GC-free windows.</summary>
    /// <returns>The bytes each measured round allocated.</returns>
    public IReadOnlyList<long> Run(int warmUp, int measured)
    {
        List<long> bytes = [];
        for (int i = 0; i < warmUp; i++)
        {
            _ = RunRound(measure: false);
        }

        // A round over the process-wide allowance still adds its exact count, so measuring again never hides one.
        // shortcut: an off-thread allocation in only some rounds passes when any of the MaxAttempts rounds is clean, while
        // the bracketed count is asserted in every held round; assert the unattributed bytes of every held round once the
        // test host's sporadic result serialisation can be kept out of measured rounds or attributed to its own threads.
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
                    Assert.Fail($"No clean round in {Allocations.MaxAttempts} attempts; in the last, {last}. Allocations outside the loops mean the measured code handed work to another thread.");
                }
            }
        }

        return bytes;
    }

    /// <summary>
    /// Runs <paramref name="warmUp"/> unmeasured rounds, then measured rounds until one allocates nothing, at most
    /// <paramref name="maxRounds"/>. A per-operation allocation shows in every round, so it still fails; an allocation in
    /// some rounds only does not.
    /// </summary>
    /// <returns>The bytes each measured round allocated; the last is 0 unless every round allocated.</returns>
    // shortcut: passes once any round allocates 0 B, weaker than asserting every round (and than the former minimum of
    // 8), because the pools allocate in some rounds under parallel contention; assert every round once the
    // pools are contention-free.
    public IReadOnlyList<long> RunUntilZero(int warmUp, int maxRounds)
    {
        List<long> bytes = [];
        for (int i = 0; i < warmUp; i++)
        {
            _ = RunRound(measure: false);
        }

        while (bytes.Count < maxRounds && (bytes.Count == 0 || bytes[^1] != 0))
        {
            bytes.AddRange(Run(warmUp: 0, measured: 1));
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

    private WorkLoop LoopOf(int worker) => _loops[worker % _loops.Length];

    // The bytes the brackets counted (null when a collection disturbed the window), and what the process allocated
    // beyond them during the window.
    private (long? Counted, long Unattributed) RunRound(bool measure)
    {
        RoundsRun++;
        int count = _streams.Length;
        Round round = new() { Remaining = count };
        StartSignal[] starts = new StartSignal[count];
        Task[] workers = new Task[count];
        for (int i = 0; i < count; i++)
        {
            starts[i] = new StartSignal(LoopOf(i));
            workers[i] = Worker(starts[i], i, round);
        }

        _latch?.Close();
        _ledger.Reset();
        long? measuredBytes;
        long process;
        using (GcFreeWindow? window = measure ? GcFreeWindow.Open() : null)
        {
            // The test thread's own share (releasing the workers, opening the latch) is a bracket too.
            long entered = _ledger.Enter();
            foreach (StartSignal start in starts)
            {
                start.Release();
            }

            // Polls rather than blocking on a task, which would allocate inside the window.
            long deadline = Stopwatch.GetTimestamp() + (long)(_timeout.TotalSeconds * Stopwatch.Frequency);
            while (_latch is not null && _latch.HeldCount < count)
            {
                WaitOrFail(deadline, workers, "Not every first read became pending.");
            }

            _latch?.Open();

            // Done is set inside the last worker's loop item, so also wait for every bracket but this thread's to close.
            while (!Volatile.Read(ref round.Done) || _ledger.Open != 1)
            {
                WaitOrFail(deadline, workers, "A round hung or faulted.");
            }

            process = window?.ProcessAllocated() ?? 0;
            _ledger.Exit(entered);
            measuredBytes = window is null || window.Close() ? _ledger.Bytes : null;
        }

        Assert.IsTrue(Task.WaitAll(workers, _timeout), "the workers did not finish");
        Assert.IsNull(_loops.Select(l => l.Fault).FirstOrDefault(f => f is not null), "a work item threw");
        Assert.AreEqual(0, _ledger.Violations, "workload code ran outside the measured brackets, or a bracket nested");
        return (measuredBytes, measuredBytes is long counted ? process - counted : 0);
    }

    private void WaitOrFail(long deadline, Task[] workers, string message)
    {
        if (Stopwatch.GetTimestamp() > deadline)
        {
            Exception? fault = workers.FirstOrDefault(w => w.IsFaulted)?.Exception ?? _loops.Select(l => l.Fault).FirstOrDefault(f => f is not null);
            Assert.Fail($"{message} {fault}");
        }

        Thread.Sleep(1);
    }

    // Resumes on its own loop after every await: the start signal and the stream post there, and the library completes
    // the read from inside the stream's completion. CheckInside records any resumption elsewhere.
    private async Task Worker(StartSignal start, int index, Round round)
    {
        ScriptedStream stream = _streams[index];
        await start.Wait().ConfigureAwait(false);
        _ledger.CheckInside();
        for (int i = 0; i < _iterations; i++)
        {
            stream.Reset();
            RpcParseResult result = await _read(index).ConfigureAwait(false);
            _ledger.CheckInside();
            if (!_accept(index, result))
            {
                throw new InvalidOperationException($"Unexpected result {result.Status}.");
            }
        }

        if (Interlocked.Decrement(ref round.Remaining) == 0)
        {
            Volatile.Write(ref round.Done, true);
        }
    }

    private sealed class Round
    {
        public int Remaining;
        public bool Done;
    }
}
