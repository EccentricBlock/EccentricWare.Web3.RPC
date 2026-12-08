using System.Text;

namespace EccentricWare.Web3.RPC.Tests.TestSupport;

/// <summary>
/// Payload text helpers. JSON escapes in test strings are written <c>\\u</c>, so the payload holds a backslash.
/// </summary>
internal static class TestPayloads
{
    public static byte[] Utf8(string json) => Encoding.UTF8.GetBytes(json);

    /// <summary>The absolute offset of the <paramref name="occurrence"/>-th (0-based) <paramref name="text"/> in <paramref name="payload"/>.</summary>
    public static int OffsetOf(byte[] payload, string text, int occurrence = 0)
    {
        byte[] needle = Utf8(text);
        int from = 0;
        for (int i = 0; ; i++)
        {
            int index = payload.AsSpan(from).IndexOf(needle);
            if (index < 0)
            {
                throw new ArgumentException($"'{text}' occurrence {occurrence} is not in the payload.", nameof(text));
            }

            if (i == occurrence)
            {
                return from + index;
            }

            from += index + 1;
        }
    }
}
