using AwesomeAssertions;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterOutageSilenceTests
{
    private const ulong NodeId = 940UL;
    private const string SourceId = "940:1";

    private static StoredNode Lamp(MatterStateHarness harness) => harness.MakeNode(NodeId) with
    {
        Endpoints = new ushort[] { 1 },
        UniqueId = "lamp-940",
        EndpointInterviews = new[]
        {
            new StoredEndpointInterview(
                EndpointId: 1,
                DeviceTypes: new uint[] { 0x0100 },
                ServerList: new uint[] { MatterClusterMapper.ClusterOnOff, MatterClusterMapper.ClusterDescriptor }),
        },
    };

    private static int Reports(MatterStateHarness harness) =>
        harness.Sink.Discovered.Count + harness.Sink.TypedStates.Count + harness.Sink.RawStates.Count
        + harness.Sink.AvailabilityChanges.Count;

    private static async Task<(MatterStateHarness Harness, StoredNode Node)> PushFreshLampAsync()
    {
        var harness = MatterStateHarness.CreateWithManualTime();
        harness.Adapter.Ownership = WorkloadSessionOwnership.Local;
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterOnOff, """{"0": true}""");
        var node = Lamp(harness);
        await harness.Plugin.FabricStore.SaveNodeAsync(node, CancellationToken.None);
        await harness.DeliverSubscribeEventAsync(NodeId, 1, MatterClusterMapper.ClusterOnOff, 0, "true");
        MatterPluginTestSeam.SetStoredNodesInterviewed(harness.Plugin, true);
        return (harness, node);
    }

    [Fact]
    public async Task APollTickWithoutASession_ReportsNothing_AndReportsAgainOnceTheSessionIsBack_OverTwoOutages()
    {
        var (harness, _) = await PushFreshLampAsync();

        for (var outage = 1; outage <= 2; outage++)
        {
            harness.Time!.Advance(TimeSpan.FromSeconds(100));
            harness.Adapter.Ownership = WorkloadSessionOwnership.NoSession;
            var before = Reports(harness);
            harness.Adapter.ReadRequests.Clear();

            await harness.Plugin.PollOnceAsync(CancellationToken.None);

            Reports(harness).Should().Be(before,
                $"outage {outage}: a device cannot be reported Online when no session can vouch for it");
            harness.Adapter.ReadRequests.Should().BeEmpty($"outage {outage}: there is no session to read through");

            harness.Adapter.Ownership = WorkloadSessionOwnership.Local;
            await harness.Plugin.IngestAdapterDataFrameAsync(
                MatterAdapterSessionFrames.DataKinds.AdapterStarted,
                """{"processId":"00000002-0000-4000-8000-000000000001","version":"1.0.0","startedAtUtc":"2026-01-01T00:00:00Z"}""");
            await harness.Plugin.LastSessionEstablishedReEmit!;
            await harness.Plugin.PollOnceAsync(CancellationToken.None);

            Reports(harness).Should().BeGreaterThan(before,
                $"outage {outage}: with the session back the poll is the heartbeat again");
            harness.Adapter.ReadRequests.Should().NotBeEmpty($"outage {outage}: the report comes from a read, not from memory");
            harness.Sink.TypedStates.Last().State.Online.Should().BeTrue();
        }
    }

    [Fact]
    public async Task APollTickWithoutASession_DoesNotReadOrReportAnUnfreshNode_AndResumesWhenTheSessionReturns()
    {
        var harness = MatterStateHarness.CreateWithManualTime();
        harness.Adapter.Ownership = WorkloadSessionOwnership.Local;
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterOnOff, """{"0": true}""");
        await harness.Plugin.FabricStore.SaveNodeAsync(Lamp(harness), CancellationToken.None);
        MatterPluginTestSeam.SetStoredNodesInterviewed(harness.Plugin, true);

        for (var outage = 1; outage <= 2; outage++)
        {
            harness.Adapter.Ownership = WorkloadSessionOwnership.NoSession;
            harness.Adapter.ReadRequests.Clear();
            var before = Reports(harness);

            await harness.Plugin.PollOnceAsync(CancellationToken.None);

            Reports(harness).Should().Be(before, $"outage {outage}");
            harness.Adapter.ReadRequests.Should().BeEmpty($"outage {outage}");

            harness.Adapter.Ownership = WorkloadSessionOwnership.Local;
            await harness.Plugin.PollOnceAsync(CancellationToken.None);

            harness.Sink.TypedStates.Should().Contain(s => s.SourceId == SourceId && s.State.Online,
                $"outage {outage}: the first tick with a session reads the node and reports it");
            harness.Time!.Advance(TimeSpan.FromSeconds(60));
        }
    }

    [Fact]
    public async Task AnOutageTheAdapterDoesNotAnnounceTheEndOf_DoesNotLetOlderStampsVouch_OverTwoOutages()
    {
        var (harness, _) = await PushFreshLampAsync();

        for (var outage = 1; outage <= 2; outage++)
        {
            await harness.DeliverSubscribeEventAsync(NodeId, 1, MatterClusterMapper.ClusterOnOff, 0, "true");
            harness.Time!.Advance(TimeSpan.FromSeconds(100));
            harness.Adapter.Ownership = WorkloadSessionOwnership.NoSession;
            await harness.Plugin.PollOnceAsync(CancellationToken.None);
            harness.Adapter.ClearClusters();

            harness.Adapter.Ownership = WorkloadSessionOwnership.Local;
            harness.Sink.TypedStates.Clear();
            harness.Adapter.ReadRequests.Clear();
            await harness.Plugin.PollOnceAsync(CancellationToken.None);

            harness.Adapter.ReadRequests.Should().NotBeEmpty($"outage {outage}: the node is read, not vouched for from memory");
            harness.Sink.TypedStates.Should().NotContain(s => s.SourceId == SourceId && s.State.Online,
                $"outage {outage}: the lamp is dead and nothing in the new session says otherwise");
        }
    }
}
