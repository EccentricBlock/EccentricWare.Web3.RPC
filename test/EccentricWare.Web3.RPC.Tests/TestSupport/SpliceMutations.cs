using System.Text;

namespace EccentricWare.Web3.RPC.Tests.TestSupport;

/// <summary>
/// Seeded mutations of JSON seeds: each mutation overwrites, removes, inserts a token, copies a span or truncates. The
/// sequence for a seed is fixed, so a reported failure reproduces; changing the order of the random draws changes every
/// fuzz suite's inputs.
/// </summary>
internal static class SpliceMutations
{
    /// <param name="seed">The random seed.</param>
    /// <param name="count">The number of mutated payloads.</param>
    /// <param name="seeds">The payloads to mutate, one picked at random each time.</param>
    /// <param name="tokens">The byte strings an insertion picks from.</param>
    /// <param name="minOperations">The fewest edits per payload; each payload gets this plus 0 to 3 more.</param>
    /// <param name="maxCopyLength">The longest span a copy duplicates.</param>
    /// <param name="minTruncateLength">The shortest payload a truncation applies to; shorter ones are left as they are.</param>
    public static IEnumerable<byte[]> Generate(
        int seed,
        int count,
        string[] seeds,
        byte[][] tokens,
        int minOperations,
        int maxCopyLength,
        int minTruncateLength)
    {
        var random = new Random(seed);
        byte[][] seedBytes = [.. seeds.Select(Encoding.UTF8.GetBytes)];
        for (int n = 0; n < count; n++)
        {
            var bytes = new List<byte>(seedBytes[random.Next(seedBytes.Length)]);
            int operations = minOperations + random.Next(4);
            for (int op = 0; op < operations; op++)
            {
                int at = random.Next(bytes.Count + 1);
                switch (random.Next(6))
                {
                    case 0 when bytes.Count > 0:
                        bytes[Math.Min(at, bytes.Count - 1)] = (byte)random.Next(256);
                        break;
                    case 1 when bytes.Count > 0:
                        bytes.RemoveRange(Math.Min(at, bytes.Count - 1), Math.Min(1 + random.Next(6), bytes.Count - Math.Min(at, bytes.Count - 1)));
                        break;
                    case 2:
                    case 3:
                        bytes.InsertRange(at, tokens[random.Next(tokens.Length)]);
                        break;
                    case 4 when bytes.Count > 2:
                        int from = random.Next(bytes.Count - 1);
                        int length = 1 + random.Next(Math.Min(maxCopyLength, bytes.Count - from));
                        bytes.InsertRange(at, bytes.GetRange(from, length));
                        break;
                    case 5 when bytes.Count >= minTruncateLength:
                        bytes.RemoveRange(at, bytes.Count - at);
                        break;
                }
            }

            yield return [.. bytes];
        }
    }
}
