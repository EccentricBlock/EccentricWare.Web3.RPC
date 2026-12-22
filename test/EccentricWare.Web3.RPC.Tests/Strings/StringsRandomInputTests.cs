using EccentricWare.Web3.RPC.Buffers;
using System.Text;
using System.Text.Json;
using EccentricWare.Web3.RPC.Parsing;

namespace EccentricWare.Web3.RPC.Tests.Strings;

// 10^5 seeded random inputs per test. Any exception fails the test. The unescaper is also checked against the BCL reader
// wherever the reader accepts the string token.
[TestClass]
public sealed class StringsRandomInputTests
{
    private const int Iterations = 100_000;
    private const int Seed = 20261125;

    // Fragments weighted towards escape syntax, surrogate halves and the fold runes.
    private static readonly string[] Fragments =
    [
        "\\", "\\", "\\", "u", "u", "U", "D8", "DB", "DC", "DF", "d8", "dc", "00", "0", "7F", "FF", "17F", "212A", "G", "x",
        "\\u", "\\u", "\\uD83D", "\\uDE00", "\\uDC00", "\\uD800", "\\u017F", "\\u212A", "\\n", "\\\"", "\\/", "\\b",
        "a", "s", "S", "k", "K", "to", "TO", "ſ", "K", "ı", "İ", "é", "😀", "\"", " ", "'",
    ];

    private static byte[] RandomKey(Random random)
    {
        if (random.Next(8) == 0)
        {
            // Arbitrary bytes, including invalid UTF-8 and control bytes.
            byte[] bytes = new byte[random.Next(0, 24)];
            random.NextBytes(bytes);
            return bytes;
        }

        StringBuilder builder = new();
        int parts = random.Next(0, 10);
        for (int i = 0; i < parts; i++)
        {
            builder.Append(Fragments[random.Next(Fragments.Length)]);
        }

        return Encoding.UTF8.GetBytes(builder.ToString());
    }

    [TestMethod]
    public void Unescaper_RandomInputs_NeverThrows_StaysInBounds_AndAgreesWithTheBcl()
    {
        Random random = new(Seed);
        byte[] reference = new byte[512];
        int compared = 0;
        int rejectedByBoth = 0;

        for (int n = 0; n < Iterations; n++)
        {
            byte[] source = RandomKey(random);
            int length = random.Next(0, source.Length + 3);
            byte[] buffer = new byte[length + 4];
            buffer.AsSpan().Fill(0xAA);

            JsonUnescapeStatus status = JsonUnescaper.Unescape(source, buffer.AsSpan(0, length), out int written);

            Assert.IsLessThan(0, buffer.AsSpan(length).IndexOfAnyExcept((byte)0xAA), $"wrote past the destination: {Convert.ToHexString(source)}");
            Assert.IsLessThanOrEqualTo(Math.Min(length, source.Length), written);
            Assert.IsTrue(status == JsonUnescapeStatus.Success || written == 0);

            byte[] full = new byte[source.Length];
            JsonUnescapeStatus fullStatus = JsonUnescaper.Unescape(source, full, out int fullWritten);
            Assert.AreNotEqual(JsonUnescapeStatus.DestinationTooSmall, fullStatus, "source.Length bytes always suffice");
            if (status == JsonUnescapeStatus.Success)
            {
                CollectionAssert.AreEqual(full.AsSpan(0, fullWritten).ToArray(), buffer.AsSpan(0, written).ToArray());
            }

            byte[] inPlace = (byte[])source.Clone();
            Assert.AreEqual(fullStatus, JsonUnescaper.Unescape(inPlace, inPlace, out int inPlaceWritten), "in place");
            if (fullStatus == JsonUnescapeStatus.Success)
            {
                CollectionAssert.AreEqual(full.AsSpan(0, fullWritten).ToArray(), inPlace.AsSpan(0, inPlaceWritten).ToArray(), "in place");
            }

            if (TryBclUnescape(source, reference, out int bclWritten, out bool bclThrewOnSurrogate))
            {
                compared++;
                Assert.AreEqual(JsonUnescapeStatus.Success, fullStatus, Convert.ToHexString(source));
                CollectionAssert.AreEqual(reference.AsSpan(0, bclWritten).ToArray(), full.AsSpan(0, fullWritten).ToArray(), Convert.ToHexString(source));
            }
            else if (bclThrewOnSurrogate)
            {
                rejectedByBoth++;
                Assert.AreEqual(JsonUnescapeStatus.InvalidEscape, fullStatus, Convert.ToHexString(source));
            }
        }

        // The generator must reach both differential branches often enough to mean something.
        Assert.IsGreaterThan(Iterations / 10, compared, $"compared {compared}");
        Assert.IsGreaterThan(Iterations / 100, rejectedByBoth, $"surrogate rejections {rejectedByBoth}");
    }

    // Returns true when the reader accepts "source" as a string token and CopyString succeeds.
    // bclThrewOnSurrogate is true when Read accepted the token but CopyString threw (F4).
    private static bool TryBclUnescape(byte[] source, byte[] destination, out int written, out bool bclThrewOnSurrogate)
    {
        written = 0;
        bclThrewOnSurrogate = false;
        if (!System.Text.Unicode.Utf8.IsValid(source))
        {
            return false;
        }

        byte[] json = new byte[source.Length + 2];
        json[0] = (byte)'"';
        source.CopyTo(json, 1);
        json[^1] = (byte)'"';

        Utf8JsonReader reader = new(json);
        try
        {
            if (!reader.Read() || reader.TokenType != JsonTokenType.String || reader.BytesConsumed != json.Length)
            {
                return false;
            }
        }
        catch (JsonException)
        {
            return false;
        }

        try
        {
            written = reader.CopyString(destination);
            return true;
        }
        catch (InvalidOperationException)
        {
            bclThrewOnSurrogate = true;
            return false;
        }
    }

    [TestMethod]
    public void Fold_Matcher_AndDuplicateSet_RandomInputs_NeverThrow_AndStayConsistent()
    {
        Random random = new(Seed + 1);
        JsonKeyMatcher matcher = new(StringsTestData.CallObject);
        byte[] scratch = new byte[JsonKeyMatcher.MaxScratchLength];
        byte[] unescaped = new byte[256];
        byte[] foldedLeft = new byte[256];
        byte[] foldedRight = new byte[256];
        DuplicateKeySet set = new(RpcBufferPool.Shared);

        // Most keys of the chained set come from one bucket chain (genuine hashes), with fold variants and random keys.
        DuplicateKeySet chained = new(RpcBufferPool.Shared);
        List<(byte[] Exact, byte[] Folded)> model = [];
        byte[][] sameBucket = [.. HashCollisions.SameBucket.SelectMany(k => new[] { Encoding.UTF8.GetBytes(k), Encoding.UTF8.GetBytes(k.ToUpperInvariant()) })];
        HashSet<string> bucketKeys = [.. HashCollisions.SameBucket];
        int longestChain = 0;

        for (int n = 0; n < Iterations; n++)
        {
            byte[] left = RandomKey(random);
            byte[] right = random.Next(4) == 0 ? left : RandomKey(random);

            bool equal = GoFold.Equals(left, right);
            Assert.AreEqual(equal, GoFold.Equals(right, left));
            Assert.IsTrue(GoFold.Equals(left, left));
            Assert.IsTrue(GoFold.TryFold(left, foldedLeft, out int leftLength));
            Assert.IsTrue(GoFold.TryFold(right, foldedRight, out int rightLength));
            Assert.AreEqual(equal, foldedLeft.AsSpan(0, leftLength).SequenceEqual(foldedRight.AsSpan(0, rightLength)));

            JsonKeyMatchKind kind = matcher.Match(left, scratch, out int ordinal);
            JsonUnescapeStatus status = JsonUnescaper.Unescape(left, unescaped, out int written);
            switch (kind)
            {
                case JsonKeyMatchKind.Exact:
                    Assert.IsTrue(matcher.GetKey(ordinal).SequenceEqual(unescaped.AsSpan(0, written)));
                    break;
                case JsonKeyMatchKind.FoldOnly:
                    Assert.IsTrue(GoFold.Equals(matcher.GetKey(ordinal), unescaped.AsSpan(0, written)));
                    break;
                case JsonKeyMatchKind.InvalidEscape:
                    Assert.AreEqual(JsonUnescapeStatus.InvalidEscape, status);
                    break;
                default:
                    Assert.AreEqual(-1, ordinal);
                    break;
            }

            if (n % 50 == 0)
            {
                set.Reset();
                chained.Reset();
                model.Clear();
            }

            DuplicateKeySetStatus setStatus = set.Add(left, out _);
            Assert.AreNotEqual(DuplicateKeySetStatus.BudgetExhausted, setStatus, "the shared pool has no budget");

            byte[] key = random.Next(4) == 0 ? left : sameBucket[random.Next(sameBucket.Length)];
            AssertMatchesNaiveModel(chained, model, key);
            if (chained.IsHashed)
            {
                // Fold variants hash their folded form, so every stored key that folds to a bucket key is in the chain.
                longestChain = Math.Max(longestChain, model.Count(m => bucketKeys.Contains(Encoding.UTF8.GetString(m.Folded))));
            }
        }

        Assert.IsGreaterThan(20, longestChain, "the hashed index held long same-bucket chains");
    }

    // Naive reference: a list of every stored key's unescaped and folded bytes, searched linearly.
    private static void AssertMatchesNaiveModel(DuplicateKeySet set, List<(byte[] Exact, byte[] Folded)> model, byte[] key)
    {
        DuplicateKeySetStatus status = set.Add(key, out DuplicateKeyKind kind);
        byte[] exact = new byte[key.Length];
        if (JsonUnescaper.Unescape(key, exact, out int written) != JsonUnescapeStatus.Success)
        {
            Assert.AreEqual(DuplicateKeySetStatus.InvalidEscape, status, Convert.ToHexString(key));
            return;
        }

        exact = exact[..written];
        byte[] folded = new byte[written];
        Assert.IsTrue(GoFold.TryFold(exact, folded, out int foldedLength));
        folded = folded[..foldedLength];
        DuplicateKeyKind expected = model.Exists(m => m.Exact.AsSpan().SequenceEqual(exact)) ? DuplicateKeyKind.Exact
            : model.Exists(m => m.Folded.AsSpan().SequenceEqual(folded)) ? DuplicateKeyKind.FoldOnly
            : DuplicateKeyKind.None;
        Assert.AreEqual(DuplicateKeySetStatus.Success, status, Convert.ToHexString(key));
        Assert.AreEqual(expected, kind, Convert.ToHexString(key));
        if (expected != DuplicateKeyKind.Exact)
        {
            model.Add((exact, folded));
        }

        Assert.AreEqual(model.Count, set.Count);
    }
}
