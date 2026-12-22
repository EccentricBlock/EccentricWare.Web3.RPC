using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using EccentricWare.Web3.RPC.Buffers;
using EccentricWare.Web3.RPC.Fields;
using static EccentricWare.Web3.RPC.Tests.Envelope.EnvelopeTestKit;

namespace EccentricWare.Web3.RPC.Tests.Envelope;

/// <summary>
/// Concurrent disposal and stale-handle reads against recycled state (§5.3). The class runs alone for the full core
/// count, and every wait has a timeout so a regression fails instead of hanging.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class EnvelopeConcurrencyTests
{
    private static readonly TimeSpan BarrierTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(90);

    [TestMethod]
    public void ConcurrentDispose_8ThreadsBy100kIterations_ReturnsEachBufferOnceAndBudgetEndsAtZero()
    {
        const int Threads = 8;
        const int Rounds = 100;
        const int PerRound = 1000;
        TrackingArrayPool tracking = new();
        RpcBufferPool pool = new(poisonReturnedBuffers: true, smallPool: tracking, envelopeStateCapacity: PerRound);
        RpcEnvelope[] batch = new RpcEnvelope[PerRound];
        int round = 0;

        void Fill()
        {
            for (int i = 0; i < PerRound; i++)
            {
                EnvelopeState state = Rent(pool, SinglePayload);
                if (state.Arena.Append("unescaped"u8, out _) != RpcMessageStatus.Success)
                {
                    throw new InvalidOperationException("Arena refused.");
                }

                state.AddMessage(Message());
                batch[i] = state.CreateEnvelope();
            }
        }

        Fill();
        using Barrier barrier = new(Threads, _ =>
        {
            if (++round < Rounds)
            {
                Fill();
            }
        });

        // Every thread disposes every envelope of a round in the same order, so all eight race on the same handle.
        RunOnThreads(Threads, _ =>
        {
            for (int r = 0; r < Rounds; r++)
            {
                for (int i = 0; i < PerRound; i++)
                {
                    batch[i].Dispose();
                }

                if (!barrier.SignalAndWait(BarrierTimeout))
                {
                    throw new TimeoutException("Barrier timed out.");
                }
            }
        });

        Assert.AreEqual(Rounds, round);
        Assert.AreEqual(2L * Rounds * PerRound, tracking.Rents, "a payload and an arena chunk per envelope");
        Assert.AreEqual(tracking.Rents, tracking.Returns, "every rent is returned");
        Assert.AreEqual(0, tracking.Violations, "no array was returned twice or handed out while outstanding");
        Assert.AreEqual(0, tracking.Outstanding);
        Assert.AreEqual(0, pool.OutstandingBytes);
        AssertStatePoolHoldsDistinctStates(pool);
    }

    [TestMethod]
    public void RecycleStress_StaleHandlesNeverReturnDataFromARecycledState()
    {
        // Capacity 1: the writer gets the same state back on every iteration, so readers holding the previous handle
        // race directly against its re-population. Every value a reader gets back must belong to its own marker.
        // A fixed number of recycles, so the coverage does not depend on the machine's speed. The time limit is only a
        // safety bound (about 0.7 s is typical in Release), and reaching it fails the test rather than cutting it short.
        const int Markers = 400_000;
        TimeSpan safetyBound = TimeSpan.FromSeconds(60);
        RpcBufferPool pool = new(poisonReturnedBuffers: true, smallPool: ArrayPool<byte>.Create(), envelopeStateCapacity: 1);
        int readers = Math.Max(3, Environment.ProcessorCount - 1);
        Holder? current = null;
        bool stop = false;
        int written = 0;
        long reads = 0;
        long stale = 0;
        long violations = 0;
        string? firstViolation = null;

        Thread writer = new(() =>
        {
            Stopwatch clock = Stopwatch.StartNew();
            Random random = new(17);
            for (int marker = 1; marker <= Markers && clock.Elapsed < safetyBound; marker++)
            {
                RpcEnvelope envelope = Populate(pool, marker);
                Volatile.Write(ref current, new Holder(envelope, marker));
                Thread.SpinWait(random.Next(40));
                envelope.Dispose();
                written = marker;
            }

            Volatile.Write(ref stop, true);
        });

        Thread[] readerThreads = new Thread[readers];
        for (int t = 0; t < readers; t++)
        {
            readerThreads[t] = new Thread(() =>
            {
                ArrayBufferWriter<byte> copy = new(256);
                while (!Volatile.Read(ref stop))
                {
                    Holder? holder = Volatile.Read(ref current);
                    if (holder is null)
                    {
                        continue;
                    }

                    try
                    {
                        string? problem = Check(holder, copy);
                        Interlocked.Increment(ref reads);
                        if (problem is not null && Interlocked.Increment(ref violations) == 1)
                        {
                            Volatile.Write(ref firstViolation, problem);
                        }
                    }
                    catch (ObjectDisposedException)
                    {
                        Interlocked.Increment(ref stale);
                    }
                    catch (Exception ex)
                    {
                        // Any other exception means a stale read escaped the seqlock as the wrong failure.
                        if (Interlocked.Increment(ref violations) == 1)
                        {
                            Volatile.Write(ref firstViolation, ex.ToString());
                        }
                    }
                }
            });
        }

        foreach (Thread thread in readerThreads)
        {
            thread.Start();
        }

        writer.Start();
        Assert.IsTrue(writer.Join(Timeout), "the writer hung");
        foreach (Thread thread in readerThreads)
        {
            Assert.IsTrue(thread.Join(Timeout), "a reader hung");
        }

        Assert.AreEqual(Markers, written, $"the writer stopped at the {safetyBound.TotalSeconds} s safety bound");
        Assert.AreEqual(0, Interlocked.Read(ref violations), Volatile.Read(ref firstViolation));
        Assert.IsGreaterThan(0, Interlocked.Read(ref reads), "no read completed");
        Assert.IsGreaterThan(0, Interlocked.Read(ref stale), "no read hit a recycled state, so the test proved nothing");
        Assert.AreEqual(0, pool.OutstandingBytes);
    }

    private static byte MarkerByte(int marker) => (byte)(marker % 200 + 1);

    /// <summary>A 64-byte payload: the marker's digits, then the marker byte; plus 8 arena bytes of the marker byte.</summary>
    private static RpcEnvelope Populate(RpcBufferPool pool, int marker)
    {
        Span<byte> payload = stackalloc byte[64];
        payload.Fill(MarkerByte(marker));
        int digits = Encoding.ASCII.GetBytes(marker.ToString(CultureInfo.InvariantCulture), payload);

        EnvelopeState state = Rent(pool, payload, context: new RpcParseContext(RpcProtocol.Evm, RpcTransportKind.Http, marker));
        Span<byte> arenaBytes = stackalloc byte[8];
        arenaBytes.Fill(MarkerByte(marker));
        if (state.Arena.Append(arenaBytes, out JsonRange arenaRange) != RpcMessageStatus.Success)
        {
            throw new InvalidOperationException("Arena refused.");
        }

        state.AddField(Field(ToField, new JsonRange(digits, 64 - digits), paramIndex: (byte)(marker % 200)));
        state.AddMessage(Message(method: arenaRange, id: new JsonRange(0, digits), idKind: RpcIdKind.Integer, fieldCount: 1, errorCode: marker));
        state.SetMessageErrorOffset(0, marker);
        state.IsBatch = (marker & 1) == 1;
        return state.CreateEnvelope();
    }

    /// <summary>Reads every by-value member; returns a description of the first value that belongs to another marker.</summary>
    private static string? Check(Holder holder, ArrayBufferWriter<byte> copy)
    {
        RpcEnvelope envelope = holder.Envelope;
        int marker = holder.Marker;
        int digits = marker.ToString(CultureInfo.InvariantCulture).Length;

        if (envelope.ExchangeId != marker)
        {
            return $"ExchangeId for {marker}";
        }

        if (envelope.IsBatch != ((marker & 1) == 1))
        {
            return $"IsBatch for {marker}";
        }

        if (envelope.PayloadLength != 64)
        {
            return $"PayloadLength for {marker}";
        }

        // GetRef is not seqlocked for its value, but the call itself must fail only with ObjectDisposedException.
        _ = envelope.GetRef(0).Kind;

        RpcMessage message = envelope[0];
        if (message.ErrorCode != marker || message.FieldCount != 1 || message.IdRange.Length != digits)
        {
            return $"message for {marker}";
        }

        if (envelope.GetMessageError(0).Offset != marker)
        {
            return $"error offset for {marker}";
        }

        if (!envelope.TryGetIdInt64(0, out long id) || id != marker)
        {
            return $"id {id} for {marker}";
        }

        if (!envelope.TryGetField(0, ToField, out RpcField field) || field.ParamIndex != marker % 200 || field.Range.Offset != digits)
        {
            return $"field for {marker}";
        }

        if (!envelope.TryGetParam(0, marker % 200, out RpcField param) || param.Range != field.Range)
        {
            return $"param for {marker}";
        }

        copy.ResetWrittenCount();
        if (envelope.CopyTo(new JsonRange(digits, 64 - digits), copy) != global::EccentricWare.Web3.RPC.Writing.RpcWriteStatus.Success
            || copy.WrittenSpan.IndexOfAnyExcept(MarkerByte(marker)) >= 0)
        {
            return $"payload bytes for {marker}";
        }

        copy.ResetWrittenCount();
        if (envelope.CopyTo(new JsonRange(64, 8), copy) != global::EccentricWare.Web3.RPC.Writing.RpcWriteStatus.Success
            || copy.WrittenSpan.IndexOfAnyExcept(MarkerByte(marker)) >= 0)
        {
            return $"arena bytes for {marker}";
        }

        return null;
    }

    private static void AssertStatePoolHoldsDistinctStates(RpcBufferPool pool)
    {
        HashSet<EnvelopeState> seen = new(ReferenceEqualityComparer.Instance);
        int drained = 0;
        while (pool.EnvelopeStates.TryRent(out EnvelopeState? state))
        {
            drained++;
            Assert.IsTrue(seen.Add(state), "a state was pooled twice");
        }

        Assert.IsGreaterThan(0, drained);
        Assert.IsLessThanOrEqualTo(pool.EnvelopeStateCapacity, drained);
    }

    private static void RunOnThreads(int count, Action<int> body)
    {
        Exception? failure = null;
        Thread[] threads = new Thread[count];
        for (int t = 0; t < count; t++)
        {
            int index = t;
            threads[t] = new Thread(() =>
            {
                try
                {
                    body(index);
                }
                catch (Exception ex)
                {
                    Interlocked.CompareExchange(ref failure, ex, null);
                }
            });
            threads[t].Start();
        }

        foreach (Thread thread in threads)
        {
            Assert.IsTrue(thread.Join(Timeout), "a worker hung");
        }

        if (failure is not null)
        {
            throw new AssertFailedException($"A worker failed: {failure.GetType().Name}: {failure.Message}", failure);
        }
    }

    private sealed record Holder(RpcEnvelope Envelope, int Marker);
}
