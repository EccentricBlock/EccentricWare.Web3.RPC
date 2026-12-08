using EccentricWare.Web3.RPC.Parsing;

namespace EccentricWare.Web3.RPC.Tests.Options;

[TestClass]
public sealed class RpcParserLimitsTests
{
    private const int MiB = 1024 * 1024;
    private const int TwoPow30 = 1_073_741_824;

    // Transcribed from the §6.2 table, not from the library. The request column is Default; the response column is
    // ResponseDefault (§20 DR12). n/a cells: requests use MaxDepthCeiling = MaxDepth (§20 DR8); responses copy the
    // request values for map entries, nested documents, params and fields.
    private static readonly RpcParserLimits SpecRequest = new()
    {
        MaxPayloadBytes = 4 * MiB,
        MaxArenaBytes = 8 * MiB,
        MaxDepth = 32,
        MaxDepthCeiling = 32,
        MaxBatchItems = 100,
        MaxMembersPerObject = 64,
        MaxMapEntries = 1024,
        MaxNestedDocuments = 8,
        MaxInjectedJsonBytes = 1 * MiB,
        MaxIdBytes = 128,
        MaxMethodBytes = 128,
        MaxParams = 16,
        MaxFieldsPerMessage = 64,
        MaxKeyBytes = 1024,
    };

    private static readonly RpcParserLimits SpecResponse = new()
    {
        MaxPayloadBytes = 32 * MiB,
        MaxArenaBytes = 16 * MiB,
        MaxDepth = 64,
        MaxDepthCeiling = 4096,
        MaxBatchItems = 1000,
        MaxMembersPerObject = 65536,
        MaxMapEntries = 1024,
        MaxNestedDocuments = 8,
        MaxInjectedJsonBytes = 1 * MiB,
        MaxIdBytes = 128,
        MaxMethodBytes = 128,
        MaxParams = 16,
        MaxFieldsPerMessage = 64,
        MaxKeyBytes = 1024,
    };

    // Each limit with its smallest valid value (the rule IsValid enforces, §6.2: consumed limits >= 1, optional-content limits >= 0).
    public static IEnumerable<object[]> Minimums =>
    [
        [nameof(RpcParserLimits.MaxPayloadBytes), 1],
        [nameof(RpcParserLimits.MaxArenaBytes), 0],
        [nameof(RpcParserLimits.MaxDepth), 1],
        [nameof(RpcParserLimits.MaxBatchItems), 1],
        [nameof(RpcParserLimits.MaxMembersPerObject), 1],
        [nameof(RpcParserLimits.MaxMapEntries), 0],
        [nameof(RpcParserLimits.MaxNestedDocuments), 0],
        [nameof(RpcParserLimits.MaxInjectedJsonBytes), 0],
        [nameof(RpcParserLimits.MaxIdBytes), 1],
        [nameof(RpcParserLimits.MaxMethodBytes), 1],
        [nameof(RpcParserLimits.MaxParams), 0],
        [nameof(RpcParserLimits.MaxFieldsPerMessage), 0],
        [nameof(RpcParserLimits.MaxKeyBytes), 1],
    ];

    [TestMethod]
    public void Default_MatchesSpecRequestColumn()
    {
        Assert.AreEqual(SpecRequest, RpcParserLimits.Default);
        Assert.IsTrue(RpcParserLimits.Default.IsValid);
    }

    [TestMethod]
    public void ResponseDefault_MatchesSpecResponseColumn()
    {
        Assert.AreEqual(SpecResponse, RpcParserLimits.ResponseDefault);
        Assert.IsTrue(RpcParserLimits.ResponseDefault.IsValid);
    }

    [TestMethod]
    public void DefaultStruct_IsInvalid() => Assert.IsFalse(default(RpcParserLimits).IsValid);

    [TestMethod]
    public void PayloadPlusArena_OneBelow2Pow30_IsValid()
    {
        RpcParserLimits limits = SpecRequest with { MaxPayloadBytes = 4 * MiB, MaxArenaBytes = TwoPow30 - 1 - (4 * MiB) };

        Assert.AreEqual(TwoPow30 - 1, limits.MaxPayloadBytes + limits.MaxArenaBytes);
        Assert.IsTrue(limits.IsValid);
    }

    [TestMethod]
    public void PayloadPlusArena_Exactly2Pow30_IsInvalid()
    {
        RpcParserLimits limits = SpecRequest with { MaxPayloadBytes = 4 * MiB, MaxArenaBytes = TwoPow30 - (4 * MiB) };

        Assert.IsFalse(limits.IsValid);
        Assert.IsFalse((SpecRequest with { MaxPayloadBytes = TwoPow30, MaxArenaBytes = 0 }).IsValid);
        Assert.IsFalse((SpecRequest with { MaxPayloadBytes = 1, MaxArenaBytes = TwoPow30 - 1 }).IsValid);
    }

    [TestMethod]
    public void PayloadPlusArena_WouldOverflowInt_IsInvalid()
    {
        // int.MaxValue + int.MaxValue wraps to -2 in int arithmetic.
        RpcParserLimits limits = SpecRequest with { MaxPayloadBytes = int.MaxValue, MaxArenaBytes = int.MaxValue };

        Assert.IsFalse(limits.IsValid);
    }

    [TestMethod]
    public void AddressSpaceError_NamesTheRule()
    {
        List<string> errors = [];
        bool valid = (SpecRequest with { MaxArenaBytes = TwoPow30 }).Validate(errors, "Request.Limits");

        Assert.IsFalse(valid);
        Assert.HasCount(1, errors);
        StringAssert.Contains(errors[0], "Request.Limits.MaxPayloadBytes + MaxArenaBytes must be below 2^30");
    }

    [TestMethod]
    [DynamicData(nameof(Minimums))]
    public void Limit_AtMinimum_IsValid_AndBelowIsInvalid(string name, int minimum)
    {
        Assert.IsTrue(With(SpecRequest, name, minimum).IsValid, $"{name} = {minimum}");
        Assert.IsFalse(With(SpecRequest, name, minimum - 1).IsValid, $"{name} = {minimum - 1}");
        Assert.IsFalse(With(SpecRequest, name, int.MinValue).IsValid, $"{name} = int.MinValue");

        List<string> errors = [];
        _ = With(SpecRequest, name, minimum - 1).Validate(errors, "L");
        Assert.HasCount(1, errors);
        StringAssert.StartsWith(errors[0], $"L.{name} must be at least {minimum}");
    }

    [TestMethod]
    [DataRow(33)]
    [DataRow(40)]
    [DataRow(4096)]
    public void RequestDepth_CanBeRaisedAlone(int depth)
    {
        RpcParserLimits limits = RpcParserLimits.Default with { MaxDepth = depth };

        Assert.IsTrue(limits.IsValid);
        Assert.AreEqual(32, limits.MaxDepthCeiling);
        Assert.AreEqual(depth, limits.EffectiveDepthCeiling);
    }

    [TestMethod]
    public void EffectiveDepthCeiling_IsTheLargerOfDepthAndCeiling()
    {
        Assert.AreEqual(32, RpcParserLimits.Default.EffectiveDepthCeiling);
        Assert.AreEqual(4096, RpcParserLimits.ResponseDefault.EffectiveDepthCeiling);
        Assert.AreEqual(64, (SpecResponse with { MaxDepthCeiling = 10 }).EffectiveDepthCeiling);
        Assert.IsTrue((SpecResponse with { MaxDepthCeiling = 10 }).IsValid);
    }

    // §6.2 (MaxDepthCeiling): depth is capped at 4,096 (transcribed here, not read from the tokeniser).
    [TestMethod]
    [DataRow(nameof(RpcParserLimits.MaxDepth))]
    [DataRow(nameof(RpcParserLimits.MaxDepthCeiling))]
    public void Depth_UpTo4096_IsValid_AndAboveIsInvalid(string name)
    {
        RpcParserLimits atCap = name == nameof(RpcParserLimits.MaxDepth)
            ? SpecResponse with { MaxDepth = 4096 }
            : SpecResponse with { MaxDepthCeiling = 4096 };
        RpcParserLimits aboveCap = name == nameof(RpcParserLimits.MaxDepth)
            ? SpecResponse with { MaxDepth = 4097 }
            : SpecResponse with { MaxDepthCeiling = 4097 };
        RpcParserLimits huge = name == nameof(RpcParserLimits.MaxDepth)
            ? SpecResponse with { MaxDepth = int.MaxValue }
            : SpecResponse with { MaxDepthCeiling = int.MaxValue };
        List<string> errors = [];

        Assert.IsTrue(atCap.IsValid);
        Assert.IsFalse(aboveCap.IsValid);
        Assert.IsFalse(huge.IsValid);
        Assert.IsFalse(aboveCap.Validate(errors, "Response.Limits"));
        Assert.HasCount(1, errors);
        Assert.AreEqual($"Response.Limits.{name} must be at most 4096; it is 4097.", errors[0]);
    }

    [TestMethod]
    public void Depth4097_IsReportedByTheBuilder()
    {
        RpcParserOptions request = RpcParserOptions.Default with { Limits = RpcParserLimits.Default with { MaxDepth = 4097 } };

        Assert.IsFalse(new RpcOptions.Builder().UseRequest(request).TryBuild(out RpcOptions? options, out IReadOnlyList<string> errors));
        Assert.IsNull(options);
        Assert.HasCount(1, errors);
        Assert.AreEqual("Request.Limits.MaxDepth must be at most 4096; it is 4097.", errors[0]);
    }

    [TestMethod]
    public void DepthCeiling_BelowOne_IsInvalid()
    {
        Assert.IsTrue((SpecRequest with { MaxDepthCeiling = 1 }).IsValid);
        Assert.IsFalse((SpecRequest with { MaxDepthCeiling = 0 }).IsValid);
    }

    [TestMethod]
    public void Validate_ReportsEveryFailure()
    {
        List<string> errors = [];

        Assert.IsFalse(default(RpcParserLimits).Validate(errors, "X"));

        // Zero fails the seven consumed limits plus the depth ceiling.
        Assert.HasCount(8, errors);
    }

    [TestMethod]
    [TestCategory(Allocations.Category)]
    [DoNotParallelize]
    public void IsValid_AllocatesNothing()
    {
        RpcParserLimits limits = RpcParserLimits.ResponseDefault;
        RpcParserLimits invalid = default;
        RpcParserLimits tooLarge = SpecRequest with { MaxPayloadBytes = int.MaxValue, MaxArenaBytes = int.MaxValue };
        _ = limits.IsValid;
        _ = invalid.IsValid;
        _ = tooLarge.IsValid;

        bool a = false, b = true, c = true;
        long allocated = Allocations.OnThisThread(() =>
        {
            a = limits.IsValid;
            b = invalid.IsValid;
            c = tooLarge.IsValid;
        });

        Assert.IsTrue(a);
        Assert.IsFalse(b);
        Assert.IsFalse(c);
        Allocations.Check(() => Assert.AreEqual(0, allocated));
    }

    private static RpcParserLimits With(RpcParserLimits limits, string name, int value) => name switch
    {
        nameof(RpcParserLimits.MaxPayloadBytes) => limits with { MaxPayloadBytes = value },
        nameof(RpcParserLimits.MaxArenaBytes) => limits with { MaxArenaBytes = value },
        nameof(RpcParserLimits.MaxDepth) => limits with { MaxDepth = value },
        nameof(RpcParserLimits.MaxBatchItems) => limits with { MaxBatchItems = value },
        nameof(RpcParserLimits.MaxMembersPerObject) => limits with { MaxMembersPerObject = value },
        nameof(RpcParserLimits.MaxMapEntries) => limits with { MaxMapEntries = value },
        nameof(RpcParserLimits.MaxNestedDocuments) => limits with { MaxNestedDocuments = value },
        nameof(RpcParserLimits.MaxInjectedJsonBytes) => limits with { MaxInjectedJsonBytes = value },
        nameof(RpcParserLimits.MaxIdBytes) => limits with { MaxIdBytes = value },
        nameof(RpcParserLimits.MaxMethodBytes) => limits with { MaxMethodBytes = value },
        nameof(RpcParserLimits.MaxParams) => limits with { MaxParams = value },
        nameof(RpcParserLimits.MaxFieldsPerMessage) => limits with { MaxFieldsPerMessage = value },
        nameof(RpcParserLimits.MaxKeyBytes) => limits with { MaxKeyBytes = value },
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
    };
}
