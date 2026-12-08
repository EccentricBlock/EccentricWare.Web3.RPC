using System.Numerics;
using EccentricWare.Web3.RPC.Buffers;
using EccentricWare.Web3.RPC.Tests.Buffers;
using static EccentricWare.Web3.RPC.Tests.Envelope.EnvelopeTestKit;

namespace EccentricWare.Web3.RPC.Tests.Envelope;

/// <summary>Arena chunk rules, the unified address space and the arena limit (§5.2, §5.5, §6.2).</summary>
[TestClass]
public sealed class RpcArenaTests
{
    private const int KiB = 1024;

    [TestMethod]
    public void RegularChunks_StartAt4KiBAndDoubleTo256KiB()
    {
        List<int> capacities = [];
        RpcArena arena = NewArena(ChunkRecordingPool(capacities), baseOffset: 100, maxArenaBytes: 8 << 20);
        for (int i = 0; i < 2000; i++)
        {
            Assert.AreEqual(RpcMessageStatus.Success, arena.Append(new byte[KiB], out _));
        }

        int[] expectedPrefix = [4 * KiB, 8 * KiB, 16 * KiB, 32 * KiB, 64 * KiB, 128 * KiB, 256 * KiB, 256 * KiB];
        CollectionAssert.AreEqual(expectedPrefix, capacities.Take(expectedPrefix.Length).ToList());
        Assert.IsTrue(capacities.Skip(6).All(c => c == 256 * KiB), "chunks stop growing at 256 KiB");
        arena.Release(keepTable: true);
    }

    [TestMethod]
    public void Chunks_TileTheVirtualSpaceFromTheBaseOffset()
    {
        // Each 3,000-byte item that opens a chunk starts at that chunk's first virtual address.
        List<int> capacities = [];
        RpcArena arena = NewArena(ChunkRecordingPool(capacities), baseOffset: 777, maxArenaBytes: 8 << 20);
        int expectedStart = 777;
        for (int i = 0; i < 100; i++)
        {
            int chunks = capacities.Count;
            Assert.AreEqual(RpcMessageStatus.Success, arena.Append(new byte[3000], out JsonRange range));
            if (capacities.Count > chunks)
            {
                Assert.AreEqual(expectedStart, range.Offset, $"chunk {chunks}");
                expectedStart += capacities[^1];
            }
        }

        Assert.IsGreaterThan(5, capacities.Count);
        arena.Release(keepTable: true);
    }

    [TestMethod]
    public void ItemOf64KiB_UsesARegularChunk()
    {
        List<int> capacities = [];
        RpcArena arena = NewArena(ChunkRecordingPool(capacities), baseOffset: 0, maxArenaBytes: 8 << 20);

        Assert.AreEqual(RpcMessageStatus.Success, arena.Append(new byte[RpcArena.DedicatedThreshold], out JsonRange first));
        CollectionAssert.AreEqual(new[] { 64 * KiB }, capacities, "a first item larger than 4 KiB starts the doubling at its own power of two");
        Assert.AreEqual(new JsonRange(0, 64 * KiB), first);

        // Exactly 64 KiB is not "over 64 KiB", so the second one also lands in a regular chunk, which then keeps filling.
        Assert.AreEqual(RpcMessageStatus.Success, arena.Append(new byte[RpcArena.DedicatedThreshold], out JsonRange second));
        Assert.AreEqual(RpcMessageStatus.Success, arena.Append("x"u8, out JsonRange third));

        CollectionAssert.AreEqual(new[] { 64 * KiB, 128 * KiB }, capacities);
        Assert.AreEqual(64 * KiB, second.Offset);
        Assert.AreEqual(128 * KiB, third.Offset);
        arena.Release(keepTable: true);
    }

    [TestMethod]
    public void ItemOver64KiB_GetsADedicatedChunkOfExactlyItsLength_AndSmallItemsContinueTheRegularChunk()
    {
        List<int> capacities = [];
        RpcArena arena = NewArena(ChunkRecordingPool(capacities), baseOffset: 10, maxArenaBytes: 8 << 20);
        Assert.AreEqual(RpcMessageStatus.Success, arena.Append("first"u8, out JsonRange first));
        byte[] large = new byte[RpcArena.DedicatedThreshold + 1];
        large.AsSpan().Fill(0x42);

        Assert.AreEqual(RpcMessageStatus.Success, arena.Append(large, out JsonRange dedicated));
        Assert.AreEqual(RpcMessageStatus.Success, arena.Append("second"u8, out JsonRange second));

        CollectionAssert.AreEqual(new[] { RpcArena.FirstChunkBytes, large.Length }, capacities);
        Assert.AreEqual(10 + RpcArena.FirstChunkBytes, dedicated.Offset, "the dedicated chunk follows the regular chunk's reserved space");
        Assert.AreEqual(first.End, second.Offset, "the regular chunk keeps filling after the dedicated one");
        Assert.IsTrue(Resolve(arena, dedicated).SequenceEqual(large));
        Assert.IsTrue(Resolve(arena, second).SequenceEqual("second"u8));
        arena.Release(keepTable: true);
    }

    [TestMethod]
    public void BinarySearch_ResolvesEveryItemAcrossManyChunks()
    {
        List<int> capacities = [];
        RpcArena arena = NewArena(ChunkRecordingPool(capacities), baseOffset: 5, maxArenaBytes: 64 << 20);
        Random random = new(1234);
        List<(JsonRange Range, byte Mark, int Length)> items = [];
        for (int i = 0; i < 400; i++)
        {
            int length = random.Next(10) == 0 ? RpcArena.DedicatedThreshold + random.Next(1, 5000) : random.Next(1, 9000);
            byte mark = (byte)(i % 250 + 1);
            byte[] bytes = new byte[length];
            bytes.AsSpan().Fill(mark);
            Assert.AreEqual(RpcMessageStatus.Success, arena.Append(bytes, out JsonRange range));
            items.Add((range, mark, length));
        }

        Assert.IsGreaterThan(20, capacities.Count);
        foreach ((JsonRange range, byte mark, int length) in items)
        {
            ReadOnlySpan<byte> bytes = Resolve(arena, range);
            Assert.AreEqual(length, bytes.Length);
            BufferAssert.All(bytes, mark);
        }

        arena.Release(keepTable: true);
    }

    [TestMethod]
    public void TryResolve_RejectsRangesOutsideOneChunksCommittedBytes()
    {
        List<int> capacities = [];
        RpcArena arena = NewArena(ChunkRecordingPool(capacities), baseOffset: 50, maxArenaBytes: 8 << 20);
        Assert.AreEqual(RpcMessageStatus.Success, arena.Append(new byte[RpcArena.FirstChunkBytes], out JsonRange fill));
        Assert.AreEqual(RpcMessageStatus.Success, arena.Append("next"u8, out JsonRange next));
        Assert.HasCount(2, capacities);

        Assert.IsFalse(arena.TryResolve(fill.End - 2, 4, out _), "crosses from chunk 0 into chunk 1");
        Assert.IsFalse(arena.TryResolve(next.Offset, 5, out _), "past chunk 1's committed bytes");
        Assert.IsFalse(arena.TryResolve(next.End, 1, out _), "reserved, never committed");
        Assert.IsFalse(arena.TryResolve(49, 1, out _), "below the arena");
        Assert.IsFalse(arena.TryResolve(-1, 1, out _));
        Assert.IsFalse(arena.TryResolve(60, -1, out _));
        Assert.IsFalse(arena.TryResolve(int.MaxValue, 1, out _));
        Assert.IsFalse(arena.TryResolve(60, int.MaxValue, out _));
        Assert.IsTrue(arena.TryResolve(fill.Offset, fill.Length, out ReadOnlySpan<byte> whole));
        Assert.AreEqual(RpcArena.FirstChunkBytes, whole.Length);
        arena.Release(keepTable: true);
    }

    [TestMethod]
    public void EmptyArena_ResolvesNothing()
    {
        RpcArena arena = NewArena(NewPool(), baseOffset: 0, maxArenaBytes: 1024);

        Assert.IsFalse(arena.TryResolve(0, 1, out _));
        Assert.IsFalse(arena.TryResolve(0, 0, out _), "the state answers empty ranges itself; the arena only maps chunk bytes");
    }

    [TestMethod]
    public void ExceedingMaxArenaBytes_GivesArenaExhausted_AtTheExactBoundary()
    {
        // 16 KiB: chunks of 4 and 8 KiB, then the next chunk is clamped from 16 KiB to the 4 KiB left.
        List<int> capacities = [];
        RpcBufferPool pool = ChunkRecordingPool(capacities);
        RpcArena arena = NewArena(pool, baseOffset: 0, maxArenaBytes: 16 * KiB);
        Assert.AreEqual(RpcMessageStatus.Success, arena.Append(new byte[4 * KiB], out _));
        Assert.AreEqual(RpcMessageStatus.Success, arena.Append(new byte[8 * KiB], out _));
        long outstanding = pool.OutstandingBytes;

        Assert.AreEqual(RpcMessageStatus.ArenaExhausted, arena.Append(new byte[4 * KiB + 1], out JsonRange refused));
        Assert.AreEqual(default, refused);
        Assert.AreEqual(outstanding, pool.OutstandingBytes, "a refusal rents nothing");
        Assert.AreEqual(RpcMessageStatus.Success, arena.Append(new byte[4 * KiB], out _));
        CollectionAssert.AreEqual(new[] { 4 * KiB, 8 * KiB, 4 * KiB }, capacities, "the third chunk is clamped to the 4 KiB left");
        Assert.AreEqual(RpcMessageStatus.ArenaExhausted, arena.Append("x"u8, out _));
        arena.Release(keepTable: true);
        Assert.AreEqual(0, pool.OutstandingBytes);
    }

    [TestMethod]
    public void Limit_CountsReservedCapacity_NotCommittedBytes()
    {
        // Pinned decision: MaxArenaBytes bounds reserved chunk capacity. The first 40 KiB item reserves a 64 KiB chunk;
        // the second needs a new chunk, and only 36 KiB of the 100 KiB limit is left, so 80 KiB of data is refused.
        List<int> capacities = [];
        RpcArena arena = NewArena(ChunkRecordingPool(capacities), baseOffset: 0, maxArenaBytes: 100 * KiB);

        Assert.AreEqual(RpcMessageStatus.Success, arena.Append(new byte[40 * KiB], out _));
        CollectionAssert.AreEqual(new[] { 64 * KiB }, capacities);
        Assert.AreEqual(RpcMessageStatus.ArenaExhausted, arena.Append(new byte[40 * KiB], out _));
        Assert.AreEqual(RpcMessageStatus.Success, arena.Append(new byte[24 * KiB], out _), "the first chunk's tail still fills");
        Assert.AreEqual(RpcMessageStatus.Success, arena.Append(new byte[36 * KiB], out _), "a chunk clamped to the room left");
        CollectionAssert.AreEqual(new[] { 64 * KiB, 36 * KiB }, capacities);
        arena.Release(keepTable: true);
    }

    [TestMethod]
    public void DedicatedItem_AtAndOverTheLimit()
    {
        int limit = RpcArena.DedicatedThreshold + 100;
        RpcArena atLimit = NewArena(NewPool(), baseOffset: 0, maxArenaBytes: limit);
        RpcBufferPool overPool = NewPool();
        RpcArena overLimit = NewArena(overPool, baseOffset: 0, maxArenaBytes: limit);

        Assert.AreEqual(RpcMessageStatus.Success, atLimit.Append(new byte[limit], out _));
        Assert.AreEqual(RpcMessageStatus.ArenaExhausted, overLimit.Append(new byte[limit + 1], out _));
        Assert.AreEqual(0, overPool.OutstandingBytes, "no chunk was rented");
        atLimit.Release(keepTable: true);
    }

    [TestMethod]
    public void ZeroLimit_RefusesEveryNonEmptyItem()
    {
        RpcArena arena = NewArena(NewPool(), baseOffset: 0, maxArenaBytes: 0);

        Assert.AreEqual(RpcMessageStatus.ArenaExhausted, arena.Append("x"u8, out _));
        Assert.AreEqual(RpcMessageStatus.Success, arena.Append([], out JsonRange empty));
        Assert.IsTrue(empty.IsEmpty);
    }

    [TestMethod]
    public void BudgetRefusal_GivesArenaExhausted()
    {
        RpcBufferPool pool = NewPool(budget: 6 * KiB);
        RpcArena arena = NewArena(pool, baseOffset: 0, maxArenaBytes: 8 << 20);
        Assert.AreEqual(RpcMessageStatus.Success, arena.Append(new byte[4 * KiB], out _));

        Assert.AreEqual(RpcMessageStatus.ArenaExhausted, arena.Append("x"u8, out _), "the 8 KiB chunk exceeds the budget");
        Assert.AreEqual(4 * KiB, pool.OutstandingBytes, "only the first chunk");
        arena.Release(keepTable: true);
        Assert.AreEqual(0, pool.OutstandingBytes);
    }

    [TestMethod]
    public void AddressSpace_StaysBelow2To30()
    {
        // MaxPayloadBytes + MaxArenaBytes < 2^30 (§5.2); the arena enforces it even with an unvalidated limit.
        int baseOffset = RpcArena.AddressSpaceEnd - 100;
        RpcArena arena = NewArena(NewPool(), baseOffset, maxArenaBytes: 8 << 20);

        Assert.AreEqual(RpcMessageStatus.ArenaExhausted, arena.Append(new byte[101], out _), "the limit is the 100 bytes left");
        Assert.AreEqual(RpcMessageStatus.Success, arena.Append(new byte[100], out JsonRange range));
        Assert.AreEqual(RpcArena.AddressSpaceEnd, range.End);
        Assert.AreEqual(RpcMessageStatus.ArenaExhausted, arena.Append("x"u8, out _));
        arena.Release(keepTable: true);

        RpcArena beyond = NewArena(NewPool(), RpcArena.AddressSpaceEnd + 5, maxArenaBytes: 8 << 20);
        Assert.AreEqual(RpcMessageStatus.ArenaExhausted, beyond.Append("x"u8, out _), "no space is left");
    }

    [TestMethod]
    public void ReserveAndCommit_KeepOnlyTheCommittedBytes()
    {
        RpcArena arena = NewArena(NewPool(), baseOffset: 0, maxArenaBytes: 8 << 20);

        Assert.AreEqual(RpcMessageStatus.Success, arena.Reserve(10, out Span<byte> destination));
        Assert.AreEqual(10, destination.Length);
        "abc"u8.CopyTo(destination);
        JsonRange first = arena.Commit(3);
        Assert.AreEqual(RpcMessageStatus.Success, arena.Append("def"u8, out JsonRange second));

        Assert.AreEqual(new JsonRange(0, 3), first);
        Assert.AreEqual(new JsonRange(3, 3), second, "the next item starts at the committed end");
        Assert.IsTrue(Resolve(arena, new JsonRange(0, 6)).SequenceEqual("abcdef"u8));
        arena.Release(keepTable: true);
    }

    [TestMethod]
    public void Commit_BeyondTheReservation_Throws()
    {
        RpcArena arena = NewArena(NewPool(), baseOffset: 0, maxArenaBytes: 8 << 20);
        Assert.AreEqual(RpcMessageStatus.Success, arena.Reserve(4, out _));

        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => arena.Commit(5));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => arena.Commit(-1));
        Assert.AreEqual(new JsonRange(0, 4), arena.Commit(4));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => arena.Commit(1), "a reservation commits once");
        Assert.AreEqual(default, arena.Commit(0));
        arena.Release(keepTable: true);
    }

    [TestMethod]
    public void NegativeLength_GivesArenaExhaustedWithoutThrowing()
    {
        RpcArena arena = NewArena(NewPool(), baseOffset: 0, maxArenaBytes: 8 << 20);

        Assert.AreEqual(RpcMessageStatus.ArenaExhausted, arena.Reserve(-1, out Span<byte> destination));
        Assert.IsTrue(destination.IsEmpty);
        Assert.AreEqual(RpcMessageStatus.ArenaExhausted, arena.Reserve(int.MinValue, out _));
    }

    [TestMethod]
    public void Release_ReturnsEveryChunkAndTheArenaIsReusable()
    {
        List<int> capacities = [];
        RecordingArrayPool<byte> recording = new(RecordLength(capacities));
        RpcBufferPool pool = NewPool(smallPool: recording, poison: true);
        RpcArena arena = NewArena(pool, baseOffset: 0, maxArenaBytes: 8 << 20);
        for (int i = 0; i < 20; i++)
        {
            Assert.AreEqual(RpcMessageStatus.Success, arena.Append(new byte[5000], out _));
        }

        Assert.AreEqual(RpcMessageStatus.Success, arena.Append(new byte[RpcArena.DedicatedThreshold + 1], out _));
        int chunks = capacities.Count;

        arena.Release(keepTable: true);

        Assert.AreEqual(0, pool.OutstandingBytes);
        Assert.HasCount(chunks, recording.Returns);
        foreach ((byte[] _, byte[] snapshot) in recording.Returns)
        {
            BufferAssert.All(snapshot, RpcBufferPool.PoisonByte);
        }

        // Configure throws while chunks remain, so the table is empty.
        arena.Configure(0, 8 << 20);
        Assert.AreEqual(RpcMessageStatus.Success, arena.Append("again"u8, out JsonRange again));
        Assert.AreEqual(new JsonRange(0, 5), again);
        Assert.AreEqual(RpcArena.FirstChunkBytes, capacities[^1], "growth restarts at 4 KiB");
        arena.Release(keepTable: true);
    }

    [TestMethod]
    public void Configure_WithChunks_Throws()
    {
        RpcArena arena = NewArena(NewPool(), baseOffset: 0, maxArenaBytes: 8 << 20);
        Assert.AreEqual(RpcMessageStatus.Success, arena.Append("x"u8, out _));

        Assert.ThrowsExactly<InvalidOperationException>(() => arena.Configure(10, 8 << 20));
        arena.Release(keepTable: true);
    }

    [TestMethod]
    public void State_AttachAfterArenaUse_Throws()
    {
        RpcBufferPool pool = NewPool();
        EnvelopeState state = EnvelopeState.Rent(pool, RpcDirection.ClientToServer, Context, DefaultMaxArenaBytes);
        Assert.AreEqual(RpcMessageStatus.Success, state.Arena.Append("x"u8, out _));

        Assert.ThrowsExactly<InvalidOperationException>(() => state.AttachBorrowedPayload(new byte[4], 0, 4));
        state.CreateEnvelope().Dispose();
        Assert.AreEqual(0, pool.OutstandingBytes);
    }

    [TestMethod]
    public void State_InvalidAttachments_Throw()
    {
        RpcBufferPool pool = NewPool();
        EnvelopeState state = EnvelopeState.Rent(pool, RpcDirection.ClientToServer, Context, DefaultMaxArenaBytes);

        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => state.AttachBorrowedPayload(new byte[4], 2, 3));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => state.AttachBorrowedPayload(new byte[4], 5, 0));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => state.AttachBorrowedPayload(new byte[4], 0, -1));
        Assert.ThrowsExactly<ArgumentNullException>(() => state.AttachBorrowedPayload(null!, 0, 0));
        state.AttachBorrowedPayload(new byte[4], 1, 3);
        Assert.ThrowsExactly<InvalidOperationException>(() => state.AttachBorrowedPayload(new byte[4], 0, 4), "one payload per state");
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => EnvelopeState.Rent(pool, RpcDirection.ClientToServer, Context, -1));
        state.CreateEnvelope().Dispose();
    }

    // A pool whose small pool records each requested length: the arena requests exactly each chunk's capacity.
    private static RpcBufferPool ChunkRecordingPool(List<int> capacities) =>
        NewPool(smallPool: new RecordingArrayPool<byte>(RecordLength(capacities)));

    private static Func<int, int> RecordLength(List<int> capacities) => length =>
    {
        capacities.Add(length);
        return (int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(length, 16));
    };

    private static RpcArena NewArena(RpcBufferPool pool, int baseOffset, int maxArenaBytes)
    {
        RpcArena arena = new(pool);
        arena.Configure(baseOffset, maxArenaBytes);
        return arena;
    }

    private static ReadOnlySpan<byte> Resolve(RpcArena arena, JsonRange range)
    {
        Assert.IsTrue(arena.TryResolve(range.Offset, range.Length, out ReadOnlySpan<byte> bytes), $"({range.Offset}, {range.Length})");
        return bytes;
    }
}
