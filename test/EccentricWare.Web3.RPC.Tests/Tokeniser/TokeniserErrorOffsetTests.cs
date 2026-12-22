using System.Text;
using EccentricWare.Web3.RPC.Parsing;

namespace EccentricWare.Web3.RPC.Tests.Tokeniser;

/// <summary>
/// Exact error offsets for every error class (§6.1: the first offending byte, absolute). For
/// <see cref="JsonTokenizerError.UnexpectedEnd"/> no byte offends, and the offset is the end of the input.
/// Each case also runs with a base offset of 1,000 to show the offset is absolute.
/// </summary>
[TestClass]
public sealed class TokeniserErrorOffsetTests
{
    [TestMethod]
    [DataRow("", nameof(JsonTokenizerError.UnexpectedEnd), 0)]
    [DataRow("   ", nameof(JsonTokenizerError.UnexpectedEnd), 3)]
    [DataRow("[", nameof(JsonTokenizerError.UnexpectedEnd), 1)]
    [DataRow("{\"a\":", nameof(JsonTokenizerError.UnexpectedEnd), 5)]
    [DataRow("{\"a\":1,", nameof(JsonTokenizerError.UnexpectedEnd), 7)]
    [DataRow("{\"a\"", nameof(JsonTokenizerError.UnexpectedEnd), 4)]
    [DataRow("\"abc", nameof(JsonTokenizerError.UnexpectedEnd), 4)]
    [DataRow("\"\\", nameof(JsonTokenizerError.UnexpectedEnd), 2)]
    [DataRow("\"\\u00", nameof(JsonTokenizerError.UnexpectedEnd), 5)]
    [DataRow("[1,", nameof(JsonTokenizerError.UnexpectedEnd), 3)]
    [DataRow("tru", nameof(JsonTokenizerError.UnexpectedEnd), 3)]
    [DataRow("-", nameof(JsonTokenizerError.UnexpectedEnd), 1)]
    [DataRow("[-", nameof(JsonTokenizerError.UnexpectedEnd), 2)]
    [DataRow("[1", nameof(JsonTokenizerError.UnexpectedEnd), 2)]
    [DataRow("[1.5e", nameof(JsonTokenizerError.UnexpectedEnd), 5)]
    [DataRow("]", nameof(JsonTokenizerError.UnexpectedByte), 0)]
    [DataRow(" ,", nameof(JsonTokenizerError.UnexpectedByte), 1)]
    [DataRow("[}", nameof(JsonTokenizerError.UnexpectedByte), 1)]
    [DataRow("{]", nameof(JsonTokenizerError.UnexpectedByte), 1)]
    [DataRow("[1,]", nameof(JsonTokenizerError.UnexpectedByte), 3)]
    [DataRow("{\"a\":1,}", nameof(JsonTokenizerError.UnexpectedByte), 7)]
    [DataRow("{\"a\" 1}", nameof(JsonTokenizerError.UnexpectedByte), 5)]
    [DataRow("{\"a\":}", nameof(JsonTokenizerError.UnexpectedByte), 5)]
    [DataRow("{\"a\":1 \"b\":2}", nameof(JsonTokenizerError.UnexpectedByte), 7)]
    [DataRow("[1 2]", nameof(JsonTokenizerError.UnexpectedByte), 3)]
    [DataRow("[\"a\":1]", nameof(JsonTokenizerError.UnexpectedByte), 4)]
    [DataRow("[1:2]", nameof(JsonTokenizerError.InvalidNumber), 2)]
    [DataRow("[\"a\" \"b\"]", nameof(JsonTokenizerError.UnexpectedByte), 5)]
    [DataRow("{a:1}", nameof(JsonTokenizerError.UnexpectedByte), 1)]
    [DataRow("{,}", nameof(JsonTokenizerError.UnexpectedByte), 1)]
    [DataRow("[,1]", nameof(JsonTokenizerError.UnexpectedByte), 1)]
    [DataRow("[/**/1]", nameof(JsonTokenizerError.UnexpectedByte), 1)]
    [DataRow("[1/2]", nameof(JsonTokenizerError.UnexpectedByte), 2)]
    [DataRow("{\"a\"/*c*/:1}", nameof(JsonTokenizerError.UnexpectedByte), 4)]
    [DataRow("True", nameof(JsonTokenizerError.UnexpectedByte), 0)]
    [DataRow("[\"a\tb\"]", nameof(JsonTokenizerError.ControlCharacterInString), 3)]
    [DataRow("{\"k\nk\":1}", nameof(JsonTokenizerError.ControlCharacterInString), 3)]
    [DataRow("\"\0\"", nameof(JsonTokenizerError.ControlCharacterInString), 1)]
    [DataRow("[\"\\x\"]", nameof(JsonTokenizerError.InvalidEscape), 3)]
    [DataRow("[\"\\u12G4\"]", nameof(JsonTokenizerError.InvalidEscape), 6)]
    [DataRow("[\"\\u\"]", nameof(JsonTokenizerError.InvalidEscape), 4)]
    [DataRow("\"\\u00e\"", nameof(JsonTokenizerError.InvalidEscape), 6)]
    [DataRow("\"\\U0041\"", nameof(JsonTokenizerError.InvalidEscape), 2)]
    [DataRow("{\"\\a\":1}", nameof(JsonTokenizerError.InvalidEscape), 3)]
    [DataRow("[01]", nameof(JsonTokenizerError.InvalidNumber), 2)]
    [DataRow("[1.]", nameof(JsonTokenizerError.InvalidNumber), 3)]
    [DataRow("[1.e5]", nameof(JsonTokenizerError.InvalidNumber), 3)]
    [DataRow("[1e]", nameof(JsonTokenizerError.InvalidNumber), 3)]
    [DataRow("[1e+]", nameof(JsonTokenizerError.InvalidNumber), 4)]
    [DataRow("[-a]", nameof(JsonTokenizerError.InvalidNumber), 2)]
    [DataRow("[--1]", nameof(JsonTokenizerError.InvalidNumber), 2)]
    [DataRow("[1x]", nameof(JsonTokenizerError.InvalidNumber), 2)]
    [DataRow("[0x10]", nameof(JsonTokenizerError.InvalidNumber), 2)]
    [DataRow("[1.5.5]", nameof(JsonTokenizerError.InvalidNumber), 4)]
    [DataRow("1x", nameof(JsonTokenizerError.InvalidNumber), 1)]
    [DataRow("[1\"a\"]", nameof(JsonTokenizerError.InvalidNumber), 2)]
    [DataRow("[tx]", nameof(JsonTokenizerError.InvalidLiteral), 2)]
    [DataRow("[trUe]", nameof(JsonTokenizerError.InvalidLiteral), 3)]
    [DataRow("[nulL]", nameof(JsonTokenizerError.InvalidLiteral), 4)]
    [DataRow("[fals]", nameof(JsonTokenizerError.InvalidLiteral), 5)]
    [DataRow("nulx", nameof(JsonTokenizerError.InvalidLiteral), 3)]
    public void Read_Malformed_ReportsFirstOffendingByte(string json, string error, int offset)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(json);
        var expected = Enum.Parse<JsonTokenizerError>(error);
        AssertError(bytes, TokeniserOracle.DefaultMaxDepth, expected, offset, baseOffset: 0);
        AssertError(bytes, TokeniserOracle.DefaultMaxDepth, expected, offset, baseOffset: 1000);
    }

    [TestMethod]
    [DataRow("[[[", 2, 2)]
    [DataRow("[[[]]]", 2, 2)]
    [DataRow("{\"a\":{\"a\":{}}}", 2, 10)]
    [DataRow("[{\"a\":[1]}]", 2, 6)]
    [DataRow("[]", 0, 0)]
    public void Read_TooDeep_ReportsTheOpeningByteAsDepthExceeded(string json, int maxDepth, int offset)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(json);
        AssertError(bytes, maxDepth, JsonTokenizerError.DepthExceeded, offset, baseOffset: 0);
        AssertError(bytes, maxDepth, JsonTokenizerError.DepthExceeded, offset, baseOffset: 1000);
    }

    [TestMethod]
    public void Read_DepthErrorBeforeSyntaxError_ReportsDepthAndStops()
    {
        // The bytes after the over-deep '[' are malformed, but the tokeniser never reaches them.
        AssertError("[[[x"u8.ToArray(), 2, JsonTokenizerError.DepthExceeded, 2, baseOffset: 0);
        AssertError("[[x"u8.ToArray(), 2, JsonTokenizerError.UnexpectedByte, 2, baseOffset: 0);
    }

    [TestMethod]
    public void Read_ByteOrderMark_IsUnexpectedByteAtZero()
        => AssertError([0xEF, 0xBB, 0xBF, (byte)'{', (byte)'}'], 64, JsonTokenizerError.UnexpectedByte, 0, baseOffset: 0);

    [TestMethod]
    public void Read_RawControlByteInName_IsControlCharacterAtThatByte()
        => AssertError([.. "{\"a"u8, 0x01, .. "\":1}"u8], 64, JsonTokenizerError.ControlCharacterInString, 3, baseOffset: 0);

    [TestMethod]
    public void Read_ErrorAtEndOfLargePayload_ReportsExactOffset()
    {
        // A 1 MiB string with the closing quote missing: the offset is the end of the input.
        byte[] json = [.. "[\""u8, .. Enumerable.Repeat((byte)'a', 1 << 20)];
        AssertError(json, 64, JsonTokenizerError.UnexpectedEnd, json.Length, baseOffset: 0);

        // The same with a control byte as the last content byte.
        json[^1] = 0x1F;
        AssertError(json, 64, JsonTokenizerError.ControlCharacterInString, json.Length - 1, baseOffset: 0);
    }

    private static void AssertError(byte[] json, int maxDepth, JsonTokenizerError error, int offset, int baseOffset)
    {
        var tokenizer = new JsonTokenizer(json, maxDepth, baseOffset: baseOffset);
        int lastStart = -1;
        while (tokenizer.Read())
        {
            lastStart = tokenizer.TokenStart;
        }

        Assert.AreEqual(error, tokenizer.Error, TokeniserOracle.Show(json));
        Assert.AreEqual(baseOffset + offset, tokenizer.ErrorOffset, TokeniserOracle.Show(json));
        Assert.IsTrue(tokenizer.HasError);
        Assert.IsFalse(tokenizer.IsComplete);
        Assert.AreEqual(JsonTokenKind.None, tokenizer.TokenKind);
        Assert.IsGreaterThan(lastStart, tokenizer.ErrorOffset);

        // The error is sticky.
        Assert.IsFalse(tokenizer.Read());
        Assert.AreEqual(error, tokenizer.Error);
        Assert.AreEqual(baseOffset + offset, tokenizer.ErrorOffset);
    }
}
