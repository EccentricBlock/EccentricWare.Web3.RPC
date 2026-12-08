using System.Runtime.CompilerServices;
using EccentricWare.Web3.RPC.Buffers;
using EccentricWare.Web3.RPC.Parsing;
using static EccentricWare.Web3.RPC.Tests.Strings.StringsTestData;
using static EccentricWare.Web3.RPC.Tests.TestSupport.TestPayloads;

namespace EccentricWare.Web3.RPC.Tests.Strings;

// Storage beyond the baseline is rented from a budgeted RpcBufferPool, returned on Reset, and never left readable.
[TestClass]
public sealed class DuplicateKeySetStorageTests
{
    private const string Marker = "SECRETKEYMARKER";

    private static RpcBufferPool RecordingPool(out RecordingArrayPool<byte> small, bool poison = false, long budget = long.MaxValue) =>
        new(poison, smallPool: small = new RecordingArrayPool<byte>(), maxOutstandingBytes: budget);

    private static DuplicateKeySetStatus Add(DuplicateKeySet set, string raw, out DuplicateKeyKind kind) => set.Add(Utf8(raw), out kind);

    private static void AddLargeObject(DuplicateKeySet set, int keys, int keyLength)
    {
        for (int i = 0; i < keys; i++)
        {
            string key = $"{Marker}{i:D6}".PadRight(keyLength, 'z');
            Assert.AreEqual(DuplicateKeySetStatus.Success, Add(set, key, out DuplicateKeyKind kind));
            Assert.AreEqual(DuplicateKeyKind.None, kind);
        }
    }

    [TestMethod]
    public void EntrySize_MatchesTheStructLayout()
    {
        Assert.AreEqual(DuplicateKeySet.EntrySize, Unsafe.SizeOf<DuplicateKeySet.Entry>());
    }

    [TestMethod]
    [DataRow(2_000, 100, DisplayName = "small-pool arrays")]
    [DataRow(4_096, 1_024, DisplayName = "large-pool arrays, 8 MiB of keys")]
    public void LargeObject_ThenReset_ReturnsEverythingAboveTheBaseline(int keys, int keyLength)
    {
        RpcBufferPool pool = RecordingPool(out _);
        DuplicateKeySet set = new(pool);
        Assert.AreEqual(0, pool.OutstandingBytes, "the baseline is not charged");

        AddLargeObject(set, keys, keyLength);
        Assert.AreEqual(ExpectedRentedBytes(keys, keyLength), pool.OutstandingBytes, "every part has outgrown its baseline, so all it holds is rented");

        set.Reset();

        Assert.AreEqual(0, pool.OutstandingBytes, "every rented array is back");

        // The set still works after the round trip.
        Assert.AreEqual(DuplicateKeySetStatus.Success, Add(set, "a", out DuplicateKeyKind kind));
        Assert.AreEqual(DuplicateKeyKind.None, kind);
    }

    [TestMethod]
    public void Reset_ZeroesTheBaseline_IncludingKeysThatWereNotStored()
    {
        RpcBufferPool pool = RecordingPool(out RecordingArrayPool<byte> small);
        DuplicateKeySet set = new(pool);
        Assert.AreEqual(DuplicateKeySetStatus.Success, Add(set, Marker, out _));
        Assert.AreEqual(DuplicateKeySetStatus.Success, Add(set, Marker, out DuplicateKeyKind kind), "exact duplicate, unescaped but not stored");
        Assert.AreEqual(DuplicateKeyKind.Exact, kind);
        Assert.AreEqual(DuplicateKeySetStatus.InvalidEscape, Add(set, "SECRET\\uDC00", out _), "partly unescaped, then rejected");
        Assert.IsGreaterThanOrEqualTo(0, set.KeyBaseline.IndexOf(Utf8(Marker)));

        set.Reset();

        Assert.IsLessThan(0, set.KeyBaseline.IndexOfAnyExcept((byte)0), "the baseline still holds key bytes");
        Assert.AreEqual(0, small.RentCount, "a small object rents nothing");
    }

    [TestMethod]
    public void Reset_WhenTheSuppliedPoolThrowsOnce_NeverReturnsAnArrayTwice()
    {
        // A supplied pool whose Return throws: RpcBufferPool.Return still releases the budget in its finally block, so a
        // region that kept its array would return it, and release its charge, a second time at the next reset.
        RpcBufferPool pool = RecordingPool(out RecordingArrayPool<byte> small);
        DuplicateKeySet set = new(pool);
        AddLargeObject(set, 500, 40);
        Assert.IsGreaterThan(0L, pool.OutstandingBytes, "the keys outgrew the baseline and rented storage");

        small.ReturnFailure = new InvalidOperationException("pool failure");
        Assert.ThrowsExactly<InvalidOperationException>(set.Reset);
        small.ReturnFailure = null;
        set.Reset();

        Assert.AreEqual(0, pool.OutstandingBytes, "every charge released exactly once");
        foreach ((byte[] array, byte[] _) in small.Returns)
        {
            Assert.AreEqual(1, small.ReturnCountFor(array), "an array was returned twice");
        }
    }

    [TestMethod]
    public void Growth_WhenReturningTheOldArrayThrows_KeepsTheNewArray()
    {
        // A growth rents the larger array, then returns the old one. If that return throws, the new array must already
        // be in the region, so the next reset returns it instead of leaking it and its charge.
        RpcBufferPool pool = RecordingPool(out RecordingArrayPool<byte> small);
        DuplicateKeySet set = new(pool);
        AddLargeObject(set, 200, 40);
        small.ReturnFailure = new InvalidOperationException("pool failure");
        bool threw = false;
        for (int i = 0; i < 5_000 && !threw; i++)
        {
            try
            {
                _ = Add(set, $"grow{i:D6}".PadRight(40, 'y'), out _);
            }
            catch (InvalidOperationException)
            {
                threw = true;
            }
        }

        small.ReturnFailure = null;
        Assert.IsTrue(threw, "a growth returned an old array");
        set.Reset();

        Assert.AreEqual(0, pool.OutstandingBytes, "the new array came back with the reset; nothing leaked");
        foreach ((byte[] array, byte[] _) in small.Returns)
        {
            Assert.AreEqual(1, small.ReturnCountFor(array), "an array was returned twice");
        }
    }

    [TestMethod]
    [DataRow(false, DisplayName = "clear on return")]
    [DataRow(true, DisplayName = "poison on return")]
    public void Reset_LeavesNoKeyBytesInReturnedArrays(bool poison)
    {
        RpcBufferPool pool = RecordingPool(out RecordingArrayPool<byte> small, poison);
        DuplicateKeySet set = new(pool);
        AddLargeObject(set, 500, 40);
        Assert.AreEqual(DuplicateKeySetStatus.Success, Add(set, $"{Marker}000001".PadRight(40, 'z'), out _), "an exact duplicate past the stored keys");
        Assert.IsLessThan(0, set.KeyBaseline.IndexOfAnyExcept((byte)0), "growing out of the baseline clears it");

        set.Reset();

        Assert.IsGreaterThan(0, small.Returns.Count);
        byte[] marker = Utf8(Marker);
        byte[] foldedMarker = Utf8(Marker.ToLowerInvariant());
        foreach ((byte[] _, byte[] snapshot) in small.Returns)
        {
            Assert.IsLessThan(0, snapshot.AsSpan().IndexOf(marker), "a returned array still holds key bytes");
            Assert.IsLessThan(0, snapshot.AsSpan().IndexOf(foldedMarker), "a returned array still holds folded key bytes");
            if (poison)
            {
                Assert.IsLessThan(0, snapshot.AsSpan().IndexOfAnyExcept(RpcBufferPool.PoisonByte));
            }
        }

        Assert.IsLessThan(0, set.KeyBaseline.IndexOfAnyExcept((byte)0));
    }

    [TestMethod]
    public void KeyStorageRefused_ReturnsBudgetExhausted_AndLeavesTheSetUnchanged()
    {
        RpcBufferPool pool = RecordingPool(out _, budget: 1);
        DuplicateKeySet set = new(pool);
        Assert.AreEqual(DuplicateKeySetStatus.Success, Add(set, "a", out _));

        DuplicateKeySetStatus status = Add(set, new string('x', DuplicateKeySet.BaselineKeyBytes), out DuplicateKeyKind kind);

        Assert.AreEqual(DuplicateKeySetStatus.BudgetExhausted, status);
        Assert.AreEqual(DuplicateKeyKind.None, kind);
        Assert.AreEqual(1, set.Count);
        Assert.AreEqual(0, pool.OutstandingBytes);
        Assert.AreEqual(DuplicateKeySetStatus.Success, Add(set, "A", out kind));
        Assert.AreEqual(DuplicateKeyKind.FoldOnly, kind);
    }

    [TestMethod]
    public void EntryStorageRefused_ReturnsBudgetExhausted()
    {
        RpcBufferPool pool = RecordingPool(out _, budget: 1);
        DuplicateKeySet set = new(pool);
        for (int i = 0; i < DuplicateKeySet.BaselineEntries; i++)
        {
            Assert.AreEqual(DuplicateKeySetStatus.Success, Add(set, $"k{i}", out _));
        }

        Assert.AreEqual(DuplicateKeySetStatus.BudgetExhausted, Add(set, "next", out DuplicateKeyKind kind));
        Assert.AreEqual(DuplicateKeyKind.None, kind);
        Assert.AreEqual(DuplicateKeySet.BaselineEntries, set.Count);
        Assert.AreEqual(DuplicateKeySetStatus.Success, Add(set, "k5", out kind), "an exact duplicate needs no new entry");
        Assert.AreEqual(DuplicateKeyKind.Exact, kind);
        Assert.AreEqual(DuplicateKeySetStatus.BudgetExhausted, Add(set, "K5", out _), "a fold-only duplicate is stored, so it needs an entry");
    }

    [TestMethod]
    public void BucketStorageRefused_ReturnsBudgetExhausted_AndKeepsTheIndex()
    {
        // Entries for 65 keys rent 2,048 bytes. Doubling the 64 baseline buckets needs 512 more, which the budget refuses.
        RpcBufferPool pool = RecordingPool(out _, budget: 2048 + 256);
        DuplicateKeySet set = new(pool);
        for (int i = 0; i < DuplicateKeySet.BaselineBuckets; i++)
        {
            Assert.AreEqual(DuplicateKeySetStatus.Success, Add(set, $"k{i}", out _), $"k{i}");
        }

        Assert.AreEqual(DuplicateKeySetStatus.BudgetExhausted, Add(set, "next", out _));
        Assert.AreEqual(DuplicateKeySet.BaselineBuckets, set.Count);
        for (int i = 0; i < DuplicateKeySet.BaselineBuckets; i++)
        {
            Assert.AreEqual(DuplicateKeySetStatus.Success, Add(set, $"k{i}", out DuplicateKeyKind kind));
            Assert.AreEqual(DuplicateKeyKind.Exact, kind, $"k{i} after the refusal");
        }

        set.Reset();
        Assert.AreEqual(0, pool.OutstandingBytes);
    }

    [TestMethod]
    public void RefusalAfterRenting_StillReturnsEverythingOnReset()
    {
        List<int> rented = [];
        RecordingArrayPool<byte> small = new(length =>
        {
            rented.Add((int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)Math.Max(length, 16)));
            return rented[^1];
        });
        RpcBufferPool pool = new(poisonReturnedBuffers: false, smallPool: small, maxOutstandingBytes: 64 * 1024);
        DuplicateKeySet set = new(pool);
        DuplicateKeySetStatus status = DuplicateKeySetStatus.Success;
        for (int i = 0; i < 100_000 && status == DuplicateKeySetStatus.Success; i++)
        {
            status = Add(set, $"key{i}".PadRight(64, 'q'), out _);
        }

        Assert.AreEqual(DuplicateKeySetStatus.BudgetExhausted, status);
        long live = rented.Sum(static length => (long)length) - small.Returns.Sum(static r => (long)r.Array.Length);
        Assert.AreEqual(live, pool.OutstandingBytes, "the budget charges exactly the arrays the set still holds");
        Assert.AreEqual(3, LiveArrays(rented, small), "keys, entries and buckets are all rented");
        set.Reset();
        Assert.AreEqual(0, pool.OutstandingBytes);
    }

    [TestMethod]
    [TestCategory(Allocations.Category)]
    [DoNotParallelize]
    public void SteadyStateBelowTheBaseline_AllocatesAndRentsNothing()
    {
        RpcBufferPool pool = RecordingPool(out RecordingArrayPool<byte> small);
        DuplicateKeySet set = new(pool);
        byte[][] keys = [.. Enumerable.Range(0, 30).Select(i => Utf8(i % 2 == 0 ? $"member{i}" : $"Member{i / 2 * 2}"))];
        UseSet(set, keys);

        long allocated = Allocations.OnThisThread(() =>
        {
            for (int round = 0; round < 1_000; round++)
            {
                UseSet(set, keys);
            }
        });

        Allocations.Check(() => Assert.AreEqual(0, allocated));
        Assert.AreEqual(0, small.RentCount);
        Assert.IsTrue(set.IsHashed);
    }

    // An independent model of the storage after `keys` distinct ASCII keys of `keyLength` bytes: each part starts at its
    // baseline and, when a write needs more, grows to max(needed, 2 x current), rented at the next power of two (both
    // pools round so). Keys hold the exact and folded forms; the index starts at 16 buckets and doubles when full.
    private static long ExpectedRentedBytes(int keys, int keyLength)
    {
        long keyBytes = DuplicateKeySet.BaselineKeyBytes;
        long entryBytes = DuplicateKeySet.BaselineEntries * DuplicateKeySet.EntrySize;
        long bucketBytes = DuplicateKeySet.BaselineBuckets * sizeof(int);
        long stored = 0;
        int buckets = 16;
        for (int count = 0; count < keys; count++)
        {
            keyBytes = Grow(keyBytes, stored + (2L * keyLength));
            stored += 2L * keyLength;
            if (count >= DuplicateKeySet.LinearLimit && count + 1 > buckets)
            {
                buckets *= 2;
                bucketBytes = Grow(bucketBytes, buckets * sizeof(int));
            }

            entryBytes = Grow(entryBytes, (count + 1L) * DuplicateKeySet.EntrySize);
        }

        return keyBytes + entryBytes + bucketBytes;
    }

    private static long Grow(long current, long needed) =>
        needed <= current ? current : (long)System.Numerics.BitOperations.RoundUpToPowerOf2((ulong)Math.Max(needed, 2 * current));

    private static int LiveArrays(List<int> rented, RecordingArrayPool<byte> small) => rented.Count - small.Returns.Count;

    private static void UseSet(DuplicateKeySet set, byte[][] keys)
    {
        set.Reset();
        foreach (byte[] key in keys)
        {
            _ = set.Add(key, out _);
        }
    }
}
