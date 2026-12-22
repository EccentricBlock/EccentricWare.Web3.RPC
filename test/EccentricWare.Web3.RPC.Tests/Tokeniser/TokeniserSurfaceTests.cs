using System.Text;
using EccentricWare.Web3.RPC.Parsing;

namespace EccentricWare.Web3.RPC.Tests.Tokeniser;

/// <summary>The per-token surface, the stop at the root, and behaviour on arbitrary bytes, including invalid UTF-8.</summary>
[TestClass]
public sealed class TokeniserSurfaceTests
{
    [TestMethod]
    public void TokenKind_ValueKindsShareRpcTokenKindValues()
    {
        JsonTokenKind[] kinds = [JsonTokenKind.String, JsonTokenKind.Number, JsonTokenKind.True, JsonTokenKind.False, JsonTokenKind.Null, JsonTokenKind.StartObject, JsonTokenKind.StartArray];
        RpcTokenKind[] values = [RpcTokenKind.String, RpcTokenKind.Number, RpcTokenKind.True, RpcTokenKind.False, RpcTokenKind.Null, RpcTokenKind.Object, RpcTokenKind.Array];
        for (int i = 0; i < kinds.Length; i++)
        {
            Assert.AreEqual((byte)values[i], (byte)kinds[i], kinds[i].ToString());
        }

        Assert.HasCount(11, Enum.GetValues<JsonTokenKind>());
    }

    [TestMethod]
    public void Read_EveryTokenKind_ReportsKindValueKindValueAndDepth()
    {
        byte[] json = Encoding.UTF8.GetBytes(" {\"k\\n\" : [\"s\", -1.5e3, true, false, null, {}]} ");
        var tokenizer = new JsonTokenizer(json, 64);
        (JsonTokenKind Kind, RpcTokenKind ValueKind, int Start, string Value, bool Escaped, int Depth, int Consumed)[] expected =
        [
            (JsonTokenKind.StartObject, RpcTokenKind.Object, 1, "{", false, 0, 2),
            (JsonTokenKind.PropertyName, RpcTokenKind.None, 2, "k\\n", true, 1, 9),
            (JsonTokenKind.StartArray, RpcTokenKind.Array, 10, "[", false, 1, 11),
            (JsonTokenKind.String, RpcTokenKind.String, 11, "s", false, 2, 14),
            (JsonTokenKind.Number, RpcTokenKind.Number, 16, "-1.5e3", false, 2, 22),
            (JsonTokenKind.True, RpcTokenKind.True, 24, "true", false, 2, 28),
            (JsonTokenKind.False, RpcTokenKind.False, 30, "false", false, 2, 35),
            (JsonTokenKind.Null, RpcTokenKind.Null, 37, "null", false, 2, 41),
            (JsonTokenKind.StartObject, RpcTokenKind.Object, 43, "{", false, 2, 44),
            (JsonTokenKind.EndObject, RpcTokenKind.None, 44, "}", false, 2, 45),
            (JsonTokenKind.EndArray, RpcTokenKind.None, 45, "]", false, 1, 46),
            (JsonTokenKind.EndObject, RpcTokenKind.None, 46, "}", false, 0, 47),
        ];

        foreach (var token in expected)
        {
            Assert.IsTrue(tokenizer.Read(), $"{tokenizer.Error} at {tokenizer.ErrorOffset}");
            Assert.AreEqual(token, (tokenizer.TokenKind, tokenizer.ValueKind, tokenizer.TokenStart, Encoding.UTF8.GetString(tokenizer.ValueSpan), tokenizer.ValueIsEscaped, tokenizer.CurrentDepth, tokenizer.BytesConsumed));
        }

        Assert.IsFalse(tokenizer.Read());
        Assert.IsTrue(tokenizer.IsComplete);
        Assert.IsFalse(tokenizer.HasError);
        Assert.AreEqual(-1, tokenizer.ErrorOffset);

        // The trailing scan is the caller's: BytesConsumed stops at the root's end.
        Assert.AreEqual(47, tokenizer.BytesConsumed);
        Assert.AreEqual(-1, json.AsSpan(tokenizer.BytesConsumed).IndexOfAnyExcept(JsonTokenizer.Whitespace));
    }

    [TestMethod]
    public void Read_BeforeFirstToken_HasNoTokenAndNoError()
    {
        var tokenizer = new JsonTokenizer("[]"u8, 64);
        Assert.AreEqual(JsonTokenKind.None, tokenizer.TokenKind);
        Assert.AreEqual(RpcTokenKind.None, tokenizer.ValueKind);
        Assert.IsFalse(tokenizer.HasError);
        Assert.IsFalse(tokenizer.IsComplete);
        Assert.AreEqual(-1, tokenizer.ErrorOffset);
        Assert.AreEqual(0, tokenizer.BytesConsumed);
    }

    [TestMethod]
    public void Read_AfterRootCloses_StopsAndLeavesTrailingBytesUnread()
    {
        byte[] json = "{\"a\":1}  {garbage"u8.ToArray();
        var tokenizer = new JsonTokenizer(json, 64);
        int tokens = 0;
        while (tokenizer.Read())
        {
            tokens++;
        }

        Assert.AreEqual(4, tokens);
        Assert.IsTrue(tokenizer.IsComplete);
        Assert.AreEqual(7, tokenizer.BytesConsumed);
        Assert.AreEqual(9, json.AsSpan(tokenizer.BytesConsumed).IndexOfAnyExcept(JsonTokenizer.Whitespace) + tokenizer.BytesConsumed);
        Assert.IsFalse(tokenizer.Read());
        Assert.IsTrue(tokenizer.IsComplete);
    }

    [TestMethod]
    public void Read_RootScalar_CompletesOnTheFirstToken()
    {
        var tokenizer = new JsonTokenizer("12 x"u8, 64);
        Assert.IsTrue(tokenizer.Read());
        Assert.AreEqual(JsonTokenKind.Number, tokenizer.TokenKind);
        Assert.IsTrue(tokenizer.IsComplete);
        Assert.AreEqual(2, tokenizer.BytesConsumed);
        Assert.IsFalse(tokenizer.Read());
    }

    [TestMethod]
    public void Whitespace_IsTheFourJsonWhitespaceBytes() => CollectionAssert.AreEqual(" \t\r\n"u8.ToArray(), JsonTokenizer.Whitespace.ToArray());

    [TestMethod]
    public void Read_InvalidUtf8InsideStrings_PassesThroughAndOutsideIsUnexpectedByte()
    {
        // UTF-8 validity is the caller's job (F1); the tokeniser stays well-defined without it.
        byte[] inString = [.. "[\""u8, 0xFF, 0xC0, 0xAF, 0xED, 0xA0, 0x80, .. "\"]"u8];
        var accepted = new JsonTokenizer(inString, 64);
        Assert.IsTrue(accepted.Read());
        Assert.IsTrue(accepted.Read());
        Assert.AreEqual(6, accepted.ValueSpan.Length);
        Assert.IsTrue(accepted.Read());
        Assert.IsTrue(accepted.IsComplete);

        byte[] outside = [.. "[1,"u8, 0xFF, .. "]"u8];
        var rejected = new JsonTokenizer(outside, 64);
        while (rejected.Read())
        {
        }

        Assert.AreEqual(JsonTokenizerError.UnexpectedByte, rejected.Error);
        Assert.AreEqual(3, rejected.ErrorOffset);
    }

    [TestMethod]
    public void Read_RandomBytes_StaysInRangeTerminatesAndIsDeterministic()
    {
        var random = new Random(TokeniserMutator.Seed);
        ReadOnlySpan<byte> alphabet = "{}[]:,\"\\ tfnrue0123456789-+.E"u8;
        for (int i = 0; i < 100_000; i++)
        {
            byte[] json = new byte[random.Next(48)];
            for (int j = 0; j < json.Length; j++)
            {
                json[j] = random.Next(3) == 0 ? (byte)random.Next(256) : alphabet[random.Next(alphabet.Length)];
            }

            int baseOffset = random.Next(1000);
            (long first, int tokens) = Fingerprint(json, baseOffset);
            (long second, _) = Fingerprint(json, baseOffset);
            Assert.AreEqual(first, second, TokeniserOracle.Show(json));
            Assert.IsLessThanOrEqualTo(json.Length, tokens, "Every token consumes at least one byte.");
        }
    }

    // Reads to the end, checks every reported offset lies inside [base, base + length], and hashes the token stream.
    private static (long Hash, int Tokens) Fingerprint(byte[] json, int baseOffset)
    {
        var tokenizer = new JsonTokenizer(json, 8, baseOffset: baseOffset);
        long hash = 17;
        int tokens = 0;
        while (tokenizer.Read())
        {
            tokens++;
            Assert.IsTrue(tokenizer.TokenStart >= baseOffset && tokenizer.TokenStart < baseOffset + json.Length);
            Assert.IsTrue(tokenizer.BytesConsumed > tokenizer.TokenStart - baseOffset && tokenizer.BytesConsumed <= json.Length);
            hash = (hash * 31) + ((long)tokenizer.TokenKind << 32) + tokenizer.TokenStart + tokenizer.CurrentDepth;
        }

        Assert.IsTrue(tokenizer.IsComplete ^ tokenizer.HasError);
        if (tokenizer.HasError)
        {
            Assert.IsTrue(tokenizer.ErrorOffset >= baseOffset && tokenizer.ErrorOffset <= baseOffset + json.Length);
        }

        return ((hash * 31) + tokenizer.ErrorOffset + (int)tokenizer.Error, tokens);
    }
}
