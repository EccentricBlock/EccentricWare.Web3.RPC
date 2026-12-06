using System.Text;
using EccentricWare.Web3.RPC.Buffers;
using EccentricWare.Web3.RPC.Methods;
using EccentricWare.Web3.RPC.Parsing;
using EccentricWare.Web3.RPC.Tests.Envelope;
using EccentricWare.Web3.RPC.Writing;

namespace EccentricWare.Web3.RPC.Tests.Parser;

/// <summary>
/// 10⁵ seeded mutations of batches through the public parser: no exception, the §7.1 contract, every range inside the
/// unified address space, every exposed id valid for the writers, batch rules that hold on any input, and the same
/// result from a copied and a borrowed parse.
/// </summary>
[TestClass]
public sealed class BatchFuzzTests
{
    private const int Seed = 20261126;

    private static readonly string[] Seeds =
    [
        """[{"jsonrpc":"2.0","id":1,"method":"eth_call","params":[{"to":"0x01","data":"0x"},"latest"]},{"jsonrpc":"2.0","method":"eth_subscription","params":["0x1"]}]""",
        """[{"jsonrpc":"2.0","id":"a","method":"m"},{"jsonrpc":"2.0","id":"\u0061","method":"m"},{"jsonrpc":"2.0","id":1e0,"method":"m"},{"jsonrpc":"2.0","id":1.0,"method":"m"}]""",
        """[1,"x",null,[{"a":1}],{"jsonrpc":"2.0","id":2,"result":"0x1"},{"jsonrpc":"2.0","id":3,"error":{"code":1}}]""",
        """[{"params":[1,2,3],"method":"m","id":-0,"jsonrpc":"2.0"},{"jsonrpc":"2.0","id":0,"method":"\u0065th_x","params":null}]""",
        """[{"jsonrpc":"2.0","id":null,"method":"m"},{"jsonrpc":"2.0","id":null,"method":"n","x":{"y":{"y":1}}}]""",
        """[]""",
        """[{"jsonrpc":"2.0","id":18446744073709551616,"method":"m"},{"jsonrpc":"2.0","id":1.8446744073709551616e19,"method":"m"}]""",
    ];

    private static readonly byte[][] Tokens =
    [
        .. new[]
        {
            "[", "]", "{", "}", ",", ":", "\"", "\\", "\\u", "\\uD800", "\\u0041", "null", "true", "1", "1.0", "1e0", "-0",
            "1e99999999999999999999", "\"id\"", "\"method\"", "\"result\"", "\"error\"", "\"jsonrpc\"", "\"params\"", "\"ID\"",
            "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"m\"},", "{\"jsonrpc\":\"2.0\",\"method\":\"n\"},", "null,", "[],", " ", "\n",
            "{\"a\":1,\"a\":2}", "[[[[[[[[", "]]]]]]]]", "\"é\"", "ſ",
        }.Select(Encoding.UTF8.GetBytes),
        [0xEF, 0xBB, 0xBF],
        [0xFF],
        [0x01],
    ];

    private static readonly RpcParserOptions[] Profiles =
    [
        ParserKit.Strict,
        ParserKit.Compatible,
        ParserKit.Permissive with { Dialect = RpcDialect.Geth },
        ParserKit.WithLimits(ParserKit.Compatible, l => l with { MaxBatchItems = 3, MaxIdBytes = 6, MaxMembersPerObject = 4, MaxDepth = 5, MaxParams = 2 }),
        ParserKit.Compatible with { Profile = RpcProfile.Compatible with { AllowDuplicateBatchIds = false, IsolateNonObjectBatchItems = false } },
    ];

    private static readonly RpcParseStatus[] BatchStatuses = [RpcParseStatus.InvalidItem, RpcParseStatus.MixedBatch, RpcParseStatus.DuplicateId];

    [TestMethod]
    public void HundredThousandBatchMutations_NeverThrow_StayInRange_AndAreDeterministic()
    {
        RpcBufferPool pool = EnvelopeTestKit.NewPool();
        RpcParser[] parsers = [.. Profiles.Select(p => ParserKit.Parser(p, pool))];
        int index = 0;
        var seen = new HashSet<RpcParseStatus>();
        foreach (byte[] payload in Mutations(Seed, 100_000))
        {
            int profile = index++ % Profiles.Length;
            string first;
            string second;
            try
            {
                first = ParseAndCheck(parsers[profile], Profiles[profile], payload, Entry.Span);
                second = ParseAndCheck(parsers[profile], Profiles[profile], payload, Entry.Borrowed);
            }
            catch (Exception ex) when (ex is not AssertFailedException)
            {
                Assert.Fail($"Input {Convert.ToHexString(payload)} threw {ex}");
                return;
            }

            Assert.AreEqual(first, second, $"Non-deterministic for {Convert.ToHexString(payload)}");
            seen.Add(Enum.Parse<RpcParseStatus>(first[..first.IndexOf('|', StringComparison.Ordinal)]));
        }

        Assert.AreEqual(0, pool.OutstandingBytes);
        foreach (RpcParseStatus status in new[] { RpcParseStatus.Success, RpcParseStatus.InvalidJson, RpcParseStatus.EmptyBatch, RpcParseStatus.BatchTooLarge, RpcParseStatus.TrailingContent, RpcParseStatus.InvalidItem, RpcParseStatus.MixedBatch, RpcParseStatus.DuplicateId })
        {
            Assert.Contains(status, seen, "the mutator reaches every batch outcome");
        }
    }

    internal static IEnumerable<byte[]> Mutations(int seed, int count)
    {
        var random = new Random(seed);
        byte[][] seeds = [.. Seeds.Select(Encoding.UTF8.GetBytes)];
        for (int n = 0; n < count; n++)
        {
            var bytes = new List<byte>(seeds[random.Next(seeds.Length)]);
            int operations = random.Next(4);
            for (int op = 0; op < operations; op++)
            {
                int at = random.Next(bytes.Count + 1);
                switch (random.Next(6))
                {
                    case 0 when bytes.Count > 0:
                        bytes[Math.Min(at, bytes.Count - 1)] = (byte)random.Next(256);
                        break;
                    case 1 when bytes.Count > 0:
                        bytes.RemoveRange(Math.Min(at, bytes.Count - 1), Math.Min(1 + random.Next(6), bytes.Count - Math.Min(at, bytes.Count - 1)));
                        break;
                    case 2:
                    case 3:
                        bytes.InsertRange(at, Tokens[random.Next(Tokens.Length)]);
                        break;
                    case 4 when bytes.Count > 2:
                        int from = random.Next(bytes.Count - 1);
                        int length = 1 + random.Next(Math.Min(48, bytes.Count - from));
                        bytes.InsertRange(at, bytes.GetRange(from, length));
                        break;
                    case 5 when bytes.Count > 2:
                        bytes.RemoveRange(at, bytes.Count - at);
                        break;
                }
            }

            yield return [.. bytes];
        }
    }

    // Returns a fingerprint of everything the parse produced, after checking it.
    private static string ParseAndCheck(RpcParser parser, RpcParserOptions options, byte[] payload, Entry entry)
    {
        using Parsed p = ParserKit.Parse(parser, payload, entry);
        var text = new StringBuilder();
        text.Append(p.Status).Append('|').Append(p.Error.Offset).Append('|').Append(p.Error.MessageIndex);
        Assert.AreEqual(p.Error.Status, p.Returned, "the return value is error.Status");
        if (p.Status == RpcParseStatus.PayloadEmpty)
        {
            // Empty, whitespace-only or BOM-only: never an envelope, whether ingest or the walk found it.
            Assert.IsFalse(p.Envelope.IsValid, "PayloadEmpty: default envelope");
            ReadOnlySpan<byte> body = payload.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]) ? payload.AsSpan(3) : payload;
            Assert.IsLessThan(0, body.IndexOfAnyExcept(" \t\r\n"u8), "only an empty body is PayloadEmpty");
            return text.ToString();
        }

        Assert.IsTrue(p.Envelope.IsValid);
        Assert.AreEqual(p.Status, p.Envelope.Status);
        Assert.IsTrue(p.Error.Offset >= 0 && p.Error.Offset <= payload.Length, "payload offset in range");
        bool batchStatus = BatchStatuses.Contains(p.Status);
        Assert.AreEqual(batchStatus, p.Error.MessageIndex >= 0, "only batch statuses name an item");
        if (p.Status != RpcParseStatus.Success && !batchStatus)
        {
            Assert.AreEqual(0, p.Count, "single-error-object statuses expose no message");
        }

        if (batchStatus)
        {
            Assert.IsTrue(p.Envelope.IsBatch);
            Assert.IsLessThan(p.Count, p.Error.MessageIndex);
        }

        Assert.IsLessThanOrEqualTo(options.Limits.MaxBatchItems, p.Count);
        Assert.IsTrue(p.Envelope.IsBatch || p.Count <= 1);
        text.Append('|').Append(p.Envelope.IsBatch).Append('|').Append(p.Count);
        for (int i = 0; i < p.Count; i++)
        {
            RpcMessage m = p[i];
            AssertInPayload(m.Range, payload.Length);
            AssertInPayload(m.ValueRange, payload.Length);
            AssertInPayload(m.IdRange, payload.Length);
            Assert.IsTrue(m.MethodRange.Offset >= 0 && m.MethodRange.Length >= 0, "method range");
            ReadOnlySpan<byte> method = p.Envelope.Slice(m.MethodRange);
            ReadOnlySpan<byte> id = p.Envelope.GetIdToken(i);
            Assert.IsTrue(RpcJsonOutput.IsValidIdToken(id), "an exposed id is valid for the writers");
            (RpcMessageStatus status, int offset) = p.Envelope.GetMessageError(i);
            Assert.AreEqual(status == RpcMessageStatus.Success, offset == -1);
            Assert.IsTrue(offset >= -1 && offset < payload.Length, "message error offset in range");
            Assert.AreNotEqual(m.Kind == RpcMessageKind.Invalid, status == RpcMessageStatus.Success, "Invalid exactly when failing");
            Assert.AreEqual(RpcMethodFlags.Unlisted, m.MethodFlags);
            Assert.IsTrue(p.Envelope.IsBatch || (m.Flags & RpcMessageFlags.DuplicateIdInBatch) == 0, "duplicate ids are a batch rule");
            Assert.IsTrue((m.Flags & RpcMessageFlags.DuplicateIdInBatch) == 0 || id.Length > 0, "only exposed ids are duplicates");
            text.Append('|').Append(status).Append('@').Append(offset)
                .Append('|').Append(m.Range.Offset).Append(',').Append(m.Range.Length)
                .Append('|').Append(Convert.ToHexString(method)).Append('|').Append(Convert.ToHexString(id))
                .Append('|').Append(m.Flags).Append('|').Append(m.Kind).Append('|').Append(m.IdKind);
        }

        return text.ToString();
    }

    private static void AssertInPayload(JsonRange range, int payloadLength) =>
        Assert.IsTrue(range.Offset >= 0 && range.Length >= 0 && (long)range.Offset + range.Length <= payloadLength, $"range {range.Offset},{range.Length} outside the payload");
}
