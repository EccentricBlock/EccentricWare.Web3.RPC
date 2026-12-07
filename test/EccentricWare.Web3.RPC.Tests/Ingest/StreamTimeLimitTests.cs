using EccentricWare.Web3.RPC.Buffers;
using EccentricWare.Web3.RPC.Ingest;
using static EccentricWare.Web3.RPC.Tests.Ingest.IngestTestKit;

namespace EccentricWare.Web3.RPC.Tests.Ingest;

/// <summary>
/// Time limits, cancellation and stream faults (§5.6, §20 DR1): the deadline and the data rate give
/// <c>PayloadTimeout</c>, an <see cref="IOException"/> gives <c>PayloadAborted</c>, and only the caller's token throws.
/// Time is fake: timers fire inside <see cref="FakeTimeProvider.Advance"/>.
/// </summary>
[TestClass]
public sealed class StreamTimeLimitTests
{
    private static readonly RpcIngestOptions DurationOnly = RpcIngestOptions.Default with { MinDataRateBytesPerSecond = 0 };

    [TestMethod]
    public async Task MaxReadDuration_StalledRead_GivesPayloadTimeout()
    {
        FakeTimeProvider time = new();
        RecordingArrayPool<byte> small = new(recordRents: true);
        RpcBufferPool pool = NewPool(small, capacity: 1);
        StubParseStep step = new();
        ScriptedStream stream = new(Body(10)) { StallAt = 1 };

        ValueTask<RpcParseResult> read = Read(stream, null, NewOptions(pool, ingest: DurationOnly, time: time), step);
        time.Advance(TimeSpan.FromSeconds(29.999));
        Assert.IsFalse(read.IsCompleted, "the deadline has not passed");
        Assert.IsFalse(stream.LastToken.IsCancellationRequested);
        time.Advance(TimeSpan.FromMilliseconds(1));

        RpcParseResult result = await Complete(read);
        Assert.AreEqual(RpcParseStatus.PayloadTimeout, result.Status);
        Assert.AreEqual(default, result.Envelope);
        Assert.IsTrue(stream.LastToken.IsCancellationRequested, "the deadline cancelled the pending read");
        Assert.AreEqual(new RpcParseError(RpcParseStatus.PayloadTimeout, 10, -1), step.LastFailure);
        small.AssertEveryArrayReturnedOnce();
        Assert.AreEqual(0, pool.OutstandingBytes);
        Assert.AreEqual(1, pool.EnvelopeStates.Count);
    }

    [TestMethod]
    public async Task DataRate_AppliesOnlyAfterTheGracePeriod()
    {
        FakeTimeProvider time = new();
        ScriptedStream stream = new(Body(1)) { StallAt = 1 };

        ValueTask<RpcParseResult> read = Read(stream, null, NewOptions(NewPool(), time: time), new StubParseStep());
        time.Advance(TimeSpan.FromSeconds(1.999));
        Assert.IsFalse(read.IsCompleted, "1 byte in 2 s is far below 4 KiB/s, but the grace period still runs");
        time.Advance(TimeSpan.FromMilliseconds(1));

        Assert.AreEqual(RpcParseStatus.PayloadTimeout, (await Complete(read)).Status);
    }

    [TestMethod]
    public async Task DataRate_IsTheAverageSinceTheStart_WhenTheWindowIsSatisfied()
    {
        // 4 KiB at 0 s, then 8 KiB at 1 s: every 2 s window that closes by 3 s holds at least 8 KiB (minimum × 2 s),
        // so the average, 12 KiB at 4 KiB/s, is what ends the read, at 3 s.
        FakeTimeProvider time = new();
        ScriptedStream stream = new(Body(12_288), chunk: 4_096) { StallAt = 3 };
        stream.BeforeRead = i =>
        {
            if (i == 1)
            {
                time.Advance(TimeSpan.FromSeconds(1));
            }
        };

        ValueTask<RpcParseResult> read = Read(stream, null, NewOptions(NewPool(), time: time), new StubParseStep());
        Assert.IsFalse(read.IsCompleted);
        time.Advance(TimeSpan.FromSeconds(1.5));
        Assert.IsFalse(read.IsCompleted, "at 2.5 s the average is 4.8 KiB/s and the window still holds the 3 KiB");
        time.Advance(TimeSpan.FromSeconds(0.45));
        Assert.IsFalse(read.IsCompleted, "at 2.95 s the average is still above 4 KiB/s");
        time.Advance(TimeSpan.FromSeconds(0.1));

        Assert.AreEqual(RpcParseStatus.PayloadTimeout, (await Complete(read)).Status);
    }

    [TestMethod]
    public async Task DataRate_IsCheckedBetweenReadsThatNeverYield()
    {
        // The clock moves but no timer fires, as when timer callbacks are starved: only the read loop's check can catch it.
        FakeTimeProvider time = new();
        ScriptedStream slow = new(Body(100), chunk: 1) { BeforeRead = _ => time.AdvanceWithoutTimers(TimeSpan.FromSeconds(1)) };

        RpcParseResult result = await Complete(Read(slow, null, NewOptions(NewPool(), time: time), new StubParseStep()));

        Assert.AreEqual(RpcParseStatus.PayloadTimeout, result.Status);
        Assert.AreEqual(2, slow.Reads, "the second read ends the grace period at 1 B/s");
    }

    [TestMethod]
    public async Task DataRate_FastEnoughBody_Succeeds()
    {
        // 4 KiB per 100 ms is 40 KiB/s, for 5 s: past the grace period, well above the minimum.
        FakeTimeProvider time = new();
        ScriptedStream fast = new(Body(50 * 4096), chunk: 4096) { BeforeRead = _ => time.Advance(TimeSpan.FromMilliseconds(100)) };

        RpcParseResult result = await Complete(Read(fast, null, NewOptions(NewPool(), time: time), new StubParseStep()));

        Assert.AreEqual(RpcParseStatus.Success, result.Status);
        Assert.AreEqual(50 * 4096, result.Envelope.PayloadLength);
        result.Envelope.Dispose();
    }

    [TestMethod]
    public async Task MaxReadDuration_IsCheckedBetweenReadsThatNeverYield()
    {
        FakeTimeProvider time = new();
        ScriptedStream slow = new(Body(100), chunk: 10) { BeforeRead = _ => time.AdvanceWithoutTimers(TimeSpan.FromSeconds(10)) };

        RpcParseResult result = await Complete(Read(slow, null, NewOptions(NewPool(), ingest: DurationOnly, time: time), new StubParseStep()));

        Assert.AreEqual(RpcParseStatus.PayloadTimeout, result.Status);
        Assert.AreEqual(3, slow.Reads);
    }

    [TestMethod]
    [DataRow(29, RpcParseStatus.Success)]
    [DataRow(30, RpcParseStatus.PayloadTimeout)]
    public async Task MaxReadDuration_IsCheckedWhenTheBodyEnds(int endSeconds, RpcParseStatus expected)
    {
        // The end of the body arrives late and no timer fired: MaxReadDuration still applies; the data rate does not.
        FakeTimeProvider time = new();
        ScriptedStream late = new(Body(10)) { BeforeRead = i => time.AdvanceWithoutTimers(i == 1 ? TimeSpan.FromSeconds(endSeconds) : TimeSpan.Zero) };

        RpcParseResult result = await Complete(Read(late, null, NewOptions(NewPool(), time: time), new StubParseStep()));

        Assert.AreEqual(expected, result.Status);
        Assert.AreEqual(2, late.Reads);
        result.Envelope.Dispose();
    }

    [TestMethod]
    public async Task CallerCancellation_Throws_AndLeaksNothing()
    {
        RecordingArrayPool<byte> small = new(recordRents: true);
        RpcBufferPool pool = NewPool(small, capacity: 1);
        StubParseStep step = new();
        using CancellationTokenSource caller = new();
        ScriptedStream stream = new(Body(20_000), chunk: 5000) { StallAt = 5 };

        ValueTask<RpcParseResult> read = Read(stream, null, NewOptions(pool), step, caller.Token);
        Assert.IsFalse(read.IsCompleted);
        await caller.CancelAsync();

        OperationCanceledException thrown = await Assert.ThrowsExactlyAsync<OperationCanceledException>(async () => await Complete(read));
        Assert.AreEqual(caller.Token, thrown.CancellationToken, "the exception carries the caller's token");
        Assert.AreEqual(0, step.FailureCount, "a cancellation is not an ingest failure");
        small.AssertEveryArrayReturnedOnce();
        Assert.AreEqual(0, pool.OutstandingBytes);
        Assert.AreEqual(1, pool.EnvelopeStates.Count);
    }

    [TestMethod]
    public async Task CallerCancellation_BeforeTheRead_ThrowsWithoutReading()
    {
        RecordingArrayPool<byte> small = new(recordRents: true);
        using CancellationTokenSource caller = new();
        await caller.CancelAsync();
        ScriptedStream stream = new(Body(10));

        await Assert.ThrowsAsync<OperationCanceledException>(async () => await Complete(Read(stream, null, NewOptions(NewPool(small)), new StubParseStep(), caller.Token)));

        Assert.AreEqual(0, stream.Reads);
        Assert.IsEmpty(small.Requested);
    }

    [TestMethod]
    public async Task CallerCancellation_WhenTheStreamIgnoresIt_StillThrowsOnceTheReadReturns()
    {
        RpcBufferPool pool = NewPool(capacity: 1);
        using CancellationTokenSource caller = new();
        ScriptedStream stream = new(Body(10)) { StallAt = 1, IgnoreCancellation = true };

        ValueTask<RpcParseResult> read = Read(stream, null, NewOptions(pool), new StubParseStep(), caller.Token);
        await caller.CancelAsync();
        Assert.IsTrue(stream.LastToken.IsCancellationRequested, "the caller's cancellation reached the read's token");
        stream.Held!.SetResult(0);

        await Assert.ThrowsExactlyAsync<OperationCanceledException>(async () => await Complete(read));
        Assert.AreEqual(0, pool.OutstandingBytes);
    }

    [TestMethod]
    public async Task Deadline_WithAnUncancelledCallerToken_GivesPayloadTimeout_NotAnException()
    {
        FakeTimeProvider time = new();
        using CancellationTokenSource caller = new();
        ScriptedStream stream = new(Body(10)) { StallAt = 1 };

        ValueTask<RpcParseResult> read = Read(stream, null, NewOptions(NewPool(), ingest: DurationOnly, time: time), new StubParseStep(), caller.Token);
        time.Advance(TimeSpan.FromSeconds(30));

        Assert.AreEqual(RpcParseStatus.PayloadTimeout, (await Complete(read)).Status);
        Assert.IsFalse(caller.IsCancellationRequested);
    }

    [TestMethod]
    public async Task CallerCancellation_BeforeTheDeadline_WinsWhenTheStreamIgnoresBoth()
    {
        // Both fired before the read returned: the caller's action takes precedence over the input's timeout. The
        // stream ignores both, so the deadline is what completes the operation (§5.6).
        FakeTimeProvider time = new();
        using CancellationTokenSource caller = new();
        ScriptedStream stream = new(Body(10)) { StallAt = 1, IgnoreCancellation = true };

        ValueTask<RpcParseResult> read = Read(stream, null, NewOptions(NewPool(), ingest: DurationOnly, time: time), new StubParseStep(), caller.Token);
        await caller.CancelAsync();
        Assert.IsFalse(read.IsCompleted, "the stream ignores the caller's cancellation too");
        time.Advance(TimeSpan.FromSeconds(30));

        OperationCanceledException thrown = await Assert.ThrowsExactlyAsync<OperationCanceledException>(async () => await Complete(read));
        Assert.AreEqual(caller.Token, thrown.CancellationToken);
        stream.Held!.SetResult(0);
    }

    [TestMethod]
    public async Task StreamCancellation_WithNeitherTokenCancelled_GivesPayloadAborted()
    {
        ScriptedStream stream = new(Body(10)) { Fail = i => i == 1 ? new OperationCanceledException("server shutdown") : null };

        RpcParseResult result = await Complete(Read(stream, null, NewOptions(NewPool()), new StubParseStep()));

        Assert.AreEqual(RpcParseStatus.PayloadAborted, result.Status);
    }

    [TestMethod]
    [DataRow(true, 0)]
    [DataRow(false, 0)]
    [DataRow(true, 4)]
    [DataRow(false, 4)]
    public async Task IOException_GivesPayloadAborted(bool synchronous, int failingRead)
    {
        RecordingArrayPool<byte> small = new(recordRents: true);
        RpcBufferPool pool = NewPool(small, capacity: 1);
        StubParseStep step = new();
        ScriptedStream stream = new(Body(100_000), chunk: 9000)
        {
            Fail = i => i == failingRead ? new EndOfStreamException("client went away") : null,
            FailSynchronously = synchronous,
        };

        RpcParseResult result = await Complete(Read(stream, null, NewOptions(pool), step));

        Assert.AreEqual(RpcParseStatus.PayloadAborted, result.Status);
        Assert.AreEqual(default, result.Envelope);
        Assert.AreEqual(1, step.FailureCount);
        small.AssertEveryArrayReturnedOnce();
        Assert.AreEqual(0, pool.OutstandingBytes);
        Assert.AreEqual(1, pool.EnvelopeStates.Count);
    }

    [TestMethod]
    public async Task OtherStreamExceptions_ReachTheCaller_AndLeakNothing()
    {
        RecordingArrayPool<byte> small = new(recordRents: true);
        RpcBufferPool pool = NewPool(small, capacity: 1);
        ScriptedStream stream = new(Body(100_000), chunk: 9000) { Fail = i => i == 3 ? new NotSupportedException("bug") : null };

        await Assert.ThrowsExactlyAsync<NotSupportedException>(async () => await Complete(Read(stream, null, NewOptions(pool), new StubParseStep())));

        small.AssertEveryArrayReturnedOnce();
        Assert.AreEqual(0, pool.OutstandingBytes);
        Assert.AreEqual(1, pool.EnvelopeStates.Count);
    }

    [TestMethod]
    public async Task CancelledTokenSource_IsDiscarded_AndAResetOneIsReused()
    {
        // F35: TryReset fails after Cancel, so a timed-out read leaves its source behind; a clean read keeps it.
        FakeTimeProvider time = new();
        RpcBufferPool pool = NewPool(capacity: 1);
        RpcOptions options = NewOptions(pool, ingest: DurationOnly, time: time);

        ScriptedStream first = new(Body(10));
        (await Complete(Read(first, null, options, new StubParseStep()))).Envelope.Dispose();
        ScriptedStream second = new(Body(10));
        (await Complete(Read(second, null, options, new StubParseStep()))).Envelope.Dispose();
        Assert.AreEqual(first.LastToken, second.LastToken, "a source that was not cancelled is reset and reused");

        ScriptedStream stalled = new(Body(10)) { StallAt = 1 };
        ValueTask<RpcParseResult> timedOut = Read(stalled, null, options, new StubParseStep());
        time.Advance(TimeSpan.FromSeconds(30));
        Assert.AreEqual(RpcParseStatus.PayloadTimeout, (await Complete(timedOut)).Status);

        ScriptedStream after = new(Body(10)) { StallAt = 1 };
        ValueTask<RpcParseResult> next = Read(after, null, options, new StubParseStep());
        Assert.AreNotEqual(stalled.LastToken, after.LastToken, "the cancelled source was replaced");
        Assert.IsFalse(after.LastToken.IsCancellationRequested);
        time.Advance(TimeSpan.FromSeconds(29));
        Assert.IsFalse(next.IsCompleted, "the new read has its own full deadline");
        after.Held!.SetResult(0);
        RpcParseResult result = await Complete(next);
        Assert.AreEqual(RpcParseStatus.Success, result.Status);
        result.Envelope.Dispose();
        Assert.AreEqual(1, time.TimersCreated, "one timer per pooled state and clock");
    }

    [TestMethod]
    public async Task StaleTimerFiring_DoesNotCancelTheNextRead()
    {
        // A firing queued for an earlier read can run while no read is active, or during a later read. Either way the
        // callback re-checks the current read's own elapsed time and bytes, so it re-arms instead of cancelling.
        FakeTimeProvider time = new();
        RpcBufferPool pool = NewPool(capacity: 1);
        RpcOptions options = NewOptions(pool, ingest: DurationOnly, time: time);
        ScriptedStream quick = new(Body(10));
        (await Complete(Read(quick, null, options, new StubParseStep()))).Envelope.Dispose();
        time.AdvanceWithoutTimers(TimeSpan.FromSeconds(45));
        time.FireAllNow();

        ScriptedStream stalled = new(Body(10)) { StallAt = 1 };
        ValueTask<RpcParseResult> read = Read(stalled, null, options, new StubParseStep());
        time.AdvanceWithoutTimers(TimeSpan.FromSeconds(29));
        time.FireAllNow();

        Assert.IsFalse(read.IsCompleted);
        Assert.IsFalse(stalled.LastToken.IsCancellationRequested, "29 s into this read is inside its deadline, whatever the earlier read did");
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.AreEqual(RpcParseStatus.PayloadTimeout, (await Complete(read)).Status);
    }

    [TestMethod]
    public async Task CallerCancellation_WithTheReadCompletingInsideCancel_Throws()
    {
        // The stream completes its read inline in the cancellation, so the reader's continuation, its cleanup and the
        // result all run inside the caller's Cancel().
        RpcBufferPool pool = NewPool(capacity: 1);
        using CancellationTokenSource caller = new();
        ScriptedStream stream = new(Body(10)) { StallAt = 1, CompleteStallInline = true };

        ValueTask<RpcParseResult> read = Read(stream, null, NewOptions(pool), new StubParseStep(), caller.Token);
        caller.Cancel();

        Assert.IsTrue(read.IsCompleted, "the read finished inside Cancel()");
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(async () => await Complete(read));
        Assert.AreEqual(0, pool.OutstandingBytes);
        Assert.AreEqual(1, pool.EnvelopeStates.Count);
    }

    [TestMethod]
    public async Task Deadline_WithTheReadCompletingInsideTheTimerCallback_GivesPayloadTimeout()
    {
        FakeTimeProvider time = new();
        RpcBufferPool pool = NewPool(capacity: 1);
        ScriptedStream stream = new(Body(10)) { StallAt = 1, CompleteStallInline = true };

        ValueTask<RpcParseResult> read = Read(stream, null, NewOptions(pool, ingest: DurationOnly, time: time), new StubParseStep());
        time.Advance(TimeSpan.FromSeconds(30));

        Assert.IsTrue(read.IsCompleted, "the read finished inside the timer callback");
        Assert.AreEqual(RpcParseStatus.PayloadTimeout, (await Complete(read)).Status);
        Assert.AreEqual(0, pool.OutstandingBytes);
        Assert.AreEqual(1, pool.EnvelopeStates.Count);
    }
}
