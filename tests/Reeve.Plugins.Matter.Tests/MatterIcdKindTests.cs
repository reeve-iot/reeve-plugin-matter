using AwesomeAssertions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterIcdKindTests
{
    private const ulong NodeId = 0x70;

    private const uint IcdCluster = MatterClusterMapper.ClusterIcdManagement;

    [Fact]
    public async Task A_short_idle_time_device_is_recorded_as_SIT()
    {
        var harness = await DiscoverIcdAsync(featureMap: 0b0011, operatingMode: 0);

        var node = await StoredAsync(harness);
        node.IcdFeatureMap.Should().Be(0b0011);
        node.IcdOperatingMode.Should().Be(0);
        (await StatusMarkdownAsync(harness)).Should().Contain("| SIT |");
    }

    [Fact]
    public async Task A_long_idle_time_device_is_recorded_as_LIT()
    {
        var harness = await DiscoverIcdAsync(featureMap: 0b0111, operatingMode: 1);

        var node = await StoredAsync(harness);
        node.IcdFeatureMap.Should().Be(0b0111);
        node.IcdOperatingMode.Should().Be(1);
        (await StatusMarkdownAsync(harness)).Should().Contain("| LIT |");
    }

    [Fact]
    public async Task A_device_that_supports_long_idle_time_but_runs_as_SIT_is_not_called_LIT()
    {
        var harness = await DiscoverIcdAsync(featureMap: 0b1111, operatingMode: 0);

        (await StatusMarkdownAsync(harness)).Should().Contain("| LIT-capable |");
    }

    [Fact]
    public async Task A_device_that_did_not_answer_the_read_stays_unqualified()
    {
        var harness = MatterStateHarness.Create();
        harness.Adapter.SetClusterForEndpoint(0, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":22,"1":1}],"1":[70,29],"3":[1]}""");
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":769,"1":4}],"1":[513,29]}""");
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterThermostat, """{"18": 2100}""");

        await harness.Plugin.EmitDiscoveryForNodeAsync(harness.MakeNode(NodeId), "Eve", CancellationToken.None);

        var node = await StoredAsync(harness);
        node.IsIcd.Should().BeTrue("the cluster is in the EP0 ServerList — that part is unchanged");
        node.IcdFeatureMap.Should().BeNull();
        node.IcdOperatingMode.Should().BeNull();
        (await StatusMarkdownAsync(harness)).Should().Contain("| ICD |");
    }

    [Fact]
    public async Task A_node_that_is_not_an_icd_costs_no_extra_read()
    {
        var harness = MatterStateHarness.Create();
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterDescriptor, """{"0":[{"0":256,"1":2}],"1":[6,29]}""");
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");

        await harness.Plugin.EmitDiscoveryForNodeAsync(harness.MakeNode(NodeId), "Light", CancellationToken.None);

        harness.Adapter.ReadRequests.Should().NotContain(r => r.ClusterId == IcdCluster);
        (await StatusMarkdownAsync(harness)).Should().Contain("| no |");
    }

    [Fact]
    public async Task The_kind_survives_a_restart_because_it_is_persisted()
    {
        var harness = await DiscoverIcdAsync(featureMap: 0b0011, operatingMode: 0);

        var restarted = MatterStateHarness.RestartOver(harness, harness.Sink);

        (await StatusMarkdownAsync(restarted)).Should().Contain("| SIT |");
    }

    private static async Task<MatterStateHarness> DiscoverIcdAsync(uint featureMap, uint operatingMode)
    {
        var harness = MatterStateHarness.Create();

        harness.Adapter.SetClusterForEndpoint(0, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":22,"1":1}],"1":[70,29],"3":[1]}""");
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":769,"1":4}],"1":[513,29]}""");
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterThermostat, """{"18": 2100}""");
        harness.Adapter.SetClusterForEndpoint(0, IcdCluster, $$"""{"65532": {{featureMap}}, "8": {{operatingMode}}}""");

        await harness.Plugin.EmitDiscoveryForNodeAsync(harness.MakeNode(NodeId), "Eve", CancellationToken.None);
        return harness;
    }

    private static async Task<StoredNode> StoredAsync(MatterStateHarness harness)
    {
        var node = await harness.FabricStore().GetNodeAsync(NodeId, CancellationToken.None);
        node.Should().NotBeNull("discovery must have persisted the node");
        return node!;
    }

    private static async Task<string> StatusMarkdownAsync(MatterStateHarness harness)
    {
        var content = await harness.Plugin.BuildViewAsync("status", CancellationToken.None);
        content.Should().NotBeNull();
        return content!.Payload;
    }
}
