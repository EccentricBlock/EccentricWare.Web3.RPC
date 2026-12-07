using System.Buffers;

namespace EccentricWare.Web3.RPC.Tests.TestSupport;

/// <summary>Builds multi-segment <see cref="ReadOnlySequence{T}"/> payloads over one backing array.</summary>
internal static class Sequences
{
    /// <summary>Splits <paramref name="payload"/> into segments of at most <paramref name="size"/> bytes.</summary>
    public static ReadOnlySequence<byte> Segmented(byte[] payload, int size)
    {
        if (payload.Length == 0)
        {
            return ReadOnlySequence<byte>.Empty;
        }

        Segment first = new(payload.AsMemory(0, Math.Min(size, payload.Length)), 0);
        Segment last = first;
        for (int offset = size; offset < payload.Length; offset += size)
        {
            last = last.Append(payload.AsMemory(offset, Math.Min(size, payload.Length - offset)));
        }

        return new ReadOnlySequence<byte>(first, 0, last, last.Memory.Length);
    }

    /// <summary>Splits <paramref name="body"/> into segments of the given lengths, empty ones included, which must sum to its length.</summary>
    public static ReadOnlySequence<byte> OfLengths(byte[] body, params int[] lengths)
    {
        Assert.AreEqual(body.Length, lengths.Sum());
        Segment first = new(body.AsMemory(0, lengths[0]), 0);
        Segment last = first;
        int offset = lengths[0];
        foreach (int length in lengths.Skip(1))
        {
            last = last.Append(body.AsMemory(offset, length));
            offset += length;
        }

        return new ReadOnlySequence<byte>(first, 0, last, last.Memory.Length);
    }

    private sealed class Segment : ReadOnlySequenceSegment<byte>
    {
        public Segment(ReadOnlyMemory<byte> memory, long runningIndex)
        {
            Memory = memory;
            RunningIndex = runningIndex;
        }

        public Segment Append(ReadOnlyMemory<byte> memory)
        {
            Segment next = new(memory, RunningIndex + Memory.Length);
            Next = next;
            return next;
        }
    }
}
