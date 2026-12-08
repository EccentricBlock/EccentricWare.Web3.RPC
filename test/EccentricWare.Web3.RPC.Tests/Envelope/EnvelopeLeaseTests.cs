using System.Runtime.CompilerServices;
using EccentricWare.Web3.RPC.Buffers;
using EccentricWare.Web3.RPC.Fields;
using EccentricWare.Web3.RPC.Ingest;
using EccentricWare.Web3.RPC.Parsing;
using EccentricWare.Web3.RPC.Tests.Ingest;
using EccentricWare.Web3.RPC.Tests.Parser;
using static EccentricWare.Web3.RPC.Tests.Envelope.EnvelopeTestKit;

namespace EccentricWare.Web3.RPC.Tests.Envelope;

/// <summary>
/// The state lease (§5.3): a state is released, pooled and finalised at most once per rent, a consumer finaliser that
/// disposes its envelope never hands a live tenant's state to the state's own queued finaliser, kept tables stay within
/// the table budget, and long-held, leaked or quarantined envelopes cost one state each and nothing more. The class runs
/// alone because it forces collections.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class EnvelopeLeaseTests
{
    [TestMethod]
    public void SecondRelease_IsIgnoredAndCounted_SoTheStateIsPooledOnce()
    {
        RpcBufferPool pool = NewPool(capacity: 4);
        EnvelopeState state = PopulateSingle(pool);

        state.ReleaseAndReturn();
        state.ReleaseAndReturn();
        state.Recycle();

        Assert.AreEqual(2, Interlocked.Read(ref pool.DuplicateStateReleases));
        Assert.AreEqual(1, pool.EnvelopeStates.Count, "pooled once");
        Assert.AreEqual(0, pool.OutstandingBytes);
        Assert.IsTrue(pool.EnvelopeStates.TryRent(out EnvelopeState? only));
        Assert.AreSame(state, only);
        Assert.IsFalse(pool.EnvelopeStates.TryRent(out _), "no second copy");
    }

    [TestMethod]
    public void Recycle_MovesTheGenerationOnceAndAReRentReopensTheLease()
    {
        RpcBufferPool pool = NewPool(capacity: 4);
        EnvelopeState state = PopulateSingle(pool);
        long generation = Volatile.Read(ref state.Generation);

        state.Recycle();
        state.Recycle();

        Assert.AreEqual(generation + 1, Volatile.Read(ref state.Generation), "a repeated recycle does not invalidate the next tenant");
        EnvelopeState again = PopulateSingle(pool);
        Assert.AreSame(state, again);
        RpcEnvelope envelope = again.CreateEnvelope();
        envelope.Dispose();
        Assert.AreEqual(1, Interlocked.Read(ref pool.DuplicateStateReleases), "only the repeated recycle was a duplicate");
        Assert.AreEqual(1, pool.EnvelopeStates.Count);
    }

    [TestMethod]
#pragma warning disable CA2012 // The test awaits one value task twice on purpose, after it has completed.
    public void ConcurrentGetResultOnOneValueTask_RecyclesTheStateOnce()
    {
        // Awaiting a value task twice is a caller bug (contract rule 7), but it must not pool one state twice. An empty
        // body ends in PayloadEmpty, whose state the first GetResult recycles.
        RpcBufferPool pool = NewPool(capacity: 4);
        RpcOptions options = IngestTestKit.NewOptions(pool);
        for (int round = 0; round < 200; round++)
        {
            ScriptedStream stream = new([], yieldEachRead: true);
            ValueTask<RpcParseResult> read = IngestTestKit.Read(stream, null, options, new StubParseStep());
            SpinWait.SpinUntil(() => read.IsCompleted, TimeSpan.FromSeconds(10));
            Assert.IsTrue(read.IsCompleted);

            ValueTask<RpcParseResult> copy = read;
            using Barrier both = new(2);
            Task<RpcParseStatus> other = Task.Run(() =>
            {
                both.SignalAndWait();
                return copy.Result.Status;
            });
            both.SignalAndWait();
            RpcParseStatus mine = read.Result.Status;

            Assert.AreEqual(RpcParseStatus.PayloadEmpty, mine);
            Assert.AreEqual(RpcParseStatus.PayloadEmpty, other.Result);
        }

        Assert.AreEqual(0, Interlocked.Read(ref pool.DuplicateStateReleases), "GetResult claims the recycle, so no duplicate even reaches the lease");
        Assert.AreEqual(0, pool.EnvelopeStates.CorruptSlots);
        Assert.AreEqual(0, pool.OutstandingBytes);
        HashSet<EnvelopeState> distinct = new(ReferenceEqualityComparer.Instance);
        while (pool.EnvelopeStates.TryRent(out EnvelopeState? state))
        {
            Assert.IsTrue(distinct.Add(state), "a state was pooled twice");
        }
    }
#pragma warning restore CA2012

    [TestMethod]
    public void ConsumerFinaliserDisposingItsEnvelope_NeverExposesTheNextTenant()
    {
        // Review finding (High, pre-existing): a consumer object whose finaliser disposes the envelope it holds. Both it
        // and the state are unreachable at the same collection, so the state's own finaliser is already queued. Before
        // the fix, when the consumer's finaliser ran first, its dispose pooled the state, the next parse (here, at once,
        // on the finaliser thread) re-rented it, and the queued finaliser then moved its generation on and released the
        // live tenant's payload and arena. Each round uses a fresh pool and ages the state and its holder to gen2, as a
        // long-running proxy's are, which makes the holder's finaliser run first (see MakeAgedHolder). A round where the
        // state's finaliser runs first is the other legitimate order; each is checked for its own outcome.
        byte[] body = TestPayloads.Utf8("""{"jsonrpc":"2.0","id":1,"method":"eth_blockNumber","params":[]}""");
        const int Rounds = 6;
        int holderFirst = 0;
        for (int round = 0; round < Rounds; round++)
        {
            RpcBufferPool pool = NewPool(budget: 1 << 20, capacity: 4);
            RpcParser parser = ParserKit.Parser(pool: pool);
            Holder.Reset();
            MakeAgedHolder(parser, body);
            Holder.Root = null;
            Collect();
            Collect();

            Assert.AreEqual(1, Holder.Disposed, "the consumer finaliser ran");
            long resurrected = Interlocked.Read(ref pool.ResurrectedEnvelopeStates);
            long finalised = Interlocked.Read(ref pool.FinalisedEnvelopeStates);
            if (Holder.EnvelopeValidAtDispose)
            {
                holderFirst++;
                Assert.AreEqual(1, resurrected, $"round {round}: the disposed state was found unreachable and dropped, not pooled");
                Assert.AreEqual(0, finalised, "its queued finaliser was suppressed, or found the lease released");
            }
            else
            {
                Assert.AreEqual(0, resurrected);
                Assert.AreEqual(1, finalised, "the state's own finaliser released it; the consumer's dispose lost the swap");
            }

            CheckAndDisposeSurvivor(body, round);
            Assert.AreEqual(0, Interlocked.Read(ref pool.DuplicateStateReleases));
            Assert.AreEqual(0, pool.OutstandingBytes);

            // A later real leak still has its finaliser: the budget settles.
            LeakOne(parser, body);
            for (int i = 0; i < 10 && pool.OutstandingBytes != 0; i++)
            {
                Collect();
            }

            Assert.AreEqual(0, pool.OutstandingBytes, "a leak after the resurrection is still reclaimed");
            Assert.AreEqual(finalised + 1, Interlocked.Read(ref pool.FinalisedEnvelopeStates));
            Assert.AreEqual(0, pool.RetainedTableBytes, "a single call spills no table, so no table charge is left anywhere");
        }

        if (holderFirst == 0)
        {
            // CoreCLR's workstation GC runs the holder first here (see MakeAgedHolder); another GC configuration may not.
            // The order-independent test below covers the guarded order either way.
            Assert.Inconclusive("no round ran the consumer's finaliser first under this runtime's finaliser order");
        }
    }

    [TestMethod]
    public void ResurrectedState_IsDroppedNotPooled_SoItsQueuedFinaliserCannotReachTheNextTenant()
    {
        // The guarded order without depending on finaliser order: the collector's clearing of the state's short weak
        // reference is simulated, the consumer disposes, the next request parses, and then the state's queued finaliser
        // runs. A pooled state would have been re-rented by the next request and released under it.
        RpcBufferPool pool = NewPool(budget: 1 << 20, capacity: 4);
        RpcParser parser = ParserKit.Parser(pool: pool);
        byte[] body = TestPayloads.Utf8("""{"jsonrpc":"2.0","id":1,"method":"eth_blockNumber","params":[]}""");
        RpcEnvelope held = ParseOne(parser, body);
        EnvelopeState state = StateOf(held);
        SelfReference(state).SetTarget(null!);

        held.Dispose();
        Assert.AreEqual(0, pool.EnvelopeStates.Count, "the release never pools a state the collector found unreachable");
        RpcEnvelope next = ParseOne(parser, body);
        RunFinaliser(state);

        Assert.AreNotSame(state, StateOf(next), "the resurrected state was not pooled, so the next request got another");
        Assert.AreEqual(1, Interlocked.Read(ref pool.ResurrectedEnvelopeStates));
        Assert.AreEqual(0, Interlocked.Read(ref pool.FinalisedEnvelopeStates), "the queued finaliser found the lease released");
        Assert.IsTrue(next.IsValid);
        CollectionAssert.AreEqual(body, next.Slice(new JsonRange(0, next.PayloadLength)).ToArray());
        next.Dispose();
        Assert.AreEqual(0, pool.OutstandingBytes);
        GC.ReRegisterForFinalize(state);
    }

    [TestMethod]
    public void PooledStateTheCollectorFoundUnreachable_IsNotRentedAgain()
    {
        // Review finding: a pool that dies with its pooled states while a finaliser still parses with it. The pooled
        // state's weak reference is cleared and its finaliser queued, so Rent must drop it rather than serve a tenant.
        RpcBufferPool pool = NewPool(budget: 1 << 20, capacity: 4);
        RpcParser parser = ParserKit.Parser(pool: pool);
        byte[] body = TestPayloads.Utf8("""{"jsonrpc":"2.0","id":1,"method":"eth_blockNumber","params":[]}""");
        RpcEnvelope first = ParseOne(parser, body);
        EnvelopeState pooled = StateOf(first);
        first.Dispose();
        Assert.AreEqual(1, pool.EnvelopeStates.Count);
        SelfReference(pooled).SetTarget(null!);

        RpcEnvelope next = ParseOne(parser, body);
        RunFinaliser(pooled);

        Assert.AreNotSame(pooled, StateOf(next));
        Assert.AreEqual(1, Interlocked.Read(ref pool.ResurrectedEnvelopeStates));
        Assert.AreEqual(0, Interlocked.Read(ref pool.FinalisedEnvelopeStates));
        Assert.IsTrue(next.IsValid);
        CollectionAssert.AreEqual(body, next.Slice(new JsonRange(0, next.PayloadLength)).ToArray());
        next.Dispose();
        Assert.AreEqual(1, pool.EnvelopeStates.Count, "only the live tenant's state went back");
        GC.ReRegisterForFinalize(pooled);
    }

    [TestMethod]
    public void RuntimeAssumptions_ShortWeakReferenceIsClearedAndSuppressStopsAQueuedFinaliser()
    {
        // The resurrection guard rests on two runtime behaviours (EnvelopeState remarks), checked here without relying
        // on finaliser order: the single finaliser thread is held inside a blocker's finaliser, so the target's
        // finaliser can only be queued, not run, when the target is collected. The AOT smoke app runs the same check.
        using ManualResetEventSlim entered = new();
        using ManualResetEventSlim release = new();
        MakeBlocker(entered, release);
        GC.Collect();
        Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(10)), "the finaliser thread is now held");
        bool shortCleared;
        try
        {
            (WeakReference shortRef, WeakReference longRef) = MakeTarget();
            GC.Collect();

            // (1) The short weak reference is cleared by the collection that queues the target's finaliser.
            shortCleared = shortRef.Target is null;

            // (2) A long weak reference still reaches the queued target; suppressing it must stop the queued finaliser.
            object? queued = longRef.Target;
            Assert.IsNotNull(queued, "the target is queued for finalisation, not yet collected");
#pragma warning disable CA1816 // Deliberately suppresses another object's queued finaliser: the behaviour under test.
            GC.SuppressFinalize(queued);
#pragma warning restore CA1816
        }
        finally
        {
            release.Set();
        }

        GC.WaitForPendingFinalizers();
        Assert.IsTrue(shortCleared, "a short weak reference is cleared before the target's finaliser runs");
        Assert.IsFalse(Target.Finalised, "SuppressFinalize on a queued object stops its finaliser");
    }

    [TestMethod]
    public void KeptTables_AreChargedOnce_AndReturnedWhenAStateIsDropped()
    {
        RpcBufferPool pool = NewPool(capacity: 2);
        EnvelopeState[] states = new EnvelopeState[4];
        for (int i = 0; i < states.Length; i++)
        {
            states[i] = SpilledState(pool, fields: 30);
        }

        foreach (EnvelopeState state in states)
        {
            state.ReleaseAndReturn();
        }

        long perState = 32L * 16;
        Assert.AreEqual(2, pool.EnvelopeStates.Count);
        Assert.AreEqual(2 * perState, pool.RetainedTableBytes, "the two pooled states keep a 32-field table each; the dropped ones returned theirs");

        for (int lap = 0; lap < 10; lap++)
        {
            SpilledState(pool, fields: 30).ReleaseAndReturn();
        }

        Assert.AreEqual(2 * perState, pool.RetainedTableBytes, "reusing a kept table charges nothing again");

        SpilledState(pool, fields: 100).ReleaseAndReturn();
        Assert.AreEqual(perState + (128L * 16), pool.RetainedTableBytes, "a grown table replaces its charge");
    }

    [TestMethod]
    public void TableOverTheCap_IsNotKept()
    {
        RpcBufferPool pool = NewPool(capacity: 2);

        // 10,000 fields need a 16,384-entry array: 256 KiB, over the 128 KiB cap.
        SpilledState(pool, fields: 10_000).ReleaseAndReturn();

        Assert.AreEqual(0, pool.RetainedTableBytes);
    }

    [TestMethod]
    public void TableBudget_KeepsAtMostTheLimit_AndTheRestGoesBackToTheSharedPool()
    {
        // 5,000 fields need an 8,192-entry array: exactly the 128 KiB cap. 300 of them would be 37.5 MiB.
        const int States = 300;
        RpcBufferPool pool = NewPool(capacity: States);
        EnvelopeState[] states = new EnvelopeState[States];
        for (int i = 0; i < States; i++)
        {
            states[i] = SpilledState(pool, fields: 5_000);
        }

        foreach (EnvelopeState state in states)
        {
            state.ReleaseAndReturn();
        }

        Assert.AreEqual(States, pool.EnvelopeStates.Count);
        Assert.AreEqual(RpcBufferPool.TableRetentionLimit, pool.RetainedTableBytes, "256 tables of 128 KiB fill the 32 MiB budget exactly");
        Assert.AreEqual(0, pool.OutstandingBytes);
    }

    [TestMethod]
    public void LeakedStateWithKeptTables_ReleasesItsTableChargeInTheFinaliser()
    {
        RpcBufferPool pool = NewPool(capacity: 2);
        ReleaseSpilled(pool);
        Assert.AreEqual(32L * 16, pool.RetainedTableBytes);

        LeakSpilled(pool);
        for (int i = 0; i < 10 && Interlocked.Read(ref pool.FinalisedEnvelopeStates) == 0; i++)
        {
            Collect();
        }

        Assert.AreEqual(1, Interlocked.Read(ref pool.FinalisedEnvelopeStates));
        Assert.AreEqual(0, pool.RetainedTableBytes, "the leaked state's table went back with its charge");
        Assert.AreEqual(0, pool.OutstandingBytes);
    }

    [TestMethod]
    [TestCategory(Allocations.Category)]
    public void HeldEnvelopesAtCapacity_ShortRequestsCostOneStateThenNothing()
    {
        // Review finding (High, against a slot-per-state design): with capacity 4 and 4 envelopes held long-term, every
        // short request must not allocate. The two-stack pool frees the slots the held states left, so the first short
        // request's new state is kept and reused.
        RpcBufferPool pool = NewPool(smallPool: System.Buffers.ArrayPool<byte>.Create(), capacity: 4);
        RpcParser parser = ParserKit.Parser(pool: pool);
        byte[] body = TestPayloads.Utf8("""{"jsonrpc":"2.0","id":1,"method":"eth_blockNumber","params":[]}""");
        RpcEnvelope[] held = new RpcEnvelope[4];
        for (int i = 0; i < held.Length; i++)
        {
            held[i] = ParseOne(parser, body);
        }

        ParseAndDispose(parser, body);
        long allocated = Allocations.OnThisThread(() =>
        {
            for (int i = 0; i < 10_000; i++)
            {
                ParseAndDispose(parser, body);
            }
        });

        Allocations.Check(() => Assert.AreEqual(0, allocated, "10,000 short requests beside 4 held envelopes"));
        foreach (RpcEnvelope envelope in held)
        {
            Assert.IsTrue(envelope.IsValid);
            envelope.Dispose();
        }

        Assert.AreEqual(4, pool.EnvelopeStates.Count, "the pool keeps its capacity and drops the fifth state");
    }

    [TestMethod]
    [TestCategory(Allocations.Category)]
    public void LeaksWithoutACollection_CostExactlyOneStateEach()
    {
        // Review finding: with a leak every 2,000 requests and no collection, a slot-per-state pool missed 95% of rents.
        // Here each leak takes one state out of circulation, so each costs exactly one new state, and nothing else.
        RpcBufferPool pool = NewPool(smallPool: System.Buffers.ArrayPool<byte>.Create(), capacity: 4);
        RpcParser parser = ParserKit.Parser(pool: pool);
        byte[] body = TestPayloads.Utf8("""{"jsonrpc":"2.0","id":1,"method":"eth_blockNumber","params":[]}""");
        ParseAndDispose(parser, body);
        List<RpcEnvelope> leaked = [];
        leaked.Capacity = 64;

        long Run(int leaks)
        {
            return Allocations.OnThisThread(() =>
            {
                for (int i = 0; i < 2_000 * leaks; i++)
                {
                    RpcEnvelope envelope = ParseOne(parser, body);
                    if (i % 2_000 == 0)
                    {
                        // Kept reachable so no collection reclaims it mid-measurement; the pool cannot see the difference.
                        leaked.Add(envelope);
                    }
                    else
                    {
                        envelope.Dispose();
                    }
                }
            });
        }

        long one = Run(1);
        long five = Run(5);

        Allocations.Check(() => Assert.IsGreaterThan(0, one));
        Allocations.Check(() => Assert.AreEqual(5 * one, five, "five leaks cost five states"));
        foreach (RpcEnvelope envelope in leaked)
        {
            envelope.Dispose();
        }
    }

    [TestMethod]
    public async Task QuarantinedReadAndHeldEnvelopes_ShortRequestsCostOneStateThenNothing()
    {
        // A stream that ignores cancellation keeps its state quarantined (§20 DR19); with the rest of the capacity held
        // by envelopes, short requests still reuse one state.
        FakeTimeProvider time = new();
        RpcBufferPool pool = NewPool(smallPool: System.Buffers.ArrayPool<byte>.Create(), capacity: 3);
        RpcOptions options = IngestTestKit.NewOptions(pool, ingest: RpcIngestOptions.Default with { MinDataRateBytesPerSecond = 0 }, time: time);
        ScriptedStream deaf = new(IngestTestKit.Body(10)) { StallAt = 1, IgnoreCancellation = true };
        deaf.BeforeRead = i =>
        {
            if (i == 1)
            {
                time.Advance(TimeSpan.FromSeconds(30));
            }
        };
        RpcParseResult timedOut = await IngestTestKit.Read(deaf, null, options, new StubParseStep());
        Assert.AreEqual(RpcParseStatus.PayloadTimeout, timedOut.Status);
        Assert.IsGreaterThan(0L, pool.OutstandingBytes, "quarantined");

        RpcParser parser = new(options, ParserKit.Registry);
        byte[] body = TestPayloads.Utf8("""{"jsonrpc":"2.0","id":1,"method":"eth_blockNumber","params":[]}""");
        RpcEnvelope[] held = [ParseOne(parser, body), ParseOne(parser, body)];
        ParseAndDispose(parser, body);
        long allocated = Allocations.OnThisThread(() =>
        {
            for (int i = 0; i < 5_000; i++)
            {
                ParseAndDispose(parser, body);
            }
        });

        Allocations.Check(() => Assert.AreEqual(0, allocated));
        foreach (RpcEnvelope envelope in held)
        {
            envelope.Dispose();
        }

        deaf.Held!.SetResult(0);
        SpinWait.SpinUntil(() => pool.OutstandingBytes == 0, TimeSpan.FromSeconds(10));
        Assert.AreEqual(3, pool.EnvelopeStates.Count, "the quarantined state comes back once the stream lets go");
        Assert.AreEqual(0, pool.OutstandingBytes);
    }

    [TestMethod]
    public void DisposeRaces_NeverHandOneStateToTwoTenants()
    {
        // Every thread parses its own id, publishes the handle, and races a neighbour to dispose it; each checks its own
        // envelope still carries its id before letting go. A state pooled twice would let two threads parse into one.
        int threads = Math.Max(4, Environment.ProcessorCount);
        RpcBufferPool pool = NewPool(capacity: threads);
        RpcParser parser = ParserKit.Parser(pool: pool);
        byte[][] bodies = new byte[threads][];
        for (int t = 0; t < threads; t++)
        {
            bodies[t] = TestPayloads.Utf8($$"""{"jsonrpc":"2.0","id":{{t}},"method":"eth_blockNumber"}""");
        }

        RpcEnvelope[] published = new RpcEnvelope[threads];
        object[] gates = Enumerable.Range(0, threads).Select(_ => new object()).ToArray();
        long mismatches = 0;
        long end = Environment.TickCount64 + 700;
        Parallel.For(0, threads, new ParallelOptions { MaxDegreeOfParallelism = threads }, t =>
        {
            while (Environment.TickCount64 < end)
            {
                RpcEnvelope mine = ParseOne(parser, bodies[t]);
                if (!mine.GetIdToken(0).SequenceEqual(bodies[t].AsSpan(22, t.ToString(System.Globalization.CultureInfo.InvariantCulture).Length)))
                {
                    Interlocked.Increment(ref mismatches);
                }

                lock (gates[t])
                {
                    published[t] = mine;
                }

                RpcEnvelope neighbour;
                int other = (t + 1) % threads;
                lock (gates[other])
                {
                    neighbour = published[other];
                }

                neighbour.Dispose();
                mine.Dispose();
            }
        });

        Assert.AreEqual(0, mismatches, "a live envelope read another tenant's id");
        Assert.AreEqual(0, Interlocked.Read(ref pool.DuplicateStateReleases), "the dispose swap lets one release through");
        Assert.AreEqual(0, pool.EnvelopeStates.CorruptSlots);
        Assert.AreEqual(0, pool.OutstandingBytes);
        Assert.IsLessThanOrEqualTo(threads, pool.EnvelopeStates.Count);
    }

    private static EnvelopeState StateOf(RpcEnvelope envelope) =>
        (EnvelopeState)typeof(RpcEnvelope).GetField("_state", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(envelope)!;

    private static WeakReference<EnvelopeState> SelfReference(EnvelopeState state) =>
        (WeakReference<EnvelopeState>)typeof(EnvelopeState).GetField("_self", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(state)!;

    // Runs the state's finaliser as the finaliser thread would for a queued entry.
    private static void RunFinaliser(EnvelopeState state) =>
        typeof(EnvelopeState).GetMethod("Finalize", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(state, null);

    private static EnvelopeState SpilledState(RpcBufferPool pool, int fields)
    {
        EnvelopeState state = Rent(pool, SinglePayload);
        for (int i = 0; i < fields; i++)
        {
            state.AddField(Field(ToField, new JsonRange(0, 1)));
        }

        return state;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void LeakSpilled(RpcBufferPool pool) => _ = SpilledState(pool, fields: 30).CreateEnvelope();

    // Not inline in the test: a Debug build keeps a test method's temporaries alive to its end, and this state (pooled,
    // then rented again by LeakSpilled) must become unreachable.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ReleaseSpilled(RpcBufferPool pool) => SpilledState(pool, fields: 30).ReleaseAndReturn();

    private static RpcEnvelope ParseOne(RpcParser parser, byte[] body)
    {
        RpcParseContext context = ParserKit.Context;
        parser.TryParseRequest(body, in context, out RpcEnvelope envelope, out _);
        return envelope.IsValid ? envelope : throw new InvalidOperationException("parse failed");
    }

    private static void ParseAndDispose(RpcParser parser, byte[] body) => ParseOne(parser, body).Dispose();

    // Outside the test method, so no local keeps the survivor's state reachable when the next leak is collected.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CheckAndDisposeSurvivor(byte[] body, int round)
    {
        RpcEnvelope survivor = Holder.Survivor;
        Holder.Survivor = default;
        Assert.IsTrue(survivor.IsValid, $"round {round}: the tenant that rented after the dispose is still valid");
        Assert.AreEqual(1, survivor.Count);
        CollectionAssert.AreEqual(body, survivor.Slice(new JsonRange(0, survivor.PayloadLength)).ToArray(), "its payload was not released under it");
        survivor.Dispose();
    }

    // A new state, then the holder that holds it, both aged to gen2 while rooted and then released together. With that
    // allocation order and both in gen2, CoreCLR runs the holder's finaliser first (10 runs out of 10 in a probe), the
    // order that exposed the next tenant before the fix.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void MakeAgedHolder(RpcParser parser, byte[] body)
    {
        RpcEnvelope envelope = ParseOne(parser, body);
        Holder holder = new(parser, body) { Envelope = envelope };
        Holder.Root = holder;
        GC.Collect();
        GC.Collect();
        Assert.AreEqual(2, GC.GetGeneration(holder));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void LeakOne(RpcParser parser, byte[] body) => _ = ParseOne(parser, body);

    private static void Collect()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void MakeBlocker(ManualResetEventSlim entered, ManualResetEventSlim release) => _ = new Blocker(entered, release);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference Short, WeakReference Long) MakeTarget()
    {
        Target.Finalised = false;
        Target target = new();
        return (new WeakReference(target, trackResurrection: false), new WeakReference(target, trackResurrection: true));
    }

    // Holds the finaliser thread until released.
    private sealed class Blocker(ManualResetEventSlim entered, ManualResetEventSlim release)
    {
        ~Blocker()
        {
            entered.Set();
            release.Wait(TimeSpan.FromSeconds(30));
        }
    }

    private sealed class Target
    {
        public static volatile bool Finalised;

        ~Target() => Finalised = true;
    }

    // The consumer pattern from the review: disposes its envelope in its finaliser, then (as the next request would)
    // parses again at once, which re-rents the state if the dispose pooled it.
    private sealed class Holder(RpcParser parser, byte[] body)
    {
        public static int Disposed;
        public static bool EnvelopeValidAtDispose;
        public static RpcEnvelope Survivor;
        public static Holder? Root;

        public RpcEnvelope Envelope { get; set; }

        ~Holder()
        {
            EnvelopeValidAtDispose = Envelope.IsValid;
            Envelope.Dispose();
            Survivor = ParseOne(parser, body);
            Interlocked.Increment(ref Disposed);
        }

        public static void Reset()
        {
            Disposed = 0;
            EnvelopeValidAtDispose = false;
            Survivor = default;
            Root = null;
        }
    }
}
