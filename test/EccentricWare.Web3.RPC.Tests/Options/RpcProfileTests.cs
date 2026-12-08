using EccentricWare.Web3.RPC.Parsing;

namespace EccentricWare.Web3.RPC.Tests.Options;

[TestClass]
public sealed class RpcProfileTests
{
    private const string Reject = "reject";
    private const string Allow = "allow";

    // The envelope-level rows of §6.5, transcribed as Strict / Compatible / Permissive. "allow" covers
    // every lenient cell ("strip", "allow, flag", "ignore, flag", "unescape, flag", "flag", "absent, flag", "same").
    // The batch-item row uses "reject" for "reject payload" and "allow" for "item NotAnObject". The last row is §6.1:
    // OpaqueFoldDuplicate is rejected in Strict and flagged in the other profiles. The §6.5 notification row ("allow,
    // flag" in every profile) is not a row here; notifications are always allowed (§20 DR8). The §6.8 row is a batch
    // with a failing object item: "reject" makes the payload InvalidItem, "allow" leaves the failure on the item.
    private static readonly (string Row, string Strict, string Compatible, string Permissive)[] SpecRows =
    [
        (nameof(RpcProfile.AllowLeadingBom), Reject, Allow, Allow),               // Leading BOM
        (nameof(RpcProfile.AllowMissingJsonRpc), Reject, Allow, Allow),           // jsonrpc missing
        (nameof(RpcProfile.AllowNonStandardJsonRpc), Reject, Reject, Allow),      // jsonrpc not "2.0"
        (nameof(RpcProfile.AllowUnknownEnvelopeMembers), Reject, Allow, Allow),   // Unknown envelope member
        (nameof(RpcProfile.AllowEscapedMethod), Reject, Allow, Allow),            // Escaped method
        (nameof(RpcProfile.AllowNonAsciiMethod), Reject, Allow, Allow),           // Method not printable ASCII
        (nameof(RpcProfile.AllowNullParams), Reject, Allow, Allow),               // params: null
        (nameof(RpcProfile.AllowScalarParams), Reject, Reject, Allow),            // params is a scalar
        (nameof(RpcProfile.AllowObjectParams), Reject, Allow, Allow),             // params is an object (positional-only protocol)
        (nameof(RpcProfile.IsolateNonObjectBatchItems), Reject, Allow, Allow),    // Non-object or null batch item
        (nameof(RpcProfile.IsolateFailingBatchItems), Reject, Allow, Allow),      // §6.8 Strict batch with a failing item (§20 DR23)
        (nameof(RpcProfile.AllowDuplicateBatchIds), Reject, Allow, Allow),        // Duplicate ids in a batch
        (nameof(RpcProfile.AllowNullId), Reject, Allow, Allow),                   // id: null
        (nameof(RpcProfile.AllowNonIntegralId), Reject, Allow, Allow),            // Numeric id with a fraction or exponent
        (nameof(RpcProfile.AllowOpaqueFoldDuplicates), Reject, Allow, Allow),     // §6.1 opaque fold duplicate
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
        nameof(RpcProfile.AllowObjectParams) => profile.AllowObjectParams,
        nameof(RpcProfile.IsolateNonObjectBatchItems) => profile.IsolateNonObjectBatchItems,
        nameof(RpcProfile.IsolateFailingBatchItems) => profile.IsolateFailingBatchItems,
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
        nameof(RpcProfile.AllowObjectParams) => profile with { AllowObjectParams = value },
        nameof(RpcProfile.IsolateNonObjectBatchItems) => profile with { IsolateNonObjectBatchItems = value },
        nameof(RpcProfile.IsolateFailingBatchItems) => profile with { IsolateFailingBatchItems = value },
        nameof(RpcProfile.AllowDuplicateBatchIds) => profile with { AllowDuplicateBatchIds = value },
        nameof(RpcProfile.AllowNullId) => profile with { AllowNullId = value },
        nameof(RpcProfile.AllowNonIntegralId) => profile with { AllowNonIntegralId = value },
        nameof(RpcProfile.AllowOpaqueFoldDuplicates) => profile with { AllowOpaqueFoldDuplicates = value },
        _ => throw new ArgumentOutOfRangeException(nameof(row), row, null),
    };
}
