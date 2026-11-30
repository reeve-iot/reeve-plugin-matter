using System.Text.Json;
using AwesomeAssertions;
using Reeve.Adapters.Protocol;
using Reeve.Contracts.Devices.Canonical;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterObservationConsumerTests
{
    private const ulong NodeId = 0xA1;
    private static readonly Guid WorkloadInstance = Guid.Parse("11111111-2222-3333-4444-555555555555");
    private static readonly DateTimeOffset OwnerReceivedAt = new(2026, 9, 19, 12, 0, 0, TimeSpan.Zero);

    private static WorkloadInstanceRef Instance => new(WorkloadInstance, MatterPlugin.AdapterWorkloadId);

    private static string SubscribeEvent(ulong nodeId, ushort endpointId, uint clusterId, uint attribute, string valueJson) =>
        JsonSerializer.Serialize(
            new MatterClusterSubscribeEvent(
                CorrelationId: Guid.NewGuid(), SubscriptionId: 1, NodeId: nodeId, EndpointId: endpointId,
                ClusterId: clusterId, AttributeId: attribute, ValueJson: valueJson, Timestamp: OwnerReceivedAt),
            MatterAdapterSessionFrames.PayloadOptions);

    private static string KeepAlive(ulong nodeId) =>
        JsonSerializer.Serialize(
            new MatterSubscriptionKeepAliveEvent(
                CorrelationId: Guid.NewGuid(), SubscriptionId: 42, NodeId: nodeId, EndpointId: 1,
                ClusterId: MatterClusterMapper.ClusterOnOff, Timestamp: OwnerReceivedAt),
            MatterAdapterSessionFrames.PayloadOptions);

    private static string Established(ulong nodeId, ushort grantedSeconds) =>
        JsonSerializer.Serialize(
            new MatterSubscriptionEstablishedEvent(
                CorrelationId: Guid.NewGuid(), SubscriptionId: 7, NodeId: nodeId, EndpointId: 1,
                ClusterId: MatterClusterMapper.ClusterOnOff, GrantedMaxIntervalSeconds: grantedSeconds,
                Timestamp: OwnerReceivedAt),
            MatterAdapterSessionFrames.PayloadOptions);

    private static AdapterObservation Observation(string kind, string payloadJson, DateTimeOffset? receivedAt = null) =>
        new(Instance, SessionId: Guid.Empty, Sequence: 1, FrameKind: kind, PayloadJson: payloadJson,
            MessageId: "m1", ReceivedAtUtc: receivedAt ?? OwnerReceivedAt);


    private static string ThreadHeartbeat(DateTimeOffset timestamp, bool isOnline = false) =>
        "{\"isOnline\":" + (isOnline ? "true" : "false") + ",\"networkName\":\"home\",\"source\":\"none\",\"timestamp\":\"" + timestamp.ToString("O") + "\"}";

    [Fact]
    public async Task Observed_thread_status_refreshes_the_forget_flow_from_shared_storage()
    {
        const string dataset = "000300000F020801020304050607080510000102030405060708090A0B0C0D0E0F03044E657374";
        var harness = MatterStateHarness.CreateWithManualTime();
        var store = new MatterImportedThreadNetworkStore(harness.InstanceId, harness.Storage,
            harness.Host.DataProtector, NullLogger.Instance);
        await store.WriteAsync(new MatterImportedThreadNetwork(dataset, OwnerReceivedAt, "phone", null,
            "Nest", "0102030405060708"), CancellationToken.None);

        await harness.Plugin.ObserveAsync(Observation(MatterAdapterSessionFrames.DataKinds.ThreadStatus,
            ThreadHeartbeat(OwnerReceivedAt)), CancellationToken.None);

        harness.Plugin.InstanceActionFlows.Should().Contain(flow => flow.ActionId == "matter-forget-thread-network");
    }

    private static string EstablishedFrame(ushort seconds) => JsonSerializer.Serialize(
        new MatterSubscriptionEstablishedEvent(CorrelationId: Guid.NewGuid(), SubscriptionId: 7, NodeId: NodeId,
            EndpointId: 1, ClusterId: MatterClusterMapper.ClusterOnOff, GrantedMaxIntervalSeconds: seconds,
            Timestamp: OwnerReceivedAt), MatterAdapterSessionFrames.PayloadOptions);

    [Fact]
    public async Task A_route_only_change_in_the_thread_heartbeat_refreshes_the_checkpoint()
    {
        var owner = MatterStateHarness.CreateWithTime();
        await owner.Plugin.HandleAdapterDataFrameAsync(MatterAdapterSessionFrames.DataKinds.ClusterSubscribeEvent,
            SubscribeEvent(NodeId, 1, MatterClusterMapper.ClusterOnOff, 0, WireJson.Bool(true)));
        static string WithRoute(DateTimeOffset at, bool routed) => ThreadHeartbeat(at).TrimEnd('}')
            + ",\"routeDiagnostic\":{\"interfaces\":[],\"meshes\":[{\"extendedPanId\":\"0011223344556677\",\"prefix\":\"fd12::/64\","
            + "\"routed\":" + (routed ? "true" : "false") + ",\"reason\":\"r\"}]}}";
        await owner.Plugin.HandleAdapterDataFrameAsync(MatterAdapterSessionFrames.DataKinds.ThreadStatus, WithRoute(OwnerReceivedAt, false));
        var first = await owner.Plugin.CreateCheckpointAsync(Instance, CancellationToken.None);
        await owner.Plugin.HandleAdapterDataFrameAsync(MatterAdapterSessionFrames.DataKinds.ThreadStatus,
            WithRoute(OwnerReceivedAt.AddSeconds(30), true));
        (await owner.Plugin.CreateCheckpointAsync(Instance, CancellationToken.None)).Should().NotBeSameAs(first);
    }

    [Fact]
    public async Task Identical_thread_heartbeat_with_new_timestamp_reuses_checkpoint()
    {
        var owner = MatterStateHarness.CreateWithTime();
        await owner.Plugin.HandleAdapterDataFrameAsync(MatterAdapterSessionFrames.DataKinds.ClusterSubscribeEvent,
            SubscribeEvent(NodeId, 1, MatterClusterMapper.ClusterOnOff, 0, WireJson.Bool(true)));
        await owner.Plugin.HandleAdapterDataFrameAsync(MatterAdapterSessionFrames.DataKinds.ThreadStatus, ThreadHeartbeat(OwnerReceivedAt));
        var first = await owner.Plugin.CreateCheckpointAsync(Instance, CancellationToken.None);
        await owner.Plugin.HandleAdapterDataFrameAsync(MatterAdapterSessionFrames.DataKinds.ThreadStatus,
            ThreadHeartbeat(OwnerReceivedAt.AddSeconds(30)));
        (await owner.Plugin.CreateCheckpointAsync(Instance, CancellationToken.None)).Should().BeSameAs(first);
    }

    [Fact]
    public async Task Identical_observed_thread_heartbeat_with_new_timestamp_reuses_checkpoint()
    {
        var owner = MatterStateHarness.CreateWithTime();
        await owner.Plugin.HandleAdapterDataFrameAsync(MatterAdapterSessionFrames.DataKinds.ClusterSubscribeEvent,
            SubscribeEvent(NodeId, 1, MatterClusterMapper.ClusterOnOff, 0, WireJson.Bool(true)));
        AdapterObservation Obs(DateTimeOffset at) => new(Instance, SessionId: Guid.Empty, Sequence: 1,
            FrameKind: MatterAdapterSessionFrames.DataKinds.ThreadStatus, PayloadJson: ThreadHeartbeat(at),
            MessageId: "m1", ReceivedAtUtc: at);
        await owner.Plugin.ObserveAsync(Obs(OwnerReceivedAt), CancellationToken.None);
        var first = await owner.Plugin.CreateCheckpointAsync(Instance, CancellationToken.None);
        await owner.Plugin.ObserveAsync(Obs(OwnerReceivedAt.AddSeconds(30)), CancellationToken.None);
        (await owner.Plugin.CreateCheckpointAsync(Instance, CancellationToken.None)).Should().BeSameAs(first);
    }

    [Fact]
    public async Task Repeated_identical_subscription_established_reuses_checkpoint()
    {
        var owner = MatterStateHarness.CreateWithTime();
        await owner.Plugin.HandleAdapterDataFrameAsync(MatterAdapterSessionFrames.DataKinds.ClusterSubscribeEvent,
            SubscribeEvent(NodeId, 1, MatterClusterMapper.ClusterOnOff, 0, WireJson.Bool(true)));
        await owner.Plugin.HandleAdapterDataFrameAsync(MatterAdapterSessionFrames.DataKinds.SubscriptionEstablished, EstablishedFrame(120));
        var first = await owner.Plugin.CreateCheckpointAsync(Instance, CancellationToken.None);
        await owner.Plugin.HandleAdapterDataFrameAsync(MatterAdapterSessionFrames.DataKinds.SubscriptionEstablished, EstablishedFrame(120));
        (await owner.Plugin.CreateCheckpointAsync(Instance, CancellationToken.None)).Should().BeSameAs(first);
    }

    [Fact]
    public void The_frames_carrying_fabric_secrets_are_never_offered_for_replication()
    {
        var observed = MatterStateHarness.Create().Plugin.ObservedDataKinds;

        observed.Should().NotContain(MatterAdapterSessionFrames.DataKinds.KvRequest);
        observed.Should().NotContain(MatterAdapterSessionFrames.DataKinds.CameraSignal);
    }

    [Fact]
    public void Matter_replicates_no_well_known_telemetry()
    {
        MatterStateHarness.Create().Plugin.ObservedTelemetry.Should().Be(ObservedTelemetry.None);
    }

    [Fact]
    public async Task A_replica_folds_an_attribute_report_into_the_same_state_as_the_owner()
    {
        var owner = MatterStateHarness.CreateWithTime();
        var replica = MatterStateHarness.CreateWithTime();
        var payload = SubscribeEvent(NodeId, 1, MatterClusterMapper.ClusterOnOff, 0, WireJson.Bool(true));

        await owner.Plugin.HandleAdapterDataFrameAsync(
            MatterAdapterSessionFrames.DataKinds.ClusterSubscribeEvent, payload);
        await replica.Plugin.ObserveAsync(
            Observation(MatterAdapterSessionFrames.DataKinds.ClusterSubscribeEvent, payload), CancellationToken.None);

        (await CheckpointJsonAsync(replica)).Should().Be(await CheckpointJsonAsync(owner));
    }

    [Fact]
    public async Task Checkpoint_reuses_unchanged_output_and_renders_only_a_changed_cluster()
    {
        var owner = MatterStateHarness.CreateWithTime();
        await owner.Plugin.HandleAdapterDataFrameAsync(
            MatterAdapterSessionFrames.DataKinds.ClusterSubscribeEvent,
            SubscribeEvent(NodeId, 1, MatterClusterMapper.ClusterOnOff, 0, WireJson.Bool(true)));

        var first = await owner.Plugin.CreateCheckpointAsync(Instance, CancellationToken.None);
        var unchanged = await owner.Plugin.CreateCheckpointAsync(Instance, CancellationToken.None);

        unchanged.Should().BeSameAs(first);

        await owner.Plugin.HandleAdapterDataFrameAsync(
            MatterAdapterSessionFrames.DataKinds.ClusterSubscribeEvent,
            SubscribeEvent(NodeId, 1, MatterClusterMapper.ClusterOnOff, 0, WireJson.Bool(false)));
        var changed = await owner.Plugin.CreateCheckpointAsync(Instance, CancellationToken.None);

        changed.Should().NotBeSameAs(first);
        changed!.Json.Should().NotBe(first!.Json);
    }

    [Fact]
    public async Task Checkpoint_bytes_round_trip_through_the_reference_state_type()
    {
        var owner = MatterStateHarness.CreateWithTime();
        await owner.Plugin.HandleAdapterDataFrameAsync(
            MatterAdapterSessionFrames.DataKinds.ClusterSubscribeEvent,
            SubscribeEvent(NodeId, 1, MatterClusterMapper.ClusterOnOff, 0, WireJson.Bool(true)));
        var checkpoint = (await owner.Plugin.CreateCheckpointAsync(Instance, CancellationToken.None))!;

        var referenceState = JsonSerializer.Deserialize<ReferenceCheckpointState>(checkpoint.Json,
            WireJson.ReflectionPayloadOptions)!;
        var referenceOutput = JsonSerializer.Serialize(referenceState, WireJson.ReflectionPayloadOptions);

        Assert.Equal(checkpoint.Json, referenceOutput);
    }

    private sealed record ReferenceCheckpointState
    {
        public required int SchemaVersion { get; init; }
        public required SortedDictionary<string, SortedDictionary<string, string>> Clusters { get; init; }
        public required SortedDictionary<string, string[]> BatteryTargets { get; init; }
        public required SortedDictionary<string, string> VendorTargets { get; init; }
        public required SortedDictionary<string, string> FriendlyNames { get; init; }
        public required SortedDictionary<string, uint> DeviceTypes { get; init; }
        public required SortedDictionary<string, uint> SwitchFeatures { get; init; }
        public required SortedDictionary<string, ushort[]> ButtonOrdinals { get; init; }
        public required SortedDictionary<string, int> GrantedIntervalSeconds { get; init; }
        public required SortedDictionary<string, ulong> SwitchEventNumbers { get; init; }
        public string[]? FoldedAggregates { get; init; }
        public string? AdapterProcessId { get; init; }
        public MatterThreadStatusEvent? ThreadStatus { get; init; }
        public bool IsEmpty => Clusters.Count == 0 && BatteryTargets.Count == 0 && VendorTargets.Count == 0
            && FriendlyNames.Count == 0 && DeviceTypes.Count == 0 && SwitchFeatures.Count == 0
            && ButtonOrdinals.Count == 0 && GrantedIntervalSeconds.Count == 0 && SwitchEventNumbers.Count == 0
            && FoldedAggregates is null && AdapterProcessId is null && ThreadStatus is null;
    }

    [Fact]
    public async Task An_auxiliary_checkpoint_change_invalidates_the_unchanged_cluster_fast_path()
    {
        var owner = MatterStateHarness.CreateWithTime();
        await owner.Plugin.HandleAdapterDataFrameAsync(
            MatterAdapterSessionFrames.DataKinds.ClusterSubscribeEvent,
            SubscribeEvent(NodeId, 1, MatterClusterMapper.ClusterOnOff, 0, WireJson.Bool(true)));
        var before = await owner.Plugin.CreateCheckpointAsync(Instance, CancellationToken.None);

        await owner.Plugin.HandleAdapterDataFrameAsync(
            MatterAdapterSessionFrames.DataKinds.SubscriptionEstablished, Established(NodeId, 120));
        var after = await owner.Plugin.CreateCheckpointAsync(Instance, CancellationToken.None);

        after.Should().NotBeSameAs(before);
        using var document = JsonDocument.Parse(after!.Json);
        document.RootElement.GetProperty("grantedIntervalSeconds").GetProperty(NodeId.ToString())
            .GetInt32().Should().Be(120);
    }

    private static CheckpointMap<ulong, IReadOnlyList<ushort>> ButtonOrdinals(MatterPlugin plugin) =>
        (CheckpointMap<ulong, IReadOnlyList<ushort>>)typeof(MatterPlugin)
            .GetField("_buttonEndpointOrdinals", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .GetValue(plugin)!;

    private static CheckpointMap<ulong, TimeSpan> GrantedIntervals(MatterPlugin plugin) =>
        (CheckpointMap<ulong, TimeSpan>)typeof(MatterPlugin)
            .GetField("_nodeGrantedMaxInterval", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .GetValue(plugin)!;

    private static async Task<MatterStateHarness> OwnerWithOneDeviceAsync()
    {
        var owner = MatterStateHarness.CreateWithTime();
        await owner.Plugin.HandleAdapterDataFrameAsync(MatterAdapterSessionFrames.DataKinds.ClusterSubscribeEvent,
            SubscribeEvent(NodeId, 1, MatterClusterMapper.ClusterOnOff, 0, WireJson.Bool(true)));
        return owner;
    }

    private static async Task<(AdapterObservationCheckpoint? Checkpoint, JsonDocument Document)> CheckpointAsync(
        MatterStateHarness owner)
    {
        var checkpoint = await owner.Plugin.CreateCheckpointAsync(Instance, CancellationToken.None);
        return (checkpoint, JsonDocument.Parse(checkpoint!.Json));
    }

    [Fact]
    public async Task A_removed_map_entry_is_gone_from_the_next_checkpoint()
    {
        var owner = await OwnerWithOneDeviceAsync();
        await owner.Plugin.HandleAdapterDataFrameAsync(MatterAdapterSessionFrames.DataKinds.SubscriptionEstablished, Established(NodeId, 120));
        var (before, _) = await CheckpointAsync(owner);

        GrantedIntervals(owner.Plugin).TryRemove(NodeId, out _).Should().BeTrue();

        var (after, document) = await CheckpointAsync(owner);
        after.Should().NotBeSameAs(before);
        document.RootElement.GetProperty("grantedIntervalSeconds").TryGetProperty(NodeId.ToString(), out _)
            .Should().BeFalse();
    }

    [Fact]
    public async Task An_updated_map_entry_reaches_the_next_checkpoint()
    {
        var owner = await OwnerWithOneDeviceAsync();
        var buttons = ButtonOrdinals(owner.Plugin);
        buttons[NodeId] = new ushort[] { 2 };
        var (before, _) = await CheckpointAsync(owner);

        buttons.AddOrUpdate(NodeId, new ushort[] { 9 }, static (_, _) => new ushort[] { 2, 3 });

        var (after, document) = await CheckpointAsync(owner);
        after.Should().NotBeSameAs(before);
        document.RootElement.GetProperty("buttonOrdinals").GetProperty(NodeId.ToString()).EnumerateArray()
            .Select(e => e.GetInt32()).Should().Equal(2, 3);
    }

    [Fact]
    public async Task An_entry_added_to_a_map_by_get_or_add_reaches_the_next_checkpoint()
    {
        var owner = await OwnerWithOneDeviceAsync();
        var (before, _) = await CheckpointAsync(owner);

        ButtonOrdinals(owner.Plugin).GetOrAdd(NodeId, new ushort[] { 4 });

        var (after, document) = await CheckpointAsync(owner);
        after.Should().NotBeSameAs(before);
        document.RootElement.GetProperty("buttonOrdinals").GetProperty(NodeId.ToString()).EnumerateArray()
            .Select(e => e.GetInt32()).Should().Equal(4);
    }

    [Fact]
    public async Task A_thread_status_that_changed_reaches_the_next_checkpoint()
    {
        var owner = await OwnerWithOneDeviceAsync();
        await owner.Plugin.HandleAdapterDataFrameAsync(MatterAdapterSessionFrames.DataKinds.ThreadStatus, ThreadHeartbeat(OwnerReceivedAt));
        var (before, _) = await CheckpointAsync(owner);

        await owner.Plugin.HandleAdapterDataFrameAsync(MatterAdapterSessionFrames.DataKinds.ThreadStatus,
            ThreadHeartbeat(OwnerReceivedAt.AddSeconds(30), isOnline: true));

        var (after, document) = await CheckpointAsync(owner);
        after.Should().NotBeSameAs(before);
        document.RootElement.GetProperty("threadStatus").GetProperty("isOnline").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task A_newly_announced_adapter_process_reaches_the_next_checkpoint()
    {
        var owner = await OwnerWithOneDeviceAsync();
        AdapterObservation Started(string processId) => Observation(MatterAdapterSessionFrames.DataKinds.AdapterStarted,
            JsonSerializer.Serialize(new MatterAdapterStartedEvent(processId, null, OwnerReceivedAt),
                MatterAdapterSessionFrames.PayloadOptions));
        await owner.Plugin.ObserveAsync(Started("process-1"), CancellationToken.None);
        var (before, _) = await CheckpointAsync(owner);

        await owner.Plugin.ObserveAsync(Started("process-2"), CancellationToken.None);

        var (after, document) = await CheckpointAsync(owner);
        after.Should().NotBeSameAs(before);
        document.RootElement.GetProperty("adapterProcessId").GetString().Should().Be("process-2");
    }

    [Fact]
    public async Task Large_unchanged_checkpoint_reuses_its_string_without_large_managed_allocations()
    {
        var owner = MatterStateHarness.CreateWithTime();
        owner.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff,
            "{\"0\":\"" + new string('x', 100_000) + "\"}");
        await owner.Plugin.RefreshNodeStateAsync(owner.MakeNode(NodeId), CancellationToken.None);
        var first = (await owner.Plugin.CreateCheckpointAsync(Instance, CancellationToken.None))!;
        first.Json.Length.Should().BeGreaterThan(85_000);

        var before = GC.GetAllocatedBytesForCurrentThread();
        var unchanged = await owner.Plugin.CreateCheckpointAsync(Instance, CancellationToken.None);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        unchanged.Should().BeSameAs(first);
        allocated.Should().BeLessThan(85_000L,
            "the required checkpoint string already exists and counter equality should bypass serialization");
    }

    [Fact]
    public async Task A_report_answered_by_a_re_walk_or_an_availability_event_folds_into_no_state()
    {
        var owner = MatterStateHarness.CreateWithTime();
        var onOff = SubscribeEvent(NodeId, 1, MatterClusterMapper.ClusterOnOff, 0, WireJson.Bool(true));
        await owner.Plugin.HandleAdapterDataFrameAsync(
            MatterAdapterSessionFrames.DataKinds.ClusterSubscribeEvent, onOff);
        var beforeTheSkippedOnes = await CheckpointJsonAsync(owner);

        foreach (var payload in new[]
                 {
                     SubscribeEvent(NodeId, 1, MatterClusterMapper.ClusterBridgedDeviceBasicInformation, 17u, WireJson.Bool(true)),
                     SubscribeEvent(NodeId, 0, MatterClusterMapper.ClusterDescriptor, 3u, "[1,2]"),
                     SubscribeEvent(NodeId, 1, MatterClusterMapper.ClusterDescriptor, 1u, "[6]"),
                 })
        {
            await owner.Plugin.HandleAdapterDataFrameAsync(
                MatterAdapterSessionFrames.DataKinds.ClusterSubscribeEvent, payload);
        }

        (await CheckpointJsonAsync(owner)).Should().Be(beforeTheSkippedOnes);
    }

    [Fact]
    public async Task A_replica_emits_no_device_event_for_a_report_the_owner_emitted()
    {
        var owner = MatterStateHarness.CreateWithTime();
        var replica = MatterStateHarness.CreateWithTime();
        var payload = SubscribeEvent(NodeId, 1, MatterClusterMapper.ClusterOnOff, 0, WireJson.Bool(true));

        await owner.Plugin.HandleAdapterDataFrameAsync(
            MatterAdapterSessionFrames.DataKinds.ClusterSubscribeEvent, payload);
        await replica.Plugin.ObserveAsync(
            Observation(MatterAdapterSessionFrames.DataKinds.ClusterSubscribeEvent, payload), CancellationToken.None);

        owner.Sink.TypedStates.Should().NotBeEmpty("the owner is the replica that acts");
        replica.Sink.TypedStates.Should().BeEmpty();
        replica.Sink.RawStates.Should().BeEmpty();
        replica.Sink.AvailabilityChanges.Should().BeEmpty();
        replica.Sink.Discovered.Should().BeEmpty();
    }

    [Fact]
    public async Task A_replica_stamps_freshness_from_the_owners_receive_time_not_its_own_clock()
    {
        var replica = MatterStateHarness.CreateWithTime();
        var time = replica.Time!;
        replica.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");
        var node = replica.MakeNode(NodeId);
        await replica.Plugin.RefreshNodeStateAsync(node, CancellationToken.None);
        var readsAfterSeed = replica.Adapter.ReadRequests.Count;

        await replica.Plugin.ObserveAsync(
            Observation(MatterAdapterSessionFrames.DataKinds.SubscriptionKeepAlive, KeepAlive(NodeId),
                receivedAt: time.GetUtcNow() - TimeSpan.FromMinutes(20)),
            CancellationToken.None);

        await replica.Plugin.RefreshNodeStateAsync(node, CancellationToken.None, skipIfFresh: true);

        replica.Adapter.ReadRequests.Count.Should().BeGreaterThan(readsAfterSeed,
            "the keep-alive proves the subscription was alive twenty minutes ago, which is not proof that it "
            + "is alive now");
    }

    [Fact]
    public async Task A_granted_interval_a_replica_observed_survives_into_its_checkpoint()
    {
        var owner = MatterStateHarness.CreateWithTime();
        var replica = MatterStateHarness.CreateWithTime();
        var payload = Established(NodeId, grantedSeconds: 120);

        await owner.Plugin.HandleAdapterDataFrameAsync(
            MatterAdapterSessionFrames.DataKinds.SubscriptionEstablished, payload);
        await replica.Plugin.ObserveAsync(
            Observation(MatterAdapterSessionFrames.DataKinds.SubscriptionEstablished, payload), CancellationToken.None);

        (await CheckpointJsonAsync(replica)).Should().Be(await CheckpointJsonAsync(owner));
    }

    [Fact]
    public async Task A_restored_checkpoint_reproduces_the_state_it_was_taken_from()
    {
        var owner = MatterStateHarness.CreateWithTime();
        owner.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");
        await owner.Plugin.RefreshNodeStateAsync(owner.MakeNode(NodeId), CancellationToken.None);
        var checkpoint = await owner.Plugin.CreateCheckpointAsync(Instance, CancellationToken.None);
        checkpoint.Should().NotBeNull();

        var joining = MatterStateHarness.CreateWithTime();
        await joining.Plugin.RestoreCheckpointAsync(Instance, checkpoint!.Json, CancellationToken.None);

        (await CheckpointJsonAsync(joining)).Should().Be(checkpoint.Json);
    }

    [Fact]
    public async Task A_restore_causes_no_device_event()
    {
        var owner = MatterStateHarness.CreateWithTime();
        owner.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");
        await owner.Plugin.RefreshNodeStateAsync(owner.MakeNode(NodeId), CancellationToken.None);
        var checkpoint = await owner.Plugin.CreateCheckpointAsync(Instance, CancellationToken.None);

        var joining = MatterStateHarness.CreateWithTime();
        await joining.Plugin.RestoreCheckpointAsync(Instance, checkpoint!.Json, CancellationToken.None);

        joining.Sink.TypedStates.Should().BeEmpty();
        joining.Sink.Discovered.Should().BeEmpty();
        joining.Sink.RawStates.Should().BeEmpty();
    }

    [Fact]
    public async Task A_gap_makes_this_replicas_view_incomplete_until_it_is_whole_again()
    {
        var replica = MatterStateHarness.CreateWithTime();
        replica.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");
        await replica.Plugin.RefreshNodeStateAsync(replica.MakeNode(NodeId), CancellationToken.None);
        (await replica.Plugin.CreateCheckpointAsync(Instance, CancellationToken.None))!.Complete.Should().BeTrue();

        await replica.Plugin.OnObservationGapAsync(
            new AdapterObservationGap(Instance, ObservationGapReason.TrimmedPast), CancellationToken.None);

        (await replica.Plugin.CreateCheckpointAsync(Instance, CancellationToken.None))!.Complete.Should().BeFalse();
    }

    [Fact]
    public async Task A_restore_closes_the_gap_the_replica_was_carrying()
    {
        var owner = MatterStateHarness.CreateWithTime();
        owner.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");
        await owner.Plugin.RefreshNodeStateAsync(owner.MakeNode(NodeId), CancellationToken.None);
        var checkpoint = await owner.Plugin.CreateCheckpointAsync(Instance, CancellationToken.None);

        var replica = MatterStateHarness.CreateWithTime();
        await replica.Plugin.OnObservationGapAsync(
            new AdapterObservationGap(Instance, ObservationGapReason.ColdStart), CancellationToken.None);
        await replica.Plugin.RestoreCheckpointAsync(Instance, checkpoint!.Json, CancellationToken.None);

        (await replica.Plugin.CreateCheckpointAsync(Instance, CancellationToken.None))!.Complete.Should().BeTrue();
    }

    [Fact]
    public async Task An_observed_Thread_status_without_a_source_is_refused()
    {
        var replica = MatterStateHarness.CreateWithTime();

        var observe = async () => await replica.Plugin.ObserveAsync(
            Observation(MatterAdapterSessionFrames.DataKinds.ThreadStatus, "{\"isOnline\":false}"),
            CancellationToken.None);

        await observe.Should().ThrowAsync<MatterObservationNotApplicableException>();
        replica.Plugin.LastThreadStatus.Should().BeNull();
    }

    [Fact]
    public async Task An_observer_that_cannot_parse_a_frame_reports_the_gap_rather_than_swallowing_it()
    {
        var replica = MatterStateHarness.CreateWithTime();

        var observe = async () => await replica.Plugin.ObserveAsync(
            Observation(MatterAdapterSessionFrames.DataKinds.ClusterSubscribeEvent, "{not json"),
            CancellationToken.None);

        await observe.Should().ThrowAsync<MatterObservationNotApplicableException>();
    }

    [Fact]
    public async Task A_command_on_a_non_owner_translates_from_the_replicated_state_without_reading()
    {
        var replica = await CaughtUpReplicaAsync(
            new ObservationFreshness(ObservationAvailability.Replicated, Complete: true, BehindOwner: TimeSpan.Zero, OwnerPaused: false));
        var readsBeforeTheCommand = replica.Adapter.ReadRequests.Count;

        var state = await MatterPluginTestSeam.StateForCommandAsync(replica.Plugin, $"{NodeId}:1", NodeId, 1, Halt);

        replica.Adapter.ReadRequests.Count.Should().Be(readsBeforeTheCommand,
            "this replica applied everything the owner assigned, so its own accumulator is what the owner would "
            + "have translated against");
        state.Should().ContainKey(MatterClusterMapper.ClusterRvcRunMode);
    }

    [Fact]
    public async Task A_command_on_a_replica_whose_view_lost_a_frame_reads_what_it_translates_against()
    {
        var replica = await CaughtUpReplicaAsync(
            new ObservationFreshness(ObservationAvailability.Replicated, Complete: false, BehindOwner: TimeSpan.Zero, OwnerPaused: false));
        var readsBeforeTheCommand = replica.Adapter.ReadRequests.Count;

        await MatterPluginTestSeam.StateForCommandAsync(replica.Plugin, $"{NodeId}:1", NodeId, 1, Halt);

        replica.Adapter.ReadRequests.Count.Should().BeGreaterThan(readsBeforeTheCommand);
    }

    [Fact]
    public void Every_private_frame_kind_is_either_replicated_or_deliberately_withheld()
    {
        var withheld = new[]
        {
            MatterAdapterSessionFrames.DataKinds.KvRequest,
            MatterAdapterSessionFrames.DataKinds.CameraSignal,
            MatterAdapterSessionFrames.DataKinds.AdapterHealth,
            MatterAdapterSessionFrames.DataKinds.BleProxyLinkStatus,
        };

        var known = typeof(MatterAdapterSessionFrames.DataKinds)
            .GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!)
            .ToArray();

        known.Should().NotBeEmpty();
        var observed = MatterStateHarness.Create().Plugin.ObservedDataKinds;
        known.Except(observed).Except(withheld).Should().BeEmpty(
            "a new adapter frame kind has to be replicated or withheld on purpose, not by omission");
    }

    [Fact]
    public async Task A_checkpoint_from_a_schema_this_version_does_not_know_is_refused()
    {
        var replica = MatterStateHarness.CreateWithTime();

        var restore = async () => await replica.Plugin.RestoreCheckpointAsync(
            Instance, """{"schemaVersion":99,"clusters":{}}""", CancellationToken.None);

        await restore.Should().ThrowAsync<MatterObservationNotApplicableException>();
    }

    [Fact]
    public async Task A_checkpoint_carries_no_reachability_report()
    {
        var owner = MatterStateHarness.CreateWithTime();
        await owner.Plugin.ObserveAsync(
            Observation(MatterAdapterSessionFrames.DataKinds.SubscriptionEstablished, Established(NodeId, 120)),
            CancellationToken.None);
        await owner.Plugin.ObserveAsync(
            Observation(MatterAdapterSessionFrames.DataKinds.NodeReachability, Reachability(NodeId)),
            CancellationToken.None);

        var checkpoint = await owner.Plugin.CreateCheckpointAsync(Instance, CancellationToken.None);

        checkpoint!.Json.Should().NotContain("reachab", "a receive-time fact cannot be handed to another replica");
    }

    [Fact]
    public async Task The_next_state_sweep_starts_the_re_interview_a_gap_needs()
    {
        var owner = await OwnerCarryingAGapAsync();

        await owner.Plugin.PollOnceAsync(CancellationToken.None);

        (await owner.Plugin.CreateCheckpointAsync(Instance, CancellationToken.None))!.Complete.Should().BeTrue();
    }

    [Fact]
    public async Task A_re_interview_over_no_stored_nodes_closes_nothing()
    {
        var owner = MatterStateHarness.CreateWithTime();
        await owner.Plugin.ObserveAsync(
            Observation(MatterAdapterSessionFrames.DataKinds.SubscriptionEstablished, Established(NodeId, 120)),
            CancellationToken.None);
        await owner.Plugin.OnObservationGapAsync(
            new AdapterObservationGap(Instance, ObservationGapReason.OwnerIncomplete), CancellationToken.None);

        await owner.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);

        (await owner.Plugin.CreateCheckpointAsync(Instance, CancellationToken.None))!.Complete.Should().BeFalse();
    }

    [Fact]
    public async Task A_recovering_re_interview_reads_a_node_whose_accumulator_looks_warm()
    {
        var owner = MatterStateHarness.CreateWithTime();
        owner.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");
        await owner.Plugin.ObserveAsync(
            Observation(MatterAdapterSessionFrames.DataKinds.ClusterSubscribeEvent,
                SubscribeEvent(NodeId, 1, MatterClusterMapper.ClusterOnOff, 0, WireJson.Bool(true))),
            CancellationToken.None);
        await owner.Plugin.FabricStore.SaveNodeAsync(
            owner.MakeNode(NodeId) with
            {
                UniqueId = "u-a1",
                Endpoints = [1],
                EndpointInterviews = [new StoredEndpointInterview(1, [0x0100], [MatterClusterMapper.ClusterOnOff])],
            },
            CancellationToken.None);
        await owner.Plugin.OnObservationGapAsync(
            new AdapterObservationGap(Instance, ObservationGapReason.OwnerIncomplete), CancellationToken.None);
        var readsBefore = owner.Adapter.ReadRequests.Count;

        await owner.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);

        owner.Adapter.ReadRequests.Count.Should().BeGreaterThan(readsBefore);
    }

    [Fact]
    public async Task A_full_re_interview_closes_the_gap_the_owner_was_left_holding()
    {
        var owner = await OwnerCarryingAGapAsync();

        await owner.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);

        (await owner.Plugin.CreateCheckpointAsync(Instance, CancellationToken.None))!.Complete.Should().BeTrue();
    }

    [Fact]
    public async Task A_re_interview_that_did_not_settle_every_node_closes_nothing()
    {
        var owner = await OwnerCarryingAGapAsync();
        owner.Adapter.NoSessionAfterReads = 0;

        await owner.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);

        (await owner.Plugin.CreateCheckpointAsync(Instance, CancellationToken.None))!.Complete.Should().BeFalse();
    }

    [Fact]
    public async Task An_owner_told_its_own_view_is_holed_reads_before_it_commands()
    {
        var owner = MatterStateHarness.CreateWithTime();
        owner.Adapter.Ownership = WorkloadSessionOwnership.Local;
        owner.Adapter.SetCluster(MatterClusterMapper.ClusterRvcRunMode, $$"""{"0":{{RunModeList}},"1":0}""");

        foreach (var (attribute, valueJson) in new (uint, string)[] { (0u, RunModeList), (1u, "0") })
        {
            await owner.Plugin.ObserveAsync(
                Observation(MatterAdapterSessionFrames.DataKinds.ClusterSubscribeEvent,
                    SubscribeEvent(NodeId, 1, MatterClusterMapper.ClusterRvcRunMode, attribute, valueJson)),
                CancellationToken.None);
        }

        await owner.Plugin.OnObservationGapAsync(
            new AdapterObservationGap(Instance, ObservationGapReason.OwnerIncomplete), CancellationToken.None);
        var readsBefore = owner.Adapter.ReadRequests.Count;

        await MatterPluginTestSeam.StateForCommandAsync(owner.Plugin, $"{NodeId}:1", NodeId, 1, Halt);

        owner.Adapter.ReadRequests.Count.Should().BeGreaterThan(readsBefore);
    }

    [Fact]
    public async Task This_replicas_own_flag_outranks_a_host_that_still_says_complete()
    {
        var view = new CountingObservationView(new ObservationFreshness(
            ObservationAvailability.Replicated, Complete: true, BehindOwner: TimeSpan.Zero, OwnerPaused: false));
        var replica = await CaughtUpReplicaAsync(view);
        await replica.Plugin.OnObservationGapAsync(
            new AdapterObservationGap(Instance, ObservationGapReason.TrimmedPast), CancellationToken.None);
        var asksBefore = view.CatchUpCalls;
        var readsBefore = replica.Adapter.ReadRequests.Count;

        await MatterPluginTestSeam.StateForCommandAsync(replica.Plugin, $"{NodeId}:1", NodeId, 1, Halt);

        view.CatchUpCalls.Should().Be(asksBefore);
        replica.Adapter.ReadRequests.Count.Should().BeGreaterThan(readsBefore);
    }

    [Fact]
    public async Task A_gap_after_a_restore_takes_the_vouch_straight_back()
    {
        var owner = MatterStateHarness.CreateWithTime();
        await owner.Plugin.ObserveAsync(
            Observation(MatterAdapterSessionFrames.DataKinds.SubscriptionEstablished, Established(NodeId, 120)),
            CancellationToken.None);
        var checkpoint = await owner.Plugin.CreateCheckpointAsync(Instance, CancellationToken.None);

        var joining = MatterStateHarness.CreateWithTime();
        await joining.Plugin.OnObservationGapAsync(
            new AdapterObservationGap(Instance, ObservationGapReason.ColdStart), CancellationToken.None);
        await joining.Plugin.RestoreCheckpointAsync(Instance, checkpoint!.Json, CancellationToken.None);
        await joining.Plugin.OnObservationGapAsync(
            new AdapterObservationGap(Instance, ObservationGapReason.TrimmedPast), CancellationToken.None);

        (await joining.Plugin.CreateCheckpointAsync(Instance, CancellationToken.None))!.Complete.Should().BeFalse();
    }

    [Fact]
    public async Task A_gap_reaches_a_command_that_would_otherwise_reuse_the_cached_answer()
    {
        var replica = await CaughtUpReplicaAsync(new ObservationFreshness(
            ObservationAvailability.Replicated, Complete: true, BehindOwner: TimeSpan.Zero, OwnerPaused: false));
        await MatterPluginTestSeam.StateForCommandAsync(replica.Plugin, $"{NodeId}:1", NodeId, 1, Halt);
        replica.Host.WithObservationView(new ObservationFreshness(
            ObservationAvailability.Replicated, Complete: false, BehindOwner: TimeSpan.Zero, OwnerPaused: false));
        await replica.Plugin.OnObservationGapAsync(
            new AdapterObservationGap(Instance, ObservationGapReason.TrimmedPast), CancellationToken.None);
        var readsBeforeTheCommand = replica.Adapter.ReadRequests.Count;

        await MatterPluginTestSeam.StateForCommandAsync(replica.Plugin, $"{NodeId}:1", NodeId, 1, Halt);

        replica.Adapter.ReadRequests.Count.Should().BeGreaterThan(readsBeforeTheCommand);
    }

    [Fact]
    public async Task A_manufacturer_clusters_value_survives_the_checkpoint()
    {
        const uint vendorCluster = (0x1349u << 16) | 0xFC01u;
        var owner = MatterStateHarness.CreateWithTime();
        await owner.Plugin.ObserveAsync(
            Observation(MatterAdapterSessionFrames.DataKinds.ClusterSubscribeEvent,
                SubscribeEvent(NodeId, 1, vendorCluster, 0, WireJson.Bool(true))),
            CancellationToken.None);

        var checkpoint = await owner.Plugin.CreateCheckpointAsync(Instance, CancellationToken.None);

        JsonDocument.Parse(checkpoint!.Json).RootElement.GetProperty("clusters")
            .GetProperty($"{NodeId}:1")
            .GetProperty(vendorCluster.ToString(System.Globalization.CultureInfo.InvariantCulture))
            .GetString().Should().Contain("true");
    }

    [Theory]
    [InlineData(MatterClusterMapper.ClusterAccessControl)]
    [InlineData(MatterClusterMapper.ClusterOperationalCredentials)]
    public async Task Access_control_and_operational_credentials_never_leave_the_process(uint clusterId)
    {
        var owner = MatterStateHarness.CreateWithTime();
        MatterPluginTestSeam.SeedAccumulatorCluster(owner.Plugin, $"{NodeId}:1", clusterId, "{\"0\":[{\"1\":5}]}");
        MatterPluginTestSeam.SeedAccumulatorCluster(
            owner.Plugin, $"{NodeId}:1", MatterClusterMapper.ClusterOnOff, "{\"0\":true}");

        var checkpoint = await owner.Plugin.CreateCheckpointAsync(Instance, CancellationToken.None);

        var device = JsonDocument.Parse(checkpoint!.Json).RootElement
            .GetProperty("clusters").GetProperty($"{NodeId}:1");
        device.TryGetProperty(
            MatterClusterMapper.ClusterOnOff.ToString(System.Globalization.CultureInfo.InvariantCulture), out _)
            .Should().BeTrue("the filter must be a filter and not an empty checkpoint");
        device.TryGetProperty(
            clusterId.ToString(System.Globalization.CultureInfo.InvariantCulture), out _)
            .Should().BeFalse("nothing of it is on the allowlist, so it has no business in a shared store");
    }

    [Fact]
    public async Task A_value_the_writer_refuses_costs_its_own_cluster_and_no_more()
    {
        var owner = MatterStateHarness.CreateWithTime();
        MatterPluginTestSeam.SeedAccumulatorCluster(
            owner.Plugin, $"{NodeId}:1", MatterClusterMapper.ClusterOnOff, "{\"0\":true}");
        MatterPluginTestSeam.SeedAccumulatorCluster(
            owner.Plugin, $"{NodeId}:1", MatterClusterMapper.ClusterThermostat, "{\"65532\":\"\\ud800\"}");

        var checkpoint = await owner.Plugin.CreateCheckpointAsync(Instance, CancellationToken.None);

        var clusters = JsonDocument.Parse(checkpoint!.Json).RootElement
            .GetProperty("clusters").GetProperty($"{NodeId}:1");
        clusters.TryGetProperty(
            MatterClusterMapper.ClusterOnOff.ToString(System.Globalization.CultureInfo.InvariantCulture), out _)
            .Should().BeTrue("one unrenderable value must not cost the device its other clusters");
        clusters.TryGetProperty(
            MatterClusterMapper.ClusterThermostat.ToString(System.Globalization.CultureInfo.InvariantCulture), out _)
            .Should().BeFalse();
    }

    [Fact]
    public async Task A_checkpoint_body_this_version_cannot_read_leaves_the_view_incomplete()
    {
        var replica = MatterStateHarness.CreateWithTime();
        await replica.Plugin.ObserveAsync(
            Observation(MatterAdapterSessionFrames.DataKinds.SubscriptionEstablished, Established(NodeId, 120)),
            CancellationToken.None);

        var restore = async () => await replica.Plugin.RestoreCheckpointAsync(
            Instance, """{"schemaVersion":1,"clusters":{}}""", CancellationToken.None);

        await restore.Should().ThrowAsync<MatterObservationNotApplicableException>();
        (await replica.Plugin.CreateCheckpointAsync(Instance, CancellationToken.None))!.Complete.Should().BeFalse();
    }

    [Fact]
    public async Task A_restore_drops_the_receive_time_evidence_of_the_fabric_it_replaces()
    {
        var owner = MatterStateHarness.CreateWithTime();
        await owner.Plugin.ObserveAsync(
            Observation(MatterAdapterSessionFrames.DataKinds.SubscriptionEstablished, Established(NodeId, 120)),
            CancellationToken.None);
        var checkpoint = await owner.Plugin.CreateCheckpointAsync(Instance, CancellationToken.None);

        var joining = MatterStateHarness.CreateWithTime();
        await joining.Plugin.ObserveAsync(
            Observation(MatterAdapterSessionFrames.DataKinds.NodeReachability, Reachability(0xBEEF)),
            CancellationToken.None);
        await joining.Plugin.ObserveAsync(
            Observation(MatterAdapterSessionFrames.DataKinds.SubscriptionKeepAlive, KeepAlive(0xBEEF)),
            CancellationToken.None);
        await joining.Plugin.RestoreCheckpointAsync(Instance, checkpoint!.Json, CancellationToken.None);

        joining.Plugin.SnapshotSessionHealth().Nodes.Should().NotContainKey("48879");
    }

    [Fact]
    public async Task A_restore_keeps_the_unreachable_backoff_of_a_node_the_new_fabric_still_has()
    {
        var owner = MatterStateHarness.CreateWithTime();
        owner.Adapter.SetCluster(MatterClusterMapper.ClusterDescriptor, """{"0":[{"0":256,"1":2}],"1":[6,29]}""");
        owner.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");
        await owner.Plugin.FabricStore.SaveNodeAsync(owner.MakeNode(0xBEEF), CancellationToken.None);
        await owner.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);
        var checkpoint = await owner.Plugin.CreateCheckpointAsync(Instance, CancellationToken.None);

        var joining = MatterStateHarness.CreateWithTime();
        await joining.Plugin.RefreshNodeStateAsync(
            joining.MakeNode(0xBEEF), CancellationToken.None, skipIfFresh: true);

        await joining.Plugin.RestoreCheckpointAsync(Instance, checkpoint!.Json, CancellationToken.None);

        joining.Plugin.SnapshotSessionHealth().Nodes.Should().ContainKey("48879");
    }

    [Fact]
    public async Task A_restore_prunes_the_unreachable_backoff_of_a_node_the_new_fabric_does_not_have()
    {
        var owner = MatterStateHarness.CreateWithTime();
        await owner.Plugin.ObserveAsync(
            Observation(MatterAdapterSessionFrames.DataKinds.SubscriptionEstablished, Established(NodeId, 120)),
            CancellationToken.None);
        var checkpoint = await owner.Plugin.CreateCheckpointAsync(Instance, CancellationToken.None);

        var joining = MatterStateHarness.CreateWithTime();
        await joining.Plugin.RefreshNodeStateAsync(
            joining.MakeNode(0xBEEF), CancellationToken.None, skipIfFresh: true);
        joining.Plugin.SnapshotSessionHealth().Nodes.Should().ContainKey("48879");

        await joining.Plugin.RestoreCheckpointAsync(Instance, checkpoint!.Json, CancellationToken.None);

        joining.Plugin.SnapshotSessionHealth().Nodes.Should().NotContainKey("48879");
    }

    [Fact]
    public async Task A_scene_asks_the_host_how_current_this_replica_is_once_not_once_per_light()
    {
        var view = new CountingObservationView(
            new ObservationFreshness(ObservationAvailability.Replicated, Complete: true, BehindOwner: TimeSpan.Zero, OwnerPaused: false));
        var replica = await CaughtUpReplicaAsync(view);
        var asksBefore = view.CatchUpCalls;

        for (var i = 0; i < 5; i++)
            await MatterPluginTestSeam.StateForCommandAsync(replica.Plugin, $"{NodeId}:1", NodeId, 1, Halt);

        (view.CatchUpCalls - asksBefore).Should().Be(1);
    }

    [Fact]
    public async Task An_observed_thread_status_does_not_write_this_replicas_health_verdict()
    {
        var replica = MatterStateHarness.CreateWithTime();
        var before = replica.Plugin.GetHealth();

        await replica.Plugin.ObserveAsync(
            Observation(MatterAdapterSessionFrames.DataKinds.ThreadStatus, ThreadOffline()),
            CancellationToken.None);

        replica.Plugin.GetHealth().Should().BeEquivalentTo(before);
    }

    [Fact]
    public async Task The_owner_still_writes_its_health_verdict_from_a_thread_status_frame()
    {
        var owner = MatterStateHarness.CreateWithTime();

        await owner.Plugin.HandleAdapterDataFrameAsync(
            MatterAdapterSessionFrames.DataKinds.ThreadStatus, ThreadOffline());

        owner.Plugin.GetHealth().Status.Should().Be(PluginHealthStatus.Degraded);
        owner.Plugin.GetHealth().Message.Should().Contain("border router offline");
    }

    private static string ThreadOffline() =>
        JsonSerializer.Serialize(
            new MatterThreadStatusEvent(IsOnline: false, NetworkName: null, OtbrVersion: null,
                Timestamp: OwnerReceivedAt) { Source = MatterThreadSources.BorderRouter },
            MatterAdapterSessionFrames.PayloadOptions);

    [Fact]
    public async Task The_status_page_says_where_this_replicas_state_comes_from()
    {
        var replica = await CaughtUpReplicaAsync(new ObservationFreshness(
            ObservationAvailability.Replicated, Complete: false, BehindOwner: TimeSpan.FromMilliseconds(250),
            OwnerPaused: false));

        var view = await replica.Plugin.BuildViewAsync("status", CancellationToken.None);

        view!.Payload.Should().Contain("## Replication")
            .And.Contain("replicated from the replica that holds the adapter session")
            .And.Contain("250 ms")
            .And.Contain("no — some frames never arrived");
    }

    [Fact]
    public async Task A_gap_that_lands_while_the_host_is_answering_outranks_the_answer()
    {
        var replica = await CaughtUpReplicaAsync(new ObservationFreshness(
            ObservationAvailability.Replicated, Complete: true, BehindOwner: TimeSpan.Zero, OwnerPaused: false));
        var view = new GapWhileAnsweringView(
            new ObservationFreshness(ObservationAvailability.Replicated, Complete: true, BehindOwner: TimeSpan.Zero,
                OwnerPaused: false),
            () => replica.Plugin.OnObservationGapAsync(
                new AdapterObservationGap(Instance, ObservationGapReason.TrimmedPast), CancellationToken.None));
        replica.Host.WithObservationView(view);
        var readsBeforeTheCommand = replica.Adapter.ReadRequests.Count;

        await MatterPluginTestSeam.StateForCommandAsync(replica.Plugin, $"{NodeId}:1", NodeId, 1, Halt);
        var readsAfterTheFirst = replica.Adapter.ReadRequests.Count;
        await MatterPluginTestSeam.StateForCommandAsync(replica.Plugin, $"{NodeId}:1", NodeId, 1, Halt);

        readsAfterTheFirst.Should().BeGreaterThan(readsBeforeTheCommand);
        replica.Adapter.ReadRequests.Count.Should().BeGreaterThan(readsAfterTheFirst,
            "an answer the gap overtook must not be published to the cache either");
    }

    [Fact]
    public async Task A_gap_leaves_open_the_repair_gate_a_finished_interview_opened()
    {
        var replica = MatterStateHarness.CreateWithTime();
        replica.Adapter.SetClusterForEndpoint(0, MatterClusterMapper.ClusterDescriptor, RootWithOnOffChild);
        replica.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterDescriptor, OnOffChild);
        replica.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterOnOff, """{"0": true}""");
        var node = replica.MakeNode(NodeId);
        await replica.Plugin.FabricStore.SaveNodeAsync(node, CancellationToken.None);
        await replica.Plugin.EmitDiscoveryForNodeAsync(node, "Lamp", CancellationToken.None);
        replica.Plugin.IsNodeReadyForReinterview(NodeId).Should().BeTrue(
            "precondition: the interview has to have opened the gate for its closing to be observable");

        await replica.Plugin.OnObservationGapAsync(
            new AdapterObservationGap(Instance, ObservationGapReason.TrimmedPast), CancellationToken.None);

        replica.Plugin.IsNodeReadyForReinterview(NodeId).Should().BeTrue(
            "the node was genuinely re-typed and re-subscribed; the hole is in the observed state, not in that");
    }

    private const string RootWithOnOffChild = """{"0":[{"0":22,"1":1}],"1":[29],"3":[1]}""";

    private const string OnOffChild = """{"0":[{"0":256,"1":2}],"1":[6,29]}""";

    private static async Task<MatterStateHarness> OwnerCarryingAGapAsync()
    {
        var replica = MatterStateHarness.CreateWithTime();
        replica.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");

        await replica.Plugin.ObserveAsync(
            Observation(MatterAdapterSessionFrames.DataKinds.SubscriptionEstablished, Established(NodeId, 120)),
            CancellationToken.None);

        await replica.Plugin.FabricStore.SaveNodeAsync(
            replica.MakeNode(NodeId) with { UniqueId = "u-a1" }, CancellationToken.None);
        MatterPluginTestSeam.SetStoredNodesInterviewed(replica.Plugin, true);

        await replica.Plugin.OnObservationGapAsync(
            new AdapterObservationGap(Instance, ObservationGapReason.OwnerIncomplete), CancellationToken.None);
        return replica;
    }

    private static string Reachability(ulong nodeId) =>
        JsonSerializer.Serialize(
            new MatterNodeReachabilityEvent(
                Nodes: [new MatterNodeReachability(nodeId, AddressCount: 2, IsReachable: true, IsResolving: false,
                    TimeOfflineMs: 0)],
                Timestamp: OwnerReceivedAt),
            MatterAdapterSessionFrames.PayloadOptions);

    private static DeviceCommand Halt => new(DeviceType.Vacuum,
        [new DeviceCommandValue("vacuum.command", CapabilityKind.Enum, TokenValue: "stop")]);

    private const string RunModeList =
        """[{"0":"Idle","1":0,"2":[{"1":16384}]},{"0":"Clean","1":7,"2":[{"1":16385}]}]""";

    private static Task<MatterStateHarness> CaughtUpReplicaAsync(ObservationFreshness freshness) =>
        CaughtUpReplicaAsync(new CountingObservationView(freshness));

    private static async Task<MatterStateHarness> CaughtUpReplicaAsync(IWorkloadObservationView view)
    {
        var replica = MatterStateHarness.CreateWithTime();
        replica.Host.WithObservationView(view);
        replica.Adapter.Ownership = WorkloadSessionOwnership.Remote;
        replica.Adapter.SetCluster(MatterClusterMapper.ClusterRvcRunMode,
            $$"""{"0":{{RunModeList}},"1":0}""");
        await replica.Plugin.FabricStore.SaveNodeAsync(replica.MakeNode(NodeId), CancellationToken.None);

        foreach (var (attribute, valueJson) in new (uint, string)[] { (0u, RunModeList), (1u, "0") })
        {
            await replica.Plugin.ObserveAsync(
                Observation(MatterAdapterSessionFrames.DataKinds.ClusterSubscribeEvent,
                    SubscribeEvent(NodeId, 1, MatterClusterMapper.ClusterRvcRunMode, attribute, valueJson)),
                CancellationToken.None);
        }

        return replica;
    }

    private static void ConfigureFoldedRemote(FakeMatterAdapter adapter)
    {
        adapter.SetClusterForEndpoint(0, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":22,"1":1}],"1":[29,47],"3":[1,2,3,4]}""");
        adapter.SetClusterForEndpoint(0, MatterClusterMapper.ClusterPowerSource, """{"12": 200, "14": 0}""");
        foreach (ushort endpointId in new ushort[] { 1, 2, 3, 4 })
        {
            adapter.SetClusterForEndpoint(endpointId, MatterClusterMapper.ClusterDescriptor,
                """{"0":[{"0":15,"1":1}],"1":[29,59]}""");
            adapter.SetClusterForEndpoint(endpointId, MatterClusterMapper.ClusterSwitch,
                """{"0": 2, "1": 0, "65532": 30}""");
        }
    }

    [Fact]
    public async Task A_successor_that_restored_the_checkpoint_re_interviews_no_folded_remote()
    {
        var owner = MatterStateHarness.Create();
        ConfigureFoldedRemote(owner.Adapter);

        foreach (var nodeId in new ulong[] { 0xF0, 0xF1 })
            await owner.Plugin.EmitDiscoveryForNodeAsync(owner.MakeNode(nodeId), "4-button remote", CancellationToken.None);
        var checkpoint = await owner.Plugin.CreateCheckpointAsync(Instance, CancellationToken.None);

        var successor = MatterStateHarness.RestartOver(owner, new CapturingDeviceEventSink());
        await successor.Plugin.RestoreCheckpointAsync(Instance, checkpoint!.Json, CancellationToken.None);
        successor.Adapter.ReadRequests.Clear();
        await successor.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);

        successor.Adapter.ReadRequests.Should().NotBeEmpty().And.OnlyContain(r => r.EndpointId == 0,
            "the successor reads the remote to learn it is awake, but the checkpoint spares it the walk of the buttons");
    }

    [Fact]
    public async Task A_checkpoint_written_before_the_folded_set_existed_still_applies()
    {
        var owner = MatterStateHarness.Create();
        ConfigureFoldedRemote(owner.Adapter);
        await owner.Plugin.EmitDiscoveryForNodeAsync(owner.MakeNode(0xF2UL), "4-button remote", CancellationToken.None);
        var checkpoint = await owner.Plugin.CreateCheckpointAsync(Instance, CancellationToken.None);

        var older = System.Text.Json.Nodes.JsonNode.Parse(checkpoint!.Json)!.AsObject();
        older.Remove("foldedAggregates").Should().BeTrue("the member under test has to be there to be removed");

        var successor = MatterStateHarness.RestartOver(owner, new CapturingDeviceEventSink());
        await successor.Plugin.RestoreCheckpointAsync(Instance, older.ToJsonString(), CancellationToken.None);

        (await successor.Plugin.CreateCheckpointAsync(Instance, CancellationToken.None))!.Complete.Should().BeTrue();
        MatterPluginTestSeam.AccumulatorSnapshot(successor.Plugin, "242:0")
            .Should().ContainKey(MatterClusterMapper.ClusterSwitch);
        MatterPluginTestSeam.ButtonEndpointOrdinals(successor.Plugin, 0xF2UL)
            .Should().Equal((ushort)1, (ushort)2, (ushort)3, (ushort)4);
    }

    private static async Task<string> CheckpointJsonAsync(MatterStateHarness harness)
    {
        var checkpoint = await harness.Plugin.CreateCheckpointAsync(Instance, CancellationToken.None);
        checkpoint.Should().NotBeNull(
            "two replicas holding no state at all compare equal and prove nothing about folding a frame in");
        return checkpoint!.Json;
    }
}

internal sealed class CountingObservationView : IWorkloadObservationView
{
    private readonly ObservationFreshness _freshness;
    public CountingObservationView(ObservationFreshness freshness) => _freshness = freshness;

    public int CatchUpCalls { get; private set; }

    public ValueTask<ObservationFreshness> GetFreshnessAsync(Guid instanceId, CancellationToken ct = default) =>
        ValueTask.FromResult(_freshness);

    public ValueTask<ObservationFreshness> CatchUpAsync(Guid instanceId, TimeSpan timeout, CancellationToken ct = default)
    {
        CatchUpCalls++;
        return ValueTask.FromResult(_freshness);
    }

    public ValueTask RequestCheckpointAsync(Guid instanceId, CancellationToken ct = default) => ValueTask.CompletedTask;
}

internal sealed class GapWhileAnsweringView : IWorkloadObservationView
{
    private readonly ObservationFreshness _freshness;
    private readonly Func<ValueTask> _gap;
    private int _fired;

    public GapWhileAnsweringView(ObservationFreshness freshness, Func<ValueTask> gap)
    {
        _freshness = freshness;
        _gap = gap;
    }

    public ValueTask<ObservationFreshness> GetFreshnessAsync(Guid instanceId, CancellationToken ct = default) =>
        ValueTask.FromResult(_freshness);

    public async ValueTask<ObservationFreshness> CatchUpAsync(Guid instanceId, TimeSpan timeout, CancellationToken ct = default)
    {
        if (Interlocked.Exchange(ref _fired, 1) == 0) await _gap().ConfigureAwait(false);
        return _freshness;
    }

    public ValueTask RequestCheckpointAsync(Guid instanceId, CancellationToken ct = default) => ValueTask.CompletedTask;
}
