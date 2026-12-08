using EccentricWare.Web3.RPC.Parsing;
using static EccentricWare.Web3.RPC.Tests.Strings.StringsTestData;
using static EccentricWare.Web3.RPC.Tests.TestSupport.TestPayloads;

namespace EccentricWare.Web3.RPC.Tests.Strings;

[TestClass]
public sealed class JsonKeyMatcherTests
{
    private static readonly JsonKeyMatcher CallObject = new(StringsTestData.CallObject);
    private static readonly JsonKeyMatcher Envelope = new(StringsTestData.Envelope);

    private static (JsonKeyMatchKind Kind, int Ordinal) Match(JsonKeyMatcher matcher, string raw)
    {
        byte[] scratch = new byte[JsonKeyMatcher.MaxScratchLength];
        JsonKeyMatchKind kind = matcher.Match(Utf8(raw), scratch, out int ordinal);
        return (kind, ordinal);
    }

    [TestMethod]
    public void EveryKnownKey_MatchesExactly_WithItsOrdinal()
    {
        foreach (string[] table in AppendixBTables)
        {
            JsonKeyMatcher matcher = new(table);
            for (int i = 0; i < table.Length; i++)
            {
                Assert.AreEqual((JsonKeyMatchKind.Exact, i), Match(matcher, table[i]), table[i]);
                CollectionAssert.AreEqual(Utf8(table[i]), matcher.GetKey(i).ToArray());
            }
        }
    }

    [TestMethod]
    [DataRow("t\\u006f", DisplayName = "one escaped letter")]
    [DataRow("\\u0074\\u006F", DisplayName = "every letter escaped")]
    [DataRow("\\u0074o", DisplayName = "first letter escaped")]
    public void EscapedTo_MatchesToExactly(string raw)
    {
        Assert.AreEqual((JsonKeyMatchKind.Exact, 1), Match(CallObject, raw));
    }

    [TestMethod]
    [DataRow("TO", "to")]
    [DataRow("To", "to")]
    [DataRow("T\\u004F", "to")]
    [DataRow("GASPRICE", "gasPrice")]
    [DataRow("acceſſList", "accessList")]
    [DataRow("acce\\u017F\\u017FList", "accessList")]
    [DataRow("blobVerſionedHasheſ", "blobVersionedHashes")]
    [DataRow("K", null)]
    public void FoldVariants_MatchFoldOnly(string raw, string? expectedKey)
    {
        (JsonKeyMatchKind kind, int ordinal) = Match(CallObject, raw);

        if (expectedKey is null)
        {
            Assert.AreEqual(JsonKeyMatchKind.None, kind, "no call-object key is a lone k");
            return;
        }

        Assert.AreEqual(JsonKeyMatchKind.FoldOnly, kind);
        Assert.AreEqual(Array.IndexOf(StringsTestData.CallObject, expectedKey), ordinal);
    }

    [TestMethod]
    [DataRow("paramſ", 3)]
    [DataRow("Method", 2)]
    [DataRow("ID", 1)]
    [DataRow("JSONRPC", 0)]
    [DataRow("jsonrpc\\u0020", -1)]
    public void EnvelopeFoldVariants_AreClassified(string raw, int expectedOrdinal)
    {
        (JsonKeyMatchKind kind, int ordinal) = Match(Envelope, raw);

        Assert.AreEqual(expectedOrdinal < 0 ? JsonKeyMatchKind.None : JsonKeyMatchKind.FoldOnly, kind);
        Assert.AreEqual(expectedOrdinal, ordinal);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("t")]
    [DataRow("too")]
    [DataRow("tö")]
    [DataRow("ıd")]
    [DataRow("İD")]
    [DataRow("Ｔo")]
    [DataRow("t\0")]
    [DataRow(@"t\u0000")]
    [DataRow("maxPriorityFeePerGasX")]
    public void UnknownKeys_MatchNone(string raw)
    {
        Assert.AreEqual((JsonKeyMatchKind.None, -1), Match(CallObject, raw));
        Assert.AreEqual((JsonKeyMatchKind.None, -1), Match(Envelope, raw));
    }

    [TestMethod]
    [DataRow(@"\uDC00abc")]
    [DataRow(@"\uD800")]
    [DataRow(@"t\x")]
    [DataRow(@"to\")]
    public void InvalidEscapes_AreReported(string raw)
    {
        Assert.AreEqual((JsonKeyMatchKind.InvalidEscape, -1), Match(CallObject, raw));
    }

    [TestMethod]
    public void EscapedKeyAtTheBound_IsUnescaped()
    {
        // "t" + backslash-x padding to exactly MaxEscapedKeyLength: unescaping runs and finds the bad escape.
        string raw = "t" + new string('a', CallObject.MaxEscapedKeyLength - 3) + @"\x";
        Assert.HasCount(CallObject.MaxEscapedKeyLength, Utf8(raw));

        Assert.AreEqual((JsonKeyMatchKind.InvalidEscape, -1), Match(CallObject, raw));
    }

    [TestMethod]
    public void EscapedKeyOverTheBound_IsRejectedOnLengthAlone()
    {
        // One byte longer, and still carrying an invalid escape. None (not InvalidEscape) and an untouched scratch
        // show that the matcher never unescaped it.
        byte[] raw = Utf8("t" + new string('a', CallObject.MaxEscapedKeyLength - 2) + @"\x");
        Assert.HasCount(CallObject.MaxEscapedKeyLength + 1, raw);
        byte[] scratch = new byte[JsonKeyMatcher.MaxScratchLength];
        scratch.AsSpan().Fill(0xAA);

        JsonKeyMatchKind kind = CallObject.Match(raw, scratch, out int ordinal);

        Assert.AreEqual(JsonKeyMatchKind.None, kind);
        Assert.AreEqual(-1, ordinal);
        Assert.IsLessThan(0, scratch.AsSpan().IndexOfAnyExcept((byte)0xAA), "the scratch was written");
    }

    [TestMethod]
    public void EscapedFormOfTheLongestKey_FitsTheBound()
    {
        // Every character of the longest key as \uXXXX is 6 × MaxKeyLength bytes, inside the bound.
        string longest = "maxPriorityFeePerGas";
        Assert.AreEqual(longest.Length, CallObject.MaxKeyLength);
        string raw = string.Concat(longest.Select(c => $"\\u{(int)char.ToUpperInvariant(c):X4}"));

        Assert.AreEqual((JsonKeyMatchKind.FoldOnly, 5), Match(CallObject, raw));
    }

    [TestMethod]
    public void UnescapedLongKey_MatchesNone()
    {
        Assert.AreEqual((JsonKeyMatchKind.None, -1), Match(CallObject, new string('a', 10_000)));
    }

    [TestMethod]
    public void ScratchShorterThanRequired_IsACallerError()
    {
        byte[] raw = Utf8("to");
        byte[] scratch = new byte[CallObject.RequiredScratchLength - 1];

        Assert.ThrowsExactly<ArgumentException>(() => CallObject.Match(raw, scratch, out _));
        Assert.AreEqual(JsonKeyMatchKind.Exact, CallObject.Match(raw, new byte[CallObject.RequiredScratchLength], out _));
    }

    [TestMethod]
    public void AppendixBTables_FitTheScratchBound()
    {
        foreach (string[] table in AppendixBTables)
        {
            Assert.IsLessThanOrEqualTo(JsonKeyMatcher.MaxScratchLength, new JsonKeyMatcher(table).RequiredScratchLength);
        }
    }

    [TestMethod]
    public void Bounds_FollowTheSpecFormula()
    {
        Assert.AreEqual(20, CallObject.MaxKeyLength);
        Assert.AreEqual((6 * 20) + 12, CallObject.MaxEscapedKeyLength);
        Assert.AreEqual(19, CallObject.Count);
    }

    [TestMethod]
    public void Constructor_RejectsInvalidTables()
    {
        Assert.ThrowsExactly<ArgumentException>(() => new JsonKeyMatcher());
        Assert.ThrowsExactly<ArgumentException>(() => new JsonKeyMatcher(""));
        Assert.ThrowsExactly<ArgumentException>(() => new JsonKeyMatcher("a", null!));
        Assert.ThrowsExactly<ArgumentException>(() => new JsonKeyMatcher("tö"));
        Assert.ThrowsExactly<ArgumentException>(() => new JsonKeyMatcher("to", "to"));
        Assert.ThrowsExactly<ArgumentException>(() => new JsonKeyMatcher("to", "TO"));
        Assert.ThrowsExactly<ArgumentException>(() => new JsonKeyMatcher(new string('a', 41)));
        Assert.ThrowsExactly<ArgumentException>(() => new JsonKeyMatcher(Enumerable.Range(0, 65).Select(i => $"k{i}").ToArray()));
    }

    [TestMethod]
    public void Constructor_AcceptsLimits()
    {
        Assert.AreEqual(JsonKeyMatcher.MaxScratchLength - 4, new JsonKeyMatcher(new string('a', 40)).RequiredScratchLength);
        Assert.AreEqual(64, new JsonKeyMatcher(Enumerable.Range(0, 64).Select(i => $"k{i}").ToArray()).Count);
    }
}
