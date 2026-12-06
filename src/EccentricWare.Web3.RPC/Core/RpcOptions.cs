using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using EccentricWare.Web3.RPC.Buffers;
using EccentricWare.Web3.RPC.Diagnostics;
using EccentricWare.Web3.RPC.Ingest;
// Core depends on Parsing by design: the options hold RpcParserOptions, which §4.2 places in Parsing.
using EccentricWare.Web3.RPC.Parsing;

namespace EccentricWare.Web3.RPC;

/// <summary>
/// Every setting the parser, transports and proxy helpers share (§4.6). Build one with <see cref="Builder"/>, which
/// validates once and reports every problem as a list instead of throwing. An instance is immutable and thread-safe.
/// </summary>
public sealed class RpcOptions
{
    private RpcOptions(
        RpcParserOptions request,
        RpcParserOptions response,
        RpcIngestOptions ingest,
        RpcBufferPool pool,
        RpcEventHub events,
        TimeProvider time)
    {
        Request = request;
        Response = response;
        Ingest = ingest;
        Pool = pool;
        Events = events;
        Time = time;
    }

    /// <summary>
    /// The defaults: <see cref="RpcParserOptions.Default"/>, <see cref="RpcParserOptions.ResponseDefault"/>,
    /// <see cref="RpcIngestOptions.Default"/>, <see cref="RpcBufferPool.Shared"/>, a hub with no sinks and
    /// <see cref="TimeProvider.System"/>.
    /// </summary>
    public static RpcOptions Default { get; } = CreateDefault();

    /// <summary>The request parser settings (§6).</summary>
    public RpcParserOptions Request { get; }

    /// <summary>
    /// The response parser settings (§10). Not enforced in 0.1.0, which parses requests only; enforced from P5, with the
    /// response parser. 0.1.0 validates them, including the batch-size rule against <see cref="Request"/>.
    /// </summary>
    public RpcParserOptions Response { get; }

    /// <summary>
    /// The payload and arena limits of one direction, which is all ingest needs from the parser options; ingest takes
    /// them here so it does not depend on Parsing.
    /// </summary>
    /// <param name="direction">Request or response.</param>
    /// <returns>The direction's <c>MaxPayloadBytes</c> and <c>MaxArenaBytes</c>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="direction"/> is not defined.</exception>
    internal (int MaxPayloadBytes, int MaxArenaBytes) PayloadLimits(RpcDirection direction)
    {
        RpcParserLimits limits = direction switch
        {
            RpcDirection.ClientToServer => Request.Limits,
            RpcDirection.ServerToClient => Response.Limits,
            _ => throw new ArgumentOutOfRangeException(nameof(direction), direction, "The direction must be ClientToServer or ServerToClient."),
        };
        return (limits.MaxPayloadBytes, limits.MaxArenaBytes);
    }

    /// <summary>The body-stream settings (§5.6).</summary>
    public RpcIngestOptions Ingest { get; }

    /// <summary>The pool and budget for every rented buffer (§5.5).</summary>
    public RpcBufferPool Pool { get; }

    /// <summary>The event hub (§13). It reads its clock from <see cref="Time"/>.</summary>
    public RpcEventHub Events { get; }

    /// <summary>The clock for every timeout, deadline and event timestamp. Defaults to <see cref="TimeProvider.System"/>.</summary>
    public TimeProvider Time { get; }

    private static RpcOptions CreateDefault()
    {
        bool built = new Builder().TryBuild(out RpcOptions? options, out IReadOnlyList<string> errors);
        Debug.Assert(built, string.Join(" ", errors));
        return options!;
    }

    /// <summary>
    /// Collects settings and builds <see cref="RpcOptions"/>. Every setter accepts any value, null included, and
    /// <see cref="TryBuild"/> reports what is wrong. A builder is not thread-safe.
    /// </summary>
    /// <remarks>
    /// The event hub always runs on <see cref="Time"/>: <see cref="TryBuild"/> builds it from the builder passed to
    /// <see cref="UseEvents"/> (or an empty one) on that clock, and leaves the hub builder unchanged. Leave the hub
    /// builder's clock unset; if you set one, it must be the same instance as <see cref="Time"/>, or
    /// <see cref="TryBuild"/> reports an error.
    /// </remarks>
    [SuppressMessage("Design", "CA1034:Nested types should not be visible", Justification = "Spec §4.6 names RpcOptions.Builder.")]
    public sealed class Builder
    {
        private RpcParserOptions? _request = RpcParserOptions.Default;
        private RpcParserOptions? _response = RpcParserOptions.ResponseDefault;
        private RpcIngestOptions? _ingest = RpcIngestOptions.Default;
        private RpcBufferPool? _pool = RpcBufferPool.Shared;
        private RpcEventHub.Builder? _events;
        private bool _eventsSet;
        private TimeProvider? _time = TimeProvider.System;

        /// <summary>Sets the request parser settings. The default is <see cref="RpcParserOptions.Default"/>.</summary>
        /// <param name="request">The settings.</param>
        /// <returns>This builder.</returns>
        public Builder UseRequest(RpcParserOptions request)
        {
            _request = request;
            return this;
        }

        /// <summary>
        /// Sets the response parser settings. The default is <see cref="RpcParserOptions.ResponseDefault"/>. Not enforced
        /// in 0.1.0; enforced from P5, with the response parser.
        /// </summary>
        /// <param name="response">The settings.</param>
        /// <returns>This builder.</returns>
        public Builder UseResponse(RpcParserOptions response)
        {
            _response = response;
            return this;
        }

        /// <summary>Sets the body-stream settings. The default is <see cref="RpcIngestOptions.Default"/>.</summary>
        /// <param name="ingest">The settings.</param>
        /// <returns>This builder.</returns>
        public Builder UseIngest(RpcIngestOptions ingest)
        {
            _ingest = ingest;
            return this;
        }

        /// <summary>Sets the buffer pool. The default is <see cref="RpcBufferPool.Shared"/>.</summary>
        /// <param name="pool">The pool.</param>
        /// <returns>This builder.</returns>
        public Builder UsePool(RpcBufferPool pool)
        {
            _pool = pool;
            return this;
        }

        /// <summary>
        /// Sets the builder the event hub is built from. <see cref="TryBuild"/> builds a new hub from it on every
        /// successful call, on the options' clock, without changing it. Without this call the hub has no sinks.
        /// </summary>
        /// <param name="events">The hub builder. Leave its time provider unset.</param>
        /// <returns>This builder.</returns>
        public Builder UseEvents(RpcEventHub.Builder events)
        {
            _events = events;
            _eventsSet = true;
            return this;
        }

        /// <summary>Sets the clock for timeouts, deadlines and events. The default is <see cref="TimeProvider.System"/>.</summary>
        /// <param name="time">The clock.</param>
        /// <returns>This builder.</returns>
        public Builder UseTimeProvider(TimeProvider time)
        {
            _time = time;
            return this;
        }

        /// <summary>
        /// Validates every setting and, when all pass, builds the options. Never throws for invalid settings.
        /// </summary>
        /// <param name="options">The options, or null when any check fails.</param>
        /// <param name="errors">One message per failed check, or an empty list on success.</param>
        /// <returns>Whether the options were built.</returns>
        public bool TryBuild([NotNullWhen(true)] out RpcOptions? options, out IReadOnlyList<string> errors)
        {
            List<string> found = [];

            if (_request is null)
            {
                found.Add("Request is null.");
            }
            else
            {
                _request.Validate(found, "Request");
            }

            if (_response is null)
            {
                found.Add("Response is null.");
            }
            else
            {
                _response.Validate(found, "Response");
            }

            // §6.2: the response limit must cover the largest batch sent, and forwarded batches reach the request limit.
            if (_request is not null && _response is not null
                && _response.Limits.MaxBatchItems < _request.Limits.MaxBatchItems)
            {
                found.Add(string.Create(
                    System.Globalization.CultureInfo.InvariantCulture,
                    $"Response.Limits.MaxBatchItems ({_response.Limits.MaxBatchItems}) must be at least Request.Limits.MaxBatchItems ({_request.Limits.MaxBatchItems})."));
            }

            if (_ingest is null)
            {
                found.Add("Ingest is null.");
            }
            else
            {
                _ingest.Validate(found, "Ingest");
            }

            if (_pool is null)
            {
                found.Add("Pool is null.");
            }

            if (_time is null)
            {
                found.Add("Time is null.");
            }

            if (_eventsSet && _events is null)
            {
                found.Add("Events is null.");
            }
            else if (_events is not null && _time is not null && _events.TimeSet && !ReferenceEquals(_events.Time, _time))
            {
                found.Add("Events uses a different TimeProvider from Time. Set the clock with UseTimeProvider on RpcOptions.Builder only.");
            }

            if (found.Count > 0)
            {
                options = null;
                errors = found;
                return false;
            }

            // Builds on Time without touching the consumer's hub builder, which may be reused or shared.
            RpcEventHub hub = (_events ?? new RpcEventHub.Builder()).Build(_time!);
            options = new RpcOptions(_request!, _response!, _ingest!, _pool!, hub, _time!);
            errors = [];
            return true;
        }
    }
}
