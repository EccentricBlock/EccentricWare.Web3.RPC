using System.Text;
using EccentricWare.Web3.RPC.Parsing;

namespace EccentricWare.Web3.RPC.Tests.Tokeniser;

/// <summary>
/// Sub-range readers (F31, §6.1): a reader over a slice reports the same absolute offsets and depths as a reader over
/// the whole payload, and applies the absolute depth limit.
/// </summary>
[TestClass]
public sealed class TokeniserRebaseTests
{
    private static readonly byte[] Payload = Encoding.UTF8.GetBytes(
        "{\"jsonrpc\":\"2.0\",\"params\":[1, {\"a\\u0062\":[true,null]} ,\"x\",[[]]],\"method\":\"eth_call\",\"id\":7}");

    [TestMethod]
    public void SubRange_TokensMatchTheWholePayloadReader()
    {
        List<Token> whole = ReadAll(new JsonTokenizer(Payload, 64));
        (int start, int end) = ParamsRange(whole);

        var sub = new JsonTokenizer(Payload.AsSpan(start, end - start), 64, baseOffset: start, depthBias: 1);
        List<Token> rebased = ReadAll(sub);
        List<Token> expected = [.. whole.Where(t => t.Start >= start && t.Start < end)];

        CollectionAssert.AreEqual(expected, rebased);
        Assert.AreEqual(start, rebased[0].Start);
        Assert.AreEqual(1, rebased[0].Depth);
        Assert.IsTrue(rebased.Any(static t => t.Escaped));
    }

    [TestMethod]
    public void SubRange_CompletesWithLocalBytesConsumed()
    {
        List<Token> whole = ReadAll(new JsonTokenizer(Payload, 64));
        (int start, int end) = ParamsRange(whole);
        var sub = new JsonTokenizer(Payload.AsSpan(start, end - start), 64, baseOffset: start, depthBias: 1);
        while (sub.Read())
        {
        }

        Assert.IsTrue(sub.IsComplete);
        Assert.AreEqual(end - start, sub.BytesConsumed);
        Assert.AreEqual(start, sub.BaseOffset);
        Assert.AreEqual(1, sub.DepthBias);
    }

    [TestMethod]
    public void SubRange_ErrorOffsetIsAbsolute()
    {
        byte[] broken = Encoding.UTF8.GetBytes("{\"method\":\"m\",\"params\":[1,{\"a\":01}]}");
        int start = Array.IndexOf(broken, (byte)'[');
        int end = Array.LastIndexOf(broken, (byte)']') + 1;

        var whole = new JsonTokenizer(broken, 64);
        while (whole.Read())
        {
        }

        var sub = new JsonTokenizer(broken.AsSpan(start, end - start), 64, baseOffset: start, depthBias: 1);
        while (sub.Read())
        {
        }

        Assert.AreEqual(JsonTokenizerError.InvalidNumber, whole.Error);
        Assert.AreEqual(whole.Error, sub.Error);
        Assert.AreEqual(whole.ErrorOffset, sub.ErrorOffset);
        Assert.AreEqual(Array.IndexOf(broken, (byte)'1', start + 3), sub.ErrorOffset);
    }

    [TestMethod]
    public void SubRange_UnexpectedEndOffsetIsTheAbsoluteEndOfTheSlice()
    {
        byte[] json = "xxxx[1,"u8.ToArray();
        var sub = new JsonTokenizer(json.AsSpan(4), 64, baseOffset: 4);
        while (sub.Read())
        {
        }

        Assert.AreEqual(JsonTokenizerError.UnexpectedEnd, sub.Error);
        Assert.AreEqual(json.Length, sub.ErrorOffset);
    }

    [TestMethod]
    [DataRow(32)]
    [DataRow(64)]
    public void SubRange_DepthLimitCountsTheBias(int limit)
    {
        // params at depth 1 holding nested arrays: the whole-payload reader and the sub-range reader fail on the same byte.
        string prefix = "{\"method\":\"m\",\"params\":";
        byte[] json = Encoding.UTF8.GetBytes(prefix + new string('[', limit) + new string(']', limit) + "}");
        var whole = new JsonTokenizer(json, limit);
        while (whole.Read())
        {
        }

        var sub = new JsonTokenizer(json.AsSpan(prefix.Length, 2 * limit), limit, baseOffset: prefix.Length, depthBias: 1);
        while (sub.Read())
        {
        }

        Assert.AreEqual(JsonTokenizerError.DepthExceeded, whole.Error);
        Assert.AreEqual(JsonTokenizerError.DepthExceeded, sub.Error);
        Assert.AreEqual(prefix.Length + limit - 1, sub.ErrorOffset);
        Assert.AreEqual(whole.ErrorOffset, sub.ErrorOffset);

        // One array fewer fits in both: a separate payload whose params hold limit - 1 arrays, sliced at the same bias.
        byte[] shallower = Encoding.UTF8.GetBytes(prefix + new string('[', limit - 1) + new string(']', limit - 1) + "}");
        var wholeFits = new JsonTokenizer(shallower, limit);
        while (wholeFits.Read())
        {
        }

        var fits = new JsonTokenizer(shallower.AsSpan(prefix.Length, 2 * (limit - 1)), limit, baseOffset: prefix.Length, depthBias: 1);
        int deepest = 0;
        while (fits.Read())
        {
            deepest = Math.Max(deepest, fits.CurrentDepth);
        }

        Assert.IsTrue(wholeFits.IsComplete);
        Assert.IsTrue(fits.IsComplete);
        Assert.AreEqual(limit - 1, deepest);
    }

    [TestMethod]
    public void SubRange_BiasAtOrAboveLimit_RejectsContainersButReadsScalars()
    {
        var container = new JsonTokenizer("[]"u8, 32, baseOffset: 500, depthBias: 32);
        Assert.IsFalse(container.Read());
        Assert.AreEqual(JsonTokenizerError.DepthExceeded, container.Error);
        Assert.AreEqual(500, container.ErrorOffset);

        var scalar = new JsonTokenizer("\"0x01\""u8, 32, baseOffset: 500, depthBias: 40);
        Assert.IsTrue(scalar.Read());
        Assert.AreEqual(500, scalar.TokenStart);
        Assert.AreEqual(40, scalar.CurrentDepth);
        Assert.IsTrue(scalar.IsComplete);
    }

    [TestMethod]
    public void SubRange_DeepBiasUsesScratchForLocalDepthOnly()
    {
        // Bias 4,000 under the ceiling leaves 96 levels; local depth 96 needs one scratch word (local depths 64-127).
        ulong[] scratch = new ulong[JsonTokenizer.DepthScratchLength(96)];
        Assert.HasCount(1, scratch);

        var fits = new JsonTokenizer(Nested.Alternating(96), JsonTokenizer.MaxDepthCeiling, scratch, baseOffset: 10, depthBias: 4000);
        int deepest = 0;
        while (fits.Read())
        {
            deepest = Math.Max(deepest, fits.CurrentDepth);
        }

        Assert.IsTrue(fits.IsComplete);
        Assert.AreEqual(4095, deepest);

        byte[] tooDeep = Nested.Alternating(97);
        var fails = new JsonTokenizer(tooDeep, JsonTokenizer.MaxDepthCeiling, scratch, baseOffset: 10, depthBias: 4000);
        while (fails.Read())
        {
        }

        Assert.AreEqual(JsonTokenizerError.DepthExceeded, fails.Error);
        Assert.AreEqual(10 + tooDeep.AsSpan().LastIndexOfAny("[{"u8), fails.ErrorOffset);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(4096)]
    public void Constructor_DepthBiasInRange_IsReported(int bias)
    {
        var scalar = new JsonTokenizer("1"u8, 64, depthBias: bias);
        Assert.AreEqual(bias, scalar.DepthBias);
        Assert.IsTrue(scalar.Read());
        Assert.AreEqual(bias, scalar.CurrentDepth);
        Assert.IsTrue(scalar.IsComplete);
    }

    [TestMethod]
    [DataRow(-1)]
    [DataRow(-5)]
    [DataRow(4097)]
    [DataRow(100_000)]
    [DataRow(int.MinValue)]
    [DataRow(int.MaxValue)]
    public void Constructor_DepthBiasOutOfRange_FailsClosed(int bias)
        => AssertInvalidArgument(new JsonTokenizer("[1]"u8, 64, depthBias: bias));

    [TestMethod]
    [DataRow(-10)]
    [DataRow(-1)]
    [DataRow(int.MinValue)]
    [DataRow(int.MaxValue - 8)]
    [DataRow(int.MaxValue - 3)]
    [DataRow(int.MaxValue)]
    public void Constructor_BaseOffsetOutOfRange_FailsClosed(int baseOffset)
    {
        // The review repros: int.MaxValue - 3 wrapped ErrorOffset to -2147483645, and -10 gave TokenStart -10.
        AssertInvalidArgument(new JsonTokenizer("[1,\"a\",x]"u8, 64, baseOffset: baseOffset));
    }

    [TestMethod]
    public void Constructor_BaseOffsetAtTheLastValidValue_ReportsOffsetsUpToIntMaxValue()
    {
        byte[] json = "[1,"u8.ToArray();
        var tokenizer = new JsonTokenizer(json, 64, baseOffset: int.MaxValue - json.Length);
        while (tokenizer.Read())
        {
            Assert.IsGreaterThanOrEqualTo(0, tokenizer.TokenStart);
        }

        Assert.AreEqual(JsonTokenizerError.UnexpectedEnd, tokenizer.Error);
        Assert.AreEqual(int.MaxValue, tokenizer.ErrorOffset);
    }

    private static void AssertInvalidArgument(JsonTokenizer tokenizer)
    {
        Assert.IsTrue(tokenizer.HasError);
        Assert.IsFalse(tokenizer.Read());
        Assert.IsFalse(tokenizer.Read());
        Assert.AreEqual(JsonTokenizerError.InvalidArgument, tokenizer.Error);
        Assert.AreEqual(0, tokenizer.ErrorOffset);
        Assert.AreEqual(JsonTokenKind.None, tokenizer.TokenKind);
        Assert.AreEqual(0, tokenizer.TokenStart);
        Assert.AreEqual(0, tokenizer.CurrentDepth);
        Assert.AreEqual(0, tokenizer.BytesConsumed);
        Assert.IsFalse(tokenizer.IsComplete);
    }

    private static (int Start, int End) ParamsRange(List<Token> whole)
    {
        int name = whole.FindIndex(static t => t.Kind == JsonTokenKind.PropertyName && t.Value == "params");
        Token open = whole[name + 1];
        Token close = whole.Skip(name + 2).First(t => t.Kind == JsonTokenKind.EndArray && t.Depth == open.Depth);
        return (open.Start, close.Start + 1);
    }

    private static List<Token> ReadAll(JsonTokenizer tokenizer)
    {
        List<Token> tokens = [];
        while (tokenizer.Read())
        {
            tokens.Add(new Token(tokenizer.TokenKind, tokenizer.TokenStart, tokenizer.CurrentDepth, Encoding.UTF8.GetString(tokenizer.ValueSpan), tokenizer.ValueIsEscaped));
        }

        Assert.IsTrue(tokenizer.IsComplete, $"{tokenizer.Error} at {tokenizer.ErrorOffset}");
        return tokens;
    }

    private readonly record struct Token(JsonTokenKind Kind, int Start, int Depth, string Value, bool Escaped);
}
