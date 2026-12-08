using System.Buffers.Text;
using EccentricWare.Web3.RPC.Buffers;
using EccentricWare.Web3.RPC.Methods;

namespace EccentricWare.Web3.RPC.Parsing;

/// <summary>
/// The state of one message object while the request walk's reader is inside it (§6.1): the envelope members, every
/// nested key's duplicate check and member limit, and the message's lowest status (§6.8). <see cref="RpcRequestWalk"/>
/// feeds it each token and then calls <see cref="Finish"/>.
/// </summary>
internal struct MessageWalk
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

    private readonly EnvelopeState _state;
    private readonly RequestWalkScratch _scratch;
    private readonly RpcProfile _profile;
    private readonly RpcParserLimits _limits;
    private readonly bool _acceptGoFoldKeyBytes;
    private readonly bool _positionalOnly;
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
    private int _responseMemberOffset;
    private bool _budgetRefused;

    public MessageWalk(EnvelopeState state, RequestWalkScratch scratch, RpcParserOptions options, int objectDepth, int objectStart)
    {
        _state = state;
        _scratch = scratch;
        _profile = options.Profile;
        _limits = options.Limits;
        _acceptGoFoldKeyBytes = RpcDialectInfo.For(options.Dialect).AcceptsGoFoldKeyBytes;

        // F11: geth's params are positional only. Solana is a placeholder until its methods land.
        _positionalOnly = state.Protocol == RpcProtocol.Evm;
        _objectDepth = objectDepth;
        _start = objectStart;
        _end = objectStart;
        _member = MemberNone;
        _responseMemberOffset = -1;
        scratch.BeginObject(objectDepth);
    }

    /// <summary>The depth of the message's member names and values.</summary>
    public readonly int MemberDepth => _objectDepth + 1;

    /// <summary>Whether <c>params</c> came before <c>method</c> and needs the second reader.</summary>
    public readonly bool DeferParams => _deferParams;

    /// <summary>The first <c>params</c> value's range.</summary>
    public readonly JsonRange ParamsRange => _paramsRange;

    /// <summary>The offset of the first <c>result</c> or <c>error</c> member name (I12), or -1 when there is none.</summary>
    public readonly int ResponseMemberOffset => _responseMemberOffset;

    /// <summary>Whether the object has a <c>method</c> member, whatever its value; with no <c>result</c> or <c>error</c>, the I10 request shape.</summary>
    public readonly bool HasMethodMember => _hasMethod;

    /// <summary>Whether this message's walk was refused memory, whatever status it reports.</summary>
    public readonly bool BudgetRefused => _budgetRefused;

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
        CheckRequiredMembers();
        bool failed = _status != RpcMessageStatus.Success;
        RpcMethodMatch match = Classify(registry, failed);
        _flags |= match.MessageFlags;

        // Only a valid id-less request is a Notification, which never gets a reply (§6.7); failures are Invalid,
        // and writers answer them with the exposed id or null (§6.7).
        RpcMessageKind kind = failed
            ? RpcMessageKind.Invalid
            : _hasId ? RpcMessageKind.Request : RpcMessageKind.Notification;
        if (kind == RpcMessageKind.Notification)
        {
            // §20 DR8: allowed and flagged in every profile. A failing message is not one, and an id past the
            // member limit was never read, so the flag follows Kind.
            _flags |= RpcMessageFlags.Notification;
        }

        errorOffset = _errorOffset;
        errorInMemberName = _errorInMemberName && _status == RpcMessageStatus.InvalidEscape;

        // Fail closed: a failed message exposes no method and no params, only its id (§7.1). The recorded method or
        // params may be a decoy: a duplicate member, a fold variant, or a member after the member limit can make a
        // node run something else (F10). Its classification is the constant unmatched one (Unlisted, never a
        // descriptor's), and it owns no fields.
        bool exposeParams = !failed && _hasParams;
        return new RpcMessage(
            range: new JsonRange(_start, _end - _start),
            methodRange: failed ? default : _methodRange,
            valueRange: exposeParams ? _paramsRange : default,
            idRange: _idRange,
            fieldPresence: 0,
            flags: _flags,
            fieldStart: failed ? 0 : _state.FieldCount,
            errorCode: 0,
            methodFlags: match.MethodFlags,
            methodId: match.Id,
            fieldCount: 0,
            kind: kind,
            idKind: _idKind,
            valueKind: exposeParams ? RpcValueKind.Params : RpcValueKind.None,
            paramsShape: exposeParams ? _paramsShape : RpcParamsShape.Absent,
            intent: match.Intent,
            cost: match.Cost,
            riskLevel: match.RiskLevel,
            status: _status);
    }

    private void CheckRequiredMembers()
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
    }

    // §8.3, row (none): a miss is Unlisted, and OpaqueParams because no schema checks its params. A failed message is
    // never looked up, so it gets the same unmatched classification (§20 DR17).
    private readonly RpcMethodMatch Classify(RpcMethodRegistry registry, bool failed) =>
        !failed
            && _methodLookup
            && _state.TryResolve(_methodRange, out ReadOnlySpan<byte> name)
            && registry.TryLookup(name, out RpcMethodMatch found)
            ? found
            : RpcMethodMatch.Unmatched;

    // §6.8: the lowest status value wins; among equal values, the earliest offset.
    private void Record(RpcMessageStatus status, int offset, bool inMemberName = false)
    {
        if (StatusRank.Outranks(status, _status) || (status == _status && offset < _errorOffset))
        {
            _status = status;
            _errorOffset = offset;
            _errorInMemberName = inMemberName;
        }
    }

    // ArenaExhausted, also kept apart from the status so a lower status cannot hide the refusal from event 1006.
    private void RecordRefusal(int offset)
    {
        _budgetRefused = true;
        _state.RecordBudgetRefusal();
        Record(RpcMessageStatus.ArenaExhausted, offset);
    }

    // Counts a member of the object at objectDepth. False once the object has passed MaxMembersPerObject: members past
    // the limit are not interpreted, so a late id or method cannot be exposed (§6.2 bounds the work).
    private bool CountMember(int objectDepth, int offset)
    {
        ref bool overflow = ref _scratch.Overflow(objectDepth);
        if (overflow)
        {
            return false;
        }

        if (_scratch.CountMember(objectDepth) > _limits.MaxMembersPerObject)
        {
            overflow = true;
            Record(RpcMessageStatus.TooManyMembers, offset);
            return false;
        }

        return true;
    }

    private void OnEnvelopeKey(ReadOnlySpan<byte> raw, int offset)
    {
        _member = MemberIgnored;
        if (!CountMember(_objectDepth, offset))
        {
            return;
        }

        if (AddKey(raw, offset, _objectDepth) == DuplicateKeyKind.Exact)
        {
            Record(RpcMessageStatus.DuplicateMember, offset);
        }

        // A fold-only pair is either a fold of a known name (I6 below) or two unknown names, which geth ignores
        // because it matches envelope keys exactly (F10).
        if (!GoFold.KeyBytesAccepted(raw, _acceptGoFoldKeyBytes))
        {
            Record(RpcMessageStatus.NonAsciiKey, offset);
        }

        _member = MatchEnvelopeKey(raw, offset);
    }

    // The envelope member a key names, or MemberIgnored for any key whose value the walk does not read.
    private int MatchEnvelopeKey(ReadOnlySpan<byte> raw, int offset)
    {
        switch (EnvelopeKeys.Match(raw, _scratch.KeyScratch, out int ordinal))
        {
            case JsonKeyMatchKind.Exact:
                if (ordinal is KeyResult or KeyError)
                {
                    // I12: geth would treat method + id + result as a call (F10). A batch also records I10 from it.
                    Record(RpcMessageStatus.ForbiddenMember, offset);
                    if (_responseMemberOffset < 0)
                    {
                        _responseMemberOffset = offset;
                    }

                    return MemberIgnored;
                }

                return ordinal;
            case JsonKeyMatchKind.FoldOnly:
                // I6, every profile and dialect.
                Record(RpcMessageStatus.FoldedMemberName, offset);
                return MemberIgnored;
            case JsonKeyMatchKind.InvalidEscape:
                Record(RpcMessageStatus.InvalidEscape, offset, inMemberName: true);
                return MemberIgnored;
            default:
                if (_profile.AllowUnknownEnvelopeMembers)
                {
                    _flags |= RpcMessageFlags.UnknownMembers;
                }
                else
                {
                    Record(RpcMessageStatus.UnknownMember, offset);
                }

                return MemberIgnored;
        }
    }

    // Any object below the envelope. In P1 every such object is opaque (no extraction yet).
    private void OnNestedKey(ReadOnlySpan<byte> raw, int offset, int objectDepth)
    {
        if (!CountMember(objectDepth, offset))
        {
            return;
        }

        switch (AddKey(raw, offset, objectDepth))
        {
            case DuplicateKeyKind.Exact:
                Record(RpcMessageStatus.DuplicateKey, offset);
                break;
            case DuplicateKeyKind.FoldOnly:
                // §6.1 and §20 DR11: flagged in every profile; Strict also rejects it as DuplicateKey.
                _flags |= RpcMessageFlags.OpaqueFoldDuplicate;
                if (!_profile.AllowOpaqueFoldDuplicates)
                {
                    Record(RpcMessageStatus.DuplicateKey, offset);
                }

                break;
        }
    }

    // Every key goes through the duplicate set, so its escapes are validated (I8), until the message records
    // KeyTooLong. Then no later key is stored or compared: nothing the set finds can outrank KeyTooLong (§6.8), and
    // storing long fold-equal keys would make the comparisons quadratic in the key length (§6.2 bounds this work).
    private DuplicateKeyKind AddKey(ReadOnlySpan<byte> raw, int offset, int objectDepth)
    {
        if (raw.Length > _limits.MaxKeyBytes)
        {
            Record(RpcMessageStatus.KeyTooLong, offset);
        }

        if (_status is RpcMessageStatus.KeyTooLong or RpcMessageStatus.TooManyMembers)
        {
            return DuplicateKeyKind.None;
        }

        switch (_scratch.SetAt(objectDepth).Add(raw, out DuplicateKeyKind duplicate))
        {
            case DuplicateKeySetStatus.InvalidEscape:
                Record(RpcMessageStatus.InvalidEscape, offset, inMemberName: true);
                return DuplicateKeyKind.None;
            case DuplicateKeySetStatus.BudgetExhausted:
                RecordRefusal(offset);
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
        RpcIdKind kind = ClassifyId(ref reader, range.Offset, out bool valid);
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

    // The id's kind, recording what its value breaks. valid is false when the id's own token may not be exposed (§7.1).
    private RpcIdKind ClassifyId(ref JsonTokenizer reader, int offset, out bool valid)
    {
        valid = true;
        switch (_valueKind)
        {
            case JsonTokenKind.String:
                if (reader.ValueIsEscaped)
                {
                    // Ids are interpreted (unescaped for batch duplicate checks), so I8 applies.
                    valid = ValidateEscapes(reader.ValueSpan, offset);
                }

                return RpcIdKind.String;
            case JsonTokenKind.Number:
                ReadOnlySpan<byte> token = reader.ValueSpan;
                if (token.IndexOfAny((byte)'.', (byte)'e', (byte)'E') < 0)
                {
                    // §7.3: Integer only when it fits in long; larger integers (2^64) are Number, echoed as they are.
                    return Utf8Parser.TryParse(token, out long _, out int consumed) && consumed == token.Length
                        ? RpcIdKind.Integer
                        : RpcIdKind.Number;
                }

                if (_profile.AllowNonIntegralId)
                {
                    _flags |= RpcMessageFlags.IdNotIntegral;
                }
                else
                {
                    Record(RpcMessageStatus.IdNotIntegral, offset);
                    valid = false;
                }

                return RpcIdKind.Number;
            case JsonTokenKind.Null:
                if (_profile.AllowNullId)
                {
                    _flags |= RpcMessageFlags.IdNull;
                }
                else
                {
                    Record(RpcMessageStatus.NullId, offset);
                    valid = false;
                }

                return RpcIdKind.Null;
            default:
                // I9: objects, arrays and booleans are not ids.
                Record(RpcMessageStatus.InvalidId, offset);
                valid = false;
                return RpcIdKind.None;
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
            // §6.5 escaped-method row and D1: the name is matched after unescaping, from the arena.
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

        bool lookup = decoded && CheckMethodName(name, range.Offset);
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

    // Checks the decoded method name. True when the registry may look it up.
    private bool CheckMethodName(ReadOnlySpan<byte> name, int offset)
    {
        if (name.IsEmpty)
        {
            // I9 as amended (§20 DR9): geth rejects an empty method, so it is InvalidMethod in every profile. Checked
            // on the decoded name, so an escaped form that decodes to nothing counts too.
            Record(RpcMessageStatus.InvalidMethod, offset);
        }

        bool fits = name.Length <= _limits.MaxMethodBytes;
        if (!fits)
        {
            Record(RpcMessageStatus.MethodTooLong, offset);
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
                Record(RpcMessageStatus.MethodNotAscii, offset);
            }
        }

        return fits && printable && !name.IsEmpty;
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
        if (arena.Reserve(raw.Length, out Span<byte> destination) != RpcMessageStatus.Success)
        {
            ValidateEscapes(raw, offset);
            RecordRefusal(offset);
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
        else if (shape == RpcParamsShape.Object && _positionalOnly)
        {
            // §6.5 object-params row: a positional-only protocol has no by-name parameters, so nothing can be extracted.
            if (_profile.AllowObjectParams)
            {
                _flags |= RpcMessageFlags.ParamsNotExtracted;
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

    /// <summary>The token's length in the payload. Strings and names keep their quotes and escapes.</summary>
    internal static int TokenLength(in JsonTokenizer reader) =>
        reader.TokenKind == JsonTokenKind.String ? reader.ValueSpan.Length + 2 : reader.ValueSpan.Length;

    private static bool IsValueStart(JsonTokenKind kind) => kind is >= JsonTokenKind.String and <= JsonTokenKind.StartArray;
}
