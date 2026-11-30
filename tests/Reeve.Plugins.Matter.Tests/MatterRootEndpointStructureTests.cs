using AwesomeAssertions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterRootEndpointStructureTests
{
    private const uint Descriptor = MatterClusterMapper.ClusterDescriptor;
    private const uint BasicInformation = 0x0028;

    private static async Task<StoredNode> DiscoverMultiEndpointAsync(MatterStateHarness harness, ulong nodeId)
    {
        harness.Adapter.SetClusterForEndpoint(0, Descriptor,
            """{"0":[{"0":22,"1":1}],"1":[29,40],"3":[1,2]}""");
        foreach (ushort ep in new ushort[] { 1, 2 })
        {
            harness.Adapter.SetClusterForEndpoint(ep, Descriptor, """{"0":[{"0":256,"1":2}],"1":[6,29]}""");
            harness.Adapter.SetClusterForEndpoint(ep, MatterClusterMapper.ClusterOnOff, """{"0": true}""");
        }

        await harness.Plugin.EmitDiscoveryForNodeAsync(harness.MakeNode(nodeId), "Two Gang", CancellationToken.None);
        return (await harness.FabricStore().GetNodeAsync(nodeId))!;
    }

    [Fact]
    public async Task A_multi_endpoint_node_records_endpoint_zero_as_root_with_its_descriptor()
    {
        var harness = MatterStateHarness.Create();

        var node = await DiscoverMultiEndpointAsync(harness, 501UL);

        var root = node.EndpointStructure!.Should().ContainSingle(e => e.EndpointId == 0).Subject;
        root.Outcome.Should().Be(MatterEndpointOutcomes.Root);
        root.DescriptorRead.Should().BeTrue();
        root.DeviceTypes.Should().Equal(22u);
        root.ServerList.Should().Equal(29u, BasicInformation);
        root.ManufacturerClusters.Should().BeNull("endpoint 0 costs no extra read");
        node.EndpointStructure!.Where(e => e.EndpointId != 0).Select(e => e.Outcome)
            .Should().NotBeEmpty().And.OnlyContain(o => o == MatterEndpointOutcomes.Device);
    }

    [Fact]
    public async Task Endpoint_zero_is_not_a_device_and_does_not_enter_the_interviews()
    {
        var harness = MatterStateHarness.Create();

        var node = await DiscoverMultiEndpointAsync(harness, 502UL);

        harness.Sink.Discovered.Select(d => d.SourceId).Should().BeEquivalentTo("502:1", "502:2");
        node.Endpoints.Should().BeEquivalentTo(new ushort[] { 1, 2 });
        node.EndpointInterviews!.Select(i => i.EndpointId).Should().BeEquivalentTo(new ushort[] { 1, 2 });
    }

    [Fact]
    public async Task A_single_endpoint_node_records_endpoint_zero_as_root()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 503UL;
        harness.Adapter.SetClusterForEndpoint(0, Descriptor, """{"0":[{"0":22,"1":1}],"1":[29,40]}""");
        harness.Adapter.SetClusterForEndpoint(1, Descriptor, """{"0":[{"0":256,"1":2}],"1":[6,29]}""");
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterOnOff, """{"0": false}""");

        await harness.Plugin.EmitDiscoveryForNodeAsync(harness.MakeNode(nodeId), "Lamp", CancellationToken.None);

        var node = (await harness.FabricStore().GetNodeAsync(nodeId))!;
        var root = node.EndpointStructure!.Should().ContainSingle(e => e.EndpointId == 0).Subject;
        root.Outcome.Should().Be(MatterEndpointOutcomes.Root);
        root.DeviceTypes.Should().Equal(22u);
        root.ServerList.Should().Equal(29u, BasicInformation);
        node.EndpointStructure!.Should().ContainSingle(e => e.EndpointId == 1)
            .Which.Outcome.Should().Be(MatterEndpointOutcomes.Device);
        harness.Sink.Discovered.Should().ContainSingle().Which.SourceId.Should().Be("503:1");
    }

    [Fact]
    public async Task A_root_descriptor_that_does_not_answer_is_recorded_as_unreadable()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 504UL;
        harness.Adapter.SetClusterForEndpoint(1, Descriptor, """{"0":[{"0":256,"1":2}],"1":[6,29]}""");
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterOnOff, """{"0": false}""");

        await harness.Plugin.EmitDiscoveryForNodeAsync(harness.MakeNode(nodeId), "Lamp", CancellationToken.None);

        var node = (await harness.FabricStore().GetNodeAsync(nodeId))!;
        var root = node.EndpointStructure!.Should().ContainSingle(e => e.EndpointId == 0).Subject;
        root.Outcome.Should().Be(MatterEndpointOutcomes.Unreadable);
        root.DescriptorRead.Should().BeFalse();
        root.ServerList.Should().BeEmpty();
    }

    [Fact]
    public async Task A_later_pass_that_cannot_read_the_root_keeps_the_last_good_record()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 505UL;
        harness.Adapter.SetClusterForEndpoint(0, Descriptor, """{"0":[{"0":22,"1":1}],"1":[29,40]}""");
        harness.Adapter.SetClusterForEndpoint(1, Descriptor, """{"0":[{"0":256,"1":2}],"1":[6,29]}""");
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterOnOff, """{"0": false}""");
        await harness.Plugin.EmitDiscoveryForNodeAsync(harness.MakeNode(nodeId), "Lamp", CancellationToken.None);

        harness.Adapter.RemoveClusterForEndpoint(0, Descriptor);
        var stored = (await harness.FabricStore().GetNodeAsync(nodeId))!;
        await harness.Plugin.EmitDiscoveryForNodeAsync(stored, "Lamp", CancellationToken.None);

        var node = (await harness.FabricStore().GetNodeAsync(nodeId))!;
        node.EndpointStructure!.Should().ContainSingle(e => e.EndpointId == 0)
            .Which.Outcome.Should().Be(MatterEndpointOutcomes.Root);
    }

    [Fact]
    public async Task The_endpoint_view_lists_endpoint_zero_with_its_clusters()
    {
        var harness = MatterStateHarness.Create();
        await DiscoverMultiEndpointAsync(harness, 506UL);

        var payload = (await harness.Plugin.BuildViewAsync("endpoints", CancellationToken.None))!.Payload;

        payload.Should().Contain("### ep0");
        payload.Should().Contain($"**{MatterEndpointOutcomes.Root}**");
        payload.Should().Contain("`0x0028`", "the root's server list is rendered as a cluster table");
        payload.IndexOf("### ep0", StringComparison.Ordinal).Should()
            .BeLessThan(payload.IndexOf("### ep1", StringComparison.Ordinal), "endpoints are listed in order");
    }
}
