using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Reeve.Adapters.Protocol;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;
using Reeve.PluginAbstractions.Configuration;
using Reeve.PluginAbstractions.Repairs;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterReconnectEdgeAndGateTests
{
    private static void ConfigureOnOffLight(FakeMatterAdapter adapter)
    {
        adapter.SetCluster(MatterClusterMapper.ClusterDescriptor, """{"0":[{"0":256,"1":2}],"1":[6,29]}""");
        adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");
    }

    private static async Task AwaitAsync(Task? t)
    {
        t.Should().NotBeNull();
        var done = await Task.WhenAny(t!, Task.Delay(TimeSpan.FromSeconds(10)));
        done.Should().BeSameAs(t, "the launched re-emit must complete promptly with the immediate test backoff");
        await t!;
    }

    [Fact]
    public async Task MidLifeReconnect_PollDownUpEdge_LaunchesFreshReEmit_Once()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 760UL;
        ConfigureOnOffLight(harness.Adapter);
        var sender = new ToggleableCommandSender(harness.Adapter) { Connected = true };
        MatterPluginTestSeam.InjectCommandSender(harness.Plugin, sender);
        MatterPluginTestSeam.SetSessionReEmitBackoff(harness.Plugin, (_, _) => Task.CompletedTask);

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.FabricStore.SaveNodeAsync(node, CancellationToken.None);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Lamp", CancellationToken.None);
        MatterPluginTestSeam.SetStoredNodesInterviewed(harness.Plugin, true);
        harness.Plugin.IsNodeReadyForReinterview(nodeId).Should().BeTrue();

        var before = harness.Plugin.LastSessionEstablishedReEmit;
        harness.Adapter.SubscribeRequests.Clear();

        sender.Connected = false;
        await harness.Plugin.PollOnceAsync(CancellationToken.None);
        MatterPluginTestSeam.CommandPlaneDown(harness.Plugin).Should().BeTrue("an op failed with NoSession → edge armed");
        harness.Plugin.LastSessionEstablishedReEmit.Should().BeSameAs(before, "no edge fired while still down");

        sender.Connected = true;
        await harness.Plugin.PollOnceAsync(CancellationToken.None);

        var after = harness.Plugin.LastSessionEstablishedReEmit;
        after.Should().NotBeSameAs(before,
            "the poll command-plane reachability-regained edge must LAUNCH a fresh re-emit — the mid-life "
            + "reconnect trigger, with NO StartAsync re-invocation and NO pushed frames");
        MatterPluginTestSeam.CommandPlaneDown(harness.Plugin).Should().BeFalse("the Completed op cleared the edge flag");
        await AwaitAsync(after);
        harness.Adapter.SubscribeRequests.Should().Contain(r => r.NodeId == nodeId,
            "the mid-life re-emit re-issued the node's wildcard cluster subscription");

        harness.Adapter.SubscribeRequests.Clear();
        await harness.Plugin.PollOnceAsync(CancellationToken.None);
        harness.Plugin.LastSessionEstablishedReEmit.Should().BeSameAs(after,
            "a steady Completed op (no prior down) must NOT re-fire the re-emit — only the down→up edge does");
    }

    [Fact]
    public async Task ReconnectEdge_ResetsGate_AsleepKnownNode_NotReSettled_ThenReopensOnWake()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 761UL;
        ConfigureOnOffLight(harness.Adapter);
        var sender = new ToggleableCommandSender(harness.Adapter) { Connected = true };
        MatterPluginTestSeam.InjectCommandSender(harness.Plugin, sender);
        MatterPluginTestSeam.SetSessionReEmitBackoff(harness.Plugin, (_, _) => Task.CompletedTask);

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.FabricStore.SaveNodeAsync(node, CancellationToken.None);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Lamp", CancellationToken.None);
        MatterPluginTestSeam.SetStoredNodesInterviewed(harness.Plugin, true);
        harness.Plugin.IsNodeReadyForReinterview(nodeId).Should().BeTrue("steady state: the node settled → gate open");

        harness.Adapter.ClearClusters();
        MatterPluginTestSeam.ClearAccumulator(harness.Plugin, $"{nodeId}:1");

        sender.Connected = false;
        await harness.Plugin.PollOnceAsync(CancellationToken.None);
        sender.Connected = true;
        await harness.Plugin.PollOnceAsync(CancellationToken.None);
        await AwaitAsync(harness.Plugin.LastSessionEstablishedReEmit);

        harness.Plugin.IsNodeReadyForReinterview(nodeId).Should().BeFalse(
            "the asleep node was not genuinely re-emitted this recovery, so its destructive-repair gate stays "
            + "CLOSED even though the fabric-global completion flag counts it 'settled' (the unsound proxy)");

        ConfigureOnOffLight(harness.Adapter);
        await harness.Plugin.TriggerResyncAsync(CancellationToken.None);
        harness.Plugin.IsNodeReadyForReinterview(nodeId).Should().BeTrue(
            "once the node is genuinely re-emitted + re-subscribed against a live adapter its gate re-opens");
    }

    [Fact]
    public async Task StuckNodeB_DoesNotBlock_NodeA_Reinterview()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeA = 770UL;
        const ulong nodeB = 771UL;
        ConfigureOnOffLight(harness.Adapter);

        await harness.Plugin.FabricStore.SaveNodeAsync(harness.MakeNode(nodeA), CancellationToken.None);
        await harness.Plugin.FabricStore.SaveNodeAsync(harness.MakeNode(nodeB), CancellationToken.None);

        MatterPluginTestSeam.SetNodeReinterviewReady(harness.Plugin, nodeA);
        MatterPluginTestSeam.SetStoredNodesInterviewed(harness.Plugin, false);
        harness.Plugin.IsReadyForReinterview.Should().BeFalse("the fabric-global flag is false — B never settled");
        harness.Plugin.IsNodeReadyForReinterview(nodeA).Should().BeTrue("A settled against a live adapter");
        harness.Plugin.IsNodeReadyForReinterview(nodeB).Should().BeFalse("B is stuck — never settled");
    }

    [Fact]
    public async Task AutomaticServerListReinterview_Defers_WhenNodeNotSettled()
    {
        var harness = MatterStateHarness.CreateWithTime();
        const ulong nodeId = 780UL;
        ConfigureOnOffLight(harness.Adapter);
        await harness.Plugin.FabricStore.SaveNodeAsync(harness.MakeNode(nodeId), CancellationToken.None);
        harness.Plugin.IsNodeReadyForReinterview(nodeId).Should().BeFalse("the node was never settled against a live adapter");

        await harness.DeliverSubscribeEventAsync(nodeId, endpointId: 1,
            MatterClusterMapper.ClusterDescriptor, attribute: 1, valueJson: "[6,29]");

        harness.Time!.Advance(TimeSpan.FromSeconds(6));
        await harness.Plugin.LastReinterviewTask;

        harness.Plugin.LastReinterviewTask.Should().BeSameAs(Task.CompletedTask,
            "a not-settled node's automatic ServerList re-interview must defer before creating a re-interview task");
        harness.Adapter.ReadRequests.Should().BeEmpty("the destructive re-type op must NOT be dispatched while deferred");
        harness.Sink.Discovered.Should().BeEmpty("no endpoint may be re-typed while the node is not settled");
    }

    [Fact]
    public async Task DisposeAsync_CancelsAndAwaits_TheReEmitLoop()
    {
        var (plugin, _) = CreateStandalonePlugin(new AlwaysNoSessionCommandSender());

        await plugin.FabricStore.SaveNodeAsync(
            new StoredNode(Guid.NewGuid(), 790UL, 0x1234, 0x5678, 0x0100u, LogicalDeviceId: null, DateTimeOffset.UtcNow),
            CancellationToken.None);

        var backoffEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        MatterPluginTestSeam.SetSessionReEmitBackoff(plugin, (_, ct) =>
        {
            backoffEntered.TrySetResult();
            return Task.Delay(Timeout.Infinite, ct);
        });

        await plugin.StartAsync(CancellationToken.None);

        await backoffEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var reEmit = plugin.LastSessionEstablishedReEmit;
        reEmit.Should().NotBeNull("StartAsync must launch the re-emit loop");
        reEmit!.IsCompleted.Should().BeFalse("the loop is blocked in a cancellable backoff — it must not have finished");

        await plugin.DisposeAsync();
        reEmit.IsCompleted.Should().BeTrue(
            "DisposeAsync must cancel the lifetime token AND await the re-emit loop so it stops promptly on teardown");
    }

    [Fact]
    public async Task StartStopStart_ReusedInstance_ReconnectEdge_LaunchesFreshReEmitThatRuns()
    {
        var adapter = new FakeMatterAdapter();
        ConfigureOnOffLight(adapter);
        var sender = new ToggleableCommandSender(adapter) { Connected = true };
        var (plugin, _) = CreateStandalonePlugin(sender);
        MatterPluginTestSeam.SetSessionReEmitBackoff(plugin, (_, _) => Task.CompletedTask);

        const ulong nodeId = 794UL;
        await plugin.FabricStore.SaveNodeAsync(
            new StoredNode(Guid.NewGuid(), nodeId, 0x1234, 0x5678, 0x0100u, LogicalDeviceId: null, DateTimeOffset.UtcNow),
            CancellationToken.None);

        await plugin.StartAsync(CancellationToken.None);
        await AwaitAsync(plugin.LastSessionEstablishedReEmit);
        await plugin.StopAsync(CancellationToken.None);

        await plugin.StartAsync(CancellationToken.None);
        await AwaitAsync(plugin.LastSessionEstablishedReEmit);
        MatterPluginTestSeam.SetStoredNodesInterviewed(plugin, true);

        var before = plugin.LastSessionEstablishedReEmit;
        adapter.SubscribeRequests.Clear();

        sender.Connected = false;
        await plugin.PollOnceAsync(CancellationToken.None);
        sender.Connected = true;
        await plugin.PollOnceAsync(CancellationToken.None);

        var after = plugin.LastSessionEstablishedReEmit;
        after.Should().NotBeSameAs(before,
            "after a Stop→Start reuse the reconnect edge must LAUNCH a fresh re-emit — the lifetime CTS was "
            + "re-created, not left cancelled (a cancelled token would make OnCommandPlaneReachabilityRegainedFromOp "
            + "bail before launching)");
        await AwaitAsync(after);
        adapter.SubscribeRequests.Should().Contain(r => r.NodeId == nodeId,
            "the post-reuse re-emit must actually RUN (bound to a LIVE, re-created lifetime token) and re-issue "
            + "the node's wildcard subscription — a stale cancelled token would no-op the pass");

        await plugin.DisposeAsync();
    }

    [Fact]
    public async Task ReconnectEdgeDuringInFlightPass_IsLatched_ThenHonouredExactlyOnce()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 795UL;
        ConfigureOnOffLight(harness.Adapter);
        MatterPluginTestSeam.SetSessionReEmitBackoff(harness.Plugin, (_, _) => Task.CompletedTask);

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.FabricStore.SaveNodeAsync(node, CancellationToken.None);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Lamp", CancellationToken.None);
        MatterPluginTestSeam.SetStoredNodesInterviewed(harness.Plugin, true);

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstHit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        MatterPluginTestSeam.InjectCommandSender(harness.Plugin, new GatedCommandSender(harness.Adapter, gate, firstHit));
        var epoch = MatterPluginTestSeam.SessionEpoch(harness.Plugin);
        harness.Adapter.SubscribeRequests.Clear();

        var before = harness.Plugin.LastSessionEstablishedReEmit;
        var passP = Task.Run(() => MatterPluginTestSeam.RunSessionEstablishedReEmit(harness.Plugin, epoch, CancellationToken.None));
        await firstHit.Task.WaitAsync(TimeSpan.FromSeconds(5));
        MatterPluginTestSeam.ReEmitInFlight(harness.Plugin).Should().BeTrue("pass P is mid-emit, blocked on its first op");

        MatterPluginTestSeam.SimulatePollCommandPlaneDown(harness.Plugin);
        MatterPluginTestSeam.SimulatePollCommandPlaneReachable(harness.Plugin);
        MatterPluginTestSeam.PendingReconnectReEmit(harness.Plugin).Should().BeTrue(
            "a poll-loop reconnect edge observed while a pass is mid-emit must be LATCHED, not silently dropped");
        MatterPluginTestSeam.CommandPlaneDown(harness.Plugin).Should().BeFalse("the up edge consumed the down flag");
        harness.Plugin.LastSessionEstablishedReEmit.Should().BeSameAs(before,
            "the edge was suppressed (a pass is already running) — NO new pass may launch yet");

        gate.SetResult();
        await passP.WaitAsync(TimeSpan.FromSeconds(5));

        var followUp = harness.Plugin.LastSessionEstablishedReEmit;
        followUp.Should().NotBeSameAs(before,
            "after the in-flight pass completes it must launch the latched reconnect as exactly ONE follow-up pass");
        MatterPluginTestSeam.PendingReconnectReEmit(harness.Plugin).Should().BeFalse("the follow-up consumed the latch");
        await AwaitAsync(followUp);

        MatterPluginTestSeam.PendingReconnectReEmit(harness.Plugin).Should().BeFalse();
        harness.Plugin.LastSessionEstablishedReEmit.Should().BeSameAs(followUp,
            "the reconnect is honoured EXACTLY ONCE — no further pass launches off the (self-)recovering follow-up");
        harness.Adapter.SubscribeRequests.Should().Contain(r => r.NodeId == nodeId,
            "the follow-up pass genuinely re-emitted + re-subscribed the node");
    }


    private static (MatterPlugin plugin, FakeObjectStorage storage) CreateStandalonePlugin(IWorkloadCommandSender sender)
    {
        var storage = new FakeObjectStorage();
        var host = Substitute.For<IPluginHostServices>();
        host.Logger.Returns(NullLogger.Instance);
        host.AuditSink.Returns(Substitute.For<IPluginAuditSink>());
        host.WithObjectStorage(storage);
        host.WithWorkloadCommandSender(sender);
        host.DeviceEvents.Returns(new CapturingDeviceEventSink());

        var issueReg = Substitute.For<IPluginIssueRegistry>();
        issueReg.RaiseIssueAsync(Arg.Any<string>(), Arg.Any<IssueSeverity>(), Arg.Any<string>(),
            Arg.Any<string?>(), Arg.Any<string?>(),
            Arg.Any<IReadOnlyDictionary<string, object?>?>(), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        issueReg.ClearIssueAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        host.IssueRegistry.Returns(issueReg);

        var config = new Dictionary<string, string>();
        return (new MatterPlugin(Guid.NewGuid(), config, host), storage);
    }

    private sealed class ToggleableCommandSender : IWorkloadCommandSender
    {
        private readonly FakeMatterAdapter _adapter;
        public bool Connected { get; set; } = true;
        public ToggleableCommandSender(FakeMatterAdapter adapter) => _adapter = adapter;

        public ValueTask<WorkloadCommandDispatch> SendAdapterCommandAsync(string workloadId, AdapterCommand command, CancellationToken ct)
        {
            if (Connected) _adapter.Handle(command);
            return ValueTask.FromResult(new WorkloadCommandDispatch(
                WorkloadCommandDispatchOutcome.Delivered, Connected ? 1 : 0, Connected ? 1 : 0, 0));
        }

        public Task<WorkloadCommandAwaitResult> SendAdapterCommandAndAwaitAsync(string workloadId, AdapterCommand command, TimeSpan timeout, CancellationToken ct)
        {
            if (!Connected)
                return Task.FromResult(new WorkloadCommandAwaitResult(WorkloadCommandAwaitOutcome.NoSession, null!));
            var responseJson = _adapter.Handle(command);
            if (responseJson is null)
                return Task.FromResult(new WorkloadCommandAwaitResult(WorkloadCommandAwaitOutcome.Timeout, null!));
            var response = new AdapterCommandResponse(command.CorrelationId, true, PayloadJson: responseJson);
            return Task.FromResult(new WorkloadCommandAwaitResult(WorkloadCommandAwaitOutcome.Completed, response));
        }
    }

    private sealed class GatedCommandSender : IWorkloadCommandSender
    {
        private readonly FakeMatterAdapter _adapter;
        private readonly TaskCompletionSource _gate;
        private readonly TaskCompletionSource _firstHit;
        private int _hit;

        public GatedCommandSender(FakeMatterAdapter adapter, TaskCompletionSource gate, TaskCompletionSource firstHit)
        {
            _adapter = adapter;
            _gate = gate;
            _firstHit = firstHit;
        }

        private async Task GateAsync()
        {
            if (Interlocked.Exchange(ref _hit, 1) == 0)
            {
                _firstHit.TrySetResult();
                await _gate.Task.ConfigureAwait(false);
            }
        }

        public async ValueTask<WorkloadCommandDispatch> SendAdapterCommandAsync(string workloadId, AdapterCommand command, CancellationToken ct)
        {
            await GateAsync();
            _adapter.Handle(command);
            return new WorkloadCommandDispatch(WorkloadCommandDispatchOutcome.Delivered, 1, 1, 0);
        }

        public async Task<WorkloadCommandAwaitResult> SendAdapterCommandAndAwaitAsync(string workloadId, AdapterCommand command, TimeSpan timeout, CancellationToken ct)
        {
            await GateAsync();
            var responseJson = _adapter.Handle(command);
            if (responseJson is null)
                return new WorkloadCommandAwaitResult(WorkloadCommandAwaitOutcome.Timeout, null!);
            var response = new AdapterCommandResponse(command.CorrelationId, true, PayloadJson: responseJson);
            return new WorkloadCommandAwaitResult(WorkloadCommandAwaitOutcome.Completed, response);
        }
    }

    private sealed class AlwaysNoSessionCommandSender : IWorkloadCommandSender
    {
        public ValueTask<WorkloadCommandDispatch> SendAdapterCommandAsync(string workloadId, AdapterCommand command, CancellationToken ct)
            => ValueTask.FromResult(new WorkloadCommandDispatch(WorkloadCommandDispatchOutcome.Delivered, 0, 0, 0));

        public Task<WorkloadCommandAwaitResult> SendAdapterCommandAndAwaitAsync(string workloadId, AdapterCommand command, TimeSpan timeout, CancellationToken ct)
            => Task.FromResult(new WorkloadCommandAwaitResult(WorkloadCommandAwaitOutcome.NoSession, null!));
    }
}
