using System.Text.Json;
using AwesomeAssertions;
using Reeve.Matter.Protocol;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterGrantedIntervalFreshnessTests
{
    private const ulong LitButton = 0x1166UL;

    private static string EstablishedPayload(ulong nodeId, ushort grantedSeconds, DateTimeOffset timestamp) =>
        JsonSerializer.Serialize(
            new MatterSubscriptionEstablishedEvent(
                CorrelationId: Guid.NewGuid(),
                SubscriptionId: 7,
                NodeId: nodeId,
                EndpointId: 1,
                ClusterId: MatterClusterMapper.ClusterOnOff,
                GrantedMaxIntervalSeconds: grantedSeconds,
                Timestamp: timestamp),
            MatterAdapterSessionFrames.PayloadOptions);

    private static async Task<MatterStateHarness> SubscribedNodeAsync(ushort? grantedSeconds)
    {
        var harness = MatterStateHarness.CreateWithTime();
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": false}""");
        var node = harness.MakeNode(LitButton) with { IsIcd = true };

        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None);

        if (grantedSeconds is { } granted)
        {
            await harness.Plugin.HandleAdapterDataFrameAsync(
                MatterAdapterSessionFrames.DataKinds.SubscriptionEstablished,
                EstablishedPayload(LitButton, granted, harness.Time!.GetUtcNow()));
        }
        else
        {
            await harness.DeliverSubscribeEventAsync(LitButton, 1, MatterClusterMapper.ClusterOnOff, 0, "false");
        }

        harness.Adapter.SubscribeRequests.Clear();
        return harness;
    }

    [Fact]
    public async Task A_node_that_granted_a_long_interval_is_left_alone_inside_twice_that_interval()
    {
        var harness = await SubscribedNodeAsync(grantedSeconds: 900);
        var node = harness.MakeNode(LitButton) with { IsIcd = true };

        harness.Time!.Advance(TimeSpan.FromMinutes(11));
        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None, skipIfFresh: true);

        harness.Adapter.SubscribeRequests.Should().BeEmpty(
            "the publisher granted 900 s, so no report was DUE until minute 15 — silence at minute 11 is not "
            + "evidence the subscription died, and acting on it wakes a battery device for nothing");
    }

    [Fact]
    public async Task A_node_silent_past_twice_its_granted_interval_is_resubscribed()
    {
        var harness = await SubscribedNodeAsync(grantedSeconds: 900);
        var node = harness.MakeNode(LitButton) with { IsIcd = true };

        harness.Time!.Advance(TimeSpan.FromMinutes(31));
        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None, skipIfFresh: true);

        harness.Adapter.SubscribeRequests.Should().Contain(r => r.NodeId == LitButton,
            "two whole granted intervals passed with nothing on the subscription channel — the grace is one "
            + "missed report, not indefinite patience");
    }

    [Fact]
    public async Task A_short_grant_cannot_shrink_the_window_below_the_floor()
    {
        var harness = await SubscribedNodeAsync(grantedSeconds: 30);
        var node = harness.MakeNode(LitButton) with { IsIcd = true };

        harness.Time!.Advance(TimeSpan.FromMinutes(9));
        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None, skipIfFresh: true);

        harness.Adapter.SubscribeRequests.Should().BeEmpty(
            "the 600 s floor is the plugin's own judgement and outranks a grant below it");
    }

    [Fact]
    public async Task A_node_with_no_granted_interval_keeps_the_default_window()
    {
        var harness = await SubscribedNodeAsync(grantedSeconds: null);
        var node = harness.MakeNode(LitButton) with { IsIcd = true };

        harness.Time!.Advance(TimeSpan.FromMinutes(11));
        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None, skipIfFresh: true);

        harness.Adapter.SubscribeRequests.Should().Contain(r => r.NodeId == LitButton,
            "nothing told us what this publisher granted, so the only defensible window is the one that was "
            + "there before — an unknown grant must not be read as a generous one");
    }

    [Fact]
    public async Task A_grant_from_one_node_does_not_widen_another_nodes_window()
    {
        var harness = await SubscribedNodeAsync(grantedSeconds: 900);

        const ulong mainsNode = 0x0006UL;
        var mains = harness.MakeNode(mainsNode);
        await harness.Plugin.RefreshNodeStateAsync(mains, CancellationToken.None);
        await harness.DeliverSubscribeEventAsync(mainsNode, 1, MatterClusterMapper.ClusterOnOff, 0, "false");
        harness.Adapter.SubscribeRequests.Clear();

        harness.Time!.Advance(TimeSpan.FromMinutes(11));
        await harness.Plugin.RefreshNodeStateAsync(mains, CancellationToken.None, skipIfFresh: true);

        harness.Adapter.SubscribeRequests.Should().Contain(r => r.NodeId == mainsNode,
            "the ICD's 900 s grant says nothing about a mains-powered node that reports every 5 minutes");
    }

    [Fact]
    public async Task Establishing_a_subscription_is_itself_proof_the_subscription_is_alive()
    {
        var harness = MatterStateHarness.CreateWithTime();
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");
        var node = harness.MakeNode(0xC3);
        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None);
        var readsAfterSeed = harness.Adapter.ReadRequests.Count;

        harness.Time!.Advance(TimeSpan.FromSeconds(45));
        await harness.Plugin.HandleAdapterDataFrameAsync(
            MatterAdapterSessionFrames.DataKinds.SubscriptionEstablished,
            EstablishedPayload(0xC3, grantedSeconds: 300, timestamp: harness.Time.GetUtcNow()));

        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None, skipIfFresh: true);

        harness.Adapter.ReadRequests.Count.Should().Be(readsAfterSeed,
            "the peer just answered with a subscription id — there is nothing left to prove by reading the "
            + "device, and the poll must take the cache-only path");
    }
}
