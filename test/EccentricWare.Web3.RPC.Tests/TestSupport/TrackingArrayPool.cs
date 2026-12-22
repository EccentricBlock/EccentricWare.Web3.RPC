using System.Buffers;
using System.Collections.Concurrent;

namespace EccentricWare.Web3.RPC.Tests.TestSupport;

/// <summary>
/// An array pool that tracks every array between rent and return, so a test can prove each rent is returned exactly
/// once even when arrays are reused. Storage comes from a private configurable pool.
/// </summary>
internal sealed class TrackingArrayPool : ArrayPool<byte>
{
    private readonly ArrayPool<byte> _inner = Create(1 << 20, 4096);
    private readonly ConcurrentDictionary<byte[], byte> _outstanding = new(ReferenceEqualityComparer.Instance);
    private long _rents;
    private long _returns;
    private long _violations;

    public long Rents => Interlocked.Read(ref _rents);

    public long Returns => Interlocked.Read(ref _returns);

    /// <summary>Arrays handed out while still outstanding, plus returns of arrays that were not outstanding.</summary>
    public long Violations => Interlocked.Read(ref _violations);

    public int Outstanding => _outstanding.Count;

    public override byte[] Rent(int minimumLength)
    {
        byte[] array = _inner.Rent(minimumLength);
        if (!_outstanding.TryAdd(array, 0))
        {
            Interlocked.Increment(ref _violations);
        }

        Interlocked.Increment(ref _rents);
        return array;
    }

    public override void Return(byte[] array, bool clearArray = false)
    {
        // Removed before the hand-back, so a racing renter of the same array cannot see it as still outstanding.
        if (!_outstanding.TryRemove(array, out _))
        {
            Interlocked.Increment(ref _violations);
        }

        Interlocked.Increment(ref _returns);
        _inner.Return(array, clearArray);
    }
}
