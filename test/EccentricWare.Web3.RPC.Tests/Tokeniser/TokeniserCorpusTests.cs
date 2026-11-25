using System.Globalization;

namespace EccentricWare.Web3.RPC.Tests.Tokeniser;

/// <summary>
/// The conformance corpus against its explicit expectations (p1-plan §2 <c>tokeniser</c>): the tokeniser and the reader
/// must each give the stated result for every case, so the two also agree with each other.
/// </summary>
[TestClass]
public sealed class TokeniserCorpusTests
{
    [TestMethod]
    public void Corpus_Tokenizer_GivesExpectedResultForEveryCase()
    {
        List<string> failures = [];
        foreach (CorpusCase c in TokeniserCorpus.Cases)
        {
            if (TokeniserOracle.TokenizerAccepts(c.Json) != c.Accept)
            {
                failures.Add($"{c.Name}: expected {(c.Accept ? "accept" : "reject")}: {TokeniserOracle.Show(c.Json)}");
            }
        }

        Assert.IsEmpty(failures, string.Join(Environment.NewLine, failures));
    }

    [TestMethod]
    public void Corpus_Reader_GivesExpectedResultForEveryCase()
    {
        List<string> failures = [];
        foreach (CorpusCase c in TokeniserCorpus.Cases)
        {
            if (TokeniserOracle.ReaderAccepts(c.Json) != c.Accept)
            {
                failures.Add($"{c.Name}: expected {(c.Accept ? "accept" : "reject")}: {TokeniserOracle.Show(c.Json)}");
            }
        }

        Assert.IsEmpty(failures, string.Join(Environment.NewLine, failures));
    }

    [TestMethod]
    public void Corpus_NamesAreUniqueAndGroupsHoldBothResults()
    {
        IReadOnlyList<CorpusCase> cases = TokeniserCorpus.Cases;
        Assert.HasCount(cases.Count, cases.Select(static c => c.Name).Distinct());
        foreach (IGrouping<string, CorpusCase> group in cases.GroupBy(static c => c.Name[..c.Name.IndexOf(':', StringComparison.Ordinal)]))
        {
            // Comments and invalid UTF-8 are reject-only; the size cases are accept-only.
            Assert.IsTrue(group.Any(static c => c.Accept) || group.Key is "comment" or "utf8", string.Create(CultureInfo.InvariantCulture, $"{group.Key} has no accepted case"));
            Assert.IsTrue(group.Any(static c => !c.Accept) || group.Key is "size", string.Create(CultureInfo.InvariantCulture, $"{group.Key} has no rejected case"));
        }
    }
}
