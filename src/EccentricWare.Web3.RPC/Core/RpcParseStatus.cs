namespace EccentricWare.Web3.RPC;

/// <summary>
/// The payload-level result of a parse. When the walk finds several faults, it reports the lowest value,
/// so a lower value means higher precedence. Use equality tests: the order carries no other meaning.
/// </summary>
public enum RpcParseStatus : byte
{
    /// <summary>The payload parsed. Individual messages can still carry a failing <see cref="RpcMessageStatus"/>.</summary>
    Success = 0,

    /// <summary>The body is empty.</summary>
    PayloadEmpty = 1,

    /// <summary>The body exceeds <c>MaxPayloadBytes</c>.</summary>
    PayloadTooLarge = 2,

    /// <summary>More bytes arrived than the declared length.</summary>
    PayloadTooLong = 3,

    /// <summary>Fewer bytes arrived than the declared length.</summary>
    PayloadTruncated = 4,

    /// <summary>The read exceeded <c>MaxReadDuration</c> or fell below the minimum data rate.</summary>
    /// <remarks>
    /// The parser stops reading at the deadline and leaves the rest of the body unread, so the host cannot drain it to
    /// reuse the connection. Kestrel, for example, logs that automatic draining of the request body failed, then closes
    /// the connection. To close it yourself, send the error reply, complete the response, then abort the connection (in
    /// ASP.NET Core: <c>await context.Response.CompleteAsync()</c>, then <c>context.Abort()</c>). See
    /// <see cref="Parsing.RpcParser.ParseRequestAsync"/>.
    /// </remarks>
    PayloadTimeout = 5,

    /// <summary>The buffer pool refused a rent because the outstanding-bytes budget is spent.</summary>
    ResourceExhausted = 6,

    /// <summary>
    /// The body stream broke off: it threw an <see cref="System.IO.IOException"/> (for example because the client
    /// aborted), an <see cref="System.IO.InvalidDataException"/> (for example a corrupt gzip or Brotli body), an
    /// <see cref="AggregateException"/> holding only those or cancellations, or an <see cref="OperationCanceledException"/> that neither
    /// the caller nor the deadline caused.
    /// </summary>
    PayloadAborted = 7,

    /// <summary>The payload starts with a UTF-8 byte-order mark and the profile rejects it.</summary>
    BomNotAllowed = 10,

    /// <summary>The payload is not valid UTF-8.</summary>
    InvalidUtf8 = 11,

    /// <summary>The payload is not RFC 8259 JSON.</summary>
    InvalidJson = 12,

    /// <summary>The payload nests deeper than <c>MaxDepth</c>.</summary>
    DepthExceeded = 13,

    /// <summary>The root value is neither an object nor an array.</summary>
    InvalidRoot = 20,

    /// <summary>The root is an empty array.</summary>
    EmptyBatch = 21,

    /// <summary>The batch has more than <c>MaxBatchItems</c> items.</summary>
    BatchTooLarge = 22,

    /// <summary>Bytes other than whitespace follow the root value.</summary>
    TrailingContent = 23,

    /// <summary>A <c>Strict</c> batch contains an item that failed validation.</summary>
    InvalidItem = 30,

    /// <summary>A batch mixes requests or notifications with responses or server notifications.</summary>
    MixedBatch = 31,

    /// <summary>A <c>Strict</c> batch contains two requests with the same <c>id</c>.</summary>
    DuplicateId = 32,
}
