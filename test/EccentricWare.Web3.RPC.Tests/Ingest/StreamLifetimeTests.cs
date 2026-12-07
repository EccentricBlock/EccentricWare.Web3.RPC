using EccentricWare.Web3.RPC.Buffers;
using EccentricWare.Web3.RPC.Ingest;
using static EccentricWare.Web3.RPC.Tests.Ingest.IngestTestKit;

namespace EccentricWare.Web3.RPC.Tests.Ingest;

/// <summary>
/// The value-task source's lifetime (§5.7) and the ChainDall leak regression: every failure, on the asynchronous
/// path, returns every rented array and its state.
/// </summary>
[TestClass]
public sealed class StreamLifetimeTests
{
    public enum Failure
    {
        TooLarge,
        TooLong,
        Truncated,
        Empty,
        Aborted,
        Timeout,
        BudgetDuringGrowth,
        CallerCancelled,
        ParseStepThrows,
        StreamThrowsOther,
    }

    [TestMethod]
    public async Task AsyncFailure_ReturnsTheStateToThePoolOnlyInGetResult()
    {
        RpcBufferPool pool = NewPool(capacity: 1);
        ScriptedStream stream = new(Body(10)) { StallAt = 1, IgnoreCancellation = true };

        ValueTask<RpcParseResult> read = Read(stream, null, NewOptions(pool), new StubParseStep());
        Assert.IsFalse(read.IsCompleted);
        Assert.AreEqual(0, pool.EnvelopeStates.Count);

        stream.Held!.SetException(new IOException("reset"));
        await WaitUntil(() => read.IsCompleted);
        Assert.AreEqual(0, pool.EnvelopeStates.Count, "completed but not consumed: the state still backs the caller's value task");
        Assert.AreEqual(0, pool.OutstandingBytes, "the buffer went back when the read ended");

        RpcParseResult result = await read;
        Assert.AreEqual(RpcParseStatus.PayloadAborted, result.Status);
        Assert.AreEqual(1, pool.EnvelopeStates.Count, "GetResult returned the state");
    }

    [TestMethod]
    public async Task AsyncSuccess_TheEnvelopeOwnsTheState()
    {
        RpcBufferPool pool = NewPool(capacity: 1);
        ScriptedStream stream = new(Body(500), chunk: 100, yieldEachRead: true);

        RpcParseResult result = await Complete(Read(stream, null, NewOptions(pool), new StubParseStep()));

        Assert.IsTrue(result.IsPayloadSuccess);
        Assert.AreEqual(0, pool.EnvelopeStates.Count);
        result.Envelope.Dispose();
        Assert.AreEqual(1, pool.EnvelopeStates.Count);
        Assert.AreEqual(0, pool.OutstandingBytes);
    }

    [TestMethod]
    public async Task GetResult_BeforeCompletion_ThrowsAndRecyclesNothing()
    {
        RpcBufferPool pool = NewPool(capacity: 1);
        ScriptedStream stream = new(Body(10)) { StallAt = 1, IgnoreCancellation = true };
        ValueTask<RpcParseResult> read = Read(stream, null, NewOptions(pool), new StubParseStep());

        Assert.ThrowsExactly<InvalidOperationException>(() => GetResultNow(read));
        Assert.AreEqual(0, pool.EnvelopeStates.Count);

        stream.Held!.SetResult(0);
        RpcParseResult result = await Complete(read);
        Assert.AreEqual(RpcParseStatus.Success, result.Status);
        result.Envelope.Dispose();
    }

    [TestMethod]
    public async Task StaleValueTask_AfterTheStateIsReused_Throws()
    {
        RpcBufferPool pool = NewPool(capacity: 1);
        RpcOptions options = NewOptions(pool);
        ScriptedStream failing = new(Body(10), yieldEachRead: true) { Fail = i => i == 1 ? new IOException("reset") : null, FailSynchronously = false };
        ValueTask<RpcParseResult> first = Read(failing, null, options, new StubParseStep());
        Assert.AreEqual(RpcParseStatus.PayloadAborted, (await Complete(first)).Status);

        ScriptedStream stalled = new(Body(10)) { StallAt = 1, IgnoreCancellation = true };
        ValueTask<RpcParseResult> second = Read(stalled, null, options, new StubParseStep());

        Assert.ThrowsExactly<InvalidOperationException>(() => GetResultNow(first), "the reused state has a new version");
        stalled.Held!.SetResult(0);
        RpcParseResult result = await Complete(second);
        Assert.AreEqual(RpcParseStatus.Success, result.Status);
        result.Envelope.Dispose();
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ParseStepException_ReachesTheCaller_AndReleasesThePayload(bool yieldEachRead)
    {
        RecordingArrayPool<byte> small = new(recordRents: true);
        RpcBufferPool pool = NewPool(small, capacity: 1);
        StubParseStep step = new() { ParseFailure = new InvalidOperationException("walk bug") };

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () => await Complete(Read(new ScriptedStream(Body(100), 30, yieldEachRead), null, NewOptions(pool), step)));

        small.AssertEveryArrayReturnedOnce();
        Assert.AreEqual(0, pool.OutstandingBytes);
        Assert.AreEqual(1, pool.EnvelopeStates.Count);
    }

    [TestMethod]
    public async Task SuppliedPoolThatThrowsOnReturn_ReachesTheCaller_AndSettlesTheBudget()
    {
        RecordingArrayPool<byte> small = new() { ReturnFailure = new InvalidOperationException("pool bug") };
        RpcBufferPool pool = NewPool(small, capacity: 1);

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () => await Complete(Read(new ScriptedStream(Body(6000)), null, NewOptions(pool, 5000), new StubParseStep())));

        Assert.AreEqual(0, pool.OutstandingBytes);
        Assert.AreEqual(1, pool.EnvelopeStates.Count);
    }

    [TestMethod]
    [DataRow(Failure.TooLarge, RpcParseStatus.PayloadTooLarge)]
    [DataRow(Failure.TooLong, RpcParseStatus.PayloadTooLong)]
    [DataRow(Failure.Truncated, RpcParseStatus.PayloadTruncated)]
    [DataRow(Failure.Empty, RpcParseStatus.PayloadEmpty)]
    [DataRow(Failure.Aborted, RpcParseStatus.PayloadAborted)]
    [DataRow(Failure.Timeout, RpcParseStatus.PayloadTimeout)]
    [DataRow(Failure.BudgetDuringGrowth, RpcParseStatus.ResourceExhausted)]
    [DataRow(Failure.CallerCancelled, null, typeof(OperationCanceledException))]
    [DataRow(Failure.ParseStepThrows, null, typeof(InvalidOperationException))]
    [DataRow(Failure.StreamThrowsOther, null, typeof(NotSupportedException))]
    public async Task EveryFailure_ReturnsEveryRentedArray(Failure failure, RpcParseStatus? expected, Type? exceptionType = null)
    {
        // ChainDall leak regression: the old reader leaked its rented array on failure paths.
        RecordingArrayPool<byte> small = new(recordRents: true);
        RpcBufferPool pool = NewPool(small, budget: failure == Failure.BudgetDuringGrowth ? 100_000 : long.MaxValue, capacity: 1);
        FakeTimeProvider time = new();
        RpcOptions options = NewOptions(pool, maxPayloadBytes: 200_000, time: time);
        using CancellationTokenSource caller = new();
        StubParseStep step = new() { ParseFailure = failure == Failure.ParseStepThrows ? new InvalidOperationException("walk bug") : null };
        int length = failure switch
        {
            Failure.TooLarge => 300_000,
            Failure.TooLong => 100_001,
            Failure.Truncated => 99_999,
            Failure.Empty => 0,
            _ => 100_000,
        };
        long? declared = failure is Failure.TooLong or Failure.Truncated ? 100_000 : null;
        ScriptedStream stream = new(Body(length), chunk: 9000, yieldEachRead: true)
        {
            FailSynchronously = false,
            Fail = i => (failure, i) switch
            {
                (Failure.Aborted, 6) => new IOException("reset"),
                (Failure.StreamThrowsOther, 6) => new NotSupportedException("bug"),
                _ => null,
            },
            StallAt = failure is Failure.Timeout or Failure.CallerCancelled ? 6 : -1,
        };

        ValueTask<RpcParseResult> read = Read(stream, declared, options, step, caller.Token);
        if (failure == Failure.Timeout)
        {
            await WaitUntil(() => stream.Held is not null);
            time.Advance(TimeSpan.FromSeconds(30));
        }
        else if (failure == Failure.CallerCancelled)
        {
            await WaitUntil(() => stream.Held is not null);
            await caller.CancelAsync();
        }

        if (expected is RpcParseStatus status)
        {
            RpcParseResult result = await Complete(read);
            Assert.AreEqual(status, result.Status);
            Assert.AreEqual(default, result.Envelope);
            Assert.AreEqual(1, step.FailureCount);
        }
        else
        {
            Exception thrown = await Assert.ThrowsAsync<Exception>(async () => await Complete(read));
            Assert.AreEqual(exceptionType, thrown.GetType());
        }

        Assert.IsGreaterThan(failure == Failure.Empty ? 0 : 1, small.Rented.Count, "the scenario must reach the growth path (Empty rents one buffer)");
        small.AssertEveryArrayReturnedOnce();
        Assert.AreEqual(0, pool.OutstandingBytes);
        Assert.AreEqual(1, pool.EnvelopeStates.Count, "the state went back to the pool");
    }

    [TestMethod]
    public async Task SuppliedPoolThatThrowsOnRent_FaultsTheValueTask_AndReleasesTheState()
    {
        // The exception reaches the awaiting caller, not ReadAsync's own frame, and nothing stays armed.
        FakeTimeProvider time = new();
        RecordingArrayPool<byte> small = new() { RentFailure = new InvalidOperationException("pool bug") };
        RpcBufferPool pool = NewPool(small, capacity: 1);
        ScriptedStream stream = new(Body(10));

        ValueTask<RpcParseResult> read = Read(stream, null, NewOptions(pool, time: time), new StubParseStep());

        Assert.IsTrue(read.IsFaulted);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () => await Complete(read));
        Assert.AreEqual(0, stream.Reads);
        Assert.AreEqual(0, pool.OutstandingBytes);
        Assert.AreEqual(1, pool.EnvelopeStates.Count);
        small.RentFailure = null;
        RpcParseResult next = await Complete(Read(new ScriptedStream(Body(10)), null, NewOptions(pool, time: time), new StubParseStep()));
        Assert.AreEqual(RpcParseStatus.Success, next.Status, "the state is reusable");
        next.Envelope.Dispose();
    }

    [TestMethod]
    public async Task ClockThatThrowsOnCreateTimer_FaultsTheValueTask_AndReleasesTheState()
    {
        FakeTimeProvider time = new() { CreateTimerFailure = new InvalidOperationException("clock bug") };
        RpcBufferPool pool = NewPool(capacity: 1);
        using CancellationTokenSource caller = new();

        ValueTask<RpcParseResult> read = Read(new ScriptedStream(Body(10)), null, NewOptions(pool, time: time), new StubParseStep(), caller.Token);

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () => await Complete(read));
        Assert.AreEqual(0, pool.OutstandingBytes);
        Assert.AreEqual(1, pool.EnvelopeStates.Count);
        time.CreateTimerFailure = null;
        RpcParseResult next = await Complete(Read(new ScriptedStream(Body(10)), null, NewOptions(pool, time: time), new StubParseStep(), caller.Token));
        Assert.AreEqual(RpcParseStatus.Success, next.Status);
        next.Envelope.Dispose();
    }

    [TestMethod]
    [DataRow(typeof(InvalidOperationException))]
    [DataRow(typeof(IOException), DisplayName = "an IOException from the clock is not PayloadAborted")]
    [DataRow(typeof(OperationCanceledException), DisplayName = "an OCE from the clock is not a timeout or caller cancellation")]
    public async Task ClockWhoseTimerChangeThrows_FaultsTheValueTask_AndReleasesEverything(Type exceptionType)
    {
        // Change throws when arming and again when disarming; the first fault reaches the caller, and the state is released.
        FakeTimeProvider time = new();
        RecordingArrayPool<byte> small = new(recordRents: true);
        RpcBufferPool pool = NewPool(small, capacity: 1);
        RpcOptions options = NewOptions(pool, time: time);
        StubParseStep step = new();
        Exception first = (Exception)Activator.CreateInstance(exceptionType, "arm")!;
        time.ChangeFailure = first;

        ValueTask<RpcParseResult> read = Read(new ScriptedStream(Body(10)), null, options, step);

        Assert.IsTrue(read.IsCompleted, "the fault completes the read; nothing is left pending");
        Exception thrown = await Assert.ThrowsAsync<Exception>(async () => await Complete(read));
        Assert.AreSame(first, thrown, "the clock's own exception, unmapped and surfaced once");
        Assert.AreEqual(0, step.FailureCount, "a component fault is not an ingest failure");
        await AssertReleasedAndReusable(time, small, pool, options, () => time.ChangeFailure = null);
    }

    [TestMethod]
    public async Task ClockWhoseTimerChangeThrowsOnlyWhenDisarming_FaultsTheValueTask_AndReleasesEverything()
    {
        FakeTimeProvider time = new();
        RecordingArrayPool<byte> small = new(recordRents: true);
        RpcBufferPool pool = NewPool(small, capacity: 1);
        RpcOptions options = NewOptions(pool, time: time);
        InvalidOperationException disarm = new("disarm");
        ScriptedStream stream = new(Body(10)) { BeforeRead = i => time.ChangeFailure = i == 1 ? disarm : null };

        ValueTask<RpcParseResult> read = Read(stream, null, options, new StubParseStep());

        Assert.AreSame(disarm, await Assert.ThrowsAsync<Exception>(async () => await Complete(read)), "a body that read cleanly still fails when the clock faults");
        await AssertReleasedAndReusable(time, small, pool, options, () => time.ChangeFailure = null);
    }

    [TestMethod]
    [DataRow(typeof(InvalidOperationException))]
    [DataRow(typeof(OperationCanceledException))]
    public async Task ClockWhoseGetTimestampThrows_FaultsTheValueTask_AndReleasesEverything(Type exceptionType)
    {
        FakeTimeProvider time = new();
        RecordingArrayPool<byte> small = new(recordRents: true);
        RpcBufferPool pool = NewPool(small, capacity: 1);
        RpcOptions options = NewOptions(pool, time: time);
        Exception failure = (Exception)Activator.CreateInstance(exceptionType, "clock")!;
        time.TimestampFailure = failure;
        ScriptedStream stream = new(Body(10));

        ValueTask<RpcParseResult> read = Read(stream, null, options, new StubParseStep());

        Assert.IsTrue(read.IsCompleted);
        Assert.AreSame(failure, await Assert.ThrowsAsync<Exception>(async () => await Complete(read)));
        Assert.AreEqual(0, stream.Reads);
        await AssertReleasedAndReusable(time, small, pool, options, () => time.TimestampFailure = null);
    }

    [TestMethod]
    public async Task SuppliedPoolThatThrowsIOExceptionOnRent_PropagatesIt_NotPayloadAborted()
    {
        RecordingArrayPool<byte> small = new() { RentFailure = new IOException("pool bug") };
        RpcBufferPool pool = NewPool(small, capacity: 1);

        await Assert.ThrowsExactlyAsync<IOException>(async () => await Complete(Read(new ScriptedStream(Body(10)), null, NewOptions(pool), new StubParseStep())));

        Assert.AreEqual(0, pool.OutstandingBytes);
        Assert.AreEqual(1, pool.EnvelopeStates.Count);
    }

    [TestMethod]
    public async Task DroppedState_WhoseTimerDisposeThrows_DoesNotFailTheEnvelopeDispose()
    {
        FakeTimeProvider time = new();
        RpcBufferPool pool = NewPool(capacity: 1);
        RpcOptions options = NewOptions(pool, time: time);
        ScriptedStream first = new(Body(10)) { StallAt = 1, IgnoreCancellation = true };
        ScriptedStream second = new(Body(10)) { StallAt = 1, IgnoreCancellation = true };
        ValueTask<RpcParseResult> a = Read(first, null, options, new StubParseStep());
        ValueTask<RpcParseResult> b = Read(second, null, options, new StubParseStep());
        first.Held!.SetResult(0);
        second.Held!.SetResult(0);
        RpcEnvelope kept = (await Complete(a)).Envelope;
        RpcEnvelope dropped = (await Complete(b)).Envelope;
        kept.Dispose();
        time.DisposeFailure = new InvalidOperationException("timer dispose");

        dropped.Dispose();

        Assert.IsFalse(dropped.IsValid);
        Assert.AreEqual(1, pool.EnvelopeStates.Count);
        Assert.AreEqual(1, time.LiveTimers);
    }

    private static async Task AssertReleasedAndReusable(FakeTimeProvider time, RecordingArrayPool<byte> small, RpcBufferPool pool, RpcOptions options, Action heal)
    {
        small.AssertEveryArrayReturnedOnce();
        Assert.AreEqual(0, pool.OutstandingBytes);
        Assert.AreEqual(1, pool.EnvelopeStates.Count, "the state was recycled");

        heal();
        ScriptedStream stalled = new(Body(10)) { StallAt = 1 };
        ValueTask<RpcParseResult> next = Read(stalled, null, options, new StubParseStep());
        Assert.AreEqual(0, pool.EnvelopeStates.Count, "the next read reuses the recycled state");
        Assert.IsFalse(stalled.LastToken.IsCancellationRequested, "no stale flag or cancelled source leaks into the next read");
        time.Advance(TimeSpan.FromSeconds(30));
        Assert.AreEqual(RpcParseStatus.PayloadTimeout, (await Complete(next)).Status, "the next read has a working deadline");
        Assert.AreEqual(1, pool.EnvelopeStates.Count);
        Assert.AreEqual(0, pool.OutstandingBytes);
    }

    [TestMethod]
    public async Task DroppedState_DisposesItsTimer()
    {
        FakeTimeProvider time = new();
        RpcBufferPool pool = NewPool(capacity: 1);
        RpcOptions options = NewOptions(pool, time: time);
        ScriptedStream first = new(Body(10)) { StallAt = 1, IgnoreCancellation = true };
        ScriptedStream second = new(Body(10)) { StallAt = 1, IgnoreCancellation = true };
        ValueTask<RpcParseResult> a = Read(first, null, options, new StubParseStep());
        ValueTask<RpcParseResult> b = Read(second, null, options, new StubParseStep());
        Assert.AreEqual(2, time.LiveTimers);

        first.Held!.SetResult(0);
        second.Held!.SetResult(0);
        (await Complete(a)).Envelope.Dispose();
        (await Complete(b)).Envelope.Dispose();

        Assert.AreEqual(1, pool.EnvelopeStates.Count, "the pool keeps one state and drops the other");
        Assert.AreEqual(1, time.LiveTimers, "the dropped state's timer is disposed");
    }

    private static RpcParseResult GetResultNow(ValueTask<RpcParseResult> read) => read.Result;

    private static async Task WaitUntil(Func<bool> condition)
    {
        DateTime deadline = DateTime.UtcNow + HangTimeout;
        while (!condition())
        {
            Assert.IsLessThan(deadline, DateTime.UtcNow, "timed out waiting");
            await Task.Delay(1);
        }
    }
}
