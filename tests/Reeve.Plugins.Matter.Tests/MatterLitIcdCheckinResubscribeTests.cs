using System.Reflection;
using AwesomeAssertions;
using Reeve.Matter.Protocol;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterLitIcdCheckinResubscribeTests
{
    private static readonly System.Text.Json.JsonSerializerOptions CheckinJsonOptions = new()
    {
        PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    private const string AdapterType = "matter";
    private const string LinkInstance = "test";

    [Fact]
    public async Task LitIcd_CheckinsOnly_NoSubscriptionTraffic_PollStillResubscribes()
    {
        var harness = MatterStateHarness.CreateWithTime();
        var time = harness.Time!;
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": false}""");
        var node = harness.MakeNode(0x1163UL) with { IsIcd = true };

        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None);

        await DispatchCheckinAsync(harness, node.NodeId);
        harness.Adapter.SubscribeRequests.Clear();

        var sinceCheckin = TimeSpan.Zero;
        for (var elapsed = TimeSpan.Zero; elapsed < TimeSpan.FromMinutes(30); elapsed += TimeSpan.FromSeconds(45))
        {
            time.Advance(TimeSpan.FromSeconds(45));
            sinceCheckin += TimeSpan.FromSeconds(45);
            if (sinceCheckin >= TimeSpan.FromMinutes(4.5))
            {
                sinceCheckin = TimeSpan.Zero;
                await DispatchCheckinAsync(harness, node.NodeId);
            }

            await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None, skipIfFresh: true);
        }

        harness.Adapter.SubscribeRequests.Should().Contain(r => r.NodeId == node.NodeId,
            "an ICD check-in proves the node is AWAKE, not that a subscription exists — a node receiving "
            + "only check-ins has no live subscription and must be resubscribed, or its button events are "
            + "lost");
    }

    [Fact]
    public async Task PollFastPath_LiveNodeWithoutSubscriptionEvidence_StillResubscribes()
    {
        var harness = MatterStateHarness.CreateWithTime();
        var time = harness.Time!;
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": false}""");
        var node = harness.MakeNode(0x1163UL) with { IsIcd = true };

        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None);

        time.Advance(TimeSpan.FromSeconds(45));
        SetTimestamp(harness.Plugin, "_nodeLivenessAt", node.NodeId, time.GetUtcNow());
        harness.Adapter.SubscribeRequests.Clear();

        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None, skipIfFresh: true);

        harness.Adapter.ReadRequests.Count.Should().BeGreaterThan(0);
        harness.Adapter.SubscribeRequests.Should().Contain(r => r.NodeId == node.NodeId,
            "the push-fresh fast path must not skip the resubscribe — being alive is not being subscribed");
    }

    [Fact]
    public async Task IcdCheckin_WithNoLiveSubscription_TriggersResubscribeImmediately()
    {
        var harness = MatterStateHarness.CreateWithTime();
        harness.Adapter.SubscribeRequests.Clear();

        await DispatchCheckinAsync(harness, 0x1163UL);

        harness.Adapter.SubscribeRequests.Should().Contain(r => r.NodeId == 0x1163UL,
            "the check-in is the ICD's active window and signals it has no subscription with us — "
            + "resubscribing here recovers push within one check-in interval");
    }

    [Fact]
    public async Task IcdCheckin_BurstWithLiveSubscription_ResubscribesAtMostOnce()
    {
        var harness = MatterStateHarness.CreateWithTime();
        var time = harness.Time!;
        var nodeId = 0x1163UL;

        await harness.DeliverSubscribeEventAsync(nodeId, 1, MatterClusterMapper.ClusterOnOff, 0, "true");
        harness.Adapter.SubscribeRequests.Clear();

        for (var i = 0; i < 4; i++)
        {
            await DispatchCheckinAsync(harness, nodeId);
            time.Advance(TimeSpan.FromSeconds(5));
        }

        harness.Adapter.SubscribeRequests.Count(r => r.NodeId == nodeId).Should().Be(1,
            "the first check-in is the device telling us its subscription is gone and must be acted on, but "
            + "the rest of the same active window is the same message — resubscribing on each one would "
            + "replay the node's whole event buffer over and over");
    }

    [Fact]
    public async Task IcdCheckin_StillSuppressesTheRealPollRead()
    {
        var harness = MatterStateHarness.CreateWithTime();
        var time = harness.Time!;
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": false}""");
        var node = harness.MakeNode(0x1163UL) with { IsIcd = true };

        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None);
        var readsAfterSeed = harness.Adapter.ReadRequests.Count;

        time.Advance(TimeSpan.FromSeconds(45));
        await DispatchCheckinAsync(harness, node.NodeId);
        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None, skipIfFresh: true);

        harness.Adapter.ReadRequests.Count.Should().Be(readsAfterSeed,
            "a check-in still proves the node is alive, so the poll must take the cheap cache-only fast "
            + "path instead of waking a battery device with a real cluster read every 45 seconds");
    }

    [Fact]
    public async Task IcdCheckin_RefreshesLiveness_ButNotPushFreshness()
    {
        var harness = MatterStateHarness.CreateWithTime();
        var nodeId = 0x1163UL;

        await DispatchCheckinAsync(harness, nodeId);

        GetTimestamp(harness.Plugin, "_nodeLivenessAt", nodeId).Should().NotBeNull(
            "a check-in proves the node is alive and must keep it out of offline demotion");
        GetTimestamp(harness.Plugin, "_nodePushFreshness", nodeId).Should().BeNull(
            "a check-in is NOT evidence of a live subscription — stamping push-freshness with it is what "
            + "disabled the resubscribe self-heal and silently killed the button");
    }

    private static Task DispatchCheckinAsync(MatterStateHarness harness, ulong nodeId)
    {
        var evt = new MatterIcdCheckinEvent(
            CorrelationId: Guid.Empty,
            NodeId: nodeId,
            IcdCounter: 1u,
            Timestamp: harness.Time?.GetUtcNow() ?? DateTimeOffset.UtcNow);
        var address = AdapterLinkAddresses.MatterIcdCheckin(AdapterType, LinkInstance);
        var payload = System.Text.Json.JsonSerializer.Serialize(evt, CheckinJsonOptions);
        return MatterPluginTestSeam.DispatchAsync(harness.Plugin, address, payload);
    }

    private static void SetTimestamp(MatterPlugin plugin, string fieldName, ulong nodeId, DateTimeOffset value)
    {
        var field = typeof(MatterPlugin).GetField(fieldName,
            BindingFlags.NonPublic | BindingFlags.Instance)!;
        var dict = (System.Collections.Concurrent.ConcurrentDictionary<ulong, DateTimeOffset>)field.GetValue(plugin)!;
        dict[nodeId] = value;
    }

    private static DateTimeOffset? GetTimestamp(MatterPlugin plugin, string fieldName, ulong nodeId)
    {
        var field = typeof(MatterPlugin).GetField(fieldName,
            BindingFlags.NonPublic | BindingFlags.Instance)!;
        var dict = (System.Collections.Concurrent.ConcurrentDictionary<ulong, DateTimeOffset>)field.GetValue(plugin)!;
        return dict.TryGetValue(nodeId, out var ts) ? ts : null;
    }
}
