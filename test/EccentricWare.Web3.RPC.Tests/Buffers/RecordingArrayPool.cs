using System.Buffers;
using System.Numerics;

namespace EccentricWare.Web3.RPC.Tests.Buffers;

/// <summary>
/// An isolated array pool that never reuses arrays and snapshots each returned array, so a test can inspect what the
/// buffer pool did before the hand-back without racing other tests on <see cref="ArrayPool{T}.Shared"/>.
/// </summary>
internal sealed class RecordingArrayPool<T> : ArrayPool<T>
{
    private readonly Func<int, int> _lengthFor;
    private readonly Lock _gate = new();
    private readonly List<(T[] Array, T[] Snapshot)> _returns = [];
    private int _rentCount;

    /// <param name="lengthFor">Maps a requested length to the length handed out. Defaults to the shared pool's rounding.</param>
    public RecordingArrayPool(Func<int, int>? lengthFor = null)
    {
        _lengthFor = lengthFor ?? (n => (int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(n, 16)));
    }

    /// <summary>When set, <see cref="Rent"/> throws it.</summary>
    public Exception? RentFailure { get; set; }

    /// <summary>When set, <see cref="Return"/> throws it after recording the array.</summary>
    public Exception? ReturnFailure { get; set; }

    public int RentCount => Volatile.Read(ref _rentCount);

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

    public override T[] Rent(int minimumLength)
    {
        if (RentFailure is not null)
        {
            throw RentFailure;
        }

        Interlocked.Increment(ref _rentCount);
        return new T[_lengthFor(minimumLength)];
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
}
