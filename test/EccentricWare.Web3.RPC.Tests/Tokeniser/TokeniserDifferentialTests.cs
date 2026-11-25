using System.Globalization;
using System.Text;
using EccentricWare.Web3.RPC.Parsing;

namespace EccentricWare.Web3.RPC.Tests.Tokeniser;

/// <summary>
/// Lockstep differential against <see cref="System.Text.Json.Utf8JsonReader"/> (default options, <c>isFinalBlock: true</c>,
/// <c>Utf8.IsValid</c> first): document acceptance, then kind, start, value bytes, escaped flag, depth and bytes consumed
/// for every token, then the oracle-free error-offset checks (<see cref="TokeniserOracle.CheckError"/>). The default run
/// checks the first 10⁴ inputs of the seeded mutation sequence, plus 2,000 deep inputs at limits 128 and 4,096 so the
/// caller-scratch part of the depth stack is fuzzed too. The full 10⁶ run has
/// its own category and runs only when <c>EW_RPC_LONG_DIFFERENTIAL=1</c> (otherwise it reports inconclusive), because
/// VSTest cannot exclude a category by default and still let <c>--filter</c> select it:
/// <c>EW_RPC_LONG_DIFFERENTIAL=1 dotnet test test/EccentricWare.Web3.RPC.Tests -c Release --filter TestCategory=LongDifferential</c>.
/// </summary>
[TestClass]
public sealed class TokeniserDifferentialTests
{
    /// <summary>The category of the 10⁶-input run.</summary>
    public const string LongCategory = "LongDifferential";

    /// <summary>The environment variable that enables the 10⁶-input run.</summary>
    public const string LongRunVariable = "EW_RPC_LONG_DIFFERENTIAL";

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public void Corpus_TokenStreamsMatchReader()
    {
        DifferentialResult result = Run(TokeniserCorpus.Cases.Select(static c => (c.Name, c.Json)), TokeniserOracle.DefaultMaxDepth);
        Report(result, "corpus");
        Assert.IsEmpty(result.Mismatches, string.Join(Environment.NewLine, result.Mismatches));
        Assert.IsGreaterThan(1000, result.Tokens);
    }

    [TestMethod]
    public void Mutations_Sample10k_MatchReader() => RunMutations(10_000, deep: false, TokeniserOracle.DefaultMaxDepth);

    [TestMethod]
    [DataRow(128)]
    [DataRow(4096)]
    public void Mutations_DeepSample_MatchReaderAcrossScratchWords(int maxDepth) => RunMutations(2_000, deep: true, maxDepth);

    [TestMethod]
    [TestCategory(LongCategory)]
    public void Mutations_Full1M_MatchReader()
    {
        if (Environment.GetEnvironmentVariable(LongRunVariable) != "1")
        {
            Assert.Inconclusive($"Set {LongRunVariable}=1 to run the 10^6-input differential.");
        }

        RunMutations(1_000_000, deep: false, TokeniserOracle.DefaultMaxDepth);
        RunMutations(100_000, deep: true, 128);
        RunMutations(100_000, deep: true, JsonTokenizer.MaxDepthCeiling);
    }

    [TestMethod]
    public void Oracle_FillsScratchWithGarbage()
    {
        ulong[] scratch = new ulong[JsonTokenizer.DepthScratchLength(JsonTokenizer.MaxDepthCeiling)];
        TokeniserOracle.FillHostile(scratch, "[]"u8);
        int ones = scratch.Sum(static w => System.Numerics.BitOperations.PopCount(w));
        Assert.IsGreaterThan(scratch.Length * 16, ones, "About half the bits are set.");
        Assert.IsLessThan(scratch.Length * 48, ones);
        Assert.HasCount(scratch.Length, scratch.Distinct());
    }

    private void RunMutations(int count, bool deep, int maxDepth)
    {
        var mutator = new TokeniserMutator(deep: deep);
        DifferentialResult result = Run(Enumerable.Range(0, count).Select(i => (i.ToString(CultureInfo.InvariantCulture), mutator.Next())), maxDepth);
        Report(result, deep ? $"deep, limit {maxDepth}" : $"limit {maxDepth}");
        Assert.AreEqual(count, result.Inputs);
        Assert.IsEmpty(result.Mismatches, string.Join(Environment.NewLine, result.Mismatches));

        // The mutations must exercise both outcomes, or the comparison proves little. Deep seeds above the limit reject
        // on purpose, so fewer deep inputs are accepted.
        Assert.IsGreaterThan(deep ? count / 50 : count / 20, result.Accepted);
        Assert.IsGreaterThan(count / 5, result.Inputs - result.Accepted);
    }

    private static DifferentialResult Run(IEnumerable<(string Name, byte[] Json)> inputs, int maxDepth)
    {
        var result = new DifferentialResult();
        long tokens = 0;
        foreach ((string name, byte[] json) in inputs)
        {
            result.Inputs++;
            result.Accepted += TokeniserOracle.ReaderAccepts(json, maxDepth) ? 1 : 0;
            string? mismatch = TokeniserOracle.Compare(json, ref tokens, maxDepth);
            if (mismatch is not null)
            {
                result.MismatchCount++;
                if (result.Mismatches.Count < 50)
                {
                    result.Mismatches.Add($"{name}: {mismatch}: {TokeniserOracle.Show(json)}");
                }
            }
        }

        result.Tokens = tokens;
        return result;
    }

    private void Report(DifferentialResult result, string label)
    {
        var line = new StringBuilder();
        line.Append(CultureInfo.InvariantCulture, $"{label}: inputs {result.Inputs}, reader accepts {result.Accepted}, tokens compared {result.Tokens}, mismatches {result.MismatchCount}");
        TestContext.WriteLine(line.ToString());
    }

    private sealed class DifferentialResult
    {
        public int Inputs { get; set; }

        public int Accepted { get; set; }

        public long Tokens { get; set; }

        public int MismatchCount { get; set; }

        public List<string> Mismatches { get; } = [];
    }
}
