using System.Linq;
using AwesomeAssertions;
using Reeve.Adapters.Protocol;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterSupersededSweepStopsTests
{
    private static void ConfigureOnOffLight(FakeMatterAdapter adapter)
    {
        adapter.SetCluster(MatterClusterMapper.ClusterDescriptor, """{"0":[{"0":256,"1":2}],"1":[6,29]}""");
        adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");
    }

    [Fact]
    public async Task ASupersededPass_DoesNotSubscribeTheNodeItIsInside()
    {
        var harness = MatterStateHarness.Create();
        ConfigureOnOffLight(harness.Adapter);

        foreach (var id in new ulong[] { 970UL, 971UL, 972UL })
        {
            var stored = harness.MakeNode(id);
            await harness.Plugin.FabricStore.SaveNodeAsync(stored, CancellationToken.None);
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
            MatterPluginTestSeam.SessionEpoch(harness.Plugin), CancellationToken.None);
        harness.Adapter.OnCommand = null;
        newer.Should().NotBeNull("the arrangement depends on the first pass actually issuing an adapter op");
        await newer!;

        harness.Adapter.SubscribeRequests.Select(r => r.NodeId).Should().BeEquivalentTo(
            new ulong[] { 970UL, 971UL, 972UL },
            "one subscribe per node and no more: the newer epoch owns the fabric, and the pass it superseded must "
            + "stop where it stands rather than go on to subscribe the node it was interviewing");
    }
}

public sealed class MatterDeOwnedSweepStopsTests
{
    private static void ConfigureOnOffLight(FakeMatterAdapter adapter)
    {
        adapter.SetCluster(MatterClusterMapper.ClusterDescriptor, """{"0":[{"0":256,"1":2}],"1":[6,29]}""");
        adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");
    }

    [Fact]
    public async Task ASweepThatLosesTheSessionMidList_StopsSubscribing()
    {
        var harness = MatterStateHarness.Create();
        ConfigureOnOffLight(harness.Adapter);
        var sender = new OwnershipAwareSender(harness.Adapter) { Ownership = WorkloadSessionOwnership.Local };
        MatterPluginTestSeam.InjectCommandSender(harness.Plugin, sender);

        foreach (var id in new ulong[] { 980UL, 981UL, 982UL })
        {
            var stored = harness.MakeNode(id);
            await harness.Plugin.FabricStore.SaveNodeAsync(stored, CancellationToken.None);
            await harness.Plugin.EmitDiscoveryForNodeAsync(stored, "Lamp", CancellationToken.None);
        }
        harness.Adapter.SubscribeRequests.Clear();

        var handedOver = false;
        harness.Adapter.OnCommand = _ =>
        {
            if (handedOver) return;
            handedOver = true;
            sender.Ownership = WorkloadSessionOwnership.Remote;
        };
        await harness.Plugin.ReEmitDiscoveryForStoredNodesAsync(
            MatterPluginTestSeam.StartNewAdapterSession(harness.Plugin), CancellationToken.None);
        harness.Adapter.OnCommand = null;

        harness.Adapter.SubscribeRequests.Should().HaveCount(1,
            "the replica that no longer holds the session has no fabric to sweep — its remaining subscribes land "
            + "on the adapter through the new owner and duplicate the owner's own sweep, node for node");
    }

    [Fact]
    public async Task AnOwnershipProbeThatThrowsMidList_DoesNotStopTheSweep()
    {
        var harness = MatterStateHarness.Create();
        ConfigureOnOffLight(harness.Adapter);
        var sender = new OwnershipAwareSender(harness.Adapter) { Ownership = WorkloadSessionOwnership.Local };
        MatterPluginTestSeam.InjectCommandSender(harness.Plugin, sender);

        foreach (var id in new ulong[] { 985UL, 986UL, 987UL })
        {
            var stored = harness.MakeNode(id);
            await harness.Plugin.FabricStore.SaveNodeAsync(stored, CancellationToken.None);
            await harness.Plugin.EmitDiscoveryForNodeAsync(stored, "Lamp", CancellationToken.None);
        }
        harness.Adapter.SubscribeRequests.Clear();

        var broke = false;
        harness.Adapter.OnCommand = _ =>
        {
            if (broke) return;
            broke = true;
            sender.ThrowOnOwnership = true;
        };
        await harness.Plugin.ReEmitDiscoveryForStoredNodesAsync(
            MatterPluginTestSeam.StartNewAdapterSession(harness.Plugin), CancellationToken.None);
        harness.Adapter.OnCommand = null;

        harness.Adapter.SubscribeRequests.Select(r => r.NodeId).Should().BeEquivalentTo(
            new ulong[] { 985UL, 986UL, 987UL },
            "'nobody sweeps' leaves every device unsettled forever, so an unanswerable ownership question must "
            + "keep sweeping");
    }

    private sealed class OwnershipAwareSender(FakeMatterAdapter adapter) : IWorkloadCommandSender
    {
        public WorkloadSessionOwnership Ownership { get; set; } = WorkloadSessionOwnership.Local;
        public bool ThrowOnOwnership { get; set; }

        public ValueTask<WorkloadSessionOwnership> GetSessionOwnershipAsync(string workloadId, CancellationToken ct = default)
            => ThrowOnOwnership
                ? throw new InvalidOperationException("presence unreachable")
                : ValueTask.FromResult(Ownership);

        public ValueTask<WorkloadCommandDispatch> SendAdapterCommandAsync(string workloadId, AdapterCommand command, CancellationToken ct = default)
        {
            adapter.Handle(command);
            return ValueTask.FromResult(new WorkloadCommandDispatch(WorkloadCommandDispatchOutcome.Delivered, 1, 1, 0));
        }

        public Task<WorkloadCommandAwaitResult> SendAdapterCommandAndAwaitAsync(string workloadId, AdapterCommand command, TimeSpan timeout, CancellationToken ct = default)
        {
            var responseJson = adapter.Handle(command);
            if (responseJson is null)
                return Task.FromResult(new WorkloadCommandAwaitResult(WorkloadCommandAwaitOutcome.Timeout, null!));
            return Task.FromResult(new WorkloadCommandAwaitResult(
                WorkloadCommandAwaitOutcome.Completed,
                new AdapterCommandResponse(command.CorrelationId, true, PayloadJson: responseJson)));
        }
    }
}
