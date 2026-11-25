using System.Diagnostics;
using System.Text;

namespace EccentricWare.Web3.RPC.Parsing;

/// <summary>
/// Matches raw JSON member names against one table of known ASCII keys (§6.3, Appendix B).
/// An instance is immutable and safe to share across threads.
/// </summary>
/// <remarks>
/// <para>Matching order:</para>
/// <list type="number">
/// <item><description>An escaped key longer than <see cref="MaxEscapedKeyLength"/> is <see cref="JsonKeyMatchKind.None"/> on its length alone.</description></item>
/// <item><description>Any other escaped key is unescaped into the caller's scratch. An invalid escape gives <see cref="JsonKeyMatchKind.InvalidEscape"/>.</description></item>
/// <item><description>Exact match: length first, then bytes.</description></item>
/// <item><description>On a miss, <see cref="GoFold.Equals"/> against each known key.</description></item>
/// </list>
/// <para>
/// §6.3 step 2 suggests a 256-byte stack buffer, but §6.3 also forbids <c>stackalloc</c> inside the iterative walk.
/// The caller therefore supplies the scratch, for example a per-envelope pooled buffer of
/// <see cref="MaxScratchLength"/> bytes that serves every table.
/// </para>
/// <para>
/// A key rejected on length is never unescaped, so this type does not validate its escapes.
/// The walk validates them when it adds the key to <see cref="DuplicateKeySet"/>.
/// </para>
/// </remarks>
internal sealed class JsonKeyMatcher
{
    /// <summary>The largest scratch any table needs. The constructor rejects tables that would need more.</summary>
    public const int MaxScratchLength = 256;

    /// <summary>The most keys a table can hold, so that the walk can track seen keys in a <see cref="ulong"/> mask.</summary>
    public const int MaxKeys = 64;

    private readonly byte[][] _keys;

    /// <summary>Builds a table. Ordinals follow the order of <paramref name="keys"/>.</summary>
    /// <param name="keys">Distinct, non-empty ASCII keys, no two of which fold to each other.</param>
    /// <exception cref="ArgumentException">The table breaks one of the rules above, or needs more than <see cref="MaxScratchLength"/> bytes of scratch.</exception>
    public JsonKeyMatcher(params ReadOnlySpan<string> keys)
    {
        if (keys.Length is 0 or > MaxKeys)
        {
            throw new ArgumentException($"A key table holds 1 to {MaxKeys} keys.", nameof(keys));
        }

        _keys = new byte[keys.Length][];
        for (int i = 0; i < keys.Length; i++)
        {
            string key = keys[i];
            if (string.IsNullOrEmpty(key) || !Ascii.IsValid(key))
            {
                throw new ArgumentException($"Key {i} is empty or not ASCII.", nameof(keys));
            }

            byte[] bytes = Encoding.ASCII.GetBytes(key);
            for (int j = 0; j < i; j++)
            {
                if (GoFold.Equals(bytes, _keys[j]))
                {
                    throw new ArgumentException($"Keys {j} and {i} fold to the same name.", nameof(keys));
                }
            }

            _keys[i] = bytes;
            MaxKeyLength = Math.Max(MaxKeyLength, bytes.Length);
        }

        if (MaxEscapedKeyLength > MaxScratchLength)
        {
            throw new ArgumentException($"The longest key needs more than {MaxScratchLength} bytes of scratch.", nameof(keys));
        }
    }

    /// <summary>The number of known keys.</summary>
    public int Count => _keys.Length;

    /// <summary>The length of the longest known key.</summary>
    public int MaxKeyLength { get; }

    /// <summary>
    /// 6 × <see cref="MaxKeyLength"/> + 12 (§6.3). Every character that folds to ASCII takes at most 6 escaped bytes
    /// (<c>\uXXXX</c>), so a longer escaped key cannot match.
    /// </summary>
    public int MaxEscapedKeyLength => (6 * MaxKeyLength) + 12;

    /// <summary>The scratch length <see cref="Match"/> requires. Never more than <see cref="MaxScratchLength"/>.</summary>
    public int RequiredScratchLength => MaxEscapedKeyLength;

    /// <summary>Returns the known key with the given ordinal.</summary>
    /// <param name="ordinal">An ordinal from 0 to <see cref="Count"/> − 1.</param>
    public ReadOnlySpan<byte> GetKey(int ordinal) => _keys[ordinal];

    /// <summary>Matches one raw member name. Never throws for any <paramref name="rawKey"/>.</summary>
    /// <param name="rawKey">The bytes between the key's quotes, possibly escaped.</param>
    /// <param name="scratch">
    /// At least <see cref="RequiredScratchLength"/> bytes. Overwritten only when the key is escaped and within <see cref="MaxEscapedKeyLength"/>.
    /// </param>
    /// <param name="ordinal">The known key's ordinal for <see cref="JsonKeyMatchKind.Exact"/> and <see cref="JsonKeyMatchKind.FoldOnly"/>; −1 otherwise.</param>
    /// <exception cref="ArgumentException"><paramref name="scratch"/> is shorter than <see cref="RequiredScratchLength"/>. This is a caller bug and does not depend on the input.</exception>
    public JsonKeyMatchKind Match(ReadOnlySpan<byte> rawKey, Span<byte> scratch, out int ordinal)
    {
        ordinal = -1;
        if (scratch.Length < RequiredScratchLength)
        {
            ThrowScratchTooShort();
        }

        ReadOnlySpan<byte> key = rawKey;
        if (rawKey.Contains((byte)'\\'))
        {
            if (rawKey.Length > MaxEscapedKeyLength)
            {
                return JsonKeyMatchKind.None;
            }

            JsonUnescapeStatus status = JsonUnescaper.Unescape(rawKey, scratch, out int written);
            Debug.Assert(status != JsonUnescapeStatus.DestinationTooSmall, "Scratch covers MaxEscapedKeyLength, and output never exceeds input.");
            if (status != JsonUnescapeStatus.Success)
            {
                return JsonKeyMatchKind.InvalidEscape;
            }

            key = scratch[..written];
        }

        byte[][] keys = _keys;
        for (int i = 0; i < keys.Length; i++)
        {
            if (keys[i].Length == key.Length && key.SequenceEqual(keys[i]))
            {
                ordinal = i;
                return JsonKeyMatchKind.Exact;
            }
        }

        for (int i = 0; i < keys.Length; i++)
        {
            if (GoFold.Equals(key, keys[i]))
            {
                ordinal = i;
                return JsonKeyMatchKind.FoldOnly;
            }
        }

        return JsonKeyMatchKind.None;
    }

    private static void ThrowScratchTooShort() =>
        throw new ArgumentException("The scratch is shorter than RequiredScratchLength.", "scratch");
}
