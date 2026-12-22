using EccentricWare.Web3.RPC.Evm;
using EccentricWare.Web3.RPC.Parsing;

namespace EccentricWare.Web3.RPC.Tests.Options;

[TestClass]
public sealed class RpcParserOptionsTests
{
    [TestMethod]
    public void Default_IsStrictUnknownWithRequestLimits()
    {
        RpcParserOptions options = RpcParserOptions.Default;

        Assert.AreSame(RpcProfile.Strict, options.Profile);
        Assert.AreEqual(RpcDialect.Unknown, options.Dialect);
        Assert.AreEqual(RpcParserLimits.Default, options.Limits);
        Assert.AreEqual(EvmLimits.Default, options.Evm);
        Assert.IsTrue(options.IsValid);
    }

    [TestMethod]
    public void ResponseDefault_UsesResponseLimits()
    {
        RpcParserOptions options = RpcParserOptions.ResponseDefault;

        Assert.AreSame(RpcProfile.Strict, options.Profile);
        Assert.AreEqual(RpcDialect.Unknown, options.Dialect);
        Assert.AreEqual(RpcParserLimits.ResponseDefault, options.Limits);
        Assert.IsTrue(options.IsValid);
    }

    [TestMethod]
    public void NullProfile_IsInvalid_WithoutThrowing()
    {
        RpcParserOptions options = RpcParserOptions.Default with { Profile = null! };
        List<string> errors = [];

        Assert.IsFalse(options.IsValid);
        Assert.IsFalse(options.Validate(errors, "Request"));
        Assert.HasCount(1, errors);
        Assert.AreEqual("Request.Profile is null.", errors[0]);
    }

    [TestMethod]
    [DataRow((byte)6)]
    [DataRow((byte)255)]
    public void UndefinedDialect_IsInvalid(byte value)
    {
        List<string> errors = [];

        Assert.IsFalse((RpcParserOptions.Default with { Dialect = (RpcDialect)value }).Validate(errors, "Request"));
        Assert.HasCount(1, errors);
        StringAssert.StartsWith(errors[0], "Request.Dialect is undefined");
    }

    [TestMethod]
    public void InvalidLimitsOrEvm_IsInvalid_WithNestedPaths()
    {
        RpcParserOptions options = RpcParserOptions.Default with
        {
            Limits = RpcParserLimits.Default with { MaxBatchItems = 0 },
            Evm = EvmLimits.Default with { MaxBlobs = 0 },
        };
        List<string> errors = [];

        Assert.IsFalse(options.Validate(errors, "Response"));
        Assert.HasCount(2, errors);
        StringAssert.StartsWith(errors[0], "Response.Limits.MaxBatchItems");
        StringAssert.StartsWith(errors[1], "Response.Evm.MaxBlobs");
    }

    [TestMethod]
    public void DefaultLimitsStructInOptions_IsInvalid() =>
        Assert.IsFalse((RpcParserOptions.Default with { Limits = default }).IsValid);

    [TestMethod]
    [TestCategory(Allocations.Category)]
    [DoNotParallelize]
    public void IsValid_OnInvalidInput_AllocatesNothing()
    {
        RpcParserOptions[] invalid =
        [
            RpcParserOptions.Default with { Profile = null! },
            RpcParserOptions.Default with { Dialect = (RpcDialect)99 },
            RpcParserOptions.Default with { Limits = default, Evm = default },
            RpcParserOptions.Default with { Limits = RpcParserLimits.Default with { MaxArenaBytes = 1 << 30 } },
            RpcParserOptions.Default with { Profile = null!, Dialect = (RpcDialect)7, Limits = default, Evm = default },
        ];
        foreach (RpcParserOptions options in invalid)
        {
            _ = options.IsValid;
        }

        int validCount = 0;
        long allocated = Allocations.OnThisThread(() =>
        {
            validCount = 0;
            foreach (RpcParserOptions options in invalid)
            {
                validCount += options.IsValid ? 1 : 0;
            }
        });

        Assert.AreEqual(0, validCount);
        Allocations.Check(() => Assert.AreEqual(0, allocated));
    }

    [TestMethod]
    [TestCategory(Allocations.Category)]
    [DoNotParallelize]
    public void IsValid_AllocatesNothing()
    {
        RpcParserOptions options = RpcParserOptions.ResponseDefault with { Dialect = RpcDialect.Geth, Profile = RpcProfile.Permissive };
        _ = options.IsValid;

        bool valid = false;
        long allocated = Allocations.OnThisThread(() => valid = options.IsValid);

        Assert.IsTrue(valid);
        Allocations.Check(() => Assert.AreEqual(0, allocated));
    }
}
