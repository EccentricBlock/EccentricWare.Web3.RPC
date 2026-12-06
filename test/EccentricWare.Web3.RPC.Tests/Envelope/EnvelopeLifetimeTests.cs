using System.Buffers;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using EccentricWare.Web3.RPC.Buffers;
using EccentricWare.Web3.RPC.Tests.Buffers;
using static EccentricWare.Web3.RPC.Tests.Envelope.EnvelopeTestKit;

namespace EccentricWare.Web3.RPC.Tests.Envelope;

/// <summary>Handle layout, generation checks, disposal and equality (§5.3, §7.2, R6).</summary>
[TestClass]
public sealed class EnvelopeLifetimeTests
{
    /// <summary>Every data member of §7.2 that P1 implements. Each must throw once the handle is stale.</summary>
    private static readonly (string Name, Action<RpcEnvelope> Call)[] DataMembers =
    [
        ("Status", e => _ = e.Status),
        ("Flags", e => _ = e.Flags),
        ("Protocol", e => _ = e.Protocol),
        ("Direction", e => _ = e.Direction),
        ("Transport", e => _ = e.Transport),
        ("ExchangeId", e => _ = e.ExchangeId),
        ("IsBatch", e => _ = e.IsBatch),
        ("Count", e => _ = e.Count),
        ("PayloadLength", e => _ = e.PayloadLength),
        ("this[0]", e => _ = e[0]),
        ("GetRef", e => _ = e.GetRef(0).Kind),
        ("GetMessageError", e => _ = e.GetMessageError(0)),
        ("Slice", e => _ = e.Slice(new JsonRange(0, 1)).Length),
        ("Slice(empty)", e => _ = e.Slice(default).Length),
        ("CopyTo", e => _ = e.CopyTo(new JsonRange(0, 1), new ArrayBufferWriter<byte>())),
        ("GetFields", e => _ = e.GetFields(0).Length),
        ("TryGetField", e => _ = e.TryGetField(0, ToField, out _)),
        ("TryGetParam", e => _ = e.TryGetParam(0, 0, out _)),
        ("GetMethodName", e => _ = e.GetMethodName(0).Length),
        ("GetIdToken", e => _ = e.GetIdToken(0).Length),
        ("TryGetIdInt64", e => _ = e.TryGetIdInt64(0, out _)),
    ];

    [TestMethod]
    public void Handle_Is16BytesAndCarriesNoPayloadData()
    {
        Assert.AreEqual(16, Unsafe.SizeOf<RpcEnvelope>());
        Assert.IsTrue(RuntimeHelpers.IsReferenceOrContainsReferences<RpcEnvelope>(), "The handle holds the state reference.");
    }

    [TestMethod]
    public void ReleaseTestRun_UsesAnOptimisedLibrary()
    {
        // The §5.3 Release guarantee is only exercised when the library under test is an optimised build.
        DebuggableAttribute? debuggable = typeof(RpcEnvelope).Assembly.GetCustomAttribute<DebuggableAttribute>();
        bool optimised = debuggable is null || !debuggable.IsJITOptimizerDisabled;
#if DEBUG
        Assert.IsFalse(optimised, "A Debug test build should reference a Debug library.");
#else
        Assert.IsTrue(optimised, "A Release test build must exercise the optimised library.");
#endif
    }

    [TestMethod]
    public void Default_EveryDataMemberThrowsObjectDisposed()
    {
        AssertAllThrowDisposed(default, "default");
    }

    [TestMethod]
    public void Disposed_EveryDataMemberThrowsObjectDisposed()
    {
        RpcEnvelope envelope = CreateSingle(NewPool());
        foreach ((string name, Action<RpcEnvelope> call) in DataMembers)
        {
            call(envelope);
        }

        envelope.Dispose();

        AssertAllThrowDisposed(envelope, "disposed");
    }

    [TestMethod]
    public void CopyOfDisposedHandle_EveryDataMemberThrowsObjectDisposed()
    {
        RpcEnvelope original = CreateSingle(NewPool());
        RpcEnvelope copy = original;

        original.Dispose();

        Assert.IsFalse(copy.IsValid);
        AssertAllThrowDisposed(copy, "copy");
    }

    [TestMethod]
    public void DisposingACopy_InvalidatesTheOriginal()
    {
        RpcEnvelope original = CreateSingle(NewPool());
        RpcEnvelope copy = original;

        copy.Dispose();

        AssertAllThrowDisposed(original, "original");
    }

    [TestMethod]
    public void StaleHandle_AfterTheStateIsRecycledAndRepopulated_StillThrows()
    {
        RpcBufferPool pool = NewPool(capacity: 1);
        EnvelopeState first = PopulateSingle(pool);
        RpcEnvelope stale = first.CreateEnvelope();
        stale.Dispose();

        EnvelopeState second = PopulateSingle(pool);
        RpcEnvelope fresh = second.CreateEnvelope();

        Assert.AreSame(first, second, "Capacity 1 must hand back the same state.");
        Assert.IsTrue(fresh.IsValid);
        Assert.AreEqual(1, fresh.Count);
        Assert.IsFalse(stale.IsValid);
        AssertAllThrowDisposed(stale, "stale");
        Assert.AreNotEqual(stale, fresh);
        fresh.Dispose();
    }

    [TestMethod]
    public void IsValid_TracksDisposal()
    {
        RpcEnvelope envelope = CreateSingle(NewPool());

        Assert.IsTrue(envelope.IsValid);
        envelope.Dispose();
        Assert.IsFalse(envelope.IsValid);
        Assert.IsFalse(default(RpcEnvelope).IsValid);
    }

    [TestMethod]
    public void Dispose_OnDefault_DoesNothing()
    {
        RpcEnvelope envelope = default;

        envelope.Dispose();
        envelope.Dispose();

        Assert.IsFalse(envelope.IsValid);
    }

    [TestMethod]
    public void Dispose_Twice_ReturnsEachBufferOnceAndTheStateOnce()
    {
        RecordingArrayPool<byte> recording = new();
        RpcBufferPool pool = NewPool(smallPool: recording, capacity: 4);
        EnvelopeState state = PopulateSingle(pool);
        Assert.AreEqual(RpcMessageStatus.Success, state.Arena.TryAppend("escaped"u8, out _));
        RpcEnvelope envelope = state.CreateEnvelope();
        RpcEnvelope copy = envelope;

        envelope.Dispose();
        envelope.Dispose();
        copy.Dispose();

        Assert.AreEqual(2, recording.RentCount, "payload and one arena chunk");
        Assert.HasCount(2, recording.Returns);
        Assert.AreEqual(0, pool.OutstandingBytes);
        Assert.AreEqual(1, pool.EnvelopeStates.Count);
    }

    [TestMethod]
    public void Dispose_PoisonsThePayloadAndArenaBeforeReturn()
    {
        RecordingArrayPool<byte> recording = new();
        RpcBufferPool pool = NewPool(smallPool: recording, poison: true);
        EnvelopeState state = PopulateSingle(pool);
        Assert.AreEqual(RpcMessageStatus.Success, state.Arena.TryAppend("escaped"u8, out _));

        state.CreateEnvelope().Dispose();

        foreach ((byte[] _, byte[] snapshot) in recording.Returns)
        {
            BufferAssert.All(snapshot, RpcBufferPool.PoisonByte);
        }
    }

    [TestMethod]
    public void Dispose_WithClearingAndNoPoison_ZeroesTheUsedRegions()
    {
        RecordingArrayPool<byte> recording = new();
        RpcBufferPool pool = NewPool(smallPool: recording, poison: false);
        EnvelopeState state = PopulateSingle(pool);
        Assert.AreEqual(RpcMessageStatus.Success, state.Arena.TryReserve(100, out Span<byte> reserved));
        reserved.Fill(0x55);
        _ = state.Arena.Commit(10);

        state.CreateEnvelope().Dispose();

        Assert.HasCount(2, recording.Returns);
        BufferAssert.All(recording.Returns[0].Snapshot.AsSpan(0, SinglePayload.Length), 0, "payload");
        BufferAssert.All(recording.Returns[1].Snapshot.AsSpan(0, 100), 0, "arena bytes reserved but not committed are cleared too");
    }

    [TestMethod]
    public void Dispose_BorrowedPayload_IsNeitherReturnedNorCleared()
    {
        RecordingArrayPool<byte> recording = new();
        RpcBufferPool pool = NewPool(smallPool: recording);
        byte[] callerBytes = [.. "xx"u8, .. SinglePayload];
        EnvelopeState state = EnvelopeState.Rent(pool, RpcDirection.ClientToServer, Context, DefaultMaxArenaBytes);
        state.AttachBorrowedPayload(callerBytes, 2, SinglePayload.Length);
        state.AddMessage(Message(method: RangeOf(SinglePayload, "eth_call")));
        RpcEnvelope envelope = state.CreateEnvelope();

        Assert.IsTrue(envelope.Flags.HasFlag(RpcEnvelopeFlags.Borrowed));
        Assert.IsTrue(envelope.GetMethodName(0).SequenceEqual("eth_call"u8));
        envelope.Dispose();

        Assert.AreEqual(0, recording.RentCount);
        Assert.IsTrue(callerBytes.AsSpan(2).SequenceEqual(SinglePayload), "the caller's bytes are untouched");
        Assert.AreEqual(0, pool.OutstandingBytes);
    }

    [TestMethod]
    public void Dispose_ResetsTheStateForTheNextRent()
    {
        RpcBufferPool pool = NewPool(capacity: 1);
        EnvelopeState state = PopulateSingle(pool);
        state.Status = RpcParseStatus.InvalidItem;
        state.Flags = RpcEnvelopeFlags.BomStripped;
        state.IsBatch = true;
        _ = state.AddFact(default);
        state.SetMessageErrorOffset(0, 5);
        state.CreateEnvelope().Dispose();

        EnvelopeState reused = EnvelopeState.Rent(pool, RpcDirection.ServerToClient, new RpcParseContext(RpcProtocol.Solana, RpcTransportKind.WebSocket, 9), 0);
        RpcEnvelope envelope = reused.CreateEnvelope();

        Assert.AreSame(state, reused);
        Assert.AreEqual(RpcParseStatus.Success, envelope.Status);
        Assert.AreEqual(RpcEnvelopeFlags.None, envelope.Flags);
        Assert.IsFalse(envelope.IsBatch);
        Assert.AreEqual(0, envelope.Count);
        Assert.AreEqual(0, envelope.PayloadLength);
        Assert.AreEqual(0, reused.FieldCount);
        Assert.AreEqual(0, reused.FactCount);
        Assert.AreEqual(RpcDirection.ServerToClient, envelope.Direction);
        Assert.AreEqual(RpcProtocol.Solana, envelope.Protocol);
        Assert.AreEqual(RpcTransportKind.WebSocket, envelope.Transport);
        Assert.AreEqual(9, envelope.ExchangeId);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => _ = envelope[0], "a recycled state must not surface the old message");
        envelope.Dispose();
    }

    [TestMethod]
    public void AbandonedState_DisposedThroughAHandle_ReturnsItsPayload()
    {
        // The ingest failure path: the state never reaches a caller, so the library disposes it itself.
        RpcBufferPool pool = NewPool();
        EnvelopeState state = Rent(pool, "{"u8);

        state.CreateEnvelope().Dispose();

        Assert.AreEqual(0, pool.OutstandingBytes);
    }

    [TestMethod]
    public void Equality_ComparesStateAndGeneration()
    {
        RpcBufferPool pool = NewPool(capacity: 1);
        RpcEnvelope first = CreateSingle(pool);
        RpcEnvelope copy = first;

        Assert.IsTrue(first == copy);
        Assert.IsTrue(first.Equals(copy));
        Assert.IsTrue(first.Equals((object)copy));
        Assert.AreEqual(first.GetHashCode(), copy.GetHashCode());
        Assert.IsFalse(first == default);
        Assert.IsTrue(default(RpcEnvelope) == default);
        Assert.IsFalse(first.Equals("not an envelope"));

        first.Dispose();
        RpcEnvelope second = CreateSingle(pool);

        Assert.IsTrue(first != second, "same state, later generation");
        Assert.IsTrue(first == copy, "equality does not depend on validity");
        _ = first.GetHashCode();
        second.Dispose();
    }

    [TestMethod]
    public void ParseResult_CarriesTheErrorStatus()
    {
        RpcBufferPool pool = NewPool();
        RpcEnvelope envelope = CreateSingle(pool);
        RpcParseError error = new(RpcParseStatus.InvalidItem, 12, 3);

        RpcParseResult result = new(envelope, error);
        (RpcParseStatus status, RpcEnvelope deconstructed, RpcParseError deconstructedError) = result;

        Assert.AreEqual(RpcParseStatus.InvalidItem, result.Status);
        Assert.AreEqual(RpcParseStatus.InvalidItem, status);
        Assert.AreEqual(envelope, deconstructed);
        Assert.AreEqual(error, deconstructedError);
        envelope.Dispose();
    }

    [TestMethod]
    public void ParseResult_IsPayloadSuccess_NeedsSuccessAndAValidEnvelope()
    {
        RpcBufferPool pool = NewPool();
        RpcEnvelope envelope = CreateSingle(pool);
        RpcParseResult success = new(envelope, new RpcParseError(RpcParseStatus.Success, 0, -1));
        RpcParseResult failure = new(envelope, new RpcParseError(RpcParseStatus.InvalidJson, 3, -1));
        RpcParseResult ingestFailure = new(default, new RpcParseError(RpcParseStatus.PayloadTooLarge, 0, -1));
        RpcParseResult forged = new(default, default);

        Assert.IsTrue(success.IsPayloadSuccess);
        Assert.IsFalse(failure.IsPayloadSuccess);
        Assert.IsFalse(ingestFailure.IsPayloadSuccess);
        Assert.IsFalse(forged.IsPayloadSuccess, "Success with no envelope must not read as success");
        envelope.Dispose();
        Assert.IsFalse(success.IsPayloadSuccess, "a disposed envelope is not a success");
    }

    [TestMethod]
    public void ParseResult_Default_HasAnUnusableEnvelope()
    {
        RpcParseResult result = default;

        Assert.AreEqual(RpcParseStatus.Success, result.Status, "the fail-open value IsPayloadSuccess guards against");
        Assert.IsFalse(result.IsPayloadSuccess);
        Assert.IsFalse(result.Envelope.IsValid);
        Assert.ThrowsExactly<ObjectDisposedException>(() => _ = result.Envelope.Count);
    }

    private static void AssertAllThrowDisposed(RpcEnvelope envelope, string label)
    {
        List<string> failures = [];
        foreach ((string name, Action<RpcEnvelope> call) in DataMembers)
        {
            try
            {
                call(envelope);
                failures.Add($"{name}: returned");
            }
            catch (ObjectDisposedException)
            {
            }
            catch (Exception ex)
            {
                failures.Add($"{name}: {ex.GetType().Name}");
            }
        }

        Assert.IsEmpty(failures, $"{label}: {string.Join("; ", failures)}");

        // The members that must not throw on a stale handle.
        Assert.IsFalse(envelope.IsValid);
        _ = envelope.GetHashCode();
        _ = envelope.Equals(envelope);
        envelope.Dispose();
    }
}
