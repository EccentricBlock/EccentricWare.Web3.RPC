using System.Buffers;
using System.Buffers.Text;
using System.Text;
using System.Text.Unicode;
using EccentricWare.Web3.RPC.Buffers;
using EccentricWare.Web3.RPC.Methods;

namespace EccentricWare.Web3.RPC.Parsing;

/// <summary>
/// The request walk (§6.1): runs over an <see cref="EnvelopeState"/> that holds a payload and fills in its status,
/// flags, messages, error offsets and arena data. Never throws on input and allocates nothing on a warm state (G5, §5.7).
/// </summary>
/// <remarks>
/// <para>
/// Order: payload limit, empty body, BOM (§6.5 leading-BOM row), <c>Utf8.IsValid</c> (I1), then one pass of
/// <see cref="JsonTokenizer"/> (I2), which validates every byte and enforces <c>MaxDepth</c>. Nothing is skipped: every
/// object at every depth goes through duplicate detection (<see cref="DuplicateKeySet"/>, I5, I7, I8; see <see cref="RequestWalkScratch"/>) and the member limit.
/// After the root closes, the bytes after it must be whitespace (I3). Syntax failures (<c>InvalidUtf8</c>,
/// <c>InvalidJson</c>, <c>DepthExceeded</c>) and every other payload-level status below <c>InvalidItem</c> leave the
/// envelope with no messages, so no id is exposed (§7.1), and writers answer with one error object (§6.7).
/// </para>
/// <para>
/// Message-level defects are all recorded; the message reports the lowest <see cref="RpcMessageStatus"/> value, ties
/// going to the lowest offset (§6.8). The envelope of a single message stays <see cref="RpcParseStatus.Success"/> in
/// every profile, and the message carries the failure.
/// </para>
/// <para>
/// <b>Batches</b> (§6.7). Each object item goes through the same message walk as a single message, on the same reader.
/// The walk stops at item <c>MaxBatchItems + 1</c>: once item <c>MaxBatchItems</c> has closed, a following <c>,</c>
/// gives <see cref="RpcParseStatus.BatchTooLarge"/> and nothing after it is tokenised. An item that is not an object
/// becomes a message with <see cref="RpcMessageStatus.NotAnObject"/>. After the trailing-content check come the batch
/// checks: <see cref="RpcParseStatus.InvalidItem"/> when an item fails and the profile does not isolate it
/// (<see cref="RpcProfile.IsolateNonObjectBatchItems"/> for <c>NotAnObject</c>, the §6.5 non-object row;
/// <see cref="RpcProfile.IsolateFailingBatchItems"/> for every other failure, §6.8),
/// <see cref="RpcParseStatus.MixedBatch"/> when the batch holds both a request-shaped item (a <c>method</c> member
/// and neither <c>result</c> nor <c>error</c>) and a response-shaped item (a <c>result</c> or <c>error</c> member) (I10,
/// recorded alongside I12; a batch of response-shaped items only is not mixed, and its items fail on their own), and
/// <see cref="RpcParseStatus.DuplicateId"/> when two exposed ids are equal under §10.3 and the profile rejects it
/// (§6.5 duplicate-ids row). The lowest of these wins, and the envelope keeps its messages so writers can frame one
/// entry per item (§20 DR2). I10 shapes follow §20 DR24, the split isolation options §20 DR23, and hiding a failed
/// message's method and params §20 DR17.
/// </para>
/// <para>
/// <b>Failed messages hide their method and params.</b> A message whose status is not <c>Success</c> keeps only its
/// whole-object range, its flags and its id (when its own token is valid, §7.1). Its method range, value range, params
/// shape and classification are cleared, and no registry lookup runs for it: a duplicate or fold-variant member can
/// make the recorded method a decoy that a node would never execute (geth takes the last duplicate, F10).
/// </para>
/// <para>
/// When <c>params</c> precedes <c>method</c>, the main reader still walks it (depth, duplicates), and once the message
/// object has closed a second reader re-reads the params range for the method-dependent step: the <c>MaxParams</c>
/// count now, and extraction from P3 (F31). That reader owns its depth stack, never shared with the main reader, adds
/// the range offset to every offset and the params depth to every depth, and sets
/// <see cref="RpcMessageFlags.DeferredExtraction"/>.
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
    /// <returns>
    /// The payload-level result, also stored in the state's status. A failure below <c>InvalidItem</c> carries its
    /// absolute offset and message index -1. A batch status (<c>InvalidItem</c>, <c>MixedBatch</c>,
    /// <c>DuplicateId</c>) carries the index of the first item that caused it and that item's offset. Success carries
    /// offset 0 and message index -1; messages may still fail on their own.
    /// </returns>
    internal static RpcParseError Walk(EnvelopeState state, RpcParserOptions options, RpcMethodRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(registry);

        // §4.6: recorded before any outcome, so every envelope the walk produces names its registry.
        state.Registry = registry;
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
            // An empty, whitespace-only or BOM-only body holds no JSON value, so it is PayloadEmpty (1), which outranks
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

        // I1 runs over the whole body before the walk (§6.1), so a batch over the item limit with invalid UTF-8 after
        // item MaxBatchItems + 1 is InvalidUtf8; the tokeniser never reads past that item.
        if (!Utf8.IsValid(body))
        {
            return Fail(state, RpcParseStatus.InvalidUtf8, start + FirstInvalidUtf8(body));
        }

        RequestWalkScratch scratch = state.WalkScratch ??= new RequestWalkScratch(state.Pool);
        scratch.Prepare(limits.MaxDepth);
        try
        {
            return WalkRoot(state, options, registry, scratch, body, start);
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
        int start)
    {
        var reader = new JsonTokenizer(body, options.Limits.MaxDepth, scratch.MainDepthStack, baseOffset: start);
        if (!reader.Read())
        {
            return SyntaxFailure(state, in reader);
        }

        switch (reader.TokenKind)
        {
            case JsonTokenKind.StartObject:
                break;
            case JsonTokenKind.StartArray:
                return WalkBatch(state, options, registry, scratch, body, start, ref reader);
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

        if (!TryAddMessage(state, registry, scratch, options.Limits.MaxDepth, ref walk, out RpcParseError failure))
        {
            return failure;
        }

        state.Status = RpcParseStatus.Success;
        return new RpcParseError(RpcParseStatus.Success, 0, -1);
    }

    /// <summary>Walks a batch whose <c>[</c> the reader has just returned (§6.7, §6.8).</summary>
    private static RpcParseError WalkBatch(
        EnvelopeState state,
        RpcParserOptions options,
        RpcMethodRegistry registry,
        RequestWalkScratch scratch,
        ReadOnlySpan<byte> body,
        int start,
        ref JsonTokenizer reader)
    {
        state.IsBatch = true;
        int root = reader.TokenStart;
        int maxItems = options.Limits.MaxBatchItems;
        int items = 0;
        bool requestItem = false;
        int responseItem = -1;
        int responseOffset = 0;
        while (reader.Read())
        {
            if (reader.CurrentDepth == 0)
            {
                // The root's ']'; the next Read returns false.
                continue;
            }

            // Every token at depth 1 starts an item: the loops below consume each item to its end.
            items++;
            int itemStart = reader.TokenStart;
            switch (reader.TokenKind)
            {
                case JsonTokenKind.StartObject:
                    var walk = new MessageWalk(state, scratch, options, objectDepth: 1, objectStart: itemStart);
                    while (reader.Read())
                    {
                        walk.OnToken(ref reader);
                        if (reader.CurrentDepth == 1 && reader.TokenKind == JsonTokenKind.EndObject)
                        {
                            break;
                        }
                    }

                    if (reader.HasError)
                    {
                        break;
                    }

                    // I10 shapes: an item with result or error is response-shaped (I12 fails it too); one with a method
                    // and neither is request-shaped. Items with neither shape (no method, not an object) mix nothing.
                    if (walk.ResponseMemberOffset >= 0)
                    {
                        if (responseItem < 0)
                        {
                            responseItem = state.MessageCount;
                            responseOffset = walk.ResponseMemberOffset;
                        }
                    }
                    else if (walk.HasMethodMember)
                    {
                        requestItem = true;
                    }

                    if (!TryAddMessage(state, registry, scratch, options.Limits.MaxDepth, ref walk, out RpcParseError failure))
                    {
                        state.ClearMessages();
                        return failure;
                    }

                    break;

                case JsonTokenKind.StartArray:
                    // Walked to its end like any value (depth, syntax); its contents cannot change NotAnObject, the
                    // lowest message status.
                    while (reader.Read() && !(reader.CurrentDepth == 1 && reader.TokenKind == JsonTokenKind.EndArray))
                    {
                    }

                    if (!reader.HasError)
                    {
                        AddNotAnObject(state, itemStart, reader.TokenStart + 1);
                    }

                    break;

                default:
                    AddNotAnObject(state, itemStart, itemStart + TokenLength(in reader));
                    break;
            }

            if (reader.HasError)
            {
                break;
            }

            // §6.2: the walk stops at item MaxBatchItems + 1; the ',' after the last allowed item announces it, and
            // nothing after it is tokenised.
            if (items == maxItems && TryFindNextItem(body, reader.BytesConsumed, out int next))
            {
                state.ClearMessages();
                return Fail(state, RpcParseStatus.BatchTooLarge, start + next);
            }
        }

        if (reader.HasError)
        {
            state.ClearMessages();
            return SyntaxFailure(state, in reader);
        }

        if (items == 0)
        {
            // EmptyBatch (21) outranks TrailingContent (23) (§6.8).
            return Fail(state, RpcParseStatus.EmptyBatch, root);
        }

        int consumed = reader.BytesConsumed;
        int trailing = body[consumed..].IndexOfAnyExcept(JsonTokenizer.Whitespace);
        if (trailing >= 0)
        {
            // §7.1: no ids after TrailingContent, so the walked items go.
            state.ClearMessages();
            return Fail(state, RpcParseStatus.TrailingContent, start + consumed + trailing);
        }

        return CheckBatch(state, options, scratch, requestItem ? responseItem : -1, responseOffset);
    }

    // The batch checks (§6.4 I10, the §6.5 batch rows, §6.8; §20 DR23, DR24). The lowest applicable status wins.
    // responseItem is the first response-shaped item when the batch also holds a request-shaped one, otherwise -1.
    private static RpcParseError CheckBatch(EnvelopeState state, RpcParserOptions options, RequestWalkScratch scratch, int responseItem, int responseOffset)
    {
        RpcParseError result = new(RpcParseStatus.Success, 0, -1);
        if (BatchIds.MarkDuplicates(state, scratch, out int duplicate, out int duplicateOffset) != RpcParseStatus.Success)
        {
            // A budget refusal: the duplicate check could not run, so the batch is not accepted.
            state.RecordBudgetRefusal();
            state.ClearMessages();
            return Fail(state, RpcParseStatus.ResourceExhausted, 0);
        }

        if (duplicate >= 0 && !options.Profile.AllowDuplicateBatchIds)
        {
            result = new RpcParseError(RpcParseStatus.DuplicateId, duplicateOffset, duplicate);
        }

        if (responseItem >= 0)
        {
            // I10, recorded alongside I12 in every profile (§6.4 I10 and I12, §20 DR24): in Strict the item's ForbiddenMember makes
            // InvalidItem, which outranks it.
            result = new RpcParseError(RpcParseStatus.MixedBatch, responseOffset, responseItem);
        }

        RpcProfile profile = options.Profile;
        int count = state.MessageCount;
        for (int i = 0; i < count; i++)
        {
            RpcMessageStatus status = state.GetMessageRef(i).Status;
            bool isolated = status == RpcMessageStatus.NotAnObject ? profile.IsolateNonObjectBatchItems : profile.IsolateFailingBatchItems;
            if (status != RpcMessageStatus.Success && !isolated)
            {
                result = new RpcParseError(RpcParseStatus.InvalidItem, state.ReadErrorOffset(i), i);
                break;
            }
        }

        state.Status = result.Status;
        return result;
    }

    // After an item closes: whitespace, then ',' if another item follows. Returns the next item's offset in the body,
    // or the body's length when nothing follows the ','.
    private static bool TryFindNextItem(ReadOnlySpan<byte> body, int consumed, out int next)
    {
        next = 0;
        int separator = body[consumed..].IndexOfAnyExcept(JsonTokenizer.Whitespace);
        if (separator < 0 || body[consumed + separator] != (byte)',')
        {
            return false;
        }

        int after = consumed + separator + 1;
        int item = body[after..].IndexOfAnyExcept(JsonTokenizer.Whitespace);
        next = item < 0 ? body.Length : after + item;
        return true;
    }

    // Runs the deferred params reader if needed, finishes the message and appends it. False only on a fault the main
    // reader rules out, with the payload-level failure.
    private static bool TryAddMessage(
        EnvelopeState state,
        RpcMethodRegistry registry,
        RequestWalkScratch scratch,
        int maxDepth,
        ref MessageWalk walk,
        out RpcParseError failure)
    {
        failure = default;
        if (walk.DeferParams)
        {
            // This reader has its own depth stack (tokeniser scratch rule), so it may run while the main reader is live.
            JsonRange range = walk.ParamsRange;
            if (!state.TryResolve(range, out ReadOnlySpan<byte> paramsBytes))
            {
                failure = Fail(state, RpcParseStatus.InvalidJson, range.Offset);
                return false;
            }

            var deferred = new JsonTokenizer(paramsBytes, maxDepth, scratch.DeferredDepthStack, baseOffset: range.Offset, depthBias: walk.MemberDepth);
            walk.CountDeferredParams(ref deferred);
            if (deferred.HasError)
            {
                // The main reader accepted these bytes, so this is unreachable; fail closed if it ever happens.
                failure = SyntaxFailure(state, in deferred);
                return false;
            }
        }

        RpcMessage message = walk.Finish(registry, out int errorOffset, out bool errorInMemberName);
        int index = state.AddMessage(message);
        if (walk.BudgetRefused)
        {
            // Recorded even when a lower status masks ArenaExhausted, so event 1006 still fires (§13.4).
            state.RecordBudgetRefusedMessage(index);
        }
        if (message.Status != RpcMessageStatus.Success)
        {
            state.SetMessageErrorOffset(index, errorOffset);
            if (errorInMemberName)
            {
                state.SetMessageErrorInMemberName(index);
            }
        }

        return true;
    }

    // §6.5 non-object row: a batch item that is not an object (null included). Unlisted like any message the registry cannot match.
    private static void AddNotAnObject(EnvelopeState state, int start, int end)
    {
        RpcMethodMatch unmatched = RpcMethodMatch.Unmatched;
        var message = new RpcMessage(
            range: new JsonRange(start, end - start),
            methodRange: default,
            valueRange: default,
            idRange: default,
            fieldPresence: 0,
            flags: unmatched.MessageFlags,
            fieldStart: 0,
            errorCode: 0,
            methodFlags: unmatched.MethodFlags,
            methodId: unmatched.Id,
            fieldCount: 0,
            kind: RpcMessageKind.Invalid,
            idKind: RpcIdKind.None,
            valueKind: RpcValueKind.None,
            paramsShape: RpcParamsShape.Absent,
            intent: unmatched.Intent,
            cost: unmatched.Cost,
            riskLevel: unmatched.RiskLevel,
            status: RpcMessageStatus.NotAnObject);
        int index = state.AddMessage(message);
        state.SetMessageErrorOffset(index, start);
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

            // §8.3, row (none): a miss is Unlisted, and OpaqueParams because no schema checks its params. A failed
            // message is never looked up, so it gets the same unmatched classification (§20 DR17).
            bool failed = _status != RpcMessageStatus.Success;
            RpcMethodMatch match = RpcMethodMatch.Unmatched;
            if (!failed
                && _methodLookup
                && _state.TryResolve(_methodRange, out ReadOnlySpan<byte> name)
                && registry.TryLookup(name, out RpcMethodMatch found))
            {
                match = found;
            }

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

        // ArenaExhausted, also kept apart from the status so a lower status cannot hide the refusal from event 1006.
        private void RecordRefusal(int offset)
        {
            _budgetRefused = true;
            _state.RecordBudgetRefusal();
            Record(RpcMessageStatus.ArenaExhausted, offset);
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
                        // I12: geth would treat method + id + result as a call (F10). A batch also records I10 from it.
                        Record(RpcMessageStatus.ForbiddenMember, offset);
                        if (_responseMemberOffset < 0)
                        {
                            _responseMemberOffset = offset;
                        }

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

            bool lookup = false;
            if (decoded)
            {
                if (name.IsEmpty)
                {
                    // I9 as amended (§20 DR9): geth rejects an empty method, so it is InvalidMethod in every profile.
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
    }
}
