using System.Reflection;
using AwesomeAssertions;
using Reeve.Contracts.Devices.Canonical;
using Reeve.Matter.Protocol;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterPushFreshPeriodicReadTests
{
    private static void SetNodePushFreshness(MatterPlugin plugin, ulong nodeId, DateTimeOffset value)
    {
        var field = typeof(MatterPlugin).GetField("_nodePushFreshness",
            BindingFlags.NonPublic | BindingFlags.Instance)!;
        var dict = (System.Collections.Concurrent.ConcurrentDictionary<ulong, DateTimeOffset>?)
            field.GetValue(plugin);
        dict?.AddOrUpdate(nodeId, value, (_, _) => value);
    }

    [Fact]
    public async Task PushFresh_BeforePeriodicThreshold_SkipsRealRead_AndDoesNotRepublishUnchangedState()
    {
        var harness = MatterStateHarness.CreateWithTime();
        var time = harness.Time!;
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");
        var node = harness.MakeNode(0xB1);

        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None);
        var readsAfterSeed = harness.Adapter.ReadRequests.Count;

        SetNodePushFreshness(harness.Plugin, node.NodeId, time.GetUtcNow());
        time.Advance(TimeSpan.FromSeconds(45));
        SetNodePushFreshness(harness.Plugin, node.NodeId, time.GetUtcNow());

        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None, skipIfFresh: true);

        harness.Adapter.ReadRequests.Count.Should().Be(readsAfterSeed,
            "before the periodic threshold a push-fresh node must take the cache-only fast path (no read)");
        harness.Sink.TypedStates.Count.Should().Be(1,
            "a snapshot that has not moved since it was published is not published again");
    }

    [Fact]
    public async Task PushFresh_AfterPeriodicThreshold_ForcesRealRead_ReflectsNewValue()
    {
        var harness = MatterStateHarness.CreateWithTime();
        var time = harness.Time!;
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");
        var node = harness.MakeNode(0xB2);

        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None);
        var readsAfterSeed = harness.Adapter.ReadRequests.Count;
        harness.Sink.TypedStates[^1].State.Should().BeOfType<SwitchDevice>()
            .Which.Channels[0].IsOn.Should().BeTrue("initial real read saw OnOff=true");

        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": false}""");

        time.Advance(TimeSpan.FromMinutes(5));
        SetNodePushFreshness(harness.Plugin, node.NodeId, time.GetUtcNow());

        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None, skipIfFresh: true);

        harness.Adapter.ReadRequests.Count.Should().BeGreaterThan(readsAfterSeed,
            "once the last real read is older than the periodic threshold, a push-fresh poll must perform a real read");
        harness.Sink.TypedStates[^1].State.Should().BeOfType<SwitchDevice>()
            .Which.Channels[0].IsOn.Should().BeFalse(
                "the forced periodic read must reflect the physically-changed value (OFF), not the stale cached ON");
    }
}
