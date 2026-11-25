using System.Text.Json;
using System.Text.Unicode;
using BenchmarkDotNet.Attributes;

namespace EccentricWare.Web3.RPC.Benchmarks.Baselines;

/// <summary>
/// Spec §17.6 Baselines suite. <see cref="Utf8ValidateAndReaderWalk"/> is the reference that the
/// §18 parse target is relative to (at most 2.5 times its time for eth_call).
/// </summary>
[MemoryDiagnoser]
public class ParseBaselines
{
    private byte[] _payload = [];

    [Params(BaselinePayload.EthBlockNumber, BaselinePayload.EthCall)]
    public BaselinePayload Payload { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _payload = BaselinePayloads.Get(Payload);
        BaselineChecks.VerifyPayload(Payload, _payload);
    }

    [Benchmark(Baseline = true)]
    public int Utf8ValidateAndReaderWalk() => BaselineChecks.Walk(_payload);

    [Benchmark]
    public int JsonDocumentParse()
    {
        using JsonDocument document = JsonDocument.Parse(_payload);
        return (int)document.RootElement.ValueKind;
    }

    [Benchmark]
    public object? JsonSerializerSourceGenerated() => Payload switch
    {
        BaselinePayload.EthCall => JsonSerializer.Deserialize(_payload, BaselineJsonContext.Default.EthCallRequest),
        _ => JsonSerializer.Deserialize(_payload, BaselineJsonContext.Default.EthBlockNumberRequest),
    };
}

internal static class BaselineChecks
{
    /// <summary>Bare <see cref="Utf8.IsValid(ReadOnlySpan{byte})"/> plus a full <see cref="Utf8JsonReader"/> walk.</summary>
    public static int Walk(ReadOnlySpan<byte> json)
    {
        if (!Utf8.IsValid(json))
        {
            return -1;
        }

        var reader = new Utf8JsonReader(json);
        int tokens = 0;
        while (reader.Read())
        {
            tokens++;
        }

        return tokens;
    }

    /// <summary>Fails the run early if a payload or its POCO mapping is wrong.</summary>
    public static void VerifyPayload(BaselinePayload payload, byte[] json)
    {
        if (Walk(json) <= 0)
        {
            throw new InvalidOperationException($"{payload} payload does not walk.");
        }

        bool mapped = payload switch
        {
            BaselinePayload.EthCall => JsonSerializer.Deserialize(json, BaselineJsonContext.Default.EthCallRequest) is
            {
                Jsonrpc: "2.0", Id: 1, Method: "eth_call",
                Params: { Block: "latest", Call: { To: "0xa0b86991c6218b36c1d19d4a2e9eb0ce3606eb48", MaxPriorityFeePerGas: "0x3b9aca00", Data.Length: 138 } },
            },
            BaselinePayload.EthBlockNumber => JsonSerializer.Deserialize(json, BaselineJsonContext.Default.EthBlockNumberRequest) is
            {
                Jsonrpc: "2.0", Id: 83, Method: "eth_blockNumber", Params.Length: 0,
            },
            _ => false,
        };

        if (!mapped)
        {
            throw new InvalidOperationException($"{payload} payload does not map to its POCO.");
        }
    }
}
