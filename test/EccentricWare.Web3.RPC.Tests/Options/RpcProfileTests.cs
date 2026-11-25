using EccentricWare.Web3.RPC.Parsing;

namespace EccentricWare.Web3.RPC.Tests.Options;

[TestClass]
public sealed class RpcProfileTests
{
    private const string Reject = "reject";
    private const string Allow = "allow";

    // The envelope-level rows of §6.5 (spec L602-624), transcribed as Strict / Compatible / Permissive. "allow" covers
    // every lenient cell ("strip", "allow, flag", "ignore, flag", "unescape, flag", "flag", "absent, flag", "same").
    // The batch-item row uses "reject" for "reject payload" and "allow" for "item NotAnObject". The last row is §6.1
    // L519: OpaqueFoldDuplicate is rejected in Strict and flagged in the other profiles. L621 (notifications: "allow,
    // flag" in every profile) is not a row; notifications are always allowed (orchestrator decision).
    private static readonly (string Row, string Strict, string Compatible, string Permissive)[] SpecRows =
    [
        (nameof(RpcProfile.AllowLeadingBom), Reject, Allow, Allow),               // L602
        (nameof(RpcProfile.AllowMissingJsonRpc), Reject, Allow, Allow),           // L603
        (nameof(RpcProfile.AllowNonStandardJsonRpc), Reject, Reject, Allow),      // L604
        (nameof(RpcProfile.AllowUnknownEnvelopeMembers), Reject, Allow, Allow),   // L605
        (nameof(RpcProfile.AllowEscapedMethod), Reject, Allow, Allow),            // L606
        (nameof(RpcProfile.AllowNonAsciiMethod), Reject, Allow, Allow),           // L608
        (nameof(RpcProfile.AllowNullParams), Reject, Allow, Allow),               // L609
        (nameof(RpcProfile.AllowScalarParams), Reject, Reject, Allow),            // L610
        (nameof(RpcProfile.IsolateNonObjectBatchItems), Reject, Allow, Allow),    // L619
        (nameof(RpcProfile.AllowDuplicateBatchIds), Reject, Allow, Allow),        // L620
        (nameof(RpcProfile.AllowNullId), Reject, Allow, Allow),                   // L622
        (nameof(RpcProfile.AllowNonIntegralId), Reject, Allow, Allow),            // L623
        (nameof(RpcProfile.AllowOpaqueFoldDuplicates), Reject, Allow, Allow),     // L519
    ];

    public static IEnumerable<object[]> Presets =>
    [
        [nameof(RpcProfile.Strict)],
        [nameof(RpcProfile.Compatible)],
        [nameof(RpcProfile.Permissive)],
    ];

    public static IEnumerable<object[]> PresetRows =>
        from preset in Presets
        from row in SpecRows
        select new object[] { preset[0], row.Row };

    [TestMethod]
    public void RowTable_CoversEveryProfileRow()
    {
        string[] properties = typeof(RpcProfile).GetProperties()
            .Where(p => p.PropertyType == typeof(bool))
            .Select(p => p.Name)
            .Order(StringComparer.Ordinal)
            .ToArray();

        CollectionAssert.AreEqual(SpecRows.Select(r => r.Row).Order(StringComparer.Ordinal).ToArray(), properties);
    }

    [TestMethod]
    [DynamicData(nameof(Presets))]
    public void Preset_MatchesSpecTable(string preset)
    {
        RpcProfile profile = Preset(preset);

        foreach ((string row, string strict, string compatible, string permissive) in SpecRows)
        {
            string expected = preset switch
            {
                nameof(RpcProfile.Strict) => strict,
                nameof(RpcProfile.Compatible) => compatible,
                _ => permissive,
            };

            Assert.AreEqual(expected, Get(profile, row) ? Allow : Reject, $"{preset}.{row}");
        }
    }

    [TestMethod]
    [DynamicData(nameof(PresetRows))]
    public void EachRow_CanBeOverridden_WithoutTouchingOthers(string preset, string row)
    {
        RpcProfile original = Preset(preset);
        bool before = Get(original, row);

        RpcProfile changed = Set(original, row, !before);

        Assert.AreEqual(!before, Get(changed, row));
        Assert.AreEqual(before, Get(Preset(preset), row), "The preset must not change.");
        foreach ((string other, _, _, _) in SpecRows.Where(r => r.Row != row))
        {
            Assert.AreEqual(Get(original, other), Get(changed, other), $"{row} override changed {other}");
        }

        Assert.AreNotEqual(original, changed);
        Assert.AreEqual(original, Set(changed, row, before));
    }

    [TestMethod]
    public void Strict_IsTheParserDefault() => Assert.AreSame(RpcProfile.Strict, RpcParserOptions.Default.Profile);

    [TestMethod]
    public void Notifications_AreNotARow() =>
        Assert.IsNull(typeof(RpcProfile).GetProperty("AllowNotifications"));

    [TestMethod]
    public void Presets_AreDistinct()
    {
        Assert.AreNotEqual(RpcProfile.Strict, RpcProfile.Compatible);
        Assert.AreNotEqual(RpcProfile.Compatible, RpcProfile.Permissive);
    }

    private static RpcProfile Preset(string name) => name switch
    {
        nameof(RpcProfile.Strict) => RpcProfile.Strict,
        nameof(RpcProfile.Compatible) => RpcProfile.Compatible,
        nameof(RpcProfile.Permissive) => RpcProfile.Permissive,
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
    };

    private static bool Get(RpcProfile profile, string row) => row switch
    {
        nameof(RpcProfile.AllowLeadingBom) => profile.AllowLeadingBom,
        nameof(RpcProfile.AllowMissingJsonRpc) => profile.AllowMissingJsonRpc,
        nameof(RpcProfile.AllowNonStandardJsonRpc) => profile.AllowNonStandardJsonRpc,
        nameof(RpcProfile.AllowUnknownEnvelopeMembers) => profile.AllowUnknownEnvelopeMembers,
        nameof(RpcProfile.AllowEscapedMethod) => profile.AllowEscapedMethod,
        nameof(RpcProfile.AllowNonAsciiMethod) => profile.AllowNonAsciiMethod,
        nameof(RpcProfile.AllowNullParams) => profile.AllowNullParams,
        nameof(RpcProfile.AllowScalarParams) => profile.AllowScalarParams,
        nameof(RpcProfile.IsolateNonObjectBatchItems) => profile.IsolateNonObjectBatchItems,
        nameof(RpcProfile.AllowDuplicateBatchIds) => profile.AllowDuplicateBatchIds,
        nameof(RpcProfile.AllowNullId) => profile.AllowNullId,
        nameof(RpcProfile.AllowNonIntegralId) => profile.AllowNonIntegralId,
        nameof(RpcProfile.AllowOpaqueFoldDuplicates) => profile.AllowOpaqueFoldDuplicates,
        _ => throw new ArgumentOutOfRangeException(nameof(row), row, null),
    };

    // Explicit with-expressions, so the test proves each row is overridable through the public init accessors.
    private static RpcProfile Set(RpcProfile profile, string row, bool value) => row switch
    {
        nameof(RpcProfile.AllowLeadingBom) => profile with { AllowLeadingBom = value },
        nameof(RpcProfile.AllowMissingJsonRpc) => profile with { AllowMissingJsonRpc = value },
        nameof(RpcProfile.AllowNonStandardJsonRpc) => profile with { AllowNonStandardJsonRpc = value },
        nameof(RpcProfile.AllowUnknownEnvelopeMembers) => profile with { AllowUnknownEnvelopeMembers = value },
        nameof(RpcProfile.AllowEscapedMethod) => profile with { AllowEscapedMethod = value },
        nameof(RpcProfile.AllowNonAsciiMethod) => profile with { AllowNonAsciiMethod = value },
        nameof(RpcProfile.AllowNullParams) => profile with { AllowNullParams = value },
        nameof(RpcProfile.AllowScalarParams) => profile with { AllowScalarParams = value },
        nameof(RpcProfile.IsolateNonObjectBatchItems) => profile with { IsolateNonObjectBatchItems = value },
        nameof(RpcProfile.AllowDuplicateBatchIds) => profile with { AllowDuplicateBatchIds = value },
        nameof(RpcProfile.AllowNullId) => profile with { AllowNullId = value },
        nameof(RpcProfile.AllowNonIntegralId) => profile with { AllowNonIntegralId = value },
        nameof(RpcProfile.AllowOpaqueFoldDuplicates) => profile with { AllowOpaqueFoldDuplicates = value },
        _ => throw new ArgumentOutOfRangeException(nameof(row), row, null),
    };
}
