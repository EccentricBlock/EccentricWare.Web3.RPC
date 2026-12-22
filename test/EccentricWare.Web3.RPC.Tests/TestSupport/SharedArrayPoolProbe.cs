using System.Buffers;

namespace EccentricWare.Web3.RPC.Tests.TestSupport;

/// <summary>
/// A pass-through to <see cref="ArrayPool{T}.Shared"/> that records the most bytes it had handed out at once and,
/// once <see cref="Refuse"/> is set, hands out empty arrays, which the budgeted pool refuses. Not thread-safe.
/// </summary>
internal sealed class SharedArrayPoolProbe : ArrayPool<byte>
{
    private long _outstanding;

    public bool Refuse { get; set; }

    public long PeakOutstanding { get; private set; }

    public override byte[] Rent(int minimumLength)
    {
        byte[] array = Refuse ? [] : Shared.Rent(minimumLength);
        _outstanding += array.Length;
        PeakOutstanding = Math.Max(PeakOutstanding, _outstanding);
        return array;
    }

    public override void Return(byte[] array, bool clearArray = false)
    {
        _outstanding -= array.Length;

        // An empty array is a refusal's, not the shared pool's, which drops empty arrays anyway.
        if (array.Length != 0)
        {
            Shared.Return(array, clearArray);
        }
    }
}
