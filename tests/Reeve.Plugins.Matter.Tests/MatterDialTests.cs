using System.Text.Json;
using AwesomeAssertions;
using Microsoft.Extensions.Logging;
using Reeve.Contracts;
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

    private static string Layer(int layer) => Tag(8, layer, layer.ToString());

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

        var before = Channels(plain).ToDictionary(c => c.Index, c => c.SourceId);

        Channels(dials).Should().AllSatisfy(c => c.SourceId.Should().Be(before[c.Index]));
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
            .Should().ContainSingle().Which.message.Should().Contain("endpoint 3 ");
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

        await DeliverAsync(replica, nodeId, 1, InitialPress);
        await DeliverAsync(replica, nodeId, 1, Ongoing, 3);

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

    [Fact]
    public async Task Removing_the_node_drops_its_open_sequences()
    {
        const ulong nodeId = 9314ul;
        var harness = await CommissionAsync(nodeId, ThreeWheels());
        await DeliverAsync(harness, nodeId, 1, InitialPress);

        await harness.DeliverDecommissionResponseAsync(nodeId, success: true);

        var checkpoint = await harness.Plugin.CreateCheckpointAsync(Instance, CancellationToken.None);
        (checkpoint?.Json ?? "").Should().NotContain("dialSequences");
    }

    [Fact]
    public async Task A_folded_remote_with_no_recorded_dials_is_walked_once_on_reconnect()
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
}
