using AwesomeAssertions;
using Reeve.Adapters.Protocol;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterBootRaceReEmitTests
{
    private const uint Descriptor = MatterClusterMapper.ClusterDescriptor;
    private const uint PowerSource = MatterClusterMapper.ClusterPowerSource;
    private const uint Thermostat = MatterClusterMapper.ClusterThermostat;

    private const int RootNodeDt = 22;
    private const int ThermostatDt = 769;

    private const string BatteryPowerSourceJson = """{"12": 200, "14": 0}""";

    private static void ConfigureEveThermo(MatterStateHarness harness)
    {
        harness.Adapter.SetClusterForEndpoint(0, Descriptor,
            $$"""{"0":[{"0":{{RootNodeDt}},"1":1}],"1":[{{Descriptor}},{{PowerSource}}],"3":[1]}""");
        harness.Adapter.SetClusterForEndpoint(0, PowerSource, BatteryPowerSourceJson);
        harness.Adapter.SetClusterForEndpoint(1, Descriptor,
            $$"""{"0":[{"0":{{ThermostatDt}},"1":1}],"1":[{{Descriptor}},{{Thermostat}}]}""");
        harness.Adapter.SetClusterForEndpoint(1, Thermostat, """{"0": 2100}""");
    }

    [Fact]
    public async Task ReEmit_AllNodesReachable_ClearsRetryGate()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 300UL;
        ConfigureEveThermo(harness);

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Acme Thermostat", CancellationToken.None);

        MatterPluginTestSeam.StoredNodesInterviewed(harness.Plugin)
            .Should().BeFalse("no re-emit pass has interviewed every node yet");

        await harness.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);

        MatterPluginTestSeam.StoredNodesInterviewed(harness.Plugin)
            .Should().BeTrue(
                "a re-emit pass that reached the adapter for every node completes the interview and clears the boot-race retry gate");
    }

    [Fact]
    public async Task ReEmit_AdapterUnreachableForNode_SetsRetryGate_AndLaterReachablePassConverges()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 301UL;
        ConfigureEveThermo(harness);

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Acme Thermostat", CancellationToken.None);

        MatterPluginTestSeam.ClearAccumulator(harness.Plugin, $"{nodeId}:1");
        MatterPluginTestSeam.InjectCommandSender(harness.Plugin, new NotConnectedCommandSender());

        await harness.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);

        MatterPluginTestSeam.StoredNodesInterviewed(harness.Plugin)
            .Should().BeFalse(
                "a node whose full re-interview hit an unreachable adapter must leave the retry gate SET so the poll loop retries — "
                + "otherwise its EP0 battery is never persisted and stays flickering per-replica");

        MatterPluginTestSeam.ClearAccumulator(harness.Plugin, $"{nodeId}:1");
        MatterPluginTestSeam.InjectCommandSender(harness.Plugin, new FakeAdapterCommandSender(harness.Adapter));

        await harness.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);

        MatterPluginTestSeam.StoredNodesInterviewed(harness.Plugin)
            .Should().BeTrue(
                "a later reachable re-emit pass completes the interview for every node and clears the retry gate — the boot-race self-corrects");
    }

    [Fact]
    public async Task ReEmit_BatteryNodeEp0ReadTimesOut_KeepsRetryGateOpen()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 310UL;
        ConfigureEveThermo(harness);

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Acme Thermostat", CancellationToken.None);
        MatterPluginTestSeam.NodeBatteryTargets(harness.Plugin, nodeId)
            .Should().NotBeNull("commission (EP0 awake) established the battery target");

        MatterPluginTestSeam.ClearAccumulator(harness.Plugin, $"{nodeId}:1");
        MatterPluginTestSeam.ClearNodeBatteryTargets(harness.Plugin);
        MatterPluginTestSeam.InjectCommandSender(harness.Plugin, new SleepyEp0CommandSender(harness.Adapter));

        await harness.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);

        MatterPluginTestSeam.StoredNodesInterviewed(harness.Plugin)
            .Should().BeFalse(
                "a battery node whose EP0 read timed out (no target established) must keep the retry gate OPEN — "
                + "'the re-emit threw no exception' is not 'the EP0 battery was durably established'");
        MatterPluginTestSeam.NodeBatteryTargets(harness.Plugin, nodeId)
            .Should().BeNull("the sleepy EP0 read produced no battery target this pass");
    }

    [Fact]
    public async Task ReEmit_BatteryNodeEp0ReadTimesOut_PreservesStoredEp0BatteryInterview()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 311UL;
        ConfigureEveThermo(harness);

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Acme Thermostat", CancellationToken.None);

        var afterCommission = await harness.Plugin.FabricStore.GetNodeAsync(nodeId);
        afterCommission!.EndpointInterviews
            .Should().Contain(iv => iv.EndpointId == 0 && iv.ServerList.Contains(PowerSource),
                "commission (EP0 awake) persisted the EP0 battery interview");

        MatterPluginTestSeam.ClearAccumulator(harness.Plugin, $"{nodeId}:1");
        MatterPluginTestSeam.ClearNodeBatteryTargets(harness.Plugin);
        MatterPluginTestSeam.InjectCommandSender(harness.Plugin, new SleepyEp0CommandSender(harness.Adapter));

        await harness.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);

        var afterSleepyReconnect = await harness.Plugin.FabricStore.GetNodeAsync(nodeId);
        afterSleepyReconnect!.EndpointInterviews
            .Should().Contain(iv => iv.EndpointId == 0 && iv.ServerList.Contains(PowerSource),
                "a re-interview that could not re-read EP0 must PRESERVE the stored EP0 battery interview, not erase it");
    }

    private const string WiredPowerSourceJson = """{"0": 1, "1": 0}""";

    private static void ConfigureThermostatWithOwnPowerSource(MatterStateHarness harness, string rootPowerSourceJson)
    {
        harness.Adapter.SetClusterForEndpoint(0, Descriptor,
            $$"""{"0":[{"0":{{RootNodeDt}},"1":1}],"1":[{{Descriptor}},{{PowerSource}}],"3":[1]}""");
        harness.Adapter.SetClusterForEndpoint(0, PowerSource, rootPowerSourceJson);
        harness.Adapter.SetClusterForEndpoint(1, Descriptor,
            $$"""{"0":[{"0":{{ThermostatDt}},"1":1}],"1":[{{Descriptor}},{{Thermostat}},{{PowerSource}}]}""");
        harness.Adapter.SetClusterForEndpoint(1, Thermostat, """{"0": 2100}""");
        harness.Adapter.SetClusterForEndpoint(1, PowerSource, WiredPowerSourceJson);
    }

    [Theory]
    [InlineData(BatteryPowerSourceJson)]
    [InlineData(WiredPowerSourceJson)]
    public async Task ReEmit_RootPowerSourceAnsweredWithNoEndpointToCarryIt_ClearsRetryGate(string rootPowerSourceJson)
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 320UL;
        ConfigureThermostatWithOwnPowerSource(harness, rootPowerSourceJson);

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Acme Thermostat", CancellationToken.None);
        await harness.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);

        MatterPluginTestSeam.NodeBatteryTargets(harness.Plugin, nodeId)
            .Should().BeNull("the only application endpoint reports its own power source");
        MatterPluginTestSeam.StoredNodesInterviewed(harness.Plugin)
            .Should().BeTrue("the root power source answered, so there is no battery target left to wait for");
    }

    [Fact]
    public async Task ReEmit_RootPowerSourceAnsweredWithNoEndpointToCarryIt_StopsReWalkingTheNode()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 321UL;
        ConfigureThermostatWithOwnPowerSource(harness, BatteryPowerSourceJson);

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Acme Thermostat", CancellationToken.None);
        await harness.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);
        harness.Sink.Discovered.Clear();

        await harness.Plugin.PollOnceAsync(CancellationToken.None);
        await harness.Plugin.PollOnceAsync(CancellationToken.None);

        harness.Sink.Discovered.Should().BeEmpty("a settled node is not walked again on every poll");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ABatteryNodeWhoseCarrierDoesNotAnswer_AfterARestart_StaysUnsettledUntilItAnswers(bool walkedAgain)
    {
        var first = MatterStateHarness.Create();
        const ulong nodeId = 323UL;
        first.Adapter.SetClusterForEndpoint(0, Descriptor,
            $$"""{"0":[{"0":{{RootNodeDt}},"1":1}],"1":[{{Descriptor}},{{PowerSource}}],"3":[1]}""");
        first.Adapter.SetClusterForEndpoint(0, PowerSource, BatteryPowerSourceJson);
        first.Adapter.SetClusterForEndpoint(1, Descriptor,
            $$"""{"0":[{"0":{{ThermostatDt}},"1":1}],"1":[{{Descriptor}},{{Thermostat}}]}""");
        first.Adapter.SetClusterForEndpoint(1, Thermostat, """{"0": 2100}""");
        var node = first.MakeNode(nodeId) with { UniqueId = "battery-thermostat" };
        await first.Plugin.FabricStore.SaveNodeAsync(node, CancellationToken.None);
        await first.Plugin.EmitDiscoveryForNodeAsync(node, "Acme Thermostat", CancellationToken.None);
        MatterPluginTestSeam.NodeBatteryTargets(first.Plugin, nodeId).Should().NotBeNull(
            "the arrangement depends on the thermostat carrying the root battery");

        var harness = MatterStateHarness.RestartOver(first, new CapturingDeviceEventSink());
        MatterPluginTestSeam.ClearNodeBatteryTargets(harness.Plugin);
        harness.Adapter.SetClusterFailFirstNReadsForEndpoint(1, Thermostat, 100_000);
        if (walkedAgain)
            await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Acme Thermostat", CancellationToken.None);
        await harness.Plugin.ReEmitDiscoveryForStoredNodesAsync(
            MatterPluginTestSeam.BumpSessionEpoch(harness.Plugin), CancellationToken.None);

        MatterPluginTestSeam.StoredNodesInterviewed(harness.Plugin).Should().BeFalse(
            "the thermostat that carries the root battery answered nothing, so finding no target proves nothing and "
            + "settling the node would drop its battery reports");

        harness.Adapter.SetClusterFailFirstNReadsForEndpoint(1, Thermostat, 0);
        await harness.Plugin.ReEmitDiscoveryForStoredNodesAsync(
            MatterPluginTestSeam.BumpSessionEpoch(harness.Plugin), CancellationToken.None);

        MatterPluginTestSeam.NodeBatteryTargets(harness.Plugin, nodeId).Should().NotBeNull();
        MatterPluginTestSeam.StoredNodesInterviewed(harness.Plugin).Should().BeTrue();
    }

    [Fact]
    public async Task AReconnect_WhereOnlyTheEndpointWithItsOwnPowerSourceAnswers_LeavesTheBatteryNodeUnsettled()
    {
        var first = MatterStateHarness.Create();
        const ulong nodeId = 324UL;
        first.Adapter.SetClusterForEndpoint(0, Descriptor,
            $$"""{"0":[{"0":{{RootNodeDt}},"1":1}],"1":[{{Descriptor}},{{PowerSource}}],"3":[1,2]}""");
        first.Adapter.SetClusterForEndpoint(0, PowerSource, BatteryPowerSourceJson);
        first.Adapter.SetClusterForEndpoint(1, Descriptor,
            $$"""{"0":[{"0":{{ThermostatDt}},"1":1}],"1":[{{Descriptor}},{{Thermostat}}]}""");
        first.Adapter.SetClusterForEndpoint(1, Thermostat, """{"0": 2100}""");
        first.Adapter.SetClusterForEndpoint(2, Descriptor,
            $$"""{"0":[{"0":256,"1":1}],"1":[{{Descriptor}},6,{{PowerSource}}]}""");
        first.Adapter.SetClusterForEndpoint(2, 6, """{"0": true}""");
        first.Adapter.SetClusterForEndpoint(2, PowerSource, WiredPowerSourceJson);
        var node = first.MakeNode(nodeId) with { UniqueId = "battery-thermostat-and-light" };
        await first.Plugin.FabricStore.SaveNodeAsync(node, CancellationToken.None);
        await first.Plugin.EmitDiscoveryForNodeAsync(node, "Acme Combo", CancellationToken.None);

        var harness = MatterStateHarness.RestartOver(first, new CapturingDeviceEventSink());
        MatterPluginTestSeam.ClearNodeBatteryTargets(harness.Plugin);
        harness.Adapter.SetClusterFailFirstNReadsForEndpoint(1, Thermostat, 100_000);
        await harness.Plugin.ReEmitDiscoveryForStoredNodesAsync(
            MatterPluginTestSeam.BumpSessionEpoch(harness.Plugin), CancellationToken.None);

        MatterPluginTestSeam.StoredNodesInterviewed(harness.Plugin).Should().BeFalse(
            "the thermostat, which carries the root battery, answered nothing; the light that answered reports its own "
            + "power source, which says nothing about where the battery goes");
    }

    [Fact]
    public async Task AStoredInterviewMissingAnEndpointWhoseDescriptorNeverAnswered_DoesNotSettleTheBatteryNode()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 325UL;
        harness.Adapter.SetClusterForEndpoint(0, Descriptor,
            $$"""{"0":[{"0":{{RootNodeDt}},"1":1}],"1":[{{Descriptor}},{{PowerSource}}],"3":[1,2]}""");
        harness.Adapter.SetClusterForEndpoint(0, PowerSource, BatteryPowerSourceJson);
        foreach (ushort endpoint in new ushort[] { 1, 2 })
        {
            harness.Adapter.SetClusterForEndpoint(endpoint, Descriptor,
                $$"""{"0":[{"0":256,"1":1}],"1":[{{Descriptor}},6,{{PowerSource}}]}""");
            harness.Adapter.SetClusterForEndpoint(endpoint, 6, """{"0": true}""");
            harness.Adapter.SetClusterForEndpoint(endpoint, PowerSource, WiredPowerSourceJson);
        }
        harness.Adapter.SetClusterFailFirstNReadsForEndpoint(2, Descriptor, 100_000);
        var node = harness.MakeNode(nodeId) with { UniqueId = "light-and-silent-endpoint" };
        await harness.Plugin.FabricStore.SaveNodeAsync(node, CancellationToken.None);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Acme Lights", CancellationToken.None);

        await harness.Plugin.ReEmitDiscoveryForStoredNodesAsync(
            MatterPluginTestSeam.StartNewAdapterSession(harness.Plugin), CancellationToken.None);

        MatterPluginTestSeam.StoredNodesInterviewed(harness.Plugin).Should().BeFalse(
            "endpoint 2 never answered its Descriptor, so it is absent from the stored interview and may be the "
            + "endpoint the root battery powers");

        harness.Adapter.SetClusterFailFirstNReadsForEndpoint(2, Descriptor, 0);
        await harness.Plugin.ReEmitDiscoveryForStoredNodesAsync(
            MatterPluginTestSeam.StartNewAdapterSession(harness.Plugin), CancellationToken.None);

        MatterPluginTestSeam.StoredNodesInterviewed(harness.Plugin).Should().BeTrue(
            "every endpoint has answered and reports its own power source, so the root battery has no target");
    }

    [Fact]
    public async Task ANodeStoredWithoutWalkCompleteness_IsWalkedOnce_ThenSettlesWithoutABatteryTarget()
    {
        var first = MatterStateHarness.Create();
        const ulong nodeId = 326UL;
        ConfigureThermostatWithOwnPowerSource(first, BatteryPowerSourceJson);
        var node = first.MakeNode(nodeId) with { UniqueId = "stored-by-an-older-build" };
        await first.Plugin.FabricStore.SaveNodeAsync(node, CancellationToken.None);
        await first.Plugin.EmitDiscoveryForNodeAsync(node, "Acme Thermostat", CancellationToken.None);
        await first.Plugin.FabricStore.UpdateNodeAsync(
            nodeId, stored => stored with { WalkComplete = null }, ct: CancellationToken.None);

        var harness = MatterStateHarness.RestartOver(first, new CapturingDeviceEventSink());
        await harness.Plugin.ReEmitDiscoveryForStoredNodesAsync(
            MatterPluginTestSeam.StartNewAdapterSession(harness.Plugin), CancellationToken.None);

        MatterPluginTestSeam.StoredNodesInterviewed(harness.Plugin).Should().BeTrue(
            "a record without completeness evidence is walked again, and that complete walk settles the node");
        (await harness.Plugin.FabricStore.GetNodeAsync(nodeId, CancellationToken.None))!.WalkComplete.Should().BeTrue();
    }

    [Fact]
    public async Task ReEmit_AllClustersShape_TwoLightsWithTheirOwnPowerSource_Settles()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 322UL;
        harness.Adapter.SetClusterForEndpoint(0, Descriptor,
            $$"""{"0":[{"0":{{RootNodeDt}},"1":1}],"1":[{{Descriptor}},{{PowerSource}}],"3":[1,2]}""");
        harness.Adapter.SetClusterForEndpoint(0, PowerSource, BatteryPowerSourceJson);
        foreach (ushort endpoint in new ushort[] { 1, 2 })
        {
            harness.Adapter.SetClusterForEndpoint(endpoint, Descriptor,
                $$"""{"0":[{"0":256,"1":1}],"1":[{{Descriptor}},6,{{PowerSource}}]}""");
            harness.Adapter.SetClusterForEndpoint(endpoint, 6, """{"0": true}""");
            harness.Adapter.SetClusterForEndpoint(endpoint, PowerSource, WiredPowerSourceJson);
        }

        var node = harness.MakeNode(nodeId) with { UniqueId = "all-clusters" };
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "All clusters", CancellationToken.None);
        await harness.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);
        harness.Sink.Discovered.Clear();

        await harness.Plugin.PollOnceAsync(CancellationToken.None);

        MatterPluginTestSeam.StoredNodesInterviewed(harness.Plugin).Should().BeTrue(
            "the root battery answered and no light endpoint takes it, so nothing is left to wait for");
        harness.Sink.Discovered.Should().BeEmpty("a settled node is not walked again on every poll");
    }

    private sealed class SleepyEp0CommandSender : IWorkloadCommandSender
    {
        private readonly FakeMatterAdapter _adapter;
        public SleepyEp0CommandSender(FakeMatterAdapter adapter) => _adapter = adapter;

        public ValueTask<WorkloadCommandDispatch> SendAdapterCommandAsync(
            string workloadId, AdapterCommand command, CancellationToken ct)
        {
            _adapter.Handle(command);
            return ValueTask.FromResult(new WorkloadCommandDispatch(WorkloadCommandDispatchOutcome.Delivered, 1, 1, 0));
        }

        public Task<WorkloadCommandAwaitResult> SendAdapterCommandAndAwaitAsync(
            string workloadId, AdapterCommand command, TimeSpan timeout, CancellationToken ct)
        {
            if (command.CommandKind == MatterAdapterSessionFrames.CommandKinds.ClusterRead)
            {
                var read = MatterAdapterSessionFrames.ReadPayload(command.PayloadJson, MatterProtocolJson.Default.MatterClusterReadRequest);
                if (read is { EndpointId: 0 })
                {
                    return Task.FromResult(new WorkloadCommandAwaitResult(WorkloadCommandAwaitOutcome.Timeout, null!));
                }
            }

            var responseJson = _adapter.Handle(command);
            if (responseJson is null)
                return Task.FromResult(new WorkloadCommandAwaitResult(WorkloadCommandAwaitOutcome.Timeout, null!));
            var response = new AdapterCommandResponse(command.CorrelationId, true, PayloadJson: responseJson);
            return Task.FromResult(new WorkloadCommandAwaitResult(WorkloadCommandAwaitOutcome.Completed, response));
        }
    }

    private sealed class NotConnectedCommandSender : IWorkloadCommandSender
    {
        public ValueTask<WorkloadCommandDispatch> SendAdapterCommandAsync(
            string workloadId, AdapterCommand command, CancellationToken ct) =>
            ValueTask.FromResult(new WorkloadCommandDispatch(WorkloadCommandDispatchOutcome.Delivered, 0, 0, 0));

        public Task<WorkloadCommandAwaitResult> SendAdapterCommandAndAwaitAsync(
            string workloadId, AdapterCommand command, TimeSpan timeout, CancellationToken ct) =>
            Task.FromResult(new WorkloadCommandAwaitResult(WorkloadCommandAwaitOutcome.NoSession, null!));
    }
}
