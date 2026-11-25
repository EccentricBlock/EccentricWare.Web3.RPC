using System.Diagnostics;
using System.Runtime.InteropServices;
using EccentricWare.Web3.RPC.Buffers;

namespace EccentricWare.Web3.RPC.Parsing;

/// <summary>Hashes a folded key. Tests supply one to force collisions.</summary>
internal delegate int DuplicateKeyHasher(ReadOnlySpan<byte> foldedKey);

/// <summary>
/// Finds duplicate member names within one JSON object (§6.1 "Duplicates at every depth", §6.3, I5, I7).
/// The walk keeps one instance per depth and calls <see cref="Reset"/> at each <c>StartObject</c>, and once more when the parse ends.
/// </summary>
/// <remarks>
/// <para>
/// Each key is unescaped and folded (<see cref="GoFold"/>) into storage the set owns. Up to <see cref="LinearLimit"/> stored keys,
/// lookups compare against every key. Beyond that the set indexes keys by a hash of the folded form (<see cref="HashCode"/>,
/// randomly seeded per process) and confirms each hash hit by comparing bytes.
/// </para>
/// <para>
/// Storage has three parts: key bytes, entries and hash buckets. Each part starts in a small array the set allocates once
/// (<see cref="BaselineBytes"/> in total). When a part outgrows its baseline, the set rents a larger array from the
/// <see cref="RpcBufferPool"/>, which charges the budget (§5.5). A refused rent gives <see cref="DuplicateKeySetStatus.BudgetExhausted"/>.
/// <see cref="Reset"/> and <see cref="Dispose"/> return every rented array, so the pool clears or poisons it, and zero the
/// part of each baseline the last object wrote, including keys that were unescaped but not stored.
/// Growth briefly charges both the old and the new array, so a set is refused at about two-thirds of the remaining budget.
/// </para>
/// <para>An instance is not thread-safe.</para>
/// </remarks>
internal sealed class DuplicateKeySet : IDisposable
{
    /// <summary>The most stored keys searched linearly. The key after them switches the set to the hashed index.</summary>
    public const int LinearLimit = 8;

    /// <summary>Key bytes held without renting: unescaped and folded forms together.</summary>
    internal const int BaselineKeyBytes = 2048;

    /// <summary>Entries held without renting.</summary>
    internal const int BaselineEntries = 32;

    /// <summary>Hash buckets held without renting. The first index needs <see cref="MinBuckets"/>.</summary>
    internal const int BaselineBuckets = 64;

    /// <summary>The bytes a set keeps across <see cref="Reset"/>.</summary>
    internal const int BaselineBytes = BaselineKeyBytes + (BaselineEntries * EntrySize) + (BaselineBuckets * sizeof(int));

    private const int MinBuckets = 16;
    // Five ints; a test checks it against Unsafe.SizeOf.
    internal const int EntrySize = 5 * sizeof(int);

    private readonly RpcBufferPool _pool;
    private readonly DuplicateKeyHasher? _hasher;
    private Region _keys;
    private Region _entries;
    private Region _buckets;
    private int _bucketMask = -1;
    private int _byteCount;
    private int _count;

    /// <summary>Creates an empty set that hashes with <see cref="HashCode"/>.</summary>
    /// <param name="pool">Supplies and budgets storage beyond the baseline.</param>
    public DuplicateKeySet(RpcBufferPool pool)
    {
        ArgumentNullException.ThrowIfNull(pool);
        _pool = pool;
        _keys = new Region(BaselineKeyBytes);
        _entries = new Region(BaselineEntries * EntrySize);
        _buckets = new Region(BaselineBuckets * sizeof(int));
    }

    /// <summary>Creates an empty set with a custom hash, for collision tests.</summary>
    /// <param name="pool">Supplies and budgets storage beyond the baseline.</param>
    /// <param name="hasher">Receives the folded form of each key.</param>
    internal DuplicateKeySet(RpcBufferPool pool, DuplicateKeyHasher hasher)
        : this(pool)
    {
        ArgumentNullException.ThrowIfNull(hasher);
        _hasher = hasher;
    }

    /// <summary>The number of keys stored since the last <see cref="Reset"/>. Exact duplicates are not stored.</summary>
    public int Count => _count;

    /// <summary>Whether lookups use the hashed index.</summary>
    internal bool IsHashed => _bucketMask >= 0;

    /// <summary>The bytes of the arrays the set holds now, rented or not. Tests use it to check that storage shrinks on reset.</summary>
    internal long HeldBytes => (long)_keys.Array.Length + _entries.Array.Length + _buckets.Array.Length;

    /// <summary>The baseline and rented arrays. Tests use it to check that reset clears old keys.</summary>
    internal (byte[] KeyBaseline, byte[]? RentedKeys) KeyArrays => (_keys.Baseline, _keys.Rented);

    /// <summary>
    /// Empties the set for the next object. Returns rented storage to the pool and zeroes what the last object wrote to the baseline.
    /// </summary>
    public void Reset()
    {
        Release(ref _keys);
        Release(ref _entries);
        Release(ref _buckets);
        _bucketMask = -1;
        _count = 0;
        _byteCount = 0;
    }

    /// <summary>Same as <see cref="Reset"/>. The set stays usable.</summary>
    public void Dispose() => Reset();

    /// <summary>Unescapes <paramref name="rawKey"/>, classifies it against the stored keys, and stores it unless it is an exact duplicate.</summary>
    /// <remarks>
    /// A fold-only duplicate is stored, so a later exact copy of it still reports <see cref="DuplicateKeyKind.Exact"/>.
    /// When a key is both an exact duplicate of one stored key and a fold duplicate of another, the result is <see cref="DuplicateKeyKind.Exact"/>.
    /// Never throws for any <paramref name="rawKey"/>.
    /// </remarks>
    /// <param name="rawKey">The bytes between the key's quotes, possibly escaped. Pass the raw token, never an unescaped key.</param>
    /// <param name="duplicate">The classification on <see cref="DuplicateKeySetStatus.Success"/>; <see cref="DuplicateKeyKind.None"/> otherwise.</param>
    /// <returns>
    /// <see cref="DuplicateKeySetStatus.Success"/>; <see cref="DuplicateKeySetStatus.InvalidEscape"/> when the key has an invalid escape (I8);
    /// or <see cref="DuplicateKeySetStatus.BudgetExhausted"/> when the pool refuses storage. On either failure no key is added.
    /// </returns>
    public DuplicateKeySetStatus Add(ReadOnlySpan<byte> rawKey, out DuplicateKeyKind duplicate)
    {
        duplicate = DuplicateKeyKind.None;

        // Unescaped and folded forms are each at most rawKey.Length bytes.
        long reserve = _byteCount + (2L * rawKey.Length);
        if (reserve > RpcBufferPool.MaxBufferLength || !TryGrow(ref _keys, (int)reserve, _byteCount))
        {
            return DuplicateKeySetStatus.BudgetExhausted;
        }

        // Anything written past _byteCount is cleared on reset, even if the key is not kept.
        _keys.Touch((int)reserve);
        Span<byte> free = _keys.Array.AsSpan(_byteCount);
        if (JsonUnescaper.Unescape(rawKey, free, out int exactLength) != JsonUnescapeStatus.Success)
        {
            return DuplicateKeySetStatus.InvalidEscape;
        }

        ReadOnlySpan<byte> exact = free[..exactLength];
        bool folded = GoFold.TryFold(exact, free[exactLength..], out int foldedLength);
        Debug.Assert(folded, "Folded output never exceeds its input.");
        ReadOnlySpan<byte> foldedKey = free.Slice(exactLength, foldedLength);

        int hash = 0;
        if (_count < LinearLimit)
        {
            duplicate = FindLinear(exact, foldedKey);
        }
        else
        {
            if (_bucketMask < 0 && !TryBuildIndex())
            {
                duplicate = DuplicateKeyKind.None;
                return DuplicateKeySetStatus.BudgetExhausted;
            }

            hash = Hash(foldedKey);
            duplicate = FindHashed(exact, foldedKey, hash);
        }

        if (duplicate != DuplicateKeyKind.Exact && !TryAppend(exactLength, foldedLength, hash))
        {
            duplicate = DuplicateKeyKind.None;
            return DuplicateKeySetStatus.BudgetExhausted;
        }

        return DuplicateKeySetStatus.Success;
    }

    private Span<Entry> Entries => MemoryMarshal.Cast<byte, Entry>(_entries.Array.AsSpan());

    private Span<int> Buckets => MemoryMarshal.Cast<byte, int>(_buckets.Array.AsSpan());

    private DuplicateKeyKind FindLinear(ReadOnlySpan<byte> exact, ReadOnlySpan<byte> folded)
    {
        Span<Entry> entries = Entries;
        DuplicateKeyKind result = DuplicateKeyKind.None;
        for (int i = 0; i < _count; i++)
        {
            if (FoldedOf(entries[i]).SequenceEqual(folded))
            {
                if (ExactOf(entries[i]).SequenceEqual(exact))
                {
                    return DuplicateKeyKind.Exact;
                }

                result = DuplicateKeyKind.FoldOnly;
            }
        }

        return result;
    }

    private DuplicateKeyKind FindHashed(ReadOnlySpan<byte> exact, ReadOnlySpan<byte> folded, int hash)
    {
        Span<Entry> entries = Entries;
        DuplicateKeyKind result = DuplicateKeyKind.None;
        for (int next = Buckets[hash & _bucketMask]; next != 0;)
        {
            ref readonly Entry entry = ref entries[next - 1];
            if (entry.Hash == hash && FoldedOf(entry).SequenceEqual(folded))
            {
                if (ExactOf(entry).SequenceEqual(exact))
                {
                    return DuplicateKeyKind.Exact;
                }

                result = DuplicateKeyKind.FoldOnly;
            }

            next = entry.Next;
        }

        return result;
    }

    // Reserves everything first, so a refusal leaves the set unchanged.
    private bool TryAppend(int exactLength, int foldedLength, int hash)
    {
        int entryBytes = (_count + 1) * EntrySize;
        if (!TryGrow(ref _entries, entryBytes, _count * EntrySize))
        {
            return false;
        }

        bool rehash = _bucketMask >= 0 && _count + 1 > _bucketMask + 1;
        if (rehash && !TryGrow(ref _buckets, (_bucketMask + 1) * 2 * sizeof(int), 0))
        {
            return false;
        }

        _entries.Touch(entryBytes);
        Entries[_count] = new Entry
        {
            Offset = _byteCount,
            ExactLength = exactLength,
            FoldedLength = foldedLength,
            Hash = hash,
        };
        _byteCount += exactLength + foldedLength;
        _count++;

        if (rehash)
        {
            Rehash((_bucketMask + 1) * 2);
        }
        else if (_bucketMask >= 0)
        {
            Link(_count - 1);
        }

        return true;
    }

    // Switches from linear to hashed lookups. Linear entries carry no hash yet.
    private bool TryBuildIndex()
    {
        int size = MinBuckets;
        while (size < _count * 2)
        {
            size *= 2;
        }

        if (!TryGrow(ref _buckets, size * sizeof(int), 0))
        {
            return false;
        }

        Span<Entry> entries = Entries;
        for (int i = 0; i < _count; i++)
        {
            entries[i].Hash = Hash(FoldedOf(entries[i]));
        }

        Rehash(size);
        return true;
    }

    // The caller has already grown the bucket region to hold size buckets.
    private void Rehash(int size)
    {
        _buckets.Touch(size * sizeof(int));
        Buckets[..size].Clear();
        _bucketMask = size - 1;
        for (int i = 0; i < _count; i++)
        {
            Link(i);
        }
    }

    private void Link(int index)
    {
        ref Entry entry = ref Entries[index];
        ref int head = ref Buckets[entry.Hash & _bucketMask];
        entry.Next = head;
        head = index + 1;
    }

    private int Hash(ReadOnlySpan<byte> folded)
    {
        if (_hasher is not null)
        {
            return _hasher(folded);
        }

        HashCode hash = default;
        hash.AddBytes(folded);
        return hash.ToHashCode();
    }

    // Makes the region at least `needed` bytes, keeping its first `keep` bytes. The old array is cleared or returned.
    private bool TryGrow(ref Region region, int needed, int keep)
    {
        byte[] current = region.Array;
        if (needed <= current.Length)
        {
            return true;
        }

        int size = (int)Math.Min(Math.Max(needed, 2L * current.Length), RpcBufferPool.MaxBufferLength);
        if (!_pool.TryRent(size, out byte[]? rented))
        {
            return false;
        }

        current.AsSpan(0, keep).CopyTo(rented);
        Release(ref region);
        region.Rented = rented;
        region.Dirty = keep;
        return true;
    }

    private void Release(ref Region region)
    {
        if (region.Rented is null)
        {
            region.Baseline.AsSpan(0, region.Dirty).Clear();
        }
        else
        {
            _pool.Return(region.Rented, region.Dirty);
            region.Rented = null;
        }

        region.Dirty = 0;
    }

    private ReadOnlySpan<byte> ExactOf(in Entry entry) => _keys.Array.AsSpan(entry.Offset, entry.ExactLength);

    private ReadOnlySpan<byte> FoldedOf(in Entry entry) => _keys.Array.AsSpan(entry.Offset + entry.ExactLength, entry.FoldedLength);

    // One part of the storage: a baseline array the set owns, or a larger array rented from the pool.
    // Dirty is the length written since the region was last cleared, which is what a reset must zero or return.
    private struct Region(int baselineLength)
    {
        public readonly byte[] Baseline = new byte[baselineLength];
        public byte[]? Rented;
        public int Dirty;

        public readonly byte[] Array => Rented ?? Baseline;

        public void Touch(int length) => Dirty = Math.Max(Dirty, Math.Min(length, Array.Length));
    }

    internal struct Entry
    {
        public int Offset;
        public int ExactLength;
        public int FoldedLength;
        public int Hash;

        // Index + 1 of the next entry in the same bucket; 0 ends the chain.
        public int Next;
    }
}
