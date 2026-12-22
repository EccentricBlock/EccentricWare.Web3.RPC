using System.Text.Json;
using System.Text.Json.Serialization;

namespace EccentricWare.Web3.RPC.Benchmarks.Baselines;

// POCOs equivalent to the baseline payloads, for the JsonSerializer baseline.

public sealed class EthCallRequest
{
    public string? Jsonrpc { get; set; }
    public long Id { get; set; }
    public string? Method { get; set; }
    public EthCallParams? Params { get; set; }
}

/// <summary>The positional params array <c>[callObject, blockTag]</c>.</summary>
[JsonConverter(typeof(EthCallParamsConverter))]
public sealed class EthCallParams
{
    public EthCallObject? Call { get; set; }
    public string? Block { get; set; }
}

public sealed class EthCallObject
{
    public string? From { get; set; }
    public string? To { get; set; }
    public string? Gas { get; set; }
    public string? MaxFeePerGas { get; set; }
    public string? MaxPriorityFeePerGas { get; set; }
    public string? Value { get; set; }
    public string? Data { get; set; }
}

public sealed class EthBlockNumberRequest
{
    public string? Jsonrpc { get; set; }
    public long Id { get; set; }
    public string? Method { get; set; }
    public string[]? Params { get; set; }
}

/// <summary>Reads the positional eth_call params array through the source-generated context.</summary>
public sealed class EthCallParamsConverter : JsonConverter<EthCallParams>
{
    public override EthCallParams? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartArray)
        {
            throw new JsonException("eth_call params must be an array.");
        }

        reader.Read();
        EthCallObject? call = JsonSerializer.Deserialize(ref reader, BaselineJsonContext.Default.EthCallObject);
        reader.Read();
        string? block = reader.GetString();
        reader.Read();
        if (reader.TokenType != JsonTokenType.EndArray)
        {
            throw new JsonException("eth_call params must have two elements.");
        }

        return new EthCallParams { Call = call, Block = block };
    }

    public override void Write(Utf8JsonWriter writer, EthCallParams value, JsonSerializerOptions options)
        => throw new NotSupportedException();
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(EthCallRequest))]
[JsonSerializable(typeof(EthBlockNumberRequest))]
[JsonSerializable(typeof(EthCallObject))]
internal sealed partial class BaselineJsonContext : JsonSerializerContext;
