using EccentricWare.Web3.RPC.Buffers;
using EccentricWare.Web3.RPC.Ingest;
using EccentricWare.Web3.RPC.Parsing;

namespace EccentricWare.Web3.RPC.Tests.Ingest;

/// <summary>Options and bodies for the ingest tests.</summary>
internal static class IngestTestKit
{
    public static readonly RpcParseContext Context = new(RpcProtocol.Evm, RpcTransportKind.Http, ExchangeId: 9, ConnectionId: 3);

    /// <summary>How long a test waits for a read before it fails as hung.</summary>
    public static readonly TimeSpan HangTimeout = TimeSpan.FromSeconds(30);

    public static RpcOptions NewOptions(
        RpcBufferPool pool,
        int maxPayloadBytes = 4 << 20,
        RpcIngestOptions? ingest = null,
        TimeProvider? time = null,
        int responseMaxPayloadBytes = 32 << 20)
    {
        RpcParserOptions request = RpcParserOptions.Default with { Limits = RpcParserLimits.Default with { MaxPayloadBytes = maxPayloadBytes } };
        RpcParserOptions response = RpcParserOptions.ResponseDefault with { Limits = RpcParserLimits.ResponseDefault with { MaxPayloadBytes = responseMaxPayloadBytes } };
        bool built = new RpcOptions.Builder()
            .UsePool(pool)
            .UseRequest(request)
            .UseResponse(response)
            .UseIngest(ingest ?? RpcIngestOptions.Default)
            .UseTimeProvider(time ?? TimeProvider.System)
            .TryBuild(out RpcOptions? options, out IReadOnlyList<string> errors);
        return built ? options! : throw new InvalidOperationException(string.Join(" ", errors));
    }

    /// <summary>A body of <paramref name="length"/> bytes that differ from their neighbours and are never zero.</summary>
    public static byte[] Body(int length)
    {
        byte[] body = new byte[length];
        for (int i = 0; i < length; i++)
        {
            body[i] = (byte)((i % 251) + 1);
        }

        return body;
    }

    public static ValueTask<RpcParseResult> Read(Stream body, long? declaredLength, RpcOptions options, IRpcPayloadParseStep step, CancellationToken cancellationToken = default) =>
        RpcPayloadReader.ReadAsync(body, declaredLength, options, RpcDirection.ClientToServer, Context, step, cancellationToken);

    /// <summary>Awaits a read, failing the test if it hangs.</summary>
    public static async Task<RpcParseResult> Complete(ValueTask<RpcParseResult> read) =>
        await read.AsTask().WaitAsync(HangTimeout).ConfigureAwait(false);

    public static byte[] PayloadOf(RpcEnvelope envelope) => envelope.Slice(new JsonRange(0, envelope.PayloadLength)).ToArray();
}

/// <summary>Stands in for the parser walk, so ingest is tested on its own.</summary>
internal sealed class StubParseStep : IRpcPayloadParseStep
{
    private int _parseCount;
    private int _failureCount;

    public RpcParseStatus ParseStatus { get; set; } = RpcParseStatus.Success;

    public Exception? ParseFailure { get; set; }

    public bool CapturePayload { get; set; }

    public byte[]? LastPayload { get; private set; }

    public int ParseCount => Volatile.Read(ref _parseCount);

    public int FailureCount => Volatile.Read(ref _failureCount);

    public RpcParseError LastFailure { get; private set; }

    public RpcParseContext LastFailureContext { get; private set; }

    public RpcParseError Parse(EnvelopeState state)
    {
        Interlocked.Increment(ref _parseCount);
        if (ParseFailure is not null)
        {
            throw ParseFailure;
        }

        if (CapturePayload)
        {
            _ = state.TryResolve(new JsonRange(0, state.PayloadLength), out ReadOnlySpan<byte> bytes);
            LastPayload = bytes.ToArray();
        }

        return new RpcParseError(ParseStatus, 0, -1);
    }

    public void OnIngestFailed(in RpcParseContext context, RpcParseError error)
    {
        Interlocked.Increment(ref _failureCount);
        LastFailure = error;
        LastFailureContext = context;
    }
}
