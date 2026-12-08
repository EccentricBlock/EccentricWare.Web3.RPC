using System.Text;
using System.Text.Json;
using EccentricWare.Web3.RPC.Buffers;

namespace EccentricWare.Web3.RPC.Tests.Buffers;

[TestClass]
public sealed class PooledBufferWriterTests
{
    private const int MiB = 1 << 20;

    [TestMethod]
    public void Constructor_NullPool_Throws()
    {
        Assert.ThrowsExactly<ArgumentNullException>(() => new PooledBufferWriter(null!));
    }

    [TestMethod]
    public void New_RentsNothing()
    {
        RpcBufferPool pool = new(poisonReturnedBuffers: false);
        using PooledBufferWriter writer = new(pool);

        Assert.AreEqual(0, writer.WrittenCount);
        Assert.IsTrue(writer.WrittenSpan.IsEmpty);
        Assert.AreEqual(0, pool.OutstandingBytes);
    }

    [TestMethod]
    [DataRow(0, 1)]
    [DataRow(1, 1)]
    [DataRow(300, 300)]
    public void GetSpan_ReturnsAtLeastHint(int sizeHint, int minimum)
    {
        List<int> rented = [];
        RecordingArrayPool<byte> small = new(length =>
        {
            rented.Add((int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)Math.Max(length, 16)));
            return rented[^1];
        });
        RpcBufferPool pool = new(poisonReturnedBuffers: false, smallPool: small);
        using PooledBufferWriter writer = new(pool);

        Span<byte> span = writer.GetSpan(sizeHint);

        Assert.IsGreaterThanOrEqualTo(minimum, span.Length);
        Assert.HasCount(1, rented, "exactly one buffer");
        Assert.IsGreaterThanOrEqualTo(256, rented[0], "the first buffer is at least 256 bytes");
        Assert.AreEqual(rented[0], pool.OutstandingBytes, "the budget charges that buffer alone");
    }

    [TestMethod]
    public void GetMemoryAndAdvance_AppendBytes()
    {
        using PooledBufferWriter writer = new(new RpcBufferPool(poisonReturnedBuffers: false));

        "abc"u8.CopyTo(writer.GetSpan(3));
        writer.Advance(3);
        "de"u8.CopyTo(writer.GetMemory(2).Span);
        writer.Advance(2);

        Assert.AreEqual(5, writer.WrittenCount);
        Assert.AreEqual("abcde", Encoding.UTF8.GetString(writer.WrittenSpan));
    }

    [TestMethod]
    public void Growth_PreservesEveryByte()
    {
        List<int> rented = [];
        RecordingArrayPool<byte> small = new(length =>
        {
            rented.Add((int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)Math.Max(length, 16)));
            return rented[^1];
        });
        RpcBufferPool pool = new(poisonReturnedBuffers: true, smallPool: small);
        using PooledBufferWriter writer = new(pool);
        Random random = new(1234);
        byte[] expected = new byte[300_000];
        random.NextBytes(expected);

        int offset = 0;
        while (offset < expected.Length)
        {
            int chunk = Math.Min(random.Next(1, 5000), expected.Length - offset);
            expected.AsSpan(offset, chunk).CopyTo(writer.GetSpan(chunk));
            writer.Advance(chunk);
            offset += chunk;
        }

        Assert.IsTrue(writer.WrittenSpan.SequenceEqual(expected));
        Assert.AreEqual(rented[^1], pool.OutstandingBytes, "Outgrown buffers are returned.");
        Assert.HasCount(rented.Count - 1, small.Returns);
    }

    [TestMethod]
    public void Growth_IntoLargeBuffers_PreservesBytesAndAccounting()
    {
        RpcBufferPool pool = new(poisonReturnedBuffers: false);
        using PooledBufferWriter writer = new(pool);
        byte[] block = new byte[64 * 1024];
        for (int i = 0; i < 48; i++)
        {
            block.AsSpan().Fill((byte)i);
            block.CopyTo(writer.GetSpan(block.Length));
            writer.Advance(block.Length);
        }

        Assert.AreEqual(3 * MiB, writer.WrittenCount);
        Assert.AreEqual(4 * MiB, pool.OutstandingBytes, "one 4 MiB buffer; outgrown buffers are returned");
        for (int i = 0; i < 48; i++)
        {
            BufferAssert.All(writer.WrittenSpan.Slice(i * block.Length, block.Length), (byte)i);
        }
    }

    [TestMethod]
    public void Growth_ReturnsOldBufferWithUsedRegionZeroed()
    {
        RecordingArrayPool<byte> small = new();
        RpcBufferPool pool = new(poisonReturnedBuffers: false, smallPool: small);
        using PooledBufferWriter writer = new(pool);
        writer.GetSpan(256).Fill(0xAA);
        writer.Advance(256);

        writer.GetSpan(1);

        byte[] snapshot = small.Returns.Single().Snapshot;
        Assert.HasCount(256, snapshot);
        BufferAssert.All(snapshot.AsSpan(), (byte)0);
    }

    [TestMethod]
    public void UsedAsIBufferWriter_ByUtf8JsonWriter_ProducesJson()
    {
        using PooledBufferWriter writer = new(new RpcBufferPool(poisonReturnedBuffers: true));
        using (Utf8JsonWriter json = new(writer))
        {
            json.WriteStartObject();
            json.WriteString("jsonrpc", "2.0");
            json.WriteNumber("id", 1);
            json.WriteEndObject();
        }

        Assert.AreEqual("{\"jsonrpc\":\"2.0\",\"id\":1}", Encoding.UTF8.GetString(writer.WrittenSpan));
    }

    [TestMethod]
    [DataRow(-1)]
    [DataRow(int.MinValue)]
    public void Advance_Negative_Throws(int count)
    {
        using PooledBufferWriter writer = new(new RpcBufferPool(poisonReturnedBuffers: false));
        writer.GetSpan(10);

        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => writer.Advance(count));
        Assert.AreEqual(0, writer.WrittenCount);
    }

    [TestMethod]
    public void Advance_PastFreeSpace_Throws()
    {
        using PooledBufferWriter writer = new(new RpcBufferPool(poisonReturnedBuffers: false));
        int free = writer.GetSpan(10).Length;
        writer.Advance(5);

        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => writer.Advance(free - 4));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => writer.Advance(int.MaxValue));
        Assert.AreEqual(5, writer.WrittenCount);
    }

    [TestMethod]
    public void Advance_BeforeAnyBuffer_ZeroIsAllowedAndOneThrows()
    {
        using PooledBufferWriter writer = new(new RpcBufferPool(poisonReturnedBuffers: false));

        writer.Advance(0);

        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => writer.Advance(1));
    }

    [TestMethod]
    public void GetSpanAndGetMemory_NegativeHint_Throws()
    {
        using PooledBufferWriter writer = new(new RpcBufferPool(poisonReturnedBuffers: false));

        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => writer.GetSpan(-1));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => writer.GetMemory(-1));
    }

    [TestMethod]
    public void BudgetRefusal_ThrowsOnPublicPathAndReturnsFalseOnTryPath()
    {
        RpcBufferPool pool = new(poisonReturnedBuffers: false, maxOutstandingBytes: 1024);
        using PooledBufferWriter writer = new(pool);
        writer.GetSpan(200).Fill(0x11);
        writer.Advance(200);
        long outstanding = pool.OutstandingBytes;

        Assert.ThrowsExactly<InsufficientMemoryException>(() => writer.GetSpan(2000));
        Assert.ThrowsExactly<InsufficientMemoryException>(() => writer.GetMemory(2000));
        Assert.IsFalse(writer.TryGetSpan(2000, out Span<byte> refused));

        Assert.IsTrue(refused.IsEmpty);
        Assert.AreEqual(outstanding, pool.OutstandingBytes);
        Assert.AreEqual(200, writer.WrittenCount);
        BufferAssert.All(writer.WrittenSpan, (byte)0x11);

        Assert.IsTrue(writer.TryGetSpan(10, out Span<byte> span), "The writer stays usable after a refusal.");
        Assert.IsGreaterThanOrEqualTo(10, span.Length);
    }

    [TestMethod]
    public void Growth_ChargesOldAndNewBuffersTogether()
    {
        // Growing from 256 to 512 holds both buffers for a moment: 768 bytes.
        RpcBufferPool exact = new(poisonReturnedBuffers: false, maxOutstandingBytes: 768);
        using PooledBufferWriter fits = new(exact);
        fits.Advance(fits.GetSpan(256).Length);
        Assert.IsTrue(fits.TryGetSpan(1, out _));
        Assert.AreEqual(512, exact.OutstandingBytes);

        RpcBufferPool tight = new(poisonReturnedBuffers: false, maxOutstandingBytes: 767);
        using PooledBufferWriter refused = new(tight);
        refused.Advance(refused.GetSpan(256).Length);
        Assert.IsFalse(refused.TryGetSpan(1, out _));
        Assert.AreEqual(256, tight.OutstandingBytes);
    }

    [TestMethod]
    [DataRow(int.MaxValue)]
    [DataRow((1 << 30) - 9)]
    [DataRow(1 << 30)]
    public void TryGetSpan_HugeHint_RefusesWithoutOverflow(int sizeHint)
    {
        RpcBufferPool pool = new(poisonReturnedBuffers: false, maxOutstandingBytes: MiB);
        using PooledBufferWriter writer = new(pool);
        writer.GetSpan(10);
        writer.Advance(10);

        Assert.IsFalse(writer.TryGetSpan(sizeHint, out _));
        Assert.ThrowsExactly<InsufficientMemoryException>(() => writer.GetSpan(sizeHint));
        Assert.AreEqual(10, writer.WrittenCount);
        Assert.AreEqual(256, pool.OutstandingBytes);
    }

    [TestMethod]
    public void Reset_ZeroesWrittenBytesAndKeepsBuffer()
    {
        RpcBufferPool pool = new(poisonReturnedBuffers: false);
        using PooledBufferWriter writer = new(pool);
        writer.GetSpan(100).Slice(0, 100).Fill(0xFF);
        writer.Advance(100);
        long outstanding = pool.OutstandingBytes;

        writer.Reset();

        Assert.AreEqual(0, writer.WrittenCount);
        Assert.AreEqual(outstanding, pool.OutstandingBytes);
        BufferAssert.All(writer.GetSpan(100).Slice(0, 100), (byte)0);
    }

    [TestMethod]
    public void Reset_ClearOnReturnOff_LeavesBytes()
    {
        using PooledBufferWriter writer = new(new RpcBufferPool(poisonReturnedBuffers: false, clearOnReturn: false));
        writer.GetSpan(100).Slice(0, 100).Fill(0xFF);
        writer.Advance(100);

        writer.Reset();

        BufferAssert.All(writer.GetSpan(100).Slice(0, 100), (byte)0xFF);
    }

    [TestMethod]
    public void Dispose_ReturnsBufferAndReleasesBudget()
    {
        RecordingArrayPool<byte> small = new();
        RpcBufferPool pool = new(poisonReturnedBuffers: true, smallPool: small);
        PooledBufferWriter writer = new(pool);
        writer.GetSpan(10).Fill(0x22);
        writer.Advance(10);

        writer.Dispose();

        Assert.AreEqual(0, pool.OutstandingBytes);
        BufferAssert.All(small.Returns.Single().Snapshot.AsSpan(), RpcBufferPool.PoisonByte);
    }

    [TestMethod]
    public void Dispose_Twice_ReturnsBufferOnce()
    {
        RecordingArrayPool<byte> small = new();
        RpcBufferPool pool = new(poisonReturnedBuffers: false, smallPool: small);
        PooledBufferWriter writer = new(pool);
        writer.GetSpan(10);

        writer.Dispose();
        writer.Dispose();

        Assert.HasCount(1, small.Returns);
        Assert.AreEqual(0, pool.OutstandingBytes);
    }

    [TestMethod]
    public void Dispose_NeverWritten_ReturnsNothing()
    {
        RecordingArrayPool<byte> small = new();
        RpcBufferPool pool = new(poisonReturnedBuffers: false, smallPool: small);
        PooledBufferWriter writer = new(pool);

        writer.Dispose();

        Assert.IsEmpty(small.Returns);
        Assert.AreEqual(0, pool.OutstandingBytes);
    }

    [TestMethod]
    [DoNotParallelize]
    public void LeakedWriter_FinaliserReturnsBufferAndBudget()
    {
        RecordingArrayPool<byte> small = new();
        RpcBufferPool pool = new(poisonReturnedBuffers: false, smallPool: small);
        LeakWriter(pool);
        LeakWriterWithNullPool();
        Assert.AreEqual(256, pool.OutstandingBytes);

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.AreEqual(0, pool.OutstandingBytes);
        Assert.HasCount(1, small.Returns);
        BufferAssert.All(small.Returns[0].Snapshot.AsSpan(0, 100), (byte)0);
    }

    [TestMethod]
    [DoNotParallelize]
    public void LeakedWriter_PoolReturnThrows_FinaliserContainsItAndBudgetIsReleased()
    {
        // An exception escaping a finaliser would end the test host, so reaching the asserts is the main check.
        RecordingArrayPool<byte> small = new();
        RpcBufferPool pool = new(poisonReturnedBuffers: false, smallPool: small);
        LeakWriter(pool);
        small.ReturnFailure = new InvalidOperationException("pool fault");

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.HasCount(1, small.Returns);
        Assert.AreEqual(0, pool.OutstandingBytes);
    }

    [TestMethod]
    public void AfterDispose_EveryMemberThrows()
    {
        PooledBufferWriter writer = new(new RpcBufferPool(poisonReturnedBuffers: false));
        writer.GetSpan(10);
        writer.Dispose();

        Assert.ThrowsExactly<ObjectDisposedException>(() => writer.GetSpan());
        Assert.ThrowsExactly<ObjectDisposedException>(() => writer.GetMemory());
        Assert.ThrowsExactly<ObjectDisposedException>(() => writer.Advance(0));
        Assert.ThrowsExactly<ObjectDisposedException>(() => writer.WrittenCount);
        Assert.ThrowsExactly<ObjectDisposedException>(() => writer.WrittenSpan.Length);
        Assert.ThrowsExactly<ObjectDisposedException>(writer.Reset);
        Assert.ThrowsExactly<ObjectDisposedException>(() => writer.TryGetSpan(1, out _));
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void LeakWriter(RpcBufferPool pool)
    {
        PooledBufferWriter writer = new(pool);
        writer.GetSpan(100).Slice(0, 100).Fill(0x5A);
        writer.Advance(100);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void LeakWriterWithNullPool()
    {
        // The finaliser of a writer whose constructor threw must not crash the finaliser thread.
        try
        {
            _ = new PooledBufferWriter(null!);
        }
        catch (ArgumentNullException)
        {
        }
    }
}
