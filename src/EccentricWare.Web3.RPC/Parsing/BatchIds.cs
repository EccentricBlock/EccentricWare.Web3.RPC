using System.Buffers.Text;
using EccentricWare.Web3.RPC.Buffers;

namespace EccentricWare.Web3.RPC.Parsing;

/// <summary>
/// Finds batch items whose exposed ids are equal (§6.5 duplicate-ids row), under the equivalence of §10.3 (§20 DR14): string ids compare
/// after unescaping, numeric ids by value (<c>1</c>, <c>1.0</c>, <c>1e0</c> and <c>10E-1</c> are equal, and <c>-0</c> is
/// <c>0</c>), and <c>null</c> equals <c>null</c>. A string never equals a number.
/// </summary>
/// <remarks>
/// Each id is written in a canonical form: <c>s</c> and the unescaped bytes; <c>n</c>; or <c>d</c>, an optional
/// <c>-</c>, the significant digits with no leading or trailing zero, <c>e</c> and the decimal exponent. The exponent is
/// computed as text, never by building the number, so <c>1e&lt;huge&gt;</c> costs as much as its digits (§10.3). Equal
/// values give equal bytes. Canonical forms are hashed into an open-addressed table, and a hash hit is confirmed by
/// comparing bytes, so the check is linear in the batch size. Only exposed ids take part: an id that failed its own
/// checks (or a second <c>id</c> member) is not echoed, so it cannot be confused with another.
/// </remarks>
internal static class BatchIds
{
    /// <summary>
    /// The id half of the batch checks (§6.5 duplicate-ids row, §20 DR2): marks duplicate ids, then reports
    /// <see cref="RpcParseStatus.DuplicateId"/> unless the profile allows them.
    /// </summary>
    /// <param name="state">The state holding the batch's messages.</param>
    /// <param name="scratch">Supplies the hash table.</param>
    /// <param name="allowDuplicates">The profile's <see cref="RpcProfile.AllowDuplicateBatchIds"/>.</param>
    /// <returns>
    /// <see cref="RpcParseStatus.DuplicateId"/> with the first item whose id repeats an earlier one and its id offset;
    /// <see cref="RpcParseStatus.Success"/>; or <see cref="RpcParseStatus.ResourceExhausted"/> when the pool refused
    /// the check's buffer, after recording the refusal and clearing the messages, since the batch cannot be accepted.
    /// </returns>
    internal static RpcParseError Check(EnvelopeState state, RequestWalkScratch scratch, bool allowDuplicates)
    {
        if (MarkDuplicates(state, scratch, out int duplicate, out int duplicateOffset) != RpcParseStatus.Success)
        {
            state.RecordBudgetRefusal();
            state.ClearMessages();
            return new RpcParseError(RpcParseStatus.ResourceExhausted, 0, -1);
        }

        return duplicate >= 0 && !allowDuplicates
            ? new RpcParseError(RpcParseStatus.DuplicateId, duplicateOffset, duplicate)
            : new RpcParseError(RpcParseStatus.Success, 0, -1);
    }

    /// <summary>
    /// Sets <see cref="RpcMessageFlags.DuplicateIdInBatch"/> on every message whose id equals another message's id, in
    /// every profile, so writers can frame <c>DuplicateId</c> (§20 DR2). The caller decides the payload status.
    /// </summary>
    /// <param name="state">The state holding the batch's messages.</param>
    /// <param name="scratch">Supplies the hash table.</param>
    /// <param name="duplicateIndex">The first message whose id repeats an earlier one, or -1.</param>
    /// <param name="duplicateOffset">That message's id offset, or 0.</param>
    /// <returns>
    /// <see cref="RpcParseStatus.Success"/>, or <see cref="RpcParseStatus.ResourceExhausted"/> when the pool refuses the
    /// canonical-form buffer; then no flag is set.
    /// </returns>
    internal static RpcParseStatus MarkDuplicates(EnvelopeState state, RequestWalkScratch scratch, out int duplicateIndex, out int duplicateOffset)
    {
        duplicateIndex = -1;
        duplicateOffset = 0;
        int count = state.MessageCount;
        int longest = -1;
        for (int i = 0; i < count; i++)
        {
            int length = state.GetMessageRef(i).IdRange.Length;
            longest = Math.Max(longest, length > 0 ? length : -1);
        }

        if (count < 2 || longest < 0)
        {
            return RpcParseStatus.Success;
        }

        long capacity = CanonicalCapacity(longest);
        if (2 * capacity > RpcBufferPool.MaxBufferLength || !state.Pool.TryRent((int)(2 * capacity), out byte[]? buffer))
        {
            return RpcParseStatus.ResourceExhausted;
        }

        try
        {
            Span<byte> left = buffer.AsSpan(0, (int)capacity);
            Span<byte> right = buffer.AsSpan((int)capacity, (int)capacity);
            Span<int> table = scratch.IdTable(TableSize(count));
            Span<int> hashes = scratch.IdHashes(count);
            int mask = table.Length - 1;
            for (int i = 0; i < count; i++)
            {
                RpcMessage message = state.GetMessageRef(i);
                if (message.IdRange.Length == 0 || !state.TryResolve(message.IdRange, out ReadOnlySpan<byte> token))
                {
                    continue;
                }

                ReadOnlySpan<byte> canonical = left[..Canonicalise(token, message.IdKind, left)];
                var hash = new HashCode();
                hash.AddBytes(canonical);
                int h = hash.ToHashCode();
                int slot = h & mask;
                bool found = false;
                while (table[slot] != 0)
                {
                    int j = table[slot] - 1;
                    if (hashes[j] == h && IsSameId(state, j, canonical, right))
                    {
                        found = true;
                        Flag(state, j);
                        Flag(state, i);
                        if (duplicateIndex < 0)
                        {
                            duplicateIndex = i;
                            duplicateOffset = message.IdRange.Offset;
                        }

                        break;
                    }

                    slot = (slot + 1) & mask;
                }

                if (!found)
                {
                    table[slot] = i + 1;
                    hashes[i] = h;
                }
            }
        }
        finally
        {
            // The pool clears what the ids wrote (§5.5).
            state.Pool.Return(buffer, (int)(2 * capacity));
        }

        return RpcParseStatus.Success;
    }

    /// <summary>The bytes <see cref="Canonicalise"/> may write for a token of <paramref name="tokenLength"/> bytes.</summary>
    /// <param name="tokenLength">The raw token's length.</param>
    /// <returns>The capacity: twice the token plus 32, which covers a shifted exponent.</returns>
    internal static long CanonicalCapacity(int tokenLength) => (2L * tokenLength) + 32;

    /// <summary>Writes the canonical form of an id token (see the class remarks).</summary>
    /// <param name="token">The raw id token: a JSON string with its quotes, a number, or <c>null</c>.</param>
    /// <param name="kind">The id's kind from the walk.</param>
    /// <param name="destination">At least <see cref="CanonicalCapacity"/> bytes.</param>
    /// <returns>The bytes written. A token that does not match its kind (unreachable for exposed ids) is kept raw under its own tag.</returns>
    internal static int Canonicalise(ReadOnlySpan<byte> token, RpcIdKind kind, Span<byte> destination)
    {
        switch (kind)
        {
            case RpcIdKind.String when token.Length >= 2:
                destination[0] = (byte)'s';
                if (JsonUnescaper.Unescape(token[1..^1], destination[1..], out int written) == JsonUnescapeStatus.Success)
                {
                    return 1 + written;
                }

                break;
            case RpcIdKind.Null:
                destination[0] = (byte)'n';
                return 1;
            case RpcIdKind.Integer:
            case RpcIdKind.Number:
                int length = CanonicaliseNumber(token, destination);
                if (length > 0)
                {
                    return length;
                }

                break;
        }

        destination[0] = (byte)'r';
        token.CopyTo(destination[1..]);
        return 1 + token.Length;
    }

    private static bool IsSameId(EnvelopeState state, int index, ReadOnlySpan<byte> canonical, Span<byte> scratch)
    {
        RpcMessage other = state.GetMessageRef(index);
        return state.TryResolve(other.IdRange, out ReadOnlySpan<byte> token)
            && canonical.SequenceEqual(scratch[..Canonicalise(token, other.IdKind, scratch)]);
    }

    private static void Flag(EnvelopeState state, int index)
    {
        ref RpcMessage message = ref state.GetMessageRef(index);
        message = message.WithAddedFlags(RpcMessageFlags.DuplicateIdInBatch);
    }

    // A power of two at least twice the item count, so the table stays at most half full.
    private static int TableSize(int count)
    {
        int size = 16;
        while (size < 2 * count)
        {
            size <<= 1;
        }

        return size;
    }

    // Returns 0 when the token is not exactly one RFC 8259 number.
    private static int CanonicaliseNumber(ReadOnlySpan<byte> token, Span<byte> destination)
    {
        if (JsonGrammar.ScanNumber(token, 0, out JsonNumber number) != token.Length)
        {
            return 0;
        }

        ReadOnlySpan<byte> integer = number.Integer;
        ReadOnlySpan<byte> fraction = number.Fraction;

        // The significant digits run over integer then fraction; the value is digits × 10^(exponent - fraction length).
        int total = integer.Length + fraction.Length;
        int lead = 0;
        while (lead < total && DigitAt(integer, fraction, lead) == (byte)'0')
        {
            lead++;
        }

        destination[0] = (byte)'d';
        if (lead == total)
        {
            // Every zero, -0 included, is 0.
            destination[1] = (byte)'0';
            return 2;
        }

        int last = total - 1;
        while (DigitAt(integer, fraction, last) == (byte)'0')
        {
            last--;
        }

        int pos = 1;
        if (number.Negative)
        {
            destination[pos++] = (byte)'-';
        }

        for (int k = lead; k <= last; k++)
        {
            destination[pos++] = DigitAt(integer, fraction, k);
        }

        destination[pos++] = (byte)'e';
        long adjust = (long)(total - 1 - last) - fraction.Length;
        return pos + WriteExponent(number.Exponent, number.ExponentNegative, adjust, destination[pos..]);
    }

    private static byte DigitAt(ReadOnlySpan<byte> integer, ReadOnlySpan<byte> fraction, int k) =>
        k < integer.Length ? integer[k] : fraction[k - integer.Length];

    // Writes (±digits) + adjust in decimal. |adjust| is below 2^32.
    private static int WriteExponent(ReadOnlySpan<byte> digits, bool negative, long adjust, Span<byte> destination)
    {
        int nonZero = digits.IndexOfAnyExcept((byte)'0');
        ReadOnlySpan<byte> magnitude = nonZero < 0 ? default : digits[nonZero..];
        if (magnitude.Length <= 18)
        {
            long value = 0;
            foreach (byte d in magnitude)
            {
                value = (value * 10) + (d - '0');
            }

            value = (negative ? -value : value) + adjust;
            return Utf8Formatter.TryFormat(value, destination, out int written) ? written : 0;
        }

        // |exponent| ≥ 10^18 > |adjust|: the sign stays the exponent's and only the magnitude moves, digit by digit.
        int pos = 0;
        if (negative)
        {
            destination[pos++] = (byte)'-';
        }

        long carry = negative ? -adjust : adjust;
        Span<byte> result = destination.Slice(pos, magnitude.Length + 1);
        result[0] = (byte)'0';
        magnitude.CopyTo(result[1..]);
        for (int k = result.Length - 1; k >= 0 && carry != 0; k--)
        {
            long sum = (result[k] - '0') + carry;
            long quotient = Math.DivRem(sum, 10, out long remainder);
            if (remainder < 0)
            {
                remainder += 10;
                quotient--;
            }

            result[k] = (byte)('0' + remainder);
            carry = quotient;
        }

        int lead = result.IndexOfAnyExcept((byte)'0');
        result[lead..].CopyTo(destination[pos..]);
        return pos + result.Length - lead;
    }
}
