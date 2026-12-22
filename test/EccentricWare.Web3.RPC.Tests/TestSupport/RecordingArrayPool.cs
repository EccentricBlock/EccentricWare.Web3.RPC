using System.Buffers;
using System.Numerics;

namespace EccentricWare.Web3.RPC.Tests.TestSupport;

/// <summary>
/// An isolated array pool that never reuses arrays and snapshots each returned array, so a test can inspect what the
/// buffer pool did before the hand-back without racing other tests on <see cref="ArrayPool{T}.Shared"/>.
/// </summary>
/// <remarks>
/// Rents are recorded only with <c>recordRents</c>: by default the pool holds no reference to an array until it comes
/// back, so an array the code under test leaks stays collectable.
/// </remarks>
internal sealed class RecordingArrayPool<T> : ArrayPool<T>
{
    private readonly Func<int, int> _lengthFor;
    private readonly T? _fill;
    private readonly bool _fills;
    private readonly bool _recordRents;
    private readonly Lock _gate = new();
    private readonly List<int> _requested = [];
    private readonly List<T[]> _rented = [];
    private readonly List<(T[] Array, T[] Snapshot)> _returns = [];
    private int _rentCount;

    /// <param name="lengthFor">Maps a requested length to the length handed out. Defaults to the shared pool's rounding.</param>
    /// <param name="fill">The value each new array is filled with; the default leaves it zeroed.</param>
    /// <param name="recordRents">Whether to record each requested length and rented array.</param>
    public RecordingArrayPool(Func<int, int>? lengthFor = null, T? fill = default, bool recordRents = false)
    {
        _lengthFor = lengthFor ?? (n => (int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(n, 16)));
        _fill = fill;
        _fills = !EqualityComparer<T>.Default.Equals(fill, default);
        _recordRents = recordRents;
    }

    /// <summary>When set, <see cref="Rent"/> throws it.</summary>
    public Exception? RentFailure { get; set; }

    /// <summary>When set, <see cref="Return"/> throws it after recording the array.</summary>
    public Exception? ReturnFailure { get; set; }

    public int RentCount => Volatile.Read(ref _rentCount);

    /// <summary>The requested lengths, in rent order. Needs <c>recordRents</c>.</summary>
    public IReadOnlyList<int> Requested
    {
        get
        {
            EnsureRecordingRents();
            lock (_gate)
            {
                return [.. _requested];
            }
        }
    }

    /// <summary>The requested lengths, comma-separated, for compact assertions. Needs <c>recordRents</c>.</summary>
    public string RequestedText => string.Join(",", Requested);

    /// <summary>The rented arrays, in rent order. Needs <c>recordRents</c>.</summary>
    public IReadOnlyList<T[]> Rented
    {
        get
        {
            EnsureRecordingRents();
            lock (_gate)
            {
                return [.. _rented];
            }
        }
    }

    public IReadOnlyList<(T[] Array, T[] Snapshot)> Returns
    {
        get
        {
            lock (_gate)
            {
                return [.. _returns];
            }
        }
    }

    public int ReturnCountFor(T[] array)
    {
        lock (_gate)
        {
            return _returns.Count(r => ReferenceEquals(r.Array, array));
        }
    }

    /// <summary>The snapshot taken when <paramref name="array"/> was returned.</summary>
    public T[] SnapshotOf(T[] array) => Returns.Single(r => ReferenceEquals(r.Array, array)).Snapshot;

    /// <summary>Fails unless every rented array was returned exactly once and nothing else was returned. Needs <c>recordRents</c>.</summary>
    public void AssertEveryArrayReturnedOnce()
    {
        IReadOnlyList<T[]> rented = Rented;
        IReadOnlyList<(T[] Array, T[] Snapshot)> returned = Returns;
        Assert.HasCount(rented.Count, returned, "returns must match rents");
        foreach (T[] array in rented)
        {
            Assert.AreEqual(1, returned.Count(r => ReferenceEquals(r.Array, array)), $"a {array.Length}-byte array must be returned exactly once");
        }
    }

    public override T[] Rent(int minimumLength)
    {
        if (RentFailure is not null)
        {
            throw RentFailure;
        }

        Interlocked.Increment(ref _rentCount);
        T[] array = new T[_lengthFor(minimumLength)];
        if (_fills)
        {
            array.AsSpan().Fill(_fill!);
        }

        if (_recordRents)
        {
            lock (_gate)
            {
                _requested.Add(minimumLength);
                _rented.Add(array);
            }
        }

        return array;
    }

    public override void Return(T[] array, bool clearArray = false)
    {
        if (clearArray)
        {
            Array.Clear(array);
        }

        lock (_gate)
        {
            _returns.Add((array, (T[])array.Clone()));
        }

        if (ReturnFailure is not null)
        {
            throw ReturnFailure;
        }
    }

    private void EnsureRecordingRents()
    {
        if (!_recordRents)
        {
            throw new InvalidOperationException("Rents are recorded only when the pool is created with recordRents: true.");
        }
    }
}
