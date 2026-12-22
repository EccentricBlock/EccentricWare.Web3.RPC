using System.Runtime.CompilerServices;
using EccentricWare.Web3.RPC.Buffers;
using EccentricWare.Web3.RPC.Tests.Buffers;
using static EccentricWare.Web3.RPC.Tests.Envelope.EnvelopeTestKit;

namespace EccentricWare.Web3.RPC.Tests.Envelope;

/// <summary>The finaliser of a leaked envelope state (§5.3 "Not disposing"). The class runs alone because it forces collections.</summary>
[TestClass]
[DoNotParallelize]
public sealed class EnvelopeGcTests
{
    [TestMethod]
    public void LeakedEnvelope_FinaliserReturnsItsBuffersAndBudget()
    {
        RecordingArrayPool<byte> recording = new();
        RpcBufferPool pool = NewPool(smallPool: recording, budget: 1 << 20, capacity: 4);

        WeakReference leaked = Leak(pool);
        Assert.IsGreaterThan(0, pool.OutstandingBytes, "the leak holds a payload and an arena chunk");

        CollectUntil(() => pool.OutstandingBytes == 0);

        Assert.AreEqual(0, pool.OutstandingBytes);
        Assert.HasCount(2, recording.Returns, "payload and arena chunk, once each");
        foreach ((byte[] _, byte[] snapshot) in recording.Returns)
        {
            BufferAssert.All(snapshot, RpcBufferPool.PoisonByte);
        }

        Assert.AreEqual(0, pool.EnvelopeStates.Count, "a finalised state is not put back in the pool");
        Assert.AreEqual(1, Interlocked.Read(ref pool.FinalisedEnvelopeStates));
        CollectUntil(() => !leaked.IsAlive);
        Assert.IsFalse(leaked.IsAlive, "the finaliser does not resurrect the state");
    }

    [TestMethod]
    public void ManyLeakedEnvelopes_DoNotExhaustTheBudgetForGood()
    {
        // Each leak holds a 128-byte payload and a 4 KiB arena chunk. The budget fits exactly 50, so without the
        // finaliser the next rent would be refused for good.
        RpcBufferPool pool = NewPool(budget: 50L * (128 + 4096), capacity: 4);
        for (int i = 0; i < 50; i++)
        {
            _ = Leak(pool);
        }

        CollectUntil(() => pool.OutstandingBytes == 0);

        Assert.AreEqual(0, pool.OutstandingBytes);
        RpcEnvelope fresh = CreateSingle(pool);
        Assert.AreEqual(1, fresh.Count);
        fresh.Dispose();
    }

    [TestMethod]
    public void PooledState_SurvivesCollectionAndIsReused()
    {
        RpcBufferPool pool = NewPool(capacity: 2);
        WeakReference pooled = DisposeOne(pool);

        CollectUntil(() => false, attempts: 3);

        Assert.IsTrue(pooled.IsAlive, "the pool keeps its states reachable, so their finaliser never runs");
        EnvelopeState reused = PopulateSingle(pool);
        Assert.AreSame(pooled.Target, reused);
        using RpcEnvelope envelope = reused.CreateEnvelope();
        Assert.IsTrue(envelope.GetMethodName(0).SequenceEqual("eth_call"u8));
    }

    [TestMethod]
    public void DroppedState_IsCollectedWithoutReleasingAnythingTwice()
    {
        TrackingArrayPool tracking = new();
        RpcBufferPool pool = NewPool(smallPool: tracking, capacity: 1);
        WeakReference dropped = DisposeTwoKeepOne(pool);

        CollectUntil(() => !dropped.IsAlive);

        Assert.IsFalse(dropped.IsAlive);
        Assert.AreEqual(0, Interlocked.Read(ref pool.FinalisedEnvelopeStates), "a dropped state suppresses its finaliser");
        Assert.AreEqual(0, tracking.Violations, "no array was returned twice");
        Assert.AreEqual(tracking.Rents, tracking.Returns);
        Assert.AreEqual(0, pool.OutstandingBytes);
    }

    [TestMethod]
    public void PoolThatThrowsDuringDispose_PropagatesAndTheFinaliserReleasesTheRest()
    {
        RecordingArrayPool<byte> recording = new();
        RpcBufferPool pool = NewPool(smallPool: recording, capacity: 4);
        WeakReference abandoned = DisposeWithThrowingReturn(pool, recording);

        Assert.AreEqual(0, pool.EnvelopeStates.Count, "a state whose release failed is not pooled");
        Assert.HasCount(2, recording.Returns, "the payload threw, and the arena chunk was still handed back");
        Assert.AreEqual(0, pool.OutstandingBytes, "every charge is released despite the throws");

        CollectUntil(() => !abandoned.IsAlive);

        Assert.AreEqual(0, pool.OutstandingBytes);
        Assert.HasCount(2, recording.Returns, "the finaliser found nothing left to return");
        Assert.AreEqual(1, recording.ReturnCountFor(recording.Returns[0].Array));
        Assert.AreEqual(1, recording.ReturnCountFor(recording.Returns[1].Array));
        // The failed release still claimed the lease and handed every buffer back, so the finaliser finds the lease
        // released and does nothing (§5.3): no buffer is returned twice and nothing is counted as a leak.
        Assert.AreEqual(0, Interlocked.Read(ref pool.FinalisedEnvelopeStates), "the finaliser of a released lease does nothing");
        Assert.AreEqual(0, pool.RetainedTableBytes, "the abandoned state's kept tables went back with their charge");
    }

    [TestMethod]
    public void PoolThatAlwaysThrows_StrandsNoBudgetAndReturnsEachBufferOnce()
    {
        // Several arena chunks plus the payload, against a pool whose Return throws every time, even in the finaliser.
        RecordingArrayPool<byte> recording = new() { ReturnFailure = new InvalidOperationException("pool failure") };
        RpcBufferPool pool = NewPool(smallPool: recording, capacity: 4);
        WeakReference abandoned = DisposeAllChunksWithThrowingPool(pool, recording);

        Assert.AreEqual(0, pool.OutstandingBytes, "no chunk is stranded behind the first throw");
        int returned = recording.Returns.Count;
        Assert.AreEqual(recording.RentCount, returned, "every rented buffer was handed back");

        CollectUntil(() => !abandoned.IsAlive);

        Assert.AreEqual(0, pool.OutstandingBytes);
        Assert.HasCount(returned, recording.Returns, "nothing is handed back twice");
        foreach ((byte[] array, byte[] _) in recording.Returns)
        {
            Assert.AreEqual(1, recording.ReturnCountFor(array));
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference DisposeWithThrowingReturn(RpcBufferPool pool, RecordingArrayPool<byte> recording)
    {
        EnvelopeState state = PopulateSingle(pool);
        if (state.Arena.Append("unescaped"u8, out _) != RpcMessageStatus.Success)
        {
            throw new InvalidOperationException("Arena refused.");
        }

        RpcEnvelope envelope = state.CreateEnvelope();
        recording.ReturnFailure = new InvalidOperationException("pool failure");
        Assert.ThrowsExactly<InvalidOperationException>(() => envelope.Dispose());
        recording.ReturnFailure = null;
        Assert.IsFalse(envelope.IsValid, "the generation moved on before the release failed");
        envelope.Dispose();
        return References(state);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference DisposeAllChunksWithThrowingPool(RpcBufferPool pool, RecordingArrayPool<byte> recording)
    {
        EnvelopeState state = PopulateSingle(pool);
        for (int i = 0; i < 4; i++)
        {
            if (state.Arena.Append(new byte[3000], out _) != RpcMessageStatus.Success)
            {
                throw new InvalidOperationException("Arena refused.");
            }
        }

        Assert.IsGreaterThan(2, recording.RentCount, "the payload and more than one arena chunk");
        RpcEnvelope envelope = state.CreateEnvelope();
        Assert.ThrowsExactly<InvalidOperationException>(() => envelope.Dispose());
        return new WeakReference(state, trackResurrection: true);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference Leak(RpcBufferPool pool)
    {
        EnvelopeState state = PopulateSingle(pool);
        if (state.Arena.Append("unescaped"u8, out _) != RpcMessageStatus.Success)
        {
            throw new InvalidOperationException("Arena refused.");
        }

        RpcEnvelope envelope = state.CreateEnvelope();
        _ = envelope.Count;
        return References(state);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference DisposeOne(RpcBufferPool pool)
    {
        EnvelopeState state = PopulateSingle(pool);
        state.CreateEnvelope().Dispose();
        return new WeakReference(state, trackResurrection: true);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference DisposeTwoKeepOne(RpcBufferPool pool)
    {
        EnvelopeState first = PopulateSingle(pool);
        EnvelopeState second = PopulateSingle(pool);
        first.CreateEnvelope().Dispose();
        second.CreateEnvelope().Dispose();
        return References(second);
    }

    private static WeakReference References(EnvelopeState state) => new(state, trackResurrection: true);

    private static void CollectUntil(Func<bool> done, int attempts = 10)
    {
        for (int i = 0; i < attempts && !done(); i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }
    }
}
