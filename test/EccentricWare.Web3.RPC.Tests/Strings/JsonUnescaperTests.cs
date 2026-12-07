using System.Text.Json;
using EccentricWare.Web3.RPC.Parsing;
using static EccentricWare.Web3.RPC.Tests.Strings.StringsTestData;
using static EccentricWare.Web3.RPC.Tests.TestSupport.TestPayloads;

namespace EccentricWare.Web3.RPC.Tests.Strings;

[TestClass]
public sealed class JsonUnescaperTests
{
    private static (JsonUnescapeStatus Status, string Hex) Run(string raw)
    {
        byte[] source = Utf8(raw);
        byte[] destination = new byte[source.Length];
        JsonUnescapeStatus status = JsonUnescaper.Unescape(source, destination, out int written);
        return (status, Hex(destination.AsSpan(0, written)));
    }

    [TestMethod]
    [DataRow("", "")]
    [DataRow("abc", "616263")]
    [DataRow("é€😀", "C3A9E282ACF09F9880")]
    [DataRow("a'b", "612762")]
    public void NoEscape_CopiesBytesUnchanged(string raw, string expectedHex)
    {
        (JsonUnescapeStatus status, string hex) = Run(raw);

        Assert.AreEqual(JsonUnescapeStatus.Success, status);
        Assert.AreEqual(expectedHex, hex);
    }

    [TestMethod]
    [DataRow(@"\""", "22")]
    [DataRow(@"\\", "5C")]
    [DataRow(@"\/", "2F")]
    [DataRow(@"\b", "08")]
    [DataRow(@"\f", "0C")]
    [DataRow(@"\n", "0A")]
    [DataRow(@"\r", "0D")]
    [DataRow(@"\t", "09")]
    [DataRow(@"a\nb\tc", "610A620963")]
    [DataRow(@"\\u0041", "5C7530303431")]
    public void SimpleEscapes_Decode(string raw, string expectedHex)
    {
        (JsonUnescapeStatus status, string hex) = Run(raw);

        Assert.AreEqual(JsonUnescapeStatus.Success, status);
        Assert.AreEqual(expectedHex, hex);
    }

    [TestMethod]
    [DataRow("\\u0000", "00")]
    [DataRow("\\u0041", "41")]
    [DataRow("\\u007F", "7F")]
    [DataRow("\\u0080", "C280")]
    [DataRow("\\u00e9", "C3A9")]
    [DataRow("\\u00E9", "C3A9")]
    [DataRow("\\u07FF", "DFBF")]
    [DataRow("\\u0800", "E0A080")]
    [DataRow("\\u017F", "C5BF")]
    [DataRow("\\u212A", "E284AA")]
    [DataRow("\\uD7FF", "ED9FBF")]
    [DataRow("\\uE000", "EE8080")]
    [DataRow("\\uFFFD", "EFBFBD")]
    [DataRow("\\uFFFF", "EFBFBF")]
    [DataRow("t\\u006f", "746F")]
    public void UnicodeEscapes_EncodeAsUtf8(string raw, string expectedHex)
    {
        (JsonUnescapeStatus status, string hex) = Run(raw);

        Assert.AreEqual(JsonUnescapeStatus.Success, status);
        Assert.AreEqual(expectedHex, hex);
    }

    [TestMethod]
    [DataRow("\\uD800\\uDC00", "F0908080")]
    [DataRow("\\uD83D\\uDE00", "F09F9880")]
    [DataRow("\\ud83d\\ude00", "F09F9880")]
    [DataRow("\\uDBFF\\uDFFF", "F48FBFBF")]
    [DataRow("a\\uD83D\\uDE00b", "61F09F988062")]
    public void SurrogatePairs_DecodeToOneScalar(string raw, string expectedHex)
    {
        (JsonUnescapeStatus status, string hex) = Run(raw);

        Assert.AreEqual(JsonUnescapeStatus.Success, status);
        Assert.AreEqual(expectedHex, hex);
    }

    [TestMethod]
    [DataRow(@"\uD800", DisplayName = "lone high at end")]
    [DataRow(@"\uDBFFabc", DisplayName = "lone high before text")]
    [DataRow(@"\uD800\n", DisplayName = "high before a simple escape")]
    [DataRow(@"\uD800\uD800", DisplayName = "high before high")]
    [DataRow("\\uD800\\u0041", DisplayName = "high before a BMP escape")]
    [DataRow(@"\uD800\uDC0", DisplayName = "high before a truncated low")]
    [DataRow(@"\uD800\uDCG0", DisplayName = "high before a non-hex low")]
    [DataRow(@"\uD800\", DisplayName = "high before a lone backslash")]
    [DataRow(@"\uD800😀", DisplayName = "high before a raw supplementary character")]
    [DataRow(@"\uDC00", DisplayName = "lone low")]
    [DataRow(@"\uDFFFabc", DisplayName = "lone low before text")]
    [DataRow(@"\uDC00\uD800", DisplayName = "reversed pair")]
    [DataRow(@"a\uDE00\uD83D", DisplayName = "reversed pair after text")]
    public void BadSurrogates_GiveInvalidEscape_WithoutReplacement(string raw)
    {
        (JsonUnescapeStatus status, string hex) = Run(raw);

        Assert.AreEqual(JsonUnescapeStatus.InvalidEscape, status);
        Assert.AreEqual(string.Empty, hex, "written must be 0, so no U+FFFD or partial output is exposed");
    }

    [TestMethod]
    [DataRow(@"\")]
    [DataRow(@"abc\")]
    [DataRow(@"\u")]
    [DataRow(@"\u1")]
    [DataRow(@"\u12")]
    [DataRow(@"\u123")]
    [DataRow(@"\u12G4")]
    [DataRow(@"\u-123")]
    [DataRow(@"\u 123")]
    [DataRow(@"\U0041")]
    [DataRow(@"\x41")]
    [DataRow(@"\a")]
    [DataRow(@"\'")]
    [DataRow(@"\0")]
    [DataRow(@"\ ")]
    [DataRow(@"\é")]
    public void MalformedEscapes_GiveInvalidEscape(string raw)
    {
        (JsonUnescapeStatus status, string hex) = Run(raw);

        Assert.AreEqual(JsonUnescapeStatus.InvalidEscape, status);
        Assert.AreEqual(string.Empty, hex);
    }

    [TestMethod]
    [DataRow("abc", DisplayName = "literal run")]
    [DataRow(@"ab\n", DisplayName = "simple escape")]
    [DataRow("\\u00E9", DisplayName = "2-byte escape")]
    [DataRow("\\u212A", DisplayName = "3-byte escape")]
    [DataRow("\\uD83D\\uDE00", DisplayName = "surrogate pair")]
    [DataRow("x\\u0041y\\tz", DisplayName = "mixed")]
    public void ShortDestination_ReturnsStatus_AndStaysInBounds(string raw)
    {
        byte[] source = Utf8(raw);
        byte[] full = new byte[source.Length];
        Assert.AreEqual(JsonUnescapeStatus.Success, JsonUnescaper.Unescape(source, full, out int needed));

        for (int length = 0; length < needed; length++)
        {
            byte[] buffer = new byte[length + 8];
            buffer.AsSpan().Fill(0xAA);
            JsonUnescapeStatus status = JsonUnescaper.Unescape(source, buffer.AsSpan(0, length), out int written);

            Assert.AreEqual(JsonUnescapeStatus.DestinationTooSmall, status, $"length {length}");
            Assert.AreEqual(0, written);
            Assert.IsLessThan(0, buffer.AsSpan(length).IndexOfAnyExcept((byte)0xAA), $"wrote past the destination at length {length}");
        }

        byte[] exact = new byte[needed];
        Assert.AreEqual(JsonUnescapeStatus.Success, JsonUnescaper.Unescape(source, exact, out int exactWritten));
        Assert.AreEqual(needed, exactWritten);
    }

    [TestMethod]
    [DataRow("plain")]
    [DataRow("@@u0041@@u00E9@@u212A@@uD83D@@uDE00@@n@@t@@@@@@/")]
    [DataRow("a@@u0062c@@u017Fd@@ud83d@@ude00e")]
    [DataRow("@@uDBFF@@uDFFF")]
    [DataRow("x@@uDC00")]
    [DataRow("x@@q")]
    public void InPlace_MatchesOutOfPlace(string pattern)
    {
        byte[] source = Utf8(pattern.Replace("@@", "\\", StringComparison.Ordinal));
        byte[] expected = new byte[source.Length];
        JsonUnescapeStatus expectedStatus = JsonUnescaper.Unescape(source, expected, out int expectedWritten);

        byte[] buffer = (byte[])source.Clone();
        JsonUnescapeStatus status = JsonUnescaper.Unescape(buffer, buffer, out int written);

        Assert.AreEqual(expectedStatus, status);
        Assert.AreEqual(expectedWritten, written);
        CollectionAssert.AreEqual(expected.AsSpan(0, expectedWritten).ToArray(), buffer.AsSpan(0, written).ToArray());
    }

    [TestMethod]
    public void EmptySource_SucceedsWithEmptyDestination()
    {
        Assert.AreEqual(JsonUnescapeStatus.Success, JsonUnescaper.Unescape([], [], out int written));
        Assert.AreEqual(0, written);
    }

    [TestMethod]
    public void ShortDestination_ReportedBeforeALaterInvalidEscape()
    {
        byte[] source = Utf8(@"abcdef\x");

        Assert.AreEqual(JsonUnescapeStatus.DestinationTooSmall, JsonUnescaper.Unescape(source, new byte[2], out _));
        Assert.AreEqual(JsonUnescapeStatus.InvalidEscape, JsonUnescaper.Unescape(source, new byte[source.Length], out _));
    }

    [TestMethod]
    public void EveryBmpEscape_MatchesTheBclEncoding()
    {
        byte[] destination = new byte[6];
        for (int c = 0; c <= 0xFFFF; c++)
        {
            byte[] source = Utf8($"\\u{c:X4}");
            JsonUnescapeStatus status = JsonUnescaper.Unescape(source, destination, out int written);
            if (c is >= 0xD800 and <= 0xDFFF)
            {
                Assert.AreEqual(JsonUnescapeStatus.InvalidEscape, status, $"U+{c:X4}");
                continue;
            }

            Assert.AreEqual(JsonUnescapeStatus.Success, status, $"U+{c:X4}");
            Assert.AreEqual(Hex(Utf8(((char)c).ToString())), Hex(destination.AsSpan(0, written)), $"U+{c:X4}");
        }
    }

    [TestMethod]
    public void EverySurrogatePairHighHalf_MatchesTheBclEncoding()
    {
        byte[] destination = new byte[12];
        for (int high = 0xD800; high <= 0xDBFF; high++)
        {
            foreach (int low in (int[])[0xDC00, 0xDE00, 0xDFFF])
            {
                byte[] source = Utf8($"\\u{high:X4}\\u{low:x4}");
                Assert.AreEqual(JsonUnescapeStatus.Success, JsonUnescaper.Unescape(source, destination, out int written));
                string expected = Hex(Utf8(new string([(char)high, (char)low])));
                Assert.AreEqual(expected, Hex(destination.AsSpan(0, written)));
            }
        }
    }

    // Plan acceptance: {"\uDC00abc":1} gives InvalidEscape. F4: the BCL reader accepts the token and only CopyString throws.
    [TestMethod]
    public void LoneLowSurrogateKey_ReaderAccepts_UnescaperRejects()
    {
        byte[] json = Utf8(@"{""\uDC00abc"":1}");
        Utf8JsonReader reader = new(json);
        Assert.IsTrue(reader.Read());
        Assert.IsTrue(reader.Read());
        Assert.AreEqual(JsonTokenType.PropertyName, reader.TokenType);
        Assert.IsTrue(reader.ValueIsEscaped);
        byte[] raw = reader.ValueSpan.ToArray();

        Assert.AreEqual(JsonUnescapeStatus.InvalidEscape, JsonUnescaper.Unescape(raw, new byte[raw.Length], out int written));
        Assert.AreEqual(0, written);

        bool bclThrew = false;
        try
        {
            reader.CopyString(new byte[64]);
        }
        catch (InvalidOperationException)
        {
            bclThrew = true;
        }

        Assert.IsTrue(bclThrew, "F4 regression: the BCL reader no longer throws, re-check the finding");
    }
}
