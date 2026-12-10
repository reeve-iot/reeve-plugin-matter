using AwesomeAssertions;
using Reeve.Contracts.Devices.Canonical;
using Reeve.PluginAbstractions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterColdReplicaCommandTests
{
    private const string RunModeJson = """
    {"0":[{"0":"Idle","1":0,"2":[{"1":16384}]},{"0":"Clean","1":7,"2":[{"1":16385}]}],"1":0}
    """;

    private static string Area(int id, string name) =>
        $"{{\"0\":{id},\"1\":null,\"2\":{{\"0\":{{\"0\":\"{name}\",\"1\":null,\"2\":null}},\"1\":null}}}}";

    private static readonly string ServiceAreaJson =
        $"{{\"0\":[{Area(1, "Kitchen")},{Area(2, "Lounge")}]}}";

    private static DeviceCommand Rooms(params string[] tokens) =>
        new(DeviceType.Vacuum, [DeviceCommandValue.TokenSet("vacuum.selectedAreas", tokens)]);

    [Theory]
    [InlineData(DeviceType.Vacuum, "vacuum.command", "start", new uint[] { 0x0061, 0x0054 })]
    [InlineData(DeviceType.Vacuum, "vacuum.command", "stop", new uint[] { 0x0054 })]
    [InlineData(DeviceType.Vacuum, "vacuum.command", "pause", new uint[] { })]
    [InlineData(DeviceType.Vacuum, "vacuum.command", "locate", new uint[] { })]
    public void What_a_command_consults_is_derived_from_the_translation_not_from_a_list(
        DeviceType deviceType, string key, string token, uint[] expected)
    {
        var consulted = MatterCommandTranslator.ClustersConsultedBy(
            new DeviceCommand(deviceType, [new DeviceCommandValue(key, CapabilityKind.Enum, TokenValue: token)]),
            new Dictionary<uint, string>());

        consulted.Should().BeEquivalentTo(expected);
    }

    [Fact]
    public void A_cluster_already_present_is_still_reported_as_consulted()
    {
        var consulted = MatterCommandTranslator.ClustersConsultedBy(
            new DeviceCommand(DeviceType.Vacuum,
                [new DeviceCommandValue("vacuum.command", CapabilityKind.Enum, TokenValue: "stop")]),
            new Dictionary<uint, string> { [MatterClusterMapper.ClusterRvcRunMode] = RunModeJson });

        consulted.Should().Contain(MatterClusterMapper.ClusterRvcRunMode);
    }

    [Fact]
    public void Device_types_nobody_registered_are_covered_by_the_same_derivation()
    {
        MatterCommandTranslator.ClustersConsultedBy(
            new DeviceCommand(DeviceType.Climate,
                [new DeviceCommandValue("climate.targetTemperature", CapabilityKind.Number, NumberValue: 18.0)]),
            new Dictionary<uint, string>())
            .Should().Contain(MatterClusterMapper.ClusterThermostat);

        MatterCommandTranslator.ClustersConsultedBy(
            new DeviceCommand(DeviceType.Camera,
                [new DeviceCommandValue("camera.speakerVolume", CapabilityKind.Number, NumberValue: 50.0)]),
            new Dictionary<uint, string>())
            .Should().Contain(MatterClusterMapper.ClusterCameraAvStreamManagement);
    }

    [Fact]
    public async Task A_colour_command_is_routed_by_a_cluster_the_replica_reads_for_itself()
    {
        MatterCommandTranslator.ClustersConsultedBy(
            new DeviceCommand(DeviceType.Light,
                [DeviceCommandValue.Color("light.color", new ColorValue(255, 0, 0))]),
            new Dictionary<uint, string>())
            .Should().Contain(MatterClusterMapper.ClusterColorControl);

        var harness = MatterStateHarness.Create();
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterColorControl, "{\"65532\":16}");

        var send = async () => await harness.Plugin.SendDeviceCommandAsync(
            "9:1",
            new DeviceCommand(DeviceType.Light,
                [DeviceCommandValue.Color("light.color", new ColorValue(255, 0, 0))]),
            CancellationToken.None);

        await send.Should().ThrowAsync<MatterCommandNotTranslatableException>(
            "a colour this bulb cannot show is a command that did not happen, not one to report as done");
        harness.Adapter.ReadRequests.Should().Contain(r => r.ClusterId == MatterClusterMapper.ClusterColorControl);
        harness.Adapter.InvokeRequests.Should().BeEmpty("a colour-temperature-only bulb takes neither colour command");
        harness.Adapter.WriteRequests.Should().NotContain(w => w.ClusterId == MatterClusterMapper.ClusterColorControl);
    }

    [Fact]
    public async Task Choosing_rooms_on_a_replica_that_saw_no_reports_reads_the_areas_and_still_sends()
    {
        var harness = MatterStateHarness.Create();
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterServiceArea, ServiceAreaJson);

        await harness.Plugin.SendDeviceCommandAsync("9:1", Rooms("Kitchen"), CancellationToken.None);

        harness.Adapter.ReadRequests.Should()
            .Contain(r => r.ClusterId == MatterClusterMapper.ClusterServiceArea,
                "the areas have to come from the device when no report ever arrived here");
        var invoke = harness.Adapter.InvokeRequests.Should().ContainSingle().Subject;
        invoke.ClusterId.Should().Be(MatterClusterMapper.ClusterServiceArea);
        invoke.CommandJson.Should().Be("{\"0\":[1]}");
    }

    [Fact]
    public async Task A_verb_on_a_cold_replica_reads_the_run_modes_and_still_sends()
    {
        var harness = MatterStateHarness.Create();
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterRvcRunMode, RunModeJson);

        await harness.Plugin.SendDeviceCommandAsync(
            "9:1",
            new DeviceCommand(DeviceType.Vacuum, [new DeviceCommandValue("vacuum.command", CapabilityKind.Enum, TokenValue: "start")]),
            CancellationToken.None);

        var invoke = harness.Adapter.InvokeRequests.Should().ContainSingle().Subject;
        invoke.ClusterId.Should().Be(MatterClusterMapper.ClusterRvcRunMode);

        invoke.CommandJson.Should().Be("{\"0\":7}", "Clean is the tagged mode, and it is ordinal 7 here");
        harness.Adapter.ReadRequests.Should().Contain(r => r.ClusterId == MatterClusterMapper.ClusterRvcRunMode);
    }

    [Fact]
    public async Task Only_the_missing_cluster_is_read_not_every_cluster_the_command_names()
    {
        var harness = MatterStateHarness.Create();
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterRvcRunMode, RunModeJson);
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterRvcOperationalState, "{\"4\":0}");
        MatterPluginTestSeam.SeedAccumulatorCluster(
            harness.Plugin, "9:1", MatterClusterMapper.ClusterRvcRunMode, RunModeJson);

        await harness.Plugin.SendDeviceCommandAsync(
            "9:1",
            new DeviceCommand(DeviceType.Vacuum, [new DeviceCommandValue("vacuum.command", CapabilityKind.Enum, TokenValue: "start")]),
            CancellationToken.None);

        harness.Adapter.ReadRequests.Should().ContainSingle()
            .Which.ClusterId.Should().Be(MatterClusterMapper.ClusterRvcOperationalState);
    }

    [Fact]
    public async Task A_verb_that_reads_nothing_costs_no_round_trip()
    {
        var harness = MatterStateHarness.Create();

        await harness.Plugin.SendDeviceCommandAsync(
            "9:1",
            new DeviceCommand(DeviceType.Vacuum,
                [new DeviceCommandValue("vacuum.command", CapabilityKind.Enum, TokenValue: "return_to_base")]),
            CancellationToken.None);

        harness.Adapter.ReadRequests.Should().BeEmpty();
        harness.Adapter.InvokeRequests.Should().ContainSingle();
    }

    [Fact]
    public async Task Nothing_is_read_for_a_device_whose_state_already_arrived()
    {
        var harness = MatterStateHarness.Create();
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterServiceArea, ServiceAreaJson);
        MatterPluginTestSeam.SeedAccumulatorCluster(
            harness.Plugin, "9:1", MatterClusterMapper.ClusterServiceArea, ServiceAreaJson);

        await harness.Plugin.SendDeviceCommandAsync("9:1", Rooms("Lounge"), CancellationToken.None);

        harness.Adapter.ReadRequests.Should().BeEmpty("the state was already here");
        harness.Adapter.InvokeRequests.Should().ContainSingle()
            .Which.CommandJson.Should().Be("{\"0\":[2]}");
    }

    [Fact]
    public async Task A_halt_carrying_an_echoed_empty_picker_still_halts_on_a_cold_replica()
    {
        var harness = MatterStateHarness.Create();
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterRvcRunMode, RunModeJson);
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterServiceArea, ServiceAreaJson);

        await harness.Plugin.SendDeviceCommandAsync(
            "9:1",
            new DeviceCommand(DeviceType.Vacuum,
            [
                new DeviceCommandValue("vacuum.command", CapabilityKind.Enum, TokenValue: "return_to_base"),
                DeviceCommandValue.TokenSet("vacuum.selectedAreas", []),
            ]),
            CancellationToken.None);

        harness.Adapter.InvokeRequests.Should().ContainSingle()
            .Which.ClusterId.Should().Be(MatterClusterMapper.ClusterRvcOperationalState);
    }

    [Fact]
    public async Task What_a_command_reads_does_not_become_accumulated_state()
    {
        var harness = MatterStateHarness.Create();
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterServiceArea, ServiceAreaJson);

        var act = async () => await harness.Plugin.SendDeviceCommandAsync(
            "9:1", Rooms("Attic"), CancellationToken.None);
        await act.Should().ThrowAsync<MatterCommandNotTranslatableException>();

        harness.Adapter.ReadRequests.Should().Contain(r => r.ClusterId == MatterClusterMapper.ClusterServiceArea);
        MatterPluginTestSeam.AccumulatorSnapshot(harness.Plugin, "9:1")
            .Should().BeEmpty("the read served this command and nothing more");
    }

    [Fact]
    public async Task A_cluster_that_answers_with_nothing_is_not_treated_as_present()
    {
        var harness = MatterStateHarness.Create();
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterServiceArea, "{}");

        var act = async () => await harness.Plugin.SendDeviceCommandAsync(
            "9:1", Rooms(), CancellationToken.None);

        await act.Should().ThrowAsync<MatterCommandNotTranslatableException>();
        harness.Adapter.InvokeRequests.Should().BeEmpty("a device that answered nothing was asked for nothing");
    }

    [Fact]
    public async Task A_cooling_thermostat_on_a_cold_replica_is_not_told_to_heat()
    {
        var harness = MatterStateHarness.Create();
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterThermostat, "{\"65532\":2}");

        await harness.Plugin.SendDeviceCommandAsync(
            "9:1",
            new DeviceCommand(DeviceType.Climate,
                [new DeviceCommandValue("climate.targetTemperature", CapabilityKind.Number, NumberValue: 18.0)]),
            CancellationToken.None);

        var write = harness.Adapter.WriteRequests.Should().ContainSingle().Subject;
        write.AttributeId.Should().Be(0x0011u, "a cool-only device takes the COOLING setpoint");
        write.ValueJson.Should().Be("1800");
    }

    [Fact]
    public async Task A_gateway_blip_during_the_read_still_reports_the_original_diagnosis()
    {
        var harness = MatterStateHarness.Create();
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterServiceArea, ServiceAreaJson);
        harness.Adapter.NoSessionAfterReads = 0;

        var act = async () => await harness.Plugin.SendDeviceCommandAsync(
            "9:1", Rooms("Kitchen"), CancellationToken.None);

        (await act.Should().ThrowAsync<MatterCommandNotTranslatableException>())
            .Which.Message.Should().Contain("vacuum.selectedAreas",
                "the operator needs what could not be translated, not what the read hit on the way");
    }

    [Fact]
    public void A_translation_that_walks_the_snapshot_instead_of_looking_a_cluster_up_is_refused()
    {
        var command = new DeviceCommand(DeviceType.Vacuum,
            [new DeviceCommandValue("vacuum.command", CapabilityKind.Enum, TokenValue: "stop")]);

        var probe = new MatterSnapshotProbe(new Dictionary<uint, string>());
        MatterCommandTranslator.TranslateInvokes(command, probe);
        probe.GetConsulted().Should().Contain(MatterClusterMapper.ClusterRvcRunMode, "a lookup by id is recorded");

        FluentActions.Invoking(() => probe.Keys.ToList()).Should().Throw<NotSupportedException>();
        FluentActions.Invoking(() => probe.Values.ToList()).Should().Throw<NotSupportedException>();
        FluentActions.Invoking(() => probe.Count).Should().Throw<NotSupportedException>();
        FluentActions.Invoking(() => probe.ToList()).Should().Throw<NotSupportedException>();
    }
}
