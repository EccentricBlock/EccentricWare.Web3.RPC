using System.Text;
using EccentricWare.Web3.RPC.Parsing;

namespace EccentricWare.Web3.RPC.Tests.Strings;

/// <summary>
/// Pairs of distinct keys whose folded forms share a full 32-bit <see cref="DuplicateKeySet.Hash"/> in this process.
/// The hash is seeded per process, so the pairs are found at run time by a birthday search, not hard-coded. The keys are
/// lowercase ASCII, so each is its own folded form, and an uppercase copy folds back to it. <see cref="TestAssemblySetup"/>
/// runs the searches before any test, because their large-object tables would otherwise disturb allocation tests.
/// </summary>
internal static class HashCollisions
{
    private static readonly Lazy<(string A, string B)[]> Found = new(() => Search(32));

    private static readonly Lazy<string[]> Bucket = new(() => SearchBucket(64, BucketMask));

    /// <summary>The bucket mask of a 128-bucket index; equal low bits also share a bucket in every smaller index.</summary>
    public const int BucketMask = 127;

    /// <summary>Thirty-two colliding pairs, every key distinct.</summary>
    public static (string A, string B)[] Pairs => Found.Value;

    /// <summary>
    /// Sixty-four distinct keys whose hashes agree in the bits <see cref="BucketMask"/> keeps, so they share one bucket
    /// chain in every index of up to 128 buckets (the index masks the hash with its size less one).
    /// </summary>
    public static string[] SameBucket => Bucket.Value;

    private static string[] SearchBucket(int count, int mask)
    {
        List<string> keys = [Key(0)];
        int bucket = DuplicateKeySet.Hash(Encoding.ASCII.GetBytes(Key(0))) & mask;
        for (int i = 1; keys.Count < count; i++)
        {
            if ((DuplicateKeySet.Hash(Encoding.ASCII.GetBytes(Key(i))) & mask) == bucket)
            {
                keys.Add(Key(i));
            }
        }

        return [.. keys];
    }

    private static (string A, string B)[] Search(int count)
    {
        // About 2^16 keys give one full collision; 32 pairs need about 550,000 keys, well under a second of hashing.
        Dictionary<int, int> seen = [];
        List<(string, string)> pairs = [];
        HashSet<int> used = [];
        for (int i = 0; pairs.Count < count; i++)
        {
            int hash = DuplicateKeySet.Hash(Encoding.ASCII.GetBytes(Key(i)));
            if (seen.TryGetValue(hash, out int other))
            {
                if (used.Add(other) && used.Add(i))
                {
                    pairs.Add((Key(other), Key(i)));
                }
            }
            else
            {
                seen.Add(hash, i);
            }
        }

        return [.. pairs];
    }

    private static string Key(int i) => $"h{i:x}";
}
