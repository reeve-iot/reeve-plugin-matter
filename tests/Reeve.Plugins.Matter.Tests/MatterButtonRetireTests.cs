using AwesomeAssertions;
using Reeve.PluginAbstractions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterButtonRetireTests
{
    private const ulong NodeId = 962UL;
    private const uint Descriptor = MatterClusterMapper.ClusterDescriptor;
    private const uint Av = MatterClusterMapper.ClusterCameraAvStreamManagement;
    private const uint Switch = MatterClusterMapper.ClusterSwitch;
    private const uint PowerSource = MatterClusterMapper.ClusterPowerSource;
    private const uint CameraType = 0x0142u;
    private const uint Doorbell = 0x0148u;
    private const uint GenericSwitch = 0x000Fu;
    private const string AvJson = """{"0":2,"65529":[],"65531":[0]}""";
    private const string PsJson = """{"0":1,"12":150,"14":0,"31":[],"65531":[0,12,14,31]}""";

    private static string SwitchWith(uint featureMap) =>
        $$"""{"0":0,"1":2,"2":0,"65528":[],"65529":[],"65531":[0,1,2,65532],"65532":{{featureMap}}}""";

    private static string Src(ushort endpoint) => MatterPlugin.DeviceSourceId(NodeId, endpoint);

    private static void Endpoint(
        MatterStateHarness h, ushort id, uint deviceType, ushort[] parts, params (uint Cluster, string Json)[] clusters)
    {
        h.Adapter.SetClusterForEndpoint(id, Descriptor,
            $$"""{"0":[{"0":{{deviceType}},"1":1}],"1":[29{{string.Concat(clusters.Select(c => "," + c.Cluster))}}],"3":[{{string.Join(",", parts)}}]}""");
        foreach (var (cluster, json) in clusters) h.Adapter.SetClusterForEndpoint(id, cluster, json);
    }

    private static async Task<MatterStateHarness> NodeAsync(Action<MatterStateHarness> build, ushort[] topLevel)
    {
        var h = MatterStateHarness.Create();
        h.Adapter.SetClusterForEndpoint(0, Descriptor, $$"""{"0":[{"0":22,"1":1}],"1":[29],"3":[{{string.Join(",", topLevel)}}]}""");
        build(h);
        await h.Plugin.EmitDiscoveryForNodeAsync(h.MakeNode(NodeId), "Node", CancellationToken.None);
        return h;
    }

    [Fact]
    public async Task A_redescribe_before_the_live_walk_does_not_orphan_the_old_button_device()
    {
        var h = await NodeAsync(h =>
        {
            Endpoint(h, 1, CameraType, [], (Av, AvJson));
            Endpoint(h, 2, Doorbell, [], (Switch, SwitchWith(0x02 | 0x04)));
        }, [1, 2]);
        var old = h.Sink.Discovered.OfType<DiscoveredSceneControllerDevice>().Should().ContainSingle().Subject.SourceId;
        Endpoint(h, 1, CameraType, [2], (Av, AvJson));

        await h.Plugin.RedescribeDeviceAsync(Src(1), new RedescribeOptions(), CancellationToken.None);
        var stored = await h.Plugin.FabricStore.GetNodeAsync(NodeId, CancellationToken.None);
        await h.Plugin.EmitDiscoveryForNodeAsync(stored!, "Node", CancellationToken.None);

        h.Sink.Removed.Should().Contain(old, "the first live walk after a describe-only walk must still retire it");
    }

    [Fact]
    public async Task An_undeclared_button_whose_switch_read_fails_keeps_the_old_button_device()
    {
        var h = await NodeAsync(h =>
            Endpoint(h, 1, Doorbell, [], (Switch, SwitchWith(0x02 | 0x04)), (PowerSource, PsJson)), [1]);
        var old = h.Sink.Discovered.OfType<DiscoveredSceneControllerDevice>().Should().ContainSingle().Subject.SourceId;
        old.Should().Be(Src(0));

        h.Adapter.SetClusterFailFirstNReadsForEndpoint(1, Switch, 100_000);
        var stored = await h.Plugin.FabricStore.GetNodeAsync(NodeId, CancellationToken.None);
        await h.Plugin.EmitDiscoveryForNodeAsync(stored!, "Node", CancellationToken.None);

        h.Sink.Removed.Should().NotContain(old, "a failed Switch read is unknown, not 'no button'");
    }

    [Fact]
    public async Task A_node_removed_after_a_describe_only_walk_still_removes_the_old_button_device()
    {
        var h = await NodeAsync(h =>
        {
            Endpoint(h, 1, CameraType, [], (Av, AvJson));
            Endpoint(h, 2, Doorbell, [], (Switch, SwitchWith(0x02 | 0x04)));
        }, [1, 2]);
        var old = h.Sink.Discovered.OfType<DiscoveredSceneControllerDevice>().Should().ContainSingle().Subject.SourceId;
        Endpoint(h, 1, CameraType, [2], (Av, AvJson));

        await h.Plugin.RedescribeDeviceAsync(Src(1), new RedescribeOptions(), CancellationToken.None);
        await h.DeliverDecommissionResponseAsync(NodeId, success: true);

        h.Sink.Removed.Should().Contain(old);
    }

    [Fact]
    public async Task A_node_removed_after_a_degraded_walk_still_removes_the_old_button_device()
    {
        var h = await NodeAsync(h =>
            Endpoint(h, 1, Doorbell, [], (Switch, SwitchWith(0x02 | 0x04)), (PowerSource, PsJson)), [1]);
        var old = h.Sink.Discovered.OfType<DiscoveredSceneControllerDevice>().Should().ContainSingle().Subject.SourceId;

        h.Adapter.SetClusterFailFirstNReadsForEndpoint(1, Switch, 100_000);
        var stored = await h.Plugin.FabricStore.GetNodeAsync(NodeId, CancellationToken.None);
        await h.Plugin.EmitDiscoveryForNodeAsync(stored!, "Node", CancellationToken.None);
        await h.DeliverDecommissionResponseAsync(NodeId, success: true);

        h.Sink.Removed.Should().Contain(old);
    }

    [Fact]
    public async Task A_button_endpoint_with_no_cluster_read_is_not_retired()
    {
        var h = await NodeAsync(h => Endpoint(h, 1, GenericSwitch, [], (Switch, SwitchWith(0x02 | 0x04))), [1]);
        var old = h.Sink.Discovered.OfType<DiscoveredSceneControllerDevice>().Should().ContainSingle().Subject.SourceId;

        h.Adapter.RemoveClusterForEndpoint(1, Switch);
        var stored = await h.Plugin.FabricStore.GetNodeAsync(NodeId, CancellationToken.None);
        await h.Plugin.EmitDiscoveryForNodeAsync(stored!, "Node", CancellationToken.None);

        h.Sink.Removed.Should().NotContain(old);
    }
}
