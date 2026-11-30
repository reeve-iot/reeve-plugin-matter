using AwesomeAssertions;
using Reeve.Contracts.Devices.Canonical;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterBatteryReconnectSelfHealTests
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
    public async Task Reconnect_StoredInterview_LostBatteryTarget_SelfHeals_RestampsBatteryAndTarget()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 200UL;
        ConfigureEveThermo(harness);

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Acme Thermostat", CancellationToken.None);

        MatterPluginTestSeam.NodeBatteryTargets(harness.Plugin, nodeId)
            .Should().BeEquivalentTo(new[] { $"{nodeId}:1" });

        MatterPluginTestSeam.ClearNodeBatteryTargets(harness.Plugin);
        MatterPluginTestSeam.NodeBatteryTargets(harness.Plugin, nodeId)
            .Should().BeNull("the reconnect lost the in-memory battery target");

        harness.Sink.Discovered.Clear();
        harness.Adapter.ReadRequests.Clear();

        await harness.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);

        MatterPluginTestSeam.NodeBatteryTargets(harness.Plugin, nodeId)
            .Should().BeEquivalentTo(new[] { $"{nodeId}:1" },
                "the stored-interview re-emit must re-stamp the EP0-battery → EP1 target when it was lost on reconnect");

        harness.Sink.Discovered
            .Where(d => d.SourceId == $"{nodeId}:1")
            .OfType<DiscoveredClimateDevice>()
            .Should().Contain(c => c.BatteryLevel != null,
                "the self-heal must re-emit the EP1 climate device carrying the EP0 battery");

        harness.Sink.TypedStates.Clear();
        await harness.DeliverSubscribeEventAsync(nodeId, endpointId: 0, PowerSource, attribute: 12, valueJson: "150");
        harness.Sink.TypedStates
            .Should().ContainSingle(s => s.SourceId == $"{nodeId}:1",
                "after the self-heal, a live EP0 PowerSource report is redirected to the EP1 climate source")
            .Which.State.Should().BeOfType<ClimateDevice>()
            .Which.BatteryLevel.Should().Be(75.0, "150 half-% ÷ 2 = 75.0 %");
    }

    [Fact]
    public async Task Reconnect_StoredInterview_TargetAlreadyPresent_DoesNotDoRedundantEp0Read()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 201UL;
        ConfigureEveThermo(harness);

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Acme Thermostat", CancellationToken.None);
        MatterPluginTestSeam.NodeBatteryTargets(harness.Plugin, nodeId).Should().NotBeNull();

        harness.Adapter.ReadRequests.Clear();
        await harness.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);

        harness.Adapter.ReadRequests
            .Count(r => r.EndpointId == 0 && r.ClusterId == PowerSource)
            .Should().Be(0,
                "with the target already present, the stored-interview re-emit must not re-read EP0 PowerSource");
    }

    [Fact]
    public async Task Reconnect_StoredInterview_SelfHealEp0ReadThrows_StillSubscribesAndDoesNotThrow()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 203UL;
        ConfigureEveThermo(harness);

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Acme Thermostat", CancellationToken.None);
        MatterPluginTestSeam.NodeBatteryTargets(harness.Plugin, nodeId).Should().NotBeNull();

        MatterPluginTestSeam.ClearNodeBatteryTargets(harness.Plugin);

        var faulty = new FaultyEp0ReadCommandSender(harness.Adapter);
        MatterPluginTestSeam.InjectCommandSender(harness.Plugin, faulty);

        harness.Adapter.SubscribeRequests.Clear();

        var act = async () => await harness.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);
        await act.Should().NotThrowAsync(
            "a non-timeout self-heal EP0 read failure must be swallowed — the reconnect is best-effort");

        faulty.Ep0PowerSourceReadAttempted.Should().BeTrue(
            "the self-heal must have attempted the EP0 PowerSource read (so this test exercises the throw path)");
        harness.Adapter.SubscribeRequests
            .Should().Contain(r => r.NodeId == nodeId,
                "SubscribeNodeAsync must ALWAYS run after the self-heal, even when the EP0 read throws — otherwise " +
                "the node stops receiving live attribute reports until the next resync");
    }

    private sealed class FaultyEp0ReadCommandSender : IWorkloadCommandSender
    {
        private readonly FakeMatterAdapter _adapter;
        public bool Ep0PowerSourceReadAttempted { get; private set; }
        public FaultyEp0ReadCommandSender(FakeMatterAdapter adapter) => _adapter = adapter;

        public ValueTask<WorkloadCommandDispatch> SendAdapterCommandAsync(
            string workloadId, Reeve.Adapters.Protocol.AdapterCommand command, CancellationToken ct)
        {
            _adapter.Handle(command);
            return ValueTask.FromResult(new WorkloadCommandDispatch(WorkloadCommandDispatchOutcome.Delivered, 1, 1, 0));
        }

        public Task<WorkloadCommandAwaitResult> SendAdapterCommandAndAwaitAsync(
            string workloadId, Reeve.Adapters.Protocol.AdapterCommand command, TimeSpan timeout, CancellationToken ct)
        {
            if (command.CommandKind == MatterAdapterSessionFrames.CommandKinds.ClusterRead)
            {
                var read = MatterAdapterSessionFrames.ReadPayload(command.PayloadJson, MatterProtocolJson.Default.MatterClusterReadRequest);
                if (read is { EndpointId: 0, ClusterId: PowerSource })
                {
                    Ep0PowerSourceReadAttempted = true;
                    return Task.FromResult(new WorkloadCommandAwaitResult(WorkloadCommandAwaitOutcome.SendFailed, null!));
                }
            }

            var responseJson = _adapter.Handle(command);
            if (responseJson is null)
                return Task.FromResult(new WorkloadCommandAwaitResult(WorkloadCommandAwaitOutcome.Timeout, null!));
            var response = new Reeve.Adapters.Protocol.AdapterCommandResponse(command.CorrelationId, true, PayloadJson: responseJson);
            return Task.FromResult(new WorkloadCommandAwaitResult(WorkloadCommandAwaitOutcome.Completed, response));
        }
    }

    [Fact]
    public async Task Reconnect_StoredInterview_NonBatteryNode_NoSpuriousTarget()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 202UL;

        harness.Adapter.SetClusterForEndpoint(0, Descriptor,
            $$"""{"0":[{"0":{{RootNodeDt}},"1":1}],"1":[{{Descriptor}}],"3":[1]}""");
        harness.Adapter.SetClusterForEndpoint(1, Descriptor,
            $$"""{"0":[{"0":{{ThermostatDt}},"1":1}],"1":[{{Descriptor}},{{Thermostat}}]}""");
        harness.Adapter.SetClusterForEndpoint(1, Thermostat, """{"0": 2100}""");

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Wired Thermostat", CancellationToken.None);
        MatterPluginTestSeam.NodeBatteryTargets(harness.Plugin, nodeId).Should().BeNull();

        harness.Adapter.ReadRequests.Clear();
        await harness.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);

        MatterPluginTestSeam.NodeBatteryTargets(harness.Plugin, nodeId)
            .Should().BeNull("a node without an EP0 battery must not gain a spurious battery target on reconnect");

        harness.Adapter.ReadRequests
            .Count(r => r.EndpointId == 0)
            .Should().Be(0,
                "a battery-less node must not trigger any EP0 read on the stored-interview reconnect path");
    }
}
