namespace EccentricWare.Web3.RPC;

/// <summary>
/// The outcome of an asynchronous parse (§7.1): the status, the envelope and the error position. A plain struct, not a
/// record, as §7.1 specifies.
/// </summary>
/// <remarks>
/// <b>Check <see cref="IsSuccess"/> before forwarding, not <see cref="Status"/> alone.</b>
/// <c>default(RpcParseResult)</c> reports <see cref="RpcParseStatus.Success"/> with a <c>default</c> envelope, whose
/// members throw <see cref="ObjectDisposedException"/>; <see cref="IsSuccess"/> is <see langword="false"/> for it.
/// </remarks>
public readonly struct RpcParseResult
{
    internal RpcParseResult(RpcEnvelope envelope, RpcParseError error)
    {
        Envelope = envelope;
        Error = error;
    }

    /// <summary>
    /// <see langword="true"/> only when <see cref="Status"/> is <see cref="RpcParseStatus.Success"/> and
    /// <see cref="Envelope"/> is valid. Use it, or check <see cref="RpcEnvelope.IsValid"/>, before forwarding: a
    /// <c>default</c> result reports <see cref="RpcParseStatus.Success"/> with no envelope. Individual messages can
    /// still fail; check each message's status too (§6.8).
    /// </summary>
    public bool IsSuccess => Status == RpcParseStatus.Success && Envelope.IsValid;

    /// <summary>The payload-level status: always <c>Error.Status</c>.</summary>
    public RpcParseStatus Status => Error.Status;

    /// <summary>The envelope. Valid whenever ingest succeeded, even when <see cref="Status"/> is a failure; <c>default</c> otherwise. Dispose it when valid.</summary>
    public RpcEnvelope Envelope { get; }

    /// <summary>Where the parse failed and why.</summary>
    public RpcParseError Error { get; }

    /// <summary>Splits the result into its parts.</summary>
    /// <param name="status">Receives <see cref="Status"/>.</param>
    /// <param name="envelope">Receives <see cref="Envelope"/>.</param>
    /// <param name="error">Receives <see cref="Error"/>.</param>
    public void Deconstruct(out RpcParseStatus status, out RpcEnvelope envelope, out RpcParseError error)
    {
        status = Status;
        envelope = Envelope;
        error = Error;
    }
}
