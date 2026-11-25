namespace EccentricWare.Web3.RPC.Parsing;

/// <summary>
/// Go <c>encoding/json</c> key folding, restricted to what can match an ASCII name (§2 "Folds to", §6.3, F9).
/// ASCII letters fold case-insensitively, U+017F <c>ſ</c> (<c>C5 BF</c>) folds to <c>s</c>,
/// and U+212A KELVIN SIGN (<c>E2 84 AA</c>) folds to <c>k</c>. Every other byte compares exactly.
/// </summary>
/// <remarks>
/// Go also folds non-ASCII letters to each other (<c>é</c> ≡ <c>É</c>). This type does not, because such keys cannot
/// match an ASCII field name, and an exhaustive scan found only <c>ſ</c> and <c>K</c> folding to ASCII (F9).
/// Inputs are expected to be valid UTF-8 (I1). Invalid UTF-8 still gives a deterministic answer and never throws.
/// </remarks>
internal static class GoFold
{
    /// <summary>Returns <see langword="true"/> when <paramref name="left"/> and <paramref name="right"/> fold to the same bytes.</summary>
    /// <param name="left">A UTF-8 key, already unescaped.</param>
    /// <param name="right">A UTF-8 key, already unescaped.</param>
    public static bool Equals(ReadOnlySpan<byte> left, ReadOnlySpan<byte> right)
    {
        int i = 0;
        int j = 0;
        while (i < left.Length && j < right.Length)
        {
            if (Next(left, ref i) != Next(right, ref j))
            {
                return false;
            }
        }

        return i == left.Length && j == right.Length;
    }

    /// <summary>
    /// Writes the folded form of <paramref name="source"/>: ASCII letters lower-cased, <c>ſ</c> as <c>s</c>, <c>K</c> as <c>k</c>,
    /// other bytes unchanged. Two keys fold-equal exactly when their folded forms are byte-equal.
    /// </summary>
    /// <param name="source">A UTF-8 key, already unescaped.</param>
    /// <param name="destination">Receives the folded bytes. <c>source.Length</c> bytes always suffice.</param>
    /// <param name="written">The number of folded bytes on success; 0 otherwise.</param>
    /// <returns><see langword="false"/> when <paramref name="destination"/> is too short.</returns>
    public static bool TryFold(ReadOnlySpan<byte> source, Span<byte> destination, out int written)
    {
        written = 0;
        int read = 0;
        int write = 0;
        while (read < source.Length)
        {
            if (write >= destination.Length)
            {
                return false;
            }

            destination[write++] = Next(source, ref read);
        }

        written = write;
        return true;
    }

    // Reads one folded unit at source[index] and advances index past it.
    // A folded unit is an ASCII byte, or one of the two fold runes mapped to ASCII, or a single non-ASCII byte.
    // ſ and K map to ASCII and every other non-ASCII byte stays at 0x80 or above, so units never collide across kinds.
    private static byte Next(ReadOnlySpan<byte> source, ref int index)
    {
        byte b = source[index];
        if (b < 0x80)
        {
            index++;
            return (uint)(b - 'A') <= 'Z' - 'A' ? (byte)(b | 0x20) : b;
        }

        if (b == 0xC5 && index + 1 < source.Length && source[index + 1] == 0xBF)
        {
            index += 2;
            return (byte)'s';
        }

        if (b == 0xE2 && index + 2 < source.Length && source[index + 1] == 0x84 && source[index + 2] == 0xAA)
        {
            index += 3;
            return (byte)'k';
        }

        index++;
        return b;
    }
}
