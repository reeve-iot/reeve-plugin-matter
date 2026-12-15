using System.Reflection;
using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Reeve.Contracts.Devices.Canonical;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;
using Reeve.PluginAbstractions.Repairs;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterTimedInvokeAndPushFreshnessTests
{
    private const string AdapterType = "matter";
    private const string LinkInstance = "test";

    private static string EventAddress =>
        AdapterLinkAddresses.MatterClusterEvent(AdapterType, LinkInstance);

    private static string SubscribeAddress =>
        AdapterLinkAddresses.MatterClusterSubscribe(AdapterType, LinkInstance);

    [Fact]
    public async Task DoorLock_LockCommand_CarriesTimedInvokeTimeout()
    {
        var harness = MatterStateHarness.Create();
        var command = new DeviceCommand(DeviceType.Lock, new[]
        {
            new DeviceCommandValue("lock.lockState", CapabilityKind.Enum, TokenValue: LockStateTokens.Locked),
        });

        await harness.Plugin.SendDeviceCommandAsync("7:1", command, CancellationToken.None);

        var invoke = harness.Adapter.InvokeRequests.Should().ContainSingle().Subject;
        invoke.ClusterId.Should().Be(MatterClusterMapper.ClusterDoorLock);
        invoke.CommandId.Should().Be(0x00u, "LockDoor (0x00)");
        invoke.TimedInvokeTimeoutMs.Should().Be(10_000,
            "DoorLock commands are timed-invoke-mandatory per the Matter spec; 10 s window");
    }

    [Fact]
    public async Task DoorLock_UnlockCommand_CarriesTimedInvokeTimeout()
    {
        var harness = MatterStateHarness.Create();
        MatterPluginTestSeam.SeedAccumulatorCluster(harness.Plugin, "7:1", MatterClusterMapper.ClusterDoorLock, """{"65532": 1}""");
        var command = new DeviceCommand(DeviceType.Lock, new[]
        {
            new DeviceCommandValue("lock.lockState", CapabilityKind.Enum, TokenValue: LockStateTokens.Unlocked),
        });

        await harness.Plugin.SendDeviceCommandAsync("7:1", command, CancellationToken.None);

        var invoke = harness.Adapter.InvokeRequests.Should().ContainSingle().Subject;
        invoke.ClusterId.Should().Be(MatterClusterMapper.ClusterDoorLock);
        invoke.CommandId.Should().Be(0x01u, "UnlockDoor (0x01)");
        invoke.TimedInvokeTimeoutMs.Should().Be(10_000);
    }

    [Fact]
    public async Task OnOff_ToggleOn_TimedInvokeTimeout_IsNull()
    {
        var harness = MatterStateHarness.Create();
        var command = new DeviceCommand(DeviceType.Switch, new[]
        {
            new DeviceCommandValue("switch.channels[0].isOn", CapabilityKind.Toggle, BoolValue: true),
        });

        await harness.Plugin.SendDeviceCommandAsync("42:1", command, CancellationToken.None);

        var invoke = harness.Adapter.InvokeRequests.Should().ContainSingle().Subject;
        invoke.ClusterId.Should().Be(MatterClusterMapper.ClusterOnOff);
        invoke.TimedInvokeTimeoutMs.Should().BeNull(
            "OnOff commands are not timed-invoke-mandatory; only DoorLock requires this");
    }

    [Fact]
    public async Task SubscribeNodeAsync_PublishesOneWildcardSubscribe_PerNode()
    {
        var harness = MatterStateHarness.Create();
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");
        var node = harness.MakeNode(0xAB);

        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Test Node", CancellationToken.None);

        harness.Adapter.SubscribeRequests.Should().ContainSingle(
            "discovery should send exactly one wildcard subscribe per node, not one per cluster");

        var sub = harness.Adapter.SubscribeRequests[0];
        sub.NodeId.Should().Be(0xABul);
        sub.EndpointId.Should().Be(MatterWildcard.EndpointId, "wildcard endpoint sentinel");
        sub.ClusterId.Should().Be(MatterWildcard.ClusterId, "wildcard cluster sentinel");
        sub.AttributeIds.Should().BeNull("null = subscribe to all attributes");
        sub.IncludeEvents.Should().BeTrue("wildcard subscribe must also capture cluster events");
    }

    [Fact]
    public async Task SubscribeNodeAsync_MultipleClusterNode_StillOneSingleSubscribe()
    {
        var harness = MatterStateHarness.Create();
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterLevelControl, """{"0": 128}""");
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterColorControl, """{"1": 1}""");
        var node = harness.MakeNode(0xCC);

        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Multi-Cluster", CancellationToken.None);

        harness.Adapter.SubscribeRequests.Should().ContainSingle(
            "even a multi-cluster node must get exactly one wildcard subscribe");
    }

    [Fact]
    public async Task AttributeReport_RefreshesPushFreshness_ForNode()
    {
        var (plugin, timeProvider, connection) = CreateWithManualTime();
        var nodeId = 0xBBul;

        var evt = new MatterClusterSubscribeEvent(
            CorrelationId: Guid.NewGuid(), SubscriptionId: 1, NodeId: nodeId,
            EndpointId: 1, ClusterId: MatterClusterMapper.ClusterOnOff,
            AttributeId: 0, ValueJson: "true", Timestamp: DateTimeOffset.UtcNow);
        await MatterPluginTestSeam.DispatchAsync(plugin, SubscribeAddress, TestWire.Serialize(evt));

        var freshness = GetNodePushFreshness(plugin, nodeId);
        freshness.Should().NotBeNull("attribute report must update push freshness");
        freshness.Should().BeCloseTo(timeProvider.GetUtcNow(), TimeSpan.FromSeconds(5));

        await plugin.DisposeAsync();
    }

    [Fact]
    public async Task ClusterEvent_RefreshesPushFreshness()
    {
        var (plugin, timeProvider, connection) = CreateWithManualTime();
        var nodeId = 0xEEul;

        var clusterEvent = new MatterClusterEventReceived(
            CorrelationId: Guid.Empty, NodeId: nodeId, EndpointId: 1,
            ClusterId: MatterClusterMapper.ClusterDoorLock, EventId: 0x01,
            EventNumber: 7, Priority: 1, PayloadJson: null, Timestamp: DateTimeOffset.UtcNow);
        await MatterPluginTestSeam.DispatchAsync(plugin, EventAddress, TestWire.Serialize(clusterEvent));

        var freshness = GetNodePushFreshness(plugin, nodeId);
        freshness.Should().NotBeNull("a cluster event must update push freshness");
        freshness.Should().BeCloseTo(timeProvider.GetUtcNow(), TimeSpan.FromSeconds(5));

        await plugin.DisposeAsync();
    }

    [Fact]
    public async Task PollLoop_SkipsNode_WhenPushFreshWithinWindow()
    {
        var harness = MatterStateHarness.Create();
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");
        var node = harness.MakeNode(0x55);

        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None);

        var recentFreshness = DateTimeOffset.UtcNow.AddMinutes(-9);
        SetNodePushFreshness(harness.Plugin, node.NodeId, recentFreshness);

        var readsBefore = harness.Adapter.ReadRequests.Count;

        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None, skipIfFresh: true);

        harness.Adapter.ReadRequests.Count.Should().Be(readsBefore,
            "a node whose push activity is within the freshness window (and has a cached snapshot) must be skipped by the poll");
    }

    [Fact]
    public async Task PollLoop_PollsNode_WhenPushFreshnessExpired()
    {
        var harness = MatterStateHarness.Create();
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");
        var node = harness.MakeNode(0x66);

        var staleFreshness = DateTimeOffset.UtcNow.AddMinutes(-11);
        SetNodePushFreshness(harness.Plugin, node.NodeId, staleFreshness);

        var readsBefore = harness.Adapter.ReadRequests.Count;

        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None, skipIfFresh: true);

        harness.Adapter.ReadRequests.Count.Should().BeGreaterThan(readsBefore,
            "a node outside the freshness window must be polled");
    }

    [Fact]
    public async Task PollLoop_NodeWithNoPushFreshness_IsPolled()
    {
        var harness = MatterStateHarness.Create();
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");
        var node = harness.MakeNode(0x77);

        var readsBefore = harness.Adapter.ReadRequests.Count;

        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None, skipIfFresh: true);

        harness.Adapter.ReadRequests.Count.Should().BeGreaterThan(readsBefore,
            "a node with no push freshness record must be polled");
    }

    [Fact]
    public async Task PollLoop_StaleNode_TriggersResubscribe()
    {
        var harness = MatterStateHarness.Create();
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");
        var node = harness.MakeNode(0x88);
        SetNodePushFreshness(harness.Plugin, node.NodeId, DateTimeOffset.UtcNow.AddMinutes(-11));

        var subsBefore = harness.Adapter.SubscribeRequests.Count;

        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None, skipIfFresh: true);

        harness.Adapter.SubscribeRequests.Count.Should().BeGreaterThan(subsBefore,
            "polling a stale node must also re-establish the push subscription");
        var sub = harness.Adapter.SubscribeRequests.Last();
        sub.NodeId.Should().Be(0x88ul);
        sub.EndpointId.Should().Be(MatterWildcard.EndpointId);
        sub.ClusterId.Should().Be(MatterWildcard.ClusterId);
    }

    [Fact]
    public async Task PollLoop_ResubscribeThrottle_HoldsWithinFiveMinutes()
    {
        var harness = MatterStateHarness.Create();
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");
        var node = harness.MakeNode(0x99);
        SetNodePushFreshness(harness.Plugin, node.NodeId, DateTimeOffset.UtcNow.AddMinutes(-11));
        SetLastResubscribeTime(harness.Plugin, node.NodeId, DateTimeOffset.UtcNow.AddMinutes(-4));

        var subsBefore = harness.Adapter.SubscribeRequests.Count;

        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None, skipIfFresh: true);

        harness.Adapter.SubscribeRequests.Count.Should().Be(subsBefore,
            "resubscribe must be throttled to at most once per 5 minutes per node");
    }

    [Fact]
    public async Task PollLoop_ResubscribeThrottle_AllowsAfterFiveMinutes()
    {
        var harness = MatterStateHarness.Create();
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");
        var node = harness.MakeNode(0xAA);
        SetNodePushFreshness(harness.Plugin, node.NodeId, DateTimeOffset.UtcNow.AddMinutes(-11));
        SetLastResubscribeTime(harness.Plugin, node.NodeId, DateTimeOffset.UtcNow.AddMinutes(-6));

        var subsBefore = harness.Adapter.SubscribeRequests.Count;

        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None, skipIfFresh: true);

        harness.Adapter.SubscribeRequests.Count.Should().BeGreaterThan(subsBefore,
            "re-subscribe must be allowed once the 5-minute throttle window has elapsed");
    }

    [Fact]
    public async Task PollLoop_FreshNode_DoesNotResubscribe()
    {
        var harness = MatterStateHarness.Create();
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");
        var node = harness.MakeNode(0xBB);

        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None);

        SetNodePushFreshness(harness.Plugin, node.NodeId, DateTimeOffset.UtcNow.AddMinutes(-1));

        var subsBefore = harness.Adapter.SubscribeRequests.Count;

        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None, skipIfFresh: true);

        harness.Adapter.SubscribeRequests.Count.Should().Be(subsBefore,
            "a fresh node must not trigger a resubscribe — its subscription is alive");
    }

    [Fact]
    public async Task ClusterEvent_Delivered_DoesNotEmitStateChange()
    {
        var connection = new FakeAdapterLink();
        var sink = NSubstitute.Substitute.For<IDeviceEventSink>();
        var plugin = CreatePluginWithConnectionAndSink(connection, sink);
        await plugin.StartAsync(CancellationToken.None);

        var clusterEvent = new MatterClusterEventReceived(
            CorrelationId: Guid.Empty, NodeId: 0x10ul, EndpointId: 1,
            ClusterId: MatterClusterMapper.ClusterDoorLock, EventId: 2,
            EventNumber: 99, Priority: 2, PayloadJson: null, Timestamp: DateTimeOffset.UtcNow);

        await MatterPluginTestSeam.DispatchAsync(plugin, EventAddress, TestWire.Serialize(clusterEvent));

        await sink.DidNotReceive().DeviceStateChangedAsync(
            Arg.Any<string>(), Arg.Any<CanonicalDevice>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
        await sink.DidNotReceive().DeviceStateChangedAsync(
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());

        await plugin.DisposeAsync();
    }

    private static (MatterPlugin plugin, ManualTimeProvider timeProvider, FakeAdapterLink connection)
        CreateWithManualTime()
    {
        var connection = new FakeAdapterLink();
        var timeProvider = new ManualTimeProvider();
        var plugin = CreatePluginWithConnectionAndSink(connection, NSubstitute.Substitute.For<IDeviceEventSink>(),
            timeProvider: timeProvider);

        MatterPluginTestSeam.InjectConnection(plugin, connection);

        return (plugin, timeProvider, connection);
    }

    private static MatterPlugin CreatePluginWithConnection(FakeAdapterLink connection)
        => CreatePluginWithConnectionAndSink(connection, NSubstitute.Substitute.For<IDeviceEventSink>());

    private static MatterPlugin CreatePluginWithConnectionAndSink(
        FakeAdapterLink connection, IDeviceEventSink sink,
        TimeProvider? timeProvider = null)
    {
        var host = Substitute.For<IPluginHostServices>();
        host.Logger.Returns(NullLogger.Instance);
        host.AuditSink.Returns(Substitute.For<IPluginAuditSink>());
        host.WithObjectStorage(new FakeObjectStorage());
        host.WithAdapterLink(connection);
        host.DeviceEvents.Returns(sink);
        var issueReg = Substitute.For<IPluginIssueRegistry>();
        issueReg.RaiseIssueAsync(
            Arg.Any<string>(), Arg.Any<IssueSeverity>(), Arg.Any<string>(),
            Arg.Any<string?>(), Arg.Any<string?>(),
            Arg.Any<IReadOnlyDictionary<string, object?>?>(),
            Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        issueReg.ClearIssueAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        host.IssueRegistry.Returns(issueReg);

        var config = new Dictionary<string, string>();

        return new MatterPlugin(Guid.NewGuid(), config, host, timeProvider);
    }

    private static readonly FieldInfo NodePushFreshnessField =
        typeof(MatterPlugin).GetField("_nodePushFreshness",
            BindingFlags.NonPublic | BindingFlags.Instance)!;

    private static readonly FieldInfo LastResubscribeField =
        typeof(MatterPlugin).GetField("_lastResubscribeAt",
            BindingFlags.NonPublic | BindingFlags.Instance)!;

    private static DateTimeOffset? GetNodePushFreshness(MatterPlugin plugin, ulong nodeId)
    {
        var dict = (System.Collections.Concurrent.ConcurrentDictionary<ulong, DateTimeOffset>?)
            NodePushFreshnessField.GetValue(plugin);
        return dict is not null && dict.TryGetValue(nodeId, out var v) ? v : null;
    }

    private static void SetNodePushFreshness(MatterPlugin plugin, ulong nodeId, DateTimeOffset value)
    {
        var dict = (System.Collections.Concurrent.ConcurrentDictionary<ulong, DateTimeOffset>?)
            NodePushFreshnessField.GetValue(plugin);
        dict?.AddOrUpdate(nodeId, value, (_, _) => value);
    }

    private static void SetLastResubscribeTime(MatterPlugin plugin, ulong nodeId, DateTimeOffset value)
    {
        var dict = (System.Collections.Concurrent.ConcurrentDictionary<ulong, DateTimeOffset>?)
            LastResubscribeField.GetValue(plugin);
        dict?.AddOrUpdate(nodeId, value, (_, _) => value);
    }
}

internal sealed class ManualTimeProvider : TimeProvider
{
    private readonly object _gate = new();
    private DateTimeOffset _utcNow = DateTimeOffset.UtcNow;
    private readonly List<ScheduledTimer> _timers = new();
    private readonly List<(TimeSpan DueTime, TaskCompletionSource Scheduled)> _scheduleWaiters = new();

    public override DateTimeOffset GetUtcNow()
    {
        lock (_gate) return _utcNow;
    }

    public int TimerCount { get { lock (_gate) return _timers.Count; } }

    public Task WhenTimerScheduledAsync(TimeSpan dueTime)
    {
        lock (_gate)
        {
            if (_timers.Any(t => t.DueTime == dueTime && t.DueAt is not null)) return Task.CompletedTask;
            var waiter = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _scheduleWaiters.Add((dueTime, waiter));
            return waiter.Task;
        }
    }

    public void Advance(TimeSpan amount)
    {
        DateTimeOffset target;
        lock (_gate)
        {
            _utcNow = _utcNow.Add(amount);
            target = _utcNow;
        }
        FireDueTimers(target);
    }

    public void SetUtcNow(DateTimeOffset value)
    {
        lock (_gate) _utcNow = value;
        FireDueTimers(value);
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new ScheduledTimer(this, callback, state, dueTime, period);
        List<TaskCompletionSource> scheduled;
        lock (_gate)
        {
            if (dueTime != Timeout.InfiniteTimeSpan)
                timer.DueAt = _utcNow + dueTime;
            _timers.Add(timer);
            scheduled = timer.DueAt is null
                ? []
                : _scheduleWaiters.Where(w => w.DueTime == dueTime).Select(w => w.Scheduled).ToList();
            _scheduleWaiters.RemoveAll(w => scheduled.Contains(w.Scheduled));
        }
        foreach (var waiter in scheduled) waiter.TrySetResult();
        return timer;
    }

    private void FireDueTimers(DateTimeOffset now)
    {
        while (true)
        {
            ScheduledTimer? next = null;
            lock (_gate)
            {
                foreach (var t in _timers)
                {
                    if (t.DueAt is { } due && due <= now && (next is null || due < next.DueAt))
                        next = t;
                }
                if (next is null) return;

                next.DueAt = next.Period != Timeout.InfiniteTimeSpan && next.Period > TimeSpan.Zero
                    ? next.DueAt!.Value + next.Period
                    : null;
            }
            next.Fire();
        }
    }

    private void Remove(ScheduledTimer timer)
    {
        lock (_gate) _timers.Remove(timer);
    }

    private sealed class ScheduledTimer : ITimer
    {
        private readonly ManualTimeProvider _owner;
        private readonly TimerCallback _callback;
        private readonly object? _state;

        public TimeSpan DueTime { get; }
        public TimeSpan Period { get; private set; }
        public DateTimeOffset? DueAt { get; set; }

        public ScheduledTimer(
            ManualTimeProvider owner, TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            _owner = owner;
            _callback = callback;
            _state = state;
            DueTime = dueTime;
            Period = period;
        }

        public void Fire() => _callback(_state);

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (_owner._gate)
            {
                Period = period;
                DueAt = dueTime == Timeout.InfiniteTimeSpan ? null : _owner._utcNow + dueTime;
            }
            return true;
        }

        public void Dispose() => _owner.Remove(this);
        public ValueTask DisposeAsync()
        {
            _owner.Remove(this);
            return ValueTask.CompletedTask;
        }
    }
}
