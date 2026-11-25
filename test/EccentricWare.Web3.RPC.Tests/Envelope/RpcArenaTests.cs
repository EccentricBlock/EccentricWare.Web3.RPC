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
        RpcArena arena = NewArena(NewPool(), baseOffset: 100, maxArenaBytes: 8 << 20);
        List<int> capacities = [];
        for (int i = 0; i < 2000; i++)
        {
            Assert.AreEqual(RpcMessageStatus.Success, arena.TryAppend(new byte[KiB], out _));
        }

        for (int i = 0; i < arena.ChunkCount; i++)
        {
            capacities.Add(arena.GetChunk(i).Capacity);
        }

        int[] expectedPrefix = [4 * KiB, 8 * KiB, 16 * KiB, 32 * KiB, 64 * KiB, 128 * KiB, 256 * KiB, 256 * KiB];
        CollectionAssert.AreEqual(expectedPrefix, capacities.Take(expectedPrefix.Length).ToList());
        Assert.IsTrue(capacities.Skip(6).All(c => c == 256 * KiB), "chunks stop growing at 256 KiB");
        arena.Release();
    }

    [TestMethod]
    public void Chunks_TileTheVirtualSpaceFromTheBaseOffset()
    {
        RpcArena arena = NewArena(NewPool(), baseOffset: 777, maxArenaBytes: 8 << 20);
        for (int i = 0; i < 100; i++)
        {
            Assert.AreEqual(RpcMessageStatus.Success, arena.TryAppend(new byte[3000], out _));
        }

        int expectedStart = 777;
        for (int i = 0; i < arena.ChunkCount; i++)
        {
            RpcArena.Chunk chunk = arena.GetChunk(i);
            Assert.AreEqual(expectedStart, chunk.VirtualStart, $"chunk {i}");
            expectedStart += chunk.Capacity;
        }

        Assert.AreEqual(expectedStart - 777, arena.Reserved);
        arena.Release();
    }

    [TestMethod]
    public void ItemOf64KiB_UsesARegularChunk()
    {
        RpcArena arena = NewArena(NewPool(), baseOffset: 0, maxArenaBytes: 8 << 20);

        Assert.AreEqual(RpcMessageStatus.Success, arena.TryAppend(new byte[RpcArena.DedicatedThreshold], out JsonRange first));
        Assert.AreEqual(1, arena.ChunkCount);
        Assert.AreEqual(64 * KiB, arena.GetChunk(0).Capacity, "a first item larger than 4 KiB starts the doubling at its own power of two");
        Assert.AreEqual(new JsonRange(0, 64 * KiB), first);

        // Exactly 64 KiB is not "over 64 KiB", so the second one also lands in a regular chunk, which then keeps filling.
        Assert.AreEqual(RpcMessageStatus.Success, arena.TryAppend(new byte[RpcArena.DedicatedThreshold], out JsonRange second));
        Assert.AreEqual(RpcMessageStatus.Success, arena.TryAppend("x"u8, out JsonRange third));

        Assert.AreEqual(2, arena.ChunkCount);
        Assert.AreEqual(128 * KiB, arena.GetChunk(1).Capacity);
        Assert.AreEqual(64 * KiB, second.Offset);
        Assert.AreEqual(128 * KiB, third.Offset);
        arena.Release();
    }

    [TestMethod]
    public void ItemOver64KiB_GetsADedicatedChunkOfExactlyItsLength_AndSmallItemsContinueTheRegularChunk()
    {
        RpcArena arena = NewArena(NewPool(), baseOffset: 10, maxArenaBytes: 8 << 20);
        Assert.AreEqual(RpcMessageStatus.Success, arena.TryAppend("first"u8, out JsonRange first));
        byte[] large = new byte[RpcArena.DedicatedThreshold + 1];
        large.AsSpan().Fill(0x42);

        Assert.AreEqual(RpcMessageStatus.Success, arena.TryAppend(large, out JsonRange dedicated));
        Assert.AreEqual(RpcMessageStatus.Success, arena.TryAppend("second"u8, out JsonRange second));

        Assert.AreEqual(2, arena.ChunkCount);
        RpcArena.Chunk dedicatedChunk = arena.GetChunk(1);
        Assert.AreEqual(large.Length, dedicatedChunk.Capacity);
        Assert.AreEqual(large.Length, dedicatedChunk.Used);
        Assert.AreEqual(10 + RpcArena.FirstChunkBytes, dedicated.Offset, "the dedicated chunk follows the regular chunk's reserved space");
        Assert.AreEqual(first.End, second.Offset, "the regular chunk keeps filling after the dedicated one");
        Assert.IsTrue(Resolve(arena, dedicated).SequenceEqual(large));
        Assert.IsTrue(Resolve(arena, second).SequenceEqual("second"u8));
        arena.Release();
    }

    [TestMethod]
    public void BinarySearch_ResolvesEveryItemAcrossManyChunks()
    {
        RpcArena arena = NewArena(NewPool(), baseOffset: 5, maxArenaBytes: 64 << 20);
        Random random = new(1234);
        List<(JsonRange Range, byte Mark, int Length)> items = [];
        for (int i = 0; i < 400; i++)
        {
            int length = random.Next(10) == 0 ? RpcArena.DedicatedThreshold + random.Next(1, 5000) : random.Next(1, 9000);
            byte mark = (byte)(i % 250 + 1);
            byte[] bytes = new byte[length];
            bytes.AsSpan().Fill(mark);
            Assert.AreEqual(RpcMessageStatus.Success, arena.TryAppend(bytes, out JsonRange range));
            items.Add((range, mark, length));
        }

        Assert.IsGreaterThan(20, arena.ChunkCount);
        foreach ((JsonRange range, byte mark, int length) in items)
        {
            ReadOnlySpan<byte> bytes = Resolve(arena, range);
            Assert.AreEqual(length, bytes.Length);
            BufferAssert.All(bytes, mark);
        }

        arena.Release();
    }

    [TestMethod]
    public void TryResolve_RejectsRangesOutsideOneChunksCommittedBytes()
    {
        RpcArena arena = NewArena(NewPool(), baseOffset: 50, maxArenaBytes: 8 << 20);
        Assert.AreEqual(RpcMessageStatus.Success, arena.TryAppend(new byte[RpcArena.FirstChunkBytes], out JsonRange fill));
        Assert.AreEqual(RpcMessageStatus.Success, arena.TryAppend("next"u8, out JsonRange next));
        Assert.AreEqual(2, arena.ChunkCount);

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
        arena.Release();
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
        RpcBufferPool pool = NewPool();
        RpcArena arena = NewArena(pool, baseOffset: 0, maxArenaBytes: 16 * KiB);
        Assert.AreEqual(RpcMessageStatus.Success, arena.TryAppend(new byte[4 * KiB], out _));
        Assert.AreEqual(RpcMessageStatus.Success, arena.TryAppend(new byte[8 * KiB], out _));
        long outstanding = pool.OutstandingBytes;

        Assert.AreEqual(RpcMessageStatus.ArenaExhausted, arena.TryAppend(new byte[4 * KiB + 1], out JsonRange refused));
        Assert.AreEqual(default, refused);
        Assert.AreEqual(outstanding, pool.OutstandingBytes, "a refusal rents nothing");
        Assert.AreEqual(RpcMessageStatus.Success, arena.TryAppend(new byte[4 * KiB], out _));
        Assert.AreEqual(16 * KiB, arena.Reserved);
        Assert.AreEqual(RpcMessageStatus.ArenaExhausted, arena.TryAppend("x"u8, out _));
        arena.Release();
        Assert.AreEqual(0, pool.OutstandingBytes);
    }

    [TestMethod]
    public void Limit_CountsReservedCapacity_NotCommittedBytes()
    {
        // Pinned decision: MaxArenaBytes bounds reserved chunk capacity. The first 40 KiB item reserves a 64 KiB chunk;
        // the second needs a new chunk, and only 36 KiB of the 100 KiB limit is left, so 80 KiB of data is refused.
        RpcArena arena = NewArena(NewPool(), baseOffset: 0, maxArenaBytes: 100 * KiB);

        Assert.AreEqual(RpcMessageStatus.Success, arena.TryAppend(new byte[40 * KiB], out _));
        Assert.AreEqual(64 * KiB, arena.Reserved);
        Assert.AreEqual(RpcMessageStatus.ArenaExhausted, arena.TryAppend(new byte[40 * KiB], out _));
        Assert.AreEqual(RpcMessageStatus.Success, arena.TryAppend(new byte[24 * KiB], out _), "the first chunk's tail still fills");
        Assert.AreEqual(RpcMessageStatus.Success, arena.TryAppend(new byte[36 * KiB], out _), "a chunk clamped to the room left");
        Assert.AreEqual(100 * KiB, arena.Reserved);
        arena.Release();
    }

    [TestMethod]
    public void DedicatedItem_AtAndOverTheLimit()
    {
        int limit = RpcArena.DedicatedThreshold + 100;
        RpcArena atLimit = NewArena(NewPool(), baseOffset: 0, maxArenaBytes: limit);
        RpcArena overLimit = NewArena(NewPool(), baseOffset: 0, maxArenaBytes: limit);

        Assert.AreEqual(RpcMessageStatus.Success, atLimit.TryAppend(new byte[limit], out _));
        Assert.AreEqual(RpcMessageStatus.ArenaExhausted, overLimit.TryAppend(new byte[limit + 1], out _));
        Assert.AreEqual(0, overLimit.ChunkCount);
        atLimit.Release();
    }

    [TestMethod]
    public void ZeroLimit_RefusesEveryNonEmptyItem()
    {
        RpcArena arena = NewArena(NewPool(), baseOffset: 0, maxArenaBytes: 0);

        Assert.AreEqual(RpcMessageStatus.ArenaExhausted, arena.TryAppend("x"u8, out _));
        Assert.AreEqual(RpcMessageStatus.Success, arena.TryAppend([], out JsonRange empty));
        Assert.IsTrue(empty.IsEmpty);
    }

    [TestMethod]
    public void BudgetRefusal_GivesArenaExhausted()
    {
        RpcBufferPool pool = NewPool(budget: 6 * KiB);
        RpcArena arena = NewArena(pool, baseOffset: 0, maxArenaBytes: 8 << 20);
        Assert.AreEqual(RpcMessageStatus.Success, arena.TryAppend(new byte[4 * KiB], out _));

        Assert.AreEqual(RpcMessageStatus.ArenaExhausted, arena.TryAppend("x"u8, out _), "the 8 KiB chunk exceeds the budget");
        Assert.AreEqual(4 * KiB, pool.OutstandingBytes);
        Assert.AreEqual(1, arena.ChunkCount);
        arena.Release();
        Assert.AreEqual(0, pool.OutstandingBytes);
    }

    [TestMethod]
    public void AddressSpace_StaysBelow2To30()
    {
        // MaxPayloadBytes + MaxArenaBytes < 2^30 (§5.2); the arena enforces it even with an unvalidated limit.
        int baseOffset = RpcArena.AddressSpaceEnd - 100;
        RpcArena arena = NewArena(NewPool(), baseOffset, maxArenaBytes: 8 << 20);

        Assert.AreEqual(100, arena.Limit);
        Assert.AreEqual(RpcMessageStatus.Success, arena.TryAppend(new byte[100], out JsonRange range));
        Assert.AreEqual(RpcArena.AddressSpaceEnd, range.End);
        Assert.AreEqual(RpcMessageStatus.ArenaExhausted, arena.TryAppend("x"u8, out _));
        arena.Release();

        RpcArena beyond = NewArena(NewPool(), RpcArena.AddressSpaceEnd + 5, maxArenaBytes: 8 << 20);
        Assert.AreEqual(0, beyond.Limit);
    }

    [TestMethod]
    public void ReserveAndCommit_KeepOnlyTheCommittedBytes()
    {
        RpcArena arena = NewArena(NewPool(), baseOffset: 0, maxArenaBytes: 8 << 20);

        Assert.AreEqual(RpcMessageStatus.Success, arena.TryReserve(10, out Span<byte> destination));
        Assert.AreEqual(10, destination.Length);
        "abc"u8.CopyTo(destination);
        JsonRange first = arena.Commit(3);
        Assert.AreEqual(RpcMessageStatus.Success, arena.TryAppend("def"u8, out JsonRange second));

        Assert.AreEqual(new JsonRange(0, 3), first);
        Assert.AreEqual(new JsonRange(3, 3), second, "the next item starts at the committed end");
        Assert.IsTrue(Resolve(arena, new JsonRange(0, 6)).SequenceEqual("abcdef"u8));
        arena.Release();
    }

    [TestMethod]
    public void Commit_BeyondTheReservation_Throws()
    {
        RpcArena arena = NewArena(NewPool(), baseOffset: 0, maxArenaBytes: 8 << 20);
        Assert.AreEqual(RpcMessageStatus.Success, arena.TryReserve(4, out _));

        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => arena.Commit(5));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => arena.Commit(-1));
        Assert.AreEqual(new JsonRange(0, 4), arena.Commit(4));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => arena.Commit(1), "a reservation commits once");
        Assert.AreEqual(default, arena.Commit(0));
        arena.Release();
    }

    [TestMethod]
    public void NegativeLength_GivesArenaExhaustedWithoutThrowing()
    {
        RpcArena arena = NewArena(NewPool(), baseOffset: 0, maxArenaBytes: 8 << 20);

        Assert.AreEqual(RpcMessageStatus.ArenaExhausted, arena.TryReserve(-1, out Span<byte> destination));
        Assert.IsTrue(destination.IsEmpty);
        Assert.AreEqual(RpcMessageStatus.ArenaExhausted, arena.TryReserve(int.MinValue, out _));
    }

    [TestMethod]
    public void Release_ReturnsEveryChunkAndTheArenaIsReusable()
    {
        RecordingArrayPool<byte> recording = new();
        RpcBufferPool pool = NewPool(smallPool: recording, poison: true);
        RpcArena arena = NewArena(pool, baseOffset: 0, maxArenaBytes: 8 << 20);
        for (int i = 0; i < 20; i++)
        {
            Assert.AreEqual(RpcMessageStatus.Success, arena.TryAppend(new byte[5000], out _));
        }

        Assert.AreEqual(RpcMessageStatus.Success, arena.TryAppend(new byte[RpcArena.DedicatedThreshold + 1], out _));
        int chunks = arena.ChunkCount;

        arena.Release();

        Assert.AreEqual(0, pool.OutstandingBytes);
        Assert.AreEqual(0, arena.ChunkCount);
        Assert.AreEqual(0, arena.Reserved);
        Assert.HasCount(chunks, recording.Returns);
        foreach ((byte[] _, byte[] snapshot) in recording.Returns)
        {
            BufferAssert.All(snapshot, RpcBufferPool.PoisonByte);
        }

        arena.Configure(0, 8 << 20);
        Assert.AreEqual(RpcMessageStatus.Success, arena.TryAppend("again"u8, out JsonRange again));
        Assert.AreEqual(new JsonRange(0, 5), again);
        Assert.AreEqual(RpcArena.FirstChunkBytes, arena.GetChunk(0).Capacity, "growth restarts at 4 KiB");
        arena.Release();
    }

    [TestMethod]
    public void Configure_WithChunks_Throws()
    {
        RpcArena arena = NewArena(NewPool(), baseOffset: 0, maxArenaBytes: 8 << 20);
        Assert.AreEqual(RpcMessageStatus.Success, arena.TryAppend("x"u8, out _));

        Assert.ThrowsExactly<InvalidOperationException>(() => arena.Configure(10, 8 << 20));
        arena.Release();
    }

    [TestMethod]
    public void State_AttachAfterArenaUse_Throws()
    {
        RpcBufferPool pool = NewPool();
        EnvelopeState state = EnvelopeState.Rent(pool, RpcDirection.ClientToServer, Context, DefaultMaxArenaBytes);
        Assert.AreEqual(RpcMessageStatus.Success, state.Arena.TryAppend("x"u8, out _));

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
