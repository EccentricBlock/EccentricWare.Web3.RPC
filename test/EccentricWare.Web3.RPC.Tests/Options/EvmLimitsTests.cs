using EccentricWare.Web3.RPC.Evm;

namespace EccentricWare.Web3.RPC.Tests.Options;

[TestClass]
public sealed class EvmLimitsTests
{
    // Transcribed from the EvmLimits defaults table under §6.2 (spec L545-557).
    private static readonly EvmLimits SpecDefaults = new()
    {
        MaxAccessListEntries = 1024,
        MaxStorageKeysPerEntry = 1024,
        MaxAuthorizations = 256,
        MaxBlobs = 6,
        MaxFilterAddresses = 1000,
        MaxTopicAlternatives = 1000,
        MaxSimulateBlocks = 16,
        MaxSimulateCallsPerBlock = 256,
        MaxSimulateCallsTotal = 1024,
        MaxAuthorizationsPerSimulateCall = 64,
        MaxWithdrawals = 16,
    };

    public static IEnumerable<object[]> Names =>
        typeof(EvmLimits).GetProperties().Where(p => p.CanWrite).Select(p => new object[] { p.Name });

    [TestMethod]
    public void Default_MatchesSpecTable()
    {
        Assert.AreEqual(SpecDefaults, EvmLimits.Default);
        Assert.IsTrue(EvmLimits.Default.IsValid);
    }

    [TestMethod]
    public void DefaultStruct_IsInvalid() => Assert.IsFalse(default(EvmLimits).IsValid);

    [TestMethod]
    public void Names_CoverElevenLimits() => Assert.AreEqual(11, Names.Count());

    [TestMethod]
    [DynamicData(nameof(Names))]
    public void Limit_BelowOne_IsInvalid_AndOneIsValid(string name)
    {
        Assert.IsTrue(With(name, 1).IsValid);
        Assert.IsFalse(With(name, 0).IsValid);
        Assert.IsFalse(With(name, -1).IsValid);

        List<string> errors = [];
        Assert.IsFalse(With(name, 0).Validate(errors, "Request.Evm"));
        Assert.HasCount(1, errors);
        StringAssert.StartsWith(errors[0], $"Request.Evm.{name} must be at least 1");
    }

    // Reflection keeps the test independent of the property list; records with init setters accept SetValue on a boxed copy.
    private static EvmLimits With(string name, int value)
    {
        object boxed = EvmLimits.Default;
        typeof(EvmLimits).GetProperty(name)!.SetValue(boxed, value);
        return (EvmLimits)boxed;
    }
}
