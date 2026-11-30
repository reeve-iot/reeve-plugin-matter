using AwesomeAssertions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterUnreachableNodeBackoffTests
{
    private static StoredNode UnreachableNode(MatterStateHarness harness, ulong nodeId) =>
        harness.MakeNode(nodeId) with
        {
            Endpoints = new ushort[] { 1 },
            EndpointInterviews = new[]
            {
                new StoredEndpointInterview(
                    EndpointId: 1,
                    DeviceTypes: new uint[] { 0x0103 },
                    ServerList: new uint[] { MatterClusterMapper.ClusterOnOff }),
            },
            IsIcd = false,
        };

    [Fact]
    public async Task Poll_AnUnreachableNode_IsProbedOnABackoff_NotEveryCycle()
    {
        var harness = MatterStateHarness.CreateWithTime();
        var node = UnreachableNode(harness, 0x60);

        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None, skipIfFresh: true);
        var afterFirst = harness.Adapter.ReadRequests.Count;
        afterFirst.Should().BeGreaterThan(0, "the first poll must actually probe the node");

        harness.Time!.Advance(TimeSpan.FromSeconds(45));
        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None, skipIfFresh: true);
        harness.Adapter.ReadRequests.Count.Should().Be(afterFirst,
            "a node that answered nothing must not be re-probed on the very next poll");

        harness.Time.Advance(TimeSpan.FromSeconds(45));
        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None, skipIfFresh: true);
        var afterSecondProbe = harness.Adapter.ReadRequests.Count;
        afterSecondProbe.Should().BeGreaterThan(afterFirst, "the backoff must expire and re-probe");

        harness.Time.Advance(TimeSpan.FromSeconds(45));
        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None, skipIfFresh: true);
        harness.Time.Advance(TimeSpan.FromSeconds(45));
        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None, skipIfFresh: true);
        harness.Adapter.ReadRequests.Count.Should().Be(afterSecondProbe,
            "consecutive failures must widen the backoff, not keep it at one interval");
    }

    [Fact]
    public async Task Poll_WhenTheNodeAnswersAgain_TheBackoffIsCleared()
    {
        var harness = MatterStateHarness.CreateWithTime();
        var node = UnreachableNode(harness, 0x61);

        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None, skipIfFresh: true);
        harness.Time!.Advance(TimeSpan.FromSeconds(90));
        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None, skipIfFresh: true);

        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, "{\"0\":true}");
        harness.Time.Advance(TimeSpan.FromSeconds(180));
        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None, skipIfFresh: true);
        var afterRecovery = harness.Adapter.ReadRequests.Count;

        harness.Time.Advance(TimeSpan.FromSeconds(45));
        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None, skipIfFresh: true);
        harness.Adapter.ReadRequests.Count.Should().BeGreaterThan(afterRecovery,
            "a node that answered must be polled at the normal cadence again");
    }

    [Fact]
    public async Task AnExplicitRefresh_IgnoresTheBackoff()
    {
        var harness = MatterStateHarness.CreateWithTime();
        var node = UnreachableNode(harness, 0x62);

        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None, skipIfFresh: true);
        var afterPoll = harness.Adapter.ReadRequests.Count;

        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None);

        harness.Adapter.ReadRequests.Count.Should().BeGreaterThan(afterPoll,
            "an explicit (non-poll) refresh must not be suppressed by the poll backoff");
    }
}
