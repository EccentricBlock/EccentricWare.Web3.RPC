using System.Buffers;
using System.Text;
using System.Text.Json;
using EccentricWare.Web3.RPC.Writing;

namespace EccentricWare.Web3.RPC.Tests.Writing;

[TestClass]
public sealed class RpcErrorMappingTests
{
    private const string MemberNameContext = "InvalidEscape (in a member name)";
    private const string ValueContext = "InvalidEscape (in a value)";

    // §7.4 table, transcribed by hand. Keys are enum member names so a renamed or added member fails
    // the exhaustiveness tests. PayloadTooLong takes 413: the row reads "413 for payload size, otherwise 200", and
    // PayloadTooLarge and PayloadTooLong are the two payload-size statuses in it; BatchTooLarge counts items, so 200.
    private static readonly Dictionary<string, (int Code, string Message, int Http)> ParseTable = new()
    {
        ["InvalidUtf8"] = (-32700, "Parse error", 400),
        ["InvalidJson"] = (-32700, "Parse error", 400),
        ["DepthExceeded"] = (-32700, "Parse error", 400),
        ["TrailingContent"] = (-32700, "Parse error", 400),
        ["BomNotAllowed"] = (-32700, "Parse error", 400),
        ["InvalidRoot"] = (-32600, "Invalid Request", 200),
        ["EmptyBatch"] = (-32600, "Invalid Request", 200),
        ["InvalidItem"] = (-32600, "Invalid Request", 200),
        ["MixedBatch"] = (-32600, "Invalid Request", 200),
        ["DuplicateId"] = (-32600, "Invalid Request", 200),
        ["PayloadTooLarge"] = (-32005, "Limit exceeded", 413),
        ["PayloadTooLong"] = (-32005, "Limit exceeded", 413),
        ["BatchTooLarge"] = (-32005, "Limit exceeded", 200),
        ["PayloadEmpty"] = (-32600, "Invalid Request", 400),
        ["PayloadTruncated"] = (-32600, "Invalid Request", 400),
        ["PayloadAborted"] = (-32600, "Invalid Request", 400),
        ["PayloadTimeout"] = (-32005, "Limit exceeded", 408),
        ["ResourceExhausted"] = (-32603, "Internal error", 503),
    };

    private static readonly Dictionary<string, (int Code, string Message, int Http)> MessageTable = new()
    {
        ["NotAnObject"] = (-32600, "Invalid Request", 200),
        ["DuplicateMember"] = (-32600, "Invalid Request", 200),
        ["FoldedMemberName"] = (-32600, "Invalid Request", 200),
        ["UnknownMember"] = (-32600, "Invalid Request", 200),
        [MemberNameContext] = (-32600, "Invalid Request", 200),
        ["MissingJsonRpc"] = (-32600, "Invalid Request", 200),
        ["InvalidJsonRpc"] = (-32600, "Invalid Request", 200),
        ["InvalidId"] = (-32600, "Invalid Request", 200),
        ["NullId"] = (-32600, "Invalid Request", 200),
        ["IdNotIntegral"] = (-32600, "Invalid Request", 200),
        ["MissingMethod"] = (-32600, "Invalid Request", 200),
        ["InvalidMethod"] = (-32600, "Invalid Request", 200),
        ["MethodNotAscii"] = (-32600, "Invalid Request", 200),
        ["MethodEscaped"] = (-32600, "Invalid Request", 200),
        ["ForbiddenMember"] = (-32600, "Invalid Request", 200),
        ["UnexpectedServerNotification"] = (-32600, "Invalid Request", 200),
        ["MethodFoldVariant"] = (-32601, "Method not found", 200),
        ["InvalidParamsShape"] = (-32602, "Invalid params", 200),
        ["TooFewParams"] = (-32602, "Invalid params", 200),
        ["TooManyParams"] = (-32602, "Invalid params", 200),
        ["DuplicateKey"] = (-32602, "Invalid params", 200),
        ["FoldVariantKey"] = (-32602, "Invalid params", 200),
        ["UnknownKey"] = (-32602, "Invalid params", 200),
        ["EscapedValue"] = (-32602, "Invalid params", 200),
        ["InvalidValue"] = (-32602, "Invalid params", 200),
        ["InputDataMismatch"] = (-32602, "Invalid params", 200),
        ["NonAsciiKey"] = (-32602, "Invalid params", 200),
        [ValueContext] = (-32602, "Invalid params", 200),
        ["InvalidResponseShape"] = (-32603, "Internal error", 200),
        ["InvalidErrorObject"] = (-32603, "Internal error", 200),
        ["KeyTooLong"] = (-32005, "Limit exceeded", 200),
        ["TooManyMembers"] = (-32005, "Limit exceeded", 200),
        ["IdTooLong"] = (-32005, "Limit exceeded", 200),
        ["MethodTooLong"] = (-32005, "Limit exceeded", 200),
        ["ParamsLimitExceeded"] = (-32005, "Limit exceeded", 200),
        ["NestedLimitExceeded"] = (-32005, "Limit exceeded", 200),
        ["TooManyFields"] = (-32005, "Limit exceeded", 200),
        ["ArenaExhausted"] = (-32005, "Limit exceeded", 200),
    };

    [TestMethod]
    public void EveryFailingParseStatus_MatchesTheTranscribedTable()
    {
        int checkedCount = 0;
        foreach (RpcParseStatus status in Enum.GetValues<RpcParseStatus>())
        {
            if (status == RpcParseStatus.Success)
            {
                continue;
            }

            Assert.IsTrue(ParseTable.TryGetValue(status.ToString(), out var row), $"No §7.4 row for {status}.");
            Assert.AreEqual(row.Code, RpcErrorMapping.GetCode(status), status.ToString());
            Assert.AreEqual(row.Message, Encoding.UTF8.GetString(RpcErrorMapping.Default.GetMessageUtf8(status)), status.ToString());
            Assert.AreEqual(row.Http, RpcErrorMapping.GetHttpStatus(status), status.ToString());
            checkedCount++;
        }

        Assert.AreEqual(ParseTable.Count, checkedCount, "The transcription has a row for a status the enum no longer has.");
    }

    [TestMethod]
    public void EveryFailingMessageStatus_MatchesTheTranscribedTable_InBothEscapeContexts()
    {
        int checkedCount = 0;
        foreach (RpcMessageStatus status in Enum.GetValues<RpcMessageStatus>())
        {
            if (status == RpcMessageStatus.Success)
            {
                continue;
            }

            foreach (bool inMemberName in new[] { false, true })
            {
                string key = status != RpcMessageStatus.InvalidEscape ? status.ToString()
                    : inMemberName ? MemberNameContext : ValueContext;
                Assert.IsTrue(MessageTable.TryGetValue(key, out var row), $"No §7.4 row for {key}.");
                Assert.AreEqual(row.Code, RpcErrorMapping.GetCode(status, inMemberName), key);
                Assert.AreEqual(row.Message, Encoding.UTF8.GetString(RpcErrorMapping.Default.GetMessageUtf8(status, inMemberName)), key);
                Assert.AreEqual(row.Http, RpcErrorMapping.GetHttpStatus(status), key);
            }

            checkedCount += status == RpcMessageStatus.InvalidEscape ? 2 : 1;
        }

        Assert.AreEqual(MessageTable.Count, checkedCount, "The transcription has a row for a status the enum no longer has.");
    }

    [TestMethod]
    public void InvalidEscape_ContextSelectsTheRow()
    {
        // §7.4 applied literally (orchestrator decision): a member name is -32600; any value, the method value
        // included, is -32602.
        Assert.AreEqual(-32600, RpcErrorMapping.GetCode(RpcMessageStatus.InvalidEscape, inMemberName: true));
        Assert.AreEqual("Invalid Request", Encoding.UTF8.GetString(RpcErrorMapping.Default.GetMessageUtf8(RpcMessageStatus.InvalidEscape, inMemberName: true)));
        Assert.AreEqual(-32602, RpcErrorMapping.GetCode(RpcMessageStatus.InvalidEscape, inMemberName: false));
        Assert.AreEqual("Invalid params", Encoding.UTF8.GetString(RpcErrorMapping.Default.GetMessageUtf8(RpcMessageStatus.InvalidEscape, inMemberName: false)));
    }

    [TestMethod]
    public void MessageStatusLookups_RequireTheEscapeContext()
    {
        // No default for inMemberName: every caller states the context.
        foreach (string name in new[] { nameof(RpcErrorMapping.GetCode), nameof(RpcErrorMapping.GetMessageUtf8) })
        {
            System.Reflection.MethodInfo method = typeof(RpcErrorMapping).GetMethod(name, [typeof(RpcMessageStatus), typeof(bool)])!;
            Assert.IsFalse(method.GetParameters()[1].HasDefaultValue, name);
        }
    }

    [TestMethod]
    public void CodeAndHttpLookups_AreStatic_SoNoMappingCanChangeThem()
    {
        // WithMessages returns an instance; codes and HTTP statuses are reachable only through static members, which no
        // instance can alter (§7.4). This fails if any public code or HTTP lookup becomes an instance member.
        System.Reflection.MethodInfo[] lookups = typeof(RpcErrorMapping).GetMethods()
            .Where(m => m.Name is nameof(RpcErrorMapping.GetCode) or nameof(RpcErrorMapping.GetHttpStatus))
            .ToArray();
        Assert.HasCount(5, lookups, "GetCode for a payload status, a message status and an envelope message; GetHttpStatus for both statuses");
        foreach (System.Reflection.MethodInfo method in lookups)
        {
            Assert.IsTrue(method.IsStatic, method.ToString());
        }
    }

    [TestMethod]
    [DataRow((byte)0)]
    [DataRow((byte)8)]
    [DataRow((byte)9)]
    [DataRow((byte)14)]
    [DataRow((byte)24)]
    [DataRow((byte)33)]
    [DataRow((byte)255)]
    public void SuccessAndUndefinedParseStatuses_Throw(byte value)
    {
        RpcParseStatus status = (RpcParseStatus)value;
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => RpcErrorMapping.GetCode(status));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => RpcErrorMapping.Default.GetMessageUtf8(status).Length);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => RpcErrorMapping.GetHttpStatus(status));
    }

    [TestMethod]
    [DataRow((byte)0)]
    [DataRow((byte)35)]
    [DataRow((byte)39)]
    [DataRow((byte)43)]
    [DataRow((byte)255)]
    public void SuccessAndUndefinedMessageStatuses_Throw(byte value)
    {
        RpcMessageStatus status = (RpcMessageStatus)value;
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => RpcErrorMapping.GetCode(status, inMemberName: false));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => RpcErrorMapping.GetCode(status, inMemberName: true));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => RpcErrorMapping.Default.GetMessageUtf8(status, inMemberName: false).Length);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => RpcErrorMapping.Default.GetMessageUtf8(status, inMemberName: true).Length);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => RpcErrorMapping.GetHttpStatus(status));
    }

    [TestMethod]
    public void WithMessages_ReplacesEveryMessage_AndLeavesTheSourceUnchanged()
    {
        RpcParseStatus[] parseStatuses = Enum.GetValues<RpcParseStatus>().Where(s => s != RpcParseStatus.Success).ToArray();
        RpcMessageStatus[] messageStatuses = Enum.GetValues<RpcMessageStatus>().Where(s => s != RpcMessageStatus.Success).ToArray();
        KeyValuePair<RpcParseStatus, string>[] parse = parseStatuses.Select(s => KeyValuePair.Create(s, $"custom {s}")).ToArray();
        KeyValuePair<RpcMessageStatus, string>[] message = messageStatuses.Select(s => KeyValuePair.Create(s, $"custom {s}")).ToArray();

        RpcErrorMapping custom = RpcErrorMapping.Default.WithMessages(parse, message);

        foreach (RpcParseStatus status in parseStatuses)
        {
            Assert.AreEqual($"custom {status}", Encoding.UTF8.GetString(custom.GetMessageUtf8(status)));
            Assert.AreEqual(ParseTable[status.ToString()].Message, Encoding.UTF8.GetString(RpcErrorMapping.Default.GetMessageUtf8(status)));
        }

        foreach (RpcMessageStatus status in messageStatuses)
        {
            foreach (bool inMemberName in new[] { false, true })
            {
                string key = status != RpcMessageStatus.InvalidEscape ? status.ToString()
                    : inMemberName ? MemberNameContext : ValueContext;
                Assert.AreEqual($"custom {status}", Encoding.UTF8.GetString(custom.GetMessageUtf8(status, inMemberName)));
                Assert.AreEqual(MessageTable[key].Message, Encoding.UTF8.GetString(RpcErrorMapping.Default.GetMessageUtf8(status, inMemberName)));
            }
        }
    }

    [TestMethod]
    public void WithMessages_KeepsUnnamedMessages_AndChains()
    {
        RpcErrorMapping first = RpcErrorMapping.Default.WithMessages([KeyValuePair.Create(RpcParseStatus.InvalidJson, "bad json")], []);
        RpcErrorMapping second = first.WithMessages([], [KeyValuePair.Create(RpcMessageStatus.InvalidValue, "bad value")]);

        Assert.AreNotSame(first, second);
        Assert.AreEqual("bad json", Encoding.UTF8.GetString(second.GetMessageUtf8(RpcParseStatus.InvalidJson)));
        Assert.AreEqual("bad value", Encoding.UTF8.GetString(second.GetMessageUtf8(RpcMessageStatus.InvalidValue, inMemberName: false)));
        Assert.AreEqual("Parse error", Encoding.UTF8.GetString(second.GetMessageUtf8(RpcParseStatus.InvalidUtf8)));
        Assert.AreEqual("Invalid params", Encoding.UTF8.GetString(first.GetMessageUtf8(RpcMessageStatus.InvalidValue, inMemberName: false)));
    }

    [TestMethod]
    public void WithMessages_RepeatedStatus_KeepsTheLastMessage()
    {
        RpcErrorMapping custom = RpcErrorMapping.Default.WithMessages(
            [KeyValuePair.Create(RpcParseStatus.EmptyBatch, "one"), KeyValuePair.Create(RpcParseStatus.EmptyBatch, "two")], []);

        Assert.AreEqual("two", Encoding.UTF8.GetString(custom.GetMessageUtf8(RpcParseStatus.EmptyBatch)));
    }

    [TestMethod]
    public void WithMessages_InvalidEscape_AppliesToBothContexts()
    {
        RpcErrorMapping custom = RpcErrorMapping.Default.WithMessages([], [KeyValuePair.Create(RpcMessageStatus.InvalidEscape, "bad escape")]);

        Assert.AreEqual("bad escape", Encoding.UTF8.GetString(custom.GetMessageUtf8(RpcMessageStatus.InvalidEscape, inMemberName: true)));
        Assert.AreEqual("bad escape", Encoding.UTF8.GetString(custom.GetMessageUtf8(RpcMessageStatus.InvalidEscape, inMemberName: false)));
    }

    [TestMethod]
    public void WithMessages_EncodesUtf8_AndTheWriterEscapesIt()
    {
        string text = "Ungültig \"quoted\" \\ line\nend \u0001 \U0001F600";
        RpcErrorMapping custom = RpcErrorMapping.Default.WithMessages([KeyValuePair.Create(RpcParseStatus.InvalidJson, text)], []);
        Assert.IsTrue(custom.GetMessageUtf8(RpcParseStatus.InvalidJson).SequenceEqual(Encoding.UTF8.GetBytes(text)));

        ArrayBufferWriter<byte> output = new();
        RpcErrorWriter writer = new(output);
        Assert.AreEqual(RpcWriteStatus.Success, writer.TryWriteError([], RpcErrorMapping.GetCode(RpcParseStatus.InvalidJson), custom.GetMessageUtf8(RpcParseStatus.InvalidJson)));

        using JsonDocument document = JsonDocument.Parse(output.WrittenMemory);
        Assert.AreEqual(text, document.RootElement.GetProperty("error").GetProperty("message").GetString());
    }

    [TestMethod]
    public void WithMessages_RejectsBadArguments()
    {
        RpcErrorMapping mapping = RpcErrorMapping.Default;
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => mapping.WithMessages([KeyValuePair.Create(RpcParseStatus.Success, "x")], []));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => mapping.WithMessages([KeyValuePair.Create((RpcParseStatus)8, "x")], []));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => mapping.WithMessages([], [KeyValuePair.Create(RpcMessageStatus.Success, "x")]));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => mapping.WithMessages([], [KeyValuePair.Create((RpcMessageStatus)35, "x")]));
        Assert.ThrowsExactly<ArgumentNullException>(() => mapping.WithMessages([KeyValuePair.Create(RpcParseStatus.InvalidJson, (string)null!)], []));
        Assert.Throws<ArgumentException>(() => mapping.WithMessages([KeyValuePair.Create(RpcParseStatus.InvalidJson, "lone \uD800 surrogate")], []));

        // A rejected call leaves the source mapping as it was.
        Assert.AreEqual("Parse error", Encoding.UTF8.GetString(mapping.GetMessageUtf8(RpcParseStatus.InvalidJson)));
    }

    [TestMethod]
    public void FixedMessages_MatchTheSpec()
    {
        Assert.AreEqual("Batch rejected", Encoding.UTF8.GetString(RpcErrorMapping.BatchRejectedMessageUtf8));
        Assert.AreEqual("Request not processed", Encoding.UTF8.GetString(RpcErrorMapping.UndecidedMessageUtf8));
    }

}
