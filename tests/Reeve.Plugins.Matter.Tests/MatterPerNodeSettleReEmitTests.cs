using System.Collections.Concurrent;
using System.Text.Json;
using AwesomeAssertions;
using Reeve.Adapters.Protocol;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;
using Reeve.Plugins.Matter;
using NSubstitute;
using Reeve.PluginAbstractions.Repairs;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterPerNodeSettleReEmitTests
{
    private const uint Descriptor = MatterClusterMapper.ClusterDescriptor;
    private const uint PowerSource = MatterClusterMapper.ClusterPowerSource;
    private const uint Thermostat = MatterClusterMapper.ClusterThermostat;

    private const ulong Healthy = 500UL;
    private const ulong Sleepy = 501UL;

    private static void ConfigureEveThermo(FakeMatterAdapter adapter)
    {
        adapter.SetClusterForEndpoint(0, Descriptor,
            $$"""{"0":[{"0":22,"1":1}],"1":[{{Descriptor}},{{PowerSource}}],"3":[1]}""");
        adapter.SetClusterForEndpoint(0, PowerSource, """{"12": 200, "14": 0}""");
        adapter.SetClusterForEndpoint(1, Descriptor,
            $$"""{"0":[{"0":769,"1":1}],"1":[{{Descriptor}},{{Thermostat}}]}""");
        adapter.SetClusterForEndpoint(1, Thermostat, """{"0": 2100}""");
    }

    private static Task<(MatterStateHarness Harness, PerNodeSender Sender)> AfterRestartAsync(
        params ulong[] nodeIds) => AfterRestartAsync(battery: true, nodeIds);

    private static void ConfigureMainsThermo(FakeMatterAdapter adapter)
    {
        adapter.ClearClusters();
        adapter.SetClusterForEndpoint(0, Descriptor,
            $$"""{"0":[{"0":22,"1":1}],"1":[{{Descriptor}}],"3":[1]}""");
        adapter.SetClusterForEndpoint(1, Descriptor,
            $$"""{"0":[{"0":769,"1":1}],"1":[{{Descriptor}},{{Thermostat}}]}""");
        adapter.SetClusterForEndpoint(1, Thermostat, """{"0": 2100}""");
    }

    private static async Task<(MatterStateHarness Harness, PerNodeSender Sender)> AfterRestartAsync(
        bool battery, params ulong[] nodeIds)
    {
        var harness = MatterStateHarness.CreateWithTime();
        if (battery) ConfigureEveThermo(harness.Adapter);
        else ConfigureMainsThermo(harness.Adapter);
        foreach (var nodeId in nodeIds)
        {
            var node = harness.MakeNode(nodeId) with { UniqueId = $"unique-{nodeId}" };
            await harness.Plugin.FabricStore.SaveNodeAsync(node, CancellationToken.None);
            await harness.Plugin.EmitDiscoveryForNodeAsync(node, $"Thermo {nodeId}", CancellationToken.None);
        }

        MatterPluginTestSeam.ClearNodeBatteryTargets(harness.Plugin);
        var sender = new PerNodeSender(harness.Adapter);
        MatterPluginTestSeam.InjectCommandSender(harness.Plugin, sender);
        MatterPluginTestSeam.SetSessionReEmitBackoff(harness.Plugin, (_, _) => Task.CompletedTask);
        harness.Adapter.SubscribeRequests.Clear();
        harness.Sink.Discovered.Clear();
        return (harness, sender);
    }

    private static int Subscribes(MatterStateHarness harness, ulong nodeId) =>
        harness.Adapter.SubscribeRequests.Count(r => r.NodeId == nodeId);

    private static int Walks(MatterStateHarness harness, ulong nodeId) =>
        harness.Sink.Discovered.Count(d => d.SourceId == $"{nodeId}:1");

    private static Task RunSessionLoopAsync(MatterStateHarness harness) =>
        MatterPluginTestSeam.RunSessionEstablishedReEmit(
            harness.Plugin, MatterPluginTestSeam.SessionEpoch(harness.Plugin), CancellationToken.None);

    private static Task AdapterHeartbeatAsync(MatterStateHarness harness) =>
        harness.Plugin.IngestAdapterDataFrameAsync(MatterAdapterSessionFrames.DataKinds.AdapterHealth,
            JsonSerializer.Serialize(
                new AdapterHealthMessage("matter", "test", AdapterStatus.Online, "1.0.0",
                    Capabilities: Array.Empty<string>(), Timestamp: harness.Time!.GetUtcNow()),
                WireJson.ReflectionPayloadOptions));

    private static async Task PollAfterAsync(MatterStateHarness harness, TimeSpan elapsed)
    {
        harness.Time!.Advance(elapsed);
        await harness.Plugin.PollOnceAsync(CancellationToken.None);
    }

    [Fact]
    public async Task SessionLoop_AnUnreachableBatteryNode_DoesNotReSubscribeTheHealthyOnes()
    {
        var (harness, sender) = await AfterRestartAsync(Healthy, Sleepy);
        sender.Silent.Add(Sleepy);

        await RunSessionLoopAsync(harness);

        Subscribes(harness, Healthy).Should().Be(1,
            "the healthy node settled on the first walk; a node that did not answer is no reason to subscribe it again");
        Subscribes(harness, Sleepy).Should().Be(1,
            "an unreachable node is handed to the unreachable backoff, not retried back to back in the fast loop");
        MatterPluginTestSeam.StoredNodesInterviewed(harness.Plugin).Should().BeFalse(
            "the sleepy node never established its battery, so the fleet is not fully settled");
    }

    [Fact]
    public async Task SessionLoop_ARetryWalksOnlyTheNodeThatFailed()
    {
        var (harness, sender) = await AfterRestartAsync(Healthy, Sleepy);
        sender.Failing.Add(Sleepy);
        MatterPluginTestSeam.ClearAccumulator(harness.Plugin, $"{Sleepy}:1");
        MatterPluginTestSeam.SetSessionReEmitBackoff(harness.Plugin, (_, _) =>
        {
            sender.Failing.Clear();
            return Task.CompletedTask;
        });

        await RunSessionLoopAsync(harness);

        MatterPluginTestSeam.StoredNodesInterviewed(harness.Plugin).Should().BeTrue(
            "the node that failed transiently is retried and settles");
        Subscribes(harness, Healthy).Should().Be(1,
            "only the node that failed is walked again; the settled one keeps the subscription it has");
        Subscribes(harness, Sleepy).Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task PollRetry_AnUnreachableNode_IsRetriedOnTheBackoff_AndNeverRewalksTheFleet()
    {
        var (harness, sender) = await AfterRestartAsync(Healthy, Sleepy);
        sender.Silent.Add(Sleepy);
        await RunSessionLoopAsync(harness);
        harness.Sink.Discovered.Clear();

        await PollAfterAsync(harness, TimeSpan.FromSeconds(50));
        Walks(harness, Sleepy).Should().Be(1, "the unsettled node is retried by the poll");
        Walks(harness, Healthy).Should().Be(0, "a settled node is not walked again because another one is not");

        await PollAfterAsync(harness, TimeSpan.FromSeconds(50));
        Walks(harness, Sleepy).Should().Be(1, "the unreachable node is on its backoff, not on the 45 s tick");

        var subscribed = Subscribes(harness, Sleepy);
        await PollAfterAsync(harness, TimeSpan.FromSeconds(50));
        Subscribes(harness, Sleepy).Should().Be(subscribed,
            "the backoff expired, but the subscribe the session loop sent 150 s ago is not due for a retry: each "
            + "retry to a node that does not answer holds the adapter for its whole establish budget");

        var epoch = MatterPluginTestSeam.SessionEpoch(harness.Plugin);
        harness.Time!.Advance(TimeSpan.FromSeconds(200));
        await AdapterHeartbeatAsync(harness);
        await harness.Plugin.PollOnceAsync(CancellationToken.None);
        MatterPluginTestSeam.SessionEpoch(harness.Plugin).Should().Be(epoch,
            "the adapter kept sending its heartbeat, so a node that does not answer is no reconnect edge");
        Subscribes(harness, Sleepy).Should().BeGreaterThan(subscribed,
            "the backoff expired and the last subscribe is older than the resubscribe throttle");
        Walks(harness, Sleepy).Should().Be(1, "it answered nothing, so it is not described again");
        Walks(harness, Healthy).Should().Be(0);
    }

    private const string UnsettledIssue = "matter_reconnect_reemit_unsettled";

    private static Task<(MatterStateHarness Harness, PerNodeSender Sender)> HarnessAsync() =>
        AfterRestartAsync(Healthy, Sleepy);

    [Fact]
    public async Task The_unsettled_issue_is_raised_then_cleared_when_the_state_poll_settles_every_node()
    {
        var (harness, sender) = await HarnessAsync();
        sender.Offline = true;
        await RunSessionLoopAsync(harness);
        await harness.IssueRegistry.Received(1).RaiseIssueAsync(
            UnsettledIssue, Arg.Any<IssueSeverity>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string?>(),
            Arg.Any<IReadOnlyDictionary<string, object?>?>(), Arg.Any<CancellationToken>());
        await harness.IssueRegistry.DidNotReceive().ClearIssueAsync(UnsettledIssue, Arg.Any<CancellationToken>());

        sender.Offline = false;
        await PollAfterAsync(harness, TimeSpan.FromSeconds(50));

        MatterPluginTestSeam.StoredNodesInterviewed(harness.Plugin).Should().BeTrue();
        await harness.IssueRegistry.Received(1).ClearIssueAsync(UnsettledIssue, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_clear_that_failed_is_retried_by_the_next_settled_pass()
    {
        var (harness, sender) = await HarnessAsync();
        sender.Offline = true;
        await RunSessionLoopAsync(harness);
        harness.IssueRegistry.ClearIssueAsync(UnsettledIssue, Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromException(new InvalidOperationException("host unavailable")), _ => Task.CompletedTask);

        sender.Offline = false;
        await PollAfterAsync(harness, TimeSpan.FromSeconds(50));
        await PollAfterAsync(harness, TimeSpan.FromSeconds(50));

        await harness.IssueRegistry.Received(2).ClearIssueAsync(UnsettledIssue, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_raise_that_lands_after_the_nodes_settled_is_cleared_straight_away()
    {
        var (harness, sender) = await HarnessAsync();
        sender.Offline = true;
        harness.IssueRegistry.RaiseIssueAsync(
                UnsettledIssue, Arg.Any<IssueSeverity>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string?>(),
                Arg.Any<IReadOnlyDictionary<string, object?>?>(), Arg.Any<CancellationToken>())
            .Returns(async _ =>
            {
                sender.Offline = false;
                await PollAfterAsync(harness, TimeSpan.FromSeconds(50));
            });

        await RunSessionLoopAsync(harness);

        MatterPluginTestSeam.StoredNodesInterviewed(harness.Plugin).Should().BeTrue();
        await harness.IssueRegistry.Received().ClearIssueAsync(UnsettledIssue, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_settle_that_completes_inside_an_in_flight_raise_still_leaves_the_issue_cleared()
    {
        var (harness, sender) = await HarnessAsync();
        sender.Offline = true;
        var raised = false;
        var cleared = false;
        harness.IssueRegistry.RaiseIssueAsync(
                UnsettledIssue, Arg.Any<IssueSeverity>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string?>(),
                Arg.Any<IReadOnlyDictionary<string, object?>?>(), Arg.Any<CancellationToken>())
            .Returns(async _ =>
            {
                sender.Offline = false;
                await PollAfterAsync(harness, TimeSpan.FromSeconds(50));
                raised = true;
            });
        harness.IssueRegistry.ClearIssueAsync(UnsettledIssue, Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                if (raised) cleared = true;
                return Task.CompletedTask;
            });

        await RunSessionLoopAsync(harness);

        cleared.Should().BeTrue("a clear sent after the raise landed is the one that leaves the issue cleared");
    }

    [Fact]
    public async Task A_new_process_clears_an_issue_persisted_by_the_previous_one_on_its_first_settled_pass()
    {
        var (harness, _) = await HarnessAsync();

        await RunSessionLoopAsync(harness);

        MatterPluginTestSeam.StoredNodesInterviewed(harness.Plugin).Should().BeTrue();
        await harness.IssueRegistry.DidNotReceive().RaiseIssueAsync(
            UnsettledIssue, Arg.Any<IssueSeverity>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string?>(),
            Arg.Any<IReadOnlyDictionary<string, object?>?>(), Arg.Any<CancellationToken>());
        await harness.IssueRegistry.Received(1).ClearIssueAsync(UnsettledIssue, Arg.Any<CancellationToken>());

        await harness.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);
        await harness.IssueRegistry.Received(1).ClearIssueAsync(UnsettledIssue, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PollRetry_ANodeThatSettlesLater_StopsBeingRetried()
    {
        var (harness, sender) = await AfterRestartAsync(Healthy, Sleepy);
        sender.Silent.Add(Sleepy);
        await RunSessionLoopAsync(harness);
        harness.Sink.Discovered.Clear();

        sender.Silent.Clear();
        await PollAfterAsync(harness, TimeSpan.FromSeconds(50));
        var walkedOnWake = Walks(harness, Sleepy);
        walkedOnWake.Should().BeGreaterThan(0);
        MatterPluginTestSeam.StoredNodesInterviewed(harness.Plugin).Should().BeTrue(
            "its battery is established, so every stored node is settled");

        await PollAfterAsync(harness, TimeSpan.FromSeconds(50));
        await PollAfterAsync(harness, TimeSpan.FromSeconds(50));
        Walks(harness, Sleepy).Should().Be(walkedOnWake, "a settled node is not retried");
        Walks(harness, Healthy).Should().Be(0);
    }

    [Fact]
    public async Task PollRetry_AnEmptyAggregator_IsNotRewalkedWhileAnotherNodeIsUnreachable()
    {
        var (harness, sender) = await AfterRestartAsync(Sleepy);

        const ulong bridge = 502UL;
        harness.Adapter.ClearClusters();
        harness.Adapter.SetClusterForEndpoint(0, Descriptor, $$"""{"0":[{"0":22,"1":1}],"1":[{{Descriptor}}],"3":[1]}""");
        harness.Adapter.SetClusterForEndpoint(1, Descriptor, $$"""{"0":[{"0":14,"1":1}],"1":[{{Descriptor}}]}""");
        var node = harness.MakeNode(bridge) with { UniqueId = "unique-bridge" };
        await harness.Plugin.FabricStore.SaveNodeAsync(node, CancellationToken.None);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Bridge", CancellationToken.None);

        sender.Silent.Add(Sleepy);
        await RunSessionLoopAsync(harness);
        harness.Adapter.ReadRequests.Clear();

        await PollAfterAsync(harness, TimeSpan.FromSeconds(50));

        harness.Adapter.ReadRequests.Should().NotContain(r => r.NodeId == bridge && r.EndpointId == 0
                && r.ClusterId == Descriptor,
            "a bridge that settled is not interviewed again because another node is unreachable");
    }

    [Fact]
    public async Task AReconnect_StillWalksEveryNode_EvenAfterTheyHadSettled()
    {
        var (harness, _) = await AfterRestartAsync(Healthy, Sleepy);
        await RunSessionLoopAsync(harness);
        MatterPluginTestSeam.StoredNodesInterviewed(harness.Plugin).Should().BeTrue();
        harness.Adapter.SubscribeRequests.Clear();

        MatterPluginTestSeam.SimulatePollCommandPlaneDown(harness.Plugin);
        MatterPluginTestSeam.SimulatePollCommandPlaneReachable(harness.Plugin);
        await harness.Plugin.LastSessionEstablishedReEmit!;

        Subscribes(harness, Healthy).Should().BeGreaterThan(0,
            "a new reconnect is not a retry: the adapter may have lost every subscription");
        Subscribes(harness, Sleepy).Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task BootRace_NoSessionOnTheBatterySelfHeal_IsRetriedByTheFastLoop()
    {
        var (harness, sender) = await AfterRestartAsync(Healthy, Sleepy);
        sender.Offline = true;
        MatterPluginTestSeam.SetSessionReEmitBackoff(harness.Plugin, (_, _) =>
        {
            sender.Offline = false;
            return Task.CompletedTask;
        });

        await RunSessionLoopAsync(harness);

        Subscribes(harness, Healthy).Should().BeGreaterThan(0,
            "NoSession is the adapter's failure, not the node's: the fast loop retries the nodes it could not reach");
        MatterPluginTestSeam.StoredNodesInterviewed(harness.Plugin).Should().BeTrue();
    }

    [Fact]
    public async Task BootRace_ASubscribeDispatchedIntoNoSession_IsRetriedForAMainsNode()
    {
        var (harness, sender) = await AfterRestartAsync(battery: false, Healthy);
        sender.Offline = true;
        MatterPluginTestSeam.SetSessionReEmitBackoff(harness.Plugin, (_, _) =>
        {
            sender.Offline = false;
            return Task.CompletedTask;
        });

        await RunSessionLoopAsync(harness);

        Subscribes(harness, Healthy).Should().BeGreaterThan(0,
            "a subscribe the host could not deliver reached nothing, so the node is not settled");
        MatterPluginTestSeam.StoredNodesInterviewed(harness.Plugin).Should().BeTrue();
    }

    [Fact]
    public async Task TriggerResync_DuringANarrowPollRetry_WalksEveryNode()
    {
        var (harness, sender) = await AfterRestartAsync(Healthy, Sleepy);
        sender.Silent.Add(Sleepy);
        await RunSessionLoopAsync(harness);

        await harness.DeliverSubscribeEventAsync(Healthy, 1, Thermostat, 0, "2100");

        sender.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Sink.Discovered.Clear();
        var poll = PollAfterAsync(harness, TimeSpan.FromSeconds(45));
        await sender.GateEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));

        var resync = harness.Plugin.TriggerResyncAsync(CancellationToken.None);
        sender.Gate.SetResult();
        await resync.WaitAsync(TimeSpan.FromSeconds(10));
        await poll.WaitAsync(TimeSpan.FromSeconds(10));

        Walks(harness, Healthy).Should().BeGreaterThan(0,
            "a resync walks every node; a pass that walks one node is no reason to drop it");
    }

    [Fact]
    public async Task AReconnectEdge_SeenInsideANarrowPass_StillWalksEveryNode()
    {
        var (harness, sender) = await AfterRestartAsync(Healthy, Sleepy);
        sender.Silent.Add(Sleepy);
        await RunSessionLoopAsync(harness);
        await harness.DeliverSubscribeEventAsync(Healthy, 1, Thermostat, 0, "2100");

        sender.Offline = true;
        try { await harness.Plugin.ReadClusterAsync(Healthy, 1, Thermostat, CancellationToken.None); }
        catch (MatterAdapterNotConnectedException) { }
        sender.Offline = false;
        sender.Silent.Clear();
        sender.Failing.Add(Sleepy);

        var epochBefore = MatterPluginTestSeam.SessionEpoch(harness.Plugin);
        harness.Adapter.SubscribeRequests.Clear();
        await PollAfterAsync(harness, TimeSpan.FromSeconds(45));
        if (harness.Plugin.LastSessionEstablishedReEmit is { } relaunched)
            await relaunched.WaitAsync(TimeSpan.FromSeconds(10));

        MatterPluginTestSeam.SessionEpoch(harness.Plugin).Should().BeGreaterThan(epochBefore,
            "a down-to-up edge launches a full pass; the retry it surfaced in walks one node and recovers nothing");
        Subscribes(harness, Healthy).Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task ANodeCommissionedMidEpoch_IsNotWalkedAgainByTheNextRetry()
    {
        var (harness, sender) = await AfterRestartAsync(Healthy, Sleepy);
        sender.Silent.Add(Sleepy);
        await RunSessionLoopAsync(harness);

        const ulong fresh = 502UL;
        var node = harness.MakeNode(fresh) with { UniqueId = $"unique-{fresh}" };
        await harness.Plugin.FabricStore.SaveNodeAsync(node, CancellationToken.None);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Fresh", CancellationToken.None);
        harness.Sink.Discovered.Clear();

        await PollAfterAsync(harness, TimeSpan.FromSeconds(50));

        Walks(harness, fresh).Should().Be(0, "its commission was its walk; the retry only owes the nodes that failed");
    }

    private sealed class PerNodeSender : IWorkloadCommandSender
    {
        private readonly FakeMatterAdapter _adapter;
        public PerNodeSender(FakeMatterAdapter adapter) => _adapter = adapter;

        public ConcurrentBag<ulong> Silent { get; } = new();
        public ConcurrentBag<ulong> Failing { get; } = new();

        public volatile bool Offline;

        public TaskCompletionSource? Gate { get; set; }
        public TaskCompletionSource GateEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ValueTask<WorkloadCommandDispatch> SendAdapterCommandAsync(
            string workloadId, AdapterCommand command, CancellationToken ct)
        {
            if (Offline)
                return ValueTask.FromResult(new WorkloadCommandDispatch(WorkloadCommandDispatchOutcome.NoSession, 0, 0, 0));
            _adapter.Handle(command);
            return ValueTask.FromResult(new WorkloadCommandDispatch(WorkloadCommandDispatchOutcome.Delivered, 1, 1, 0));
        }

        public async Task<WorkloadCommandAwaitResult> SendAdapterCommandAndAwaitAsync(
            string workloadId, AdapterCommand command, TimeSpan timeout, CancellationToken ct)
        {
            if (Offline)
                return new WorkloadCommandAwaitResult(WorkloadCommandAwaitOutcome.NoSession, null!);

            if (command.CommandKind == MatterAdapterSessionFrames.CommandKinds.ClusterRead
                && MatterAdapterSessionFrames.ReadPayload(command.PayloadJson, MatterProtocolJson.Default.MatterClusterReadRequest) is { } read)
            {
                if (Gate is { } gate && read.NodeId == Sleepy)
                {
                    GateEntered.TrySetResult();
                    await gate.Task.WaitAsync(ct);
                }
                if (Silent.Contains(read.NodeId))
                    return new WorkloadCommandAwaitResult(WorkloadCommandAwaitOutcome.Timeout, null!);
                if (Failing.Contains(read.NodeId))
                {
                    var refused = new AdapterCommandResponse(
                        command.CorrelationId, false, ErrorCode: "handler_fault", ErrorMessage: "refused");
                    return new WorkloadCommandAwaitResult(WorkloadCommandAwaitOutcome.Completed, refused);
                }
            }

            var json = _adapter.Handle(command);
            if (json is null)
                return new WorkloadCommandAwaitResult(WorkloadCommandAwaitOutcome.Timeout, null!);
            return new WorkloadCommandAwaitResult(
                WorkloadCommandAwaitOutcome.Completed, new AdapterCommandResponse(command.CorrelationId, true, PayloadJson: json));
        }
    }
}
