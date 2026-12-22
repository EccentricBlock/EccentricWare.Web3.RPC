using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Columns;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Diagnosers;
using BenchmarkDotNet.Jobs;
using EccentricWare.Web3.RPC.Benchmarks.Baselines;
using EccentricWare.Web3.RPC.Benchmarks.Tokeniser;
using EccentricWare.Web3.RPC.Buffers;
using EccentricWare.Web3.RPC.Methods;
using EccentricWare.Web3.RPC.Parsing;
using Perfolizer.Horology;

namespace EccentricWare.Web3.RPC.Benchmarks.Parser;

/// <summary>
/// The P1 verification job: 1 launch, 6 warm-up and 20 measured iterations of about 250 ms, with median and P95.
/// <see cref="RequestParseBenchmarks"/> measures the parser and its reader-walk baseline in the same run, so foreign load
/// affects both alike; <see cref="MalformedInputBenchmarks"/> has an absolute target and uses the span entry point as
/// its baseline.
/// </summary>
public sealed class ParserBenchmarkConfig : ManualConfig
{
    public ParserBenchmarkConfig()
    {
        AddJob(Job.Default
            .WithId("P1")
            .WithLaunchCount(1)
            .WithWarmupCount(6)
            .WithIterationCount(20)
            .WithIterationTime(TimeInterval.FromMilliseconds(250)));
        AddDiagnoser(MemoryDiagnoser.Default);
        AddColumn(StatisticColumn.Median, StatisticColumn.P95);
    }
}

/// <summary>Profiles for the <c>RequestParse</c> suite (§6.5).</summary>
public enum ParseProfile
{
    Strict,
    Compatible,
    Permissive,
}

/// <summary>
/// Spec §17.6 <c>RequestParse</c> through the public <see cref="RpcParser"/>, for the §18 targets: <c>eth_call</c> at
/// most 2.5 times the bare <c>Utf8.IsValid</c> + <c>Utf8JsonReader</c> walk (the baseline) and at most 1.6 µs; a batch of
/// 100 <c>eth_getBalance</c> at most 60 µs; the 4 MiB raw transaction end to end. Every entry point includes disposal,
/// which returns and clears the pooled buffers. P1 has no classification, extraction or hex decode, so these figures
/// cover ingest, walk and clear only.
/// </summary>
[Config(typeof(ParserBenchmarkConfig))]
public class RequestParseBenchmarks : IDisposable
{
    private static readonly RpcParseContext Context = new(RpcProtocol.Evm, RpcTransportKind.Http, ExchangeId: 1);

    private byte[] _payload = [];
    private ReadOnlyMemory<byte> _memory;
    private MemoryStream _stream = new();
    private RpcParser _parser = null!;

    [ParamsAllValues]
    public TokeniserValidPayload Payload { get; set; }

    [ParamsAllValues]
    public ParseProfile Profile { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _payload = TokeniserPayloads.Get(Payload);
        _memory = _payload;
        _stream.Dispose();
        _stream = new MemoryStream(_payload, writable: false);
        RpcParserOptions request = RpcParserOptions.Default with
        {
            Profile = Profile switch
            {
                ParseProfile.Strict => RpcProfile.Strict,
                ParseProfile.Compatible => RpcProfile.Compatible,
                _ => RpcProfile.Permissive,
            },
        };
        if (!new RpcOptions.Builder().UsePool(new RpcBufferPool()).UseRequest(request).TryBuild(out RpcOptions? options, out IReadOnlyList<string> errors))
        {
            throw new InvalidOperationException(string.Join(" ", errors));
        }

        _parser = new RpcParser(options, new RpcMethodRegistryBuilder().Build());
        int expected = TokeniserPayloads.ExpectedMessages(Payload);
        _parser.TryParseRequest(_payload, in Context, out RpcEnvelope envelope, out RpcParseError error);
        ParseGuard.ExpectValid($"{Payload}/{Profile}", envelope, error, expected);
        ParseGuard.Expect($"{Payload}/{Profile} span", Span(), expected);
        ParseGuard.Expect($"{Payload}/{Profile} borrowed", Borrowed(), expected);
        ParseGuard.Expect($"{Payload}/{Profile} stream", StreamAsync(), expected);
    }

    public void Dispose()
    {
        _stream.Dispose();
        GC.SuppressFinalize(this);
    }

    /// <summary>The §18 reference: <c>Utf8.IsValid</c> plus a full <c>Utf8JsonReader</c> walk.</summary>
    [Benchmark(Baseline = true)]
    public int ReaderWalk() => BaselineChecks.Walk(_payload);

    /// <summary>Copy into a pooled buffer, walk, dispose.</summary>
    [Benchmark]
    public int Span()
    {
        _parser.TryParseRequest(_payload, in Context, out RpcEnvelope envelope, out _);
        int count = envelope.Count;
        envelope.Dispose();
        return count;
    }

    /// <summary>Walk the caller's memory without a copy, dispose.</summary>
    [Benchmark]
    public int Borrowed()
    {
        _parser.TryParseRequestBorrowed(_memory, in Context, out RpcEnvelope envelope, out _);
        int count = envelope.Count;
        envelope.Dispose();
        return count;
    }

    /// <summary>Progressive stream ingest (synchronously completing reads), walk, dispose.</summary>
    [Benchmark]
    public int StreamAsync()
    {
        _stream.Position = 0;
        ValueTask<RpcParseResult> read = _parser.ParseRequestAsync(_stream, _payload.Length, Context, CancellationToken.None);
        RpcParseResult result = read.IsCompletedSuccessfully ? read.Result : read.AsTask().GetAwaiter().GetResult();
        int count = result.Envelope.Count;
        result.Envelope.Dispose();
        return count;
    }
}

/// <summary>Fails a run early if a payload does not give the outcome its row claims.</summary>
internal static class ParseGuard
{
    /// <summary>Checks that the whole payload and every message parsed successfully, then disposes the envelope.</summary>
    public static void ExpectValid(string name, RpcEnvelope envelope, RpcParseError error, int expected)
    {
        try
        {
            if (error.Status != RpcParseStatus.Success || envelope.Status != RpcParseStatus.Success || envelope.Count != expected)
            {
                throw new InvalidOperationException($"{name}: {error.Status} at {error.Offset}, {(envelope.IsValid ? envelope.Count : 0)} messages.");
            }

            for (int i = 0; i < envelope.Count; i++)
            {
                if (envelope[i].Status != RpcMessageStatus.Success || envelope[i].Kind != RpcMessageKind.Request)
                {
                    throw new InvalidOperationException($"{name}: message {i} is {envelope[i].Kind} with {envelope[i].Status}.");
                }
            }
        }
        finally
        {
            if (envelope.IsValid)
            {
                envelope.Dispose();
            }
        }
    }

    public static void Expect(string name, int messages, int expected)
    {
        if (messages != expected)
        {
            throw new InvalidOperationException($"{name}: expected {expected} messages, got {messages}.");
        }
    }
}
