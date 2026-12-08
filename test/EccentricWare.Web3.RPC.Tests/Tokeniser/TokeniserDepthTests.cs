using System.Text;
using EccentricWare.Web3.RPC.Parsing;

namespace EccentricWare.Web3.RPC.Tests.Tokeniser;

/// <summary>
/// Depth limits (§6.2): request 32, response 64, ceiling 4,096. A container that would exceed the limit gives
/// <see cref="JsonTokenizerError.DepthExceeded"/> at its opening byte. Depths above 64 use caller scratch; the deep
/// cases also run through the reader with the same <c>MaxDepth</c> and must match it token by token.
/// </summary>
[TestClass]
public sealed class TokeniserDepthTests
{
    [TestMethod]
    [DataRow(32, 32)]
    [DataRow(64, 64)]
    [DataRow(4096, 4095)]
    [DataRow(4096, 4096)]
    public void Read_DepthAtLimit_Completes(int limit, int depth)
    {
        foreach (byte[] json in Shapes(depth))
        {
            ulong[] scratch = new ulong[JsonTokenizer.DepthScratchLength(limit)];
            var tokenizer = new JsonTokenizer(json, limit, scratch);
            int deepest = 0;
            while (tokenizer.Read())
            {
                deepest = Math.Max(deepest, tokenizer.CurrentDepth);
            }

            Assert.IsTrue(tokenizer.IsComplete, $"{tokenizer.Error} at {tokenizer.ErrorOffset}");
            Assert.AreEqual(json.Length, tokenizer.BytesConsumed);
            Assert.AreEqual(depth - 1, deepest, "The innermost container has depth limit - 1 (the root is 0).");
            AssertMatchesReader(json, limit);
        }
    }

    [TestMethod]
    [DataRow(32, 33)]
    [DataRow(64, 65)]
    [DataRow(4095, 4096)]
    [DataRow(4096, 4097)]
    public void Read_DepthOverLimit_ReportsDepthExceededAtTheOpeningByte(int limit, int depth)
    {
        foreach (byte[] json in Shapes(depth))
        {
            ulong[] scratch = new ulong[JsonTokenizer.DepthScratchLength(limit)];
            var tokenizer = new JsonTokenizer(json, limit, scratch);
            while (tokenizer.Read())
            {
            }

            Assert.AreEqual(JsonTokenizerError.DepthExceeded, tokenizer.Error);
            Assert.AreEqual(OpeningOffset(json, depth), tokenizer.ErrorOffset);
            AssertMatchesReader(json, limit);
        }
    }

    [TestMethod]
    [DataRow(4097)]
    [DataRow(5000)]
    [DataRow(int.MaxValue)]
    public void Constructor_LimitAboveCeiling_ClampsToCeiling(int limit)
    {
        ulong[] scratch = new ulong[1024];
        Assert.AreEqual(JsonTokenizer.MaxDepthCeiling, new JsonTokenizer([], limit, scratch).MaxDepth);

        byte[] atCeiling = Nested.Arrays(4096);
        var accepted = new JsonTokenizer(atCeiling, limit, scratch);
        while (accepted.Read())
        {
        }

        Assert.IsTrue(accepted.IsComplete);

        foreach (byte[] json in Shapes(4097))
        {
            var tokenizer = new JsonTokenizer(json, limit, scratch);
            while (tokenizer.Read())
            {
            }

            Assert.AreEqual(JsonTokenizerError.DepthExceeded, tokenizer.Error);
            Assert.AreEqual(OpeningOffset(json, 4097), tokenizer.ErrorOffset);
        }
    }

    [TestMethod]
    public void Read_FarBeyondCeiling_StopsAtTheCeilingWithoutReadingFurther()
    {
        byte[] json = [.. Enumerable.Repeat((byte)'[', 100_000)];
        var tokenizer = new JsonTokenizer(json, JsonTokenizer.MaxDepthCeiling, new ulong[63]);
        int tokens = 0;
        while (tokenizer.Read())
        {
            tokens++;
        }

        Assert.AreEqual(4096, tokens);
        Assert.AreEqual(JsonTokenizerError.DepthExceeded, tokenizer.Error);
        Assert.AreEqual(4096, tokenizer.ErrorOffset);
    }

    [TestMethod]
    [DataRow(0, 0, 64)]
    [DataRow(1, 0, 64)]
    [DataRow(4096, 1, 128)]
    [DataRow(4096, 10, 704)]
    [DataRow(100, 63, 100)]
    public void Constructor_ShortScratch_FailsClosedAtWhatTheScratchHolds(int limit, int scratchLength, int effective)
    {
        int expected = Math.Min(Math.Max(limit, 0), effective);
        ulong[] scratch = new ulong[scratchLength];
        Assert.AreEqual(expected, new JsonTokenizer([], limit, scratch).MaxDepth);

        if (expected == 0)
        {
            return;
        }

        var ok = new JsonTokenizer(Nested.Alternating(expected), limit, scratch);
        while (ok.Read())
        {
        }

        Assert.IsTrue(ok.IsComplete);

        byte[] tooDeep = Nested.Alternating(expected + 1);
        var failed = new JsonTokenizer(tooDeep, limit, scratch);
        while (failed.Read())
        {
        }

        Assert.AreEqual(JsonTokenizerError.DepthExceeded, failed.Error);
        Assert.AreEqual(OpeningOffset(tooDeep, expected + 1), failed.ErrorOffset);
    }

    [TestMethod]
    [DataRow(-5, 0)]
    [DataRow(0, 0)]
    [DataRow(1, 0)]
    [DataRow(64, 0)]
    [DataRow(65, 1)]
    [DataRow(128, 1)]
    [DataRow(129, 2)]
    [DataRow(4096, 63)]
    [DataRow(100_000, 63)]
    public void DepthScratchLength_CoversDepthsAboveTheInlineWord(int limit, int words)
        => Assert.AreEqual(words, JsonTokenizer.DepthScratchLength(limit));

    [TestMethod]
    public void Constructor_ZeroOrNegativeLimit_RejectsEveryContainerButNotScalars()
    {
        foreach (int limit in (int[])[0, -1, int.MinValue])
        {
            var container = new JsonTokenizer("{}"u8, limit);
            Assert.IsFalse(container.Read());
            Assert.AreEqual(JsonTokenizerError.DepthExceeded, container.Error);
            Assert.AreEqual(0, container.ErrorOffset);
            Assert.AreEqual(0, container.MaxDepth);

            var scalar = new JsonTokenizer("\"x\""u8, limit);
            Assert.IsTrue(scalar.Read());
            Assert.IsTrue(scalar.IsComplete);
        }
    }

    [TestMethod]
    public void Read_DeepStackWordBoundaries_RecoverEachParentKind()
    {
        // Siblings after every child force a correct object/array lookup on the way out at depths 63, 64, 127, 128, ...
        ulong[] scratch = new ulong[63];
        foreach (int depth in (int[])[63, 64, 65, 127, 128, 129, 191, 192, 193, 4095, 4096])
        {
            byte[] json = Nested.Alternating(depth);
            var tokenizer = new JsonTokenizer(json, JsonTokenizer.MaxDepthCeiling, scratch);
            while (tokenizer.Read())
            {
            }

            Assert.IsTrue(tokenizer.IsComplete, $"depth {depth}: {tokenizer.Error} at {tokenizer.ErrorOffset}");
            AssertMatchesReader(json, JsonTokenizer.MaxDepthCeiling);
        }
    }

    [TestMethod]
    public void Read_StaleScratch_DoesNotLeakIntoParentKinds()
    {
        // The tokeniser never clears the scratch: every bit is written on the Start token before it is read.
        ulong[] scratch = new ulong[63];
        Array.Fill(scratch, ulong.MaxValue);
        var first = new JsonTokenizer(Nested.Alternating(300), 4096, scratch);
        while (first.Read())
        {
        }

        Assert.IsTrue(first.IsComplete);

        Array.Fill(scratch, 0UL);
        var second = new JsonTokenizer(Nested.Objects(300), 4096, scratch);
        while (second.Read())
        {
        }

        Assert.IsTrue(second.IsComplete);
    }

    // Arrays, objects and the alternating shape, each nested to the given depth.
    private static IEnumerable<byte[]> Shapes(int depth) => [Nested.Arrays(depth), Nested.Objects(depth), Nested.Alternating(depth)];

    // The offset of the opening byte of container number 'depth' (1-based).
    private static int OpeningOffset(byte[] json, int depth)
    {
        int seen = 0;
        for (int i = 0; i < json.Length; i++)
        {
            if ((json[i] == '[' || json[i] == '{') && ++seen == depth)
            {
                return i;
            }
        }

        throw new AssertFailedException($"The payload has fewer than {depth} containers.");
    }

    private static void AssertMatchesReader(byte[] json, int limit)
    {
        long tokens = 0;
        string? mismatch = TokeniserOracle.Compare(json, ref tokens, limit);
        Assert.IsNull(mismatch, $"{mismatch}: {Encoding.ASCII.GetString(json, 0, Math.Min(json.Length, 80))}");
        Assert.IsGreaterThan(0, tokens);
    }
}
