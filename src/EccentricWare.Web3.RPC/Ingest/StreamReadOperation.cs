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
/// <c>MaxReadDuration</c> or, after the grace period, the minimum average data rate, if no more bytes arrived. Its callback
/// re-checks the elapsed time and byte count under <see cref="_gate"/>, so a stale firing re-arms instead of cancelling.
/// The read loop checks the same limits after every read that returns data, which covers streams that never yield.
/// </para>
/// <para>
/// <b>Outcomes.</b> Cancellation of the caller's token throws <see cref="OperationCanceledException"/>. Otherwise an
/// <see cref="OperationCanceledException"/> or <see cref="IOException"/> from the stream gives <c>PayloadTimeout</c> when the
/// deadline fired and <c>PayloadAborted</c> when it did not (§20 DR1). Any other exception is a caller or stream bug
/// and reaches the awaiting caller unchanged. Every outcome returns every buffer the read rented.
/// </para>
/// </remarks>
[SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable", Justification = "Pooled with its EnvelopeState for the process lifetime; a dropped operation's timer is idle and its token source has nothing to release.")]
internal sealed class StreamReadOperation : IValueTaskSource<RpcParseResult>
{
    private static readonly TimerCallback OnTimerCallback = static state => ((StreamReadOperation)state!).OnTimer();
    private static readonly Action<object?> OnCallerCancelledCallback = static state => ((StreamReadOperation)state!).OnCallerCancelled();

    private readonly EnvelopeState _state;
    private readonly Lock _gate = new();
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
    private long _maxReadTicks;
    private long _graceTicks;
    private int _minRate;
    private RpcParseStatus _outcome;
    private Exception? _exception;
    private bool _recycleOnResult;

    // Guarded by _gate.
    private bool _active;
    private bool _deadlineFired;
    private bool _callerFired;

    /// <summary>Creates the operation for <paramref name="state"/>. It lives as long as the state.</summary>
    /// <param name="state">The owning state.</param>
    internal StreamReadOperation(EnvelopeState state)
    {
        _state = state;
        _onReadCompleted = OnReadCompleted;
    }

    /// <summary>The probe byte, for hygiene tests.</summary>
    internal ReadOnlySpan<byte> ProbeByte => _probe;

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
        _recycleOnResult = false;
        _maxReadTicks = ingest.MaxReadDuration.Ticks;
        _graceTicks = ingest.DataRateGracePeriod.Ticks;
        _minRate = ingest.MinDataRateBytesPerSecond;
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

        bool recycle = _recycleOnResult;
        _recycleOnResult = false;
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
        }
    }

    private void OnReadCompleted()
    {
        if (!Drive(resume: true))
        {
            return;
        }

        RpcParseResult result = Conclude(out Exception? exception, out bool recycle);
        _recycleOnResult = recycle;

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
                    // Once registered, the continuation can run on another thread at once: touch nothing after this.
                    // A read that completes between IsCompleted and registration makes the runtime queue the
                    // continuation. The window is a few instructions wide.
                    // shortcut: that race costs one small allocation, close it if allocation profiles catch it under load.
                    _pendingRead = read;
                    read.ConfigureAwait(false).GetAwaiter().UnsafeOnCompleted(_onReadCompleted);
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
                : DeadlineFired() || _time!.GetElapsedTime(_startTimestamp).Ticks >= _maxReadTicks ? RpcParseStatus.PayloadTimeout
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
        if (DeadlineFired() || _time!.GetElapsedTime(_startTimestamp).Ticks >= BreachTicks(total))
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
        else if (ex is OperationCanceledException or IOException)
        {
            _outcome = DeadlineFired() ? RpcParseStatus.PayloadTimeout : RpcParseStatus.PayloadAborted;
        }
        else
        {
            _exception = ex;
        }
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
                if (error.Status == RpcParseStatus.PayloadEmpty)
                {
                    // A whitespace-only or BOM-only body: PayloadEmpty never comes with an envelope (§7.1), so the
                    // state goes back like an ingest failure's. The parse step has already emitted its events.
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

    private void ReturnBuffer()
    {
        byte[]? buffer = _buffer;
        _buffer = null;
        if (buffer is not null)
        {
            _state.Pool.Return(buffer, _handedOut);
        }
    }

    private void RecycleState()
    {
        // No handle exists on these paths; moving the generation on keeps released state off every issued generation.
        Interlocked.Increment(ref _state.Generation);
        _state.ReleaseAndReturn();
    }

    private void BeginTimeLimits(TimeProvider time)
    {
        // Before anything that can throw, so a failed setup never sees the previous read's flags.
        lock (_gate)
        {
            _active = true;
            _deadlineFired = false;
            _callerFired = false;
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

        _timer!.Change(DueTime(BreachTicks(0)), Timeout.InfiniteTimeSpan);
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
        lock (_gate)
        {
            if (!_active)
            {
                return;
            }

            long elapsed = _time!.GetElapsedTime(_startTimestamp).Ticks;
            long breach = BreachTicks(Volatile.Read(ref _bytesRead));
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

    /// <summary>
    /// The elapsed time, in ticks, at which the read breaches a limit if no more bytes arrive: <c>MaxReadDuration</c>,
    /// or, after the grace period, the moment the average rate <c>bytes / elapsed</c> falls below the minimum.
    /// </summary>
    /// <param name="bytes">The bytes read so far.</param>
    /// <returns>The breach time from the start of the read.</returns>
    private long BreachTicks(long bytes)
    {
        long breach = _maxReadTicks;
        if (_minRate > 0)
        {
            Int128 rateBreach = ((Int128)bytes * TimeSpan.TicksPerSecond / _minRate) + 1;
            if (rateBreach < breach)
            {
                breach = Math.Max(_graceTicks, (long)rateBreach);
                breach = Math.Min(breach, _maxReadTicks);
            }
        }

        return breach;
    }

    // At least 1 ms, so a timer that fires a little early cannot spin.
    private static TimeSpan DueTime(long ticks) => TimeSpan.FromTicks(Math.Max(ticks, TimeSpan.TicksPerMillisecond));
}
