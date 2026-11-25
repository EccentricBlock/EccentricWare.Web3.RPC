using EccentricWare.Web3.RPC.Buffers;

namespace EccentricWare.Web3.RPC.Ingest;

/// <summary>
/// The step that <see cref="RpcPayloadReader.ReadAsync"/> runs once a stream body is in memory: the parser's walk, and
/// the parser's reaction to an ingest failure. <c>RpcParser</c> implements it (walk-batch-events); tests use a stub.
/// </summary>
/// <remarks>
/// Both members run on the thread that completed the last read, before the result is published, and must not throw on
/// input. An exception from <see cref="Parse"/> is a library bug: the reader releases the state and the awaiting caller
/// receives the exception.
/// </remarks>
internal interface IRpcPayloadParseStep
{
    /// <summary>Parses the payload attached to <paramref name="state"/> and records the outcome on it.</summary>
    /// <param name="state">The state, with its payload attached and no messages yet. The step must not dispose or release it.</param>
    /// <returns>The payload-level outcome; its status becomes <c>RpcParseResult.Status</c> and the state's status.</returns>
    RpcParseError Parse(EnvelopeState state);

    /// <summary>
    /// Reports an ingest failure, before the result is published. The envelope is <c>default</c> for these outcomes
    /// (§7.1). The parser emits events 1001, 1005 and 1006 (§13.4) from here.
    /// </summary>
    /// <param name="context">The parse context.</param>
    /// <param name="error">The failure: an ingest status (1 to 7), the bytes accepted before it, and message index −1.</param>
    void OnIngestFailed(in RpcParseContext context, RpcParseError error);
}
