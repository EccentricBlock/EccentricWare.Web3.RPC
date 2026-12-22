using System.Text.Unicode;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Columns;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Diagnosers;
using BenchmarkDotNet.Jobs;
using Perfolizer.Horology;

namespace EccentricWare.Web3.RPC.Benchmarks.Tokeniser;

/// <summary>
/// The R1 job, kept for comparability with the spike memo: 1 launch, 4 warm-up and 15 measured iterations of about
/// 200 ms. Each class measures the reader and the tokeniser in the same run, so foreign load affects both alike.
/// </summary>
public sealed class TokeniserBenchmarkConfig : ManualConfig
{
    public TokeniserBenchmarkConfig()
    {
        AddJob(Job.Default
            .WithId("Tokeniser")
            .WithLaunchCount(1)
            .WithWarmupCount(4)
            .WithIterationCount(15)
            .WithIterationTime(TimeInterval.FromMilliseconds(200)));
        AddDiagnoser(MemoryDiagnoser.Default);
        AddColumn(StatisticColumn.Median, StatisticColumn.P95);
    }
}

/// <summary>Valid-path cost per payload: the walk over <c>Utf8JsonReader</c> (baseline) against the walk over the production tokeniser, plus <c>Utf8.IsValid</c> alone.</summary>
[Config(typeof(TokeniserBenchmarkConfig))]
public class TokeniserValidBenchmarks
{
    private byte[] _payload = [];

    [ParamsAllValues]
    public TokeniserValidPayload Payload { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _payload = TokeniserPayloads.Get(Payload);
        var expected = new WalkResult(WalkStatus.Ok, 0, TokeniserPayloads.ExpectedMessages(Payload));
        TokeniserGuard.Expect(Payload.ToString(), TokeniserWalk.WithReader(_payload), expected);
        TokeniserGuard.Expect(Payload.ToString(), TokeniserWalk.WithTokenizer(_payload), expected);
    }

    [Benchmark]
    public bool Utf8IsValidOnly() => Utf8.IsValid(_payload);

    [Benchmark(Baseline = true)]
    public WalkResult ReaderWalk() => TokeniserWalk.WithReader(_payload);

    [Benchmark]
    public WalkResult TokenizerWalk() => TokeniserWalk.WithTokenizer(_payload);
}

/// <summary>Malformed-path cost for every R1 malformed payload: the reader's exception path against the tokeniser's status.</summary>
[Config(typeof(TokeniserBenchmarkConfig))]
public class TokeniserMalformedBenchmarks
{
    private byte[] _payload = [];

    [ParamsAllValues]
    public TokeniserMalformedPayload Case { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _payload = TokeniserPayloads.Get(Case);
        TokeniserGuard.ExpectStatus(Case, _payload);
    }

    [Benchmark(Baseline = true)]
    public WalkResult ReaderWalk() => TokeniserWalk.WithReader(_payload);

    [Benchmark]
    public WalkResult TokenizerWalk() => TokeniserWalk.WithTokenizer(_payload);
}

/// <summary>Fails a run early if a payload does not give the outcome its row claims.</summary>
internal static class TokeniserGuard
{
    public static void Expect(string name, WalkResult actual, WalkResult expected)
    {
        if (actual.Status != expected.Status || actual.Messages != expected.Messages)
        {
            throw new InvalidOperationException($"{name}: expected {expected}, got {actual}.");
        }
    }

    public static void ExpectStatus(TokeniserMalformedPayload payload, byte[] json)
    {
        WalkStatus expected = TokeniserPayloads.ExpectedStatus(payload);
        WalkResult reader = TokeniserWalk.WithReader(json);
        WalkResult tokenizer = TokeniserWalk.WithTokenizer(json);
        if (reader.Status != expected || tokenizer.Status != expected)
        {
            throw new InvalidOperationException($"{payload}: expected {expected}, reader {reader}, tokeniser {tokenizer}.");
        }
    }
}
