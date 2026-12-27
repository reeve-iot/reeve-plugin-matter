using System.Text.Json;
using AwesomeAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;
using NSubstitute.Extensions;
using Reeve.Contracts;
using Reeve.Contracts.Devices.Canonical;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterDialTests
{
    private const uint Descriptor = MatterClusterMapper.ClusterDescriptor;
    private const uint Switch = MatterClusterMapper.ClusterSwitch;
    private const uint PowerSource = MatterClusterMapper.ClusterPowerSource;

    private const uint InitialPress = 0x01;
    private const uint ShortRelease = 0x03;
    private const uint Ongoing = 0x05;
    private const uint Complete = 0x06;

    private static readonly Guid WorkloadInstance = Guid.Parse("11111111-2222-3333-4444-666666666666");

    private static WorkloadInstanceRef Instance => new(WorkloadInstance, MatterPlugin.AdapterWorkloadId);

    private ulong _eventNumber;

    private static string Tag(int ns, int tag, string? label = null) =>
        JsonSerializer.Serialize(new Dictionary<string, object?> { ["0"] = null, ["1"] = ns, ["2"] = tag, ["3"] = label });

    private static string Layer(int layer) => Tag(8, 6, layer.ToString());

    private static string UpTags(int layer) => $"{Layer(layer)},{Tag(67, 3)},{Tag(67, 8, "rotary")}";

    private static string DownTags(int layer) => $"{Layer(layer)},{Tag(67, 4)},{Tag(67, 8, "rotary")}";

    private static string PushTags(int layer) => $"{Layer(layer)},{Tag(67, 2)},{Tag(67, 8, "button")}";

    private static IReadOnlyList<string> ThreeWheels() =>
        Enumerable.Range(1, 3).SelectMany(l => new[] { UpTags(l), DownTags(l), PushTags(l) }).ToList();

    private static void Serve(FakeMatterAdapter adapter, IReadOnlyList<string> endpointTags)
    {
        var parts = string.Join(",", Enumerable.Range(1, endpointTags.Count));
        adapter.SetClusterForEndpoint(0, Descriptor, $$"""{"0":[{"0":22,"1":1}],"1":[29,47],"3":[{{parts}}]}""");
        adapter.SetClusterForEndpoint(0, PowerSource, """{"12": 150, "14": 0}""");
        for (var i = 0; i < endpointTags.Count; i++)
        {
            var endpoint = (ushort)(i + 1);
            var featureMap = endpointTags[i].Contains("rotary") ? 22 : 30;
            adapter.SetClusterForEndpoint(
                endpoint, Descriptor, $$"""{"0":[{"0":15,"1":3}],"1":[29,59],"4":[{{endpointTags[i]}}]}""");
            adapter.SetClusterForEndpoint(endpoint, Switch, $$"""{"65532": {{featureMap}}}""");
        }
    }

    private static async Task<MatterStateHarness> CommissionAsync(
        ulong nodeId, IReadOnlyList<string> endpointTags, ILogger? logger = null)
    {
        var harness = MatterStateHarness.CreateWithTime(logger);
        Serve(harness.Adapter, endpointTags);
        await harness.Plugin.EmitDiscoveryAfterCommissionAsync(harness.MakeNode(nodeId), "Remote", CancellationToken.None);
        return harness;
    }

    private static string Source(ulong nodeId) => MatterPlugin.DeviceSourceId(nodeId, 0);

    private static IReadOnlyList<DiscoveredSceneControllerChannel> Channels(MatterStateHarness harness) =>
        harness.Sink.Discovered.OfType<DiscoveredSceneControllerDevice>().Single().Channels!;

    private MatterClusterEventReceived Event(ulong nodeId, ushort endpoint, uint eventId, int? count = null) =>
        new(CorrelationId: Guid.Empty, NodeId: nodeId, EndpointId: endpoint, ClusterId: Switch, EventId: eventId,
            EventNumber: ++_eventNumber, Priority: 1,
            PayloadJson: count is null ? """{"0": 1}""" : $$"""{"0": 1, "1": {{count}}}""",
            Timestamp: DateTimeOffset.UtcNow);

    private static Task DispatchAsync(MatterStateHarness harness, MatterClusterEventReceived evt) =>
        MatterPluginTestSeam.DispatchAsync(harness.Plugin,
            AdapterLinkAddresses.MatterClusterEvent("matter", "test"), TestWire.Serialize(evt));

    private Task DeliverAsync(
        MatterStateHarness harness, ulong nodeId, ushort endpoint, uint eventId, int? count = null) =>
        DispatchAsync(harness, Event(nodeId, endpoint, eventId, count));

    private async Task UseAsync(MatterStateHarness harness, ulong nodeId, ushort endpoint)
    {
        await DeliverAsync(harness, nodeId, endpoint, InitialPress);
        await harness.Plugin.LastDialSaveTask;
    }

    private Task ObserveAsync(
        MatterStateHarness replica, ulong nodeId, ushort endpoint, uint eventId, int? count = null) =>
        replica.Plugin.ObserveAsync(
            new AdapterObservation(Instance, SessionId: Guid.Empty, Sequence: 1,
                FrameKind: MatterAdapterSessionFrames.DataKinds.ClusterEvent,
                PayloadJson: JsonSerializer.Serialize(
                    Event(nodeId, endpoint, eventId, count), MatterAdapterSessionFrames.PayloadOptions),
                MessageId: "m1", ReceivedAtUtc: DateTimeOffset.UtcNow),
            CancellationToken.None).AsTask();

    private static IEnumerable<int> Steps(CapturingDeviceEventSink sink) =>
        sink.Events.Select(e => e.Event.Payload.Steps!.Value);

    [Fact]
    public async Task A_wheel_remote_has_one_dial_per_layer_at_the_index_of_its_push()
    {
        var harness = await CommissionAsync(9301ul, ThreeWheels());

        var channels = Channels(harness);

        channels.Select(c => (c.Index, c.Name)).Should().Equal((2, "Dial 1"), (5, "Dial 2"), (8, "Dial 3"));
        channels.Should().AllSatisfy(c => c.AvailableEventTypes.Should()
            .Contain([DeviceEventTypeTokens.DialRotated, DeviceEventTypeTokens.ButtonSingleClick]));
    }

    [Fact]
    public async Task A_dial_channel_keeps_the_source_id_its_push_channel_had()
    {
        var plain = await CommissionAsync(9302ul, Enumerable.Range(1, 9).Select(_ => Layer(1)).ToList());
        var dials = await CommissionAsync(9302ul, ThreeWheels());

        Channels(plain).Where(c => c.Index is 2 or 5 or 8).Should().HaveCount(3)
            .And.AllSatisfy(c => c.SourceId.Should().BeNull());
        Channels(dials).Select(c => c.Index).Should().Equal(2, 5, 8);
        Channels(dials).Should().AllSatisfy(c => c.SourceId.Should().BeNull());
    }

    [Fact]
    public async Task A_button_outside_a_dial_keeps_its_channel()
    {
        var harness = await CommissionAsync(9303ul, [.. ThreeWheels(), Layer(4)]);

        Channels(harness).Should().ContainSingle(c => c.Index == 9).Which.Name.Should().Be("Button 10");
    }

    public static TheoryData<string[]> IncompleteLayers() => new()
    {
        new[] { UpTags(1), UpTags(1), PushTags(1) },
        new[] { UpTags(1), DownTags(1), PushTags(1), PushTags(1) },
        new[] { UpTags(1), DownTags(2), PushTags(1) },
        new[]
        {
            UpTags(1).Replace("\"0\":null", "\"0\":4476"), DownTags(1).Replace("\"0\":null", "\"0\":4476"), PushTags(1),
        },
        new[] { $"{Layer(1)},{Tag(67, 8, "rotary")}", DownTags(1), PushTags(1) },
    };

    [Theory]
    [MemberData(nameof(IncompleteLayers))]
    public async Task A_layer_that_is_not_exactly_a_dial_stays_plain_buttons(string[] endpointTags)
    {
        var harness = await CommissionAsync(9304ul, endpointTags);

        Channels(harness).Select(c => c.Name)
            .Should().Equal(Enumerable.Range(1, endpointTags.Length).Select(n => $"Button {n}"));
    }

    [Fact]
    public async Task An_endpoint_without_a_verdict_leaves_the_dials_undecided()
    {
        const ulong nodeId = 9305ul;
        var harness = MatterStateHarness.CreateWithTime();
        Serve(harness.Adapter, ThreeWheels());
        harness.Adapter.RemoveClusterForEndpoint(2, Descriptor);

        await harness.Plugin.EmitDiscoveryAfterCommissionAsync(harness.MakeNode(nodeId), "Remote", CancellationToken.None);

        Channels(harness).Should().NotContain(c => c.Name.StartsWith("Dial"));
        (await harness.Plugin.FabricStore.GetNodeAsync(nodeId))!.Dials.Should().BeNull();
    }

    [Fact]
    public async Task Turning_a_wheel_raises_each_step_once_on_the_dial_channel()
    {
        const ulong nodeId = 9306ul;
        var harness = await CommissionAsync(nodeId, ThreeWheels());

        await DeliverAsync(harness, nodeId, 1, InitialPress);
        await DeliverAsync(harness, nodeId, 1, ShortRelease);
        for (var count = 2; count <= 4; count++)
        {
            await DeliverAsync(harness, nodeId, 1, InitialPress);
            await DeliverAsync(harness, nodeId, 1, Ongoing, count);
            await DeliverAsync(harness, nodeId, 1, ShortRelease);
        }

        await DeliverAsync(harness, nodeId, 1, Complete, 4);

        Steps(harness.Sink).Should().Equal(1, 1, 1, 1);
        harness.Sink.Events.Should().AllSatisfy(e =>
        {
            e.SourceId.Should().Be(Source(nodeId));
            e.Event.EventType.Should().Be(DeviceEventTypeTokens.DialRotated);
            e.Event.Payload.ButtonIndex.Should().Be(2);
        });
    }

    [Fact]
    public async Task Reversing_while_the_other_direction_is_still_open_reports_at_once()
    {
        const ulong nodeId = 9307ul;
        var harness = await CommissionAsync(nodeId, ThreeWheels());

        await DeliverAsync(harness, nodeId, 4, InitialPress);
        await DeliverAsync(harness, nodeId, 5, InitialPress);

        harness.Sink.Events.Select(e => (e.Event.Payload.ButtonIndex, e.Event.Payload.Steps))
            .Should().Equal((5, 1), (5, -1));
    }

    [Fact]
    public async Task The_push_of_a_dial_stays_a_button_on_the_same_channel()
    {
        const ulong nodeId = 9308ul;
        var harness = await CommissionAsync(nodeId, ThreeWheels());

        await DeliverAsync(harness, nodeId, 3, InitialPress);
        await DeliverAsync(harness, nodeId, 3, ShortRelease);
        await DeliverAsync(harness, nodeId, 3, Complete, 1);

        var raised = harness.Sink.Events.Should().ContainSingle().Subject.Event;
        raised.EventType.Should().Be(DeviceEventTypeTokens.ButtonSingleClick);
        raised.Payload.ButtonIndex.Should().Be(2);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    public async Task A_press_count_that_is_no_click_raises_nothing(int count)
    {
        const ulong nodeId = 9309ul;
        var harness = await CommissionAsync(nodeId, ThreeWheels());

        await DeliverAsync(harness, nodeId, 3, Complete, count);

        harness.Sink.Events.Should().BeEmpty();
    }

    [Fact]
    public async Task Events_of_a_rotation_endpoint_are_not_logged_at_Information()
    {
        const ulong nodeId = 9310ul;
        var entries = new List<(LogLevel level, string message)>();
        var harness = await CommissionAsync(nodeId, ThreeWheels(), new LevelCapturingLogger(entries));

        await DeliverAsync(harness, nodeId, 1, InitialPress);
        await DeliverAsync(harness, nodeId, 3, InitialPress);

        entries.Where(e => e.level == LogLevel.Information && e.message.Contains("Cluster event"))
            .Select(e => e.message)
            .Should().NotBeEmpty().And.OnlyContain(message => message.Contains("endpoint 3 "));
    }

    [Fact]
    public async Task After_a_restart_the_first_turn_is_routed_before_any_re_interview()
    {
        const ulong nodeId = 9311ul;
        var first = await CommissionAsync(nodeId, ThreeWheels());
        var sink = new CapturingDeviceEventSink();
        var restarted = MatterStateHarness.RestartOver(first, sink);

        await DeliverAsync(restarted, nodeId, 8, InitialPress);

        var raised = sink.Events.Should().ContainSingle().Subject.Event.Payload;
        (raised.ButtonIndex, raised.Steps).Should().Be((8, -1));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_replica_inherits_the_steps_already_reported(bool throughCheckpoint)
    {
        const ulong nodeId = 9312ul;
        var owner = await CommissionAsync(nodeId, ThreeWheels());
        var sink = new CapturingDeviceEventSink();
        var replica = MatterStateHarness.RestartOver(owner, sink);
        if (throughCheckpoint)
        {
            await DeliverAsync(owner, nodeId, 1, InitialPress);
            await DeliverAsync(owner, nodeId, 1, Ongoing, 2);
            var checkpoint = await owner.Plugin.CreateCheckpointAsync(Instance, CancellationToken.None);
            await replica.Plugin.RestoreCheckpointAsync(Instance, checkpoint!.Json, CancellationToken.None);
        }
        else
        {
            await ObserveAsync(replica, nodeId, 1, InitialPress);
            await ObserveAsync(replica, nodeId, 1, Ongoing, 2);
        }

        await DeliverAsync(replica, nodeId, 1, ShortRelease);
        await DeliverAsync(replica, nodeId, 1, InitialPress);
        await DeliverAsync(replica, nodeId, 1, Ongoing, 3);

        Steps(sink).Should().Equal(1);
    }

    [Fact]
    public async Task A_replica_restores_where_a_later_press_stood()
    {
        const ulong nodeId = 9328ul;
        var owner = await CommissionAsync(nodeId, ThreeWheels());
        await DeliverAsync(owner, nodeId, 1, InitialPress);
        await DeliverAsync(owner, nodeId, 1, InitialPress);
        await DeliverAsync(owner, nodeId, 1, ShortRelease);
        var sink = new CapturingDeviceEventSink();
        var replica = MatterStateHarness.RestartOver(owner, sink);
        await replica.Plugin.RestoreCheckpointAsync(Instance, await CheckpointAsync(owner), CancellationToken.None);

        await DeliverAsync(replica, nodeId, 1, InitialPress);

        Steps(sink).Should().Equal(1);
    }

    [Fact]
    public async Task A_new_subscription_keeps_the_open_sequence()
    {
        const ulong nodeId = 9313ul;
        var harness = await CommissionAsync(nodeId, ThreeWheels());
        await DeliverAsync(harness, nodeId, 1, InitialPress);

        await harness.Plugin.HandleAdapterDataFrameAsync(
            MatterAdapterSessionFrames.DataKinds.SubscriptionEstablished,
            JsonSerializer.Serialize(
                new MatterSubscriptionEstablishedEvent(
                    CorrelationId: Guid.NewGuid(), SubscriptionId: 7, NodeId: nodeId, EndpointId: 1,
                    ClusterId: Switch, GrantedMaxIntervalSeconds: 60, Timestamp: DateTimeOffset.UtcNow),
                MatterAdapterSessionFrames.PayloadOptions));
        await DeliverAsync(harness, nodeId, 1, InitialPress);

        Steps(harness.Sink).Should().Equal(1);
    }

    private static async Task<string> CheckpointAsync(MatterStateHarness harness) =>
        (await harness.Plugin.CreateCheckpointAsync(Instance, CancellationToken.None))?.Json ?? "";

    private static async Task ForgetStoredDialsAsync(MatterStateHarness harness, ulong nodeId)
    {
        var store = harness.Plugin.FabricStore;
        await store.SaveNodeAsync((await store.GetNodeAsync(nodeId))! with { Dials = null });
    }

    private static MatterStateHarness Replica(MatterStateHarness owner) =>
        MatterStateHarness.CreateWithManualTime(
            storage: owner.Storage, instanceId: owner.InstanceId, adapter: owner.Adapter);

    [Fact]
    public async Task A_remote_asleep_on_a_restored_checkpoint_is_walked_when_it_is_turned()
    {
        const ulong nodeId = 9317ul;
        var owner = await CommissionAsync(nodeId, ThreeWheels());
        var checkpoint = await CheckpointAsync(owner);
        await ForgetStoredDialsAsync(owner, nodeId);
        var replica = Replica(owner);
        await replica.Plugin.RestoreCheckpointAsync(Instance, checkpoint, CancellationToken.None);
        replica.Adapter.ClearClusters();
        await replica.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);
        (await replica.Plugin.FabricStore.GetNodeAsync(nodeId))!.Dials.Should().BeNull();
        replica.Plugin.IsNodeReadyForReinterview(nodeId).Should().BeFalse();
        Serve(replica.Adapter, ThreeWheels());

        await DeliverAsync(replica, nodeId, 1, InitialPress);
        await DeliverAsync(replica, nodeId, 1, Complete, 1);
        await replica.Plugin.LastReinterviewTask;
        await DeliverAsync(replica, nodeId, 1, InitialPress);

        (await replica.Plugin.FabricStore.GetNodeAsync(nodeId))!.Dials.Should().HaveCount(3);
        replica.Sink.Events[^1].Event.EventType.Should().Be(DeviceEventTypeTokens.DialRotated);
    }

    [Fact]
    public async Task A_walk_that_recorded_nothing_is_asked_for_again_a_minute_later()
    {
        const ulong nodeId = 9318ul;
        var owner = await CommissionAsync(nodeId, ThreeWheels());
        await ForgetStoredDialsAsync(owner, nodeId);
        var replica = Replica(owner);
        replica.Adapter.ClearClusters();
        await DeliverAsync(replica, nodeId, 1, InitialPress);
        var first = replica.Plugin.LastReinterviewTask;
        await first;

        replica.Time!.Advance(TimeSpan.FromSeconds(59));
        await DeliverAsync(replica, nodeId, 1, InitialPress);
        replica.Plugin.LastReinterviewTask.Should().BeSameAs(first);
        replica.Time.Advance(TimeSpan.FromSeconds(1));
        await DeliverAsync(replica, nodeId, 1, InitialPress);

        replica.Plugin.LastReinterviewTask.Should().NotBeSameAs(first);
        await replica.Plugin.LastReinterviewTask;
    }

    [Fact]
    public async Task A_walk_that_finds_no_dials_is_not_asked_for_again()
    {
        const ulong nodeId = 9325ul;
        var owner = await CommissionAsync(nodeId, [Layer(1), Layer(2), Layer(3)]);
        await ForgetStoredDialsAsync(owner, nodeId);
        var replica = Replica(owner);
        await DeliverAsync(replica, nodeId, 1, InitialPress);
        var first = replica.Plugin.LastReinterviewTask;
        await first;

        replica.Time!.Advance(TimeSpan.FromMinutes(2));
        await DeliverAsync(replica, nodeId, 1, InitialPress);

        (await replica.Plugin.FabricStore.GetNodeAsync(nodeId))!.Dials.Should().BeEmpty();
        replica.Plugin.LastReinterviewTask.Should().BeSameAs(first);
    }

    [Fact]
    public async Task Two_events_at_the_same_time_start_one_walk()
    {
        const ulong nodeId = 9326ul;
        var owner = await CommissionAsync(nodeId, ThreeWheels());
        await ForgetStoredDialsAsync(owner, nodeId);
        var walks = new CountingLogger("for its dial roles");
        var replica = MatterStateHarness.CreateWithManualTime(
            storage: owner.Storage, instanceId: owner.InstanceId, adapter: owner.Adapter, logger: walks);
        var events = new[] { Event(nodeId, 1, InitialPress), Event(nodeId, 4, InitialPress) };

        await Task.WhenAll(events.Select(e => Task.Run(() => DispatchAsync(replica, e))));
        await replica.Plugin.LastReinterviewTask;

        walks.Count.Should().Be(1);
    }

    private sealed class CountingLogger(string fragment) : ILogger
    {
        private int _count;

        public int Count => Volatile.Read(ref _count);

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (formatter(state, exception).Contains(fragment)) Interlocked.Increment(ref _count);
        }
    }

    [Fact]
    public async Task Dials_the_store_lost_are_walked_and_saved_again()
    {
        const ulong nodeId = 9327ul;
        var harness = await CommissionAsync(nodeId, ThreeWheels());
        await DeliverAsync(harness, nodeId, 1, InitialPress);
        await ForgetStoredDialsAsync(harness, nodeId);
        harness.Time!.Advance(MatterFabricStore.NodeRevalidationInterval + TimeSpan.FromSeconds(1));

        await DeliverAsync(harness, nodeId, 4, InitialPress);
        await harness.Plugin.LastReinterviewTask;

        Steps(harness.Sink).Should().Equal(1, 1);
        (await harness.Plugin.FabricStore.GetNodeAsync(nodeId))!.Dials.Should().HaveCount(3);
    }

    [Fact]
    public async Task A_dial_keeps_turning_after_a_failed_node_write_and_the_next_event_saves_it()
    {
        const ulong nodeId = 9319ul;
        var harness = MatterStateHarness.CreateWithTime();
        Serve(harness.Adapter, ThreeWheels());
        var storage = (FakeObjectStorage)harness.Storage;
        await harness.Plugin.FabricStore.SaveNodeAsync(harness.MakeNode(nodeId));
        storage.FailWrites = true;
        await harness.Plugin.EmitDiscoveryAfterCommissionAsync(harness.MakeNode(nodeId), "Remote", CancellationToken.None);
        storage.FailWrites = false;

        await DeliverAsync(harness, nodeId, 1, InitialPress);
        await harness.Plugin.LastReinterviewTask;

        Steps(harness.Sink).Should().Equal(1);
        (await harness.Plugin.FabricStore.GetNodeAsync(nodeId))!.Dials.Should().HaveCount(3);
    }

    [Fact]
    public async Task A_dial_keeps_turning_while_the_node_cannot_be_read()
    {
        const ulong nodeId = 9320ul;
        var harness = await CommissionAsync(nodeId, ThreeWheels());
        ((FakeObjectStorage)harness.Storage).FailReads = true;
        harness.Time!.Advance(MatterFabricStore.NodeRevalidationInterval + TimeSpan.FromSeconds(1));

        await DeliverAsync(harness, nodeId, 1, InitialPress);

        Steps(harness.Sink).Should().Equal(1);
    }

    [Fact]
    public async Task A_first_pairing_that_read_two_buttons_is_walked_again_on_reconnect()
    {
        const ulong nodeId = 9321ul;
        var harness = MatterStateHarness.CreateWithTime();
        Serve(harness.Adapter, ThreeWheels());
        for (ushort endpoint = 3; endpoint <= 9; endpoint++)
            harness.Adapter.RemoveClusterForEndpoint(endpoint, Descriptor);
        await harness.Plugin.EmitDiscoveryAfterCommissionAsync(harness.MakeNode(nodeId), "Remote", CancellationToken.None);
        var store = harness.Plugin.FabricStore;
        (await store.GetNodeAsync(nodeId))!.Dials.Should().BeNull();
        Serve(harness.Adapter, ThreeWheels());

        await harness.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);

        (await store.GetNodeAsync(nodeId))!.Dials.Should().HaveCount(3);
    }

    [Fact]
    public async Task A_partial_walk_keeps_the_aggregate_and_its_dials()
    {
        const ulong nodeId = 9322ul;
        var harness = await CommissionAsync(nodeId, ThreeWheels());
        harness.Adapter.RemoveClusterForEndpoint(2, Descriptor);

        await harness.Plugin.ReinterviewNodeAsync(nodeId, CancellationToken.None);
        await DeliverAsync(harness, nodeId, 1, InitialPress);

        (await harness.Plugin.FabricStore.GetNodeAsync(nodeId))!.Dials.Should().HaveCount(3);
        Steps(harness.Sink).Should().Equal(1);
    }

    [Fact]
    public async Task A_retired_aggregate_drops_its_dials_and_sequences()
    {
        const ulong nodeId = 9323ul;
        var harness = await CommissionAsync(nodeId, ThreeWheels());
        await DeliverAsync(harness, nodeId, 1, InitialPress);
        (await CheckpointAsync(harness)).Should().Contain("dialSequences");
        harness.Adapter.ClearClusters();
        harness.Adapter.SetClusterForEndpoint(0, Descriptor, """{"0":[{"0":22,"1":1}],"1":[29],"3":[1]}""");
        harness.Adapter.SetClusterForEndpoint(1, Descriptor, """{"0":[{"0":256,"1":1}],"1":[29,6]}""");
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterOnOff, """{"0": false}""");

        await harness.Plugin.ReinterviewNodeAsync(nodeId, CancellationToken.None);

        (await harness.Plugin.FabricStore.GetNodeAsync(nodeId))!.Dials.Should().BeEmpty();
        (await CheckpointAsync(harness)).Should().NotContain("dialSequences").And.NotContain("dialPhases");
    }

    [Fact]
    public async Task A_node_removed_by_a_peer_leaves_no_open_sequence_behind()
    {
        const ulong nodeId = 9324ul;
        var harness = await CommissionAsync(nodeId, ThreeWheels());
        await DeliverAsync(harness, nodeId, 1, InitialPress);
        (await CheckpointAsync(harness)).Should().Contain("dialSequences");

        await Replica(harness).Plugin.FabricStore.RemoveNodeAsync(nodeId, CancellationToken.None);
        await harness.Plugin.PollOnceAsync(CancellationToken.None);

        (await CheckpointAsync(harness)).Should().NotContain("dialSequences").And.NotContain("dialPhases");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not json")]
    [InlineData("""{"4":5}""")]
    [InlineData("""{"4":[5,null,"x"]}""")]
    [InlineData("""{"4":[{"0":null,"1":"8","2":6,"3":"1"}]}""")]
    [InlineData("""{"4":[{"0":null,"1":8,"2":99999999999,"3":"1"}]}""")]
    [InlineData("""{"4":[{"0":null,"1":8,"2":6,"3":7}]}""")]
    public void A_TagList_that_cannot_be_read_takes_no_part_in_a_dial(string? descriptor)
    {
        MatterDials.ReadTag(descriptor).Should().BeOfType<SwitchEndpointTag.Unrelated>();
    }

    [Fact]
    public async Task Removing_the_node_drops_its_open_sequences()
    {
        const ulong nodeId = 9314ul;
        var harness = await CommissionAsync(nodeId, ThreeWheels());
        await DeliverAsync(harness, nodeId, 1, InitialPress);
        await DeliverAsync(harness, nodeId, 1, InitialPress);
        (await CheckpointAsync(harness)).Should().Contain("dialSequences").And.Contain("dialPhases");

        await harness.DeliverDecommissionResponseAsync(nodeId, success: true);

        (await CheckpointAsync(harness)).Should().NotContain("dialSequences").And.NotContain("dialPhases");
    }

    [Fact]
    public async Task A_folded_remote_with_no_recorded_dials_is_walked_on_reconnect_until_a_walk_records_them()
    {
        const ulong nodeId = 9315ul;
        var harness = await CommissionAsync(nodeId, ThreeWheels());
        var store = harness.Plugin.FabricStore;
        await store.SaveNodeAsync((await store.GetNodeAsync(nodeId))! with { Dials = null });
        harness.Adapter.ReadRequests.Clear();

        await harness.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);

        (await store.GetNodeAsync(nodeId))!.Dials.Should().HaveCount(3);
        harness.Adapter.ReadRequests.Clear();
        await harness.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);
        harness.Adapter.ReadRequests.Should().NotContain(r => r.ClusterId == Descriptor);
    }

    [Fact]
    public async Task A_remote_without_wheels_records_that_it_has_none()
    {
        const ulong nodeId = 9316ul;
        var harness = await CommissionAsync(nodeId, [Layer(1), Layer(2), Layer(3)]);

        (await harness.Plugin.FabricStore.GetNodeAsync(nodeId))!.Dials.Should().BeEmpty();
        harness.Adapter.ReadRequests.Clear();
        await harness.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);
        harness.Adapter.ReadRequests.Should().NotContain(r => r.ClusterId == Descriptor);
    }

    private static IEnumerable<int?> UsedDials(CapturingDeviceEventSink sink) =>
        sink.TypedStates.Select(s => s.State).OfType<SceneControllerDevice>().Select(d => d.LastUsedDial);

    private static DiscoveredSceneControllerDevice Declared(MatterStateHarness harness) =>
        harness.Sink.Discovered.OfType<DiscoveredSceneControllerDevice>().Single();

    [Fact]
    public async Task Only_a_remote_with_dials_declares_the_last_used_dial()
    {
        var wheels = await CommissionAsync(9330ul, ThreeWheels());
        var buttons = await CommissionAsync(9331ul, [Layer(1), Layer(2), Layer(3)]);

        var feature = Declared(wheels).LastUsedDial!;
        (feature.MinValue, feature.MaxValue, feature.Step, feature.IsControllable).Should().Be((1d, 3d, 1d, false));
        Declared(buttons).LastUsedDial.Should().BeNull();
    }

    [Fact]
    public async Task The_last_used_dial_follows_every_turn_and_push_and_is_published_once_per_change()
    {
        const ulong nodeId = 9332ul;
        var harness = await CommissionAsync(nodeId, ThreeWheels());
        harness.Sink.TypedStates.Clear();

        await DeliverAsync(harness, nodeId, 4, InitialPress);
        await DeliverAsync(harness, nodeId, 4, ShortRelease);
        await DeliverAsync(harness, nodeId, 4, InitialPress);
        await DeliverAsync(harness, nodeId, 5, InitialPress);
        await DeliverAsync(harness, nodeId, 9, InitialPress);
        await DeliverAsync(harness, nodeId, 4, Complete, 2);
        await DeliverAsync(harness, nodeId, 9, ShortRelease);

        UsedDials(harness.Sink).Should().Equal(2, 3);
    }

    [Fact]
    public async Task A_battery_report_keeps_the_last_used_dial()
    {
        const ulong nodeId = 9333ul;
        var harness = await CommissionAsync(nodeId, ThreeWheels());
        await DeliverAsync(harness, nodeId, 4, InitialPress);
        harness.Sink.TypedStates.Clear();

        await harness.DeliverSubscribeEventAsync(nodeId, 0, PowerSource, 12, "100");

        UsedDials(harness.Sink).Should().NotBeEmpty().And.OnlyContain(dial => dial == 2);
    }

    [Fact]
    public async Task A_restart_publishes_the_stored_last_used_dial()
    {
        const ulong nodeId = 9334ul;
        var first = await CommissionAsync(nodeId, ThreeWheels());
        await UseAsync(first, nodeId, 4);
        var sink = new CapturingDeviceEventSink();
        var restarted = MatterStateHarness.RestartOver(first, sink);

        await restarted.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);

        UsedDials(sink).Should().NotBeEmpty().And.OnlyContain(dial => dial == 2);
    }

    [Fact]
    public async Task A_re_interview_right_after_a_restart_publishes_the_stored_last_used_dial()
    {
        const ulong nodeId = 9341ul;
        var first = await CommissionAsync(nodeId, ThreeWheels());
        await UseAsync(first, nodeId, 4);
        var sink = new CapturingDeviceEventSink();
        var restarted = MatterStateHarness.RestartOver(first, sink);

        await restarted.Plugin.ReinterviewNodeAsync(nodeId, CancellationToken.None);

        UsedDials(sink).Should().NotBeEmpty().And.OnlyContain(dial => dial == 2);
    }

    [Fact]
    public async Task A_replica_publishes_nothing_while_observing_and_the_observed_dial_after_taking_over()
    {
        const ulong nodeId = 9335ul;
        var owner = await CommissionAsync(nodeId, ThreeWheels());
        await UseAsync(owner, nodeId, 4);
        var replica = Replica(owner);
        await replica.Plugin.RestoreCheckpointAsync(Instance, await CheckpointAsync(owner), CancellationToken.None);

        await ObserveAsync(replica, nodeId, 7, InitialPress);
        replica.Sink.TypedStates.Should().BeEmpty();
        await replica.DeliverSubscribeEventAsync(nodeId, 0, PowerSource, 12, "100");

        UsedDials(replica.Sink).Should().NotBeEmpty().And.OnlyContain(dial => dial == 3);
    }

    [Fact]
    public async Task The_checkpoint_carries_a_dial_the_store_could_not_take()
    {
        const ulong nodeId = 9336ul;
        var owner = await CommissionAsync(nodeId, ThreeWheels());
        ((FakeObjectStorage)owner.Storage).FailWrites = true;
        await UseAsync(owner, nodeId, 4);
        ((FakeObjectStorage)owner.Storage).FailWrites = false;
        var replica = Replica(owner);

        await replica.Plugin.RestoreCheckpointAsync(Instance, await CheckpointAsync(owner), CancellationToken.None);
        await replica.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);

        UsedDials(replica.Sink).Should().NotBeEmpty().And.OnlyContain(dial => dial == 2);
    }

    [Fact]
    public async Task The_last_used_dial_is_published_before_the_event_it_belongs_to()
    {
        const ulong nodeId = 9337ul;
        var owner = await CommissionAsync(nodeId, ThreeWheels());
        var calls = new List<string>();
        var sink = Substitute.For<IDeviceEventSink>();
        sink.When(s => s.DeviceStateChangedAsync(
                Arg.Any<string>(), Arg.Any<CanonicalDevice>(), Arg.Any<string?>(), Arg.Any<CancellationToken>()))
            .Do(call => calls.Add($"state {(call.Arg<CanonicalDevice>() as SceneControllerDevice)?.LastUsedDial}"));
        sink.ReturnsForAll(Task.CompletedTask);
        var replica = MatterStateHarness.CreateWithManualTime(
            storage: owner.Storage, instanceId: owner.InstanceId, adapter: owner.Adapter, deviceEvents: sink);
        await replica.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);
        sink.When(s => s.DeviceEventOccurredAsync(
                Arg.Any<string>(), Arg.Any<DeviceEventOccurredEvent>(), Arg.Any<string?>(), Arg.Any<DateTimeOffset?>(),
                Arg.Any<CancellationToken>()))
            .Do(_ => calls.Add("event"));
        calls.Clear();

        await DeliverAsync(replica, nodeId, 4, InitialPress);

        calls.Should().Equal("state 2", "event");
    }

    [Fact]
    public async Task A_removed_node_and_a_retired_aggregate_take_the_last_used_dial_with_them()
    {
        const ulong retired = 9338ul;
        var harness = await CommissionAsync(retired, ThreeWheels());
        await UseAsync(harness, retired, 4);
        (await CheckpointAsync(harness)).Should().Contain("lastUsedDials");
        harness.Adapter.ClearClusters();
        harness.Adapter.SetClusterForEndpoint(0, Descriptor, """{"0":[{"0":22,"1":1}],"1":[29],"3":[1]}""");
        harness.Adapter.SetClusterForEndpoint(1, Descriptor, """{"0":[{"0":256,"1":1}],"1":[29,6]}""");
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterOnOff, """{"0": false}""");

        await harness.Plugin.ReinterviewNodeAsync(retired, CancellationToken.None);

        (await CheckpointAsync(harness)).Should().NotContain("lastUsedDials");
        (await harness.Plugin.FabricStore.GetNodeAsync(retired))!.LastUsedDial.Should().BeNull();

        const ulong removed = 9339ul;
        var other = await CommissionAsync(removed, ThreeWheels());
        await DeliverAsync(other, removed, 4, InitialPress);
        await other.DeliverDecommissionResponseAsync(removed, success: true);
        (await CheckpointAsync(other)).Should().NotContain("lastUsedDials");
    }

    [Fact]
    public async Task A_walk_that_is_still_running_is_not_started_again()
    {
        const ulong nodeId = 9340ul;
        var owner = await CommissionAsync(nodeId, ThreeWheels());
        await ForgetStoredDialsAsync(owner, nodeId);
        var discovery = new TaskCompletionSource();
        var sink = Substitute.For<IDeviceEventSink>();
        sink.ReturnsForAll(Task.CompletedTask);
        sink.DeviceDiscoveredAsync(Arg.Any<TypedDiscoveredDevice>(), Arg.Any<CancellationToken>())
            .Returns(discovery.Task);
        var replica = MatterStateHarness.CreateWithManualTime(
            storage: owner.Storage, instanceId: owner.InstanceId, adapter: owner.Adapter, deviceEvents: sink);
        await DeliverAsync(replica, nodeId, 1, InitialPress);
        var walk = replica.Plugin.LastReinterviewTask;

        replica.Time!.Advance(TimeSpan.FromMinutes(2));
        await DeliverAsync(replica, nodeId, 1, InitialPress);

        replica.Plugin.LastReinterviewTask.Should().BeSameAs(walk);
        discovery.SetResult();
        await walk;
    }

    [Fact]
    public async Task The_event_is_raised_when_the_state_publication_throws()
    {
        const ulong nodeId = 9342ul;
        var owner = await CommissionAsync(nodeId, ThreeWheels());
        var sink = Substitute.For<IDeviceEventSink>();
        sink.ReturnsForAll(Task.CompletedTask);
        var replica = MatterStateHarness.CreateWithManualTime(
            storage: owner.Storage, instanceId: owner.InstanceId, adapter: owner.Adapter, deviceEvents: sink);
        await replica.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);
        sink.DeviceStateChangedAsync(
                Arg.Any<string>(), Arg.Any<CanonicalDevice>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException(new TimeoutException("host is slow")));

        await UseAsync(replica, nodeId, 4);

        await sink.Received(1).DeviceEventOccurredAsync(
            Arg.Any<string>(), Arg.Any<DeviceEventOccurredEvent>(), Arg.Any<string?>(), Arg.Any<DateTimeOffset?>(),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task The_event_is_raised_while_the_save_has_not_finished()
    {
        const ulong nodeId = 9343ul;
        var harness = await CommissionAsync(nodeId, ThreeWheels());
        var release = new TaskCompletionSource();
        ((FakeObjectStorage)harness.Storage).HoldWrites = release.Task;

        await DeliverAsync(harness, nodeId, 4, InitialPress);
        await DeliverAsync(harness, nodeId, 7, InitialPress);

        harness.Sink.Events.Should().HaveCount(2);
        harness.Plugin.LastDialSaveTask.IsCompleted.Should().BeFalse();
        release.SetResult();
        await harness.Plugin.LastDialSaveTask;
        (await harness.Plugin.FabricStore.GetNodeAsync(nodeId))!.LastUsedDial.Should().Be(3);
    }

    [Fact]
    public async Task A_failed_save_is_repeated_by_the_same_dial_after_the_pause()
    {
        const ulong nodeId = 9344ul;
        var harness = await CommissionAsync(nodeId, ThreeWheels());
        var storage = (FakeObjectStorage)harness.Storage;
        storage.FailWrites = true;
        await UseAsync(harness, nodeId, 4);
        harness.Sink.Events.Should().ContainSingle();
        storage.FailWrites = false;

        await UseAsync(harness, nodeId, 4);
        (await harness.Plugin.FabricStore.GetNodeAsync(nodeId))!.LastUsedDial.Should().BeNull();
        harness.Time!.Advance(TimeSpan.FromSeconds(30));
        await UseAsync(harness, nodeId, 4);

        (await harness.Plugin.FabricStore.GetNodeAsync(nodeId))!.LastUsedDial.Should().Be(2);
    }

    [Fact]
    public async Task A_dial_an_old_replica_dropped_from_the_store_is_saved_by_the_next_use()
    {
        const ulong nodeId = 9345ul;
        var harness = await CommissionAsync(nodeId, ThreeWheels());
        await UseAsync(harness, nodeId, 4);
        var store = harness.Plugin.FabricStore;
        await store.SaveNodeAsync((await store.GetNodeAsync(nodeId))! with { Dials = null, LastUsedDial = null });
        harness.Time!.Advance(MatterFabricStore.NodeRevalidationInterval + TimeSpan.FromSeconds(1));

        await UseAsync(harness, nodeId, 4);
        await harness.Plugin.LastReinterviewTask;

        (await store.GetNodeAsync(nodeId))!.LastUsedDial.Should().Be(2);
    }

    [Fact]
    public async Task A_restored_dial_survives_a_battery_report_while_the_store_cannot_be_read()
    {
        const ulong nodeId = 9346ul;
        var owner = await CommissionAsync(nodeId, ThreeWheels());
        await UseAsync(owner, nodeId, 4);
        var replica = Replica(owner);
        await replica.Plugin.RestoreCheckpointAsync(Instance, await CheckpointAsync(owner), CancellationToken.None);
        ((FakeObjectStorage)owner.Storage).FailReads = true;

        await replica.DeliverSubscribeEventAsync(nodeId, 0, PowerSource, 12, "100");

        UsedDials(replica.Sink).Should().NotBeEmpty().And.OnlyContain(dial => dial == 2);
    }

    [Fact]
    public async Task A_read_that_times_out_does_not_hold_back_the_event()
    {
        const ulong nodeId = 9347ul;
        var harness = await CommissionAsync(nodeId, ThreeWheels());
        ((FakeObjectStorage)harness.Storage).ReadError = new TaskCanceledException("storage timed out");
        harness.Time!.Advance(MatterFabricStore.NodeRevalidationInterval + TimeSpan.FromSeconds(1));

        await DeliverAsync(harness, nodeId, 4, InitialPress);

        Steps(harness.Sink).Should().Equal(1);
    }

    [Fact]
    public async Task A_walk_that_finds_fewer_dials_than_the_position_drops_it()
    {
        const ulong nodeId = 9348ul;
        var harness = await CommissionAsync(nodeId, ThreeWheels());
        await UseAsync(harness, nodeId, 7);
        Serve(harness.Adapter,
            [UpTags(1), DownTags(1), PushTags(1), Layer(2), Layer(3), Layer(4), Layer(5), Layer(6), Layer(7)]);

        await harness.Plugin.ReinterviewNodeAsync(nodeId, CancellationToken.None);

        (await CheckpointAsync(harness)).Should().NotContain("lastUsedDials");
        (await harness.Plugin.FabricStore.GetNodeAsync(nodeId))!.LastUsedDial.Should().BeNull();
    }
}
