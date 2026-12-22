using System.Threading.Tasks.Sources;

namespace EccentricWare.Web3.RPC.Tests.TestSupport;

/// <summary>
/// Sums the allocations of work that runs on several threads. Every piece of the workload runs inside a bracket
/// (<see cref="Enter"/> to <see cref="Exit"/>) on one thread, and each bracket adds its own thread's counter delta.
/// <see cref="CheckInside"/> records workload code found running outside every bracket, and a nested bracket is recorded
/// too; tests require <see cref="Violations"/> to be 0. Exact only inside a <see cref="GcFreeWindow"/>.
/// </summary>
internal sealed class AllocationLedger
{
    [ThreadStatic]
    private static int _depth;

    private long _bytes;
    private int _open;
    private int _violations;

    public long Bytes => Interlocked.Read(ref _bytes);

    /// <summary>The brackets open now, on any thread.</summary>
    public int Open => Volatile.Read(ref _open);

    /// <summary>Workload code that ran outside every bracket, plus brackets opened inside another.</summary>
    public int Violations => Volatile.Read(ref _violations);

    /// <summary>Clears the totals. Call only while no bracket is open.</summary>
    public void Reset()
    {
        Assert.AreEqual(0, Open, "a bracket is still open");
        Interlocked.Exchange(ref _bytes, 0);
        Interlocked.Exchange(ref _violations, 0);
    }

    /// <summary>Opens a bracket on this thread.</summary>
    /// <returns>The thread's counter, for <see cref="Exit"/>.</returns>
    public long Enter()
    {
        if (_depth++ != 0)
        {
            Interlocked.Increment(ref _violations);
        }

        Interlocked.Increment(ref _open);
        return GC.GetAllocatedBytesForCurrentThread();
    }

    /// <summary>Closes the bracket <see cref="Enter"/> opened on this thread.</summary>
    /// <param name="entered">The value <see cref="Enter"/> returned.</param>
    public void Exit(long entered)
    {
        long now = GC.GetAllocatedBytesForCurrentThread();
        Interlocked.Add(ref _bytes, now - entered);
        _depth--;
        Interlocked.Decrement(ref _open);
    }

    /// <summary>Records a violation unless this thread is inside a bracket.</summary>
    public void CheckInside()
    {
        if (_depth == 0)
        {
            Interlocked.Increment(ref _violations);
        }
    }
}

/// <summary>
/// A dedicated thread that runs posted work items one at a time, in order, each inside a ledger bracket. Allocation
/// rounds run their asynchronous workload on these loops rather than on the thread pool: the loops run nothing else, so
/// the test host's own pool work (vstest polls its parent process every 100 ms) stays out of the brackets; a worker's
/// read completions run on its own loop, after the worker has registered for them, so no completion can race the
/// await; and every loop thread runs the workload during warm-up, so per-thread caches (the thread-local buckets of
/// <see cref="System.Buffers.ArrayPool{T}.Shared"/>, for example) are warm when measuring starts. Posting and running
/// allocate nothing: the queue is a fixed ring guarded by a monitor.
/// </summary>
internal sealed class WorkLoop : IDisposable
{
    private readonly object _sync = new();
    private readonly IThreadPoolWorkItem?[] _ring;
    private readonly AllocationLedger _ledger;
    private readonly Thread _thread;
    private int _head;
    private int _count;
    private bool _stopping;
    private Exception? _fault;

    /// <param name="ledger">Brackets every item the loop runs.</param>
    /// <param name="capacity">The most items that can wait at once.</param>
    public WorkLoop(AllocationLedger ledger, int capacity)
    {
        _ledger = ledger;
        _ring = new IThreadPoolWorkItem?[capacity];
        _thread = new Thread(Run) { IsBackground = true, Name = "Allocation work loop" };
        _thread.Start();
    }

    public AllocationLedger Ledger => _ledger;

    /// <summary>The first exception an item threw, if any.</summary>
    public Exception? Fault => Volatile.Read(ref _fault);

    public void Post(IThreadPoolWorkItem item)
    {
        lock (_sync)
        {
            if (_count == _ring.Length)
            {
                throw new InvalidOperationException("The work loop's queue is full.");
            }

            _ring[(_head + _count) % _ring.Length] = item;
            _count++;
            Monitor.Pulse(_sync);
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            _stopping = true;
            Monitor.PulseAll(_sync);
        }

        _thread.Join();
    }

    private void Run()
    {
        while (true)
        {
            IThreadPoolWorkItem item;
            lock (_sync)
            {
                while (_count == 0)
                {
                    if (_stopping)
                    {
                        return;
                    }

                    Monitor.Wait(_sync);
                }

                item = _ring[_head]!;
                _ring[_head] = null;
                _head = (_head + 1) % _ring.Length;
                _count--;
            }

            long entered = _ledger.Enter();
#pragma warning disable CA1031 // Recorded, and the round fails on it; a dead loop would only show as a hang.
            try
            {
                item.Execute();
            }
            catch (Exception ex)
            {
                Interlocked.CompareExchange(ref _fault, ex, null);
            }
#pragma warning restore CA1031
            finally
            {
                _ledger.Exit(entered);
            }
        }
    }
}

/// <summary>
/// A start signal for one asynchronous worker: <see cref="Release"/> posts the waiting worker to its loop. The worker
/// must already be waiting (it awaited <see cref="Wait"/> before the test releases it), so its state machine box exists
/// before the measured window opens.
/// </summary>
internal sealed class StartSignal(WorkLoop loop) : IValueTaskSource, IThreadPoolWorkItem
{
    private Action<object?>? _continuation;
    private object? _state;
    private int _released;

    public ValueTask Wait() => new(this, 0);

    public ValueTaskSourceStatus GetStatus(short token) =>
        Volatile.Read(ref _released) == 1 ? ValueTaskSourceStatus.Succeeded : ValueTaskSourceStatus.Pending;

    public void OnCompleted(Action<object?> continuation, object? state, short token, ValueTaskSourceOnCompletedFlags flags)
    {
        _continuation = continuation;
        _state = state;
    }

    public void GetResult(short token)
    {
    }

    /// <summary>Posts the waiting worker to its loop.</summary>
    public void Release()
    {
        if (_continuation is null)
        {
            throw new InvalidOperationException("The worker is not waiting.");
        }

        Volatile.Write(ref _released, 1);
        loop.Post(this);
    }

    public void Execute()
    {
        Action<object?> continuation = _continuation!;
        object? state = _state;
        _continuation = null;
        _state = null;
        continuation(state);
    }
}
