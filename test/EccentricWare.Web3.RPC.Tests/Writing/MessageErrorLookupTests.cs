using System.Buffers;
using System.Text;
using System.Text.Json;
using EccentricWare.Web3.RPC.Parsing;
using EccentricWare.Web3.RPC.Tests.Parser;
using EccentricWare.Web3.RPC.Writing;
using static EccentricWare.Web3.RPC.Tests.Writing.RejectionKit;

namespace EccentricWare.Web3.RPC.Tests.Writing;

/// <summary>
/// The per-message lookups <see cref="RpcErrorMapping.GetCode(RpcEnvelope, int)"/> and
/// <see cref="RpcErrorMapping.GetMessageUtf8(RpcEnvelope, int)"/>: the §7.4 code for each failed message, with the
/// <see cref="RpcMessageStatus.InvalidEscape"/> context read from the envelope, and the same code and message that
/// <see cref="RpcErrorWriter.TryWriteRejection"/> writes for that message.
/// </summary>
[TestClass]
public sealed class MessageErrorLookupTests
{
    // JSON escapes are written \\u, so the payload holds a backslash. Each row: payload, profile, the failed message's
    // expected status and its §7.4 code.
    public static IEnumerable<object[]> SingleMessages =>
    [
        ["{\"\\uDC00abc\":1,\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"a\"}", "Permissive", RpcMessageStatus.InvalidEscape, -32600],
        ["{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"a\",\"params\":[{\"\\uD800\":1}]}", "Permissive", RpcMessageStatus.InvalidEscape, -32600],
        ["{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"a\",\"params\":[[{\"a\\uDBFF\\u0041\":1}]]}", "Permissive", RpcMessageStatus.InvalidEscape, -32600],
        ["{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"eth_\\uD800call\"}", "Permissive", RpcMessageStatus.InvalidEscape, -32602],
        ["{\"jsonrpc\":\"2.0\",\"id\":\"\\uDC00\",\"method\":\"a\"}", "Permissive", RpcMessageStatus.InvalidEscape, -32602],
        ["{\"jsonrpc\":\"2\\uD800.0\",\"id\":1,\"method\":\"a\"}", "Permissive", RpcMessageStatus.InvalidEscape, -32602],
        ["""{"jsonrpc":"2.0","id":2,"method":"eth_blockNumber","method":"admin_addPeer"}""", "Strict", RpcMessageStatus.DuplicateMember, -32600],
        ["""{"jsonrpc":"2.0","id":3}""", "Strict", RpcMessageStatus.MissingMethod, -32600],
        ["""{"jsonrpc":"2.0","id":4,"method":"a","extra":1}""", "Strict", RpcMessageStatus.UnknownMember, -32600],
        ["""{"jsonrpc":"2.0","id":5,"method":"m","params":"x"}""", "Strict", RpcMessageStatus.InvalidParamsShape, -32602],
        ["{\"jsonrpc\":\"2.0\",\"id\":6,\"method\":\"a\",\"params\":[{\"" + new string('k', 1100) + "\":1}]}", "Permissive", RpcMessageStatus.KeyTooLong, -32005],
    ];

    [TestMethod]
    [DynamicData(nameof(SingleMessages))]
    public void SingleFailedMessage_MatchesSection74AndTryWriteRejection(string json, string profile, RpcMessageStatus status, int code)
    {
        using Parsed parsed = ParserKit.Parse(json, ParserKit.Profile(profile));
        Assert.AreEqual(RpcParseStatus.Success, parsed.Status);
        Assert.AreEqual(status, parsed[0].Status);

        Assert.AreEqual(code, RpcErrorMapping.GetCode(parsed.Envelope, 0));
        AssertAgreesWithTryWriteRejection(parsed, RpcErrorMapping.Default);
    }

    [TestMethod]
    public void InvalidEscapeContexts_GiveDifferentCodesAndMessages()
    {
        using Parsed name = ParserKit.Parse("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"a\",\"params\":[{\"\\uD800\":1}]}", ParserKit.Permissive);
        using Parsed value = ParserKit.Parse("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"eth_\\uD800call\"}", ParserKit.Permissive);

        Assert.AreEqual(RpcMessageStatus.InvalidEscape, name[0].Status);
        Assert.AreEqual(RpcMessageStatus.InvalidEscape, value[0].Status);
        Assert.AreEqual((int)RpcErrorCode.InvalidRequest, RpcErrorMapping.GetCode(name.Envelope, 0), "in a member name (§7.4)");
        Assert.AreEqual((int)RpcErrorCode.InvalidParams, RpcErrorMapping.GetCode(value.Envelope, 0), "in a value (§7.4)");
        Assert.AreEqual("Invalid Request", Encoding.UTF8.GetString(RpcErrorMapping.Default.GetMessageUtf8(name.Envelope, 0)));
        Assert.AreEqual("Invalid params", Encoding.UTF8.GetString(RpcErrorMapping.Default.GetMessageUtf8(value.Envelope, 0)));
    }

    [TestMethod]
    [DataRow("Strict")]
    [DataRow("Compatible")]
    public void BatchWithBothEscapeContexts_AgreesWithTryWriteRejectionPerItem(string profile)
    {
        // Strict rejects the batch (InvalidItem) and answers every item; Compatible keeps the valid items, so the lookups
        // are checked against a Strict-equivalent rejection of the failed items alone.
        string json = "[" + string.Join(",",
            """{"jsonrpc":"2.0","id":1,"method":"eth_blockNumber"}""",
            """{"jsonrpc":"2.0","id":"a","method":""}""",
            "2",
            """{"jsonrpc":"2.0","id":3,"method":"m","params":"x"}""",
            "{\"jsonrpc\":\"2.0\",\"id\":4,\"method\":\"\\uD800\"}",
            "{\"jsonrpc\":\"2.0\",\"id\":5,\"method\":\"m\",\"params\":[{\"\\uD800\":1}]}",
            "null") + "]";
        using Parsed parsed = ParserKit.Parse(json, ParserKit.Profile(profile));

        Assert.AreEqual(RpcMessageStatus.InvalidEscape, parsed[4].Status);
        Assert.AreEqual(RpcMessageStatus.InvalidEscape, parsed[5].Status);
        Assert.AreEqual(-32602, RpcErrorMapping.GetCode(parsed.Envelope, 4), "escape in the method value");
        Assert.AreEqual(-32600, RpcErrorMapping.GetCode(parsed.Envelope, 5), "escape in a params member name");
        if (profile == "Strict")
        {
            Assert.AreEqual(RpcParseStatus.InvalidItem, parsed.Status);
            AssertAgreesWithTryWriteRejection(parsed, RpcErrorMapping.Default);
        }
        else
        {
            Assert.AreEqual(RpcParseStatus.Success, parsed.Status);
            Assert.AreEqual(string.Empty, Write(parsed).Body, "a valid item survives, so the consumer writes these errors");
            for (int i = 1; i < parsed.Count; i++)
            {
                RpcMessageStatus status = parsed[i].Status;
                bool inMemberName = i == 5;
                Assert.AreEqual(RpcErrorMapping.GetCode(status, inMemberName), RpcErrorMapping.GetCode(parsed.Envelope, i), $"item {i}");
            }
        }
    }

    [TestMethod]
    public void CustomMessages_AgreeWithTryWriteRejection()
    {
        RpcErrorMapping mapping = RpcErrorMapping.Default.WithMessages(
            [],
            [KeyValuePair.Create(RpcMessageStatus.InvalidEscape, "Bad escape"), KeyValuePair.Create(RpcMessageStatus.NotAnObject, "Not an object")]);
        string json = "[1," + "{\"jsonrpc\":\"2.0\",\"id\":5,\"method\":\"m\",\"params\":[{\"\\uD800\":1}]}," + "{\"jsonrpc\":\"2.0\",\"id\":4,\"method\":\"\\uD800\"}]";
        using Parsed parsed = ParserKit.Parse(json, ParserKit.Permissive);

        Assert.AreEqual("Not an object", Encoding.UTF8.GetString(mapping.GetMessageUtf8(parsed.Envelope, 0)));
        Assert.AreEqual("Bad escape", Encoding.UTF8.GetString(mapping.GetMessageUtf8(parsed.Envelope, 1)));
        Assert.AreEqual("Bad escape", Encoding.UTF8.GetString(mapping.GetMessageUtf8(parsed.Envelope, 2)));
        AssertAgreesWithTryWriteRejection(parsed, mapping);
    }

    [TestMethod]
    public void SuccessfulMessage_Throws()
    {
        using Parsed parsed = ParserKit.Parse("""[{"jsonrpc":"2.0","id":1,"method":"a"},{"jsonrpc":"2.0","id":2}]""", ParserKit.Compatible);
        RpcEnvelope envelope = parsed.Envelope;
        Assert.AreEqual(RpcMessageStatus.Success, parsed[0].Status);

        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => RpcErrorMapping.GetCode(envelope, 0));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => { _ = RpcErrorMapping.Default.GetMessageUtf8(envelope, 0).Length; });
        Assert.AreEqual(-32600, RpcErrorMapping.GetCode(envelope, 1));
    }

    [TestMethod]
    [DataRow(-1)]
    [DataRow(1)]
    [DataRow(int.MaxValue)]
    [DataRow(int.MinValue)]
    public void IndexOutsideTheEnvelope_Throws(int index)
    {
        using Parsed parsed = ParserKit.Parse("""{"jsonrpc":"2.0","id":1}""");
        RpcEnvelope envelope = parsed.Envelope;

        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => RpcErrorMapping.GetCode(envelope, index));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => { _ = RpcErrorMapping.Default.GetMessageUtf8(envelope, index).Length; });
    }

    [TestMethod]
    public void PayloadLevelFailure_HasNoMessages_SoEveryIndexThrows()
    {
        using Parsed parsed = ParserKit.Parse("""{"jsonrpc":"2.0","id":1,"method":""");
        RpcEnvelope envelope = parsed.Envelope;

        Assert.AreEqual(RpcParseStatus.InvalidJson, parsed.Status);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => RpcErrorMapping.GetCode(envelope, 0), "no ids after InvalidJson (§7.1)");
    }

    [TestMethod]
    public void DisposedOrDefaultEnvelope_Throws()
    {
        Parsed parsed = ParserKit.Parse("""{"jsonrpc":"2.0","id":1}""");
        RpcEnvelope disposed = parsed.Envelope;
        parsed.Dispose();
        RpcEnvelope none = default;

        Assert.ThrowsExactly<ObjectDisposedException>(() => RpcErrorMapping.GetCode(disposed, 0));
        Assert.ThrowsExactly<ObjectDisposedException>(() => { _ = RpcErrorMapping.Default.GetMessageUtf8(disposed, 0).Length; });
        Assert.ThrowsExactly<ObjectDisposedException>(() => RpcErrorMapping.GetCode(none, 0));
        Assert.ThrowsExactly<ObjectDisposedException>(() => { _ = RpcErrorMapping.Default.GetMessageUtf8(none, 0).Length; });
    }

    // Compares each failed message's lookups with the entry TryWriteRejection wrote for it. Entries follow request order
    // and skip valid notifications (§6.7).
    private static void AssertAgreesWithTryWriteRejection(Parsed parsed, RpcErrorMapping mapping)
    {
        Rejection rejection = Write(parsed, mapping);
        Assert.IsTrue(rejection.Rejected);
        AssertConsistent(parsed, rejection, "lookup agreement");
        using JsonDocument document = JsonDocument.Parse(rejection.Body);
        List<JsonElement> entries = document.RootElement.ValueKind == JsonValueKind.Array
            ? [.. document.RootElement.EnumerateArray()]
            : [document.RootElement];
        int entry = 0;
        int failed = 0;
        for (int i = 0; i < parsed.Count; i++)
        {
            RpcMessage message = parsed[i];
            if (message.Status == RpcMessageStatus.Success && message.Kind == RpcMessageKind.Notification)
            {
                continue;
            }

            JsonElement error = entries[entry++].GetProperty("error");
            if (message.Status == RpcMessageStatus.Success)
            {
                continue;
            }

            failed++;
            Assert.AreEqual(error.GetProperty("code").GetInt32(), RpcErrorMapping.GetCode(parsed.Envelope, i), $"code of item {i}");
            Assert.AreEqual(error.GetProperty("message").GetString(), Encoding.UTF8.GetString(mapping.GetMessageUtf8(parsed.Envelope, i)), $"message of item {i}");
        }

        Assert.AreEqual(entries.Count, entry, "every entry was matched to a message");
        Assert.IsGreaterThan(0, failed);
    }
}

/// <summary>The per-message lookups allocate nothing (§5.7). Measured on the current thread; the class runs alone.</summary>
[TestClass]
[DoNotParallelize]
public sealed class MessageErrorLookupAllocationTests
{
    [TestMethod]
    public void Lookups_AllocateNothing()
    {
        using Parsed parsed = ParserKit.Parse("[{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"a\",\"params\":[{\"\\uD800\":1}]},{\"jsonrpc\":\"2.0\",\"id\":2}]", ParserKit.Permissive);
        RpcEnvelope envelope = parsed.Envelope;
        RpcErrorMapping mapping = RpcErrorMapping.Default;
        long sum = Lookups(envelope, mapping, 10);

        long least = long.MaxValue;
        for (int attempt = 0; attempt < 3 && least != 0; attempt++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            sum += Lookups(envelope, mapping, 10_000);
            least = Math.Min(least, GC.GetAllocatedBytesForCurrentThread() - before);
        }

        Assert.AreEqual(0, least);
        Assert.AreNotEqual(0, sum);
    }

    private static long Lookups(RpcEnvelope envelope, RpcErrorMapping mapping, int iterations)
    {
        long sum = 0;
        for (int i = 0; i < iterations; i++)
        {
            int index = i & 1;
            sum += RpcErrorMapping.GetCode(envelope, index) + mapping.GetMessageUtf8(envelope, index).Length;
        }

        return sum;
    }
}
