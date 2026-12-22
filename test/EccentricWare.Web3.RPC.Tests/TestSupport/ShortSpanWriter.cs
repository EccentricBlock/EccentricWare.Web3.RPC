using System.Buffers;

namespace EccentricWare.Web3.RPC.Tests.TestSupport;

/// <summary>
/// An <see cref="IBufferWriter{T}"/> that breaks its contract by returning a span of <paramref name="length"/> bytes,
/// whatever the hint.
/// </summary>
internal sealed class ShortSpanWriter(int length) : IBufferWriter<byte>
{
    private readonly byte[] _buffer = new byte[length];

    public int Advanced { get; private set; }

    public void Advance(int count) => Advanced += count;

    public Memory<byte> GetMemory(int sizeHint = 0) => _buffer;

    public Span<byte> GetSpan(int sizeHint = 0) => _buffer;
}
