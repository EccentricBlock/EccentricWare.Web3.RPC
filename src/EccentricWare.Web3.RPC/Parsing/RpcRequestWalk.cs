using System.Buffers;
using System.Buffers.Text;
using System.Text;
using System.Text.Unicode;
using EccentricWare.Web3.RPC.Buffers;
using EccentricWare.Web3.RPC.Methods;

namespace EccentricWare.Web3.RPC.Parsing;

/// <summary>What <see cref="RpcRequestWalk.Walk"/> did with the root value.</summary>
internal enum RequestWalkOutcome : byte
{
    /// <summary>The walk ran to a status: a single message, or a payload-level failure.</summary>
    Completed = 0,

    /// <summary>
    /// The root is an array. Batches are not walked yet: the tokeniser still judges the bytes, so malformed input gets
    /// its syntax or trailing-content status; otherwise the state gets <see cref="RpcParseStatus.InvalidRoot"/> with
    /// <c>IsBatch</c> set and no messages, which fails closed.
    /// </summary>
    /// <remarks>shortcut: batch roots are refused, upgrade in walk-batch-events with the batch walk (§6.7).</remarks>
    BatchRootNotSupported = 1,
}

/// <summary>
/// The request walk (§6.1): runs over an <see cref="EnvelopeState"/> that holds a payload and fills in its status,
/// flags, message, error offset and arena data. Never throws on input and allocates nothing on a warm state (G5, §5.7).
/// </summary>
/// <remarks>
/// <para>
/// Order: payload limit, empty body, BOM (§6.5 L602), <c>Utf8.IsValid</c> (I1), then one pass of
/// <see cref="JsonTokenizer"/> (I2), which validates every byte and enforces <c>MaxDepth</c>. Nothing is skipped: every
/// object at every depth goes through a per-depth <see cref="DuplicateKeySet"/> (I5, I7, I8) and the member limit.
/// After the root closes, the bytes after it must be whitespace (I3). Syntax failures (<c>InvalidUtf8</c>,
/// <c>InvalidJson</c>, <c>DepthExceeded</c>) and every other payload-level status leave the envelope with no messages,
/// so no id is exposed (§7.1).
/// </para>
/// <para>
/// Message-level defects are all recorded; the message reports the lowest <see cref="RpcMessageStatus"/> value, ties
/// going to the lowest offset (§6.8). The envelope of a single message stays <see cref="RpcParseStatus.Success"/> in
/// every profile, and the message carries the failure.
/// </para>
/// <para>
/// When <c>params</c> precedes <c>method</c>, the main reader still walks it (depth, duplicates), and once the root has
/// closed a second reader re-reads the params range for the method-dependent step: the <c>MaxParams</c> count now, and
/// extraction from P3 (F31). That reader owns its depth stack, adds the range offset to every offset and the params
/// depth to every depth, and sets <see cref="RpcMessageFlags.DeferredExtraction"/>.
/// </para>
/// </remarks>
internal static class RpcRequestWalk
{
    private const int MemberNone = -1;
    private const int MemberIgnored = -2;
    private const int KeyJsonRpc = 0;
    private const int KeyId = 1;
    private const int KeyMethod = 2;
    private const int KeyParams = 3;
    private const int KeyResult = 4;
    private const int KeyError = 5;

    // Ordinals above follow this order (Appendix B, envelope row).
    private static readonly JsonKeyMatcher EnvelopeKeys = new("jsonrpc", "id", "method", "params", "result", "error");

    private static ReadOnlySpan<byte> Bom => [0xEF, 0xBB, 0xBF];

    /// <summary>Walks the payload attached to <paramref name="state"/> as a request.</summary>
    /// <param name="state">A rented state with its payload attached and nothing else populated.</param>
    /// <param name="options">The request parser options: profile, dialect and limits.</param>
    /// <param name="registry">The method registry used to classify the method.</param>
    /// <param name="outcome">Whether the walk ran or met a batch root it does not handle yet.</param>
    /// <returns>
    /// The payload-level result, also stored in the state's status. A payload-level failure carries its absolute offset
    /// and message index -1. Success carries offset 0 and message index -1; the message's own status may still fail.
    /// </returns>
    internal static RpcParseError Walk(EnvelopeState state, RpcParserOptions options, RpcMethodRegistry registry, out RequestWalkOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(registry);
        outcome = RequestWalkOutcome.Completed;

        RpcParserLimits limits = options.Limits;
        if (!state.TryResolve(new JsonRange(0, state.PayloadLength), out ReadOnlySpan<byte> payload))
        {
            // Unreachable for a state with an attached payload; fail closed rather than read nothing.
            return Fail(state, RpcParseStatus.InvalidJson, 0);
        }

        if (payload.Length > limits.MaxPayloadBytes)
        {
            // Ingest enforces this first (§5.6); the walk repeats it so no caller can bypass the limit.
            return Fail(state, RpcParseStatus.PayloadTooLarge, limits.MaxPayloadBytes);
        }

        int start = payload.StartsWith(Bom) ? Bom.Length : 0;
        ReadOnlySpan<byte> body = payload[start..];
        if (body.IndexOfAnyExcept(JsonTokenizer.Whitespace) < 0)
        {
            // p1-plan §5: an empty, whitespace-only or BOM-only body is PayloadEmpty (1), which outranks
            // BomNotAllowed (10) in every profile (§6.8).
            return Fail(state, RpcParseStatus.PayloadEmpty, 0);
        }

        if (start != 0)
        {
            if (!options.Profile.AllowLeadingBom)
            {
                return Fail(state, RpcParseStatus.BomNotAllowed, 0);
            }

            state.Flags |= RpcEnvelopeFlags.BomStripped;
        }

        if (!Utf8.IsValid(body))
        {
            return Fail(state, RpcParseStatus.InvalidUtf8, start + FirstInvalidUtf8(body));
        }

        RequestWalkScratch scratch = state.WalkScratch ??= new RequestWalkScratch(state.Pool);
        scratch.Prepare(limits.MaxDepth);
        try
        {
            return WalkRoot(state, options, registry, scratch, body, start, out outcome);
        }
        finally
        {
            scratch.Release();
        }
    }

    private static RpcParseError WalkRoot(
        EnvelopeState state,
        RpcParserOptions options,
        RpcMethodRegistry registry,
        RequestWalkScratch scratch,
        ReadOnlySpan<byte> body,
        int start,
        out RequestWalkOutcome outcome)
    {
        outcome = RequestWalkOutcome.Completed;
        int maxDepth = options.Limits.MaxDepth;
        var reader = new JsonTokenizer(body, maxDepth, scratch.MainDepthStack, baseOffset: start);
        if (!reader.Read())
        {
            return SyntaxFailure(state, in reader);
        }

        switch (reader.TokenKind)
        {
            case JsonTokenKind.StartObject:
                break;
            case JsonTokenKind.StartArray:
                // Syntax and trailing bytes are still judged, so malformed batches get their -32700 status (§6.7).
                state.IsBatch = true;
                outcome = RequestWalkOutcome.BatchRootNotSupported;
                int root = reader.TokenStart;
                while (reader.Read())
                {
                }

                if (reader.HasError)
                {
                    return SyntaxFailure(state, in reader);
                }

                int tail = body[reader.BytesConsumed..].IndexOfAnyExcept(JsonTokenizer.Whitespace);
                return tail >= 0
                    ? Fail(state, RpcParseStatus.TrailingContent, start + reader.BytesConsumed + tail)
                    : Fail(state, RpcParseStatus.InvalidRoot, root);
            default:
                // A scalar root: InvalidRoot outranks any trailing content (§6.8), so the rest is not examined.
                return Fail(state, RpcParseStatus.InvalidRoot, reader.TokenStart);
        }

        var walk = new MessageWalk(state, scratch, options, objectDepth: 0, objectStart: reader.TokenStart);
        while (reader.Read())
        {
            walk.OnToken(ref reader);
        }

        if (reader.HasError)
        {
            return SyntaxFailure(state, in reader);
        }

        int consumed = reader.BytesConsumed;
        int trailing = body[consumed..].IndexOfAnyExcept(JsonTokenizer.Whitespace);
        if (trailing >= 0)
        {
            return Fail(state, RpcParseStatus.TrailingContent, start + consumed + trailing);
        }

        if (walk.DeferParams)
        {
            // The main reader has finished; this reader has its own depth stack (tokeniser scratch rule).
            JsonRange range = walk.ParamsRange;
            if (!state.TryResolve(range, out ReadOnlySpan<byte> paramsBytes))
            {
                return Fail(state, RpcParseStatus.InvalidJson, range.Offset);
            }

            var deferred = new JsonTokenizer(paramsBytes, maxDepth, scratch.DeferredDepthStack, baseOffset: range.Offset, depthBias: walk.MemberDepth);
            walk.CountDeferredParams(ref deferred);
            if (deferred.HasError)
            {
                // The main reader accepted these bytes, so this is unreachable; fail closed if it ever happens.
                return SyntaxFailure(state, in deferred);
            }
        }

        RpcMessage message = walk.Finish(registry, out int errorOffset, out bool errorInMemberName);
        int index = state.AddMessage(message);
        if (message.Status != RpcMessageStatus.Success)
        {
            state.SetMessageErrorOffset(index, errorOffset);
            if (errorInMemberName)
            {
                state.SetMessageErrorInMemberName(index);
            }
        }

        state.Status = RpcParseStatus.Success;
        return new RpcParseError(RpcParseStatus.Success, 0, -1);
    }

    private static RpcParseError SyntaxFailure(EnvelopeState state, in JsonTokenizer reader)
    {
        RpcParseStatus status = reader.Error == JsonTokenizerError.DepthExceeded ? RpcParseStatus.DepthExceeded : RpcParseStatus.InvalidJson;
        return Fail(state, status, Math.Max(0, reader.ErrorOffset));
    }

    private static RpcParseError Fail(EnvelopeState state, RpcParseStatus status, int offset)
    {
        state.Status = status;
        return new RpcParseError(status, offset, -1);
    }

    // Called only after Utf8.IsValid failed, so a failing sequence exists.
    private static int FirstInvalidUtf8(ReadOnlySpan<byte> bytes)
    {
        int i = bytes.IndexOfAnyExceptInRange((byte)0x00, (byte)0x7F);
        while (i >= 0 && i < bytes.Length)
        {
            if (Rune.DecodeFromUtf8(bytes[i..], out _, out int consumed) != OperationStatus.Done)
            {
                return i;
            }

            i += consumed;
        }

        return Math.Max(0, i);
    }

    /// <summary>
    /// I13 and §6.6: whether every non-ASCII character in a raw member name, escaped or not, is allowed. Under
    /// <see cref="RpcDialect.Unknown"/> none is; under <see cref="RpcDialect.Geth"/> only <c>ſ</c> (U+017F) and
    /// <c>K</c> (U+212A), the two Go fold variants (F9).
    /// </summary>
    /// <remarks>A malformed escape counts as allowed here; I8 reports it as <c>InvalidEscape</c>.</remarks>
    internal static bool KeyBytesAccepted(ReadOnlySpan<byte> raw, bool acceptGoFoldKeyBytes)
    {
        int i = 0;
        while (i < raw.Length)
        {
            byte b = raw[i];
            if (b == (byte)'\\')
            {
                if (i + 1 < raw.Length && raw[i + 1] == (byte)'u')
                {
                    if (i + 6 > raw.Length || !Utf8Parser.TryParse(raw.Slice(i + 2, 4), out ushort codeUnit, out int used, 'x') || used != 4)
                    {
                        return true;
                    }

                    i += 6;
                    if (codeUnit < 0x80 || (acceptGoFoldKeyBytes && codeUnit is 0x017F or 0x212A))
                    {
                        continue;
                    }

                    return false;
                }

                i += 2;
                continue;
            }

            if (b < 0x80)
            {
                i++;
                continue;
            }

            if (acceptGoFoldKeyBytes)
            {
                if (b == 0xC5 && i + 1 < raw.Length && raw[i + 1] == 0xBF)
                {
                    i += 2;
                    continue;
                }

                if (b == 0xE2 && i + 2 < raw.Length && raw[i + 1] == 0x84 && raw[i + 2] == 0xAA)
                {
                    i += 3;
                    continue;
                }
            }

            return false;
        }

        return true;
    }

    private static bool IsValueStart(JsonTokenKind kind) => kind is >= JsonTokenKind.String and <= JsonTokenKind.StartArray;

    // The token's length in the payload. Strings and names keep their quotes and escapes.
    private static int TokenLength(in JsonTokenizer reader) =>
        reader.TokenKind == JsonTokenKind.String ? reader.ValueSpan.Length + 2 : reader.ValueSpan.Length;

    /// <summary>The state of one message object while the reader is inside it.</summary>
    private struct MessageWalk
    {
        private readonly EnvelopeState _state;
        private readonly RequestWalkScratch _scratch;
        private readonly RpcProfile _profile;
        private readonly RpcParserLimits _limits;
        private readonly bool _acceptGoFoldKeyBytes;
        private readonly int _objectDepth;
        private readonly int _start;
        private int _end;

        private RpcMessageStatus _status;
        private int _errorOffset;
        private bool _errorInMemberName;
        private RpcMessageFlags _flags;

        private bool _hasJsonRpc;
        private bool _hasId;
        private bool _hasMethod;
        private bool _hasParams;
        private JsonRange _idRange;
        private RpcIdKind _idKind;
        private JsonRange _methodRange;
        private bool _methodLookup;
        private JsonRange _paramsRange;
        private RpcParamsShape _paramsShape;
        private bool _deferParams;

        // The envelope member whose value is being read.
        private int _member;
        private int _valueStart;
        private JsonTokenKind _valueKind;
        private bool _countParams;
        private int _paramsCount;
        private bool _paramsLimitHit;

        public MessageWalk(EnvelopeState state, RequestWalkScratch scratch, RpcParserOptions options, int objectDepth, int objectStart)
        {
            _state = state;
            _scratch = scratch;
            _profile = options.Profile;
            _limits = options.Limits;
            _acceptGoFoldKeyBytes = RpcDialectInfo.For(options.Dialect).AcceptsGoFoldKeyBytes;
            _objectDepth = objectDepth;
            _start = objectStart;
            _end = objectStart;
            _member = MemberNone;
            scratch.BeginObject(objectDepth);
        }

        /// <summary>The depth of the message's member names and values.</summary>
        public readonly int MemberDepth => _objectDepth + 1;

        /// <summary>Whether <c>params</c> came before <c>method</c> and needs the second reader.</summary>
        public readonly bool DeferParams => _deferParams;

        /// <summary>The first <c>params</c> value's range.</summary>
        public readonly JsonRange ParamsRange => _paramsRange;

        public void OnToken(ref JsonTokenizer reader)
        {
            JsonTokenKind kind = reader.TokenKind;
            int depth = reader.CurrentDepth;
            int memberDepth = _objectDepth + 1;
            switch (kind)
            {
                case JsonTokenKind.PropertyName:
                    if (depth == memberDepth)
                    {
                        OnEnvelopeKey(reader.ValueSpan, reader.TokenStart);
                    }
                    else
                    {
                        OnNestedKey(reader.ValueSpan, reader.TokenStart, depth - 1);
                    }

                    return;

                case JsonTokenKind.StartObject:
                case JsonTokenKind.StartArray:
                    if (depth == memberDepth)
                    {
                        BeginValue(kind, reader.TokenStart);
                    }
                    else
                    {
                        CountInlineElement(depth, reader.TokenStart);
                    }

                    if (kind == JsonTokenKind.StartObject)
                    {
                        _scratch.BeginObject(depth);
                    }

                    return;

                case JsonTokenKind.EndObject:
                case JsonTokenKind.EndArray:
                    if (kind == JsonTokenKind.EndObject)
                    {
                        _scratch.EndObject(depth);
                    }

                    if (depth == memberDepth)
                    {
                        EndValue(ref reader, reader.TokenStart + 1);
                    }
                    else if (depth == _objectDepth)
                    {
                        _end = reader.TokenStart + 1;
                    }

                    return;

                default:
                    if (depth == memberDepth)
                    {
                        BeginValue(kind, reader.TokenStart);
                        EndValue(ref reader, reader.TokenStart + TokenLength(in reader));
                    }
                    else
                    {
                        CountInlineElement(depth, reader.TokenStart);
                    }

                    return;
            }
        }

        /// <summary>Re-reads <c>params</c> with a sub-range reader once <c>method</c> is known (F31).</summary>
        public void CountDeferredParams(ref JsonTokenizer reader)
        {
            _flags |= RpcMessageFlags.DeferredExtraction;
            if (!reader.Read() || reader.TokenKind != JsonTokenKind.StartArray || reader.CurrentDepth != MemberDepth)
            {
                return;
            }

            // Absolute depth: without the depth bias, elements would sit one level too shallow and match nothing.
            int elementDepth = _objectDepth + 2;
            _paramsCount = 0;
            _paramsLimitHit = false;
            while (!_paramsLimitHit && reader.Read())
            {
                if (IsValueStart(reader.TokenKind) && reader.CurrentDepth == elementDepth)
                {
                    CountElement(reader.TokenStart);
                }
            }
        }

        /// <summary>Applies the whole-message rules and builds the message.</summary>
        public RpcMessage Finish(RpcMethodRegistry registry, out int errorOffset, out bool errorInMemberName)
        {
            if (!_hasMethod)
            {
                Record(RpcMessageStatus.MissingMethod, _start);
            }

            if (!_hasJsonRpc)
            {
                if (_profile.AllowMissingJsonRpc)
                {
                    _flags |= RpcMessageFlags.JsonRpcMissing;
                }
                else
                {
                    Record(RpcMessageStatus.MissingJsonRpc, _start);
                }
            }

            // §8.3 L846-848 and p1-plan §5 item 12: a miss is Unlisted with OpaqueParams.
            RpcMethodMatch match = RpcMethodMatch.Unmatched;
            if (_methodLookup
                && _state.TryResolve(_methodRange, out ReadOnlySpan<byte> name)
                && registry.TryLookup(name, out RpcMethodMatch found))
            {
                match = found;
            }

            _flags |= match.MessageFlags;

            // p1-plan §5 item 2: only a valid id-less request is a Notification; failures are Invalid, and writers
            // answer them with the exposed id or null.
            RpcMessageKind kind = _status != RpcMessageStatus.Success
                ? RpcMessageKind.Invalid
                : _hasId ? RpcMessageKind.Request : RpcMessageKind.Notification;
            if (kind == RpcMessageKind.Notification)
            {
                // §20 Q8: allowed and flagged in every profile. A failing message is not one, and an id past the
                // member limit was never read, so the flag follows Kind.
                _flags |= RpcMessageFlags.Notification;
            }

            errorOffset = _errorOffset;
            errorInMemberName = _errorInMemberName && _status == RpcMessageStatus.InvalidEscape;
            return new RpcMessage(
                range: new JsonRange(_start, _end - _start),
                methodRange: _methodRange,
                valueRange: _hasParams ? _paramsRange : default,
                idRange: _idRange,
                fieldPresence: 0,
                flags: _flags,
                fieldStart: _state.FieldCount,
                errorCode: 0,
                methodFlags: match.MethodFlags,
                methodId: match.Id,
                fieldCount: 0,
                kind: kind,
                idKind: _idKind,
                valueKind: _hasParams ? RpcValueKind.Params : RpcValueKind.None,
                paramsShape: _hasParams ? _paramsShape : RpcParamsShape.Absent,
                intent: match.Intent,
                cost: match.Cost,
                riskLevel: match.RiskLevel,
                status: _status);
        }

        // §6.8: the lowest status value wins; among equal values, the earliest offset.
        private void Record(RpcMessageStatus status, int offset, bool inMemberName = false)
        {
            if (_status == RpcMessageStatus.Success || status < _status || (status == _status && offset < _errorOffset))
            {
                _status = status;
                _errorOffset = offset;
                _errorInMemberName = inMemberName;
            }
        }

        private void OnEnvelopeKey(ReadOnlySpan<byte> raw, int offset)
        {
            _member = MemberIgnored;
            ref bool overflow = ref _scratch.Overflow(_objectDepth);
            if (overflow)
            {
                return;
            }

            if (_scratch.CountMember(_objectDepth) > _limits.MaxMembersPerObject)
            {
                // Members past the limit are not interpreted, so a late id or method cannot be exposed (§6.2 bounds the work).
                overflow = true;
                Record(RpcMessageStatus.TooManyMembers, offset);
                return;
            }

            if (AddKey(raw, offset, _objectDepth) == DuplicateKeyKind.Exact)
            {
                Record(RpcMessageStatus.DuplicateMember, offset);
            }

            // A fold-only pair is either a fold of a known name (I6 below) or two unknown names, which geth ignores
            // because it matches envelope keys exactly (F10).
            if (!KeyBytesAccepted(raw, _acceptGoFoldKeyBytes))
            {
                Record(RpcMessageStatus.NonAsciiKey, offset);
            }

            switch (EnvelopeKeys.Match(raw, _scratch.KeyScratch, out int ordinal))
            {
                case JsonKeyMatchKind.Exact:
                    if (ordinal is KeyResult or KeyError)
                    {
                        // I12: geth would treat method + id + result as a call (F10).
                        Record(RpcMessageStatus.ForbiddenMember, offset);
                        return;
                    }

                    _member = ordinal;
                    return;
                case JsonKeyMatchKind.FoldOnly:
                    // I6, every profile and dialect.
                    Record(RpcMessageStatus.FoldedMemberName, offset);
                    return;
                case JsonKeyMatchKind.InvalidEscape:
                    Record(RpcMessageStatus.InvalidEscape, offset, inMemberName: true);
                    return;
                default:
                    if (_profile.AllowUnknownEnvelopeMembers)
                    {
                        _flags |= RpcMessageFlags.UnknownMembers;
                    }
                    else
                    {
                        Record(RpcMessageStatus.UnknownMember, offset);
                    }

                    return;
            }
        }

        // Any object below the envelope. In P1 every such object is opaque (no extraction yet).
        private void OnNestedKey(ReadOnlySpan<byte> raw, int offset, int objectDepth)
        {
            ref bool overflow = ref _scratch.Overflow(objectDepth);
            if (overflow)
            {
                return;
            }

            if (_scratch.CountMember(objectDepth) > _limits.MaxMembersPerObject)
            {
                overflow = true;
                Record(RpcMessageStatus.TooManyMembers, offset);
                return;
            }

            switch (AddKey(raw, offset, objectDepth))
            {
                case DuplicateKeyKind.Exact:
                    Record(RpcMessageStatus.DuplicateKey, offset);
                    break;
                case DuplicateKeyKind.FoldOnly:
                    // §6.1 and p1-plan §4: flagged in every profile; Strict also rejects it as DuplicateKey.
                    _flags |= RpcMessageFlags.OpaqueFoldDuplicate;
                    if (!_profile.AllowOpaqueFoldDuplicates)
                    {
                        Record(RpcMessageStatus.DuplicateKey, offset);
                    }

                    break;
            }
        }

        // Every key goes through the duplicate set, over-long ones included, so its escapes are validated (I8).
        private DuplicateKeyKind AddKey(ReadOnlySpan<byte> raw, int offset, int objectDepth)
        {
            if (raw.Length > _limits.MaxKeyBytes)
            {
                Record(RpcMessageStatus.KeyTooLong, offset);
            }

            switch (_scratch.SetAt(objectDepth).Add(raw, out DuplicateKeyKind duplicate))
            {
                case DuplicateKeySetStatus.InvalidEscape:
                    Record(RpcMessageStatus.InvalidEscape, offset, inMemberName: true);
                    return DuplicateKeyKind.None;
                case DuplicateKeySetStatus.BudgetExhausted:
                    Record(RpcMessageStatus.ArenaExhausted, offset);
                    return DuplicateKeyKind.None;
                default:
                    return duplicate;
            }
        }

        private void BeginValue(JsonTokenKind kind, int offset)
        {
            _valueStart = offset;
            _valueKind = kind;
            if (_member == KeyParams && kind == JsonTokenKind.StartArray)
            {
                if (_hasMethod)
                {
                    _countParams = true;
                    _paramsCount = 0;
                    _paramsLimitHit = false;
                }
                else if (!_hasParams)
                {
                    _deferParams = true;
                }
            }
        }

        private void EndValue(ref JsonTokenizer reader, int end)
        {
            var range = new JsonRange(_valueStart, end - _valueStart);
            switch (_member)
            {
                case KeyJsonRpc:
                    OnJsonRpc(ref reader, range);
                    break;
                case KeyId:
                    OnId(ref reader, range);
                    break;
                case KeyMethod:
                    OnMethod(ref reader, range);
                    break;
                case KeyParams:
                    OnParams(range);
                    break;
            }

            _member = MemberNone;
            _countParams = false;
        }

        private void CountInlineElement(int depth, int offset)
        {
            if (_countParams && depth == _objectDepth + 2)
            {
                CountElement(offset);
            }
        }

        private void CountElement(int offset)
        {
            _paramsCount++;
            if (_paramsCount > _limits.MaxParams && !_paramsLimitHit)
            {
                _paramsLimitHit = true;
                Record(RpcMessageStatus.ParamsLimitExceeded, offset);
            }
        }

        // ValueSpan and ValueIsEscaped are read only for scalars, whose EndValue runs on the value token itself.
        private void OnJsonRpc(ref JsonTokenizer reader, JsonRange range)
        {
            _hasJsonRpc = true;
            bool standard = false;
            if (_valueKind == JsonTokenKind.String)
            {
                ReadOnlySpan<byte> raw = reader.ValueSpan;
                if (!reader.ValueIsEscaped)
                {
                    standard = raw.SequenceEqual("2.0"u8);
                }
                else if (ValidateEscapes(raw, range.Offset))
                {
                    // "2.0" escaped is at most 18 bytes; anything longer cannot equal it.
                    Span<byte> scratch = _scratch.KeyScratch;
                    standard = raw.Length <= scratch.Length
                        && JsonUnescaper.Unescape(raw, scratch, out int written) == JsonUnescapeStatus.Success
                        && scratch[..written].SequenceEqual("2.0"u8);
                }
            }

            if (!standard)
            {
                if (_profile.AllowNonStandardJsonRpc)
                {
                    _flags |= RpcMessageFlags.JsonRpcInvalid;
                }
                else
                {
                    Record(RpcMessageStatus.InvalidJsonRpc, range.Offset);
                }
            }
        }

        private void OnId(ref JsonTokenizer reader, JsonRange range)
        {
            bool first = !_hasId;
            _hasId = true;
            RpcIdKind kind = RpcIdKind.None;
            bool valid = true;
            switch (_valueKind)
            {
                case JsonTokenKind.String:
                    kind = RpcIdKind.String;
                    if (reader.ValueIsEscaped)
                    {
                        // Ids are interpreted (unescaped for batch duplicate checks), so I8 applies.
                        valid = ValidateEscapes(reader.ValueSpan, range.Offset);
                    }

                    break;
                case JsonTokenKind.Number:
                    ReadOnlySpan<byte> token = reader.ValueSpan;
                    if (token.IndexOfAny((byte)'.', (byte)'e', (byte)'E') >= 0)
                    {
                        kind = RpcIdKind.Number;
                        if (_profile.AllowNonIntegralId)
                        {
                            _flags |= RpcMessageFlags.IdNotIntegral;
                        }
                        else
                        {
                            Record(RpcMessageStatus.IdNotIntegral, range.Offset);
                            valid = false;
                        }
                    }
                    else
                    {
                        // §7.3: Integer only when it fits in long; larger integers (2^64) are Number, echoed as they are.
                        kind = Utf8Parser.TryParse(token, out long _, out int consumed) && consumed == token.Length
                            ? RpcIdKind.Integer
                            : RpcIdKind.Number;
                    }

                    break;
                case JsonTokenKind.Null:
                    kind = RpcIdKind.Null;
                    if (_profile.AllowNullId)
                    {
                        _flags |= RpcMessageFlags.IdNull;
                    }
                    else
                    {
                        Record(RpcMessageStatus.NullId, range.Offset);
                        valid = false;
                    }

                    break;
                default:
                    // I9: objects, arrays and booleans are not ids.
                    Record(RpcMessageStatus.InvalidId, range.Offset);
                    valid = false;
                    break;
            }

            if (range.Length > _limits.MaxIdBytes)
            {
                Record(RpcMessageStatus.IdTooLong, range.Offset);
                valid = false;
            }

            if (first)
            {
                // §7.1: exposed only when its own token is valid.
                _idKind = kind;
                _idRange = valid ? range : default;
            }
            else
            {
                // A second id is DuplicateMember; geth would take the last one (F10), so neither is echoed.
                _idRange = default;
            }
        }

        private void OnMethod(ref JsonTokenizer reader, JsonRange range)
        {
            bool first = !_hasMethod;
            _hasMethod = true;
            if (_valueKind != JsonTokenKind.String)
            {
                // I9. A later valid duplicate cannot rescue it: the message is DuplicateMember (F10).
                Record(RpcMessageStatus.InvalidMethod, range.Offset);
                _methodLookup = false;
                return;
            }

            ReadOnlySpan<byte> raw = reader.ValueSpan;
            var nameRange = new JsonRange(range.Offset + 1, raw.Length);
            ReadOnlySpan<byte> name = raw;
            bool decoded = true;
            if (reader.ValueIsEscaped)
            {
                // §6.5 L606 and D1: the name is matched after unescaping, from the arena.
                if (_profile.AllowEscapedMethod)
                {
                    _flags |= RpcMessageFlags.MethodEscaped;
                }
                else
                {
                    Record(RpcMessageStatus.MethodEscaped, range.Offset);
                }

                decoded = TryUnescapeMethod(raw, range.Offset, out nameRange, out name);
            }

            bool lookup = false;
            if (decoded)
            {
                if (name.IsEmpty)
                {
                    // I9 as amended (§20 Q9): geth rejects an empty method, so it is InvalidMethod in every profile.
                    // Checked on the decoded name, so an escaped form that decodes to nothing counts too.
                    Record(RpcMessageStatus.InvalidMethod, range.Offset);
                }

                bool fits = name.Length <= _limits.MaxMethodBytes;
                if (!fits)
                {
                    Record(RpcMessageStatus.MethodTooLong, range.Offset);
                }

                // §6.3: bytes outside 0x21 to 0x7E never match a registry name.
                bool printable = name.IndexOfAnyExceptInRange((byte)0x21, (byte)0x7E) < 0;
                if (!printable)
                {
                    if (_profile.AllowNonAsciiMethod)
                    {
                        _flags |= RpcMessageFlags.MethodNotAscii;
                    }
                    else
                    {
                        Record(RpcMessageStatus.MethodNotAscii, range.Offset);
                    }
                }

                lookup = fits && printable && !name.IsEmpty;
            }

            if (first)
            {
                _methodRange = decoded ? nameRange : default;
                _methodLookup = lookup;
            }
            else
            {
                _methodLookup = false;
            }
        }

        private bool TryUnescapeMethod(ReadOnlySpan<byte> raw, int offset, out JsonRange range, out ReadOnlySpan<byte> name)
        {
            range = default;
            name = default;
            if (raw.Length > 6L * _limits.MaxMethodBytes)
            {
                // Each escape decodes to at least one byte per 6, so the name is too long without decoding it.
                ValidateEscapes(raw, offset);
                Record(RpcMessageStatus.MethodTooLong, offset);
                return false;
            }

            RpcArena arena = _state.Arena;
            if (arena.TryReserve(raw.Length, out Span<byte> destination) != RpcMessageStatus.Success)
            {
                ValidateEscapes(raw, offset);
                Record(RpcMessageStatus.ArenaExhausted, offset);
                return false;
            }

            if (JsonUnescaper.Unescape(raw, destination, out int written) != JsonUnescapeStatus.Success)
            {
                arena.Commit(0);
                Record(RpcMessageStatus.InvalidEscape, offset);
                return false;
            }

            range = arena.Commit(written);
            name = destination[..written];
            return true;
        }

        private void OnParams(JsonRange range)
        {
            bool first = !_hasParams;
            _hasParams = true;
            RpcParamsShape shape = _valueKind switch
            {
                JsonTokenKind.StartArray => RpcParamsShape.Array,
                JsonTokenKind.StartObject => RpcParamsShape.Object,
                JsonTokenKind.Null => RpcParamsShape.Null,
                _ => RpcParamsShape.Scalar,
            };

            if (shape == RpcParamsShape.Null)
            {
                if (_profile.AllowNullParams)
                {
                    _flags |= RpcMessageFlags.ParamsNull;
                }
                else
                {
                    Record(RpcMessageStatus.InvalidParamsShape, range.Offset);
                }
            }
            else if (shape == RpcParamsShape.Scalar)
            {
                if (_profile.AllowScalarParams)
                {
                    _flags |= RpcMessageFlags.ParamsScalar;
                }
                else
                {
                    Record(RpcMessageStatus.InvalidParamsShape, range.Offset);
                }
            }

            if (first)
            {
                _paramsShape = shape;
                _paramsRange = range;
            }
        }

        private bool ValidateEscapes(ReadOnlySpan<byte> raw, int offset)
        {
            if (JsonUnescaper.Validate(raw) == JsonUnescapeStatus.Success)
            {
                return true;
            }

            Record(RpcMessageStatus.InvalidEscape, offset);
            return false;
        }
    }
}
