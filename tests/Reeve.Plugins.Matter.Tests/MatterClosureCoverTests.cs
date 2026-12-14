using System.Reflection;
using AwesomeAssertions;
using Reeve.Contracts.Devices.Canonical;
using Reeve.PluginAbstractions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterClosureCoverTests
{
    private const string SourceId = "9:1";
    private static readonly Guid Id = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private const uint Positioning = 0x01;
    private const uint MotionLatching = 0x02;
    private const uint Instantaneous = 0x04;
    private const uint Modulation = 0x80;

    private const uint StopCommand = 0x00;
    private const uint MoveToCommand = 0x01;
    private const uint SetTargetCommand = 0x00;
    private const int TimedInvokeWindowMs = 10_000;

    private static string ClosureControl(
        uint features, int mainState = 0, string overallCurrentState = "null", string acceptedCommands = "[0,1]")
        => $$"""{"1":{{mainState}},"3":{{overallCurrentState}},"4":null,"65529":{{acceptedCommands}},"65532":{{features}}}""";

    private static string ClosureDimension(uint features, string currentState = "null", string acceptedCommands = "[0,1]")
        => $$"""{"0":{{currentState}},"1":null,"65529":{{acceptedCommands}},"65532":{{features}}}""";

    private static IReadOnlyDictionary<uint, string> Endpoint(uint clusterId, string json)
        => new Dictionary<uint, string> { [clusterId] = json };

    private static DiscoveredCoverDevice Discover(uint deviceTypeId, uint clusterId, string json)
        => MatterClusterMapper.Map(SourceId, "Closure", Endpoint(clusterId, json), [deviceTypeId])
            .Should().BeOfType<DiscoveredCoverDevice>().Subject;

    private static CoverDevice Publish(uint deviceTypeId, uint clusterId, string json)
        => MatterStateTranslator.Translate(
                Id, SourceId, "Closure", Endpoint(clusterId, json), online: true, lastUpdateUtc: null, deviceTypeId: deviceTypeId)
            .Should().BeOfType<CoverDevice>().Subject;

    private static MatterStateHarness Harness(uint clusterId, string json)
    {
        var harness = MatterStateHarness.Create();
        MatterPluginTestSeam.SeedAccumulatorCluster(harness.Plugin, SourceId, clusterId, json);
        return harness;
    }

    private static MatterStateHarness HarnessDeclaring(uint deviceTypeId, uint clusterId, string json)
    {
        var harness = Harness(clusterId, json);
        MatterPluginTestSeam.SeedDeviceTypeId(harness.Plugin, SourceId, deviceTypeId);
        return harness;
    }

    private static DeviceCommand State(string token) => new(DeviceType.Cover,
        [new DeviceCommandValue("cover.state", CapabilityKind.Enum, TokenValue: token)]);

    private static DeviceCommand Position(double percent) => new(DeviceType.Cover,
        [new DeviceCommandValue("cover.position", CapabilityKind.Number, NumberValue: percent)]);

    [Fact]
    public void A_closure_with_positioning_is_a_cover_that_opens_closes_and_stops()
    {
        var cover = Discover(
            MatterClusterMapper.DeviceTypeClosure, MatterClusterMapper.ClusterClosureControl, ClosureControl(Positioning));

        cover.StateControl.Should().NotBeNull();
        cover.StateControl!.IsControllable.Should().BeTrue();
        cover.StateControl.AllowedValues.Should().BeEquivalentTo(
            [CoverStateTokens.Open, CoverStateTokens.Close, CoverStateTokens.Stop]);
        cover.Position.IsControllable.Should().BeFalse("a closure reports only discrete positions, so it is driven by the state verbs");
        cover.Moving.Should().NotBeNull();
        cover.TiltPercent.Should().BeNull();
        cover.DeviceClass.Should().BeNull();
    }

    [Fact]
    public void An_instantaneous_closure_offers_no_stop_and_no_moving()
    {
        var cover = Discover(
            MatterClusterMapper.DeviceTypeClosure, MatterClusterMapper.ClusterClosureControl,
            ClosureControl(Positioning | Instantaneous));

        cover.StateControl!.AllowedValues.Should().BeEquivalentTo([CoverStateTokens.Open, CoverStateTokens.Close]);
        cover.Moving.Should().BeNull();
    }

    [Fact]
    public void A_closure_without_positioning_offers_no_open_or_close()
    {
        var cover = Discover(
            MatterClusterMapper.DeviceTypeClosure, MatterClusterMapper.ClusterClosureControl, ClosureControl(MotionLatching));

        cover.StateControl.Should().BeNull();
    }

    [Fact]
    public void A_closure_panel_with_positioning_is_a_cover_with_a_settable_position()
    {
        var cover = Discover(
            MatterClusterMapper.DeviceTypeClosurePanel, MatterClusterMapper.ClusterClosureDimension, ClosureDimension(Positioning));

        cover.Position.IsControllable.Should().BeTrue();
        cover.StateControl!.AllowedValues.Should().BeEquivalentTo([CoverStateTokens.Open, CoverStateTokens.Close],
            "Closure Dimension has no Stop command");
        cover.Moving.Should().BeNull();
        cover.TiltPercent.Should().BeNull();
    }

    [Fact]
    public void A_closure_panel_without_positioning_offers_no_position_or_state_control()
    {
        var cover = Discover(
            MatterClusterMapper.DeviceTypeClosurePanel, MatterClusterMapper.ClusterClosureDimension, ClosureDimension(MotionLatching));

        cover.Position.IsControllable.Should().BeFalse();
        cover.StateControl.Should().BeNull();
    }

    [Theory]
    [InlineData(MatterClusterMapper.ClusterClosureControl)]
    [InlineData(MatterClusterMapper.ClusterClosureDimension)]
    public void An_endpoint_without_a_device_type_is_a_cover_by_its_closure_cluster(uint clusterId)
    {
        MatterClusterMapper.Map(SourceId, "Closure", Endpoint(clusterId, "{}"), 0u)
            .Should().BeOfType<DiscoveredCoverDevice>();
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 100)]
    [InlineData(2, null)]
    [InlineData(3, null)]
    [InlineData(4, null)]
    [InlineData(5, null)]
    public void A_closure_publishes_its_discrete_position_on_the_open_axis(int currentPosition, int? expected)
    {
        var cover = Publish(
            MatterClusterMapper.DeviceTypeClosure, MatterClusterMapper.ClusterClosureControl,
            ClosureControl(Positioning, overallCurrentState: $$"""{"0":{{currentPosition}},"3":true}"""));

        cover.Position.Should().Be(expected);
    }

    [Fact]
    public void A_closure_whose_current_position_is_unknown_publishes_no_position()
    {
        var cover = Publish(
            MatterClusterMapper.DeviceTypeClosure, MatterClusterMapper.ClusterClosureControl,
            ClosureControl(Positioning, overallCurrentState: """{"0":null,"3":null}"""));

        cover.Position.Should().BeNull();
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(2, false)]
    [InlineData(3, false)]
    public void A_closure_is_moving_only_in_the_Moving_main_state(int mainState, bool expected)
    {
        var cover = Publish(
            MatterClusterMapper.DeviceTypeClosure, MatterClusterMapper.ClusterClosureControl,
            ClosureControl(Positioning, mainState));

        cover.Moving.Should().Be(expected);
    }

    [Fact]
    public void An_instantaneous_closure_publishes_no_moving()
    {
        var cover = Publish(
            MatterClusterMapper.DeviceTypeClosure, MatterClusterMapper.ClusterClosureControl,
            ClosureControl(Positioning | Instantaneous, mainState: 1));

        cover.Moving.Should().BeNull();
    }

    [Fact]
    public void A_closure_without_positioning_publishes_no_position()
    {
        var cover = Publish(
            MatterClusterMapper.DeviceTypeClosure, MatterClusterMapper.ClusterClosureControl,
            ClosureControl(MotionLatching, overallCurrentState: """{"0":1,"1":true,"3":false}"""));

        cover.Position.Should().BeNull();
    }

    [Theory]
    [InlineData(0, 100)]
    [InlineData(10000, 0)]
    [InlineData(2500, 75)]
    [InlineData(5000, 50)]
    public void A_closure_panel_publishes_its_position_on_the_open_axis(int position100ths, int expected)
    {
        var cover = Publish(
            MatterClusterMapper.DeviceTypeClosurePanel, MatterClusterMapper.ClusterClosureDimension,
            ClosureDimension(Positioning, currentState: $$"""{"0":{{position100ths}}}"""));

        cover.Position.Should().Be(expected);
    }

    [Fact]
    public void A_closure_panel_without_a_current_state_publishes_no_position()
    {
        Publish(
                MatterClusterMapper.DeviceTypeClosurePanel, MatterClusterMapper.ClusterClosureDimension, ClosureDimension(Positioning))
            .Position.Should().BeNull();
    }

    [Fact]
    public void A_closure_panel_without_positioning_publishes_no_position()
    {
        Publish(
                MatterClusterMapper.DeviceTypeClosurePanel, MatterClusterMapper.ClusterClosureDimension,
                ClosureDimension(MotionLatching, currentState: """{"1":true}"""))
            .Position.Should().BeNull();
    }

    [Theory]
    [InlineData(CoverStateTokens.Open, 1)]
    [InlineData(CoverStateTokens.Close, 0)]
    public async Task A_closure_opens_and_closes_with_MoveTo_carrying_the_target_position(string token, int targetPosition)
    {
        var harness = Harness(MatterClusterMapper.ClusterClosureControl, ClosureControl(Positioning));

        await harness.Plugin.SendDeviceCommandAsync(SourceId, State(token), CancellationToken.None);

        harness.Adapter.WriteRequests.Should().BeEmpty();
        var invoke = harness.Adapter.InvokeRequests.Should().ContainSingle().Subject;
        invoke.ClusterId.Should().Be(MatterClusterMapper.ClusterClosureControl);
        invoke.CommandId.Should().Be(MoveToCommand);
        invoke.CommandJson.Should().Be($$"""{"0":{{targetPosition}}}""");
        invoke.TimedInvokeTimeoutMs.Should().Be(TimedInvokeWindowMs, "MoveTo is a timed command");
    }

    [Fact]
    public async Task A_closure_stops_with_the_Stop_command()
    {
        var harness = Harness(MatterClusterMapper.ClusterClosureControl, ClosureControl(Positioning));

        await harness.Plugin.SendDeviceCommandAsync(SourceId, State(CoverStateTokens.Stop), CancellationToken.None);

        var invoke = harness.Adapter.InvokeRequests.Should().ContainSingle().Subject;
        invoke.ClusterId.Should().Be(MatterClusterMapper.ClusterClosureControl);
        invoke.CommandId.Should().Be(StopCommand);
        invoke.CommandJson.Should().Be("{}");
    }

    [Fact]
    public async Task A_closure_refuses_a_stop_it_does_not_accept()
    {
        var harness = Harness(MatterClusterMapper.ClusterClosureControl,
            ClosureControl(Positioning | Instantaneous, acceptedCommands: "[1]"));

        var act = async () => await harness.Plugin.SendDeviceCommandAsync(
            SourceId, State(CoverStateTokens.Stop), CancellationToken.None);

        await act.Should().ThrowAsync<MatterCommandNotTranslatableException>();
        harness.Adapter.InvokeRequests.Should().BeEmpty();
    }

    [Theory]
    [InlineData(CoverStateTokens.Open)]
    [InlineData(CoverStateTokens.Close)]
    public async Task A_closure_without_positioning_refuses_open_and_close(string token)
    {
        var harness = Harness(MatterClusterMapper.ClusterClosureControl, ClosureControl(MotionLatching));

        var act = async () => await harness.Plugin.SendDeviceCommandAsync(SourceId, State(token), CancellationToken.None);

        await act.Should().ThrowAsync<MatterCommandNotTranslatableException>();
        harness.Adapter.InvokeRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task A_closure_refuses_a_numeric_position_because_it_only_has_discrete_ones()
    {
        var harness = Harness(MatterClusterMapper.ClusterClosureControl, ClosureControl(Positioning));

        var act = async () => await harness.Plugin.SendDeviceCommandAsync(SourceId, Position(40), CancellationToken.None);

        await act.Should().ThrowAsync<MatterCommandNotTranslatableException>();
        harness.Adapter.InvokeRequests.Should().BeEmpty();
    }

    [Theory]
    [InlineData(CoverStateTokens.Open, 0)]
    [InlineData(CoverStateTokens.Close, 10000)]
    public async Task A_closure_panel_opens_and_closes_with_SetTarget(string token, int position100ths)
    {
        var harness = Harness(MatterClusterMapper.ClusterClosureDimension, ClosureDimension(Positioning));

        await harness.Plugin.SendDeviceCommandAsync(SourceId, State(token), CancellationToken.None);

        var invoke = harness.Adapter.InvokeRequests.Should().ContainSingle().Subject;
        invoke.ClusterId.Should().Be(MatterClusterMapper.ClusterClosureDimension);
        invoke.CommandId.Should().Be(SetTargetCommand);
        invoke.CommandJson.Should().Be($$"""{"0":{{position100ths}}}""");
        invoke.TimedInvokeTimeoutMs.Should().Be(TimedInvokeWindowMs, "SetTarget is a timed command");
    }

    [Theory]
    [InlineData(100, 0)]
    [InlineData(75, 2500)]
    [InlineData(0, 10000)]
    [InlineData(150, 0)]
    public async Task A_closure_panel_moves_to_a_position_on_the_inverted_axis(double percentOpen, int position100ths)
    {
        var harness = Harness(MatterClusterMapper.ClusterClosureDimension, ClosureDimension(Positioning));

        await harness.Plugin.SendDeviceCommandAsync(SourceId, Position(percentOpen), CancellationToken.None);

        var invoke = harness.Adapter.InvokeRequests.Should().ContainSingle().Subject;
        invoke.CommandId.Should().Be(SetTargetCommand);
        invoke.CommandJson.Should().Be($$"""{"0":{{position100ths}}}""");
    }

    [Fact]
    public async Task A_closure_panel_has_no_stop()
    {
        var harness = Harness(MatterClusterMapper.ClusterClosureDimension, ClosureDimension(Positioning));

        var act = async () => await harness.Plugin.SendDeviceCommandAsync(
            SourceId, State(CoverStateTokens.Stop), CancellationToken.None);

        await act.Should().ThrowAsync<MatterCommandNotTranslatableException>();
        harness.Adapter.InvokeRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task A_closure_panel_without_positioning_refuses_a_position()
    {
        var harness = Harness(MatterClusterMapper.ClusterClosureDimension, ClosureDimension(MotionLatching));

        var act = async () => await harness.Plugin.SendDeviceCommandAsync(SourceId, Position(50), CancellationToken.None);

        await act.Should().ThrowAsync<MatterCommandNotTranslatableException>();
        harness.Adapter.InvokeRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task A_window_covering_endpoint_is_still_driven_by_the_window_covering_commands()
    {
        var harness = MatterStateHarness.Create();
        MatterPluginTestSeam.SeedAccumulatorCluster(harness.Plugin, SourceId, MatterClusterMapper.ClusterWindowCovering, "{}");

        await harness.Plugin.SendDeviceCommandAsync(SourceId, State(CoverStateTokens.Open), CancellationToken.None);

        var invoke = harness.Adapter.InvokeRequests.Should().ContainSingle().Subject;
        invoke.ClusterId.Should().Be(MatterClusterMapper.ClusterWindowCovering);
        invoke.CommandId.Should().Be(MatterPlugin.WindowCoveringCommandUpOrOpen);
    }

    [Fact]
    public async Task An_endpoint_with_Closure_Control_and_no_closure_device_type_gets_closure_commands()
    {
        var harness = Harness(MatterClusterMapper.ClusterClosureControl, ClosureControl(Positioning));

        await harness.Plugin.SendDeviceCommandAsync(SourceId, State(CoverStateTokens.Open), CancellationToken.None);

        var invoke = harness.Adapter.InvokeRequests.Should().ContainSingle().Subject;
        invoke.ClusterId.Should().Be(MatterClusterMapper.ClusterClosureControl);
        invoke.CommandId.Should().Be(MoveToCommand);
    }

    [Fact]
    public async Task An_endpoint_with_Closure_Dimension_and_no_closure_device_type_gets_panel_commands()
    {
        var harness = Harness(MatterClusterMapper.ClusterClosureDimension, ClosureDimension(Positioning));

        await harness.Plugin.SendDeviceCommandAsync(SourceId, Position(100), CancellationToken.None);

        var invoke = harness.Adapter.InvokeRequests.Should().ContainSingle().Subject;
        invoke.ClusterId.Should().Be(MatterClusterMapper.ClusterClosureDimension);
        invoke.CommandId.Should().Be(SetTargetCommand);
    }

    [Fact]
    public async Task A_window_covering_command_on_a_replica_that_cannot_vouch_for_its_state_reads_nothing()
    {
        var harness = MatterStateHarness.Create();
        MatterPluginTestSeam.SeedAccumulatorCluster(harness.Plugin, SourceId, MatterClusterMapper.ClusterWindowCovering, "{}");
        MatterPluginTestSeam.MarkObservationIncomplete(harness.Plugin);

        await harness.Plugin.SendDeviceCommandAsync(SourceId, State(CoverStateTokens.Open), CancellationToken.None);

        harness.Adapter.ReadRequests.Should().BeEmpty();
        harness.Adapter.InvokeRequests.Should().ContainSingle()
            .Which.ClusterId.Should().Be(MatterClusterMapper.ClusterWindowCovering);
    }

    [Fact]
    public async Task An_endpoint_with_both_closure_clusters_is_a_closure_in_discovery_state_and_commands()
    {
        var both = new Dictionary<uint, string>
        {
            [MatterClusterMapper.ClusterClosureControl] = ClosureControl(Positioning, overallCurrentState: """{"0":1,"3":true}"""),
            [MatterClusterMapper.ClusterClosureDimension] = ClosureDimension(Positioning, currentState: """{"0":5000}"""),
        };

        var discovered = MatterClusterMapper.Map(SourceId, "Closure", both, 0u)
            .Should().BeOfType<DiscoveredCoverDevice>().Subject;
        var published = MatterStateTranslator.Translate(Id, SourceId, "Closure", both, online: true, lastUpdateUtc: null)
            .Should().BeOfType<CoverDevice>().Subject;
        var harness = MatterStateHarness.Create();
        foreach (var (clusterId, json) in both)
            MatterPluginTestSeam.SeedAccumulatorCluster(harness.Plugin, SourceId, clusterId, json);
        await harness.Plugin.SendDeviceCommandAsync(SourceId, State(CoverStateTokens.Open), CancellationToken.None);

        discovered.StateControl!.AllowedValues.Should().Contain(CoverStateTokens.Stop, "only a closure offers stop");
        published.Position.Should().Be(100, "the closure's discrete FullyOpened, not the panel's 5000");
        harness.Adapter.InvokeRequests.Should().ContainSingle()
            .Which.ClusterId.Should().Be(MatterClusterMapper.ClusterClosureControl);
    }

    [Fact]
    public async Task A_stale_latch_is_read_again_before_the_command_is_refused()
    {
        var harness = Harness(
            MatterClusterMapper.ClusterClosureControl,
            ClosureControl(Positioning | MotionLatching, overallCurrentState: LatchedState));
        MatterPluginTestSeam.MarkObservationIncomplete(harness.Plugin);
        harness.Adapter.SetCluster(
            MatterClusterMapper.ClusterClosureControl,
            ClosureControl(Positioning | MotionLatching, overallCurrentState: """{"0":0,"1":false,"3":false}"""));

        await harness.Plugin.SendDeviceCommandAsync(SourceId, State(CoverStateTokens.Open), CancellationToken.None);

        harness.Adapter.ReadRequests.Should().Contain(r => r.ClusterId == MatterClusterMapper.ClusterClosureControl);
        harness.Adapter.InvokeRequests.Should().ContainSingle().Which.CommandId.Should().Be(MoveToCommand);
    }

    [Fact]
    public async Task A_latch_that_is_fresh_is_refused_even_when_the_cached_state_said_unlatched()
    {
        var harness = Harness(
            MatterClusterMapper.ClusterClosureControl,
            ClosureControl(Positioning | MotionLatching, overallCurrentState: """{"0":0,"1":false,"3":false}"""));
        MatterPluginTestSeam.MarkObservationIncomplete(harness.Plugin);
        harness.Adapter.SetCluster(
            MatterClusterMapper.ClusterClosureControl,
            ClosureControl(Positioning | MotionLatching, overallCurrentState: LatchedState));

        var act = async () => await harness.Plugin.SendDeviceCommandAsync(
            SourceId, State(CoverStateTokens.Open), CancellationToken.None);

        await act.Should().ThrowAsync<MatterCommandNotTranslatableException>().WithMessage("*latched*");
        harness.Adapter.InvokeRequests.Should().BeEmpty();
    }

    private const string LatchedState = """{"0":0,"1":true,"3":false}""";

    [Theory]
    [InlineData(CoverStateTokens.Open)]
    [InlineData(CoverStateTokens.Close)]
    public async Task A_latched_closure_refuses_open_and_close_before_the_wire(string token)
    {
        var harness = Harness(
            MatterClusterMapper.ClusterClosureControl,
            ClosureControl(Positioning | MotionLatching, overallCurrentState: LatchedState));

        var act = async () => await harness.Plugin.SendDeviceCommandAsync(SourceId, State(token), CancellationToken.None);

        (await act.Should().ThrowAsync<MatterCommandNotTranslatableException>())
            .Which.Message.Should().Contain("latched").And.Contain("unlatch it on the device");
        harness.Adapter.InvokeRequests.Should().BeEmpty();
        harness.Adapter.WriteRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task A_latched_closure_can_still_be_stopped()
    {
        var harness = Harness(
            MatterClusterMapper.ClusterClosureControl,
            ClosureControl(Positioning | MotionLatching, overallCurrentState: LatchedState));

        await harness.Plugin.SendDeviceCommandAsync(SourceId, State(CoverStateTokens.Stop), CancellationToken.None);

        harness.Adapter.InvokeRequests.Should().ContainSingle().Which.CommandId.Should().Be(StopCommand);
    }

    [Fact]
    public async Task An_unlatched_closure_opens()
    {
        var harness = Harness(
            MatterClusterMapper.ClusterClosureControl,
            ClosureControl(Positioning | MotionLatching, overallCurrentState: """{"0":0,"1":false,"3":false}"""));

        await harness.Plugin.SendDeviceCommandAsync(SourceId, State(CoverStateTokens.Open), CancellationToken.None);

        harness.Adapter.InvokeRequests.Should().ContainSingle().Which.CommandId.Should().Be(MoveToCommand);
    }

    [Fact]
    public async Task A_closure_whose_latch_is_unknown_is_not_refused_as_latched()
    {
        var harness = Harness(
            MatterClusterMapper.ClusterClosureControl,
            ClosureControl(Positioning | MotionLatching, overallCurrentState: """{"0":0,"1":null,"3":false}"""));

        await harness.Plugin.SendDeviceCommandAsync(SourceId, State(CoverStateTokens.Open), CancellationToken.None);

        harness.Adapter.InvokeRequests.Should().ContainSingle();
    }

    [Theory]
    [InlineData(CoverStateTokens.Open)]
    [InlineData(CoverStateTokens.Close)]
    public async Task A_latched_closure_panel_refuses_open_and_close_before_the_wire(string token)
    {
        var harness = Harness(
            MatterClusterMapper.ClusterClosureDimension,
            ClosureDimension(Positioning | MotionLatching, currentState: """{"0":5000,"1":true}"""));

        var act = async () => await harness.Plugin.SendDeviceCommandAsync(SourceId, State(token), CancellationToken.None);

        (await act.Should().ThrowAsync<MatterCommandNotTranslatableException>())
            .Which.Message.Should().Contain("latched");
        harness.Adapter.InvokeRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task A_latched_closure_panel_refuses_a_position_before_the_wire()
    {
        var harness = Harness(
            MatterClusterMapper.ClusterClosureDimension,
            ClosureDimension(Positioning | MotionLatching, currentState: """{"0":5000,"1":true}"""));

        var act = async () => await harness.Plugin.SendDeviceCommandAsync(SourceId, Position(30), CancellationToken.None);

        await act.Should().ThrowAsync<MatterCommandNotTranslatableException>();
        harness.Adapter.InvokeRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task A_window_covering_command_reads_neither_closure_cluster()
    {
        var harness = MatterStateHarness.Create();
        MatterPluginTestSeam.SeedAccumulatorCluster(harness.Plugin, SourceId, MatterClusterMapper.ClusterWindowCovering, "{}");

        await harness.Plugin.SendDeviceCommandAsync(SourceId, State(CoverStateTokens.Open), CancellationToken.None);

        harness.Adapter.ReadRequests.Select(r => r.ClusterId).Should().NotContain(
            [MatterClusterMapper.ClusterClosureControl, MatterClusterMapper.ClusterClosureDimension]);
        harness.Adapter.InvokeRequests.Should().ContainSingle()
            .Which.ClusterId.Should().Be(MatterClusterMapper.ClusterWindowCovering);
    }

    [Theory]
    [InlineData(MatterClusterMapper.DeviceTypeClosure)]
    [InlineData(MatterClusterMapper.DeviceTypeClosurePanel)]
    public void A_closure_endpoint_whose_closure_cluster_was_not_read_is_not_a_cover(uint deviceTypeId)
    {
        var battery = new Dictionary<uint, string> { [MatterClusterMapper.ClusterPowerSource] = """{"12":180,"14":0}""" };

        var discovered = MatterClusterMapper.Map(SourceId, "Closure", battery, [deviceTypeId]);

        discovered.Should().BeOfType<DiscoveredUnknownDevice>();
        MatterStateTranslator.Translate(
                Id, SourceId, "Closure", battery, online: true, lastUpdateUtc: null, deviceTypeId: deviceTypeId)
            .Should().BeNull();
    }

    [Fact]
    public void An_endpoint_without_a_closure_device_type_and_closure_clusters_stays_a_window_covering()
    {
        var battery = new Dictionary<uint, string> { [MatterClusterMapper.ClusterPowerSource] = """{"12":180,"14":0}""" };

        var discovered = MatterClusterMapper.Map(
            SourceId, "Blind", battery, [MatterClusterMapper.DeviceTypeWindowCovering]);

        var cover = discovered.Should().BeOfType<DiscoveredCoverDevice>().Subject;
        cover.Position.IsControllable.Should().BeTrue();
        cover.StateControl!.AllowedValues.Should().Contain(CoverStateTokens.Stop);
    }

    [Theory]
    [InlineData(MatterClusterMapper.DeviceTypeClosure, CoverStateTokens.Open)]
    [InlineData(MatterClusterMapper.DeviceTypeClosure, CoverStateTokens.Stop)]
    [InlineData(MatterClusterMapper.DeviceTypeClosurePanel, CoverStateTokens.Close)]
    public async Task A_closure_endpoint_whose_closure_cluster_was_not_read_is_never_commanded_as_a_window_covering(
        uint deviceTypeId, string token)
    {
        var harness = HarnessDeclaring(
            deviceTypeId, MatterClusterMapper.ClusterPowerSource, """{"12":180,"14":0}""");

        var act = async () => await harness.Plugin.SendDeviceCommandAsync(SourceId, State(token), CancellationToken.None);

        await act.Should().ThrowAsync<MatterCommandNotTranslatableException>().WithMessage("*was not read*");
        harness.Adapter.WriteRequests.Should().BeEmpty();
        harness.Adapter.InvokeRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task A_closure_endpoint_whose_closure_cluster_was_read_is_commanded_as_a_closure()
    {
        var harness = HarnessDeclaring(
            MatterClusterMapper.DeviceTypeClosure, MatterClusterMapper.ClusterClosureControl, ClosureControl(Positioning));

        await harness.Plugin.SendDeviceCommandAsync(SourceId, State(CoverStateTokens.Open), CancellationToken.None);

        harness.Adapter.InvokeRequests.Should().ContainSingle()
            .Which.ClusterId.Should().Be(MatterClusterMapper.ClusterClosureControl);
    }

    [Theory]
    [InlineData(Positioning | Modulation)]
    [InlineData(Positioning | Modulation | MotionLatching)]
    public void A_closure_panel_with_modulation_declares_and_publishes_no_position(uint features)
    {
        var json = ClosureDimension(features, currentState: """{"0":5000}""");

        var cover = Discover(MatterClusterMapper.DeviceTypeClosurePanel, MatterClusterMapper.ClusterClosureDimension, json);
        var published = Publish(MatterClusterMapper.DeviceTypeClosurePanel, MatterClusterMapper.ClusterClosureDimension, json);

        cover.Position.IsControllable.Should().BeFalse();
        cover.StateControl.Should().BeNull();
        published.Position.Should().BeNull();
    }

    [Theory]
    [InlineData(Positioning | 0x20)]
    [InlineData(Positioning | 0x40)]
    public void A_closure_panel_that_translates_or_rotates_keeps_its_position(uint features)
    {
        var json = ClosureDimension(features, currentState: """{"0":2500}""");

        var cover = Discover(MatterClusterMapper.DeviceTypeClosurePanel, MatterClusterMapper.ClusterClosureDimension, json);
        var published = Publish(MatterClusterMapper.DeviceTypeClosurePanel, MatterClusterMapper.ClusterClosureDimension, json);

        cover.Position.IsControllable.Should().BeTrue();
        cover.StateControl.Should().NotBeNull();
        published.Position.Should().Be(75);
    }

    [Theory]
    [InlineData(CoverStateTokens.Open)]
    [InlineData(CoverStateTokens.Close)]
    public async Task A_closure_panel_with_modulation_refuses_open_and_close(string token)
    {
        var harness = Harness(MatterClusterMapper.ClusterClosureDimension, ClosureDimension(Positioning | Modulation));

        var act = async () => await harness.Plugin.SendDeviceCommandAsync(SourceId, State(token), CancellationToken.None);

        await act.Should().ThrowAsync<MatterCommandNotTranslatableException>().WithMessage("*Modulation*");
        harness.Adapter.InvokeRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task A_closure_panel_with_modulation_refuses_a_position()
    {
        var harness = Harness(MatterClusterMapper.ClusterClosureDimension, ClosureDimension(Positioning | Modulation));

        var act = async () => await harness.Plugin.SendDeviceCommandAsync(SourceId, Position(50), CancellationToken.None);

        await act.Should().ThrowAsync<MatterCommandNotTranslatableException>().WithMessage("*Modulation*");
        harness.Adapter.InvokeRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task An_endpoint_listing_window_covering_before_closure_is_a_window_covering_in_discovery_state_and_commands()
    {
        var snapshot = new Dictionary<uint, string> { [MatterClusterMapper.ClusterWindowCovering] = "{}" };
        uint[] deviceTypes = [MatterClusterMapper.DeviceTypeWindowCovering, MatterClusterMapper.DeviceTypeClosure];

        MatterClusterMapper.Map(SourceId, "Blind", snapshot, deviceTypes)
            .Should().BeOfType<DiscoveredCoverDevice>();
        MatterStateTranslator.Translate(
                Id, SourceId, "Blind", snapshot, online: true, lastUpdateUtc: null,
                deviceTypeId: MatterClusterMapper.DeviceTypeWindowCovering)
            .Should().BeOfType<CoverDevice>();

        var stored = (uint)typeof(MatterPlugin)
            .GetMethod("ClassifiedDeviceTypeId", BindingFlags.NonPublic | BindingFlags.Static)!
            .Invoke(null, [deviceTypes, deviceTypes[0]])!;
        MatterStateTranslator.Translate(
                Id, SourceId, "Blind", snapshot, online: true, lastUpdateUtc: null, deviceTypeId: stored)
            .Should().BeOfType<CoverDevice>();

        var harness = HarnessDeclaring(stored, MatterClusterMapper.ClusterWindowCovering, "{}");
        await harness.Plugin.SendDeviceCommandAsync(SourceId, State(CoverStateTokens.Open), CancellationToken.None);

        harness.Adapter.InvokeRequests.Should().ContainSingle()
            .Which.ClusterId.Should().Be(MatterClusterMapper.ClusterWindowCovering);
    }
}
