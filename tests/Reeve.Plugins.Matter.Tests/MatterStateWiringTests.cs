using System.Collections.Concurrent;
using System.Reflection;
using System.Text;
using System.Text.Json;
using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Reeve.Adapters.Protocol;
using Reeve.Contracts.Devices.Canonical;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterStateWiringTests
{
    [Fact]
    public async Task Discovery_OnCommission_EmitsTypedDiscoveredDevice_WithDeviceLevelSourceId()
    {
        var harness = MatterStateHarness.Create();
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterLevelControl, """{"0": 254}""");

        var node = harness.MakeNode(nodeId: 7);
        await harness.Plugin.EmitDiscoveryAfterCommissionAsync(node, "Living Room Lamp", CancellationToken.None);

        var discovered = harness.Sink.Discovered.Should().ContainSingle().Subject;
        discovered.Should().BeOfType<DiscoveredLightDevice>();
        discovered.SourceId.Should().Be("7:1");
        discovered.FriendlyName.Should().Be("Living Room Lamp");
    }

    [Fact]
    public async Task Discovery_OnCommission_IssuesOneWildcardSubscribePerNode()
    {
        var harness = MatterStateHarness.Create();
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterLevelControl, """{"0": 200}""");

        var node = harness.MakeNode(nodeId: 7);
        await harness.Plugin.EmitDiscoveryAfterCommissionAsync(node, "Lamp", CancellationToken.None);

        harness.Adapter.SubscribeRequests.Should().ContainSingle(
            "discovery must issue exactly one wildcard subscribe per node, not one per cluster");
        var sub = harness.Adapter.SubscribeRequests.Single();
        sub.NodeId.Should().Be(7ul);
        sub.EndpointId.Should().Be(MatterWildcard.EndpointId, "wildcard endpoint sentinel 0xFFFF");
        sub.ClusterId.Should().Be(MatterWildcard.ClusterId, "wildcard cluster sentinel 0xFFFFFFFF");
        sub.IncludeEvents.Should().BeTrue("wildcard subscribe must also capture cluster events");
    }

    [Fact]
    public async Task Discovery_OnStartupResync_ReEmitsForAllStoredNodes()
    {
        var harness = MatterStateHarness.Create();
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterTemperatureMeasurement, """{"0": 2105}""");

        await harness.Plugin.FabricStore.SaveNodeAsync(
            harness.MakeNode(nodeId: 11) with { DeviceTypeId = 0 }, CancellationToken.None);
        await harness.Plugin.FabricStore.SaveNodeAsync(
            harness.MakeNode(nodeId: 22) with { DeviceTypeId = 0 }, CancellationToken.None);

        await harness.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);

        harness.Sink.Discovered.Select(d => d.SourceId).Should().BeEquivalentTo(new[] { "11:1", "22:1" });
        harness.Sink.Discovered.Should().AllBeOfType<DiscoveredSensorDevice>();
    }

    [Fact]
    public async Task Discovery_NodeWithNoMappedClusters_EmitsUnknownDevice_SoSourceStillResolves()
    {
        var harness = MatterStateHarness.Create();
        var node = harness.MakeNode(nodeId: 9);

        await harness.Plugin.EmitDiscoveryAfterCommissionAsync(node, "Mystery", CancellationToken.None);

        var discovered = harness.Sink.Discovered.Should().ContainSingle().Subject;
        discovered.Should().BeOfType<DiscoveredUnknownDevice>();
        discovered.SourceId.Should().Be("9:1");
    }

    [Fact]
    public async Task State_FirstSubscribeEvent_EmitsFullCanonicalSnapshot()
    {
        var harness = MatterStateHarness.Create();
        await harness.DeliverSubscribeEventAsync(nodeId: 5, endpointId: 1,
            clusterId: MatterClusterMapper.ClusterOnOff, attribute: 0, valueJson: "true");

        var (sourceId, canonical, _) = harness.Sink.TypedStates.Should().ContainSingle().Subject;
        sourceId.Should().Be("5:1");
        var sw = canonical.Should().BeOfType<SwitchDevice>().Subject;
        sw.SourceId.Should().Be("5:1");
        sw.Channels.Should().ContainSingle().Which.IsOn.Should().BeTrue();
    }

    [Fact]
    public async Task State_SecondAttributeUpdate_PreservesFirst_NoClobber()
    {
        var harness = MatterStateHarness.Create();

        await harness.DeliverSubscribeEventAsync(5, 1, MatterClusterMapper.ClusterLevelControl, 0, "254");
        await harness.DeliverSubscribeEventAsync(5, 1, MatterClusterMapper.ClusterOnOff, 0, "true");

        await harness.DeliverSubscribeEventAsync(5, 1, MatterClusterMapper.ClusterLevelControl, 0, "127");

        var (_, latest, _) = harness.Sink.TypedStates.Last();
        var light = latest.Should().BeOfType<LightDevice>().Subject;
        light.IsOn.Should().BeTrue("the earlier OnOff=true must be preserved across the brightness-only update");
        light.Brightness.Should().Be(50, "the brightness-only update must apply on top of the accumulated snapshot");
    }

    [Fact]
    public async Task State_AcrossClusters_AccumulatesIntoOneDevice()
    {
        var harness = MatterStateHarness.Create();
        await harness.DeliverSubscribeEventAsync(5, 1, MatterClusterMapper.ClusterThermostat, 0, "2105");
        await harness.DeliverSubscribeEventAsync(5, 1, MatterClusterMapper.ClusterThermostat, 17, "2200");
        await harness.DeliverSubscribeEventAsync(5, 1, MatterClusterMapper.ClusterThermostat, 28, "4");
        await harness.DeliverSubscribeEventAsync(5, 1, MatterClusterMapper.ClusterThermostat, 18, "1950");

        var (_, latest, _) = harness.Sink.TypedStates.Last();
        var climate = latest.Should().BeOfType<ClimateDevice>().Subject;
        climate.CurrentTemperature.Should().Be(21.05);
        climate.TargetTemperature.Should().Be(19.5, "the single-axis target reads the HEATING setpoint (0x0012) first, mirroring the command side");
        climate.Mode.Should().Be(ClimateModeTokens.Heat);
        climate.HeatingSetpoint.Should().Be(19.5, "attr 0x0012 accumulates into the dual heating setpoint");
        climate.CoolingSetpoint.Should().Be(22.0, "attr 0x0011 also surfaces as the dual cooling setpoint");
    }

    [Fact]
    public async Task State_Fan_AccumulatesPercentAndMode_IntoOneSnapshot()
    {
        var harness = MatterStateHarness.Create();
        await harness.DeliverSubscribeEventAsync(6, 1, MatterClusterMapper.ClusterFanControl, 0, "3");
        await harness.DeliverSubscribeEventAsync(6, 1, MatterClusterMapper.ClusterFanControl, 3, "60");

        var (sourceId, latest, _) = harness.Sink.TypedStates.Last();
        sourceId.Should().Be("6:1");
        var fan = latest.Should().BeOfType<FanDevice>().Subject;
        fan.IsOn.Should().BeTrue();
        fan.Percent.Should().Be(60);
    }

    [Fact]
    public async Task State_CarriesRawVendorPayload_VerbatimReport()
    {
        var harness = MatterStateHarness.Create();
        await harness.DeliverSubscribeEventAsync(5, 1, MatterClusterMapper.ClusterOnOff, 0, "true");

        var (_, _, raw) = harness.Sink.TypedStates.Should().ContainSingle().Subject;
        raw.Should().NotBeNullOrEmpty();
        raw.Should().ContainEquivalentOf("nodeId").And.ContainEquivalentOf("clusterId");
        raw.Should().ContainEquivalentOf("subscriptionId", "the raw payload is the whole verbatim report");
    }

    [Fact]
    public async Task State_UnmappedOnlyDevice_FallsBackToRawPath()
    {
        var harness = MatterStateHarness.Create();
        await harness.DeliverSubscribeEventAsync(5, 1, clusterId: 0x1234, attribute: 5, valueJson: "99");

        harness.Sink.TypedStates.Should().BeEmpty("an unmapped-only device has no canonical shape");
        var (sourceId, rawJson) = harness.Sink.RawStates.Should().ContainSingle().Subject;
        sourceId.Should().Be("5:1", "the raw fallback must use the SAME device-level source id");
        rawJson.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task SourceIdScheme_DiscoveryStateCommand_AllUseNodeEndpoint()
    {
        var harness = MatterStateHarness.Create();
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": false}""");

        var node = harness.MakeNode(nodeId: 42);
        await harness.Plugin.EmitDiscoveryAfterCommissionAsync(node, "Switch", CancellationToken.None);
        var discoveredId = harness.Sink.Discovered.Single().SourceId;

        await harness.DeliverSubscribeEventAsync(42, 1, MatterClusterMapper.ClusterOnOff, 0, "true");
        var stateId = harness.Sink.TypedStates.Last().SourceId;

        var command = new DeviceCommand(DeviceType.Switch, new[]
        {
            new DeviceCommandValue("switch.channels[0].isOn", CapabilityKind.Toggle, BoolValue: true),
        });
        await harness.Plugin.SendDeviceCommandAsync("42:1", command, CancellationToken.None);

        discoveredId.Should().Be("42:1");
        stateId.Should().Be("42:1");
        var invoke = harness.Adapter.InvokeRequests.Should().ContainSingle().Subject;
        invoke.NodeId.Should().Be(42UL);
        invoke.EndpointId.Should().Be((ushort)1);
        invoke.ClusterId.Should().Be(MatterClusterMapper.ClusterOnOff);
    }

    [Fact]
    public async Task Decommission_RemovesSameDeviceLevelSourceId()
    {
        var harness = MatterStateHarness.Create();
        await harness.Plugin.FabricStore.SaveNodeAsync(harness.MakeNode(nodeId: 8), CancellationToken.None);

        await harness.DeliverDecommissionResponseAsync(nodeId: 8, success: true);

        harness.Sink.Removed.Should().ContainSingle().Which.Should().Be("8:1");
    }

    [Fact]
    public async Task RawHatch_CommandNameSelector_AddressesSpecificAttribute()
    {
        var harness = MatterStateHarness.Create();

        await harness.Plugin.SendDeviceCommandAsync(
            "33:1", "cluster/8/attribute/0", "200", CancellationToken.None);

        var write = harness.Adapter.WriteRequests.Should().ContainSingle().Subject;
        write.NodeId.Should().Be(33UL);
        write.EndpointId.Should().Be((ushort)1);
        write.ClusterId.Should().Be(MatterClusterMapper.ClusterLevelControl);
        write.AttributeId.Should().Be(0u);
        write.ValueJson.Should().Be("200");
    }

    [Fact]
    public async Task RawHatch_HexSelector_AlsoSupported()
    {
        var harness = MatterStateHarness.Create();
        await harness.Plugin.SendDeviceCommandAsync(
            "33:1", "cluster/0x0008/attribute/0x0000", "200", CancellationToken.None);

        var write = harness.Adapter.WriteRequests.Should().ContainSingle().Subject;
        write.ClusterId.Should().Be(MatterClusterMapper.ClusterLevelControl);
        write.AttributeId.Should().Be(0u);
    }

    [Fact]
    public async Task RawHatch_UnmappedCluster_Rejected()
    {
        var harness = MatterStateHarness.Create();
        var act = async () => await harness.Plugin.SendDeviceCommandAsync(
            "33:1", "cluster/0x1234/attribute/0", "1", CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*not in the Matter plugin*");
        harness.Adapter.WriteRequests.Should().BeEmpty();
        harness.Adapter.InvokeRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task RawHatch_NoSelector_Rejected()
    {
        var harness = MatterStateHarness.Create();
        var act = async () => await harness.Plugin.SendDeviceCommandAsync(
            "33:1", commandName: "set", payloadJson: "true", CancellationToken.None);

        await act.Should().ThrowAsync<ArgumentException>();
        harness.Adapter.WriteRequests.Should().BeEmpty();
        harness.Adapter.InvokeRequests.Should().BeEmpty();
    }
}
