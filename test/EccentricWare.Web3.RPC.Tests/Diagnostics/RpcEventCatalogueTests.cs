using System.Reflection;
using System.Text.RegularExpressions;
using EccentricWare.Web3.RPC.Diagnostics;

namespace EccentricWare.Web3.RPC.Tests.Diagnostics;

[TestClass]
public sealed partial class RpcEventCatalogueTests
{
    private static readonly IReadOnlyList<SpecRow> Spec = ParseRows();

    [TestMethod]
    public void Transcription_HasAll37Rows()
    {
        Assert.HasCount(37, Spec);
        Assert.HasCount(37, Spec.Select(r => r.Id).Distinct().ToArray());
    }

    [TestMethod]
    public void RpcEventId_HasOneStaticPropertyPerCatalogueRow_WithExactIds()
    {
        PropertyInfo[] properties = typeof(RpcEventId).GetProperties(BindingFlags.Public | BindingFlags.Static);

        CollectionAssert.AreEquivalent(Spec.Select(r => r.Name).ToArray(), properties.Select(p => p.Name).ToArray());
        foreach (SpecRow row in Spec)
        {
            var id = (RpcEventId)properties.Single(p => p.Name == row.Name).GetValue(null)!;
            Assert.AreEqual(row.Id, id.Value, row.Name);
            Assert.AreEqual(row.Name, id.ToString());
        }
    }

    [TestMethod]
    public void Catalogue_MatchesSpecRow_ForEveryId()
    {
        foreach (SpecRow row in Spec)
        {
            int index = RpcEventCatalogue.IndexOf(row.Id);
            Assert.IsGreaterThanOrEqualTo(0, index, $"{row.Id} missing");
            Assert.AreEqual(row.Id, RpcEventCatalogue.IdAt(index));
            Assert.AreEqual(row.Name, RpcEventCatalogue.NameAt(index));
            Assert.AreEqual(row.Category, RpcEventCatalogue.CategoryAt(index), row.Name);
            Assert.AreEqual(row.Level, RpcEventCatalogue.DefaultLevelAt(index), row.Name);
        }
    }

    [TestMethod]
    public void IndexOf_IsDenseAndRejectsEveryOtherId()
    {
        var expected = Spec.Select((row, i) => (row.Id, i)).ToDictionary(p => p.Id, p => p.i);

        for (int id = -2000; id <= 70000; id++)
        {
            int index = RpcEventCatalogue.IndexOf(id);
            Assert.AreEqual(expected.TryGetValue(id, out int want) ? want : -1, index, $"id {id}");
        }

        Assert.AreEqual(-1, RpcEventCatalogue.IndexOf(int.MinValue));
        Assert.AreEqual(-1, RpcEventCatalogue.IndexOf(int.MaxValue));
        Assert.AreEqual(RpcEventCatalogue.EventsSuppressedIndex, RpcEventCatalogue.IndexOf(9001));
        Assert.AreEqual(RpcEventCatalogue.EventSinkFaultedIndex, RpcEventCatalogue.IndexOf(9002));
    }

    [TestMethod]
    public void RpcEventId_EqualityAndConsumerToString()
    {
        Assert.AreEqual(new RpcEventId(1001), RpcEventId.PayloadRejected);
        Assert.IsTrue(new RpcEventId(1001) == RpcEventId.PayloadRejected);
        Assert.IsTrue(new RpcEventId(1002) != RpcEventId.PayloadRejected);
        Assert.AreEqual(1001, RpcEventId.PayloadRejected.GetHashCode());
        Assert.IsFalse(RpcEventId.PayloadRejected.Equals((object)1001));
        Assert.AreEqual("60001", new RpcEventId(60001).ToString());
    }

    private static List<SpecRow> ParseRows()
    {
        var rows = new List<SpecRow>();
        foreach (Match match in RowPattern().Matches(EventCatalogueTranscription.Rows))
        {
            // 5002 reads "Information / Warning": Information is the default, raised to Warning by the emitter.
            string level = match.Groups["level"].Value.Split(" / ")[0];
            rows.Add(new SpecRow(
                int.Parse(match.Groups["id"].Value, System.Globalization.CultureInfo.InvariantCulture),
                match.Groups["name"].Value,
                Enum.Parse<RpcEventLevel>(level),
                Enum.Parse<RpcEventCategory>(match.Groups["category"].Value)));
        }

        return rows;
    }

    [GeneratedRegex(@"^\| (?<id>\d{4}) \| `(?<name>\w+)` \| (?<level>[\w /]+?) \| (?<category>\w+) \|", RegexOptions.Multiline)]
    private static partial Regex RowPattern();

    private sealed record SpecRow(int Id, string Name, RpcEventLevel Level, RpcEventCategory Category);
}
