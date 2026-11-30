using AwesomeAssertions;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterDeadWithinGenerationTests
{
    private const string Process = "00000002-0000-4000-8000-000000000001";

    [Fact]
    public async Task ANodeAReadFoundDead_IsNotReportedOnlineByTheFastPathOnAnOlderStamp()
    {
        const ulong nodeId = 990UL;
        var harness = MatterStateHarness.CreateWithManualTime();
        harness.Adapter.Ownership = WorkloadSessionOwnership.Local;
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterOnOff, """{"0": true}""");
        MatterPluginTestSeam.SetSessionReEmitBackoff(harness.Plugin, (_, _) => Task.CompletedTask);
        var node = harness.MakeNode(nodeId) with
        {
            Endpoints = new ushort[] { 1 },
            UniqueId = $"lamp-{nodeId}",
            EndpointInterviews = new[]
            {
                new StoredEndpointInterview(1, new uint[] { 0x0100 },
                    new uint[] { MatterClusterMapper.ClusterOnOff, MatterClusterMapper.ClusterDescriptor }),
            },
        };
        await harness.Plugin.FabricStore.SaveNodeAsync(node, CancellationToken.None);
        MatterPluginTestSeam.SetStoredNodesInterviewed(harness.Plugin, true);

        await harness.Plugin.IngestAdapterDataFrameAsync(
            MatterAdapterSessionFrames.DataKinds.AdapterStarted,
            $$"""{"processId":"{{Process}}","version":"1.0.0","startedAtUtc":"2026-01-01T00:00:00Z"}""");
        await harness.Plugin.LastSessionEstablishedReEmit!;
        await harness.DeliverSubscribeEventAsync(nodeId, 1, MatterClusterMapper.ClusterOnOff, 0, "true");

        harness.Adapter.ClearClusters();
        harness.Time!.Advance(TimeSpan.FromMinutes(4) + TimeSpan.FromSeconds(1));
        harness.Sink.TypedStates.Clear();
        await harness.Plugin.PollOnceAsync(CancellationToken.None);
        harness.Sink.TypedStates.Should().Contain(s => s.SourceId == $"{nodeId}:1" && !s.State.Online,
            "precondition: the periodic read reports the dead lamp Offline");
        var offlineAt = harness.Sink.TypedStates.Count;

        for (var tick = 1; tick <= 4; tick++)
        {
            harness.Time!.Advance(TimeSpan.FromSeconds(45));
            await harness.Plugin.PollOnceAsync(CancellationToken.None);
        }

        harness.Sink.TypedStates.Skip(offlineAt).Should().NotContain(s => s.SourceId == $"{nodeId}:1" && s.State.Online,
            "the newest evidence says dead; an older stamp of the same session must not outvote it");
    }
}
