using System.Text.Json;
using AwesomeAssertions;
using Reeve.Matter.Protocol;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterSubscriptionKeepAliveTests
{
    private static string PayloadFor(ulong nodeId, DateTimeOffset timestamp) =>
        JsonSerializer.Serialize(
            new MatterSubscriptionKeepAliveEvent(
                CorrelationId: Guid.NewGuid(),
                SubscriptionId: 42,
                NodeId: nodeId,
                EndpointId: 1,
                ClusterId: MatterClusterMapper.ClusterOnOff,
                Timestamp: timestamp),
            MatterAdapterSessionFrames.PayloadOptions);

    [Fact]
    public async Task A_keepalive_frame_makes_the_poll_loop_skip_the_node()
    {
        var harness = MatterStateHarness.CreateWithTime();
        var time = harness.Time!;
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");
        var node = harness.MakeNode(0xC1);

        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None);
        var readsAfterSeed = harness.Adapter.ReadRequests.Count;

        time.Advance(TimeSpan.FromSeconds(45));
        await harness.Plugin.HandleAdapterDataFrameAsync(
            MatterAdapterSessionFrames.DataKinds.SubscriptionKeepAlive,
            PayloadFor(node.NodeId, time.GetUtcNow()));

        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None, skipIfFresh: true);

        harness.Adapter.ReadRequests.Count.Should().Be(readsAfterSeed,
            "a keep-alive is proof the subscription is alive, so the poll must skip the read");
    }

    [Fact]
    public async Task A_keepalive_for_an_unrelated_node_does_not_make_this_one_fresh()
    {
        var harness = MatterStateHarness.CreateWithTime();
        var time = harness.Time!;
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");
        var node = harness.MakeNode(0xC2);

        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None);
        var readsAfterSeed = harness.Adapter.ReadRequests.Count;

        time.Advance(TimeSpan.FromSeconds(45));
        await harness.Plugin.HandleAdapterDataFrameAsync(
            MatterAdapterSessionFrames.DataKinds.SubscriptionKeepAlive,
            PayloadFor(node.NodeId + 1, time.GetUtcNow()));

        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None, skipIfFresh: true);

        harness.Adapter.ReadRequests.Count.Should().BeGreaterThan(readsAfterSeed,
            "nothing vouched for THIS node's subscription, so the poll must still read it");
    }
}
