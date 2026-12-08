using System.Threading.Tasks.Sources;

namespace EccentricWare.Web3.RPC.Tests.TestSupport;

/// <summary>
/// A body stream driven by a script. It serves <c>body</c> in chunks, then reports the end with a zero-length read.
/// Reads complete synchronously, or, with <c>yieldEachRead</c>, on the thread pool without allocating. Hooks inject
/// failures, stalls, clock movement and writes beyond the reported count.
/// </summary>
internal sealed class ScriptedStream : Stream, IValueTaskSource<int>, IThreadPoolWorkItem
{
    private readonly byte[] _body;
    private readonly int _chunk;
    private bool _yield;
    private int _position;
    private int _reads;

    // The yielding read's source.
    private Action<object?>? _continuation;
    private object? _continuationState;
    private int _result;
    private int _completed;
    private short _version;
    private CancellationTokenRegistration _registration;

    public ScriptedStream(byte[] body, int chunk = int.MaxValue, bool yieldEachRead = false)
    {
        _body = body;
        _chunk = chunk;
        _yield = yieldEachRead;
    }

    public int Reads => Volatile.Read(ref _reads);

    /// <summary>Whether reads complete on <see cref="Loop"/> or the thread pool rather than synchronously. Change it only between reads.</summary>
    public bool Yield
    {
        get => _yield;
        set => _yield = value;
    }

    /// <summary>When set, every read's requested length is recorded in <see cref="RequestedLengths"/>.</summary>
    public bool RecordRequests { get; set; }

    public List<int> RequestedLengths { get; } = [];

    /// <summary>The buffer the last read was given.</summary>
    public Memory<byte> LastBuffer { get; private set; }

    /// <summary>Runs at the start of each read with the read's index, for example to move a fake clock.</summary>
    public Action<int>? BeforeRead { get; set; }

    /// <summary>Returns an exception to fail the read with that index, or null.</summary>
    public Func<int, Exception?>? Fail { get; set; }

    /// <summary>Whether <see cref="Fail"/> throws from <c>ReadAsync</c> itself, rather than through the returned task.</summary>
    public bool FailSynchronously { get; set; } = true;

    /// <summary>The read with this index stays pending: until its token is cancelled, or until the test completes <see cref="Held"/>.</summary>
    public int StallAt { get; set; } = -1;

    /// <summary>Whether the stalled read ignores its cancellation token.</summary>
    public bool IgnoreCancellation { get; set; }

    public TaskCompletionSource<int>? Held { get; private set; }

    public CancellationToken LastToken { get; private set; }

    /// <summary>When set, each read fills the whole slice with this byte before copying the real data into its start.</summary>
    public byte? Scribble { get; set; }

    /// <summary>When set, each read registers on its token until it completes, as Kestrel's body stream does.</summary>
    public bool RegisterOnToken { get; set; }

    /// <summary>When set, the stalled read's task runs its continuations inline, inside the cancellation that ends it.</summary>
    public bool CompleteStallInline { get; set; }

    /// <summary>When set, a closed latch holds this stream's yielding completions until the test opens it.</summary>
    public YieldLatch? Latch { get; set; }

    /// <summary>When set, each read reports this many more bytes than it delivered.</summary>
    public int OverReport { get; set; }

    /// <summary>
    /// When set, yielding completions run on this loop instead of the thread pool, inside its ledger's brackets, and a
    /// read started outside every bracket is recorded as a violation (allocation tests).
    /// </summary>
    public WorkLoop? Loop { get; set; }

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public void Reset()
    {
        _position = 0;
        Volatile.Write(ref _reads, 0);
    }

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        Loop?.Ledger.CheckInside();
        int index = Interlocked.Increment(ref _reads) - 1;
        LastToken = cancellationToken;
        LastBuffer = buffer;
        if (RecordRequests)
        {
            RequestedLengths.Add(buffer.Length);
        }

        BeforeRead?.Invoke(index);
        Exception? failure = Fail?.Invoke(index);
        if (failure is not null)
        {
            return FailSynchronously ? throw failure : ValueTask.FromException<int>(failure);
        }

        if (index == StallAt)
        {
            return Stall(cancellationToken);
        }

        if (Scribble is byte scribble)
        {
            buffer.Span.Fill(scribble);
        }

        int count = Math.Min(Math.Min(buffer.Length, _chunk), _body.Length - _position);
        _body.AsSpan(_position, count).CopyTo(buffer.Span);
        _position += count;
        count += OverReport;
        if (RegisterOnToken)
        {
            _registration = cancellationToken.UnsafeRegister(static _ => { }, null);
        }

        if (!_yield)
        {
            _registration.Dispose();
            return new ValueTask<int>(count);
        }

        _result = count;
        Volatile.Write(ref _completed, 0);
        return new ValueTask<int>(this, _version);
    }

    // A separate method: a lambda capturing ReadAsync's token parameter would allocate a closure on every read.
    private ValueTask<int> Stall(CancellationToken cancellationToken)
    {
        TaskCompletionSource<int> held = new(CompleteStallInline ? TaskCreationOptions.None : TaskCreationOptions.RunContinuationsAsynchronously);
        Held = held;
        if (!IgnoreCancellation)
        {
            cancellationToken.Register(() => held.TrySetCanceled(cancellationToken));
        }

        return new ValueTask<int>(held.Task);
    }

    public ValueTaskSourceStatus GetStatus(short token) =>
        Volatile.Read(ref _completed) == 1 ? ValueTaskSourceStatus.Succeeded : ValueTaskSourceStatus.Pending;

    public void OnCompleted(Action<object?> continuation, object? state, short token, ValueTaskSourceOnCompletedFlags flags)
    {
        // Queued only once the reader has registered, so completion never races registration.
        _continuation = continuation;
        _continuationState = state;
        if (Latch?.TryHold(this) != true)
        {
            Dispatch();
        }
    }

    public int GetResult(short token)
    {
        _version++;
        return _result;
    }

    /// <summary>Queues the pending completion: to <see cref="Loop"/> when set, otherwise to the thread pool.</summary>
    public void Dispatch()
    {
        if (Loop is { } loop)
        {
            loop.Post(this);
        }
        else
        {
            ThreadPool.UnsafeQueueUserWorkItem(this, preferLocal: false);
        }
    }

    public void Execute()
    {
        Action<object?> continuation = _continuation!;
        object? state = _continuationState;
        _continuation = null;
        _continuationState = null;
        _registration.Dispose();
        _registration = default;
        Volatile.Write(ref _completed, 1);
        continuation(state);
    }

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

/// <summary>
/// Holds yielding read completions while closed and queues them all when opened, so a test can make every worker's
/// read pending at once. Allocates nothing after construction.
/// </summary>
internal sealed class YieldLatch(int capacity)
{
    // A monitor, not a Lock: a contended Lock allocates its wait event, which allocation tests would count.
    private readonly object _gate = new();
    private readonly ScriptedStream[] _held = new ScriptedStream[capacity];
    private int _count;
    private bool _closed;

    public int HeldCount
    {
        get
        {
            lock (_gate)
            {
                return _count;
            }
        }
    }

    public void Close()
    {
        lock (_gate)
        {
            _closed = true;
        }
    }

    public bool TryHold(ScriptedStream item)
    {
        lock (_gate)
        {
            if (!_closed)
            {
                return false;
            }

            _held[_count++] = item;
            return true;
        }
    }

    /// <summary>Opens the latch and queues every held completion.</summary>
    /// <returns>The number of completions that were held.</returns>
    public int Open()
    {
        int count;
        lock (_gate)
        {
            _closed = false;
            count = _count;
            _count = 0;
        }

        for (int i = 0; i < count; i++)
        {
            ScriptedStream item = _held[i];
            _held[i] = null!;
            item.Dispatch();
        }

        return count;
    }
}
