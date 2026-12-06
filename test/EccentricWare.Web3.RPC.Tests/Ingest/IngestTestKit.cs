using System.Buffers;
using System.Numerics;
using System.Threading.Tasks.Sources;
using EccentricWare.Web3.RPC.Buffers;
using EccentricWare.Web3.RPC.Ingest;
using EccentricWare.Web3.RPC.Parsing;

namespace EccentricWare.Web3.RPC.Tests.Ingest;

/// <summary>Options, pools and bodies for the ingest tests.</summary>
internal static class IngestTestKit
{
    public static readonly RpcParseContext Context = new(RpcProtocol.Evm, RpcTransportKind.Http, ExchangeId: 9, ConnectionId: 3);

    /// <summary>How long a test waits for a read before it fails as hung.</summary>
    public static readonly TimeSpan HangTimeout = TimeSpan.FromSeconds(30);

    public static RpcBufferPool NewPool(ArrayPool<byte>? smallPool = null, long budget = long.MaxValue, int capacity = 8, bool poison = true) =>
        new(poisonReturnedBuffers: poison, smallPool: smallPool, maxOutstandingBytes: budget, envelopeStateCapacity: capacity);

    public static RpcOptions NewOptions(
        RpcBufferPool pool,
        int maxPayloadBytes = 4 << 20,
        RpcIngestOptions? ingest = null,
        TimeProvider? time = null,
        int responseMaxPayloadBytes = 32 << 20)
    {
        RpcParserOptions request = RpcParserOptions.Default with { Limits = RpcParserLimits.Default with { MaxPayloadBytes = maxPayloadBytes } };
        RpcParserOptions response = RpcParserOptions.ResponseDefault with { Limits = RpcParserLimits.ResponseDefault with { MaxPayloadBytes = responseMaxPayloadBytes } };
        bool built = new RpcOptions.Builder()
            .UsePool(pool)
            .UseRequest(request)
            .UseResponse(response)
            .UseIngest(ingest ?? RpcIngestOptions.Default)
            .UseTimeProvider(time ?? TimeProvider.System)
            .TryBuild(out RpcOptions? options, out IReadOnlyList<string> errors);
        return built ? options! : throw new InvalidOperationException(string.Join(" ", errors));
    }

    /// <summary>A body of <paramref name="length"/> bytes that differ from their neighbours and are never zero.</summary>
    public static byte[] Body(int length)
    {
        byte[] body = new byte[length];
        for (int i = 0; i < length; i++)
        {
            body[i] = (byte)((i % 251) + 1);
        }

        return body;
    }

    public static ValueTask<RpcParseResult> Read(Stream body, long? declaredLength, RpcOptions options, IRpcPayloadParseStep step, CancellationToken cancellationToken = default) =>
        RpcPayloadReader.ReadAsync(body, declaredLength, options, RpcDirection.ClientToServer, Context, step, cancellationToken);

    /// <summary>Awaits a read, failing the test if it hangs.</summary>
    public static async Task<RpcParseResult> Complete(ValueTask<RpcParseResult> read) =>
        await read.AsTask().WaitAsync(HangTimeout).ConfigureAwait(false);

    public static byte[] PayloadOf(RpcEnvelope envelope) => envelope.Slice(new JsonRange(0, envelope.PayloadLength)).ToArray();
}

/// <summary>Stands in for the parser walk, so ingest is tested on its own.</summary>
internal sealed class StubParseStep : IRpcPayloadParseStep
{
    private int _parseCount;
    private int _failureCount;

    public RpcParseStatus ParseStatus { get; set; } = RpcParseStatus.Success;

    public Exception? ParseFailure { get; set; }

    public bool CapturePayload { get; set; }

    public byte[]? LastPayload { get; private set; }

    public int ParseCount => Volatile.Read(ref _parseCount);

    public int FailureCount => Volatile.Read(ref _failureCount);

    public RpcParseError LastFailure { get; private set; }

    public RpcParseContext LastFailureContext { get; private set; }

    public RpcParseError Parse(EnvelopeState state)
    {
        Interlocked.Increment(ref _parseCount);
        if (ParseFailure is not null)
        {
            throw ParseFailure;
        }

        if (CapturePayload)
        {
            _ = state.TryResolve(new JsonRange(0, state.PayloadLength), out ReadOnlySpan<byte> bytes);
            LastPayload = bytes.ToArray();
        }

        return new RpcParseError(ParseStatus, 0, -1);
    }

    public void OnIngestFailed(in RpcParseContext context, RpcParseError error)
    {
        Interlocked.Increment(ref _failureCount);
        LastFailure = error;
        LastFailureContext = context;
    }
}

/// <summary>
/// An array pool that never reuses arrays and records every request, rent and return (with a snapshot taken at the
/// return), so a test can check growth sizes, hygiene and that each array went back exactly once.
/// </summary>
internal sealed class IngestRecordingPool(byte fill = 0) : ArrayPool<byte>
{
    private readonly Lock _gate = new();
    private readonly List<int> _requested = [];
    private readonly List<byte[]> _rented = [];
    private readonly List<(byte[] Array, byte[] Snapshot)> _returned = [];

    public IReadOnlyList<int> Requested
    {
        get
        {
            lock (_gate)
            {
                return [.. _requested];
            }
        }
    }

    /// <summary>The requested lengths, comma-separated, for compact assertions.</summary>
    public string RequestedText => string.Join(",", Requested);

    public IReadOnlyList<byte[]> Rented
    {
        get
        {
            lock (_gate)
            {
                return [.. _rented];
            }
        }
    }

    public IReadOnlyList<(byte[] Array, byte[] Snapshot)> Returned
    {
        get
        {
            lock (_gate)
            {
                return [.. _returned];
            }
        }
    }

    public override byte[] Rent(int minimumLength)
    {
        byte[] array = new byte[(int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(minimumLength, 16))];
        if (fill != 0)
        {
            array.AsSpan().Fill(fill);
        }

        lock (_gate)
        {
            _requested.Add(minimumLength);
            _rented.Add(array);
        }

        return array;
    }

    public override void Return(byte[] array, bool clearArray = false)
    {
        lock (_gate)
        {
            _returned.Add((array, (byte[])array.Clone()));
        }
    }

    /// <summary>The snapshot taken when <paramref name="array"/> was returned.</summary>
    public byte[] SnapshotOf(byte[] array) => Returned.Single(r => ReferenceEquals(r.Array, array)).Snapshot;

    /// <summary>Fails unless every rented array was returned exactly once and nothing else was returned.</summary>
    public void AssertEveryArrayReturnedOnce()
    {
        IReadOnlyList<byte[]> rented = Rented;
        IReadOnlyList<(byte[] Array, byte[] Snapshot)> returned = Returned;
        Assert.HasCount(rented.Count, returned, "returns must match rents");
        foreach (byte[] array in rented)
        {
            Assert.AreEqual(1, returned.Count(r => ReferenceEquals(r.Array, array)), $"a {array.Length}-byte array must be returned exactly once");
        }
    }
}

/// <summary>
/// A body stream driven by a script. It serves <c>body</c> in chunks, then reports the end with a zero-length read.
/// Reads complete synchronously, or, with <c>yieldEachRead</c>, on the thread pool without allocating. Hooks inject
/// failures, stalls, clock movement and writes beyond the reported count.
/// </summary>
internal sealed class ScriptedStream : Stream, IValueTaskSource<int>, IThreadPoolWorkItem
{
    private readonly byte[] _body;
    private readonly int _chunk;
    private readonly bool _yield;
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
            ThreadPool.UnsafeQueueUserWorkItem(this, preferLocal: false);
        }
    }

    public int GetResult(short token)
    {
        _version++;
        return _result;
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
    private readonly Lock _gate = new();
    private readonly IThreadPoolWorkItem[] _held = new IThreadPoolWorkItem[capacity];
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

    public bool TryHold(IThreadPoolWorkItem item)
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
            IThreadPoolWorkItem item = _held[i];
            _held[i] = null!;
            ThreadPool.UnsafeQueueUserWorkItem(item, preferLocal: false);
        }

        return count;
    }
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
