using AwesomeAssertions;
using Reeve.PluginAbstractions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterReconnectKeepsCameraControlsTests
{
    private const uint Av = MatterClusterMapper.ClusterCameraAvStreamManagement;
    private const uint Ptz = MatterClusterMapper.ClusterCameraAvSettingsUserLevelManagement;

    private static void ConfigureCamera(MatterStateHarness harness)
    {
        harness.Adapter.SetCluster(
            MatterClusterMapper.ClusterDescriptor, """{"0":[{"0":322,"1":1}],"1":[1361,1362,29]}""");
        harness.Adapter.SetCluster(Av, """{"13": true, "19": false, "20": false}""");
        harness.Adapter.SetCluster(Ptz, """{"5": -900, "6": 900, "7": -1800, "8": 1800}""");
    }

    private static IReadOnlyList<DiscoveredCameraDevice> CamerasFor(MatterStateHarness harness, string sourceId) =>
        [.. harness.Sink.Discovered.OfType<DiscoveredCameraDevice>().Where(camera => camera.SourceId == sourceId)];

    [Fact]
    public async Task A_reconnect_does_not_republish_a_camera_with_its_controls_gone()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 900UL;
        ConfigureCamera(harness);

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Camera", CancellationToken.None);

        var sourceId = $"{nodeId}:1";
        var interviewed = CamerasFor(harness, sourceId);
        interviewed.Should().ContainSingle("the interview publishes this camera once")
            .Which.Pan.Should().NotBeNull(
                "the interview read the PTZ cluster, so the camera starts out with the slot this test is about");

        MatterPluginTestSeam.ClearAccumulator(harness.Plugin, sourceId);
        MatterPluginTestSeam.SeedAccumulatorCluster(
            harness.Plugin, sourceId, MatterClusterMapper.ClusterDescriptor, """{"0":[{"0":322,"1":1}]}""");
        MatterPluginTestSeam.AccumulatorSnapshot(harness.Plugin, sourceId).Should().NotBeEmpty(
            "the cold-accumulator guard only tests for an EMPTY snapshot, so this one reads as warm");

        harness.Sink.Discovered.Clear();

        var epoch = MatterPluginTestSeam.SessionEpoch(harness.Plugin);
        await MatterPluginTestSeam.RunSessionEstablishedReEmit(harness.Plugin, epoch, CancellationToken.None);

        CamerasFor(harness, sourceId).Should().ContainSingle("the re-emit publishes this camera again")
            .Which.Pan.Should().NotBeNull(
            "a reconnect that cannot rebuild a camera's controls from the snapshot must re-interview the node "
            + "rather than publish a camera with every slot gone — the panel renders exactly what is published, "
            + "so a stripped re-emit takes PTZ, privacy and the microphone away from a working camera");
    }
}
