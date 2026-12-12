using System.Reflection;
using AwesomeAssertions;
using Reeve.Matter.Protocol;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterCheckinOverridesPushFreshnessTests
{
    private static readonly System.Text.Json.JsonSerializerOptions CheckinJsonOptions = new()
    {
        PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    private const string AdapterType = "matter";
    private const string LinkInstance = "test";

    private const ulong BalconyButton = 0x1163UL;

    [Fact]
    public async Task Checkin_OverridesPushFreshnessLeftByAnAbortedEstablish()
    {
        var harness = MatterStateHarness.CreateWithTime();
        var time = harness.Time!;

        await harness.DeliverSubscribeEventAsync(BalconyButton, 1, MatterClusterMapper.ClusterOnOff, 0, "true");
        harness.Adapter.SubscribeRequests.Clear();

        time.Advance(TimeSpan.FromMinutes(4.5));
        await DispatchCheckinAsync(harness, BalconyButton);

        harness.Adapter.SubscribeRequests.Should().Contain(r => r.NodeId == BalconyButton,
            "the device only sends a check-in when it has NO subscription with us, so it outranks a "
            + "freshness stamp that an aborted establish left behind — deferring to that stamp is what "
            + "left the button dead for two days");
    }

    [Fact]
    public async Task Checkin_DuringTheAdaptersOwnResubscribe_LeavesTheSubscribeToTheAdapter()
    {
        var harness = MatterStateHarness.CreateWithTime();

        await DispatchCheckinAsync(harness, BalconyButton, subscriptionReestablishing: true);

        harness.Adapter.SubscribeRequests.Should().BeEmpty(
            "the adapter's sustained subscription subscribes again on the wake by itself, so a second "
            + "subscribe would replace the one it is establishing");

        await DispatchCheckinAsync(harness, BalconyButton);

        harness.Adapter.SubscribeRequests.Should().Contain(r => r.NodeId == BalconyButton,
            "a check-in while the adapter holds a live subscription means the device lost it, and nothing "
            + "else will ask for a new one");
    }

    [Fact]
    public async Task PollTrigger_StillDefersToPushFreshness()
    {
        var harness = MatterStateHarness.CreateWithTime();
        var time = harness.Time!;
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": false}""");
        var node = harness.MakeNode(BalconyButton) with { IsIcd = true };

        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None);
        await harness.DeliverSubscribeEventAsync(BalconyButton, 1, MatterClusterMapper.ClusterOnOff, 0, "true");
        harness.Adapter.SubscribeRequests.Clear();

        time.Advance(TimeSpan.FromMinutes(4.5));
        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None, skipIfFresh: true);

        harness.Adapter.SubscribeRequests.Should().BeEmpty(
            "reports are arriving and nothing contradicts them; each resubscribe makes the device replay "
            + "its whole event buffer, so the poll must not churn a node that looks alive");
    }

    [Fact]
    public async Task PollAttempt_DoesNotStarveTheCheckinTrigger()
    {
        var harness = MatterStateHarness.CreateWithTime();
        var time = harness.Time!;

        await DispatchCheckinAsync(harness, BalconyButton);
        harness.Adapter.SubscribeRequests.Clear();

        time.Advance(TimeSpan.FromMinutes(4.5));
        await DispatchCheckinAsync(harness, BalconyButton);

        harness.Adapter.SubscribeRequests.Should().Contain(r => r.NodeId == BalconyButton,
            "a LIT ICD checks in roughly every 4.5 min, just inside the 5 min throttle the poll loop had "
            + "already consumed — so the only trigger that fires while the device is awake never ran at all");
    }

    [Fact]
    public async Task CheckinBurst_IsStillThrottled()
    {
        var harness = MatterStateHarness.CreateWithTime();
        var time = harness.Time!;

        await DispatchCheckinAsync(harness, BalconyButton);
        harness.Adapter.SubscribeRequests.Clear();

        time.Advance(TimeSpan.FromSeconds(5));
        await DispatchCheckinAsync(harness, BalconyButton);
        time.Advance(TimeSpan.FromSeconds(5));
        await DispatchCheckinAsync(harness, BalconyButton);

        harness.Adapter.SubscribeRequests.Should().BeEmpty(
            "check-ins seconds apart are the same active window; resubscribing on each one would replay "
            + "the node's event buffer over and over");
    }

    [Fact]
    public async Task RunOfCheckins_IsEscalatedToWarning()
    {
        var log = new LevelRecordingLogger();
        var harness = MatterStateHarness.CreateWithTime(log);
        var time = harness.Time!;

        for (var i = 0; i < 3; i++)
        {
            await DispatchCheckinAsync(harness, BalconyButton);
            await harness.DeliverSubscribeEventAsync(BalconyButton, 1, MatterClusterMapper.ClusterOnOff, 0, "true");
            time.Advance(TimeSpan.FromMinutes(4.5));
        }

        log.Warnings().Should().Contain(m => m.Contains(BalconyButton.ToString()),
            "a node repeating 'I have no subscription with you' every few minutes is losing every push event "
            + "it produces — that has to be visible without anyone thinking to read the adapter's log");
    }

    [Fact]
    public async Task RunOfFlaggedCheckins_WithNoProofBetween_IsEscalatedToWarning()
    {
        var log = new LevelRecordingLogger();
        var harness = MatterStateHarness.CreateWithTime(log);
        var time = harness.Time!;

        for (var i = 0; i < 3; i++)
        {
            await DispatchCheckinAsync(harness, BalconyButton, subscriptionReestablishing: true);
            time.Advance(TimeSpan.FromMinutes(4.5));
        }

        harness.Adapter.SubscribeRequests.Should().BeEmpty(
            "the adapter owns the subscribe while its sustained subscription is not live");
        log.Warnings().Should().Contain(m => m.Contains(BalconyButton.ToString()),
            "an adapter that never re-establishes after a check-in leaves the node without a subscription, "
            + "and a flagged check-in is the only signal the plugin gets");
    }

    [Fact]
    public async Task RunOfCheckins_HoursApart_WithNoProofBetween_IsEscalatedToWarning()
    {
        var log = new LevelRecordingLogger();
        var harness = MatterStateHarness.CreateWithTime(log);
        var time = harness.Time!;

        for (var i = 0; i < 3; i++)
        {
            await DispatchCheckinAsync(harness, BalconyButton, subscriptionReestablishing: true);
            time.Advance(TimeSpan.FromHours(2));
        }

        log.Warnings().Should().Contain(m => m.Contains(BalconyButton.ToString()),
            "a device with a long idle mode checks in rarely, and three wakes without a subscription "
            + "are as much a loss of its push events as three wakes minutes apart");
    }

    [Fact]
    public async Task RunOfFlaggedCheckins_EachFollowedByProof_NeverRaisesTheAlarm()
    {
        var log = new LevelRecordingLogger();
        var harness = MatterStateHarness.CreateWithTime(log);
        var time = harness.Time!;

        for (var i = 0; i < 6; i++)
        {
            await DispatchCheckinAsync(harness, BalconyButton, subscriptionReestablishing: true);
            time.Advance(TimeSpan.FromSeconds(10));
            await harness.DeliverSubscribeEventAsync(BalconyButton, 1, MatterClusterMapper.ClusterOnOff, 0, "true");
            time.Advance(TimeSpan.FromMinutes(4.5));
        }

        log.Warnings().Should().NotContain(m => m.Contains(BalconyButton.ToString()),
            "a sleepy device checks in on every wake and the adapter re-subscribes each time; that is the "
            + "healthy case and must stay quiet");
    }

    [Fact]
    public async Task CheckinFrameFromAnOlderAdapter_WithoutTheFlag_LeavesTheSubscribeToThePlugin()
    {
        var harness = MatterStateHarness.CreateWithTime();
        var payload = $$"""
            {"correlationId":"00000000-0000-0000-0000-000000000000","nodeId":{{BalconyButton}},"icdCounter":1,"timestamp":"2026-08-12T09:00:00.000Z"}
            """;

        await MatterPluginTestSeam.DispatchAsync(
            harness.Plugin, AdapterLinkAddresses.MatterIcdCheckin(AdapterType, LinkInstance), payload);

        harness.Adapter.SubscribeRequests.Should().Contain(r => r.NodeId == BalconyButton,
            "an adapter that predates the flag subscribes nothing itself on a check-in, so the plugin must");
    }

    [Fact]
    public async Task HealthyNode_PolledRepeatedly_NeverRaisesTheAlarm()
    {
        var log = new LevelRecordingLogger();
        var harness = MatterStateHarness.CreateWithTime(log);
        var time = harness.Time!;
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": false}""");
        var node = harness.MakeNode(BalconyButton) with { IsIcd = true };

        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None);

        for (var elapsed = TimeSpan.Zero; elapsed < TimeSpan.FromHours(2); elapsed += TimeSpan.FromSeconds(45))
        {
            time.Advance(TimeSpan.FromSeconds(45));
            await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None, skipIfFresh: true);
            await harness.DeliverSubscribeEventAsync(BalconyButton, 1, MatterClusterMapper.ClusterOnOff, 0, "true");
        }

        log.Warnings().Should().NotContain(m => m.Contains(BalconyButton.ToString()),
            "an alarm that fires on healthy nodes is an alarm nobody reads — and it is precisely the "
            + "poll-driven resubscribe churn that every node on the fabric shows all day long");
    }

    private static Task DispatchCheckinAsync(
        MatterStateHarness harness, ulong nodeId, bool subscriptionReestablishing = false)
    {
        var evt = new MatterIcdCheckinEvent(
            CorrelationId: Guid.Empty,
            NodeId: nodeId,
            IcdCounter: 1u,
            Timestamp: harness.Time?.GetUtcNow() ?? DateTimeOffset.UtcNow,
            SubscriptionReestablishing: subscriptionReestablishing);
        var address = AdapterLinkAddresses.MatterIcdCheckin(AdapterType, LinkInstance);
        var payload = System.Text.Json.JsonSerializer.Serialize(evt, CheckinJsonOptions);
        return MatterPluginTestSeam.DispatchAsync(harness.Plugin, address, payload);
    }

    private sealed class LevelRecordingLogger : Microsoft.Extensions.Logging.ILogger
    {
        private readonly List<(Microsoft.Extensions.Logging.LogLevel Level, string Message)> _entries = new();
        private readonly object _gate = new();

        public IReadOnlyList<string> Warnings()
        {
            lock (_gate)
                return _entries
                    .Where(e => e.Level >= Microsoft.Extensions.Logging.LogLevel.Warning)
                    .Select(e => e.Message)
                    .ToList();
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;

        public void Log<TState>(
            Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId,
            TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            LoggedSecrets.Check(state);
            lock (_gate)
                _entries.Add((logLevel, formatter(state, exception)));
        }
    }
}
