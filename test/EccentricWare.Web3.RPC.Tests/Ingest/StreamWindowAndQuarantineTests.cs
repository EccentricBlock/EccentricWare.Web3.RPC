using System.Runtime.CompilerServices;
using EccentricWare.Web3.RPC.Buffers;
using EccentricWare.Web3.RPC.Ingest;
using static EccentricWare.Web3.RPC.Tests.Ingest.IngestTestKit;

namespace EccentricWare.Web3.RPC.Tests.Ingest;

/// <summary>
/// §5.6 stream limits added in remediation: the sliding-window data rate (§20 DR18), completion at the deadline with a
/// quarantined buffer when the stream ignores cancellation (§20 DR19), and corrupt-body exceptions mapped to
/// <c>PayloadAborted</c> (§20 DR20). Time is fake.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class StreamWindowAndQuarantineTests
{
    private static readonly RpcIngestOptions DurationOnly = RpcIngestOptions.Default with { MinDataRateBytesPerSecond = 0 };

    [TestMethod]
    public async Task BurstThenStall_TimesOutSoonAfterTheGracePeriod_NotAtTheAverage()
    {
        // 64 KiB at once is 16 s of credit at 4 KiB/s on average; the 2 s window ending at 2.25 s holds nothing.
        FakeTimeProvider time = new();
        StubParseStep step = new();
        ScriptedStream stream = new(Body(65_536)) { StallAt = 1 };

        // Declared, so the first read takes the whole burst and the stalled read is the end-of-body probe.
        ValueTask<RpcParseResult> read = Read(stream, 65_536, NewOptions(NewPool(), time: time), step);
        time.Advance(TimeSpan.FromSeconds(2.2));
        Assert.IsFalse(read.IsCompleted, "the window ending at 2 s still holds the burst");
        time.Advance(TimeSpan.FromSeconds(0.05));

        Assert.AreEqual(RpcParseStatus.PayloadTimeout, (await Complete(read)).Status);
        Assert.AreEqual(new RpcParseError(RpcParseStatus.PayloadTimeout, 65_536, -1), step.LastFailure);
    }

    [TestMethod]
    public async Task TrickleAfterABurst_KeepsTheAverage_ButFailsTheWindow()
    {
        // 64 KiB at 0 s, then 1 KiB every 0.5 s: 2 KiB/s in every window after the burst, below 4 KiB/s.
        FakeTimeProvider time = new();
        ScriptedStream stream = new(Body(200_000), chunk: 1_024)
        {
            BeforeRead = i => time.Advance(i < 64 ? TimeSpan.Zero : TimeSpan.FromSeconds(0.5)),
        };

        RpcParseResult result = await Complete(Read(stream, null, NewOptions(NewPool(), time: time), new StubParseStep()));

        Assert.AreEqual(RpcParseStatus.PayloadTimeout, result.Status);
        Assert.IsLessThan(72, stream.Reads, "caught at the first window without the burst, not after the average ran out");
    }

    [TestMethod]
    public async Task SteadyBodyAtTheMinimumRate_Succeeds()
    {
        // 1 KiB every 250 ms is exactly 4 KiB/s: every window holds exactly minimum × 2 s, for 10 s.
        FakeTimeProvider time = new();
        ScriptedStream stream = new(Body(40 * 1_024), chunk: 1_024)
        {
            BeforeRead = i => time.Advance(i == 0 ? TimeSpan.Zero : TimeSpan.FromMilliseconds(250)),
        };

        // Declared, so the buffer never fills early and no 1-byte probe read lands in a window.
        RpcParseResult result = await Complete(Read(stream, 40 * 1_024, NewOptions(NewPool(), time: time), new StubParseStep()));

        Assert.AreEqual(RpcParseStatus.Success, result.Status);
        Assert.AreEqual(40 * 1_024, result.Envelope.PayloadLength);
        result.Envelope.Dispose();
    }

    [TestMethod]
    public async Task GracePeriodLongerThanTheWindow_DelaysTheFirstCheck()
    {
        FakeTimeProvider time = new();
        RpcIngestOptions ingest = RpcIngestOptions.Default with { DataRateGracePeriod = TimeSpan.FromSeconds(5) };
        ScriptedStream stream = new(Body(65_536)) { StallAt = 1 };

        ValueTask<RpcParseResult> read = Read(stream, null, NewOptions(NewPool(), ingest: ingest, time: time), new StubParseStep());
        time.Advance(TimeSpan.FromSeconds(4.99));
        Assert.IsFalse(read.IsCompleted);
        time.Advance(TimeSpan.FromSeconds(0.01));

        Assert.AreEqual(RpcParseStatus.PayloadTimeout, (await Complete(read)).Status);
    }

    [TestMethod]
    public async Task RateZero_TurnsTheWindowOffToo()
    {
        FakeTimeProvider time = new();
        ScriptedStream stream = new(Body(65_536)) { StallAt = 1 };

        ValueTask<RpcParseResult> read = Read(stream, null, NewOptions(NewPool(), ingest: DurationOnly, time: time), new StubParseStep());
        time.Advance(TimeSpan.FromSeconds(29.9));
        Assert.IsFalse(read.IsCompleted, "only MaxReadDuration applies");
        time.Advance(TimeSpan.FromSeconds(0.1));

        Assert.AreEqual(RpcParseStatus.PayloadTimeout, (await Complete(read)).Status);
    }

    [TestMethod]
    public async Task StreamIgnoringCancellation_CompletesAtTheDeadline_AndQuarantinesItsBuffer()
    {
        FakeTimeProvider time = new();
        RecordingArrayPool<byte> small = new(recordRents: true);
        RpcBufferPool pool = NewPool(small, capacity: 1);
        RpcOptions options = NewOptions(pool, ingest: DurationOnly, time: time);
        StubParseStep step = new();
        var stream = new DeafStream(firstRead: 10);

        ValueTask<RpcParseResult> read = Read(stream, null, options, step);
        Assert.IsFalse(read.IsCompleted);
        time.Advance(TimeSpan.FromSeconds(30));

        Assert.IsTrue(read.IsCompleted, "the deadline completes the operation although the read is still outstanding");
        Assert.IsTrue(stream.Token.IsCancellationRequested, "the stream was asked to stop");
        Assert.IsFalse(stream.Completed);
        RpcParseResult result = await read;
        Assert.AreEqual(RpcParseStatus.PayloadTimeout, result.Status);
        Assert.AreEqual(default, result.Envelope);
        Assert.AreEqual(new RpcParseError(RpcParseStatus.PayloadTimeout, 10, -1), step.LastFailure);

        // Quarantined: the stream can still write into the buffer, so it stays rented and charged, and the state stays out.
        byte[] quarantined = small.Rented.Single();
        Assert.IsEmpty(small.Returns);
        Assert.IsGreaterThan(0L, pool.OutstandingBytes);
        Assert.AreEqual(0, pool.EnvelopeStates.Count);

        // Another tenant meanwhile gets a fresh state and a fresh buffer.
        RpcParseResult other = await Complete(Read(new ScriptedStream(Body(20)), null, options, new StubParseStep()));
        Assert.AreEqual(RpcParseStatus.Success, other.Status);
        Assert.IsFalse(small.Rented.Skip(1).Any(a => ReferenceEquals(a, quarantined)));
        other.Envelope.Dispose();

        // The stream finally writes and returns; only now does the buffer go back, wiped, and the state with it.
        stream.CompleteLate(0xAB, 5);
        await WaitUntil(() => pool.OutstandingBytes == 0 && pool.EnvelopeStates.Count == 1);
        small.AssertEveryArrayReturnedOnce();
        Assert.IsFalse(small.SnapshotOf(quarantined).AsSpan(0, 15).Contains((byte)0xAB), "the late bytes were cleared on return");
    }

    [TestMethod]
    public async Task LateCompletion_BeforeTheCallerTakesTheResult_LeavesTheStateToGetResult()
    {
        FakeTimeProvider time = new();
        RpcBufferPool pool = NewPool(capacity: 1);
        var stream = new DeafStream(firstRead: 10);
        ValueTask<RpcParseResult> read = Read(stream, null, NewOptions(pool, ingest: DurationOnly, time: time), new StubParseStep());
        time.Advance(TimeSpan.FromSeconds(30));
        Assert.IsTrue(read.IsCompleted);

        stream.FailLate(new IOException("reset after the deadline"));
        await WaitUntil(() => pool.OutstandingBytes == 0);
        Assert.AreEqual(0, pool.EnvelopeStates.Count, "the caller has not taken the result, so the state still backs it");

        Assert.AreEqual(RpcParseStatus.PayloadTimeout, (await read).Status);
        Assert.AreEqual(1, pool.EnvelopeStates.Count);
    }

    [TestMethod]
    public async Task DeadlineThatFiresWhileTheReadIsIssued_StillCompletes()
    {
        // The deadline fires inside ReadAsync, before the read is pending, so no timer is left to notice it.
        FakeTimeProvider time = new();
        RpcBufferPool pool = NewPool(capacity: 1);
        ScriptedStream stream = new(Body(10)) { StallAt = 1, IgnoreCancellation = true };
        stream.BeforeRead = i =>
        {
            if (i == 1)
            {
                time.Advance(TimeSpan.FromSeconds(30));
            }
        };

        ValueTask<RpcParseResult> read = Read(stream, null, NewOptions(pool, ingest: DurationOnly, time: time), new StubParseStep());

        Assert.IsTrue(read.IsCompleted);
        Assert.AreEqual(RpcParseStatus.PayloadTimeout, (await read).Status);
        Assert.IsGreaterThan(0L, pool.OutstandingBytes, "quarantined until the stream returns");
        stream.Held!.SetResult(0);
        await WaitUntil(() => pool.OutstandingBytes == 0 && pool.EnvelopeStates.Count == 1);
    }

    [TestMethod]
    public async Task CallerCancellationThenDeadline_WithADeafStream_Throws_AndStillQuarantines()
    {
        FakeTimeProvider time = new();
        RpcBufferPool pool = NewPool(capacity: 1);
        using CancellationTokenSource caller = new();
        var stream = new DeafStream(firstRead: 10);
        ValueTask<RpcParseResult> read = Read(stream, null, NewOptions(pool, ingest: DurationOnly, time: time), new StubParseStep(), caller.Token);
        await caller.CancelAsync();
        time.Advance(TimeSpan.FromSeconds(30));

        await Assert.ThrowsExactlyAsync<OperationCanceledException>(async () => await Complete(read));
        Assert.IsGreaterThan(0L, pool.OutstandingBytes);
        stream.CompleteLate(0, 0);
        await WaitUntil(() => pool.OutstandingBytes == 0 && pool.EnvelopeStates.Count == 1);
    }

    [TestMethod]
    public async Task DeadlineCallback_NeverAbandonsTheNextOperationOnTheSameState()
    {
        // Review repro: A's stream completes inside the deadline's Cancel(), so A ends, its caller takes the result
        // and B starts on the recycled state, all before the timer callback resumes. It must leave B's read alone.
        FakeTimeProvider time = new();
        RpcBufferPool pool = NewPool(capacity: 1);
        RpcOptions options = NewOptions(pool, ingest: DurationOnly, time: time);
        ScriptedStream first = new(Body(10)) { StallAt = 1, CompleteStallInline = true };
        ScriptedStream second = new(Body(10)) { StallAt = 1 };
        RpcParseResult firstResult = default;
        ValueTask<RpcParseResult> secondRead = default;
        bool started = false;

        ValueTask<RpcParseResult> firstRead = Read(first, null, options, new StubParseStep());
        System.Runtime.CompilerServices.ConfiguredValueTaskAwaitable<RpcParseResult>.ConfiguredValueTaskAwaiter awaiter = firstRead.ConfigureAwait(false).GetAwaiter();
        awaiter.UnsafeOnCompleted(() =>
        {
            firstResult = awaiter.GetResult();
            secondRead = Read(second, null, options, new StubParseStep());
            started = true;
        });
        time.Advance(TimeSpan.FromSeconds(30));

        Assert.IsTrue(started, "B started inside A's deadline callback");
        Assert.AreEqual(RpcParseStatus.PayloadTimeout, firstResult.Status);
        Assert.IsFalse(secondRead.IsCompleted, "B's honest read is still running");
        Assert.IsFalse(second.LastToken.IsCancellationRequested);
        second.Held!.SetResult(0);
        RpcParseResult secondResult = await Complete(secondRead);
        Assert.AreEqual(RpcParseStatus.Success, secondResult.Status);
        secondResult.Envelope.Dispose();
        Assert.AreEqual(0, pool.OutstandingBytes);
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    public async Task StreamsCompletingInsideCancellation_NeverTimeOutAnHonestRead(int capacity)
    {
        // Real timers: each worker's timed-out read continues inline on the timer thread and starts an honest read at
        // once, on whichever pooled state is free.
        RpcBufferPool pool = NewPool(capacity: capacity);
        RpcOptions quick = NewOptions(pool, ingest: DurationOnly with { MaxReadDuration = TimeSpan.FromMilliseconds(5) });
        RpcOptions patient = NewOptions(pool, ingest: DurationOnly);
        int honest = 0;

        async Task Worker()
        {
            for (int i = 0; i < 40; i++)
            {
                ScriptedStream cancelled = new(Body(10)) { StallAt = 0, CompleteStallInline = true };
                RpcParseResult timedOut = await Read(cancelled, null, quick, new StubParseStep()).ConfigureAwait(false);
                Assert.AreEqual(RpcParseStatus.PayloadTimeout, timedOut.Status);

                ScriptedStream body = new(Body(64), chunk: 8, yieldEachRead: true);
                RpcParseResult ok = await Read(body, null, patient, new StubParseStep()).ConfigureAwait(false);
                Assert.AreEqual(RpcParseStatus.Success, ok.Status, "an honest read on a reused state");
                ok.Envelope.Dispose();
                Interlocked.Increment(ref honest);
            }
        }

        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(Worker))).WaitAsync(HangTimeout);

        Assert.AreEqual(320, honest);
        await WaitUntil(() => pool.OutstandingBytes == 0);
    }

    [TestMethod]
    public void StreamThatNeverCompletes_ReleasesTheBudget_WhenItIsCollected()
    {
        RpcBufferPool pool = NewPool(capacity: 1);
        AbandonForever(pool);

        for (int i = 0; i < 5 && pool.OutstandingBytes != 0; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        Assert.AreEqual(0, pool.OutstandingBytes, "the state's finaliser returned the quarantined buffer");
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task CorruptCompressedBody_IsPayloadAborted(bool synchronously)
    {
        Exception[] failures =
        [
            new InvalidDataException("bad gzip"),
            new AggregateException(new IOException("reset"), new InvalidDataException("bad brotli")),
            new AggregateException(new AggregateException(new IOException("nested"))),
            new AggregateException(new OperationCanceledException("server shutdown")),
            new AggregateException(new OperationCanceledException("a"), new IOException("b")),
        ];
        foreach (Exception failure in failures)
        {
            RecordingArrayPool<byte> small = new(recordRents: true);
            RpcBufferPool pool = NewPool(small, capacity: 1);
            StubParseStep step = new();
            ScriptedStream stream = new(Body(10), yieldEachRead: !synchronously) { Fail = i => i == 1 ? failure : null, FailSynchronously = synchronously };

            RpcParseResult result = await Complete(Read(stream, null, NewOptions(pool), step));

            Assert.AreEqual(RpcParseStatus.PayloadAborted, result.Status, failure.GetType().Name);
            Assert.AreEqual(1, step.FailureCount);
            small.AssertEveryArrayReturnedOnce();
            Assert.AreEqual(1, pool.EnvelopeStates.Count);
        }
    }

    [TestMethod]
    public async Task AggregateWithAnythingElse_StillReachesTheCaller()
    {
        Exception[] failures =
        [
            new AggregateException(new IOException("reset"), new NotSupportedException("bug")),
            new AggregateException(new OperationCanceledException("a"), new NotSupportedException("bug")),
            new AggregateException(),
        ];
        foreach (Exception failure in failures)
        {
            RpcBufferPool pool = NewPool(capacity: 1);
            ScriptedStream stream = new(Body(10)) { Fail = i => i == 1 ? failure : null };

            Exception thrown = await Assert.ThrowsAsync<Exception>(async () => await Complete(Read(stream, null, NewOptions(pool), new StubParseStep())));

            Assert.AreSame(failure, thrown, "a stream bug is not input");
            Assert.AreEqual(0, pool.OutstandingBytes);
        }
    }

    [TestMethod]
    public async Task CorruptBodyAfterTheDeadline_IsPayloadTimeout()
    {
        FakeTimeProvider time = new();
        ScriptedStream stream = new(Body(10)) { StallAt = 1, IgnoreCancellation = true, CompleteStallInline = true };
        ValueTask<RpcParseResult> read = Read(stream, null, NewOptions(NewPool(), ingest: DurationOnly, time: time), new StubParseStep());
        stream.LastToken.Register(() => stream.Held!.TrySetException(new InvalidDataException("bad gzip")));
        time.Advance(TimeSpan.FromSeconds(30));

        Assert.AreEqual(RpcParseStatus.PayloadTimeout, (await Complete(read)).Status, "the lower status wins (§6.8)");
    }

    [TestMethod]
    public async Task AggregateOfCancellations_FollowsTheCallerAndTheDeadline()
    {
        // As a bare cancellation from the stream would: the caller's token throws, the deadline gives PayloadTimeout.
        using CancellationTokenSource caller = new();
        ScriptedStream byCaller = new(Body(10)) { StallAt = 1, IgnoreCancellation = true, CompleteStallInline = true };
        ValueTask<RpcParseResult> read = Read(byCaller, null, NewOptions(NewPool()), new StubParseStep(), caller.Token);
        byCaller.LastToken.Register(() => byCaller.Held!.TrySetException(new AggregateException(new OperationCanceledException(byCaller.LastToken))));
        await caller.CancelAsync();
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(async () => await Complete(read));

        FakeTimeProvider time = new();
        ScriptedStream byDeadline = new(Body(10)) { StallAt = 1, IgnoreCancellation = true, CompleteStallInline = true };
        ValueTask<RpcParseResult> timed = Read(byDeadline, null, NewOptions(NewPool(), ingest: DurationOnly, time: time), new StubParseStep());
        byDeadline.LastToken.Register(() => byDeadline.Held!.TrySetException(new AggregateException(new OperationCanceledException(byDeadline.LastToken))));
        time.Advance(TimeSpan.FromSeconds(30));
        Assert.AreEqual(RpcParseStatus.PayloadTimeout, (await Complete(timed)).Status);
    }

    // Separate frame, so nothing on the test's stack keeps the stream, its pending read or the clock alive.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void AbandonForever(RpcBufferPool pool)
    {
        FakeTimeProvider time = new();
        var stream = new DeafStream(firstRead: 10);
        ValueTask<RpcParseResult> read = Read(stream, null, NewOptions(pool, ingest: DurationOnly, time: time), new StubParseStep());
        time.Advance(TimeSpan.FromSeconds(30));
        Assert.IsTrue(read.IsCompleted);
        Assert.AreEqual(RpcParseStatus.PayloadTimeout, read.AsTask().GetAwaiter().GetResult().Status);
        Assert.IsGreaterThan(0L, pool.OutstandingBytes);
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        DateTime deadline = DateTime.UtcNow + HangTimeout;
        while (!condition())
        {
            Assert.IsLessThan(deadline, DateTime.UtcNow, "timed out waiting");
            await Task.Delay(1);
        }
    }

    /// <summary>
    /// Serves <c>firstRead</c> bytes, then a read that ignores its token and keeps the caller's buffer, as a stream that
    /// never honours cancellation would.
    /// </summary>
    private sealed class DeafStream(int firstRead) : Stream
    {
        private readonly TaskCompletionSource<int> _held = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private Memory<byte> _target;
        private int _reads;

        public CancellationToken Token { get; private set; }

        public bool Completed => _held.Task.IsCompleted;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Token = cancellationToken;
            if (_reads++ == 0)
            {
                buffer.Span[..firstRead].Fill(0x31);
                return new ValueTask<int>(firstRead);
            }

            _target = buffer;
            return new ValueTask<int>(_held.Task);
        }

        /// <summary>Writes into the buffer it kept, as a late stream would, then completes the read.</summary>
        public void CompleteLate(byte value, int count)
        {
            _target.Span[..count].Fill(value);
            _held.SetResult(count);
        }

        public void FailLate(Exception exception) => _held.SetException(exception);

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
