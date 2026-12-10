using System.Linq;
using AwesomeAssertions;
using Reeve.PluginAbstractions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterSedDiscoveryTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("{}")]
    [InlineData("{  }")]
    public void HasAnyAttribute_ReturnsFalse_ForNullEmptyOrEmptyObject(string? json)
    {
        MatterClusterMapper.HasAnyAttribute(json).Should().BeFalse(
            "null, empty, whitespace, and '{{}}' are all 'no attributes'");
    }

    [Theory]
    [InlineData("""{"0": true}""")]
    [InlineData("""{"0": 42}""")]
    [InlineData("""{"17": 2150}""")]
    [InlineData("""{"0":[{"0":769,"1":4}],"1":[3,29,513]}""")]
    public void HasAnyAttribute_ReturnsTrue_ForObjectWithAtLeastOneProperty(string json)
    {
        MatterClusterMapper.HasAnyAttribute(json).Should().BeTrue(
            "any non-empty JSON object indicates the cluster returned real attribute data");
    }

    [Fact]
    public async Task ProbeLoop_EmptyObjectRead_IsNotCountedAsPresent()
    {
        var harness = MatterStateHarness.Create();
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterElectricalPowerMeasurement, "{}");

        var node = harness.MakeNode(nodeId: 7) with { DeviceTypeId = 0 };
        await harness.Plugin.EmitDiscoveryAfterCommissionAsync(node, "Lamp", CancellationToken.None);

        var discovered = harness.Sink.Discovered.Should().ContainSingle().Subject;
        discovered.Should().BeOfType<DiscoveredSwitchDevice>(
            "a '{{}}' response for ElectricalPowerMeasurement is not presence — only OnOff is real");
    }

    [Fact]
    public async Task ProbeLoop_EmptyObjectRead_IsNotSeededIntoAccumulator()
    {
        var harness = MatterStateHarness.Create();
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": false}""");
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterTemperatureMeasurement, "{}");
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterRelativeHumidityMeasurement, "{}");

        var node = harness.MakeNode(nodeId: 7) with { DeviceTypeId = 0 };
        await harness.Plugin.EmitDiscoveryAfterCommissionAsync(node, "Switch", CancellationToken.None);

        harness.Sink.Discovered.Should().ContainSingle().Which.Should().BeOfType<DiscoveredSwitchDevice>();
    }

    [Fact]
    public async Task SecondChanceDescriptor_WhenDedicatedReadTimesOut_UsesProbeLoopDescriptorResult()
    {
        var harness = MatterStateHarness.Create();

        harness.Adapter.SetClusterFailFirstNReadsForEndpoint(1, MatterClusterMapper.ClusterDescriptor, 1);
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":769,"1":4}],"1":[29,513]}""");

        harness.Adapter.SetCluster(MatterClusterMapper.ClusterElectricalPowerMeasurement, """{"4": 230000}""");
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterTemperatureMeasurement, """{"0": 2150}""");

        var node = harness.MakeNode(nodeId: 7);
        await harness.Plugin.EmitDiscoveryAfterCommissionAsync(node, "Thermostat Beta", CancellationToken.None);

        harness.Adapter.ReadRequests.Should().Contain(
            r => r.EndpointId == 1 && r.ClusterId == MatterClusterMapper.ClusterOnOff,
            "with the dedicated Descriptor read lost, the probe loop reads every mapped cluster");

        var discovered = harness.Sink.Discovered.Should().ContainSingle().Subject;
        discovered.Should().BeOfType<DiscoveredClimateDevice>(
            "the probe loop's Descriptor answer re-derives device type 769 and its ServerList");

        var deviceSourceId = $"7:1";
        var snapshot = MatterPluginTestSeam.AccumulatorSnapshot(harness.Plugin, deviceSourceId);
        snapshot.Should().NotContainKey(MatterClusterMapper.ClusterElectricalPowerMeasurement,
            "ElectricalPowerMeasurement is not in the ServerList — the probe must evict it");
        snapshot.Should().NotContainKey(MatterClusterMapper.ClusterOnOff,
            "OnOff is not in the ServerList — the probe must evict it");
        snapshot.Should().NotContainKey(MatterClusterMapper.ClusterTemperatureMeasurement,
            "TemperatureMeasurement is not in the ServerList — the probe must evict it");
    }

    [Fact]
    public async Task SecondChanceDescriptor_KeepsListedClusters_AndEvictsTheRest()
    {
        var harness = MatterStateHarness.Create();

        harness.Adapter.SetClusterFailFirstNReadsForEndpoint(1, MatterClusterMapper.ClusterDescriptor, 1);
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":769,"1":4}],"1":[29,6,513]}""");
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterElectricalPowerMeasurement, """{"4": 230000}""");

        var node = harness.MakeNode(nodeId: 7);
        await harness.Plugin.EmitDiscoveryAfterCommissionAsync(node, "Thermostat Beta", CancellationToken.None);

        var snapshot = MatterPluginTestSeam.AccumulatorSnapshot(harness.Plugin, "7:1");
        snapshot.Should().ContainKey(MatterClusterMapper.ClusterOnOff,
            "OnOff is in the ServerList the probe loop's Descriptor answer lists");
        snapshot.Should().NotContainKey(MatterClusterMapper.ClusterElectricalPowerMeasurement,
            "ElectricalPowerMeasurement is not in that ServerList");
    }

    [Fact]
    public async Task DedicatedDescriptor_ClustersOutsideServerList_AreNotProbed()
    {
        var harness = MatterStateHarness.Create();
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":769,"1":4}],"1":[29,513]}""");
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterElectricalPowerMeasurement, """{"4": 230000}""");

        var node = harness.MakeNode(nodeId: 7);
        await harness.Plugin.EmitDiscoveryAfterCommissionAsync(node, "Thermostat Beta", CancellationToken.None);

        harness.Adapter.ReadRequests.Should().NotContain(
            r => r.EndpointId == 1 && r.ClusterId == MatterClusterMapper.ClusterOnOff,
            "a readable Descriptor limits the probe to the clusters its ServerList names");
        var discovered = harness.Sink.Discovered.Should().ContainSingle().Subject;
        discovered.Should().BeOfType<DiscoveredClimateDevice>(
            "clusters not in the Descriptor ServerList take no part in the classification; deviceType 769 → climate");
    }

    [Fact]
    public void Mapper_DeviceType769_WithNoThermostatData_ReturnsClimateDevice()
    {
        var result = MatterClusterMapper.Map(
            "281474976710657:1",
            "Thermostat Beta",
            new Dictionary<uint, string>(),
            deviceTypeId: 769u);

        result.Should().BeOfType<DiscoveredClimateDevice>(
            "deviceTypeId=769 (Thermostat) must produce DiscoveredClimateDevice even with no cluster data");
    }

    [Fact]
    public void Mapper_DeviceType769_WithNoThermostatData_HasExpectedFeatures()
    {
        var result = (DiscoveredClimateDevice)MatterClusterMapper.Map(
            "281474976710657:1",
            "Thermostat Beta",
            new Dictionary<uint, string>(),
            deviceTypeId: 769u);

        result.CurrentTemperature.Should().NotBeNull("current temp is always declared for climate");
        result.TargetTemperature.Should().NotBeNull("target temp is always declared for climate");
        result.Mode.Should().NotBeNull("mode is always declared for climate");
        result.HeatingSetpoint.Should().BeNull("no dual setpoints when thermostat data absent");
        result.CoolingSetpoint.Should().BeNull("no dual setpoints when thermostat data absent");
        result.CurrentHumidity.Should().BeNull("no humidity when RelativeHumidity cluster absent");
    }

    [Fact]
    public void Mapper_DeviceType769_ThermostatClusterPresentTakesPriority()
    {
        var result = MatterClusterMapper.Map(
            "src", "Thermo",
            new Dictionary<uint, string>
            {
                [MatterClusterMapper.ClusterThermostat] = """{"17":1500,"18":2600}""",
            },
            deviceTypeId: 769u);

        result.Should().BeOfType<DiscoveredClimateDevice>();
        var climate = (DiscoveredClimateDevice)result;
        climate.HeatingSetpoint.Should().NotBeNull();
        climate.CoolingSetpoint.Should().NotBeNull();
    }

    [Fact]
    public void Mapper_DeviceType0_WithNoThermostatData_ReturnsUnknown_NotClimate()
    {
        var result = MatterClusterMapper.Map(
            "src", "Unknown Device",
            new Dictionary<uint, string>(),
            deviceTypeId: 0u);

        result.Should().BeOfType<DiscoveredUnknownDevice>(
            "no cluster data and no device type hint → unknown device, not fabricated as climate");
    }

    [Fact]
    public async Task StoredNode_WithLabel_UsedsLabelAsFriendlyNameOnRediscovery()
    {
        var harness = MatterStateHarness.Create();
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");

        var node = harness.MakeNode(nodeId: 281474976710657UL, label: "Thermostat Beta");
        await harness.Plugin.FabricStore.SaveNodeAsync(node, CancellationToken.None);

        await harness.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);

        var discovered = harness.Sink.Discovered.Should().ContainSingle().Subject;
        discovered.FriendlyName.Should().Be("Thermostat Beta",
            "the stored label must be used as friendlyName on rediscovery, not 'Matter Device {{nodeId}}'");
    }

    [Fact]
    public async Task StoredNode_WithNullLabel_FallsBackToGenericFriendlyName()
    {
        var harness = MatterStateHarness.Create();
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");

        var node = harness.MakeNode(nodeId: 999UL, label: null);
        await harness.Plugin.FabricStore.SaveNodeAsync(node, CancellationToken.None);

        await harness.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);

        var discovered = harness.Sink.Discovered.Should().ContainSingle().Subject;
        discovered.FriendlyName.Should().Be("Matter Device 999",
            "when no label is stored, fall back to the generic 'Matter Device {{nodeId}}' name");
    }

    [Fact]
    public async Task StoredNode_Label_PersistedAndRestoredOnRoundTrip()
    {
        var harness = MatterStateHarness.Create();
        var node = harness.MakeNode(nodeId: 123UL, label: "Acme Thermostat Living Room");
        await harness.Plugin.FabricStore.SaveNodeAsync(node, CancellationToken.None);

        var retrieved = await harness.Plugin.FabricStore.GetNodeAsync(123UL, CancellationToken.None);

        retrieved.Should().NotBeNull();
        retrieved!.Label.Should().Be("Acme Thermostat Living Room",
            "the Label field must survive a FabricStore save/load round-trip");
    }

    [Fact]
    public async Task StoredNode_NullLabel_RoundTripsAsNull()
    {
        var harness = MatterStateHarness.Create();
        var node = harness.MakeNode(nodeId: 124UL, label: null);
        await harness.Plugin.FabricStore.SaveNodeAsync(node, CancellationToken.None);

        var retrieved = await harness.Plugin.FabricStore.GetNodeAsync(124UL, CancellationToken.None);

        retrieved!.Label.Should().BeNull("null label must round-trip as null");
    }
}
