using System.Buffers;
using System.Text;
using System.Text.Json;
using EccentricWare.Web3.RPC.Tests.Parser;
using EccentricWare.Web3.RPC.Writing;

namespace EccentricWare.Web3.RPC.Tests.Writing;

/// <summary>What one <see cref="RpcErrorWriter.TryWriteRejection"/> call returned and wrote.</summary>
internal readonly record struct Rejection(RpcWriteStatus Status, string Body, bool Rejected, int HttpStatus);

/// <summary>Runs real parses through <see cref="RpcErrorWriter.TryWriteRejection"/> and checks the result against the envelope.</summary>
internal static class RejectionKit
{
    private static readonly RpcParseStatus[] BatchStatuses = [RpcParseStatus.InvalidItem, RpcParseStatus.MixedBatch, RpcParseStatus.DuplicateId];

    /// <summary>One expected error object, with no whitespace, as the writers emit it.</summary>
    public static string E(string id, int code, string message) =>
        $$$"""{"jsonrpc":"2.0","id":{{{id}}},"error":{"code":{{{code}}},"message":"{{{message}}}"}}""";

    public static Rejection Write(Parsed parsed, RpcErrorMapping? mapping = null)
    {
        ArrayBufferWriter<byte> output = new();
        RpcWriteStatus status = RpcErrorWriter.TryWriteRejection(parsed.Envelope, parsed.Returned, mapping ?? RpcErrorMapping.Default, output, out bool rejected, out int httpStatus);
        return new Rejection(status, Encoding.UTF8.GetString(output.WrittenSpan), rejected, httpStatus);
    }

    /// <summary>
    /// Checks a result against the parse it came from, independently of the goldens: the outcome the envelope calls for,
    /// valid JSON, the framing, and every id echoed byte for byte (or <c>null</c>) in request order, with nothing for a
    /// valid notification.
    /// </summary>
    public static void AssertConsistent(Parsed parsed, Rejection rejection, string context)
    {
        RpcEnvelope envelope = parsed.Envelope;
        bool anyValid = false;
        if (envelope.IsValid && parsed.Status == RpcParseStatus.Success)
        {
            for (int i = 0; i < envelope.Count; i++)
            {
                anyValid |= envelope[i].Status == RpcMessageStatus.Success;
            }
        }

        if (anyValid)
        {
            Assert.AreEqual(RpcWriteStatus.Success, rejection.Status, $"a valid message survives: {context}");
            Assert.IsFalse(rejection.Rejected, $"a valid message survives, so not rejected: {context}");
            Assert.AreEqual(0, rejection.HttpStatus);
            Assert.AreEqual(string.Empty, rejection.Body);
            return;
        }

        Assert.AreEqual(RpcWriteStatus.Success, rejection.Status, $"a rejected parse is always writable: {context}");
        Assert.IsTrue(rejection.Rejected, $"nothing valid survives: {context}");
        Assert.AreNotEqual(string.Empty, rejection.Body);
        bool perItem = envelope.IsValid && envelope.Count > 0
            && (parsed.Status == RpcParseStatus.Success || (BatchStatuses.Contains(parsed.Status) && envelope.IsBatch));
        List<string> expectedIds = [];
        if (perItem)
        {
            for (int i = 0; i < envelope.Count; i++)
            {
                RpcMessage message = envelope[i];
                if (message.Status == RpcMessageStatus.Success && message.Kind == RpcMessageKind.Notification)
                {
                    continue;
                }

                ReadOnlySpan<byte> id = envelope.GetIdToken(i);
                expectedIds.Add(id.IsEmpty ? "null" : Encoding.UTF8.GetString(id));
            }
        }
        else
        {
            expectedIds.Add("null");
        }

        using JsonDocument document = JsonDocument.Parse(Encoding.UTF8.GetBytes(rejection.Body));
        JsonElement root = document.RootElement;
        bool array = perItem && envelope.IsBatch;
        Assert.AreEqual(array ? JsonValueKind.Array : JsonValueKind.Object, root.ValueKind, $"framing: {context}");
        List<JsonElement> entries = array ? [.. root.EnumerateArray()] : [root];
        Assert.HasCount(expectedIds.Count, entries, $"one entry per answered item: {context}");
        for (int i = 0; i < entries.Count; i++)
        {
            JsonElement entry = entries[i];
            Assert.AreEqual("2.0", entry.GetProperty("jsonrpc").GetString());
            Assert.AreEqual(expectedIds[i], entry.GetProperty("id").GetRawText(), $"entry {i} id: {context}");
            JsonElement error = entry.GetProperty("error");
            Assert.AreEqual(JsonValueKind.Number, error.GetProperty("code").ValueKind);
            Assert.AreEqual(JsonValueKind.String, error.GetProperty("message").ValueKind);
        }
    }
}
