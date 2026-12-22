using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using EccentricWare.Web3.RPC.Fields;
using EccentricWare.Web3.RPC.Writing;

namespace EccentricWare.Web3.RPC.Tests.CoreTypes;

// Every enum in Appendix F must exist in the library with the exact underlying type, [Flags] attribute,
// member names, member order and values. Expectations come from AppendixFTranscription, never from the library.
[TestClass]
public sealed partial class AppendixFEnumTests
{
    private const int AppendixFEnumCount = 40;

    private static readonly Assembly Library = typeof(JsonRange).Assembly;

    private static readonly IReadOnlyList<SpecEnum> SpecEnums = ParseTranscription(AppendixFTranscription.Source);

    // Folder placement per spec §4.2; types §4.2 does not list are placed by the section that defines them.
    private static readonly Dictionary<string, string> ExpectedNamespaces = new(StringComparer.Ordinal)
    {
        ["RpcProtocol"] = "EccentricWare.Web3.RPC",
        ["RpcDirection"] = "EccentricWare.Web3.RPC",
        ["RpcTransportKind"] = "EccentricWare.Web3.RPC",
        ["RpcMessageKind"] = "EccentricWare.Web3.RPC",
        ["RpcIdKind"] = "EccentricWare.Web3.RPC",
        ["RpcValueKind"] = "EccentricWare.Web3.RPC",
        ["RpcParamsShape"] = "EccentricWare.Web3.RPC",
        ["RpcTokenKind"] = "EccentricWare.Web3.RPC",
        ["RpcParseStatus"] = "EccentricWare.Web3.RPC",
        ["RpcMessageStatus"] = "EccentricWare.Web3.RPC",
        ["RpcEnvelopeFlags"] = "EccentricWare.Web3.RPC",
        ["RpcMessageFlags"] = "EccentricWare.Web3.RPC",
        ["RpcDisposition"] = "EccentricWare.Web3.RPC",
        ["RpcResponseAction"] = "EccentricWare.Web3.RPC",
        ["RpcIntent"] = "EccentricWare.Web3.RPC.Methods",
        ["RpcCost"] = "EccentricWare.Web3.RPC.Methods",
        ["RpcRiskLevel"] = "EccentricWare.Web3.RPC.Methods",
        ["RpcMethodFlags"] = "EccentricWare.Web3.RPC.Methods",
        ["RpcParamKind"] = "EccentricWare.Web3.RPC.Methods",
        ["RpcResultSchemaKind"] = "EccentricWare.Web3.RPC.Methods",
        ["RpcFactStatus"] = "EccentricWare.Web3.RPC.Fields",
        ["RpcFactKind"] = "EccentricWare.Web3.RPC.Fields",
        ["RpcWriteStatus"] = "EccentricWare.Web3.RPC.Writing",
        ["ForwardBody"] = "EccentricWare.Web3.RPC.Proxy",
        ["ForwardIdMode"] = "EccentricWare.Web3.RPC.Proxy",
        ["UpstreamErrorPolicy"] = "EccentricWare.Web3.RPC.Proxy",
        ["RpcInterceptorFailurePolicy"] = "EccentricWare.Web3.RPC.Pipeline",
        ["RpcBackpressurePolicy"] = "EccentricWare.Web3.RPC.Transport.WebSockets",
        ["RpcDialect"] = "EccentricWare.Web3.RPC.Parsing",
        ["EvmTypedDataStatus"] = "EccentricWare.Web3.RPC.Evm.TypedData",
        ["EvmTypedDataKind"] = "EccentricWare.Web3.RPC.Evm.TypedData",
        ["EvmEnumeratorStatus"] = "EccentricWare.Web3.RPC.Evm.Results",
        ["EvmViewStatus"] = "EccentricWare.Web3.RPC.Evm.Results",
        ["RpcCorrelationStatus"] = "EccentricWare.Web3.RPC.Correlation",
        ["RpcTransportStatus"] = "EccentricWare.Web3.RPC.Transport",
        ["EvmRawTransactionStatus"] = "EccentricWare.Web3.RPC.Evm.RawTx",
        ["EvmSigningHashStatus"] = "EccentricWare.Web3.RPC.Evm.RawTx",
        ["RpcEventLevel"] = "EccentricWare.Web3.RPC.Diagnostics",
        ["RpcEventCategory"] = "EccentricWare.Web3.RPC.Diagnostics",
        ["RpcStatusKind"] = "EccentricWare.Web3.RPC.Diagnostics",
    };

    public static IEnumerable<object[]> SpecEnumNames => SpecEnums.Select(e => new object[] { e.Name });

    [TestMethod]
    public void Transcription_ParsesEveryAppendixFEnum()
    {
        // Guards the parser: a regex miss would otherwise shrink the test set silently.
        Assert.HasCount(AppendixFEnumCount, SpecEnums);
        Assert.HasCount(AppendixFEnumCount, SpecEnums.Select(e => e.Name).Distinct(StringComparer.Ordinal).ToArray());
        int declared = Regex.Count(AppendixFTranscription.Source, @"\benum\s+\w+");
        Assert.AreEqual(AppendixFEnumCount, declared);
    }

    [TestMethod]
    public void Transcription_HasNamespaceForEveryEnum()
    {
        CollectionAssert.AreEquivalent(
            SpecEnums.Select(e => e.Name).ToArray(),
            ExpectedNamespaces.Keys.ToArray());
    }

    [TestMethod]
    [DynamicData(nameof(SpecEnumNames))]
    public void Enum_MatchesAppendixF(string name)
    {
        SpecEnum spec = SpecEnums.Single(e => e.Name == name);
        Type type = FindLibraryEnum(name);

        Assert.AreEqual(spec.Underlying, Enum.GetUnderlyingType(type), "underlying type");
        Assert.AreEqual(spec.IsFlags, type.IsDefined(typeof(FlagsAttribute), inherit: false), "[Flags]");

        (string Name, ulong Value)[] actual = type.GetFields(BindingFlags.Public | BindingFlags.Static)
            .OrderBy(f => f.MetadataToken)
            .Select(f => (f.Name, Convert.ToUInt64(f.GetRawConstantValue(), CultureInfo.InvariantCulture)))
            .ToArray();

        Assert.HasCount(spec.Members.Count, actual, "member count");
        for (int i = 0; i < actual.Length; i++)
        {
            Assert.AreEqual(spec.Members[i].Name, actual[i].Name, $"member {i} name");
            Assert.AreEqual(spec.Members[i].Value, actual[i].Value, $"{name}.{actual[i].Name} value");
        }
    }

    [TestMethod]
    [DynamicData(nameof(SpecEnumNames))]
    public void Enum_LivesInItsFolderNamespace(string name)
    {
        Assert.AreEqual(ExpectedNamespaces[name], FindLibraryEnum(name).Namespace);
    }

    [TestMethod]
    public void Library_DeclaresNoUnexpectedPublicEnums()
    {
        // Appendix F plus the two enums the body defines elsewhere (§5.4 RpcFieldFlags, §11.8 RpcErrorCode).
        string[] expected = SpecEnums.Select(e => e.Name)
            .Append(nameof(RpcFieldFlags))
            .Append(nameof(RpcErrorCode))
            .ToArray();

        string[] actual = Library.GetExportedTypes().Where(t => t.IsEnum).Select(t => t.Name).ToArray();

        CollectionAssert.AreEquivalent(expected, actual);
    }

    [TestMethod]
    public void Transcription_IncludesPayloadAborted()
    {
        // PayloadAborted = 7 is an amendment to Draft 0.5; a stale transcription would miss it.
        SpecEnum parseStatus = SpecEnums.Single(e => e.Name == nameof(RpcParseStatus));
        CollectionAssert.Contains(parseStatus.Members.ToArray(), ("PayloadAborted", 7UL));
    }

    private static Type FindLibraryEnum(string name)
    {
        Type[] matches = Library.GetExportedTypes().Where(t => t.IsEnum && t.Name == name).ToArray();
        Assert.HasCount(1, matches, $"public enum {name}");
        return matches[0];
    }

    private static List<SpecEnum> ParseTranscription(string source)
    {
        string withoutComments = LineComment().Replace(source, string.Empty);
        var result = new List<SpecEnum>();

        foreach (Match match in EnumDeclaration().Matches(withoutComments))
        {
            Type underlying = match.Groups["type"].Value switch
            {
                "byte" => typeof(byte),
                "ushort" => typeof(ushort),
                "uint" => typeof(uint),
                "ulong" => typeof(ulong),
                string other => throw new InvalidOperationException($"Unexpected underlying type {other}."),
            };

            var members = new List<(string, ulong)>();
            foreach (string raw in match.Groups["body"].Value.Split(','))
            {
                string member = raw.Trim();
                if (member.Length == 0)
                {
                    continue;
                }

                string[] parts = member.Split('=', 2, StringSplitOptions.TrimEntries);
                members.Add((parts[0], ParseValue(parts[1])));
            }

            result.Add(new SpecEnum(match.Groups["name"].Value, underlying, match.Groups["flags"].Success, members));
        }

        return result;
    }

    private static ulong ParseValue(string expression)
    {
        Match shift = ShiftExpression().Match(expression);
        if (shift.Success)
        {
            return 1UL << int.Parse(shift.Groups["bits"].Value, CultureInfo.InvariantCulture);
        }

        return ulong.Parse(expression, NumberStyles.None, CultureInfo.InvariantCulture);
    }

    [GeneratedRegex(@"//[^\n]*")]
    private static partial Regex LineComment();

    [GeneratedRegex(@"(?<flags>\[Flags\]\s*)?public\s+enum\s+(?<name>\w+)\s*:\s*(?<type>\w+)\s*\{(?<body>[^}]*)\}")]
    private static partial Regex EnumDeclaration();

    [GeneratedRegex(@"^1(?:UL)?\s*<<\s*(?<bits>\d+)$")]
    private static partial Regex ShiftExpression();

    private sealed record SpecEnum(string Name, Type Underlying, bool IsFlags, IReadOnlyList<(string Name, ulong Value)> Members);
}
