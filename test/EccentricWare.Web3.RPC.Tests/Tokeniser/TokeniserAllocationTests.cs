using System.Runtime.ExceptionServices;
using EccentricWare.Web3.RPC.Parsing;

namespace EccentricWare.Web3.RPC.Tests.Tokeniser;

/// <summary>
/// §5.7 and G5: tokenising allocates nothing and raises no exception, for valid, malformed, too-deep and invalid-UTF-8
/// input. The class runs alone so the per-thread allocation counter and the exception counter see only this work.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class TokeniserAllocationTests
{
    [ThreadStatic]
    private static int _exceptionsOnThisThread;

    [TestMethod]
    [TestCategory(Allocations.Category)]
    public void Corpus_AllocatesNothing()
    {
        byte[][] inputs = Inputs();
        TokenizeAll(inputs);

        long allocated = Allocations.OnThisThread(() =>
        {
            for (int pass = 0; pass < 10; pass++)
            {
                TokenizeAll(inputs);
            }
        });

        Allocations.Check(() => Assert.AreEqual(0, allocated));
    }

    [TestMethod]
    public void Corpus_RaisesNoException()
    {
        byte[][] inputs = Inputs();
        _exceptionsOnThisThread = 0;
        AppDomain.CurrentDomain.FirstChanceException += Count;
        try
        {
            TokenizeAll(inputs);
        }
        finally
        {
            AppDomain.CurrentDomain.FirstChanceException -= Count;
        }

        Assert.AreEqual(0, _exceptionsOnThisThread);
    }

    // The corpus, 10⁴ mutations, every corpus case cut at every 7th byte (so most inputs end in an error), and random
    // bytes that are mostly invalid UTF-8.
    private static byte[][] Inputs()
    {
        var mutator = new TokeniserMutator();
        var random = new Random(TokeniserMutator.Seed);
        return
        [
            .. Enumerable.Range(0, 2_000).Select(_ => RandomBytes(random)),
            .. TokeniserCorpus.Cases.Select(static c => c.Json),
            .. Enumerable.Range(0, 10_000).Select(_ => mutator.Next()),
            .. TokeniserCorpus.Cases.Where(static c => c.Json.Length < 4096)
                .SelectMany(static c => Enumerable.Range(0, c.Json.Length / 7).Select(i => c.Json[..(i * 7)])),
        ];
    }

    private static int TokenizeAll(byte[][] inputs)
    {
        Span<ulong> scratch = stackalloc ulong[JsonTokenizer.DepthScratchLength(JsonTokenizer.MaxDepthCeiling)];
        int checksum = 0;
        foreach (byte[] json in inputs)
        {
            checksum += Tokenize(json, 32, scratch);
            checksum += Tokenize(json, JsonTokenizer.MaxDepthCeiling, scratch);
        }

        return checksum;
    }

    private static int Tokenize(ReadOnlySpan<byte> json, int maxDepth, Span<ulong> scratch)
    {
        var tokenizer = new JsonTokenizer(json, maxDepth, scratch, baseOffset: 3, depthBias: 0);
        int checksum = 0;
        while (tokenizer.Read())
        {
            checksum += tokenizer.TokenStart + tokenizer.ValueSpan.Length + tokenizer.CurrentDepth;
        }

        return checksum + (int)tokenizer.Error + tokenizer.ErrorOffset;
    }

    private static byte[] RandomBytes(Random random)
    {
        byte[] bytes = new byte[random.Next(64)];
        random.NextBytes(bytes);
        return bytes;
    }

    private static void Count(object? sender, FirstChanceExceptionEventArgs e) => _exceptionsOnThisThread++;
}
