using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using Reeve.Matter.Protocol;
using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Reeve.PluginAbstractions;
using Reeve.PluginAbstractions.ObjectStorage;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterNodeRecordCacheTests
{
    private readonly Guid _instanceId = Guid.NewGuid();
    private readonly CountingObjectStorage _storage = new(new FakeObjectStorage());
    private readonly ManualTimeProvider _time = new();

    private MatterFabricStore NewStore() =>
        new(_instanceId, new FakePluginHostServices(_storage), NullLogger.Instance, _time);

    private static StoredNode Node(ulong nodeId, string? label = null) =>
        new(Guid.NewGuid(), nodeId, 1, 2, 3U, Guid.NewGuid(), DateTimeOffset.UtcNow, Label: label);

    [Fact]
    public async Task A_node_that_was_just_saved_is_answered_without_touching_storage()
    {
        var store = NewStore();
        var node = Node(1);
        await store.SaveNodeAsync(node);
        _storage.Reset();

        var read = await store.GetNodeAsync(1);

        read.Should().BeEquivalentTo(node);
        _storage.NodeStoreCalls.Should().Be(0, "a warm record has nothing to ask storage");
    }

    [Fact]
    public async Task A_node_read_once_is_answered_from_memory_afterwards()
    {
        var other = NewStore();
        await other.SaveNodeAsync(Node(7, "lamp"));
        var store = NewStore();

        (await store.GetNodeAsync(7))!.Label.Should().Be("lamp");
        _storage.Reset();
        (await store.GetNodeAsync(7))!.Label.Should().Be("lamp");

        _storage.NodeStoreCalls.Should().Be(0);
    }

    [Fact]
    public async Task Listing_the_nodes_twice_inside_the_interval_reads_storage_once()
    {
        var store = NewStore();
        await store.SaveNodeAsync(Node(1));
        await store.SaveNodeAsync(Node(2));
        await store.GetNodesAsync();
        _storage.Reset();

        var nodes = await store.GetNodesAsync();

        nodes.Select(n => n.NodeId).Should().Equal(1UL, 2UL);
        _storage.NodeStoreCalls.Should().Be(0);
    }

    [Fact]
    public async Task A_forced_check_over_unchanged_records_reads_no_node_record()
    {
        var store = NewStore();
        await store.SaveNodeAsync(Node(1));
        await store.SaveNodeAsync(Node(2));
        await store.GetNodesAsync(revalidate: true);
        _storage.Reset();

        var nodes = await store.GetNodesAsync(revalidate: true);

        nodes.Should().HaveCount(2);
        _storage.NodeRecordReads.Should().Be(0, "the stamp has not moved, so there is nothing to re-read");
    }

    [Fact]
    public async Task A_record_rewritten_through_another_store_is_seen_by_a_forced_check()
    {
        var store = NewStore();
        var anotherReplica = NewStore();
        var node = Node(1, "before");
        await store.SaveNodeAsync(node);
        await store.GetNodesAsync(revalidate: true);

        await anotherReplica.SaveNodeAsync(node with { Label = "after" });

        (await store.GetNodesAsync(revalidate: true)).Single().Label.Should().Be("after");
        (await store.GetNodeAsync(1))!.Label.Should().Be("after");
    }

    [Fact]
    public async Task A_record_rewritten_through_another_store_is_seen_once_the_interval_has_passed()
    {
        var store = NewStore();
        var anotherReplica = NewStore();
        var node = Node(1, "before");
        await store.SaveNodeAsync(node);
        await store.GetNodeAsync(1);

        await anotherReplica.SaveNodeAsync(node with { Label = "after" });
        _time.Advance(MatterFabricStore.NodeRevalidationInterval + TimeSpan.FromSeconds(1));

        (await store.GetNodeAsync(1))!.Label.Should().Be("after");
    }

    [Fact]
    public async Task A_node_commissioned_through_another_store_appears_in_a_forced_check()
    {
        var store = NewStore();
        var anotherReplica = NewStore();
        await store.SaveNodeAsync(Node(1));
        await store.GetNodesAsync(revalidate: true);

        await anotherReplica.SaveNodeAsync(Node(2));

        (await store.GetNodesAsync(revalidate: true)).Select(n => n.NodeId).Should().BeEquivalentTo([1UL, 2UL]);
        (await store.GetNodeAsync(2)).Should().NotBeNull();
    }

    [Fact]
    public async Task A_node_removed_through_another_store_leaves_a_forced_check_and_the_lookup()
    {
        var store = NewStore();
        var anotherReplica = NewStore();
        await store.SaveNodeAsync(Node(1));
        await store.SaveNodeAsync(Node(2));
        await store.GetNodesAsync(revalidate: true);

        await anotherReplica.RemoveNodeAsync(2);

        (await store.GetNodesAsync(revalidate: true)).Select(n => n.NodeId).Should().Equal(1UL);
        (await store.GetNodeAsync(2)).Should().BeNull("a removed node must not be served from memory");
    }

    [Fact]
    public async Task Removing_a_node_evicts_it_at_once()
    {
        var store = NewStore();
        await store.SaveNodeAsync(Node(1));
        await store.SaveNodeAsync(Node(2));
        await store.GetNodesAsync();

        await store.RemoveNodeAsync(1);

        (await store.GetNodeAsync(1)).Should().BeNull();
        (await store.GetNodesAsync()).Select(n => n.NodeId).Should().Equal(2UL);
    }

    [Fact]
    public async Task A_local_save_replaces_the_cached_record()
    {
        var store = NewStore();
        var node = Node(1, "first");
        await store.SaveNodeAsync(node);
        await store.GetNodesAsync();

        await store.SaveNodeAsync(node with { Label = "second" });

        (await store.GetNodeAsync(1))!.Label.Should().Be("second");
        (await store.GetNodesAsync()).Single().Label.Should().Be("second");
    }

    [Fact]
    public async Task Clearing_the_cache_sends_the_next_lookup_to_storage()
    {
        var store = NewStore();
        await store.SaveNodeAsync(Node(1));
        store.ClearNodeCache();
        _storage.Reset();

        (await store.GetNodeAsync(1)).Should().NotBeNull();

        _storage.NodeRecordReads.Should().Be(1);
    }

    [Fact]
    public async Task A_record_that_cannot_be_read_is_not_served_from_a_stale_copy()
    {
        var store = NewStore();
        await store.SaveNodeAsync(Node(1));
        await store.GetNodeAsync(1);

        await _storage.PutBytesAsync(MatterFabricStore.NodeKeyFor(_instanceId, 1), "}not a record{"u8.ToArray());
        _time.Advance(MatterFabricStore.NodeRevalidationInterval + TimeSpan.FromSeconds(1));

        (await store.GetNodeAsync(1)).Should().BeNull();
    }

    [Fact]
    public async Task An_update_does_not_recreate_a_node_another_replica_removed()
    {
        var owner = NewStore();
        var otherReplica = NewStore();
        await owner.SaveNodeAsync(Node(5));
        await owner.GetNodesAsync(revalidate: true);
        await otherReplica.RemoveNodeAsync(5);
        _time.Advance(TimeSpan.FromSeconds(5));

        var written = await owner.UpdateNodeAsync(5, stored => stored with { FirstUnresolvedAtUtc = _time.GetUtcNow() });

        written.Should().BeNull();
        (await otherReplica.GetNodesAsync(revalidate: true)).Should().BeEmpty(
            "a node removed through one replica must not be written back by another replica's stale copy");
    }

    [Fact]
    public async Task An_update_merges_onto_a_record_another_replica_rewrote_inside_the_trust_window()
    {
        var owner = NewStore();
        var otherReplica = NewStore();
        var node = Node(6, "old");
        await owner.SaveNodeAsync(node);
        await owner.GetNodesAsync(revalidate: true);
        await otherReplica.SaveNodeAsync(node with { Label = "new", Endpoints = [1, 2] });
        _time.Advance(TimeSpan.FromSeconds(5));

        await owner.UpdateNodeAsync(6, stored => stored with { FirstUnresolvedAtUtc = _time.GetUtcNow() });

        var after = (await otherReplica.GetNodesAsync(revalidate: true)).Single();
        after.Label.Should().Be("new");
        after.Endpoints.Should().BeEquivalentTo(new ushort[] { 1, 2 });
        after.FirstUnresolvedAtUtc.Should().NotBeNull("the update itself is kept");
    }

    [Fact]
    public async Task An_update_merges_again_when_the_record_moves_between_its_check_and_its_write()
    {
        var owner = NewStore();
        var otherReplica = NewStore();
        var node = Node(7, "old");
        await owner.SaveNodeAsync(node);
        var moved = false;
        _storage.BeforeNodeRecordMetadata = async calls =>
        {
            if (calls != 2 || moved) return;
            moved = true;
            await otherReplica.SaveNodeAsync(node with { Label = "new" });
        };

        await owner.UpdateNodeAsync(7, stored => stored with { FirstUnresolvedAtUtc = _time.GetUtcNow() });

        var after = (await otherReplica.GetNodesAsync(revalidate: true)).Single();
        after.Label.Should().Be("new", "a write that landed during the update is not rolled back");
        after.FirstUnresolvedAtUtc.Should().NotBeNull();
    }

    [Fact]
    public async Task An_update_does_not_recreate_a_node_this_store_removed_even_with_a_stand_in()
    {
        var store = NewStore();
        var node = Node(8);
        await store.SaveNodeAsync(node);
        await store.RemoveNodeAsync(8);

        var written = await store.UpdateNodeAsync(8, stored => stored with { Label = "late" }, createIfNeverHere: node);

        written.Should().BeNull();
        (await store.GetNodeAsync(8)).Should().BeNull();
    }

    [Fact]
    public async Task An_update_creates_a_node_this_store_never_held_from_its_stand_in()
    {
        var store = NewStore();

        var written = await store.UpdateNodeAsync(9, stored => stored with { Label = "interviewed" }, createIfNeverHere: Node(9));

        written!.Label.Should().Be("interviewed");
        (await NewStore().GetNodeAsync(9))!.Label.Should().Be("interviewed");
    }

    [Fact]
    public async Task A_stand_in_does_not_resurrect_a_node_removed_elsewhere_after_a_poll_revalidation()
    {
        var owner = NewStore();
        var otherReplica = NewStore();
        var node = Node(21);
        await owner.SaveNodeAsync(node);
        await owner.GetNodesAsync(revalidate: true);
        await otherReplica.RemoveNodeAsync(21);
        await owner.GetNodesAsync(revalidate: true);

        var written = await owner.UpdateNodeAsync(21, stored => stored with { Label = "walked" }, createIfNeverHere: node);

        written.Should().BeNull();
        (await otherReplica.GetNodesAsync(revalidate: true)).Should().BeEmpty();
    }

    [Fact]
    public async Task A_stand_in_does_not_resurrect_a_node_removed_elsewhere_after_a_lookup_found_it_gone()
    {
        var owner = NewStore();
        var otherReplica = NewStore();
        var node = Node(22);
        await owner.SaveNodeAsync(node);
        await otherReplica.RemoveNodeAsync(22);
        (await owner.GetCurrentNodeAsync(22)).Should().BeNull();

        var written = await owner.UpdateNodeAsync(22, stored => stored with { Label = "walked" }, createIfNeverHere: node);

        written.Should().BeNull();
        (await otherReplica.GetNodesAsync(revalidate: true)).Should().BeEmpty();
    }

    [Fact]
    public async Task Clearing_the_cache_does_not_make_a_removed_node_look_never_held()
    {
        var store = NewStore();
        var node = Node(23);
        await store.SaveNodeAsync(node);
        await store.RemoveNodeAsync(23);
        store.ClearNodeCache();

        (await store.UpdateNodeAsync(23, stored => stored with { Label = "late" }, createIfNeverHere: node)).Should().BeNull();
    }

    [Fact]
    public async Task An_update_that_changes_nothing_writes_nothing()
    {
        var store = NewStore();
        await store.SaveNodeAsync(Node(10));
        _storage.Reset();

        (await store.UpdateNodeAsync(10, _ => null)).Should().BeNull();

        _storage.NodeWrites.Should().Be(0);
    }

    [Fact]
    public async Task A_current_read_sees_another_replicas_write_inside_the_trust_window()
    {
        var owner = NewStore();
        var otherReplica = NewStore();
        var node = Node(11, "old");
        await owner.SaveNodeAsync(node);
        await owner.GetNodesAsync(revalidate: true);
        await otherReplica.SaveNodeAsync(node with { Label = "new" });

        (await owner.GetNodeAsync(11))!.Label.Should().Be("old", "a lookup may be that far behind");
        (await owner.GetCurrentNodeAsync(11))!.Label.Should().Be("new");
    }

    [Fact]
    public async Task A_lookup_that_finds_the_record_gone_makes_the_next_listing_check_instead_of_omitting_it()
    {
        var owner = NewStore();
        var otherReplica = NewStore();
        await owner.SaveNodeAsync(Node(12));
        await owner.GetNodesAsync(revalidate: true);
        await otherReplica.SaveNodeAsync(Node(13));
        await otherReplica.RemoveNodeAsync(12);

        (await owner.GetCurrentNodeAsync(12)).Should().BeNull();

        (await owner.GetNodesAsync()).Select(n => n.NodeId).Should().Equal([13UL]);
    }

    public sealed class ThroughThePlugin
    {
        private static void SetPushFresh(MatterPlugin plugin, ulong nodeId, DateTimeOffset at)
        {
            var field = typeof(MatterPlugin).GetField("_nodePushFreshness", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var dict = (ConcurrentDictionary<ulong, DateTimeOffset>)field.GetValue(plugin)!;
            dict[nodeId] = at;
        }

        private static async Task<(MatterStateHarness Harness, CountingObjectStorage Storage, StoredNode Node)> SettledAsync()
        {
            var storage = new CountingObjectStorage(new FakeObjectStorage());
            var harness = MatterStateHarness.CreateWithManualTime(storage: storage);
            harness.Adapter.Ownership = WorkloadSessionOwnership.Local;
            harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");
            var node = harness.MakeNode(0xC1, logicalDeviceId: Guid.NewGuid()) with { UniqueId = "resolved" };
            await harness.Plugin.FabricStore.SaveNodeAsync(node);
            MatterPluginTestSeam.SetStoredNodesInterviewed(harness.Plugin, true);
            await harness.Plugin.PollOnceAsync(CancellationToken.None);
            SetPushFresh(harness.Plugin, node.NodeId, harness.Time!.GetUtcNow());
            return (harness, storage, node);
        }

        [Fact]
        public async Task A_report_after_warm_up_does_not_read_the_stored_node()
        {
            var (harness, storage, node) = await SettledAsync();
            await harness.DeliverSubscribeEventAsync(node.NodeId, 1, MatterClusterMapper.ClusterOnOff, 0, "false");
            var emitted = harness.Sink.TypedStates.Count;
            storage.Reset();

            await harness.DeliverSubscribeEventAsync(node.NodeId, 1, MatterClusterMapper.ClusterOnOff, 0, "true");

            harness.Sink.TypedStates.Count.Should().BeGreaterThan(emitted, "the report itself is still published");
            harness.Sink.TypedStates[^1].State.Id.Should().Be(node.LogicalDeviceId!.Value,
                "the device id still comes from the stored record, now held in memory");
            storage.NodeStoreCalls.Should().Be(0);
        }

        [Fact]
        public async Task A_poll_over_unchanged_push_fresh_nodes_publishes_nothing_and_reads_no_node_record()
        {
            var (harness, storage, node) = await SettledAsync();
            await harness.DeliverSubscribeEventAsync(node.NodeId, 1, MatterClusterMapper.ClusterOnOff, 0, "true");
            await harness.Plugin.PollOnceAsync(CancellationToken.None);
            var emitted = harness.Sink.TypedStates.Count;
            var reads = harness.Adapter.ReadRequests.Count;
            storage.Reset();

            harness.Time!.Advance(TimeSpan.FromSeconds(45));
            SetPushFresh(harness.Plugin, node.NodeId, harness.Time.GetUtcNow());
            await harness.Plugin.PollOnceAsync(CancellationToken.None);

            harness.Sink.TypedStates.Count.Should().Be(emitted);
            harness.Adapter.ReadRequests.Count.Should().Be(reads, "the node is push-fresh, so no device read either");
            storage.NodeRecordReads.Should().Be(0);
        }

        [Fact]
        public async Task A_poll_publishes_a_node_whose_state_changed_since_it_was_last_published()
        {
            var (harness, _, node) = await SettledAsync();
            await harness.DeliverSubscribeEventAsync(node.NodeId, 1, MatterClusterMapper.ClusterOnOff, 0, "true");
            await harness.Plugin.PollOnceAsync(CancellationToken.None);
            var emitted = harness.Sink.TypedStates.Count;

            MatterPluginTestSeam.SeedAccumulatorCluster(
                harness.Plugin, MatterPlugin.DeviceSourceId(node.NodeId, 1), MatterClusterMapper.ClusterOnOff, """{"0": false}""");
            SetPushFresh(harness.Plugin, node.NodeId, harness.Time!.GetUtcNow());
            await harness.Plugin.PollOnceAsync(CancellationToken.None);

            harness.Sink.TypedStates.Count.Should().BeGreaterThan(emitted);
        }

        [Fact]
        public async Task A_poll_re_sends_an_unchanged_node_before_the_hosts_freshness_window_lapses()
        {
            var (harness, _, node) = await SettledAsync();
            await harness.DeliverSubscribeEventAsync(node.NodeId, 1, MatterClusterMapper.ClusterOnOff, 0, "true");
            var emitted = harness.Sink.TypedStates.Count;

            harness.Time!.Advance(TimeSpan.FromSeconds(100));
            SetPushFresh(harness.Plugin, node.NodeId, harness.Time.GetUtcNow());
            await harness.Plugin.PollOnceAsync(CancellationToken.None);

            harness.Sink.TypedStates.Count.Should().BeGreaterThan(emitted,
                "a state push is the only thing that keeps a device's last-seen current");
        }

        [Theory]
        [InlineData(1)]
        [InlineData(14)]
        [InlineData(15)]
        [InlineData(30)]
        [InlineData(44)]
        public async Task An_unchanged_push_fresh_device_is_never_older_than_the_hosts_window_at_a_tick_on_a_45s_grid(
            int publishedSecondsAfterATick)
        {
            var (harness, _, node) = await SettledAsync();
            var time = harness.Time!;
            time.Advance(TimeSpan.FromSeconds(publishedSecondsAfterATick));
            await harness.DeliverSubscribeEventAsync(node.NodeId, 1, MatterClusterMapper.ClusterOnOff, 0, "false");
            var lastPublished = time.GetUtcNow();
            var published = harness.Sink.TypedStates.Count;

            for (var tick = 1; tick <= 8; tick++)
            {
                time.Advance(TimeSpan.FromSeconds(tick == 1 ? 45 - publishedSecondsAfterATick : 45));
                (time.GetUtcNow() - lastPublished).Should().BeLessThan(TimeSpan.FromSeconds(120),
                    "the host labels a device stale at 120 s, and this is the last chance before the next tick");
                SetPushFresh(harness.Plugin, node.NodeId, time.GetUtcNow());
                await harness.Plugin.PollOnceAsync(CancellationToken.None);
                if (harness.Sink.TypedStates.Count > published) lastPublished = time.GetUtcNow();
                published = harness.Sink.TypedStates.Count;
            }
        }

        [Fact]
        public async Task A_poll_sees_a_node_another_replica_removed_and_no_longer_sweeps_it()
        {
            var (harness, _, node) = await SettledAsync();
            await harness.FabricStore().RemoveNodeAsync(node.NodeId);
            var readsBefore = harness.Adapter.ReadRequests.Count;

            harness.Time!.Advance(TimeSpan.FromSeconds(45));
            await harness.Plugin.PollOnceAsync(CancellationToken.None);

            harness.Adapter.ReadRequests.Count.Should().Be(readsBefore,
                "the poll must notice the removal rather than go on reading a device the fabric no longer holds");
        }

        [Fact]
        public async Task A_decommissioned_node_is_gone_from_the_store_the_plugin_reads()
        {
            var (harness, _, node) = await SettledAsync();
            await harness.Plugin.FabricStore.GetNodeAsync(node.NodeId);

            await harness.DeliverDecommissionResponseAsync(node.NodeId, success: true);

            (await harness.Plugin.FabricStore.GetNodeAsync(node.NodeId)).Should().BeNull();
            (await harness.Plugin.FabricStore.GetNodesAsync()).Should().BeEmpty();
        }
    }

    public sealed class PluginJsonOptions
    {
        [Fact]
        public void The_report_echo_is_still_the_plain_serialisation_of_the_report()
        {
            var report = new MatterClusterSubscribeEvent(Guid.NewGuid(), 3, 42, 1, 6, 0, "true",
                DateTimeOffset.UnixEpoch, Seq: null);

            JsonSerializer.Serialize(report, MatterPluginJson.Default.MatterClusterSubscribeEvent)
                .Should().Be(JsonSerializer.Serialize(report));
        }
    }

    public sealed class AccumulatorVersion
    {
        [Fact]
        public void Repeating_a_value_leaves_the_version_alone_and_changing_it_moves_it()
        {
            var accumulator = new MatterDeviceStateAccumulator();
            accumulator.Update("1:1", 6, 0, "true");
            var held = accumulator.VersionOf("1:1");

            accumulator.Update("1:1", 6, 0, "true");
            accumulator.VersionOf("1:1").Should().Be(held);

            accumulator.Update("1:1", 6, 0, "false");
            accumulator.VersionOf("1:1").Should().BeGreaterThan(held);
        }

        [Fact]
        public void Reading_back_what_is_held_leaves_the_version_alone()
        {
            var accumulator = new MatterDeviceStateAccumulator();
            accumulator.SeedCluster("1:1", 6, """{"0": true}""");
            var held = accumulator.VersionOf("1:1");

            accumulator.SeedCluster("1:1", 6, """{"0": true}""");

            accumulator.VersionOf("1:1").Should().Be(held);
        }

        [Fact]
        public void A_device_removed_and_added_again_never_repeats_an_earlier_version()
        {
            var accumulator = new MatterDeviceStateAccumulator();
            accumulator.Update("1:1", 6, 0, "true");
            var first = accumulator.VersionOf("1:1");

            accumulator.Remove("1:1");
            accumulator.VersionOf("1:1").Should().Be(0);
            accumulator.Update("1:1", 6, 0, "true");

            accumulator.VersionOf("1:1").Should().NotBe(first);
        }

        [Fact]
        public void Snapshots_reuse_unchanged_cluster_renderings_and_refresh_only_a_changed_cluster()
        {
            var accumulator = new MatterDeviceStateAccumulator();
            accumulator.Update("1:1", 6, 0, "true");
            accumulator.Update("1:1", 8, 0, "25");

            var before = accumulator.Snapshot("1:1");
            var same = accumulator.Snapshot("1:1");
            ReferenceEquals(before[6], same[6]).Should().BeTrue();
            ReferenceEquals(before[8], same[8]).Should().BeTrue();

            accumulator.Update("1:1", 6, 0, "false");
            var after = accumulator.Snapshot("1:1");
            after[6].Should().Be("{\"0\":false}");
            ReferenceEquals(before[6], after[6]).Should().BeFalse();
            ReferenceEquals(before[8], after[8]).Should().BeTrue();
        }

        [Fact]
        public void Removing_and_recommissioning_a_device_does_not_reuse_its_rendered_state()
        {
            var accumulator = new MatterDeviceStateAccumulator();
            accumulator.Update("1:1", 6, 0, "true");
            var beforeRemoval = accumulator.Snapshot("1:1")[6];

            accumulator.Remove("1:1");
            accumulator.Update("1:1", 6, 0, "false");

            var recommissioned = accumulator.Snapshot("1:1")[6];
            recommissioned.Should().Be("{\"0\":false}");
            ReferenceEquals(beforeRemoval, recommissioned).Should().BeFalse();
        }

        [Fact]
        public void Multi_attribute_cluster_reports_emit_the_same_canonical_state_as_the_full_snapshot()
        {
            var accumulator = new MatterDeviceStateAccumulator();
            accumulator.Update("5:1", MatterClusterMapper.ClusterThermostat, 0, "2105");
            accumulator.Update("5:1", MatterClusterMapper.ClusterThermostat, 18, "2200");
            accumulator.Update("5:1", MatterClusterMapper.ClusterThermostat, 28, "4");

            _ = accumulator.Snapshot("5:1");
            accumulator.Update("5:1", MatterClusterMapper.ClusterThermostat, 28, "4");
            accumulator.Update("5:1", MatterClusterMapper.ClusterThermostat, 0, "2105");
            accumulator.Update("5:1", MatterClusterMapper.ClusterThermostat, 18, "2200");
            var cachedSnapshot = accumulator.Snapshot("5:1");
            var fullSnapshot = new MatterDeviceStateAccumulator();
            fullSnapshot.SeedCluster("5:1", MatterClusterMapper.ClusterThermostat,
                "{\"0\":2105,\"18\":2200,\"28\":4}");
            var fullSnapshotRender = fullSnapshot.Snapshot("5:1");
            cachedSnapshot[MatterClusterMapper.ClusterThermostat].Should()
                .Be(fullSnapshotRender[MatterClusterMapper.ClusterThermostat]);
            var expected = MatterStateTranslator.Translate(
                Guid.Parse("11111111-1111-1111-1111-111111111111"), "5:1", "Test", fullSnapshotRender,
                online: true, lastUpdateUtc: null);
            var actual = MatterStateTranslator.Translate(
                Guid.Parse("11111111-1111-1111-1111-111111111111"), "5:1", "Test", cachedSnapshot,
                online: true, lastUpdateUtc: null);

            JsonSerializer.Serialize(actual).Should().Be(JsonSerializer.Serialize(expected));
        }

        [Fact]
        public void Reseeding_a_snapshotted_cluster_invalidates_its_render()
        {
            var accumulator = new MatterDeviceStateAccumulator();
            accumulator.SeedCluster("5:1", 6, "{\"0\":true}");
            _ = accumulator.Snapshot("5:1");
            accumulator.SeedCluster("5:1", 6, "{\"0\":false}");
            accumulator.Snapshot("5:1")[6].Should().Be("{\"0\":false}");
        }

        [Fact]
        public void Translation_parses_each_cluster_once_and_skips_unmapped_build_for_mapped_clusters()
        {
            var snapshot = new Dictionary<uint, string>
            {
                [MatterClusterMapper.ClusterThermostat] = "{\"0\":2105,\"18\":2200,\"28\":4}",
                [MatterClusterMapper.ClusterPowerSource] = "{\"12\":80}",
            };
            MatterStateTranslator.Translate(Guid.NewGuid(), "5:1", "Test", snapshot, true, null);
            MatterStateTranslator.LastTranslateParseCount.Should().Be(snapshot.Count);
        }

        [Theory]
        [InlineData("thermostat")]
        [InlineData("service-area")]
        [InlineData("window-covering")]
        [InlineData("energy")]
        public void Translation_parses_every_cluster_exactly_once_including_the_readers_that_took_their_own_json(string shape)
        {
            var snapshot = new Dictionary<uint, string>();
            uint deviceTypeId = 0;
            switch (shape)
            {
                case "thermostat":
                    snapshot[MatterClusterMapper.ClusterThermostat] =
                        "{\"0\":2105,\"17\":2400,\"18\":2200,\"28\":3,\"65532\":3}";
                    break;
                case "service-area":
                    snapshot[MatterClusterMapper.ClusterRvcRunMode] =
                        "{\"0\":[{\"0\":\"Idle\",\"1\":0,\"2\":[{\"1\":16384}]}],\"1\":0}";
                    snapshot[MatterClusterMapper.ClusterServiceArea] =
                        "{\"0\":[{\"0\":1,\"2\":{\"0\":{\"0\":\"Kitchen\"}}}],\"2\":[1],\"3\":1}";
                    deviceTypeId = MatterClusterMapper.DeviceTypeRoboticVacuumCleaner;
                    break;
                case "window-covering":
                    snapshot[MatterClusterMapper.ClusterWindowCovering] = "{\"0\":4,\"14\":5000}";
                    break;
                default:
                    snapshot[MatterClusterMapper.ClusterElectricalEnergyMeasurement] = "{\"1\":{\"0\":2000000}}";
                    break;
            }

            var device = MatterStateTranslator.Translate(
                Guid.NewGuid(), "5:1", "Test", snapshot, true, null, deviceTypeId);

            device.Should().NotBeNull();
            MatterStateTranslator.LastTranslateParseCount.Should().Be(snapshot.Count);
            MatterStateTranslator.LastTranslateScopeParseCount.Should().Be(snapshot.Count);
        }
    }

        [Fact]
        public void Cluster_attributes_render_in_ascending_numeric_id_order()
        {
            var accumulator = new MatterDeviceStateAccumulator();
            for (int i = 63; i >= 0; i--)
                accumulator.Update("test", 0x0006, (uint)i, i.ToString());

            var snapshot = accumulator.Snapshot("test");
            var json = snapshot[0x0006];

            int prevPos = -1;
            for (int i = 0; i < 64; i++)
            {
                int pos = json.IndexOf($"\"{i}\":");
                pos.Should().BeGreaterThan(prevPos,
                    $"attribute {i} should appear after {i-1}");
                prevPos = pos;
            }
        }

    private sealed class CountingObjectStorage(IObjectStorage inner) : IObjectStorage
    {
        private int _calls;
        private int _nodeRecordReads;
        private int _nodeRecordMetadataCalls;
        private int _nodeWrites;

        public Func<int, Task>? BeforeNodeRecordMetadata { get; set; }

        public int NodeWrites => Volatile.Read(ref _nodeWrites);
        public int NodeStoreCalls => Volatile.Read(ref _calls);
        public int NodeRecordReads => Volatile.Read(ref _nodeRecordReads);

        public void Reset()
        {
            Interlocked.Exchange(ref _calls, 0);
            Interlocked.Exchange(ref _nodeRecordReads, 0);
            Interlocked.Exchange(ref _nodeWrites, 0);
        }

        private static bool IsNodeStoreKey(string key) => key.Contains("/node", StringComparison.Ordinal);

        private void Count(string key, bool recordRead = false)
        {
            if (!IsNodeStoreKey(key)) return;
            Interlocked.Increment(ref _calls);
            if (recordRead && key.Contains("/node/", StringComparison.Ordinal))
                Interlocked.Increment(ref _nodeRecordReads);
        }

        public ObjectStorageLimits Limits => inner.Limits;

        public Task<bool> ExistsAsync(string key, CancellationToken ct = default)
        {
            Count(key);
            return inner.ExistsAsync(key, ct);
        }

        public async Task<ObjectMetadata?> GetMetadataAsync(string key, CancellationToken ct = default)
        {
            Count(key);
            if (key.Contains("/node/", StringComparison.Ordinal) && BeforeNodeRecordMetadata is { } before)
                await before(Interlocked.Increment(ref _nodeRecordMetadataCalls));
            return await inner.GetMetadataAsync(key, ct);
        }

        public Task<byte[]?> GetBytesAsync(string key, CancellationToken ct = default)
        {
            Count(key, recordRead: true);
            return inner.GetBytesAsync(key, ct);
        }

        public Task PutBytesAsync(string key, ReadOnlyMemory<byte> data, PutOptions? options = null, CancellationToken ct = default)
        {
            Count(key);
            if (key.Contains("/node/", StringComparison.Ordinal)) Interlocked.Increment(ref _nodeWrites);
            return inner.PutBytesAsync(key, data, options, ct);
        }

        public Task<Stream?> OpenReadAsync(string key, CancellationToken ct = default)
        {
            Count(key, recordRead: true);
            return inner.OpenReadAsync(key, ct);
        }

        public Task PutStreamAsync(string key, Stream source, long? sizeHint = null, PutOptions? options = null, CancellationToken ct = default)
        {
            Count(key);
            return inner.PutStreamAsync(key, source, sizeHint, options, ct);
        }

        public Task<bool> DeleteAsync(string key, CancellationToken ct = default)
        {
            Count(key);
            return inner.DeleteAsync(key, ct);
        }

        public IAsyncEnumerable<string> ListKeysAsync(string? keyPrefix = null, CancellationToken ct = default)
            => inner.ListKeysAsync(keyPrefix, ct);
    }
}
