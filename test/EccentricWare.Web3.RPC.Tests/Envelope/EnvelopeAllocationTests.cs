using System.Buffers;
using EccentricWare.Web3.RPC.Buffers;
using EccentricWare.Web3.RPC.Fields;
using EccentricWare.Web3.RPC.Writing;
using static EccentricWare.Web3.RPC.Tests.Envelope.EnvelopeTestKit;

namespace EccentricWare.Web3.RPC.Tests.Envelope;

/// <summary>
/// Steady-state allocations of the envelope lifecycle (§5.7, §20 DR3): zero while live envelopes stay within the state
/// pool's capacity. Measured on the current thread after warm-up; the class runs alone.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class EnvelopeAllocationTests
{
    private static readonly byte[] Large = new byte[RpcArena.DedicatedThreshold + 1];

    [TestMethod]
    public void SingleMessageCycle_AllocatesNothingAfterWarmUp()
    {
        // A private byte pool: ArrayPool<byte>.Shared trims after collections that other tests trigger.
        RpcBufferPool pool = NewPool(smallPool: ArrayPool<byte>.Create(), capacity: 4);
        using PooledBufferWriter writer = new(NewPool());
        SingleCycle(pool, writer, 100);

        long allocated = Measure(() => SingleCycle(pool, writer, 10_000));

        Assert.AreEqual(0, allocated);
        Assert.AreEqual(0, pool.OutstandingBytes);
    }

    [TestMethod]
    public void BatchCycleWithSpilledTablesAndArena_AllocatesNothingAfterWarmUp()
    {
        RpcBufferPool pool = NewPool(smallPool: ArrayPool<byte>.Create(), capacity: 4);
        BatchCycle(pool, 50);

        long allocated = Measure(() => BatchCycle(pool, 2000));

        Assert.AreEqual(0, allocated);
        Assert.AreEqual(0, pool.OutstandingBytes);
    }

    [TestMethod]
    public void LiveEnvelopesAtPoolCapacity_AllocateNothingAfterWarmUp()
    {
        const int Capacity = 16;
        RpcBufferPool pool = NewPool(smallPool: ArrayPool<byte>.Create(), capacity: Capacity);
        RpcEnvelope[] live = new RpcEnvelope[Capacity];
        HoldAndRelease(pool, live, 20);

        long allocated = Measure(() => HoldAndRelease(pool, live, 1000));

        Assert.AreEqual(0, allocated);
        Assert.AreEqual(Capacity, pool.EnvelopeStates.Count);
    }

    [TestMethod]
    public void LiveEnvelopesBeyondPoolCapacity_AllocateAtMostOneStatePerExcessEnvelope()
    {
        const int Capacity = 4;
        const int Excess = 3;
        RpcBufferPool pool = NewPool(smallPool: ArrayPool<byte>.Create(), capacity: Capacity);
        RpcEnvelope[] live = new RpcEnvelope[Capacity + Excess];
        HoldAndRelease(pool, live, 20);
        long oneState = MeasureOneStateAllocation();

        long before = GC.GetAllocatedBytesForCurrentThread();
        HoldAndRelease(pool, live, 1);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.IsGreaterThan(0, allocated, "the excess envelopes need new states");
        Assert.IsLessThanOrEqualTo(Excess * oneState, allocated);
        Assert.AreEqual(0, pool.OutstandingBytes);
    }

    private static long MeasureOneStateAllocation()
    {
        RpcBufferPool empty = NewPool(capacity: 1);
        _ = empty.EnvelopeStates;
        EnvelopeState state;
        long before = GC.GetAllocatedBytesForCurrentThread();
        state = EnvelopeState.Rent(empty, RpcDirection.ClientToServer, Context, DefaultMaxArenaBytes);
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        state.CreateEnvelope().Dispose();
        return bytes;
    }

    /// <summary>
    /// The smallest of three measurements. A steady-state allocation repeats on every attempt; a one-off runtime
    /// allocation on the test thread (seen about once in ten full-suite runs, a few KB) does not.
    /// shortcut: the minimum of N rounds can hide an intermittent allocation, assert every round once allocation
    /// measurement is isolated from other threads (§17.2).
    /// </summary>
    private static long Measure(Action action)
    {
        long least = long.MaxValue;
        for (int attempt = 0; attempt < 3 && least != 0; attempt++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            action();
            least = Math.Min(least, GC.GetAllocatedBytesForCurrentThread() - before);
        }

        return least;
    }

    private static void SingleCycle(RpcBufferPool pool, PooledBufferWriter writer, int iterations)
    {
        for (int i = 0; i < iterations; i++)
        {
            RpcEnvelope envelope = CreateSingle(pool);
            long checksum = envelope[0].FieldCount + envelope.Count + (long)envelope.Status;
            checksum += envelope.TryGetIdInt64(0, out long id) ? id : 0;
            checksum += envelope.TryGetField(0, ToField, out RpcField field) ? field.Range.Length : 0;
            checksum += envelope.TryGetParam(0, 1, out RpcField param) ? param.Range.Length : 0;
            checksum += envelope.GetMethodName(0).Length + envelope.GetIdToken(0).Length + envelope.GetFields(0).Length;
            checksum += envelope.GetMessageError(0).Offset;
            writer.Reset();
            if (envelope.CopyTo(envelope[0].MethodRange, writer) != RpcWriteStatus.Success || checksum == 0)
            {
                throw new InvalidOperationException("Unexpected result.");
            }

            envelope.Dispose();
        }
    }

    private static void BatchCycle(RpcBufferPool pool, int iterations)
    {
        for (int i = 0; i < iterations; i++)
        {
            EnvelopeState state = Rent(pool, SinglePayload);
            for (int m = 0; m < 3; m++)
            {
                int start = state.FieldCount;
                for (int f = 0; f < 30; f++)
                {
                    state.AddField(Field(ToField, new JsonRange(f, 1), (byte)f));
                }

                state.AddMessage(Message(fieldStart: start, fieldCount: 30));
                state.SetMessageErrorOffset(m, m);
            }

            for (int f = 0; f < 6; f++)
            {
                _ = state.AddFact(RpcFact.FromUInt64((ulong)f));
            }

            if (state.Arena.Append("unescaped"u8, out JsonRange small) != RpcMessageStatus.Success
                || state.Arena.Append(Large, out _) != RpcMessageStatus.Success)
            {
                throw new InvalidOperationException("Arena refused.");
            }

            RpcEnvelope envelope = state.CreateEnvelope();
            if (envelope.Count != 3 || envelope.Slice(small).Length != 9 || !envelope.TryGetParam(2, 29, out _))
            {
                throw new InvalidOperationException("Unexpected result.");
            }

            envelope.Dispose();
        }
    }

    private static void HoldAndRelease(RpcBufferPool pool, RpcEnvelope[] live, int iterations)
    {
        for (int i = 0; i < iterations; i++)
        {
            for (int j = 0; j < live.Length; j++)
            {
                live[j] = CreateSingle(pool);
            }

            for (int j = 0; j < live.Length; j++)
            {
                live[j].Dispose();
            }
        }
    }
}
