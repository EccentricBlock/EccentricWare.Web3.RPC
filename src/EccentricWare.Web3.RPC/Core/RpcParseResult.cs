namespace EccentricWare.Web3.RPC;

/// <summary>
/// The outcome of an asynchronous parse (§7.1): the status, the envelope and the error position. A plain struct, not a
/// record, as §7.1 specifies.
/// </summary>
/// <remarks>
/// <b>Before forwarding, check <see cref="AllMessagesSucceeded"/>, not <see cref="Status"/> or
/// <see cref="IsPayloadSuccess"/> alone</b> (§6.8, §15.3). <c>default(RpcParseResult)</c> reports
/// <see cref="RpcParseStatus.Success"/> with a <c>default</c> envelope, whose members throw
/// <see cref="ObjectDisposedException"/>; both properties are <see langword="false"/> for it.
/// </remarks>
public readonly struct RpcParseResult
{
    internal RpcParseResult(RpcEnvelope envelope, RpcParseError error)
    {
        Envelope = envelope;
        Error = error;
    }

    /// <summary>
    /// <see langword="true"/> when the payload-level status (<see cref="Status"/>) is <see cref="RpcParseStatus.Success"/>
    /// and <see cref="Envelope"/> is valid. A <c>default</c> result reports <see cref="RpcParseStatus.Success"/> with no
    /// envelope, so it gives <see langword="false"/>.
    /// </summary>
    /// <remarks>
    /// <b>It does not mean every message is valid.</b> A payload-level <see cref="RpcParseStatus.Success"/> can carry
    /// failed messages: a single message in every profile, <c>Strict</c> included, reports its failure on the message
    /// and leaves the payload status at <see cref="RpcParseStatus.Success"/>; and a batch in a profile that isolates
    /// failing items (<c>Compatible</c>, <c>Permissive</c>) keeps its failed items beside the valid ones. Use
    /// <see cref="AllMessagesSucceeded"/> to ask whether everything succeeded, or check each message's
    /// <see cref="RpcMessage.Status"/>.
    /// </remarks>
    public bool IsPayloadSuccess => Status == RpcParseStatus.Success && Envelope.IsValid;

    /// <summary>
    /// <see langword="true"/> only when <see cref="IsPayloadSuccess"/> is <see langword="true"/> and every message in
    /// <see cref="Envelope"/> has <see cref="RpcMessageStatus.Success"/>. Allocates nothing.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This is the first condition for forwarding the payload's bytes as they are (raw). The second is that no message
    /// carries a flag in <see cref="RpcFlagSets.RawForwardingUnsafe"/> for the dialect of the parser options the payload
    /// was parsed with (<c>RawForwardingUnsafe(options.Request.Dialect)</c>); check
    /// <see cref="RpcFlagSets.InspectionIncomplete"/> as well (§15.3). When either fails, forward nothing raw. Reject
    /// every message that carries a <see cref="RpcFlagSets.RawForwardingUnsafe"/> flag: only canonical forwarding makes
    /// it safe, and 0.1.0 has no canonicaliser or forward builder (they arrive in a later version). To drop failed items,
    /// build a new body from the <see cref="RpcMessage.Range"/> slices of the remaining
    /// <see cref="RpcMessageStatus.Success"/> messages, or reject the payload; a slice is raw bytes, so it never makes a
    /// flagged message safe (§20 DR27).
    /// </para>
    /// <para>A failed message exposes no method and no params (§7.1), so nothing about it can be forwarded safely.</para>
    /// </remarks>
    /// <exception cref="ObjectDisposedException">The envelope was disposed while the messages were being read.</exception>
    public bool AllMessagesSucceeded
    {
        get
        {
            if (!IsPayloadSuccess)
            {
                return false;
            }

            RpcEnvelope envelope = Envelope;
            int count = envelope.Count;
            for (int i = 0; i < count; i++)
            {
                if (envelope.GetRef(i).Status != RpcMessageStatus.Success)
                {
                    return false;
                }
            }

            // No parse produces a Success envelope without messages; refuse one rather than call it all good.
            return count != 0;
        }
    }

    /// <summary>The payload-level status: always <c>Error.Status</c>.</summary>
    public RpcParseStatus Status => Error.Status;

    /// <summary>
    /// The envelope. Valid whenever ingest succeeded, even when <see cref="Status"/> is a failure, except for
    /// <see cref="RpcParseStatus.PayloadEmpty"/> and <see cref="RpcParseStatus.ResourceExhausted"/>; <c>default</c>
    /// otherwise. Dispose it when valid.
    /// </summary>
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
