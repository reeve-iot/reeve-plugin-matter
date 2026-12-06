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

public sealed class MatterReconnectRepairE2ETests
{
    private const ulong Node1 = 741UL;
    private const ulong Node2 = 742UL;
    private static string Source1 => $"{Node1}:1";
    private static string Source2 => $"{Node2}:1";

    [Fact]
    public async Task FullPathReconnect_PollEdgeReEmitsAndReopensPerNodeGate()
    {
        var sink = new CapturingDeviceEventSink();
        var adapter = new FakeMatterAdapter();
        ConfigureOnOffLight(adapter);
        var sender = new ReconnectableCommandSender(adapter) { Connected = true };

        var plugin = BuildPlugin(sink, sender);
        MatterPluginTestSeam.SetSessionReEmitBackoff(plugin, (_, _) => Task.CompletedTask);

        await plugin.FabricStore.SaveNodeAsync(MakeNode(Node1, "Lamp-1"), CancellationToken.None);
        await plugin.FabricStore.SaveNodeAsync(MakeNode(Node2, "Lamp-2"), CancellationToken.None);

        var factory = new MatterRepairFlows(plugin);
        var restart = factory.RepairFlows.Single(f => f.RepairFlowId == "matter_restart_adapter");

        await plugin.StartAsync(CancellationToken.None);
        var bootReEmit = plugin.LastSessionEstablishedReEmit;
        await AwaitLaunchedReEmitAsync(plugin, bootReEmit, "StartAsync must LAUNCH the session-established re-emit");

        sink.Discovered.Select(d => d.SourceId).Should().Contain(new[] { Source1, Source2 },
            "the session-established re-emit (launched by StartAsync, not called directly) must emit discovery for "
            + "EVERY stored node so the workload session plane resolves a logical source for each device");
        plugin.IsNodeReadyForReinterview(Node1).Should().BeTrue("node 1 settled against a live adapter → gate open");
        plugin.IsNodeReadyForReinterview(Node2).Should().BeTrue("node 2 settled against a live adapter → gate open");

        var reads1Before = ReadCount(adapter, Node1);
        var disc1Before = DiscoveredCount(sink, Source1);
        (await plugin.ReinterviewNodeAsync(Node1, CancellationToken.None)).Should().BeTrue(
            "the per-node gate is open → the re-interview runs to completion");
        ReadCount(adapter, Node1).Should().BeGreaterThan(reads1Before,
            "an executed re-interview re-reads the node's clusters (the destructive re-type op)");
        DiscoveredCount(sink, Source1).Should().BeGreaterThan(disc1Before,
            "an executed re-interview re-emits a fresh typed discovery for the node");

        (await SubmitRestartAsync(restart)).Should().BeOfType<ConfigFlowResult.Finish>(
            "matter_restart_adapter is intentionally ungated (baseline for the never-blocked invariant)");

        sender.Connected = false;
        MatterPluginTestSeam.CommandPlaneDown(plugin).Should().BeFalse("the plane is up until an op actually fails");

        await plugin.PollOnceAsync(CancellationToken.None);
        MatterPluginTestSeam.CommandPlaneDown(plugin).Should().BeTrue(
            "an op returned NoSession while the adapter was down → the command-plane reconnect edge is armed");

        plugin.LastSessionEstablishedReEmit.Should().BeSameAs(bootReEmit,
            "no new re-emit has been launched yet — only the down→up edge triggers a fresh mid-life pass");

        MatterPluginTestSeam.ClearAccumulator(plugin, Source1);
        MatterPluginTestSeam.ClearAccumulator(plugin, Source2);
        adapter.SubscribeRequests.Clear();
        var disc1BeforeReconnect = DiscoveredCount(sink, Source1);
        var disc2BeforeReconnect = DiscoveredCount(sink, Source2);
        sender.Connected = true;

        await plugin.PollOnceAsync(CancellationToken.None);

        var reconnectReEmit = plugin.LastSessionEstablishedReEmit;
        reconnectReEmit.Should().NotBeSameAs(bootReEmit,
            "the poll-loop command-plane reachability-regained EDGE (not a StartAsync re-call, not a private-method "
            + "poke) must LAUNCH a fresh session-established re-emit — this is the REAL mid-life reconnect trigger");
        MatterPluginTestSeam.CommandPlaneDown(plugin).Should().BeFalse("the Completed op cleared the down flag");
        await AwaitLaunchedReEmitAsync(plugin, reconnectReEmit, "the edge-launched re-emit must complete promptly");

        DiscoveredCount(sink, Source1).Should().BeGreaterThan(disc1BeforeReconnect,
            "the reconnect must re-emit discovery for node 1");
        DiscoveredCount(sink, Source2).Should().BeGreaterThan(disc2BeforeReconnect,
            "the reconnect must re-emit discovery for node 2 — i.e. EVERY stored node");
        adapter.SubscribeRequests.Select(r => r.NodeId).Should().Contain(new[] { Node1, Node2 },
            "the reconnect must re-establish the per-node wildcard cluster subscription for every node");

        plugin.IsNodeReadyForReinterview(Node1).Should().BeTrue(
            "once the edge-driven re-emit re-settles node 1 the per-node destructive-repair gate re-opens");
        plugin.IsNodeReadyForReinterview(Node2).Should().BeTrue("and for node 2");

        var reads1Recovered = ReadCount(adapter, Node1);
        var disc1Recovered = DiscoveredCount(sink, Source1);
        (await plugin.ReinterviewNodeAsync(Node1, CancellationToken.None)).Should().BeTrue(
            "the re-interview executes again once the node is re-settled by the reconnect");
        ReadCount(adapter, Node1).Should().BeGreaterThan(reads1Recovered,
            "the recovered re-interview re-reads the node's clusters");
        DiscoveredCount(sink, Source1).Should().BeGreaterThan(disc1Recovered,
            "the recovered re-interview re-emits a fresh typed discovery for the node");
        (await SubmitRestartAsync(restart)).Should().BeOfType<ConfigFlowResult.Finish>(
            "matter_restart_adapter was ungated at every phase — steady, drop, reconnecting and recovered");

        await plugin.StopAsync(CancellationToken.None);
    }

    private static void ConfigureOnOffLight(FakeMatterAdapter adapter)
    {
        adapter.SetCluster(MatterClusterMapper.ClusterDescriptor, """{"0":[{"0":256,"1":2}],"1":[6,29]}""");
        adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");
    }

    private static StoredNode MakeNode(ulong nodeId, string label) =>
        new(Guid.NewGuid(), nodeId, 0x1234, 0x5678, 0x0100u,
            null, DateTimeOffset.UtcNow, UniqueId: null, Label: label);

    private static int ReadCount(FakeMatterAdapter adapter, ulong nodeId) =>
        adapter.ReadRequests.Count(r => r.NodeId == nodeId);

    private static int DiscoveredCount(CapturingDeviceEventSink sink, string sourceId) =>
        sink.Discovered.Count(d => d.SourceId == sourceId);

    private static async Task AwaitLaunchedReEmitAsync(MatterPlugin plugin, Task? reEmit, string because)
    {
        reEmit.Should().NotBeNull(because);
        var done = await Task.WhenAny(reEmit!, Task.Delay(TimeSpan.FromSeconds(10)));
        done.Should().BeSameAs(reEmit, "the launched re-emit must complete promptly with the immediate test backoff");
        await reEmit!;
    }

    private static async Task<ConfigFlowResult> SubmitRestartAsync(IRepairFlow flow) =>
        await flow.SubmitAsync(
            "confirm-restart",
            new Dictionary<string, object?>(),
            BuildRepairContext(),
            CancellationToken.None);

    private static MatterPlugin BuildPlugin(IDeviceEventSink sink, IWorkloadCommandSender sender)
    {
        var issueRegistry = Substitute.For<IPluginIssueRegistry>();
        issueRegistry.RaiseIssueAsync(Arg.Any<string>(), Arg.Any<IssueSeverity>(), Arg.Any<string>(),
            Arg.Any<string?>(), Arg.Any<string?>(),
            Arg.Any<IReadOnlyDictionary<string, object?>?>(), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        issueRegistry.ClearIssueAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);

        var host = Substitute.For<IPluginHostServices>();
        host.Logger.Returns(NullLogger.Instance);
        host.AuditSink.Returns(Substitute.For<IPluginAuditSink>());
        host.WithObjectStorage(new FakeObjectStorage());
        host.WithWorkloadCommandSender(sender);
        host.DeviceEvents.Returns(sink);
        host.IssueRegistry.Returns(issueRegistry);

        var config = new Dictionary<string, string>();
        return new MatterPlugin(Guid.NewGuid(), config, host);
    }

    private static RepairFlowContext BuildRepairContext()
    {
        var auditSink = Substitute.For<IPluginAuditSink>();
        auditSink.WriteAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Guid?>(), Arg.Any<Guid?>(),
            Arg.Any<object?>(), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);

        var issueRegistry = Substitute.For<IPluginIssueRegistry>();
        issueRegistry.ClearIssueAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);

        var host = Substitute.For<IPluginHostServices>();
        host.AuditSink.Returns(auditSink);
        host.IssueRegistry.Returns(issueRegistry);
        host.Logger.Returns(NullLogger.Instance);
        host.WithObjectStorage(new FakeObjectStorage());

        return new RepairFlowContext
        {
            FlowId = "test-repair-flow",
            UserId = Guid.NewGuid(),
            PluginInstanceId = Guid.NewGuid(),
            RepairFlowId = "test",
            IssueId = Guid.NewGuid(),
            PriorStepAnswers = new Dictionary<string, IReadOnlyDictionary<string, object?>>(),
            HostServices = host
        };
    }

    private sealed class ReconnectableCommandSender : IWorkloadCommandSender
    {
        private readonly FakeMatterAdapter _adapter;
        public bool Connected { get; set; } = true;

        public ReconnectableCommandSender(FakeMatterAdapter adapter) => _adapter = adapter;

        public ValueTask<WorkloadCommandDispatch> SendAdapterCommandAsync(
            string workloadId, AdapterCommand command, CancellationToken ct)
        {
            if (Connected) _adapter.Handle(command);
            return ValueTask.FromResult(new WorkloadCommandDispatch(
                WorkloadCommandDispatchOutcome.Delivered, Connected ? 1 : 0, Connected ? 1 : 0, 0));
        }

        public Task<WorkloadCommandAwaitResult> SendAdapterCommandAndAwaitAsync(
            string workloadId, AdapterCommand command, TimeSpan timeout, CancellationToken ct)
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
}
