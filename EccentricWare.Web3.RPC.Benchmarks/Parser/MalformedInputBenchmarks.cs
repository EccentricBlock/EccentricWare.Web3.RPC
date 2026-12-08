using BenchmarkDotNet.Attributes;
using EccentricWare.Web3.RPC.Benchmarks.Tokeniser;
using EccentricWare.Web3.RPC.Buffers;
using EccentricWare.Web3.RPC.Methods;
using EccentricWare.Web3.RPC.Parsing;

namespace EccentricWare.Web3.RPC.Benchmarks.Parser;

/// <summary>
/// Spec §17.6 <c>MalformedInput</c> through the public <see cref="RpcParser"/>, for the §18 target: rejection at most
/// 12 µs and 0 B. The cases are the §17.6 classes (truncated, trailing, bad UTF-8, deep nesting) on the 412 B
/// <c>eth_call</c>, plus a syntax error in the last item of a batch of 100. Strict profile; syntax errors do not depend
/// on the profile.
/// </summary>
[Config(typeof(ParserBenchmarkConfig))]
public class MalformedInputBenchmarks
{
    private static readonly RpcParseContext Context = new(RpcProtocol.Evm, RpcTransportKind.Http, ExchangeId: 1);

    private byte[] _payload = [];
    private ReadOnlyMemory<byte> _memory;
    private RpcParser _parser = null!;

    [Params(
        TokeniserMalformedPayload.TruncatedMidString,
        TokeniserMalformedPayload.TruncatedAfterColon,
        TokeniserMalformedPayload.TruncatedBeforeFinalBrace,
        TokeniserMalformedPayload.TrailingGarbage,
        TokeniserMalformedPayload.TrailingSecondObject,
        TokeniserMalformedPayload.BadUtf8Ff,
        TokeniserMalformedPayload.BadUtf8Overlong,
        TokeniserMalformedPayload.DepthThirtyThree,
        TokeniserMalformedPayload.DepthOneThousand,
        TokeniserMalformedPayload.Batch100ErrorInLastItem)]
    public TokeniserMalformedPayload Case { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _payload = TokeniserPayloads.Get(Case);
        _memory = _payload;
        if (!new RpcOptions.Builder().UsePool(new RpcBufferPool()).TryBuild(out RpcOptions? options, out IReadOnlyList<string> errors))
        {
            throw new InvalidOperationException(string.Join(" ", errors));
        }

        _parser = new RpcParser(options, new RpcMethodRegistryBuilder().Build());
        RpcParseStatus expected = TokeniserPayloads.ExpectedStatus(Case) switch
        {
            WalkStatus.TrailingContent => RpcParseStatus.TrailingContent,
            WalkStatus.InvalidUtf8 => RpcParseStatus.InvalidUtf8,
            WalkStatus.DepthExceeded => RpcParseStatus.DepthExceeded,
            _ => RpcParseStatus.InvalidJson,
        };
        if (Span() != expected || Borrowed() != expected)
        {
            throw new InvalidOperationException($"{Case}: expected {expected}, got {Span()} / {Borrowed()}.");
        }
    }

    /// <summary>Copy into a pooled buffer, walk to the error, release.</summary>
    [Benchmark(Baseline = true)]
    public RpcParseStatus Span()
    {
        RpcParseStatus status = _parser.TryParseRequest(_payload, in Context, out RpcEnvelope envelope, out _);
        if (envelope.IsValid)
        {
            envelope.Dispose();
        }

        return status;
    }

    /// <summary>Walk the caller's memory to the error without a copy, release.</summary>
    [Benchmark]
    public RpcParseStatus Borrowed()
    {
        RpcParseStatus status = _parser.TryParseRequestBorrowed(_memory, in Context, out RpcEnvelope envelope, out _);
        if (envelope.IsValid)
        {
            envelope.Dispose();
        }

        return status;
    }
}
