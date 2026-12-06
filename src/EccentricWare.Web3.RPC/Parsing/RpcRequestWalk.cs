using System.Buffers;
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

        int trailing = TrailingContentOffset(body, start, in reader);
        if (trailing >= 0)
        {
            return Fail(state, RpcParseStatus.TrailingContent, trailing);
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
        BatchShapes shapes = new();
        while (reader.Read())
        {
            if (reader.CurrentDepth == 0)
            {
                // The root's ']'; the next Read returns false.
                continue;
            }

            // Every token at depth 1 starts an item, which WalkItem consumes to its end.
            items++;
            if (!WalkItem(state, options, registry, scratch, ref reader, ref shapes, out RpcParseError failure))
            {
                state.ClearMessages();
                return failure;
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

        int trailing = TrailingContentOffset(body, start, in reader);
        if (trailing >= 0)
        {
            // §7.1: no ids after TrailingContent, so the walked items go.
            state.ClearMessages();
            return Fail(state, RpcParseStatus.TrailingContent, trailing);
        }

        return CheckBatch(state, options, scratch, shapes.MixedItem, shapes.ResponseOffset);
    }

    // Walks one batch item from its first token, which the reader has just returned, to its last, and adds its
    // message. False with the payload-level failure on a syntax error or a fault TryAddMessage reports.
    private static bool WalkItem(
        EnvelopeState state,
        RpcParserOptions options,
        RpcMethodRegistry registry,
        RequestWalkScratch scratch,
        ref JsonTokenizer reader,
        ref BatchShapes shapes,
        out RpcParseError failure)
    {
        failure = default;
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
                    failure = SyntaxFailure(state, in reader);
                    return false;
                }

                shapes.Record(in walk, state.MessageCount);
                return TryAddMessage(state, registry, scratch, options.Limits.MaxDepth, ref walk, out failure);

            case JsonTokenKind.StartArray:
                // Walked to its end like any value (depth, syntax); its contents cannot change NotAnObject, the
                // lowest message status.
                while (reader.Read() && !(reader.CurrentDepth == 1 && reader.TokenKind == JsonTokenKind.EndArray))
                {
                }

                if (reader.HasError)
                {
                    failure = SyntaxFailure(state, in reader);
                    return false;
                }

                AddNotAnObject(state, itemStart, reader.TokenStart + 1);
                return true;

            default:
                AddNotAnObject(state, itemStart, itemStart + MessageWalk.TokenLength(in reader));
                return true;
        }
    }

    // The batch checks (§6.4 I10, the §6.5 batch rows, §6.8; §20 DR23, DR24). The lowest applicable status wins.
    // responseItem is the first response-shaped item when the batch also holds a request-shaped one, otherwise -1.
    private static RpcParseError CheckBatch(EnvelopeState state, RpcParserOptions options, RequestWalkScratch scratch, int responseItem, int responseOffset)
    {
        RpcParseError result = BatchIds.Check(state, scratch, options.Profile.AllowDuplicateBatchIds);
        if (result.Status == RpcParseStatus.ResourceExhausted)
        {
            return Fail(state, RpcParseStatus.ResourceExhausted, 0);
        }

        if (responseItem >= 0)
        {
            // I10, recorded alongside I12 in every profile (§6.4 I10 and I12, §20 DR24): in Strict the item's
            // ForbiddenMember makes InvalidItem, which outranks it.
            result = StatusRank.Lowest(result, new RpcParseError(RpcParseStatus.MixedBatch, responseOffset, responseItem));
        }

        RpcProfile profile = options.Profile;
        int count = state.MessageCount;
        for (int i = 0; i < count; i++)
        {
            RpcMessageStatus status = state.GetMessageRef(i).Status;
            bool isolated = status == RpcMessageStatus.NotAnObject ? profile.IsolateNonObjectBatchItems : profile.IsolateFailingBatchItems;
            if (status != RpcMessageStatus.Success && !isolated)
            {
                result = StatusRank.Lowest(result, new RpcParseError(RpcParseStatus.InvalidItem, state.ReadErrorOffset(i), i));
                break;
            }
        }

        state.Status = result.Status;
        return result;
    }

    // I3: only whitespace may follow the root value. Returns the absolute offset of the first other byte, or -1.
    private static int TrailingContentOffset(ReadOnlySpan<byte> body, int start, in JsonTokenizer reader)
    {
        int consumed = reader.BytesConsumed;
        int trailing = body[consumed..].IndexOfAnyExcept(JsonTokenizer.Whitespace);
        return trailing < 0 ? -1 : start + consumed + trailing;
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

    // The I10 shapes seen in a batch (§6.4 I10, §20 DR24).
    private struct BatchShapes()
    {
        private bool _requestItem;
        private int _responseItem = -1;
        private int _responseOffset;

        /// <summary>The first response-shaped item when the batch also holds a request-shaped one, otherwise -1.</summary>
        public readonly int MixedItem => _requestItem ? _responseItem : -1;

        /// <summary>The offset of the first response-shaped item's <c>result</c> or <c>error</c> member.</summary>
        public readonly int ResponseOffset => _responseOffset;

        // An item with result or error is response-shaped (I12 fails it too); one with a method and neither is
        // request-shaped. Items with neither shape (no method, not an object) mix nothing.
        public void Record(in MessageWalk walk, int index)
        {
            if (walk.ResponseMemberOffset >= 0)
            {
                if (_responseItem < 0)
                {
                    _responseItem = index;
                    _responseOffset = walk.ResponseMemberOffset;
                }
            }
            else if (walk.HasMethodMember)
            {
                _requestItem = true;
            }
        }
    }
}
