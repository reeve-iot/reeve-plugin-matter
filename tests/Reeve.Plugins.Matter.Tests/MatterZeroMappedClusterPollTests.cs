using AwesomeAssertions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterZeroMappedClusterPollTests
{
    [Fact]
    public async Task Poll_EndpointWithZeroMappedClusters_NonIcd_DoesNotEmitSpuriousOffline()
    {
        var harness = MatterStateHarness.CreateWithTime();
        const ulong nodeId = 0x50;

        var interview = new StoredEndpointInterview(
            EndpointId: 1,
            DeviceTypes: new uint[] { 0x0103 },
            ServerList: new uint[] { 0x0003, 0x0004 });
        var node = harness.MakeNode(nodeId) with
        {
            Endpoints = new ushort[] { 1 },
            EndpointInterviews = new[] { interview },
            IsIcd = false,
        };

        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None);
        harness.Time!.Advance(TimeSpan.FromSeconds(60));
        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None);

        var sourceId = MatterPlugin.DeviceSourceId(nodeId, 1);
        var emissions =
            harness.Sink.TypedStates.Count(s => s.SourceId == sourceId) +
            harness.Sink.RawStates.Count(s => s.SourceId == sourceId);
        emissions.Should().Be(0,
            "polling an endpoint whose interview has zero mapped clusters must not emit a (spurious offline) state — nothing to poll is not the same as unreachable");
    }

    [Fact]
    public async Task Poll_EndpointWithMappedClustersAllUnreadable_NonIcd_StillDemotesOffline()
    {
        var harness = MatterStateHarness.CreateWithTime();
        const ulong nodeId = 0x51;

        var interview = new StoredEndpointInterview(
            EndpointId: 1,
            DeviceTypes: new uint[] { 0x0103 },
            ServerList: new uint[] { MatterClusterMapper.ClusterOnOff, 0x001D });
        var node = harness.MakeNode(nodeId) with
        {
            Endpoints = new ushort[] { 1 },
            EndpointInterviews = new[] { interview },
            IsIcd = false,
        };
        harness.Adapter.ClearClusters();

        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None);

        var sourceId = MatterPlugin.DeviceSourceId(nodeId, 1);
        var emitted =
            harness.Sink.TypedStates.Count(s => s.SourceId == sourceId) +
            harness.Sink.RawStates.Count(s => s.SourceId == sourceId);
        emitted.Should().BeGreaterThan(0,
            "an endpoint that advertises mapped clusters but is unreachable must still be demoted offline (real demotion must be preserved)");
    }
}
