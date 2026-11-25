using EccentricWare.Web3.RPC.Buffers;
using EccentricWare.Web3.RPC.Diagnostics;
using EccentricWare.Web3.RPC.Evm;
using EccentricWare.Web3.RPC.Ingest;
using EccentricWare.Web3.RPC.Parsing;
using EccentricWare.Web3.RPC.Tests.Diagnostics;

namespace EccentricWare.Web3.RPC.Tests.Options;

[TestClass]
public sealed class RpcOptionsBuilderTests
{
    [TestMethod]
    public void DefaultBuilder_BuildsTheDefaults()
    {
        Assert.IsTrue(new RpcOptions.Builder().TryBuild(out RpcOptions? options, out IReadOnlyList<string> errors));

        Assert.IsEmpty(errors);
        Assert.AreSame(RpcParserOptions.Default, options.Request);
        Assert.AreSame(RpcParserOptions.ResponseDefault, options.Response);
        Assert.AreSame(RpcIngestOptions.Default, options.Ingest);
        Assert.AreSame(RpcBufferPool.Shared, options.Pool);
        Assert.AreSame(TimeProvider.System, options.Time);
        Assert.IsNotNull(options.Events);
    }

    [TestMethod]
    public void StaticDefault_HoldsTheDefaults()
    {
        RpcOptions options = RpcOptions.Default;

        Assert.AreSame(options, RpcOptions.Default);
        Assert.AreEqual(RpcParserLimits.Default, options.Request.Limits);
        Assert.AreEqual(RpcParserLimits.ResponseDefault, options.Response.Limits);
        Assert.AreSame(RpcIngestOptions.Default, options.Ingest);
        Assert.AreSame(RpcBufferPool.Shared, options.Pool);
        Assert.AreSame(TimeProvider.System, options.Time);
        Assert.IsFalse(options.Events.IsEnabled(RpcEventLevel.Critical, RpcEventCategory.Consumer));
    }

    [TestMethod]
    public void CustomSettings_AreKept()
    {
        RpcParserOptions request = RpcParserOptions.Default with { Profile = RpcProfile.Compatible, Dialect = RpcDialect.Geth };
        RpcParserOptions response = RpcParserOptions.ResponseDefault with { Profile = RpcProfile.Permissive };
        RpcIngestOptions ingest = RpcIngestOptions.Default with { MaxReadDuration = TimeSpan.FromSeconds(5) };
        RpcBufferPool pool = new(maxOutstandingBytes: 1 << 30);
        ManualTimeProvider time = new();

        Assert.IsTrue(new RpcOptions.Builder()
            .UseRequest(request).UseResponse(response).UseIngest(ingest).UsePool(pool).UseTimeProvider(time)
            .TryBuild(out RpcOptions? options, out IReadOnlyList<string> errors), string.Join(" | ", errors));

        Assert.AreSame(request, options.Request);
        Assert.AreSame(response, options.Response);
        Assert.AreSame(ingest, options.Ingest);
        Assert.AreSame(pool, options.Pool);
        Assert.AreSame(time, options.Time);
    }

    [TestMethod]
    public void NullForEverySetter_GivesErrors_WithoutThrowing()
    {
        RpcOptions.Builder builder = new RpcOptions.Builder()
            .UseRequest(null!).UseResponse(null!).UseIngest(null!).UsePool(null!).UseEvents(null!).UseTimeProvider(null!);

        bool built = builder.TryBuild(out RpcOptions? options, out IReadOnlyList<string> errors);

        Assert.IsFalse(built);
        Assert.IsNull(options);
        string[] expected = ["Request is null.", "Response is null.", "Ingest is null.", "Pool is null.", "Time is null.", "Events is null."];
        CollectionAssert.AreEquivalent(expected, errors.ToArray());
    }

    [TestMethod]
    public void InvalidNestedSettings_AreAllReported_WithPaths()
    {
        RpcOptions.Builder builder = new RpcOptions.Builder()
            .UseRequest(RpcParserOptions.Default with
            {
                Profile = null!,
                Dialect = (RpcDialect)99,
                Limits = RpcParserLimits.Default with { MaxArenaBytes = 1 << 30 },
            })
            .UseResponse(RpcParserOptions.ResponseDefault with { Limits = default })
            .UseIngest(RpcIngestOptions.Default with { MaxReadDuration = TimeSpan.Zero });

        Assert.IsFalse(builder.TryBuild(out RpcOptions? options, out IReadOnlyList<string> errors));

        Assert.IsNull(options);
        Assert.IsTrue(errors.Contains("Request.Profile is null."));
        Assert.IsTrue(errors.Any(e => e.StartsWith("Request.Dialect is undefined", StringComparison.Ordinal)));
        Assert.IsTrue(errors.Any(e => e.StartsWith("Request.Limits.MaxPayloadBytes + MaxArenaBytes must be below 2^30", StringComparison.Ordinal)));
        Assert.IsTrue(errors.Any(e => e.StartsWith("Response.Limits.MaxPayloadBytes must be at least 1", StringComparison.Ordinal)));
        Assert.IsTrue(errors.Any(e => e.StartsWith("Ingest.MaxReadDuration", StringComparison.Ordinal)));
    }

    [TestMethod]
    public void AddressSpaceBoundary_ThroughTheBuilder()
    {
        RpcParserLimits below = RpcParserLimits.Default with { MaxArenaBytes = (1 << 30) - 1 - RpcParserLimits.Default.MaxPayloadBytes };
        RpcParserLimits at = below with { MaxArenaBytes = below.MaxArenaBytes + 1 };

        Assert.IsTrue(new RpcOptions.Builder().UseRequest(RpcParserOptions.Default with { Limits = below }).TryBuild(out _, out _));
        Assert.IsFalse(new RpcOptions.Builder().UseRequest(RpcParserOptions.Default with { Limits = at }).TryBuild(out _, out IReadOnlyList<string> errors));
        Assert.HasCount(1, errors);
    }

    [TestMethod]
    public void ResponseBatchLimit_BelowRequestBatchLimit_IsAnError()
    {
        RpcParserOptions request = RpcParserOptions.Default with { Limits = RpcParserLimits.Default with { MaxBatchItems = 500 } };

        Assert.IsTrue(new RpcOptions.Builder().UseRequest(request)
            .UseResponse(RpcParserOptions.ResponseDefault with { Limits = RpcParserLimits.ResponseDefault with { MaxBatchItems = 500 } })
            .TryBuild(out _, out _));

        Assert.IsFalse(new RpcOptions.Builder().UseRequest(request)
            .UseResponse(RpcParserOptions.ResponseDefault with { Limits = RpcParserLimits.ResponseDefault with { MaxBatchItems = 499 } })
            .TryBuild(out _, out IReadOnlyList<string> errors));
        Assert.HasCount(1, errors);
        Assert.AreEqual("Response.Limits.MaxBatchItems (499) must be at least Request.Limits.MaxBatchItems (500).", errors[0]);
    }

    [TestMethod]
    public void HubTime_IsOptionsTime_ForEventTimestamps()
    {
        ManualTimeProvider time = new();
        time.Advance(TimeSpan.FromHours(3));
        RecordingSink sink = new("sink");

        Assert.IsTrue(new RpcOptions.Builder()
            .UseTimeProvider(time)
            .UseEvents(new RpcEventHub.Builder().AddSink(sink))
            .TryBuild(out RpcOptions? options, out _));

        Assert.IsTrue(options.Events.Emit(new RpcEvent(new RpcEventId(60_000), RpcEventLevel.Warning, RpcEventCategory.Consumer)));
        Assert.HasCount(1, sink.Log);
        Assert.AreEqual(time.GetUtcNow(), sink.Log[0].Timestamp);
        Assert.AreNotEqual(TimeProvider.System.GetUtcNow(), sink.Log[0].Timestamp);
    }

    [TestMethod]
    public void HubTime_FollowsTimeSetAfterUseEvents()
    {
        ManualTimeProvider time = new();
        RecordingSink sink = new("sink");
        RpcEventHub.Builder events = new RpcEventHub.Builder().AddSink(sink);

        Assert.IsTrue(new RpcOptions.Builder().UseEvents(events).UseTimeProvider(time).TryBuild(out RpcOptions? options, out _));

        options.Events.Emit(new RpcEvent(new RpcEventId(60_000), RpcEventLevel.Warning, RpcEventCategory.Consumer));
        Assert.AreEqual(time.GetUtcNow(), sink.Log[0].Timestamp);
        AssertUntouched(events);
    }

    [TestMethod]
    public void ReusedOptionsBuilder_WithChangedClock_BuildsOnEachClock()
    {
        ManualTimeProvider first = new();
        ManualTimeProvider second = new();
        second.Advance(TimeSpan.FromDays(1));
        RecordingSink sink = new("sink");
        RpcOptions.Builder builder = new RpcOptions.Builder().UseEvents(new RpcEventHub.Builder().AddSink(sink));

        Assert.IsTrue(builder.UseTimeProvider(first).TryBuild(out RpcOptions? a, out IReadOnlyList<string> errorsA), string.Join(" | ", errorsA));
        Assert.IsTrue(builder.UseTimeProvider(second).TryBuild(out RpcOptions? b, out IReadOnlyList<string> errorsB), string.Join(" | ", errorsB));

        EmitConsumerEvent(a.Events);
        EmitConsumerEvent(b.Events);
        Assert.AreEqual(first.GetUtcNow(), sink.Log[0].Timestamp);
        Assert.AreEqual(second.GetUtcNow(), sink.Log[1].Timestamp);
    }

    [TestMethod]
    public void SharedHubBuilder_TwoOptionsBuilders_EachUseTheirOwnClock()
    {
        ManualTimeProvider first = new();
        ManualTimeProvider second = new();
        second.Advance(TimeSpan.FromDays(1));
        RecordingSink sink = new("sink");
        RpcEventHub.Builder shared = new RpcEventHub.Builder().AddSink(sink);

        Assert.IsTrue(new RpcOptions.Builder().UseEvents(shared).UseTimeProvider(first).TryBuild(out RpcOptions? a, out _));
        Assert.IsTrue(new RpcOptions.Builder().UseEvents(shared).UseTimeProvider(second).TryBuild(out RpcOptions? b, out _));

        EmitConsumerEvent(a.Events);
        EmitConsumerEvent(b.Events);
        Assert.AreEqual(first.GetUtcNow(), sink.Log[0].Timestamp);
        Assert.AreEqual(second.GetUtcNow(), sink.Log[1].Timestamp);
        AssertUntouched(shared);
    }

    [TestMethod]
    public void HubBuilderWithExplicitSystemClock_AndOtherOptionsTime_IsAnError()
    {
        RpcEventHub.Builder events = new RpcEventHub.Builder().UseTimeProvider(TimeProvider.System);

        Assert.IsFalse(new RpcOptions.Builder().UseEvents(events).UseTimeProvider(new ManualTimeProvider())
            .TryBuild(out _, out IReadOnlyList<string> errors));
        Assert.HasCount(1, errors);
        StringAssert.StartsWith(errors[0], "Events uses a different TimeProvider from Time.");
    }

    [TestMethod]
    public void HubBuilderWithExplicitSystemClock_AndSystemOptionsTime_IsAccepted()
    {
        RpcEventHub.Builder events = new RpcEventHub.Builder().UseTimeProvider(TimeProvider.System);

        Assert.IsTrue(new RpcOptions.Builder().UseEvents(events).TryBuild(out _, out IReadOnlyList<string> errors));
        Assert.IsEmpty(errors);
    }

    private static void EmitConsumerEvent(RpcEventHub hub) =>
        Assert.IsTrue(hub.Emit(new RpcEvent(new RpcEventId(60_000), RpcEventLevel.Warning, RpcEventCategory.Consumer)));

    private static void AssertUntouched(RpcEventHub.Builder events)
    {
        Assert.AreSame(TimeProvider.System, events.Time);
        Assert.IsFalse(events.TimeSet);
    }

    [TestMethod]
    public void HubBuilderWithSameTime_IsAccepted()
    {
        ManualTimeProvider time = new();

        Assert.IsTrue(new RpcOptions.Builder()
            .UseTimeProvider(time)
            .UseEvents(new RpcEventHub.Builder().UseTimeProvider(time))
            .TryBuild(out _, out IReadOnlyList<string> errors));
        Assert.IsEmpty(errors);
    }

    [TestMethod]
    public void HubBuilderWithDifferentTime_IsAnError_AndLeftUnchanged()
    {
        ManualTimeProvider optionsTime = new();
        ManualTimeProvider hubTime = new();
        RpcEventHub.Builder events = new RpcEventHub.Builder().UseTimeProvider(hubTime);

        bool built = new RpcOptions.Builder().UseTimeProvider(optionsTime).UseEvents(events).TryBuild(out RpcOptions? options, out IReadOnlyList<string> errors);

        Assert.IsFalse(built);
        Assert.IsNull(options);
        Assert.HasCount(1, errors);
        StringAssert.StartsWith(errors[0], "Events uses a different TimeProvider from Time.");
        Assert.AreSame(hubTime, events.Time);
    }

    [TestMethod]
    public void HubBuilderWithCustomTime_AndDefaultOptionsTime_IsAnError()
    {
        RpcEventHub.Builder events = new RpcEventHub.Builder().UseTimeProvider(new ManualTimeProvider());

        Assert.IsFalse(new RpcOptions.Builder().UseEvents(events).TryBuild(out _, out IReadOnlyList<string> errors));
        Assert.HasCount(1, errors);
    }

    [TestMethod]
    public void FailedBuild_DoesNotTouchTheHubBuilder()
    {
        ManualTimeProvider time = new();
        RpcEventHub.Builder events = new();

        Assert.IsFalse(new RpcOptions.Builder().UseEvents(events).UseTimeProvider(time).UsePool(null!).TryBuild(out _, out _));
        AssertUntouched(events);
    }

    [TestMethod]
    public void EachSuccessfulBuild_BuildsANewHub()
    {
        RpcOptions.Builder builder = new RpcOptions.Builder().UseEvents(new RpcEventHub.Builder());

        Assert.IsTrue(builder.TryBuild(out RpcOptions? first, out _));
        Assert.IsTrue(builder.TryBuild(out RpcOptions? second, out _));
        Assert.AreNotSame(first.Events, second.Events);
    }

    [TestMethod]
    public void RandomInvalidSettings_NeverThrow()
    {
        Random random = new(20261125);
        RpcProfile?[] profiles = [RpcProfile.Strict, RpcProfile.Compatible, RpcProfile.Permissive, null, RpcProfile.Strict with { AllowNullId = true }];
        int[] numbers = [int.MinValue, -1, 0, 1, 2, 31, 64, 1 << 20, (1 << 30) - 1, 1 << 30, int.MaxValue];
        TimeSpan[] spans = [TimeSpan.MinValue, TimeSpan.FromTicks(-1), TimeSpan.Zero, TimeSpan.FromSeconds(1), Timeout.InfiniteTimeSpan, TimeSpan.MaxValue];

        int Pick() => numbers[random.Next(numbers.Length)];
        TimeSpan PickSpan() => spans[random.Next(spans.Length)];
        RpcParserLimits PickLimits() => new()
        {
            MaxPayloadBytes = Pick(), MaxArenaBytes = Pick(), MaxDepth = Pick(), MaxDepthCeiling = Pick(), MaxBatchItems = Pick(),
            MaxMembersPerObject = Pick(), MaxMapEntries = Pick(), MaxNestedDocuments = Pick(), MaxInjectedJsonBytes = Pick(),
            MaxIdBytes = Pick(), MaxMethodBytes = Pick(), MaxParams = Pick(), MaxFieldsPerMessage = Pick(), MaxKeyBytes = Pick(),
        };
        RpcParserOptions? PickParser() => random.Next(8) == 0 ? null : new RpcParserOptions
        {
            Profile = profiles[random.Next(profiles.Length)]!,
            Dialect = (RpcDialect)random.Next(256),
            Limits = PickLimits(),
            Evm = EvmLimits.Default with { MaxBlobs = Pick() },
        };

        for (int i = 0; i < 2_000; i++)
        {
            RpcIngestOptions? ingest = random.Next(8) == 0 ? null : new RpcIngestOptions
            {
                InitialBufferBytes = Pick(), TrustDeclaredLengthUpTo = Pick(), MaxReadDuration = PickSpan(),
                MinDataRateBytesPerSecond = Pick(), DataRateGracePeriod = PickSpan(),
            };
            RpcOptions.Builder builder = new RpcOptions.Builder()
                .UseRequest(PickParser()!).UseResponse(PickParser()!).UseIngest(ingest!)
                .UsePool(random.Next(8) == 0 ? null! : RpcBufferPool.Shared)
                .UseTimeProvider(random.Next(8) == 0 ? null! : TimeProvider.System);

            bool built = builder.TryBuild(out RpcOptions? options, out IReadOnlyList<string> errors);

            Assert.AreEqual(built, options is not null);
            Assert.AreEqual(built, errors.Count == 0);
        }
    }
}
