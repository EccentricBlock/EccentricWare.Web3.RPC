using System.Text;
using EccentricWare.Web3.RPC.Buffers;
using EccentricWare.Web3.RPC.Parsing;
using EccentricWare.Web3.RPC.Tests.Envelope;
using EccentricWare.Web3.RPC.Tests.Parser;
using EccentricWare.Web3.RPC.Tests.Walk;
using EccentricWare.Web3.RPC.Writing;

namespace EccentricWare.Web3.RPC.Tests.Writing;

/// <summary>
/// The parser-to-writer id contract (p1-plan §1, implementation-context error-writers entry): every id the parser
/// exposes passes the writers' id-token check, so <see cref="RpcErrorWriter.TryWriteRejection"/> can always echo it.
/// A failure here is a wire-breaking mismatch. Each parse is also run through the writer and checked with
/// <see cref="RejectionKit.AssertConsistent"/>: a rejected parse is always writable, the output is valid JSON, and the
/// ids come back byte for byte in request order.
/// </summary>
[TestClass]
public sealed class RejectionIdContractTests
{
    private const int Seed = 20261127;

    private static readonly RpcParserOptions[] Profiles =
    [
        ParserKit.Strict,
        ParserKit.Compatible,
        ParserKit.Permissive with { Dialect = RpcDialect.Geth },
        ParserKit.WithLimits(ParserKit.Compatible, l => l with { MaxBatchItems = 3, MaxIdBytes = 6, MaxMembersPerObject = 4, MaxDepth = 5, MaxParams = 2 }),
        ParserKit.Compatible with { Profile = RpcProfile.Compatible with { AllowDuplicateBatchIds = false, IsolateNonObjectBatchItems = false } },
    ];

    private static readonly byte[][] IdTokens =
    [
        .. new[]
        {
            "\"id\":", "\"id\":\"", "\\u", "\\uD800", "\\uDC00", "\\ud83d\\ude00", "\\u0000", "\\\"", "\\\\", "\\/", "\\n", "\"",
            "-", "0", "1", ".", "e", "E+", "1e999", "-0.0e-0", "18446744073709551616", "null", "true", "[", "]", "{", "}",
            ",", ":", " ", "\t", "é", ((char)0x2028).ToString(),
        }.Select(Encoding.UTF8.GetBytes),
        [0xFF],
        [0xC0, 0xAF],
        [0x01],
    ];

    [TestMethod]
    public void WalkVectors_SingleAndBatched_ExposeOnlyValidIds()
    {
        RpcBufferPool pool = EnvelopeTestKit.NewPool();
        var checker = new Checker(pool);
        foreach (WalkVector vector in WalkVectors.All)
        {
            string json = Encoding.UTF8.GetString(vector.Payload);
            checker.Check(vector.Options, vector.Payload, vector.Name);
            foreach (RpcParserOptions options in new[] { ParserKit.Strict, ParserKit.Compatible, ParserKit.Permissive })
            {
                checker.Check(options, vector.Payload, vector.Name);
                checker.Check(options, Encoding.UTF8.GetBytes("[" + json + "]"), "[" + vector.Name + "]");
                checker.Check(options, Encoding.UTF8.GetBytes("[" + json + "," + json + ",1]"), "[" + vector.Name + " x2]");
            }
        }

        Assert.AreEqual(0, pool.OutstandingBytes);
        Assert.IsGreaterThan(500, checker.Parses);
        Assert.IsGreaterThan(100, checker.ExposedIds);
    }

    [TestMethod]
    public void HundredThousandMutations_ExposeOnlyValidIds_AndAlwaysWrite()
    {
        RpcBufferPool pool = EnvelopeTestKit.NewPool();
        var checker = new Checker(pool);
        int index = 0;
        foreach (byte[] payload in BatchFuzzTests.Mutations(Seed, 50_000))
        {
            checker.Check(Profiles[index++ % Profiles.Length], payload, "batch mutation");
        }

        foreach (byte[] payload in SingleMutations(Seed + 1, 50_000))
        {
            checker.Check(Profiles[index++ % Profiles.Length], payload, "single mutation");
        }

        Assert.AreEqual(100_000, checker.Parses);
        Assert.AreEqual(0, pool.OutstandingBytes);
        Assert.IsGreaterThan(10_000, checker.ExposedIds, "the sweep exposes ids, so the contract is exercised");
        Assert.IsGreaterThan(10_000, checker.Rejections, "the sweep reaches the writer's rejection paths");
        Assert.IsGreaterThan(1_000, checker.NotRejected, "the sweep reaches valid messages too");
    }

    private static IEnumerable<byte[]> SingleMutations(int seed, int count)
    {
        var random = new Random(seed);
        byte[][] seeds = [.. WalkVectors.All.Select(v => v.Payload).Where(p => p.Length is > 0 and < 4096)];
        for (int n = 0; n < count; n++)
        {
            var bytes = new List<byte>(seeds[random.Next(seeds.Length)]);
            int operations = 1 + random.Next(3);
            for (int op = 0; op < operations; op++)
            {
                // Mutations concentrate on the id member: two in three start at the id value when there is one.
                int idAt = IndexOfId(bytes);
                int at = idAt >= 0 && random.Next(3) != 0 ? idAt + random.Next(4) : random.Next(bytes.Count + 1);
                at = Math.Min(at, bytes.Count);
                switch (random.Next(5))
                {
                    case 0 when bytes.Count > 0:
                        bytes[Math.Min(at, bytes.Count - 1)] = (byte)random.Next(256);
                        break;
                    case 1 when bytes.Count > 0:
                        int from = Math.Min(at, bytes.Count - 1);
                        bytes.RemoveRange(from, Math.Min(1 + random.Next(4), bytes.Count - from));
                        break;
                    default:
                        bytes.InsertRange(at, IdTokens[random.Next(IdTokens.Length)]);
                        break;
                }
            }

            yield return [.. bytes];
        }
    }

    private static int IndexOfId(List<byte> bytes)
    {
        ReadOnlySpan<byte> key = "\"id\":"u8;
        for (int i = 0; i + key.Length <= bytes.Count; i++)
        {
            bool match = true;
            for (int k = 0; k < key.Length && match; k++)
            {
                match = bytes[i + k] == key[k];
            }

            if (match)
            {
                return i + key.Length;
            }
        }

        return -1;
    }

    private sealed class Checker(RpcBufferPool pool)
    {
        private readonly Dictionary<RpcParserOptions, RpcParser> _parsers = new(ReferenceEqualityComparer.Instance);

        public int Parses { get; private set; }

        public int ExposedIds { get; private set; }

        public int Rejections { get; private set; }

        public int NotRejected { get; private set; }

        public void Check(RpcParserOptions options, byte[] payload, string name)
        {
            if (!_parsers.TryGetValue(options, out RpcParser? parser))
            {
                parser = ParserKit.Parser(options, pool);
                _parsers.Add(options, parser);
            }

            string context = $"{name}: {Convert.ToHexString(payload.AsSpan(0, Math.Min(payload.Length, 512)))}";
            Parses++;
            using Parsed parsed = ParserKit.Parse(parser, payload);
            if (parsed.Envelope.IsValid)
            {
                for (int i = 0; i < parsed.Count; i++)
                {
                    ReadOnlySpan<byte> id = parsed.Envelope.GetIdToken(i);
                    if (!id.IsEmpty)
                    {
                        ExposedIds++;
                    }

                    Assert.IsTrue(RpcJsonOutput.IsValidIdToken(id), $"exposed id {Convert.ToHexString(id)} fails the writers' check: {context}");
                }
            }

            Rejection rejection = RejectionKit.Write(parsed);
            RejectionKit.AssertConsistent(parsed, rejection, context);
            if (rejection.Rejected)
            {
                Rejections++;
            }
            else
            {
                NotRejected++;
            }
        }
    }
}
