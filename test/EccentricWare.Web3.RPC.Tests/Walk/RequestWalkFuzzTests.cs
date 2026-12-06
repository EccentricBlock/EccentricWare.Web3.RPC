using System.Text;
using EccentricWare.Web3.RPC.Buffers;
using EccentricWare.Web3.RPC.Parsing;
using EccentricWare.Web3.RPC.Tests.Envelope;
using EccentricWare.Web3.RPC.Writing;

namespace EccentricWare.Web3.RPC.Tests.Walk;

/// <summary>
/// 10⁵ seeded mutations of valid requests: no exception, every range inside the unified space, every exposed id valid
/// for the writers, and the same result on a second walk.
/// </summary>
[TestClass]
public sealed class RequestWalkFuzzTests
{
    private const int Seed = 20261125;

    private static readonly string[] Seeds =
    [
        """{"jsonrpc":"2.0","id":1,"method":"eth_call","params":[{"to":"0x01","data":"0x"},"latest"]}""",
        """{"params":[{"tracer":"callTracer"},["x",{"a":{"b":[]}}]],"method":"debug_traceCall","id":"q","jsonrpc":"2.0"}""",
        """{"jsonrpc":"2.0","method":"eth_subscribe","params":["logs",{"address":[],"topics":[null]}]}""",
        "{\"jsonrpc\":\"2.0\",\"id\":-7,\"method\":\"eth_s\\u0065nd\",\"params\":[\"\\ud83d\\ude00\"]}",
        """{"jsonrpc":"2.0","id":null,"method":"m","params":null,"x":{"y":1}}""",
    ];

    private static readonly byte[][] Tokens =
    [
        .. new[]
        {
            "{", "}", "[", "]", ",", ":", "\"", "\\", "\\u", "\\uD800", "\\uDC00", "\\u0041", "\\u017f", "null", "true", "1.5",
            "-0", "1e9", "01", "\"method\"", "\"id\"", "\"params\"", "\"jsonrpc\"", "\"result\"", "\"Method\"", "\"paramſ\"",
            "\"ID\"", "\"é\"", "ſ", " ", "\n", "{\"a\":1,\"a\":2}", "{\"a\":1,\"A\":2}", "[[[[[[[[[[", "]]]]]]]]]]",
        }.Select(Encoding.UTF8.GetBytes),
        [0xEF, 0xBB, 0xBF],
        [0xFF],
        [0xC0, 0xAF],
        [0xE2, 0x84, 0xAA],
        [0x01],
    ];

    private static readonly RpcParserOptions[] Profiles =
    [
        WalkKit.Strict,
        WalkKit.Compatible,
        WalkKit.Permissive with { Dialect = RpcDialect.Geth },
        WalkKit.With(WalkKit.Compatible, l => l with { MaxMembersPerObject = 3, MaxParams = 2, MaxKeyBytes = 8, MaxIdBytes = 4, MaxMethodBytes = 6, MaxDepth = 5 }),
    ];

    [TestMethod]
    public void HundredThousandMutations_NeverThrow_StayInRange_AndAreDeterministic()
    {
        RpcBufferPool pool = EnvelopeTestKit.NewPool();
        int index = 0;
        int successes = 0;
        foreach (byte[] payload in Mutations(Seed, 100_000))
        {
            RpcParserOptions options = Profiles[index++ % Profiles.Length];
            string first;
            string second;
            try
            {
                first = WalkAndCheck(pool, payload, options, borrowed: true);
                second = WalkAndCheck(pool, payload, options, borrowed: false);
            }
            catch (Exception ex) when (ex is not AssertFailedException)
            {
                Assert.Fail($"Input {Convert.ToHexString(payload)} threw {ex}");
                return;
            }

            Assert.AreEqual(first, second, $"Non-deterministic for {Convert.ToHexString(payload)}");
            if (first.StartsWith("Success|1|", StringComparison.Ordinal))
            {
                successes++;
            }
        }

        Assert.AreEqual(0, pool.OutstandingBytes);
        Assert.IsGreaterThan(1_000, successes, "The mutator still produces parseable messages.");
    }

    internal static IEnumerable<byte[]> Mutations(int seed, int count)
    {
        var random = new Random(seed);
        byte[][] seeds = [.. Seeds.Select(Encoding.UTF8.GetBytes)];
        for (int n = 0; n < count; n++)
        {
            var bytes = new List<byte>(seeds[random.Next(seeds.Length)]);
            int operations = 1 + random.Next(4);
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
                        int length = 1 + random.Next(Math.Min(24, bytes.Count - from));
                        bytes.InsertRange(at, bytes.GetRange(from, length));
                        break;
                    case 5:
                        bytes.RemoveRange(at, bytes.Count - at);
                        break;
                }
            }

            yield return [.. bytes];
        }
    }

    // Returns a fingerprint of everything the walk produced, after checking every range.
    private static string WalkAndCheck(RpcBufferPool pool, byte[] payload, RpcParserOptions options, bool borrowed)
    {
        EnvelopeState state = WalkKit.Attach(pool, payload, options, borrowed);
        RpcParseError error = RpcRequestWalk.Walk(state, options, WalkKit.Registry);
        RpcEnvelope envelope = state.CreateEnvelope();
        try
        {
            var text = new StringBuilder();
            text.Append(envelope.Status).Append('|').Append(envelope.Count).Append('|')
                .Append(error.Offset).Append('|').Append(error.MessageIndex).Append('|').Append(envelope.Flags & ~RpcEnvelopeFlags.Borrowed);
            Assert.AreEqual(error.Status, envelope.Status);
            Assert.IsTrue(error.Offset >= 0 && (error.Offset <= payload.Length || error.Status == RpcParseStatus.PayloadTooLarge), "payload offset in range");
            if (error.Status is not (RpcParseStatus.Success or RpcParseStatus.InvalidItem or RpcParseStatus.MixedBatch or RpcParseStatus.DuplicateId))
            {
                // Single-error-object statuses expose no message (§6.7, §7.1); the batch statuses keep theirs (§20 DR2).
                Assert.AreEqual(0, envelope.Count);
            }

            for (int i = 0; i < envelope.Count; i++)
            {
                RpcMessage m = envelope[i];
                AssertInPayload(m.Range, payload.Length);
                AssertInPayload(m.ValueRange, payload.Length);
                AssertInPayload(m.IdRange, payload.Length);
                ReadOnlySpan<byte> method = envelope.Slice(m.MethodRange);
                ReadOnlySpan<byte> id = envelope.GetIdToken(i);
                Assert.IsTrue(RpcJsonOutput.IsValidIdToken(id), "exposed id is valid for the writers");
                (RpcMessageStatus status, int offset) = envelope.GetMessageError(i);
                Assert.AreEqual(status == RpcMessageStatus.Success, offset == -1);
                Assert.IsTrue(offset >= -1 && offset < payload.Length, "message error offset in range");
                Assert.AreNotEqual(RpcMessageKind.Invalid == m.Kind, status == RpcMessageStatus.Success, "Invalid exactly when failing");
                text.Append('|').Append(status).Append('@').Append(offset)
                    .Append('|').Append(m.Range.Offset).Append(',').Append(m.Range.Length)
                    .Append('|').Append(Convert.ToHexString(method)).Append('|').Append(Convert.ToHexString(id))
                    .Append('|').Append(m.ValueRange.Offset).Append(',').Append(m.ValueRange.Length)
                    .Append('|').Append(m.Flags).Append('|').Append(m.Kind).Append('|').Append(m.IdKind).Append('|').Append(m.ParamsShape)
                    .Append('|').Append(m.MethodFlags).Append('|').Append(state.IsMessageErrorInMemberName(i));
            }

            return text.ToString();
        }
        finally
        {
            envelope.Dispose();
        }
    }

    private static void AssertInPayload(JsonRange range, int payloadLength) =>
        Assert.IsTrue(range.Offset >= 0 && range.Length >= 0 && (long)range.Offset + range.Length <= payloadLength, $"range {range.Offset},{range.Length} outside the payload");
}
