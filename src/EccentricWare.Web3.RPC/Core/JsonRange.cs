using System.Diagnostics.CodeAnalysis;

namespace EccentricWare.Web3.RPC;

/// <summary>
/// A span of bytes inside an envelope's address space, given as an offset and a length.
/// The value is 8 bytes and holds no reference, so it stays valid to copy after the envelope is disposed.
/// Read the bytes it points at through the envelope that produced it.
/// </summary>
public readonly struct JsonRange : IEquatable<JsonRange>
{
    /// <summary>Creates a range of <paramref name="length"/> bytes starting at <paramref name="offset"/>.</summary>
    /// <param name="offset">The first byte. Must be zero or more.</param>
    /// <param name="length">The number of bytes. Must be zero or more.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="offset"/> or <paramref name="length"/> is negative, or their sum exceeds <see cref="int.MaxValue"/>.
    /// </exception>
    public JsonRange(int offset, int length)
    {
        // One unsigned comparison rejects a negative offset, a negative length and an overflowing end.
        if ((ulong)(uint)offset + (uint)length > int.MaxValue)
        {
            ThrowOutOfRange(offset, length);
        }

        Offset = offset;
        Length = length;
    }

    /// <summary>The offset of the first byte.</summary>
    public int Offset { get; }

    /// <summary>The number of bytes.</summary>
    public int Length { get; }

    /// <summary>The offset one past the last byte: <see cref="Offset"/> + <see cref="Length"/>.</summary>
    public int End => Offset + Length;

    /// <summary><see langword="true"/> when <see cref="Length"/> is 0.</summary>
    public bool IsEmpty => Length == 0;

    /// <summary>Tests two ranges for equal offsets and lengths.</summary>
    /// <param name="left">The first range.</param>
    /// <param name="right">The second range.</param>
    /// <returns><see langword="true"/> when both fields match.</returns>
    public static bool operator ==(JsonRange left, JsonRange right) => left.Equals(right);

    /// <summary>Tests two ranges for a different offset or length.</summary>
    /// <param name="left">The first range.</param>
    /// <param name="right">The second range.</param>
    /// <returns><see langword="true"/> when either field differs.</returns>
    public static bool operator !=(JsonRange left, JsonRange right) => !left.Equals(right);

    /// <inheritdoc/>
    public bool Equals(JsonRange other) => Offset == other.Offset && Length == other.Length;

    /// <inheritdoc/>
    public override bool Equals([NotNullWhen(true)] object? obj) => obj is JsonRange other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(Offset, Length);

    [DoesNotReturn]
    private static void ThrowOutOfRange(int offset, int length)
    {
        if (offset < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(offset), offset, "The offset must be zero or more.");
        }

        if (length < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(length), length, "The length must be zero or more.");
        }

        throw new ArgumentOutOfRangeException(nameof(length), length, "The range must end at or before int.MaxValue.");
    }
}
