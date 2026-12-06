using AwesomeAssertions;
using Reeve.Contracts.Devices.Canonical;
using Reeve.PluginAbstractions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterClimateBatteryAssociationTests
{
    private const uint Descriptor = MatterClusterMapper.ClusterDescriptor;
    private const uint PowerSource = MatterClusterMapper.ClusterPowerSource;
    private const uint Thermostat = MatterClusterMapper.ClusterThermostat;
    private const uint OnOff = MatterClusterMapper.ClusterOnOff;

    private const int RootNodeDt = 22;
    private const int AggregatorDt = 14;
    private const int ThermostatDt = 769;

    private const string BatteryPowerSourceJson = """{"12": 200, "14": 0}""";
    private const string MainsPowerSourceJson = """{"0": 1}""";

    [Fact]
    public async Task SingleDeviceNode_Ep0Battery_Ep1Thermostat_StampsBatteryOntoEp1AndRecordsTarget()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 100UL;

        harness.Adapter.SetClusterForEndpoint(0, Descriptor,
            $$"""{"0":[{"0":{{RootNodeDt}},"1":1}],"1":[{{Descriptor}},{{PowerSource}}],"3":[1]}""");
        harness.Adapter.SetClusterForEndpoint(0, PowerSource, BatteryPowerSourceJson);

        harness.Adapter.SetClusterForEndpoint(1, Descriptor,
            $$"""{"0":[{"0":{{ThermostatDt}},"1":1}],"1":[{{Descriptor}},{{Thermostat}}]}""");
        harness.Adapter.SetClusterForEndpoint(1, Thermostat, """{"0": 2100}""");

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Acme Thermostat", CancellationToken.None);

        var climate = harness.Sink.Discovered
            .Should().ContainSingle(d => d.SourceId == $"{nodeId}:1").Subject
            .Should().BeOfType<DiscoveredClimateDevice>().Subject;
        climate.BatteryLevel.Should().NotBeNull(
            "EP0 PowerSource battery must be stamped onto the EP1 climate device");

        MatterPluginTestSeam.NodeBatteryTargets(harness.Plugin, nodeId)
            .Should().BeEquivalentTo(new[] { $"{nodeId}:1" },
                "the EP1 source id must be recorded as the battery target for this node");
    }

    [Fact]
    public async Task Ep0Aggregator_WithEp0Battery_DoesNotStampOntoChildren_NoTarget()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 101UL;

        harness.Adapter.SetClusterForEndpoint(0, Descriptor,
            $$"""{"0":[{"0":{{AggregatorDt}},"1":1}],"1":[{{Descriptor}},{{PowerSource}}],"3":[1]}""");
        harness.Adapter.SetClusterForEndpoint(0, PowerSource, BatteryPowerSourceJson);

        harness.Adapter.SetClusterForEndpoint(1, Descriptor,
            $$"""{"0":[{"0":256,"1":1}],"1":[{{Descriptor}},{{OnOff}}]}""");
        harness.Adapter.SetClusterForEndpoint(1, OnOff, """{"0": true}""");

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Bridge", CancellationToken.None);

        MatterPluginTestSeam.NodeBatteryTargets(harness.Plugin, nodeId)
            .Should().BeNull("an Aggregator's EP0 PowerSource must not be associated with bridged children");
    }

    [Fact]
    public async Task Ep0MainsPowerSource_NoBatteryAttrs_IsNoOp_NoTarget()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 102UL;

        harness.Adapter.SetClusterForEndpoint(0, Descriptor,
            $$"""{"0":[{"0":{{RootNodeDt}},"1":1}],"1":[{{Descriptor}},{{PowerSource}}],"3":[1]}""");
        harness.Adapter.SetClusterForEndpoint(0, PowerSource, MainsPowerSourceJson);

        harness.Adapter.SetClusterForEndpoint(1, Descriptor,
            $$"""{"0":[{"0":{{ThermostatDt}},"1":1}],"1":[{{Descriptor}},{{Thermostat}}]}""");
        harness.Adapter.SetClusterForEndpoint(1, Thermostat, """{"0": 2100}""");

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Wired Thermostat", CancellationToken.None);

        var climate = harness.Sink.Discovered
            .Should().ContainSingle(d => d.SourceId == $"{nodeId}:1").Subject
            .Should().BeOfType<DiscoveredClimateDevice>().Subject;
        climate.BatteryLevel.Should().BeNull("a mains/wired EP0 PowerSource carries no battery to stamp");
        MatterPluginTestSeam.NodeBatteryTargets(harness.Plugin, nodeId)
            .Should().BeNull("a mains/wired EP0 PowerSource records no battery target");
    }

    [Fact]
    public async Task Ep1WithOwnPowerSource_Ep0BatteryNotStampedOver_NoTarget()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 103UL;

        harness.Adapter.SetClusterForEndpoint(0, Descriptor,
            $$"""{"0":[{"0":{{RootNodeDt}},"1":1}],"1":[{{Descriptor}},{{PowerSource}}],"3":[1]}""");
        harness.Adapter.SetClusterForEndpoint(0, PowerSource, BatteryPowerSourceJson);

        harness.Adapter.SetClusterForEndpoint(1, Descriptor,
            $$"""{"0":[{"0":{{ThermostatDt}},"1":1}],"1":[{{Descriptor}},{{Thermostat}},{{PowerSource}}]}""");
        harness.Adapter.SetClusterForEndpoint(1, Thermostat, """{"0": 2100}""");
        harness.Adapter.SetClusterForEndpoint(1, PowerSource, """{"12": 100, "14": 0}""");

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Self-powered", CancellationToken.None);

        MatterPluginTestSeam.NodeBatteryTargets(harness.Plugin, nodeId)
            .Should().BeNull("an endpoint with its own PowerSource must not be a battery target for EP0");

        var climate = harness.Sink.Discovered
            .Should().ContainSingle(d => d.SourceId == $"{nodeId}:1").Subject
            .Should().BeOfType<DiscoveredClimateDevice>().Subject;
        climate.BatteryLevel.Should().NotBeNull("EP1's own PowerSource still declares BatteryLevel");
    }

    [Fact]
    public async Task Live_Ep0PowerSourceReport_EmitsTypedStateForEp1Source()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 104UL;

        harness.Adapter.SetClusterForEndpoint(0, Descriptor,
            $$"""{"0":[{"0":{{RootNodeDt}},"1":1}],"1":[{{Descriptor}},{{PowerSource}}],"3":[1]}""");
        harness.Adapter.SetClusterForEndpoint(0, PowerSource, """{"12": 100, "14": 0}""");

        harness.Adapter.SetClusterForEndpoint(1, Descriptor,
            $$"""{"0":[{"0":{{ThermostatDt}},"1":1}],"1":[{{Descriptor}},{{Thermostat}}]}""");
        harness.Adapter.SetClusterForEndpoint(1, Thermostat, """{"0": 2100}""");

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Acme Thermostat", CancellationToken.None);
        harness.Sink.TypedStates.Clear();

        await harness.DeliverSubscribeEventAsync(nodeId, endpointId: 0,
            PowerSource, attribute: 12, valueJson: "200");

        var emit = harness.Sink.TypedStates
            .Should().ContainSingle(s => s.SourceId == $"{nodeId}:1",
                "EP0 PowerSource report must be redirected to the associated EP1 source").Subject;
        emit.State.Should().BeOfType<ClimateDevice>()
            .Which.BatteryLevel.Should().Be(100.0,
                "the redirected report must update the EP1 climate's BatteryLevel to 200÷2 = 100.0 %");

        harness.Sink.TypedStates.Should().HaveCount(1,
            "the redirected EP0 report must emit exactly one typed state (the EP1 source), not also fall through");
        harness.Sink.TypedStates.Should().NotContain(s => s.SourceId.EndsWith(":0"),
            "no typed state may be emitted for the dead utility EP0 source");
        harness.Sink.RawStates.Should().NotContain(s => s.SourceId.EndsWith(":0"),
            "no raw state may be emitted for the dead utility EP0 source either — the live-routing `return;` must " +
            "stop the redirected report from being re-processed by the generic path (which would emit for {{node}}:0)");
    }

    [Fact]
    public async Task SingleEndpointNode_EmptyPartsList_Ep0Battery_StampsBatteryOntoEp1AndRecordsTarget()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 105UL;

        harness.Adapter.SetClusterForEndpoint(0, Descriptor,
            $$"""{"0":[{"0":{{RootNodeDt}},"1":1}],"1":[{{Descriptor}},{{PowerSource}}]}""");
        harness.Adapter.SetClusterForEndpoint(0, PowerSource, BatteryPowerSourceJson);

        harness.Adapter.SetClusterForEndpoint(1, Descriptor,
            $$"""{"0":[{"0":{{ThermostatDt}},"1":1}],"1":[{{Descriptor}},{{Thermostat}}]}""");
        harness.Adapter.SetClusterForEndpoint(1, Thermostat, """{"0": 2100}""");

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Acme Thermostat (single-endpoint)", CancellationToken.None);

        var climate = harness.Sink.Discovered
            .Should().ContainSingle(d => d.SourceId == $"{nodeId}:1").Subject
            .Should().BeOfType<DiscoveredClimateDevice>().Subject;
        climate.BatteryLevel.Should().NotBeNull(
            "EP0 PowerSource battery must be stamped onto the EP1 climate device on the single-endpoint path");

        MatterPluginTestSeam.NodeBatteryTargets(harness.Plugin, nodeId)
            .Should().BeEquivalentTo(new[] { $"{nodeId}:1" },
                "the single-endpoint fall-through must record the EP1 source id as the node's battery target");
    }
}
