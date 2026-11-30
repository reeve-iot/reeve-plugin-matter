using AwesomeAssertions;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterIcdReinterviewDowngradeTests
{
    private static async Task<(MatterStateHarness Harness, ulong NodeId)> DiscoverEveClimateAsync(
        ulong nodeId, bool withVirtualClock = false)
    {
        var harness = withVirtualClock ? MatterStateHarness.CreateWithTime() : MatterStateHarness.Create();

        harness.Adapter.SetClusterForEndpoint(0, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":22,"1":1}],"1":[70,29],"3":[1]}""");

        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":769,"1":4}],"1":[513,29]}""");
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterThermostat, """{"18": 2100}""");

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.EmitDiscoveryAfterCommissionAsync(node, "Acme Thermostat", CancellationToken.None);

        harness.Sink.Discovered.Should().Contain(
            d => d.SourceId == $"{nodeId}:1" && d is DiscoveredClimateDevice,
            "the Eve must first be discovered as a Climate device on endpoint 1");
        harness.Sink.Discovered.Clear();
        return (harness, nodeId);
    }

    [Fact]
    public async Task ServerListReport_OnRootEndpoint0_WithNoStoredEp0Interview_DoesNotReinterview()
    {
        var (harness, nodeId) = await DiscoverEveClimateAsync(0xE0);
        var readsBefore = harness.Adapter.ReadRequests.Count;

        await harness.DeliverSubscribeEventAsync(nodeId, endpointId: 0,
            MatterClusterMapper.ClusterDescriptor, attribute: 1,
            valueJson: "[3,4,29,31,40,48,49,51,60,62,63,70]");

        harness.Sink.Discovered.Should().BeEmpty(
            "an EP0-only ServerList report (no stored EP0 interview) must NOT trigger a re-interview/re-emit");
        harness.Adapter.ReadRequests.Count.Should().Be(readsBefore,
            "an EP0 priming ServerList report must be a no-op — no Descriptor re-read / cluster re-probe");
    }

    [Fact]
    public async Task ServerListChange_OnApplicationEndpoint1_StillTriggersReinterview()
    {
        var (harness, nodeId) = await DiscoverEveClimateAsync(0xE1, withVirtualClock: true);

        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":769,"1":4}],"1":[513,6,29]}""");
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterOnOff, """{"0": true}""");

        await harness.DeliverSubscribeEventAsync(nodeId, endpointId: 1,
            MatterClusterMapper.ClusterDescriptor, attribute: 1, valueJson: "[513,6,29]");

        harness.Sink.Discovered.Should().BeEmpty(
            "the EP1 re-interview must be offloaded off the ingest pump, not run inline on delivery");

        harness.Time!.Advance(TimeSpan.FromSeconds(6));
        await harness.Plugin.LastReinterviewTask;

        harness.Sink.Discovered.Should().Contain(d => d.SourceId == $"{nodeId}:1",
            "a changed ServerList on a stored application endpoint (EP1) must still re-interview + re-emit");
    }

    [Fact]
    public async Task Reinterview_KnownClimateDevice_AllProbesTimeOut_KeepsClimate_NoUnknownEmitted()
    {
        var (harness, nodeId) = await DiscoverEveClimateAsync(0xE2);

        harness.Adapter.ClearClusters();

        var storedNode = await harness.Plugin.FabricStore.GetNodeAsync(nodeId);
        storedNode.Should().NotBeNull();
        var icdNode = storedNode! with { IsIcd = true };

        await harness.Plugin.EmitDiscoveryForNodeAsync(icdNode, "Acme Thermostat", CancellationToken.None);

        harness.Sink.Discovered.Should().NotContain(d => d is DiscoveredUnknownDevice,
            "a re-interview of a KNOWN Climate ICD whose probes all timed out must NOT downgrade it to Unknown");
    }

    [Fact]
    public async Task FirstDiscovery_ZeroClusters_StillEmitsUnknown()
    {
        var harness = MatterStateHarness.Create();

        var node = harness.MakeNode(0xE3);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Never Seen", CancellationToken.None);

        harness.Sink.Discovered.Should().ContainSingle(d => d is DiscoveredUnknownDevice,
            "a first-ever discovery with 0 clusters (no prior classification) must still emit Unknown");
    }
}
