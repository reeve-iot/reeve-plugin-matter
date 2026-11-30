using System.Linq;
using AwesomeAssertions;
using Reeve.PluginAbstractions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public class MatterDescriptorDiscoveryTests
{
    [Fact]
    public async Task Discovery_UsesDescriptorDeviceType_ToDisambiguateBooleanStateAsContactSensor()
    {
        var harness = MatterStateHarness.Create();
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":21,"1":1}],"1":[69,29]}""");
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterBooleanState, """{"0": true}""");

        var node = harness.MakeNode(nodeId: 7);
        await harness.Plugin.EmitDiscoveryAfterCommissionAsync(node, "Front Door", System.Threading.CancellationToken.None);

        var discovered = harness.Sink.Discovered.Should().ContainSingle().Subject;
        discovered.Should().BeOfType<DiscoveredSensorDevice>(
            "the Descriptor DeviceTypeList (Contact Sensor) disambiguates BooleanState into a contact sensor, " +
            "not the 0x0100 light placeholder the node was commissioned with");
    }

    [Fact]
    public async Task Discovery_WithServerList_ProbesOnlyAdvertisedClusters()
    {
        var harness = MatterStateHarness.Create();
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":268,"1":2}],"1":[6,29]}""");
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");

        var node = harness.MakeNode(nodeId: 7);
        await harness.Plugin.EmitDiscoveryAfterCommissionAsync(node, "Lamp", System.Threading.CancellationToken.None);

        var probed = harness.Adapter.ReadRequests.Select(r => r.ClusterId).ToList();
        probed.Should().Contain(MatterClusterMapper.ClusterOnOff);
        probed.Should().NotContain(MatterClusterMapper.ClusterThermostat,
            "Thermostat is not in the advertised ServerList, so it must not be probed");
        harness.Sink.Discovered.Should().ContainSingle().Which.Should().BeOfType<DiscoveredLightDevice>(
            "device type 268=0x010C (ColorTemperatureLight) overrides OnOff-only cluster → Light not Switch");
    }

    [Fact]
    public async Task Discovery_WhenDescriptorUnavailable_FallsBackToBlindProbeOfFullMappedSet()
    {
        var harness = MatterStateHarness.Create();
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");

        var node = harness.MakeNode(nodeId: 7) with { DeviceTypeId = 0 };
        await harness.Plugin.EmitDiscoveryAfterCommissionAsync(node, "Lamp", System.Threading.CancellationToken.None);

        var probed = harness.Adapter.ReadRequests.Select(r => r.ClusterId).ToList();
        probed.Should().Contain(MatterClusterMapper.ClusterThermostat,
            "with no ServerList the discovery must blind-probe the whole mapped set (pre-Faza-3 behaviour)");
        harness.Sink.Discovered.Should().ContainSingle().Which.Should().BeOfType<DiscoveredSwitchDevice>();
    }
}
