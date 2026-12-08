using System.Diagnostics.CodeAnalysis;
using System.Threading.Tasks.Sources;
using EccentricWare.Web3.RPC.Buffers;

namespace EccentricWare.Web3.RPC.Ingest;

/// <summary>
/// The progressive body-stream read (§5.6) and the <see cref="IValueTaskSource{TResult}"/> behind
/// <see cref="RpcPayloadReader.ReadAsync"/> (§5.7). Each pooled <see cref="EnvelopeState"/> owns one, created on its first
/// stream read, so a warm read allocates nothing: no async state machine, no linked token source, no timer.
/// </summary>
/// <remarks>
/// <para>
/// <b>Buffer growth.</b> The first buffer is <c>min(declared ?? InitialBufferBytes, TrustDeclaredLengthUpTo)</c>, capped
/// at the limit (the declared length, else <c>MaxPayloadBytes</c>). When the buffer is full, the reader reads one byte
/// into <see cref="_probe"/>. No byte means the body ended. A byte at the limit means <c>PayloadTooLarge</c> or
/// <c>PayloadTooLong</c>. A byte below the limit means bytes are still arriving: the reader rents
/// <c>min(2 × capacity, limit)</c>, copies, and clears and returns the old buffer. It never rents more than the limit,
/// so a 4 MiB limit never costs an 8 MiB array (F30).
/// </para>
/// <para>
/// <b>Lifetime.</b> When the whole read completes inside <see cref="Start"/>, the result goes back as a completed
/// <see cref="ValueTask{TResult}"/> and a failed state returns to the pool at once. Otherwise the caller holds a
/// <see cref="ValueTask{TResult}"/> over this source, and a failed state returns to the pool only inside
/// <see cref="GetResult"/>: returning it earlier would let another read reset <see cref="_core"/> under the awaiting caller.
/// A successful state belongs to the envelope, and the envelope's disposal returns it.
/// </para>
/// <para>
/// <b>Cancellation.</b> Each read passes the token of <see cref="_cts"/>, a source owned by the operation and reset after
/// each read. The deadline timer and the caller's token both cancel it. The caller's token is hooked with
/// <see cref="CancellationToken.UnsafeRegister(Action{object?}, object?)"/>, so no linked source is allocated. A source
/// that was cancelled cannot be reset, so the next read allocates a new one (F35).
/// </para>
/// <para>
/// <b>Time limits.</b> One timer per operation, created once per <see cref="TimeProvider"/>, fires when the read would breach
/// a limit if no more bytes arrived: <c>MaxReadDuration</c>, or, after the grace period, the minimum data rate
/// (<see cref="ReadTimeLimits"/>). The rate is checked two ways. The average since the start must stay at or above the
/// minimum, and so must the rate over a sliding 2 s window measured in 250 ms steps: each window that closes after the
/// grace period must hold at least <c>minimum × 2 s</c> bytes. The window catches a body
/// that sends a burst and then stalls, which the average alone would let hold its buffer until <c>MaxReadDuration</c>.
/// The timer's callback re-checks under <see cref="_gate"/>, so a stale firing re-arms instead of cancelling. The read
/// loop checks the same limits after every read that returns data, which covers streams that never yield.
/// </para>
/// <para>
/// <b>Streams that ignore cancellation.</b> When the deadline fires and the stream's read is still outstanding after the
/// cancellation, the operation completes at once with <c>PayloadTimeout</c> (or the caller's cancellation, if that came
/// first) and quarantines what the stream can still write into: the buffer stays rented and charged to the budget, and
/// the state stays out of the pool. When the read finally completes, its result is discarded, the buffer goes back
/// (cleared), and the state returns to the pool once the caller has also taken the result. If the read never completes,
/// the state's finaliser returns the buffer once the stream is unreachable. No buffer reaches another tenant while a
/// stream can still write into it.
/// </para>
/// <para>
/// <b>Callbacks and reuse.</b> A pooled state serves one operation after another, and a callback can outlive the
/// operation it was armed for. Each acts only on its own: the timer and the caller's registration act only while
/// <see cref="_active"/> holds under <see cref="_gate"/>, and the timer abandons only the read it cancelled
/// (<see cref="_readSequence"/>); a cancelled token source is never reused; the caller's registration is disposed before
/// the state can be reused; and a quarantined state returns to the pool only after both its caller and its late read
/// have let go.
/// </para>
/// <para>
/// <b>Outcomes.</b> Cancellation of the caller's token throws <see cref="OperationCanceledException"/>. Otherwise an
/// <see cref="OperationCanceledException"/>, an <see cref="IOException"/>, an <see cref="InvalidDataException"/> (for
/// example a corrupt gzip or Brotli body), or a non-empty <see cref="AggregateException"/> that holds only those
/// exceptions, from the stream gives <c>PayloadTimeout</c> when the deadline fired and <c>PayloadAborted</c> when it did
/// not (§20 DR1, DR20). Any other exception is a caller or stream bug and reaches the awaiting caller unchanged. Every
/// outcome returns every buffer the read rented, at once or, for a quarantined read, when the stream lets go of it.
/// </para>
/// </remarks>
[SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable", Justification = "Pooled with its EnvelopeState for the process lifetime; a dropped operation's timer is idle and its token source has nothing to release.")]
internal sealed class StreamReadOperation : IValueTaskSource<RpcParseResult>
{
    private const int ResultRecycles = 1;
    private const int ResultReleasesHold = 2;
    private const int ActionMask = 3;

    private static readonly TimerCallback OnTimerCallback = static state => ((StreamReadOperation)state!).OnTimer();
    private static readonly Action<object?> OnCallerCancelledCallback = static state => ((StreamReadOperation)state!).OnCallerCancelled();

    private readonly EnvelopeState _state;
    // A monitor rather than System.Threading.Lock: on CoreCLR a contended Monitor allocates nothing on the managed heap
    // (its wait event is native), while a Lock allocates its wait event (280 B on .NET 10) the first time a thread waits
    // on it, once per pooled state (§5.7). On Native AOT, Monitor is built on Lock, so the first contended wait on each
    // state's gate allocates once there (184 B, measured by the AOT smoke app; a Lock costs 120 B). Contention needs a
    // timer or caller-cancellation callback to race the read path, so it is rare, and it costs at most once per state.
#pragma warning disable IDE0330 // Use System.Threading.Lock: see above.
    private readonly object _gate = new();
#pragma warning restore IDE0330
    private readonly Action _onReadCompleted;

    // The one-byte limit probe (§5.6): ReadAsync needs Memory<byte>, so each pooled state owns this array (§20 DR13).
    private readonly byte[] _probe = new byte[1];

    private ManualResetValueTaskSourceCore<RpcParseResult> _core;

    // Reused across reads.
    private CancellationTokenSource? _cts;
    private ITimer? _timer;
    private TimeProvider? _timerTime;

    // One read.
    private Stream? _stream;
    private IRpcPayloadParseStep? _parseStep;
    private RpcParseContext _context;
    private CancellationToken _callerToken;
    private CancellationTokenRegistration _callerRegistration;
    private TimeProvider? _time;
    private ValueTask<int> _pendingRead;
    private byte[]? _buffer;
    private int _capacity;
    private int _written;
    private int _handedOut;
    private int _requested;
    private int _limit;
    private int _maxPayloadBytes;
    private bool _hasDeclaredLength;
    private bool _probing;
    private long _startTimestamp;
    private long _bytesRead;
    private RpcParseStatus _outcome;
    private Exception? _exception;
    // What GetResult must do once the caller takes the result: ResultRecycles or ResultReleasesHold, tagged with the
    // value-task version it belongs to (version << 2 | action). GetResult claims it by compare-and-swap against its own
    // token's version, so of two GetResult calls on one value task (a caller bug) only one acts, and a stale call that
    // is preempted while the state is recycled and rented again cannot take the next operation's action. A false match
    // needs the 16-bit version to wrap (65,536 operations on this state) while that call is suspended.
    private int _onResult;

    // The limits are set before the read starts; the sliding window is guarded by _gate.
    private readonly ReadTimeLimits _limits = new();

    // Guarded by _gate.
    private bool _active;
    private bool _deadlineFired;
    private bool _callerFired;
    private bool _readPending;

    // Numbers every read that goes pending, across operations on this pooled state, and never resets. A timer callback
    // that cancels one read may resume after that operation ended and the state served another, so it acts only on the
    // read it saw (§20 DR19).
    private long _readSequence;
    private bool _quarantined;

    // A quarantined read is released by two parties: the caller's GetResult and the stream's late completion. The
    // last of them returns the state to the pool.
    private int _quarantineHolds;

    /// <summary>Creates the operation for <paramref name="state"/>. It lives as long as the state.</summary>
    /// <param name="state">The owning state.</param>
    internal StreamReadOperation(EnvelopeState state)
    {
        _state = state;
        _onReadCompleted = OnReadCompleted;
    }

    /// <summary>
    /// Reads <paramref name="body"/> into the owning state. The state must be freshly rented, with no payload.
    /// </summary>
    /// <param name="body">The body stream.</param>
    /// <param name="declaredLength">The declared length, at most <paramref name="maxPayloadBytes"/>, or <see langword="null"/>.</param>
    /// <param name="maxPayloadBytes">The payload limit.</param>
    /// <param name="ingest">The buffer sizes and time limits.</param>
    /// <param name="time">The clock.</param>
    /// <param name="context">The parse context, for <see cref="IRpcPayloadParseStep.OnIngestFailed"/>.</param>
    /// <param name="parseStep">The parse step.</param>
    /// <param name="cancellationToken">The caller's token.</param>
    /// <returns>The outcome; see <see cref="RpcPayloadReader.ReadAsync"/>.</returns>
    internal ValueTask<RpcParseResult> Start(
        Stream body,
        int? declaredLength,
        int maxPayloadBytes,
        RpcIngestOptions ingest,
        TimeProvider time,
        in RpcParseContext context,
        IRpcPayloadParseStep parseStep,
        CancellationToken cancellationToken)
    {
        _core.Reset();
        short version = _core.Version;

        _stream = body;
        _parseStep = parseStep;
        _context = context;
        _callerToken = cancellationToken;
        _time = time;
        _maxPayloadBytes = maxPayloadBytes;
        _hasDeclaredLength = declaredLength.HasValue;
        _limit = declaredLength ?? maxPayloadBytes;
        _buffer = null;
        _capacity = 0;
        _written = 0;
        _handedOut = 0;
        _outcome = RpcParseStatus.Success;
        _exception = null;
        Volatile.Write(ref _onResult, 0);
        _limits.Configure(ingest);
        Volatile.Write(ref _bytesRead, 0);
        int initial = Math.Min(Math.Min(declaredLength ?? ingest.InitialBufferBytes, ingest.TrustDeclaredLengthUpTo), _limit);

        bool finished;
        try
        {
            _startTimestamp = time.GetTimestamp();
            BeginTimeLimits(time);
            if (initial > 0 && !TryRentBuffer(initial))
            {
                _outcome = RpcParseStatus.ResourceExhausted;
                finished = true;
            }
            else
            {
                finished = Drive(resume: false);
            }
        }
#pragma warning disable CA1031 // A throwing clock or supplied pool reaches the caller through Conclude, which also releases the state.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            // Drive maps stream exceptions itself, so only setup reaches here: a fault in a consumer-supplied clock or
            // pool, not input. It propagates unchanged, never as PayloadAborted or a caller cancellation.
            _exception = ex;
            finished = true;
        }

        if (!finished)
        {
            return new ValueTask<RpcParseResult>(this, version);
        }

        // Completed without yielding: the caller never sees this source, so a failed state goes back now.
        RpcParseResult result = Conclude(out Exception? exception, out bool recycle);
        if (recycle)
        {
            RecycleState();
        }

        return exception is null ? new ValueTask<RpcParseResult>(result) : ValueTask.FromException<RpcParseResult>(exception);
    }

    /// <inheritdoc/>
    public ValueTaskSourceStatus GetStatus(short token) => _core.GetStatus(token);

    /// <inheritdoc/>
    public void OnCompleted(Action<object?> continuation, object? state, short token, ValueTaskSourceOnCompletedFlags flags) =>
        _core.OnCompleted(continuation, state, token, flags);

    /// <inheritdoc/>
    public RpcParseResult GetResult(short token)
    {
        // A stale token or an unfinished read throws from the core and recycles nothing.
        if (token != _core.Version || _core.GetStatus(token) == ValueTaskSourceStatus.Pending)
        {
            return _core.GetResult(token);
        }

        int pending = Volatile.Read(ref _onResult);
        int action = pending >> 2 == (ushort)token && Interlocked.CompareExchange(ref _onResult, 0, pending) == pending ? pending & ActionMask : 0;
        bool recycle = action == ResultRecycles;
        bool release = action == ResultReleasesHold;
        try
        {
            return _core.GetResult(token);
        }
        finally
        {
            // After this the state may be rented again at once, so nothing here touches it afterwards.
            if (recycle)
            {
                RecycleState();
            }
            else if (release)
            {
                ReleaseQuarantineHold();
            }
        }
    }

    /// <summary>
    /// Returns the buffer a read still held when its state became unreachable: a stream that never completed a read
    /// the operation gave up on. Only the state's finaliser calls it; the stream is unreachable too, so nothing can
    /// write into the buffer any more.
    /// </summary>
    internal void ReleaseAbandonedBuffer() => ReturnBuffer();

    private void OnReadCompleted()
    {
        bool late;
        lock (_gate)
        {
            late = _quarantined;
            _readPending = false;
        }

        if (late)
        {
            ReleaseQuarantinedRead();
            return;
        }

        if (!Drive(resume: true))
        {
            return;
        }

        RpcParseResult result = Conclude(out Exception? exception, out bool recycle);
        SetOnResult(recycle ? ResultRecycles : 0);

        // Last touch: the caller's continuation may run inline, call GetResult and recycle the state.
        if (exception is null)
        {
            _core.SetResult(result);
        }
        else
        {
            _core.SetException(exception);
        }
    }

    /// <summary>Reads until the body ends, an outcome is known, or a read is pending.</summary>
    /// <param name="resume">Whether to consume <see cref="_pendingRead"/> first.</param>
    /// <returns><see langword="true"/> when the read finished; <see langword="false"/> when a continuation is registered.</returns>
    private bool Drive(bool resume)
    {
        try
        {
            if (resume)
            {
                ValueTask<int> pending = _pendingRead;
                _pendingRead = default;
                if (Advance(pending))
                {
                    return true;
                }
            }

            while (true)
            {
                ValueTask<int> read = IssueRead();
                if (!read.IsCompleted)
                {
                    // A deadline that fired before this read was issued has already cancelled its token. A stream that
                    // ignores the token would never complete it, and no timer is left to notice, so give up on it now
                    // (§20 DR19).
                    bool abandon;
                    lock (_gate)
                    {
                        // Under the lock, so the timer reads a whole value when it checks whether the read completed.
                        _pendingRead = read;
                        _readSequence++;
                        abandon = _deadlineFired;
                        _readPending = !abandon;
                        if (abandon)
                        {
                            Quarantine();
                        }
                    }

                    RpcParseResult result = default;
                    Exception? exception = null;
                    if (abandon)
                    {
                        result = ConcludeAbandoned(out exception);
                    }

                    // Once registered, the continuation can run on another thread at once: touch nothing after this,
                    // except completing an abandoned read, which the quarantine holds keep safe. A read that completes
                    // between IsCompleted and registration makes the runtime queue the continuation. The window is a few
                    // instructions wide.
                    // shortcut: that race costs one small allocation, close it if allocation profiles catch it under load.
                    read.ConfigureAwait(false).GetAwaiter().UnsafeOnCompleted(_onReadCompleted);
                    if (abandon)
                    {
                        CompleteAbandoned(result, exception);
                    }

                    return false;
                }

                if (Advance(read))
                {
                    return true;
                }
            }
        }
#pragma warning disable CA1031 // Every exception is mapped to a status or handed to the awaiting caller; see RecordException.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            RecordException(ex);
            return true;
        }
    }

    private ValueTask<int> IssueRead()
    {
        Memory<byte> target;
        if (_written < _capacity)
        {
            target = _buffer.AsMemory(_written, _capacity - _written);

            // The stream may write anywhere in the slice, whatever count it reports, so disposal clears all of it.
            _handedOut = _capacity;
            _probing = false;
        }
        else
        {
            target = _probe;
            _probing = true;
        }

        _requested = target.Length;
        return _stream!.ReadAsync(target, _cts!.Token);
    }

    /// <summary>Applies one completed read. Statuses are checked in ascending value order, so the lowest applicable wins.</summary>
    /// <param name="read">The completed read. Its result may throw the stream's exception.</param>
    /// <returns><see langword="true"/> when the read finished.</returns>
    private bool Advance(ValueTask<int> read)
    {
        int count = read.Result;
        if (_callerToken.IsCancellationRequested)
        {
            _exception = new OperationCanceledException(_callerToken);
            return true;
        }

        if ((uint)count > (uint)_requested)
        {
            throw new InvalidOperationException("The stream reported more bytes than it was asked for.");
        }

        if (count == 0)
        {
            // The data-rate limit no longer applies once the body is complete; MaxReadDuration still does.
            _outcome = _written == 0 ? RpcParseStatus.PayloadEmpty
                : _hasDeclaredLength && _written < _limit ? RpcParseStatus.PayloadTruncated
                : DeadlineFired() || _limits.DurationExceeded(_time!.GetElapsedTime(_startTimestamp).Ticks) ? RpcParseStatus.PayloadTimeout
                : RpcParseStatus.Success;
            return true;
        }

        byte extra = 0;
        if (_probing)
        {
            extra = _probe[0];
            _probe[0] = 0;
            if (_capacity == _limit)
            {
                // A declared length equal to MaxPayloadBytes breaches both; the lower status wins.
                _outcome = _written >= _maxPayloadBytes ? RpcParseStatus.PayloadTooLarge : RpcParseStatus.PayloadTooLong;
                return true;
            }
        }

        long total = _bytesRead + count;
        Volatile.Write(ref _bytesRead, total);
        long elapsed = _time!.GetElapsedTime(_startTimestamp).Ticks;
        bool breached;
        lock (_gate)
        {
            // Windows that closed before these bytes arrived are judged without them.
            breached = _deadlineFired || elapsed >= _limits.WindowBreachTicks();
            _limits.RecordRate(elapsed, count);
        }

        if (breached || elapsed >= _limits.BreachTicks(total))
        {
            _outcome = RpcParseStatus.PayloadTimeout;
            return true;
        }

        if (!_probing)
        {
            _written += count;
            return false;
        }

        if (!Grow())
        {
            _outcome = RpcParseStatus.ResourceExhausted;
            return true;
        }

        _buffer![_written++] = extra;
        _handedOut = Math.Max(_handedOut, _written);
        return false;
    }

    /// <summary>Moves to a buffer of <c>min(2 × capacity, limit)</c> bytes.</summary>
    /// <returns><see langword="false"/> when the budget refuses the rent; the current buffer is kept.</returns>
    private bool Grow()
    {
        byte[]? old = _buffer;
        int oldUsed = _handedOut;
        int next = (int)Math.Min(2L * _capacity, _limit);
        if (!TryRentBuffer(next))
        {
            return false;
        }

        if (old is not null)
        {
            old.AsSpan(0, _written).CopyTo(_buffer);

            // §5.5: intermediate buffers are cleared (or poisoned) on return, like every other rented buffer.
            _state.Pool.Return(old, oldUsed);
        }

        return true;
    }

    private bool TryRentBuffer(int length)
    {
        if (!_state.Pool.TryRent(length, out byte[]? array))
        {
            return false;
        }

        _buffer = array;

        // The pool may round up; the reader never fills past the limit, whatever the array length.
        _capacity = Math.Min(array.Length, _limit);
        _handedOut = _written;
        return true;
    }

    private void RecordException(Exception ex)
    {
        if (_callerToken.IsCancellationRequested)
        {
            _exception = new OperationCanceledException("The caller cancelled the body read.", ex, _callerToken);
        }
        else if (ex is OperationCanceledException || IsAbortException(ex))
        {
            _outcome = DeadlineFired() ? RpcParseStatus.PayloadTimeout : RpcParseStatus.PayloadAborted;
        }
        else
        {
            _exception = ex;
        }
    }

    // A body that broke off (IOException) or arrived corrupt, as a decompressing stream reports it (InvalidDataException),
    // possibly wrapped by a stream that aggregates its faults. Input, not a bug, so it maps to a status (G5).
    private static bool IsAbortException(Exception ex)
    {
        if (ex is IOException or InvalidDataException)
        {
            return true;
        }

        if (ex is not AggregateException aggregate || aggregate.InnerExceptions.Count == 0)
        {
            return false;
        }

        // An aggregate maps as its parts would one by one, cancellations included; any other part is a bug, so it propagates.
        foreach (Exception inner in aggregate.InnerExceptions)
        {
            if (inner is not OperationCanceledException && !IsAbortException(inner))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Ends the read: stops the time limits, then attaches the payload and runs the parse step, or returns the buffer.
    /// </summary>
    /// <param name="exception">The exception for the awaiting caller, or <see langword="null"/>.</param>
    /// <param name="recycle">Whether the state must go back to the pool once the caller has the outcome.</param>
    /// <returns>The result when <paramref name="exception"/> is <see langword="null"/>.</returns>
    private RpcParseResult Conclude(out Exception? exception, out bool recycle)
    {
        EndTimeLimits();
        _probe[0] = 0;
        IRpcPayloadParseStep parseStep = _parseStep!;
        _stream = null;
        _parseStep = null;
        _time = null;
        _callerToken = default;

        RpcParseResult result = default;
        try
        {
            if (_exception is null && _outcome == RpcParseStatus.Success)
            {
                // From here the state owns the buffer, and releasing the state returns it.
                _state.AttachRentedPayload(_buffer!, _written, _handedOut);
                _buffer = null;
                RpcParseError error = parseStep.Parse(_state);
                _state.Status = error.Status;
                exception = null;
                if (RpcPayloadReader.ReleasesStateAfterWalk(error.Status))
                {
                    // PayloadEmpty and a walk's ResourceExhausted never come with an envelope (§7.1), so the state goes
                    // back like an ingest failure's. The parse step has already emitted its events.
                    recycle = true;
                    return new RpcParseResult(default, error);
                }

                recycle = false;
                return new RpcParseResult(_state.CreateEnvelope(), error);
            }

            ReturnBuffer();
            if (_exception is null)
            {
                RpcParseError error = new(_outcome, _written, -1);
                parseStep.OnIngestFailed(_context, error);
                result = new RpcParseResult(default, error);
            }
        }
#pragma warning disable CA1031 // A failing supplied pool or parse step reaches the awaiting caller as an exception.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            _exception ??= ex;
        }
        finally
        {
            ReturnBuffer();
        }

        exception = _exception;
        _exception = null;
        recycle = true;
        return result;
    }

    /// <summary>
    /// Ends a read whose stream still holds the buffer: stops the time limits and reports <c>PayloadTimeout</c>, or the
    /// caller's cancellation, without touching the buffer or recycling the state (see the class remarks).
    /// </summary>
    /// <param name="exception">The exception for the awaiting caller, or <see langword="null"/>.</param>
    /// <returns>The result when <paramref name="exception"/> is <see langword="null"/>.</returns>
    private RpcParseResult ConcludeAbandoned(out Exception? exception)
    {
        EndTimeLimits();
        IRpcPayloadParseStep parseStep = _parseStep!;
        CancellationToken callerToken = _callerToken;
        _stream = null;
        _parseStep = null;
        _time = null;
        _callerToken = default;

        // A clock fault from EndTimeLimits comes first, then the caller's cancellation (only the caller's action
        // throws, §20 DR1), then the deadline (§20 DR19).
        exception = _exception;
        _exception = null;
        if (exception is null && callerToken.IsCancellationRequested)
        {
            exception = new OperationCanceledException("The caller cancelled the body read.", callerToken);
        }

        if (exception is not null)
        {
            return default;
        }

        RpcParseError error = new(RpcParseStatus.PayloadTimeout, _written, -1);
#pragma warning disable CA1031 // A failing parse step reaches the awaiting caller as an exception, as in Conclude.
        try
        {
            parseStep.OnIngestFailed(_context, error);
        }
        catch (Exception ex)
        {
            exception = ex;
            return default;
        }
#pragma warning restore CA1031

        return new RpcParseResult(default, error);
    }

    // Before the core completes, so GetResult sees it: tags the action with the version the caller's token carries.
    private void SetOnResult(int action) => Volatile.Write(ref _onResult, action == 0 ? 0 : ((ushort)_core.Version << 2) | action);

    // Last touch for the abandoning thread: the caller may take the result inline and release its hold.
    private void CompleteAbandoned(RpcParseResult result, Exception? exception)
    {
        SetOnResult(ResultReleasesHold);
        if (exception is null)
        {
            _core.SetResult(result);
        }
        else
        {
            _core.SetException(exception);
        }
    }

    // Under _gate. The caller and the late completion each hold the state once.
    private void Quarantine()
    {
        _quarantined = true;
        Volatile.Write(ref _quarantineHolds, 2);
    }

    // The late completion of an abandoned read: the stream has let go of the buffer, so it can go back.
    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Runs as a stream continuation; an escaping exception would end the process.")]
    private void ReleaseQuarantinedRead()
    {
        ValueTask<int> pending = _pendingRead;
        _pendingRead = default;
        try
        {
            // Consumed exactly once, as a pooled value-task source requires; the outcome no longer matters.
            _ = pending.Result;
        }
        catch (Exception)
        {
            // The read was abandoned; its fault has no caller left to report to.
        }

        _probe[0] = 0;
        try
        {
            ReturnBuffer();
        }
        catch (Exception)
        {
            // A supplied pool's Return settles the budget in a finally block; nobody is left to report to.
        }

        ReleaseQuarantineHold();
    }

    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "May run as a stream continuation; an escaping exception would end the process.")]
    private void ReleaseQuarantineHold()
    {
        if (Interlocked.Decrement(ref _quarantineHolds) != 0)
        {
            return;
        }

        try
        {
            RecycleState();
        }
        catch (Exception)
        {
            // A supplied pool that throws on Return; the state's buffers are already settled.
        }
    }

    private void ReturnBuffer()
    {
        // Claimed atomically: a quarantined read's late completion and the state's finaliser can both get here, and
        // only one of them may hand the buffer back (otherwise two tenants share it and the budget is refunded twice).
        byte[]? buffer = Interlocked.Exchange(ref _buffer, null);
        if (buffer is not null)
        {
            _state.Pool.Return(buffer, _handedOut);
        }
    }

    // No handle exists on these paths; Recycle moves the generation on and ignores a repeat on the same lease.
    private void RecycleState() => _state.Recycle();

    private void BeginTimeLimits(TimeProvider time)
    {
        // Before anything that can throw, so a failed setup never sees the previous read's flags.
        lock (_gate)
        {
            _active = true;
            _deadlineFired = false;
            _callerFired = false;
            _readPending = false;
            _quarantined = false;
            _limits.ResetWindow();
        }

        _cts ??= new CancellationTokenSource();

        // One timer per state, re-created when the clock changes.
        // shortcut: options with different clocks sharing one pool allocate a timer on each alternation, cache a timer
        // per clock if that pattern appears.
        if (!ReferenceEquals(_timerTime, time))
        {
            DisposeTimer();
            _timer = CreateTimer(time);
            _timerTime = time;
        }

        long firstBreach;
        lock (_gate)
        {
            firstBreach = Math.Min(_limits.BreachTicks(0), _limits.WindowBreachTicks());
        }

        _timer!.Change(DueTime(firstBreach), Timeout.InfiniteTimeSpan);
        if (_callerToken.CanBeCanceled)
        {
            // Runs inline if the token is already cancelled; _active is set, so the first read sees a cancelled token.
            _callerRegistration = _callerToken.UnsafeRegister(OnCallerCancelledCallback, this);
        }
    }

    private void EndTimeLimits()
    {
        bool cancelled;
        lock (_gate)
        {
            _active = false;
            cancelled = _deadlineFired || _callerFired;
        }

        // Null only when BeginTimeLimits failed before the timer existed. A supplied clock's timer may throw; the
        // state must still be released, so the fault is recorded (the first one wins) and the timer is dropped, to be
        // re-created by the next read. _active is already false, so a firing it missed disarming does nothing.
#pragma warning disable CA1031 // Recorded and surfaced to the awaiting caller by Conclude.
        try
        {
            _timer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
        catch (Exception ex)
        {
            _exception ??= ex;
            try
            {
                DisposeTimer();
            }
            catch (Exception)
            {
                // Already recording the clock's fault; DisposeTimer cleared the fields before disposing.
            }
        }
#pragma warning restore CA1031

        // Waits for a callback running on another thread, so no late callback reaches the next read.
        _callerRegistration.Dispose();
        _callerRegistration = default;

        // F35: TryReset fails after Cancel. A source a callback chose to cancel is dropped even if the cancel has not
        // landed yet, so a late Cancel can only hit a source no read uses again.
        if (cancelled || _cts?.TryReset() != true)
        {
            _cts = null;
        }
    }

    /// <summary>
    /// Disposes the deadline timer. The state pool calls it when it drops the owning state, so a clock that tracks its
    /// timers (a test clock, for example) does not keep the dropped state alive.
    /// </summary>
    internal void DisposeTimer()
    {
        ITimer? timer = _timer;
        _timer = null;
        _timerTime = null;
        timer?.Dispose();
    }

    private ITimer CreateTimer(TimeProvider time)
    {
        // The timer outlives this read; do not let it capture the first caller's ExecutionContext.
        if (ExecutionContext.IsFlowSuppressed())
        {
            return time.CreateTimer(OnTimerCallback, this, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }

        using (ExecutionContext.SuppressFlow())
        {
            return time.CreateTimer(OnTimerCallback, this, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
    }

    private void OnTimer()
    {
        CancellationTokenSource? cancel = null;
        long armedRead;
        lock (_gate)
        {
            if (!_active)
            {
                return;
            }

            armedRead = _readSequence;

            long elapsed = _time!.GetElapsedTime(_startTimestamp).Ticks;
            long breach = Math.Min(_limits.BreachTicks(Volatile.Read(ref _bytesRead)), _limits.WindowBreachTicks());
            if (elapsed >= breach)
            {
                _deadlineFired = true;
                cancel = _cts;
            }
            else
            {
                _timer!.Change(DueTime(breach - elapsed), Timeout.InfiniteTimeSpan);
            }
        }

        // Outside the lock: the stream's cancellation callbacks, and a read completion they trigger, may run inline.
        try
        {
            cancel?.Cancel();
        }
        catch (AggregateException)
        {
            // A stream's cancellation callback threw. Its read still ends; letting this escape a timer thread would end the process.
        }

        if (cancel is null)
        {
            return;
        }

        // A read still outstanding after its cancellation belongs to a stream that ignores the token. Complete now with
        // PayloadTimeout and quarantine the buffer until the stream lets go. A read the cancellation completed, whose
        // continuation is merely queued, finishes the normal way.
        // Only the read this firing cancelled may be abandoned: a stream that completes inside Cancel() can end this
        // operation, let its caller recycle the state and let another operation start a read, all before this resumes.
        bool abandon;
        lock (_gate)
        {
            abandon = _active && _readPending && _readSequence == armedRead && !_pendingRead.IsCompleted;
            if (abandon)
            {
                _readPending = false;
                Quarantine();
            }
        }

        if (abandon)
        {
            RpcParseResult result = ConcludeAbandoned(out Exception? exception);
            CompleteAbandoned(result, exception);
        }
    }

    private void OnCallerCancelled()
    {
        CancellationTokenSource? cancel;
        lock (_gate)
        {
            if (!_active)
            {
                return;
            }

            _callerFired = true;
            cancel = _cts;
        }

        // As with a linked token source, an exception from a stream's cancellation callback reaches the caller's
        // Cancel(). The read's completion, the parse step and the caller's await continuation may run inline here,
        // because the source runs continuations synchronously to stay allocation-free.
        cancel!.Cancel();
    }

    private bool DeadlineFired()
    {
        lock (_gate)
        {
            return _deadlineFired;
        }
    }

    // At least 1 ms, so a timer that fires a little early cannot spin.
    private static TimeSpan DueTime(long ticks) => TimeSpan.FromTicks(Math.Max(ticks, TimeSpan.TicksPerMillisecond));
}
