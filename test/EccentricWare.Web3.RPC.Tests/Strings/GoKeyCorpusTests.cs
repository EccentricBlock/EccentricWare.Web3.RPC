using EccentricWare.Web3.RPC.Parsing;

namespace EccentricWare.Web3.RPC.Tests.Strings;

// Independent oracle: Fixtures/go-call-object-keys.tsv records how Go encoding/json matched each raw key (see its header).
[TestClass]
public sealed class GoKeyCorpusTests
{
    private static readonly byte[] ReplacementCharacter = [0xEF, 0xBF, 0xBD];

    private sealed record CorpusLine(byte[] Raw, string Outcome, string Tag, byte[] GoDecoded);

    private static List<CorpusLine> Load()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Strings", "Fixtures", "go-call-object-keys.tsv");
        List<CorpusLine> lines = [];
        foreach (string line in File.ReadLines(path))
        {
            if (line.Length == 0 || line[0] == '#')
            {
                continue;
            }

            string[] columns = line.Split('\t');
            Assert.HasCount(4, columns, line);
            lines.Add(new CorpusLine(Convert.FromHexString(columns[0]), columns[1], columns[2], Convert.FromHexString(columns[3])));
        }

        Assert.IsGreaterThan(2_000, lines.Count);
        return lines;
    }

    // Go substitutes U+FFFD for a lone surrogate escape; the library rejects the key instead (§6.3).
    // Requires all three: Go decoded the key, we rejected it, and the raw key has a surrogate-range escape.
    // The callers also assert that Go's output holds U+FFFD.
    private static bool IsGoSurrogateSubstitution(CorpusLine line, JsonUnescapeStatus ours) =>
        line.Outcome != "syntax" && ours == JsonUnescapeStatus.InvalidEscape && HasSurrogateEscape(line.Raw);

    private static bool HasSurrogateEscape(byte[] raw)
    {
        for (int i = 0; i + 5 < raw.Length; i++)
        {
            if (raw[i] == (byte)'\\' && raw[i + 1] == (byte)'u' && (raw[i + 2] | 0x20) == 'd'
                && "89abcdefABCDEF".Contains((char)raw[i + 3], StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    [TestMethod]
    public void Matcher_AgreesWithGo()
    {
        JsonKeyMatcher matcher = new(StringsTestData.CallObject);
        byte[] scratch = new byte[JsonKeyMatcher.MaxScratchLength];
        byte[] unescaped = new byte[1024];
        int substitutions = 0;
        Dictionary<string, int> outcomes = [];

        foreach (CorpusLine line in Load())
        {
            string hex = Convert.ToHexString(line.Raw);
            JsonKeyMatchKind kind = matcher.Match(line.Raw, scratch, out int ordinal);
            JsonUnescapeStatus ours = JsonUnescaper.Unescape(line.Raw, unescaped, out _);
            Assert.IsLessThanOrEqualTo(matcher.MaxEscapedKeyLength, line.Raw.Length, $"{hex}: the corpus stays inside the length bound");
            outcomes[line.Outcome] = outcomes.GetValueOrDefault(line.Outcome) + 1;

            if (IsGoSurrogateSubstitution(line, ours))
            {
                substitutions++;
                Assert.IsGreaterThanOrEqualTo(0, line.GoDecoded.AsSpan().IndexOf(ReplacementCharacter), $"{hex}: Go is expected to substitute U+FFFD");
                Assert.AreEqual(JsonKeyMatchKind.InvalidEscape, kind, hex);
                continue;
            }

            (JsonKeyMatchKind expected, string tag) = line.Outcome switch
            {
                "exact" => (JsonKeyMatchKind.Exact, line.Tag),
                "fold" => (JsonKeyMatchKind.FoldOnly, line.Tag),
                "none" => (JsonKeyMatchKind.None, string.Empty),
                "syntax" => (JsonKeyMatchKind.InvalidEscape, string.Empty),
                _ => throw new AssertFailedException($"unknown outcome {line.Outcome}"),
            };
            Assert.AreEqual(expected, kind, hex);
            Assert.AreEqual(tag.Length == 0 ? -1 : Array.IndexOf(StringsTestData.CallObject, tag), ordinal, hex);
        }

        Assert.IsGreaterThan(50, substitutions);
        Assert.HasCount(4, outcomes);
    }

    [TestMethod]
    public void UnescaperAndGoFold_AgreeWithGo()
    {
        byte[] unescaped = new byte[1024];
        foreach (CorpusLine line in Load())
        {
            string hex = Convert.ToHexString(line.Raw);
            JsonUnescapeStatus ours = JsonUnescaper.Unescape(line.Raw, unescaped, out int written);
            if (line.Outcome == "syntax")
            {
                Assert.AreEqual(JsonUnescapeStatus.InvalidEscape, ours, hex);
                continue;
            }

            if (IsGoSurrogateSubstitution(line, ours))
            {
                Assert.IsGreaterThanOrEqualTo(0, line.GoDecoded.AsSpan().IndexOf(ReplacementCharacter), $"{hex}: Go is expected to substitute U+FFFD");
                continue;
            }

            Assert.AreEqual(JsonUnescapeStatus.Success, ours, hex);
            CollectionAssert.AreEqual(line.GoDecoded, unescaped.AsSpan(0, written).ToArray(), hex);

            // Go matched exactly one tag, or none. GoFold must fold the decoded key to that tag and to no other.
            foreach (string tag in StringsTestData.CallObject)
            {
                bool goMatched = tag == line.Tag;
                Assert.AreEqual(goMatched, GoFold.Equals(line.GoDecoded, StringsTestData.Utf8(tag)), $"{hex} against {tag}");
            }
        }
    }
}
