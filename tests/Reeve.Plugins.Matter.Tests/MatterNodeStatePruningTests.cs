using System.Collections;
using System.Reflection;
using System.Text.Json;
using AwesomeAssertions;
using Reeve.PluginAbstractions;
using Reeve.Matter.Protocol;
using NSubstitute;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterNodeStatePruningTests
{
    private const ulong NodeId = 0xC9;

    private static readonly string[] StampedBeforeRemoval =
    [
        "_nodeGrantedMaxInterval", "_identityBackfillThrottle", "_nodeUnreachableBackoff",
        "_reinterviewReadyNodes", "_partsListDebounce", "_reinterviewDebounce", "_lastObservedNodeFreshness",
        "_lastObservedNoKnownAddress", "_nodeReachability", "_nodePushFreshness", "_nodeLivenessAt",
        "_unresolvedSince", "_unreachableWarned", "_lastResubscribeAt", "_checkinResubscribesWithoutProof",
        "_lastCheckinResubscribeAt", "_nodeBatteryTargets", "_foldedAggregatesEmitted", "_lastSweptNodes",
    ];

    [Fact]
    public async Task A_local_removal_clears_every_per_node_map()
    {
        var cache = new HealthCache();
        var harness = MatterStateHarness.CreateWithManualTime(cache);
        await StampEverySiteAsync(harness);
        MapsHolding(harness.Plugin).Should().Contain(StampedBeforeRemoval, "every site must have stamped the node");
        MatterSessionHealth.Deserialize(cache.LastValue!)!.Nodes[NodeId.ToString()].Should().Match<MatterNodeHealth>(
            node => node.GrantedMaxIntervalSeconds == 900 && node.Failures > 0);
        var rewalk = harness.Plugin.LastPartsListRewalkTask;
        var reinterview = harness.Plugin.LastReinterviewTask;
        var timersBefore = harness.Time!.TimerCount;

        await harness.DeliverDecommissionResponseAsync(NodeId, success: true);
        harness.Time.TimerCount.Should().Be(timersBefore - 2, "both pending debounce timers are disposed");
        harness.Time!.Advance(TimeSpan.FromSeconds(30));
        await harness.Plugin.FlushSessionHealthAsync(CancellationToken.None);

        MapsHolding(harness.Plugin).Should().BeEmpty();
        MatterSessionHealth.Deserialize(cache.LastValue!)!.Nodes.Should().NotContainKey(NodeId.ToString());
        harness.Plugin.LastPartsListRewalkTask.Should().BeSameAs(rewalk, "the pending PartsList timer was disposed");
        harness.Plugin.LastReinterviewTask.Should().BeSameAs(reinterview, "the pending re-interview timer was disposed");
    }

    [Fact]
    public async Task A_peer_store_removal_is_pruned_by_the_holder_sweep()
    {
        var storage = new FakeObjectStorage();
        var instanceId = Guid.NewGuid();
        var cache = new HealthCache();
        var holder = MatterStateHarness.CreateWithManualTime(cache, storage, instanceId);
        var peer = MatterStateHarness.CreateWithManualTime(cache, storage, instanceId);
        await StampEverySiteAsync(holder);
        MapsHolding(holder.Plugin).Should().Contain(StampedBeforeRemoval);
        var rewalk = holder.Plugin.LastPartsListRewalkTask;
        var reinterview = holder.Plugin.LastReinterviewTask;

        await peer.Plugin.FabricStore.RemoveNodeAsync(NodeId, CancellationToken.None);
        await holder.Plugin.PollOnceAsync(CancellationToken.None);
        holder.Time!.Advance(TimeSpan.FromSeconds(30));
        await holder.Plugin.FlushSessionHealthAsync(CancellationToken.None);

        MapsHolding(holder.Plugin).Should().BeEmpty();
        MatterSessionHealth.Deserialize(cache.LastValue!)!.Nodes.Should().NotContainKey(NodeId.ToString());
        holder.Plugin.LastPartsListRewalkTask.Should().BeSameAs(rewalk);
        holder.Plugin.LastReinterviewTask.Should().BeSameAs(reinterview);
    }

    [Fact]
    public async Task A_node_commissioned_again_starts_with_no_backoff_throttle_or_fence()
    {
        var harness = MatterStateHarness.CreateWithManualTime(new HealthCache());
        var node = await StampEverySiteAsync(harness);
        await harness.DeliverDecommissionResponseAsync(NodeId, success: true);
        await harness.Plugin.FabricStore.SaveNodeAsync(node, CancellationToken.None);
        harness.Adapter.ReadRequests.Clear();

        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None, skipIfFresh: true);
        harness.Adapter.ReadRequests.Should().NotBeEmpty("the old unreachable backoff must not throttle the new node");
        harness.Adapter.ReadRequests.Clear();
        await harness.Plugin.BackfillIdentityIfUnresolvedAsync(node, CancellationToken.None);
        harness.Adapter.ReadRequests.Should().NotBeEmpty("the old identity backfill throttle must not delay the new node");

        await harness.DeliverSubscribeEventAsync(NodeId, 1, MatterClusterMapper.ClusterOnOff, 0, "true");
        MapsHolding(harness.Plugin).Should().Contain("_nodePushFreshness", "the removal fence is lowered once it is done");
    }

    [Fact]
    public async Task A_failed_removal_lifts_the_fence_so_the_node_is_tracked_again()
    {
        var sink = Substitute.For<IDeviceEventSink>();
        sink.DeviceRemovedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromException(new InvalidOperationException("host unavailable")));
        var harness = MatterStateHarness.CreateWithManualTime(new HealthCache(), deviceEvents: sink);
        await harness.Plugin.FabricStore.SaveNodeAsync(harness.MakeNode(NodeId), CancellationToken.None);

        var removal = harness.DeliverDecommissionResponseAsync(NodeId, success: true);
        await removal.Awaiting(r => r).Should().ThrowAsync<Exception>();
        await harness.DeliverSubscribeEventAsync(NodeId, 1, MatterClusterMapper.ClusterOnOff, 0, "true");

        MapsHolding(harness.Plugin).Should().Contain("_nodePushFreshness", "the node is still in the store");
    }

    [Fact]
    public async Task A_poll_during_removal_does_not_read_the_fenced_node()
    {
        var sink = Substitute.For<IDeviceEventSink>();
        MatterStateHarness? harness = null;
        var readsDuringRemoval = -1;
        sink.DeviceRemovedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(async _ =>
            {
                harness!.Adapter.ReadRequests.Clear();
                await harness.Plugin.RefreshNodeStateAsync(
                    harness.MakeNode(NodeId) with { Endpoints = [1] }, CancellationToken.None, skipIfFresh: true);
                readsDuringRemoval = harness.Adapter.ReadRequests.Count;
            });
        harness = MatterStateHarness.CreateWithManualTime(new HealthCache(), deviceEvents: sink);
        await StampEverySiteAsync(harness);

        await harness.DeliverDecommissionResponseAsync(NodeId, success: true);

        readsDuringRemoval.Should().Be(0, "the node is already decommissioned while the host retracts it");
    }

    [Fact]
    public async Task A_report_that_lands_while_the_removal_is_in_flight_does_not_resurrect_state()
    {
        var storage = new HookedStorage(new FakeObjectStorage());
        var harness = MatterStateHarness.CreateWithManualTime(new HealthCache(), storage);
        var node = await StampEverySiteAsync(harness);
        var hookRan = false;
        storage.BeforeDelete = async () =>
        {
            hookRan = true;
            await harness.DeliverSubscribeEventAsync(NodeId, 1, MatterClusterMapper.ClusterOnOff, 0, "false");
            await harness.Plugin.HandleAdapterDataFrameAsync(MatterAdapterSessionFrames.DataKinds.SubscriptionEstablished,
                EstablishedPayload(harness, 900));
            await DeliverNoAddressAsync(harness);
            await harness.Plugin.IngestAdapterDataFrameAsync(MatterAdapterSessionFrames.DataKinds.IcdCheckin,
                JsonSerializer.Serialize(new MatterIcdCheckinEvent(Guid.Empty, NodeId, 1u, harness.Time!.GetUtcNow()),
                    MatterAdapterSessionFrames.PayloadOptions));
            await harness.Plugin.BackfillIdentityIfUnresolvedAsync(node, CancellationToken.None);
        };

        await harness.DeliverDecommissionResponseAsync(NodeId, success: true);

        hookRan.Should().BeTrue("the storage delete is the last await of the removal");
        MapsHolding(harness.Plugin).Except(["_stateAccumulator", "_lastEmitted"]).Should().BeEmpty();
    }

    [Fact]
    public async Task A_fence_left_for_a_node_the_store_no_longer_lists_is_dropped_by_the_sweep()
    {
        var harness = MatterStateHarness.CreateWithManualTime(new HealthCache());
        var fence = (System.Collections.Concurrent.ConcurrentDictionary<ulong, byte>)typeof(Reeve.Plugins.Matter.MatterPlugin)
            .GetField("_removedNodeIds", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(harness.Plugin)!;
        fence[NodeId] = 0;

        await harness.Plugin.PollOnceAsync(CancellationToken.None);

        MapsHolding(harness.Plugin).Should().BeEmpty();
    }

    [Fact]
    public async Task A_node_that_exposed_nothing_is_forgotten_by_a_local_removal_and_by_the_sweep()
    {
        foreach (var peerRemoval in new[] { false, true })
        {
            var storage = new FakeObjectStorage();
            var instanceId = Guid.NewGuid();
            var harness = MatterStateHarness.CreateWithManualTime(new HealthCache(), storage, instanceId);
            harness.Adapter.SetClusterForEndpoint(0, MatterClusterMapper.ClusterDescriptor,
                """{"0":[{"0":22,"1":1}],"1":[29],"3":[1,2]}""");
            harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterDescriptor, UtilityOnlyDescriptor);
            harness.Adapter.SetClusterForEndpoint(2, MatterClusterMapper.ClusterDescriptor, UtilityOnlyDescriptor);
            var node = harness.MakeNode(NodeId);
            await harness.Plugin.FabricStore.SaveNodeAsync(node, CancellationToken.None);
            await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Bridge", CancellationToken.None);
            MapsHolding(harness.Plugin).Should().Contain("_nodesExposingNothing");

            if (peerRemoval)
            {
                var peer = MatterStateHarness.CreateWithManualTime(new HealthCache(), storage, instanceId);
                await peer.Plugin.FabricStore.RemoveNodeAsync(NodeId, CancellationToken.None);
                await harness.Plugin.PollOnceAsync(CancellationToken.None);
            }
            else
            {
                await harness.DeliverDecommissionResponseAsync(NodeId, success: true);
            }

            MapsHolding(harness.Plugin).Should().BeEmpty($"peerRemoval={peerRemoval}");
        }
    }

    [Fact]
    public async Task A_node_index_that_does_not_read_prunes_nothing()
    {
        var harness = MatterStateHarness.CreateWithManualTime(new HealthCache());
        await StampEverySiteAsync(harness);
        await harness.Storage.PutBytesAsync(MatterFabricStore.NodeIndexKeyFor(harness.InstanceId),
            "not json"u8.ToArray(), ct: CancellationToken.None);

        await harness.Plugin.PollOnceAsync(CancellationToken.None);

        MapsHolding(harness.Plugin).Should().Contain(StampedBeforeRemoval, "an unreadable index is not a removal");
    }

    [Fact]
    public async Task A_node_the_store_never_listed_survives_repeated_sweeps_without_re_entering_per_node_state()
    {
        var harness = MatterStateHarness.CreateWithManualTime(new HealthCache());
        await harness.SaveSettledNodeAsync(0xA1);
        await DeliverNoAddressAsync(harness);
        MapsHolding(harness.Plugin).Should().Contain("_nodeReachability");

        await harness.Plugin.PollOnceAsync(CancellationToken.None);
        harness.Plugin.SnapshotSessionHealth().UnlistedNodes.Should().BeEmpty("one sweep is not enough to call a node unlisted");
        await RaisedUnlistedIssues(harness, 0);

        harness.Time!.Advance(MatterPlugin.UnlistedCandidateAge);
        await DeliverNoAddressAsync(harness);
        await harness.Plugin.PollOnceAsync(CancellationToken.None);
        MapsHolding(harness.Plugin).Should().BeEmpty();

        for (var round = 0; round < 3; round++)
        {
            harness.Time!.Advance(TimeSpan.FromSeconds(30));
            await DeliverNoAddressAsync(harness);
            MapsHolding(harness.Plugin).Should().BeEmpty($"the report in round {round} is not learned");
            await harness.Plugin.PollOnceAsync(CancellationToken.None);
            MapsHolding(harness.Plugin).Should().BeEmpty();
        }

        var health = harness.Plugin.SnapshotSessionHealth();
        health.Nodes.Should().NotContainKey(NodeId.ToString());
        health.UnlistedNodes.Should().Equal(NodeId.ToString());
        await RaisedUnlistedIssues(harness, 1);
    }

    [Fact]
    public async Task The_first_sweep_after_this_replica_regains_ownership_adopts_nothing()
    {
        var harness = MatterStateHarness.CreateWithManualTime(new HealthCache());
        harness.Adapter.Ownership = WorkloadSessionOwnership.Local;
        await harness.SaveSettledNodeAsync(0xA1);
        await DeliverNoAddressAsync(harness);
        await harness.Plugin.PollOnceAsync(CancellationToken.None);

        harness.Adapter.Ownership = WorkloadSessionOwnership.Remote;
        await harness.Plugin.PollOnceAsync(CancellationToken.None);
        harness.Time!.Advance(TimeSpan.FromMinutes(10));
        harness.Adapter.Ownership = WorkloadSessionOwnership.Local;
        await DeliverNoAddressAsync(harness);
        await harness.Plugin.PollOnceAsync(CancellationToken.None);

        harness.Plugin.SnapshotSessionHealth().UnlistedNodes.Should().BeEmpty();
        await RaisedUnlistedIssues(harness, 0);
    }

    [Fact]
    public async Task A_node_is_adopted_only_once_it_has_been_absent_and_reported_for_the_candidate_age()
    {
        var harness = MatterStateHarness.CreateWithManualTime(new HealthCache());
        await harness.SaveSettledNodeAsync(0xA1);
        await DeliverNoAddressAsync(harness);
        await harness.Plugin.PollOnceAsync(CancellationToken.None);

        harness.Time!.Advance(MatterPlugin.UnlistedCandidateAge - TimeSpan.FromSeconds(1));
        await DeliverNoAddressAsync(harness);
        await harness.Plugin.PollOnceAsync(CancellationToken.None);
        harness.Plugin.SnapshotSessionHealth().UnlistedNodes.Should().BeEmpty();

        harness.Time.Advance(TimeSpan.FromSeconds(1));
        await DeliverNoAddressAsync(harness);
        await harness.Plugin.PollOnceAsync(CancellationToken.None);
        harness.Plugin.SnapshotSessionHealth().UnlistedNodes.Should().Equal(NodeId.ToString());
    }

    [Fact]
    public async Task A_node_whose_enrollment_stays_in_flight_across_many_sweeps_is_never_adopted()
    {
        var messages = new List<string>();
        var storage = new HookedStorage(new FakeObjectStorage());
        var harness = MatterStateHarness.CreateWithManualTime(new HealthCache(), storage, logger: new CapturingLogger(messages));
        await harness.SaveSettledNodeAsync(0xA1);
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterBasicInformation, """{"2":4660,"4":22136,"18":"MATTER-UNIQUE-1"}""");
        var inFlight = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        storage.BeforePut = async key =>
        {
            if (!key.EndsWith($"node/{NodeId}", StringComparison.Ordinal)) return;
            inFlight.TrySetResult();
            await release.Task;
        };
        var enrollment = harness.Plugin.EnrollNodeAsync(harness.MakeNode(NodeId), CancellationToken.None);
        await inFlight.Task;

        for (var sweep = 0; sweep < 4; sweep++)
        {
            await DeliverNoAddressAsync(harness);
            await harness.Plugin.PollOnceAsync(CancellationToken.None);
            harness.Time!.Advance(MatterPlugin.UnlistedCandidateAge);
        }

        harness.Plugin.SnapshotSessionHealth().UnlistedNodes.Should().BeEmpty();
        await RaisedUnlistedIssues(harness, 0);
        messages.Should().NotContain(m => m.Contains("which Reeve does not list"));
        release.SetResult();
        await enrollment;
    }

    [Fact]
    public async Task A_node_released_while_its_issue_is_being_raised_leaves_no_open_issue()
    {
        var harness = MatterStateHarness.CreateWithManualTime(new HealthCache());
        var raiseEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var raiseGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var open = new System.Collections.Concurrent.ConcurrentDictionary<string, byte>();
        harness.IssueRegistry.RaiseIssueAsync(Arg.Any<Reeve.PluginAbstractions.Repairs.IssueReport>(), Arg.Any<CancellationToken>())
            .Returns(async call =>
            {
                raiseEntered.TrySetResult();
                await raiseGate.Task;
                open[((Reeve.PluginAbstractions.Repairs.IssueReport)call[0]!).Subject!] = 0;
            });
        harness.IssueRegistry.ClearIssueAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call => { open.TryRemove((string)call[1]!, out _); return Task.CompletedTask; });
        await harness.SaveSettledNodeAsync(0xA1);
        await DeliverNoAddressAsync(harness);
        await harness.Plugin.PollOnceAsync(CancellationToken.None);
        harness.Time!.Advance(MatterPlugin.UnlistedCandidateAge);
        await DeliverNoAddressAsync(harness);
        var adoption = harness.Plugin.PollOnceAsync(CancellationToken.None);
        await raiseEntered.Task;

        await harness.DeliverDecommissionResponseAsync(NodeId, success: true);
        raiseGate.SetResult();
        await adoption;

        open.Should().BeEmpty();
    }

    [Fact]
    public async Task A_node_whose_record_does_not_read_keeps_its_per_node_state_through_the_sweep()
    {
        var harness = MatterStateHarness.CreateWithManualTime(new HealthCache());
        await harness.SaveSettledNodeAsync(0xA1);
        await harness.SaveSettledNodeAsync(NodeId);
        await harness.Storage.PutBytesAsync(MatterFabricStore.NodeKeyFor(harness.InstanceId, NodeId),
            "not json"u8.ToArray(), ct: CancellationToken.None);
        await DeliverNoAddressAsync(harness);

        await harness.Plugin.PollOnceAsync(CancellationToken.None);

        MapsHolding(harness.Plugin).Should().Contain("_nodeReachability", "the index still lists the node");
    }

    [Fact]
    public async Task A_node_reported_before_it_is_saved_is_never_taken_for_an_unlisted_one()
    {
        var harness = MatterStateHarness.CreateWithManualTime(new HealthCache());
        await harness.SaveSettledNodeAsync(0xA1);
        await DeliverNoAddressAsync(harness);
        await harness.Plugin.PollOnceAsync(CancellationToken.None);

        await harness.SaveSettledNodeAsync(NodeId);
        await DeliverNoAddressAsync(harness);
        await harness.Plugin.PollOnceAsync(CancellationToken.None);
        await DeliverNoAddressAsync(harness);
        await harness.Plugin.PollOnceAsync(CancellationToken.None);

        harness.Plugin.SnapshotSessionHealth().UnlistedNodes.Should().BeEmpty();
        await RaisedUnlistedIssues(harness, 0);
    }

    [Fact]
    public async Task A_node_whose_record_does_not_read_is_not_taken_for_an_unlisted_one()
    {
        var harness = MatterStateHarness.CreateWithManualTime(new HealthCache());
        await harness.SaveSettledNodeAsync(0xA1);
        await harness.SaveSettledNodeAsync(NodeId);
        await harness.Storage.PutBytesAsync(MatterFabricStore.NodeKeyFor(harness.InstanceId, NodeId),
            "not json"u8.ToArray(), ct: CancellationToken.None);

        for (var round = 0; round < 3; round++)
        {
            await DeliverNoAddressAsync(harness);
            await harness.Plugin.PollOnceAsync(CancellationToken.None);
        }

        harness.Plugin.SnapshotSessionHealth().UnlistedNodes.Should().BeEmpty();
        await RaisedUnlistedIssues(harness, 0);
    }

    [Fact]
    public async Task A_node_index_that_does_not_read_raises_no_unlisted_issue()
    {
        var harness = MatterStateHarness.CreateWithManualTime(new HealthCache());
        await StampEverySiteAsync(harness);
        await harness.Storage.PutBytesAsync(MatterFabricStore.NodeIndexKeyFor(harness.InstanceId),
            "not json"u8.ToArray(), ct: CancellationToken.None);

        await harness.Plugin.PollOnceAsync(CancellationToken.None);

        harness.Plugin.SnapshotSessionHealth().UnlistedNodes.Should().BeEmpty();
        await RaisedUnlistedIssues(harness, 0);
    }

    [Fact]
    public async Task A_node_a_peer_removed_from_the_store_is_not_taken_for_an_unlisted_one()
    {
        var storage = new FakeObjectStorage();
        var instanceId = Guid.NewGuid();
        var cache = new HealthCache();
        var holder = MatterStateHarness.CreateWithManualTime(cache, storage, instanceId);
        var peer = MatterStateHarness.CreateWithManualTime(cache, storage, instanceId);
        await StampEverySiteAsync(holder);
        await holder.Plugin.PollOnceAsync(CancellationToken.None);
        await DeliverNoAddressAsync(holder);

        await peer.Plugin.FabricStore.RemoveNodeAsync(NodeId, CancellationToken.None);
        await holder.Plugin.PollOnceAsync(CancellationToken.None);

        holder.Plugin.SnapshotSessionHealth().UnlistedNodes.Should().BeEmpty();
        await RaisedUnlistedIssues(holder, 0);
    }

    [Fact]
    public async Task An_unlisted_node_the_adapter_reports_no_more_is_released_and_its_issue_cleared()
    {
        var harness = await UnlistedAsync();

        for (var frame = 0; frame < 12; frame++)
        {
            harness.Time!.Advance(TimeSpan.FromSeconds(30));
            await harness.DeliverReachabilityAsync(1, 0xA1);
        }

        await harness.Plugin.PollOnceAsync(CancellationToken.None);

        harness.Plugin.SnapshotSessionHealth().UnlistedNodes.Should().BeEmpty();
        await harness.IssueRegistry.Received(1).ClearIssueAsync(
            "matter_node_unlisted_in_reeve", $"matter-node:{NodeId}", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task An_adapter_outage_does_not_release_an_unlisted_node_or_raise_its_issue_again()
    {
        var harness = await UnlistedAsync();

        harness.Time!.Advance(TimeSpan.FromMinutes(30));
        await harness.Plugin.PollOnceAsync(CancellationToken.None);
        await harness.DeliverReachabilityAsync(1, 0xA1, NodeId);
        await harness.Plugin.PollOnceAsync(CancellationToken.None);
        harness.Time.Advance(TimeSpan.FromMinutes(30));
        await harness.DeliverReachabilityAsync(1, 0xA1);
        await harness.Plugin.PollOnceAsync(CancellationToken.None);

        harness.Plugin.SnapshotSessionHealth().UnlistedNodes.Should().Equal(NodeId.ToString());
        await RaisedUnlistedIssues(harness, 1);
        await harness.IssueRegistry.DidNotReceive().ClearIssueAsync(
            "matter_node_unlisted_in_reeve", Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task An_issue_raised_before_a_restart_is_cleared_when_the_adapter_no_longer_reports_the_node()
    {
        var storage = new FakeObjectStorage();
        var instanceId = Guid.NewGuid();
        var first = MatterStateHarness.CreateWithManualTime(new HealthCache(), storage, instanceId);
        await first.SaveSettledNodeAsync(0xA1);
        await DeliverNoAddressAsync(first);
        await first.Plugin.PollOnceAsync(CancellationToken.None);
        first.Time!.Advance(MatterPlugin.UnlistedCandidateAge);
        await DeliverNoAddressAsync(first);
        await first.Plugin.PollOnceAsync(CancellationToken.None);
        first.Plugin.SnapshotSessionHealth().UnlistedNodes.Should().Equal(NodeId.ToString());

        var restarted = MatterStateHarness.CreateWithManualTime(new HealthCache(), storage, instanceId);
        await restarted.Plugin.PollOnceAsync(CancellationToken.None);
        restarted.Plugin.SnapshotSessionHealth().UnlistedNodes.Should().Equal(
            [NodeId.ToString()], "the ledger carries the node across the restart");
        for (var frame = 0; frame < 12; frame++)
        {
            restarted.Time!.Advance(TimeSpan.FromSeconds(30));
            await restarted.DeliverReachabilityAsync(1, 0xA1);
        }
        await restarted.Plugin.PollOnceAsync(CancellationToken.None);

        restarted.Plugin.SnapshotSessionHealth().UnlistedNodes.Should().BeEmpty();
        await restarted.IssueRegistry.Received(1).ClearIssueAsync(
            "matter_node_unlisted_in_reeve", $"matter-node:{NodeId}", Arg.Any<CancellationToken>());
        await RaisedUnlistedIssues(restarted, 1);
    }

    [Fact]
    public async Task A_raise_that_failed_is_retried_by_the_next_sweep()
    {
        var harness = MatterStateHarness.CreateWithManualTime(new HealthCache());
        var failing = true;
        harness.IssueRegistry.RaiseIssueAsync(Arg.Any<Reeve.PluginAbstractions.Repairs.IssueReport>(), Arg.Any<CancellationToken>())
            .Returns(_ => failing ? Task.FromException(new InvalidOperationException("registry down")) : Task.CompletedTask);
        await harness.SaveSettledNodeAsync(0xA1);
        await DeliverNoAddressAsync(harness);
        await harness.Plugin.PollOnceAsync(CancellationToken.None);
        harness.Time!.Advance(MatterPlugin.UnlistedCandidateAge);
        await DeliverNoAddressAsync(harness);
        await harness.Plugin.PollOnceAsync(CancellationToken.None);
        await RaisedUnlistedIssues(harness, 1);

        failing = false;
        await harness.Plugin.PollOnceAsync(CancellationToken.None);
        await harness.Plugin.PollOnceAsync(CancellationToken.None);

        await RaisedUnlistedIssues(harness, 2);
    }

    private static async Task<MatterStateHarness> UnlistedAsync()
    {
        var harness = MatterStateHarness.CreateWithManualTime(new HealthCache());
        await harness.SaveSettledNodeAsync(0xA1);
        await DeliverNoAddressAsync(harness);
        await harness.Plugin.PollOnceAsync(CancellationToken.None);
        harness.Time!.Advance(MatterPlugin.UnlistedCandidateAge);
        await DeliverNoAddressAsync(harness);
        await harness.Plugin.PollOnceAsync(CancellationToken.None);
        harness.Plugin.SnapshotSessionHealth().UnlistedNodes.Should().Equal(NodeId.ToString());
        return harness;
    }

    private static Task RaisedUnlistedIssues(MatterStateHarness harness, int times) =>
        harness.IssueRegistry.Received(times).RaiseIssueAsync(
            Arg.Is<Reeve.PluginAbstractions.Repairs.IssueReport>(report => report.Code == "matter_node_unlisted_in_reeve"),
            Arg.Any<CancellationToken>());

    private const string UtilityOnlyDescriptor = """{"0":[{"0":19,"1":1}],"1":[29]}""";

    private static string EstablishedPayload(MatterStateHarness harness, ushort grantedSeconds) =>
        JsonSerializer.Serialize(
            new MatterSubscriptionEstablishedEvent(Guid.NewGuid(), 7, NodeId, 1, MatterClusterMapper.ClusterOnOff,
                grantedSeconds, harness.Time!.GetUtcNow()),
            MatterAdapterSessionFrames.PayloadOptions);

    private const string RootDescriptor = """{"0":[{"0":14,"1":1}],"1":[29],"3":[1]}""";
    private const string LampDescriptor = """{"0":[{"0":256,"1":2}],"1":[6,29]}""";

    private static async Task<StoredNode> StampEverySiteAsync(MatterStateHarness harness)
    {
        harness.Adapter.SetClusterForEndpoint(0, MatterClusterMapper.ClusterDescriptor, RootDescriptor);
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterDescriptor, LampDescriptor);
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterOnOff, """{"0": true}""");
        var node = harness.MakeNode(NodeId) with
        {
            Endpoints = new ushort[] { 1 },
            EndpointInterviews =
            [
                new StoredEndpointInterview(1, new uint[] { 0x0100 }, new uint[] { MatterClusterMapper.ClusterOnOff }),
            ],
            IsIcd = false,
        };
        await harness.Plugin.FabricStore.SaveNodeAsync(node, CancellationToken.None);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Lamp", CancellationToken.None);

        await DeliverNoAddressAsync(harness);
        harness.Adapter.ClearClusters();
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterBasicInformation, """{"2":65521,"4":1}""");
        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None, skipIfFresh: true);
        await harness.Plugin.BackfillIdentityIfUnresolvedAsync(node, CancellationToken.None);
        harness.Time!.Advance(TimeSpan.FromSeconds(61));
        await harness.Plugin.IngestAdapterDataFrameAsync(MatterAdapterSessionFrames.DataKinds.IcdCheckin,
            JsonSerializer.Serialize(new MatterIcdCheckinEvent(Guid.Empty, NodeId, 1u, harness.Time.GetUtcNow()),
                MatterAdapterSessionFrames.PayloadOptions));
        await harness.Plugin.HandleAdapterDataFrameAsync(MatterAdapterSessionFrames.DataKinds.SubscriptionEstablished,
            EstablishedPayload(harness, 900));
        await harness.DeliverSubscribeEventAsync(NodeId, 1, MatterClusterMapper.ClusterOnOff, 0, "true");
        await harness.DeliverSubscribeEventAsync(NodeId, 0, MatterClusterMapper.ClusterDescriptor, 3, "[1,2]");
        await harness.DeliverSubscribeEventAsync(NodeId, 1, MatterClusterMapper.ClusterDescriptor, 1, "[6,29,513]");
        Seed(harness.Plugin, "_nodeBatteryTargets", NodeId, (IReadOnlyList<string>)new[] { $"{NodeId}:1" });
        Seed(harness.Plugin, "_foldedAggregatesEmitted", NodeId, (byte)0);
        typeof(Reeve.Plugins.Matter.MatterPlugin).GetMethod("RememberSweptNodes",
            BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(harness.Plugin, [new[] { node }, false]);
        await harness.Plugin.FlushSessionHealthAsync(CancellationToken.None);
        return node;
    }

    private static void Seed(Reeve.Plugins.Matter.MatterPlugin plugin, string field, ulong key, object value)
    {
        var map = typeof(Reeve.Plugins.Matter.MatterPlugin).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(plugin)!;
        map.GetType().GetProperty("Item")!.SetValue(map, value, [key]);
    }

    private static Task DeliverNoAddressAsync(MatterStateHarness harness)
    {
        var evt = new MatterNodeReachabilityEvent(
            [new MatterNodeReachability(NodeId, 0, false, true, 0)], harness.Time!.GetUtcNow());
        return harness.Plugin.IngestAdapterDataFrameAsync(MatterAdapterSessionFrames.DataKinds.NodeReachability,
            JsonSerializer.Serialize(evt, MatterAdapterSessionFrames.PayloadOptions));
    }

    private static readonly string[] PerNodeMaps =
    [
        "_stateAccumulator", "_lastEmitted", "_deviceFriendlyNames", "_deviceTypeIds",
        "_publishedRoomTokens", "_roomRepublishGates", "_knownClassifiedSources", "_switchFeatureMap",
        "_lastSwitchEventNumber", "_lastLoggedEventNumber", "_nodePushFreshness", "_nodeLivenessAt",
        "_lastObservedNodeFreshness", "_lastObservedNoKnownAddress", "_nodeGrantedMaxInterval", "_identityBackfillThrottle",
        "_nodeUnreachableBackoff", "_reinterviewReadyNodes", "_nodeReachability",
        "_unresolvedSince", "_unreachableWarned", "_partsListDebounce", "_reinterviewDebounce",
        "_lastResubscribeAt", "_checkinResubscribesWithoutProof", "_lastCheckinResubscribeAt",
        "_nodeLastRealReadAt", "_nodeBatteryTargets", "_foldedAggregatesEmitted", "_buttonEndpointOrdinals",
        "_vendorPlans", "_vendorStateTargets", "_lastPublishedBase", "_publishedVendorSignature",
        "_vendorDecorationIssues", "_nodesExposingNothing", "_lastSweptNodes", "_removedNodeIds"
    ];

    private static bool KeyIsNode(object? key) => key switch
    {
        ulong id => id == NodeId,
        string text => text == NodeId.ToString() || text.StartsWith($"{NodeId}:", StringComparison.Ordinal),
        System.Runtime.CompilerServices.ITuple tuple => tuple.Length > 0 && KeyIsNode(tuple[0]),
        null => false,
        _ => key.GetType().GetProperty("NodeId")?.GetValue(key) is ulong nodeId && nodeId == NodeId,
    };

    private static IReadOnlyList<string> MapsHolding(Reeve.Plugins.Matter.MatterPlugin plugin)
    {
        var holding = new List<string>();
        if (plugin.ReEmitSweep.OutcomesByNode.Any(entry => KeyIsNode(entry.Key))) holding.Add("ReEmitSweep.OutcomesByNode");
        foreach (var name in PerNodeMaps)
        {
            var field = typeof(Reeve.Plugins.Matter.MatterPlugin).GetField(name,
                BindingFlags.Instance | BindingFlags.NonPublic);
            field.Should().NotBeNull($"{name} is a per-node map tracked by the cleanup contract");
            var value = field!.GetValue(plugin);
            if (name == "_stateAccumulator")
            {
                var sourceIds = value!.GetType().GetProperty("SourceIds")!.GetValue(value) as IEnumerable;
                if (sourceIds!.Cast<object>().Any(source => KeyIsNode(source.ToString()))) holding.Add(name);
                continue;
            }
            if (value is not IEnumerable entries) continue;
            foreach (var entry in entries)
            {
                if (entry is null) continue;
                var key = entry.GetType().GetProperty("Key")?.GetValue(entry) ?? entry;
                if (!KeyIsNode(key)) continue;
                holding.Add(name);
                break;
            }
        }
        return holding;
    }

    private sealed class HookedStorage(Reeve.PluginAbstractions.ObjectStorage.IObjectStorage inner)
        : Reeve.PluginAbstractions.ObjectStorage.IObjectStorage
    {
        public Func<Task>? BeforeDelete { get; set; }
        public Func<string, Task>? BeforePut { get; set; }

        public async Task<bool> DeleteAsync(string key, CancellationToken ct = default)
        {
            var hook = BeforeDelete;
            BeforeDelete = null;
            if (hook is not null) await hook();
            return await inner.DeleteAsync(key, ct);
        }

        public Task<bool> ExistsAsync(string key, CancellationToken ct = default) => inner.ExistsAsync(key, ct);
        public Task<Reeve.PluginAbstractions.ObjectStorage.ObjectMetadata?> GetMetadataAsync(string key, CancellationToken ct = default)
            => inner.GetMetadataAsync(key, ct);
        public Task<byte[]?> GetBytesAsync(string key, CancellationToken ct = default) => inner.GetBytesAsync(key, ct);
        public async Task PutBytesAsync(string key, ReadOnlyMemory<byte> data,
            Reeve.PluginAbstractions.ObjectStorage.PutOptions? options = null, CancellationToken ct = default)
        {
            if (BeforePut is { } hook) await hook(key);
            await inner.PutBytesAsync(key, data, options, ct);
        }
        public Task<Stream?> OpenReadAsync(string key, CancellationToken ct = default) => inner.OpenReadAsync(key, ct);
        public Task PutStreamAsync(string key, Stream source, long? sizeHint = null,
            Reeve.PluginAbstractions.ObjectStorage.PutOptions? options = null, CancellationToken ct = default)
            => inner.PutStreamAsync(key, source, sizeHint, options, ct);
        public IAsyncEnumerable<string> ListKeysAsync(string? keyPrefix = null, CancellationToken ct = default)
            => inner.ListKeysAsync(keyPrefix, ct);
        public Reeve.PluginAbstractions.ObjectStorage.ObjectStorageLimits Limits => inner.Limits;
    }

    private sealed class HealthCache : IPluginDistributedCache
    {
        public string? LastValue { get; private set; }
        public Task<string?> GetAsync(string key, CancellationToken ct) => Task.FromResult(LastValue);
        public Task SetAsync(string key, string value, TimeSpan? ttl, CancellationToken ct)
        { LastValue = value; return Task.CompletedTask; }
        public Task<bool> TrySetAsync(string key, string value, TimeSpan? ttl, CancellationToken ct)
        { LastValue = value; return Task.FromResult(true); }
        public Task<string?> GetDeleteAsync(string key, CancellationToken ct) => GetAsync(key, ct);
        public Task RemoveAsync(string key, CancellationToken ct)
        { LastValue = null; return Task.CompletedTask; }
    }
}
