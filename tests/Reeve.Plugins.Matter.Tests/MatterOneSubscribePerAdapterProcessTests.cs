using System.Linq;
using AwesomeAssertions;
using Reeve.Matter.Protocol;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterOneConcurrentPassPerEpochTests
{
    private static void ConfigureOnOffLight(FakeMatterAdapter adapter)
    {
        adapter.SetCluster(MatterClusterMapper.ClusterDescriptor, """{"0":[{"0":256,"1":2}],"1":[6,29]}""");
        adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");
    }

    [Fact]
    public async Task TwoPassesOnOneEpoch_SubscribeEachNodeOnce()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 950UL;
        ConfigureOnOffLight(harness.Adapter);

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.FabricStore.SaveNodeAsync(node, CancellationToken.None);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Lamp", CancellationToken.None);
        harness.Adapter.SubscribeRequests.Clear();

        var epoch = MatterPluginTestSeam.StartNewAdapterSession(harness.Plugin);
        Task? second = null;
        var launched = false;
        harness.Adapter.OnCommand = _ =>
        {
            if (launched) return;
            launched = true;
            second = harness.Plugin.ReEmitDiscoveryForStoredNodesAsync(epoch, CancellationToken.None);
        };
        await harness.Plugin.ReEmitDiscoveryForStoredNodesAsync(epoch, CancellationToken.None);
        harness.Adapter.OnCommand = null;
        second.Should().NotBeNull("the arrangement depends on the first pass actually issuing an adapter op");
        await second!;

        harness.Adapter.SubscribeRequests.Count(r => r.NodeId == nodeId).Should().Be(1,
            "a pass already walking every node against this adapter session has nothing a second pass on "
            + "the same epoch could add — and the second one is what doubles every device's events");
    }

    [Fact]
    public async Task AConcurrentNewerEpoch_IsNotDropped()
    {
        var harness = MatterStateHarness.Create();
        ConfigureOnOffLight(harness.Adapter);

        foreach (var id in new ulong[] { 952UL, 953UL })
        {
            var stored = harness.MakeNode(id);
            await harness.Plugin.FabricStore.SaveNodeAsync(stored, CancellationToken.None);
            await harness.Plugin.EmitDiscoveryForNodeAsync(stored, "Lamp", CancellationToken.None);
        }
        harness.Adapter.SubscribeRequests.Clear();

        Task? newer = null;
        var launched = false;
        harness.Adapter.OnCommand = _ =>
        {
            if (launched) return;
            launched = true;
            newer = harness.Plugin.ReEmitDiscoveryForStoredNodesAsync(
                MatterPluginTestSeam.StartNewAdapterSession(harness.Plugin), CancellationToken.None);
        };
        await harness.Plugin.ReEmitDiscoveryForStoredNodesAsync(
            MatterPluginTestSeam.StartNewAdapterSession(harness.Plugin), CancellationToken.None);
        harness.Adapter.OnCommand = null;
        newer.Should().NotBeNull();
        await newer!;

        harness.Adapter.SubscribeRequests.Should().Contain(r => r.NodeId == 953UL,
            "the newer epoch is a different session, and the older pass aborted before reaching this node — "
            + "a gate keyed on anything but the epoch drops the newer pass too and leaves it unsubscribed");
    }

    [Fact]
    public async Task ANewerEpochStillSupersedes()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 951UL;
        ConfigureOnOffLight(harness.Adapter);

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.FabricStore.SaveNodeAsync(node, CancellationToken.None);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Lamp", CancellationToken.None);
        harness.Adapter.SubscribeRequests.Clear();

        await harness.Plugin.ReEmitDiscoveryForStoredNodesAsync(
            MatterPluginTestSeam.StartNewAdapterSession(harness.Plugin), CancellationToken.None);
        await harness.Plugin.ReEmitDiscoveryForStoredNodesAsync(
            MatterPluginTestSeam.StartNewAdapterSession(harness.Plugin), CancellationToken.None);

        harness.Adapter.SubscribeRequests.Count(r => r.NodeId == nodeId).Should().BeGreaterThan(1,
            "a newer epoch is a new session: its subscribes go somewhere the older pass's could not");
    }
}
