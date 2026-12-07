using System.Diagnostics;
using System.Text;

namespace EccentricWare.Web3.RPC.Writing;

/// <summary>
/// Maps every failing <see cref="RpcParseStatus"/> and <see cref="RpcMessageStatus"/> to a JSON-RPC error code, a
/// message and a suggested HTTP status (§7.4). Codes and HTTP statuses are static because no mapping may change them;
/// <see cref="WithMessages"/> creates a mapping with different messages. Instances are immutable and safe to share
/// across threads.
/// </summary>
/// <remarks>
/// Messages are stored as raw UTF-8. The writers escape them when they write the JSON string.
/// <see cref="RpcMessageStatus.InvalidEscape"/> has two rows in §7.4: in a member name it maps to -32600, and in any
/// string value, the <c>method</c> value included, it maps to -32602. The message-status lookups therefore take a
/// required <c>inMemberName</c> argument, so every caller states the context. To answer a message of a parsed
/// envelope, use the <see cref="GetCode(RpcEnvelope, int)"/> and <see cref="GetMessageUtf8(RpcEnvelope, int)"/>
/// overloads: they read the context from the envelope and give what <see cref="RpcErrorWriter.TryWriteRejection"/>
/// writes.
/// </remarks>
public sealed class RpcErrorMapping
{
    // One slot per enum value up to the largest defined value: RpcParseStatus.DuplicateId (32) and
    // RpcMessageStatus.UnexpectedServerNotification (42).
    private const int ParseSlots = (int)RpcParseStatus.DuplicateId + 1;
    private const int MessageSlots = (int)RpcMessageStatus.UnexpectedServerNotification + 1;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly byte[][] _parseMessages;
    private readonly byte[][] _messageMessages;
    private byte[] _invalidEscapeInMemberNameMessage;

    private RpcErrorMapping()
    {
        _parseMessages = new byte[ParseSlots][];
        _messageMessages = new byte[MessageSlots][];
        for (int i = 0; i < ParseSlots; i++)
        {
            if (TryGetCode((RpcParseStatus)i, out int code))
            {
                _parseMessages[i] = DefaultMessage(code);
            }
        }

        for (int i = 0; i < MessageSlots; i++)
        {
            if (TryGetCode((RpcMessageStatus)i, inMemberName: false, out int code))
            {
                _messageMessages[i] = DefaultMessage(code);
            }
        }

        _invalidEscapeInMemberNameMessage = DefaultMessage((int)RpcErrorCode.InvalidRequest);
    }

    private RpcErrorMapping(RpcErrorMapping source)
    {
        _parseMessages = (byte[][])source._parseMessages.Clone();
        _messageMessages = (byte[][])source._messageMessages.Clone();
        _invalidEscapeInMemberNameMessage = source._invalidEscapeInMemberNameMessage;
    }

    /// <summary>The §7.4 table with its standard messages, such as <c>Invalid Request</c>.</summary>
    public static RpcErrorMapping Default { get; } = new();

    /// <summary>
    /// The message for a valid request in a rejected <c>Strict</c> batch (§6.7, §20 DR2). Write it with
    /// <see cref="RpcErrorCode.InvalidRequest"/>.
    /// </summary>
    public static ReadOnlySpan<byte> BatchRejectedMessageUtf8 => "Batch rejected"u8;

    /// <summary>
    /// The message for a request whose disposition is still <c>Undecided</c> at merge time (§7.4, §11.3). Write it with
    /// <see cref="RpcErrorCode.InternalError"/>.
    /// </summary>
    public static ReadOnlySpan<byte> UndecidedMessageUtf8 => "Request not processed"u8;

    /// <summary>
    /// Creates a mapping that uses the given messages and keeps every other message of this mapping. Codes and HTTP
    /// statuses never change. This instance is unchanged.
    /// </summary>
    /// <param name="parseMessages">Replacement messages by payload status. A repeated status keeps its last message.</param>
    /// <param name="messageMessages">
    /// Replacement messages by message status. A repeated status keeps its last message. A message for
    /// <see cref="RpcMessageStatus.InvalidEscape"/> applies in both contexts.
    /// </param>
    /// <returns>A new mapping.</returns>
    /// <exception cref="ArgumentOutOfRangeException">A key is <c>Success</c> or not a defined value.</exception>
    /// <exception cref="ArgumentNullException">A message is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">A message is not valid UTF-16, for example because it has a lone surrogate.</exception>
    public RpcErrorMapping WithMessages(
        ReadOnlySpan<KeyValuePair<RpcParseStatus, string>> parseMessages,
        ReadOnlySpan<KeyValuePair<RpcMessageStatus, string>> messageMessages)
    {
        RpcErrorMapping result = new(this);
        foreach (KeyValuePair<RpcParseStatus, string> entry in parseMessages)
        {
            if (!TryGetCode(entry.Key, out _))
            {
                throw new ArgumentOutOfRangeException(nameof(parseMessages), entry.Key, "The status must be a defined value other than Success.");
            }

            result._parseMessages[(int)entry.Key] = Encode(entry.Value, nameof(parseMessages));
        }

        foreach (KeyValuePair<RpcMessageStatus, string> entry in messageMessages)
        {
            if (!TryGetCode(entry.Key, inMemberName: false, out _))
            {
                throw new ArgumentOutOfRangeException(nameof(messageMessages), entry.Key, "The status must be a defined value other than Success.");
            }

            byte[] utf8 = Encode(entry.Value, nameof(messageMessages));
            result._messageMessages[(int)entry.Key] = utf8;
            if (entry.Key == RpcMessageStatus.InvalidEscape)
            {
                result._invalidEscapeInMemberNameMessage = utf8;
            }
        }

        return result;
    }

    /// <summary>Returns the JSON-RPC error code for a failing payload status.</summary>
    /// <param name="status">A defined status other than <see cref="RpcParseStatus.Success"/>.</param>
    /// <returns>The code, such as -32700.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="status"/> is <c>Success</c> or not a defined value.</exception>
    public static int GetCode(RpcParseStatus status) =>
        TryGetCode(status, out int code) ? code : throw OutOfRange(nameof(status), status);

    /// <summary>Returns the JSON-RPC error code for a failing message status.</summary>
    /// <param name="status">A defined status other than <see cref="RpcMessageStatus.Success"/>.</param>
    /// <param name="inMemberName">
    /// <see langword="true"/> when the escape is in a member name (-32600); <see langword="false"/> when it is in a string
    /// value, the <c>method</c> value included (-32602). Only <see cref="RpcMessageStatus.InvalidEscape"/> has two
    /// contexts; other statuses ignore the argument, so pass <see langword="false"/> for them.
    /// </param>
    /// <returns>The code, such as -32600.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="status"/> is <c>Success</c> or not a defined value.</exception>
    public static int GetCode(RpcMessageStatus status, bool inMemberName) =>
        TryGetCode(status, inMemberName, out int code) ? code : throw OutOfRange(nameof(status), status);

    /// <summary>Returns the UTF-8 message for a failing payload status, unescaped.</summary>
    /// <param name="status">A defined status other than <see cref="RpcParseStatus.Success"/>.</param>
    /// <returns>The message bytes. They stay valid for the life of the mapping.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="status"/> is <c>Success</c> or not a defined value.</exception>
    public ReadOnlySpan<byte> GetMessageUtf8(RpcParseStatus status) =>
        TryGetCode(status, out _) ? _parseMessages[(int)status] : throw OutOfRange(nameof(status), status);

    /// <summary>Returns the UTF-8 message for a failing message status, unescaped.</summary>
    /// <param name="status">A defined status other than <see cref="RpcMessageStatus.Success"/>.</param>
    /// <param name="inMemberName">For <see cref="RpcMessageStatus.InvalidEscape"/> only; see <see cref="GetCode(RpcMessageStatus, bool)"/>.</param>
    /// <returns>The message bytes. They stay valid for the life of the mapping.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="status"/> is <c>Success</c> or not a defined value.</exception>
    public ReadOnlySpan<byte> GetMessageUtf8(RpcMessageStatus status, bool inMemberName)
    {
        if (!TryGetCode(status, inMemberName, out _))
        {
            throw OutOfRange(nameof(status), status);
        }

        return status == RpcMessageStatus.InvalidEscape && inMemberName
            ? _invalidEscapeInMemberNameMessage
            : _messageMessages[(int)status];
    }

    /// <summary>
    /// Returns the JSON-RPC error code for failed message <paramref name="index"/> of <paramref name="envelope"/>. It
    /// reads the <see cref="RpcMessageStatus.InvalidEscape"/> context from the envelope, so the code is the one
    /// <see cref="RpcErrorWriter.TryWriteRejection"/> writes for that message (§7.4).
    /// </summary>
    /// <param name="envelope">A valid envelope.</param>
    /// <param name="index">From 0 to <see cref="RpcEnvelope.Count"/> - 1, for a message whose status is not <c>Success</c>.</param>
    /// <returns>The code, such as -32600.</returns>
    /// <exception cref="ObjectDisposedException">The envelope is disposed or <c>default</c>, or was disposed during the call.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="index"/> is outside the envelope, or the message's status is <c>Success</c>: a valid message has no
    /// error of its own.
    /// </exception>
    public static int GetCode(RpcEnvelope envelope, int index)
    {
        RpcMessageStatus status = ReadFailedStatus(envelope, index, out bool inMemberName);
        return GetCode(status, inMemberName);
    }

    /// <summary>
    /// Returns the UTF-8 message, unescaped, for failed message <paramref name="index"/> of
    /// <paramref name="envelope"/>, with the <see cref="RpcMessageStatus.InvalidEscape"/> context read from the envelope, as
    /// <see cref="RpcErrorWriter.TryWriteRejection"/> does (§7.4).
    /// </summary>
    /// <param name="envelope">A valid envelope.</param>
    /// <param name="index">From 0 to <see cref="RpcEnvelope.Count"/> - 1, for a message whose status is not <c>Success</c>.</param>
    /// <returns>The message bytes. They stay valid for the life of the mapping.</returns>
    /// <exception cref="ObjectDisposedException">The envelope is disposed or <c>default</c>, or was disposed during the call.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="index"/> is outside the envelope, or the message's status is <c>Success</c>: a valid message has no
    /// error of its own.
    /// </exception>
    public ReadOnlySpan<byte> GetMessageUtf8(RpcEnvelope envelope, int index)
    {
        RpcMessageStatus status = ReadFailedStatus(envelope, index, out bool inMemberName);
        return GetMessageUtf8(status, inMemberName);
    }

    /// <summary>
    /// Returns the suggested HTTP status for a response that carries only this payload-level error: 400 for parse errors
    /// and broken bodies, 413 for payload size, 408 for timeouts, 503 for an exhausted budget, otherwise 200.
    /// </summary>
    /// <param name="status">A defined status other than <see cref="RpcParseStatus.Success"/>.</param>
    /// <returns>The HTTP status code.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="status"/> is <c>Success</c> or not a defined value.</exception>
    public static int GetHttpStatus(RpcParseStatus status) => status switch
    {
        RpcParseStatus.InvalidUtf8 or RpcParseStatus.InvalidJson or RpcParseStatus.DepthExceeded
            or RpcParseStatus.TrailingContent or RpcParseStatus.BomNotAllowed => 400,
        RpcParseStatus.PayloadEmpty or RpcParseStatus.PayloadTruncated or RpcParseStatus.PayloadAborted => 400,
        RpcParseStatus.PayloadTooLarge or RpcParseStatus.PayloadTooLong => 413,
        RpcParseStatus.PayloadTimeout => 408,
        RpcParseStatus.ResourceExhausted => 503,
        RpcParseStatus.InvalidRoot or RpcParseStatus.EmptyBatch or RpcParseStatus.InvalidItem or RpcParseStatus.MixedBatch
            or RpcParseStatus.DuplicateId or RpcParseStatus.BatchTooLarge => 200,
        _ => throw OutOfRange(nameof(status), status),
    };

    /// <summary>Returns the suggested HTTP status for a message-level error. Every message-level row of §7.4 suggests 200.</summary>
    /// <param name="status">A defined status other than <see cref="RpcMessageStatus.Success"/>.</param>
    /// <returns>200.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="status"/> is <c>Success</c> or not a defined value.</exception>
    public static int GetHttpStatus(RpcMessageStatus status) =>
        TryGetCode(status, inMemberName: false, out _) ? 200 : throw OutOfRange(nameof(status), status);

    /// <summary>The code for a failing payload status; <see langword="false"/> for <c>Success</c> or an undefined value.</summary>
    internal static bool TryGetCode(RpcParseStatus status, out int code)
    {
        code = status switch
        {
            RpcParseStatus.InvalidUtf8 or RpcParseStatus.InvalidJson or RpcParseStatus.DepthExceeded
                or RpcParseStatus.TrailingContent or RpcParseStatus.BomNotAllowed => (int)RpcErrorCode.ParseError,
            RpcParseStatus.InvalidRoot or RpcParseStatus.EmptyBatch or RpcParseStatus.InvalidItem
                or RpcParseStatus.MixedBatch or RpcParseStatus.DuplicateId => (int)RpcErrorCode.InvalidRequest,
            RpcParseStatus.PayloadTooLarge or RpcParseStatus.PayloadTooLong or RpcParseStatus.BatchTooLarge
                or RpcParseStatus.PayloadTimeout => (int)RpcErrorCode.LimitExceeded,
            RpcParseStatus.PayloadEmpty or RpcParseStatus.PayloadTruncated
                or RpcParseStatus.PayloadAborted => (int)RpcErrorCode.InvalidRequest,
            RpcParseStatus.ResourceExhausted => (int)RpcErrorCode.InternalError,
            _ => 0,
        };
        return code != 0;
    }

    private static bool TryGetCode(RpcMessageStatus status, bool inMemberName, out int code)
    {
        code = status switch
        {
            RpcMessageStatus.InvalidEscape => inMemberName ? (int)RpcErrorCode.InvalidRequest : (int)RpcErrorCode.InvalidParams,
            RpcMessageStatus.NotAnObject or RpcMessageStatus.DuplicateMember or RpcMessageStatus.FoldedMemberName
                or RpcMessageStatus.UnknownMember or RpcMessageStatus.MissingJsonRpc or RpcMessageStatus.InvalidJsonRpc
                or RpcMessageStatus.InvalidId or RpcMessageStatus.NullId or RpcMessageStatus.IdNotIntegral
                or RpcMessageStatus.MissingMethod or RpcMessageStatus.InvalidMethod or RpcMessageStatus.MethodNotAscii
                or RpcMessageStatus.MethodEscaped or RpcMessageStatus.ForbiddenMember
                or RpcMessageStatus.UnexpectedServerNotification => (int)RpcErrorCode.InvalidRequest,
            RpcMessageStatus.MethodFoldVariant => (int)RpcErrorCode.MethodNotFound,
            RpcMessageStatus.InvalidParamsShape or RpcMessageStatus.TooFewParams or RpcMessageStatus.TooManyParams
                or RpcMessageStatus.DuplicateKey or RpcMessageStatus.FoldVariantKey or RpcMessageStatus.UnknownKey
                or RpcMessageStatus.EscapedValue or RpcMessageStatus.InvalidValue or RpcMessageStatus.InputDataMismatch
                or RpcMessageStatus.NonAsciiKey => (int)RpcErrorCode.InvalidParams,
            RpcMessageStatus.InvalidResponseShape or RpcMessageStatus.InvalidErrorObject => (int)RpcErrorCode.InternalError,
            RpcMessageStatus.KeyTooLong or RpcMessageStatus.TooManyMembers or RpcMessageStatus.IdTooLong
                or RpcMessageStatus.MethodTooLong or RpcMessageStatus.ParamsLimitExceeded
                or RpcMessageStatus.NestedLimitExceeded or RpcMessageStatus.TooManyFields
                or RpcMessageStatus.ArenaExhausted => (int)RpcErrorCode.LimitExceeded,
            _ => 0,
        };
        return code != 0;
    }

    // Each envelope read is generation-checked, and a generation never returns, so a recycle between the two reads
    // makes the second one throw rather than mix two payloads.
    private static RpcMessageStatus ReadFailedStatus(RpcEnvelope envelope, int index, out bool inMemberName)
    {
        RpcMessageStatus status = envelope[index].Status;
        if (status == RpcMessageStatus.Success)
        {
            throw new ArgumentOutOfRangeException(nameof(index), index, "The message succeeded, so it has no error code or message.");
        }

        inMemberName = status == RpcMessageStatus.InvalidEscape && envelope.IsMessageErrorInMemberName(index);
        return status;
    }

    private static byte[] DefaultMessage(int code) => code switch
    {
        (int)RpcErrorCode.ParseError => "Parse error"u8.ToArray(),
        (int)RpcErrorCode.InvalidRequest => "Invalid Request"u8.ToArray(),
        (int)RpcErrorCode.MethodNotFound => "Method not found"u8.ToArray(),
        (int)RpcErrorCode.InvalidParams => "Invalid params"u8.ToArray(),
        (int)RpcErrorCode.InternalError => "Internal error"u8.ToArray(),
        (int)RpcErrorCode.LimitExceeded => "Limit exceeded"u8.ToArray(),
        _ => throw new UnreachableException(),
    };

    private static byte[] Encode(string message, string parameterName)
    {
        ArgumentNullException.ThrowIfNull(message, parameterName);
        return StrictUtf8.GetBytes(message);
    }

    private static ArgumentOutOfRangeException OutOfRange<T>(string parameterName, T status) =>
        new(parameterName, status, "The status must be a defined value other than Success.");
}
