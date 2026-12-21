using AwesomeAssertions;
using Reeve.Contracts.Devices.Canonical;
using Reeve.PluginAbstractions;
using Reeve.Plugins.Matter;
using Xunit;
using static Reeve.Plugins.Matter.MatterCommandTranslator;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterApplianceTests
{
    private const string SourceId = "66:1";
    private const uint OnOff = MatterClusterMapper.ClusterOnOff;
    private const uint OperationalState = MatterClusterMapper.ClusterOperationalState;
    private const uint WasherMode = MatterClusterMapper.ClusterLaundryWasherMode;
    private const uint DishwasherMode = MatterClusterMapper.ClusterDishwasherMode;
    private const uint MicrowaveMode = MatterClusterMapper.ClusterMicrowaveOvenMode;
    private const uint Thermostat = MatterClusterMapper.ClusterThermostat;
    private const uint WaterHeaterMode = MatterClusterMapper.ClusterWaterHeaterMode;
    private const uint Washer = MatterClusterMapper.DeviceTypeLaundryWasher;
    private const uint WaterHeaterType = MatterClusterMapper.DeviceTypeWaterHeater;

    private const string StateJson =
        """{"0":["Rinse","Spin"],"1":1,"2":540,"4":1,"5":{"0":0},"65529":[0,1,2,3],"65531":[0,1,2,4,5]}""";
    private const string ModesJson =
        """{"0":[{"0":"Normal","1":0,"2":[{"1":16384}]},{"0":"Delicate","1":3,"2":[{"1":16385}]}],"1":3,"65529":[0]}""";

    private static Dictionary<uint, string> Appliance(params (uint Cluster, string Json)[] clusters) =>
        clusters.ToDictionary(c => c.Cluster, c => c.Json);

    private static DiscoveredApplianceDevice Discover(IReadOnlyDictionary<uint, string> clusters, uint deviceType = Washer) =>
        MatterClusterMapper.Map(SourceId, "Appliance", clusters, [deviceType])
            .Should().BeOfType<DiscoveredApplianceDevice>().Subject;

    private static ApplianceDevice State(IReadOnlyDictionary<uint, string> clusters, uint deviceType = Washer) =>
        MatterStateTranslator.Translate(Guid.Empty, SourceId, "Appliance", clusters, true, null, deviceType)
            .Should().BeOfType<ApplianceDevice>().Subject;

    private static DeviceCommandValue Token(string key, string token) => new(key, CapabilityKind.Enum, TokenValue: token);

    private static DeviceCommandValue Open(string key, string label) => new(key, CapabilityKind.OpenEnum, TextValue: label);

    private static DeviceCommandValue Flag(string key, bool on) => new(key, CapabilityKind.Toggle, BoolValue: on);

    private static DeviceCommand Cmd(DeviceType type, DeviceCommandValue value) => new(type, [value]);

    [Theory]
    [InlineData(MatterClusterMapper.DeviceTypeLaundryWasher, ApplianceDeviceClassTokens.LaundryWasher)]
    [InlineData(MatterClusterMapper.DeviceTypeLaundryDryer, ApplianceDeviceClassTokens.LaundryDryer)]
    [InlineData(MatterClusterMapper.DeviceTypeDishwasher, ApplianceDeviceClassTokens.Dishwasher)]
    [InlineData(MatterClusterMapper.DeviceTypeMicrowaveOven, ApplianceDeviceClassTokens.MicrowaveOven)]
    public void The_device_type_names_the_appliance_on_both_sides(uint deviceType, string token)
    {
        var clusters = Appliance((OperationalState, StateJson));

        Discover(clusters, deviceType).DeviceClass!.AllowedValues.Should().Equal(token);
        State(clusters, deviceType).DeviceClass.Should().Be(token);
    }

    [Fact]
    public void A_washer_declares_each_member_its_clusters_serve()
    {
        var device = Discover(Appliance((OperationalState, StateJson), (WasherMode, ModesJson), (OnOff, """{"0":true}""")));

        device.OperationalState!.AllowedValues.Should().Equal(ApplianceOperationalStateTokens.All);
        device.Command!.AllowedValues.Should().Equal(
            ApplianceCommandTokens.Start, ApplianceCommandTokens.Pause, ApplianceCommandTokens.Resume, ApplianceCommandTokens.Stop);
        device.Mode!.AllowedValues.Should().Equal("Normal", "Delicate");
        device.Mode.IsControllable.Should().BeTrue();
        device.Mode.Options!.Select(o => o.SourceId).Should().Equal("0", "3");
        device.Phase.Should().NotBeNull();
        device.RemainingTime.Should().NotBeNull();
        device.Error.Should().NotBeNull();
        device.IsOn!.IsControllable.Should().BeTrue();
    }

    [Fact]
    public void An_appliance_declares_nothing_its_clusters_leave_out()
    {
        var device = Discover(Appliance((OperationalState, """{"4":0,"65529":[0],"65531":[4]}""")));

        device.Command!.AllowedValues.Should().Equal(ApplianceCommandTokens.Pause);
        new object?[] { device.Mode, device.Phase, device.RemainingTime, device.Error, device.IsOn }
            .Should().AllSatisfy(member => member.Should().BeNull());
    }

    [Fact]
    public void A_phase_needs_both_the_phase_list_and_the_current_phase()
    {
        Discover(Appliance((OperationalState, """{"0":["A"],"4":0}"""))).Phase.Should().BeNull();
        Discover(Appliance((OperationalState, """{"1":0,"4":0}"""))).Phase.Should().BeNull();
    }

    [Fact]
    public void A_mode_the_device_cannot_change_is_declared_read_only()
    {
        var device = Discover(Appliance(
            (OperationalState, StateJson), (WasherMode, """{"0":[{"0":"Normal","1":0,"2":[]}],"1":0,"65529":[]}""")));

        device.Mode!.IsControllable.Should().BeFalse();
    }

    [Theory]
    [InlineData(MatterClusterMapper.DeviceTypeLaundryDryer, WasherMode)]
    [InlineData(MatterClusterMapper.DeviceTypeDishwasher, DishwasherMode)]
    [InlineData(MatterClusterMapper.DeviceTypeMicrowaveOven, MicrowaveMode)]
    public void The_mode_comes_from_the_mode_cluster_of_the_device_type_and_from_no_other(uint deviceType, uint modeCluster)
    {
        var own = Appliance((OperationalState, StateJson), (modeCluster, ModesJson));
        var foreign = Appliance((OperationalState, StateJson),
            (new[] { WasherMode, DishwasherMode, MicrowaveMode }.First(c => c != modeCluster), ModesJson));

        Discover(own, deviceType).Mode.Should().NotBeNull();
        State(own, deviceType).Mode.Should().Be("Delicate");
        Discover(foreign, deviceType).Mode.Should().BeNull();
        State(foreign, deviceType).Mode.Should().BeNull();
    }

    [Theory]
    [InlineData(0, ApplianceOperationalStateTokens.Stopped)]
    [InlineData(1, ApplianceOperationalStateTokens.Running)]
    [InlineData(2, ApplianceOperationalStateTokens.Paused)]
    [InlineData(3, ApplianceOperationalStateTokens.Error)]
    [InlineData(0x40, null)]
    [InlineData(0x81, null)]
    public void Only_the_four_base_states_are_reported_and_any_other_is_unknown(int state, string? token)
    {
        State(Appliance((OperationalState, $$"""{"4":{{state}}}"""))).OperationalState.Should().Be(token);
    }

    [Fact]
    public void The_phase_is_the_entry_of_the_phase_list_the_current_phase_points_at()
    {
        State(Appliance((OperationalState, StateJson))).Phase.Should().Be("Spin");
        State(Appliance((OperationalState, """{"0":["Rinse"],"1":null,"4":1}"""))).Phase.Should().BeNull();
        State(Appliance((OperationalState, """{"0":["Rinse"],"1":4,"4":1}"""))).Phase.Should().BeNull();
        State(Appliance((OperationalState, """{"0":null,"1":0,"4":1}"""))).Phase.Should().BeNull();
    }

    [Fact]
    public void The_remaining_time_is_the_countdown_in_seconds_and_unknown_while_the_device_reports_none()
    {
        State(Appliance((OperationalState, StateJson))).RemainingTime.Should().Be(540);
        State(Appliance((OperationalState, """{"2":null,"4":1}"""))).RemainingTime.Should().BeNull();
    }

    [Theory]
    [InlineData("""{"0":0}""", null)]
    [InlineData("""{"0":1}""", "UnableToStartOrResume")]
    [InlineData("""{"0":2}""", "UnableToCompleteOperation")]
    [InlineData("""{"0":3}""", "CommandInvalidInState")]
    [InlineData("""{"0":129,"1":"Door open"}""", "Door open")]
    [InlineData("""{"0":129,"1":""}""", null)]
    [InlineData("""{"0":129}""", null)]
    [InlineData("""{"0":64,"1":"Not ours"}""", null)]
    public void An_error_is_named_by_the_specification_or_labelled_by_the_manufacturer_and_NoError_is_none(string error, string? text)
    {
        State(Appliance((OperationalState, $$"""{"4":3,"5":{{error}}}"""))).Error.Should().Be(text);
    }

    [Fact]
    public void The_on_state_and_the_current_mode_are_read_from_their_clusters()
    {
        var state = State(Appliance((OperationalState, StateJson), (WasherMode, ModesJson), (OnOff, """{"0":false}""")));

        state.IsOn.Should().BeFalse();
        state.Mode.Should().Be("Delicate");
        State(Appliance((OperationalState, StateJson))).IsOn.Should().BeNull();
    }

    [Fact]
    public void An_appliance_endpoint_none_of_whose_clusters_serves_anything_is_not_published()
    {
        var clusters = Appliance((OperationalState, """{"65529":[],"65531":[]}"""));

        MatterClusterMapper.Map(SourceId, "Appliance", clusters, [Washer]).Should().BeOfType<DiscoveredUnknownDevice>();
        MatterStateTranslator.Translate(Guid.Empty, SourceId, "Appliance", clusters, true, null, Washer).Should().BeNull();
    }

    [Theory]
    [InlineData(ApplianceCommandTokens.Start, 0x02u)]
    [InlineData(ApplianceCommandTokens.Pause, 0x00u)]
    [InlineData(ApplianceCommandTokens.Resume, 0x03u)]
    [InlineData(ApplianceCommandTokens.Stop, 0x01u)]
    public void A_verb_invokes_its_operational_state_command_and_writes_nothing(string verb, uint commandId)
    {
        var snapshot = Appliance((OperationalState, StateJson));
        var command = Cmd(DeviceType.Appliance, Token("appliance.command", verb));

        TranslateInvokes(command, snapshot).Should().ContainSingle()
            .Which.Should().Be(new ClusterInvoke(OperationalState, commandId, "{}"));
        Translate(command, snapshot).Should().BeEmpty();
    }

    [Fact]
    public void A_verb_the_device_does_not_accept_is_refused_before_the_wire()
    {
        var snapshot = Appliance((OperationalState, """{"4":1,"65529":[0,1],"65531":[4]}"""));
        var command = Cmd(DeviceType.Appliance, Token("appliance.command", ApplianceCommandTokens.Resume));

        var invokes = TranslateInvokes(command, snapshot);
        var refusals = MatterWireConformance.Refusals([], invokes, false, snapshot);

        refusals.Should().ContainSingle().Which.Should().Contain("0x03").And.Contain("0x0060");
    }

    [Fact]
    public void A_mode_label_changes_to_the_mode_number_the_device_reports_for_it()
    {
        var snapshot = Appliance((OperationalState, StateJson), (WasherMode, ModesJson));

        TranslateInvokes(Cmd(DeviceType.Appliance, Open("appliance.mode", "Delicate")), snapshot, Washer).Should().ContainSingle()
            .Which.Should().Be(new ClusterInvoke(WasherMode, 0x00, """{"0":3}"""));
    }

    [Fact]
    public void A_mode_label_the_device_never_reported_does_not_reach_the_wire()
    {
        var snapshot = Appliance((OperationalState, StateJson), (WasherMode, ModesJson));
        var value = Open("appliance.mode", "Turbo");

        TranslateInvokes(Cmd(DeviceType.Appliance, value), snapshot, Washer).Should().BeEmpty();
        ReachesTheWire(DeviceType.Appliance, value, snapshot, deviceTypeId: Washer).Should().BeFalse();
    }

    [Fact]
    public void A_mode_change_goes_only_to_the_mode_cluster_of_the_device_type()
    {
        var snapshot = Appliance((OperationalState, StateJson), (WasherMode, ModesJson), (DishwasherMode, ModesJson));
        var change = Cmd(DeviceType.Appliance, Open("appliance.mode", "Delicate"));

        TranslateInvokes(change, snapshot, MatterClusterMapper.DeviceTypeDishwasher).Should().ContainSingle()
            .Which.ClusterId.Should().Be(DishwasherMode);
        TranslateInvokes(change, snapshot, MatterClusterMapper.DeviceTypeMicrowaveOven).Should().BeEmpty();
        TranslateInvokes(change, snapshot).Should().BeEmpty();
    }

    [Fact]
    public void Appliance_and_water_heater_clusters_are_read_only_for_endpoints_whose_type_uses_them()
    {
        uint[] clusters = [OnOff, OperationalState, WasherMode, WaterHeaterMode];
        const uint irrigation = 0x0040;

        MatterClusterMapper.ClustersUsedBy(clusters, [irrigation]).Should().Equal(OnOff);
        MatterClusterMapper.ClustersUsedBy(clusters, [irrigation, Washer]).Should().Equal(clusters);
        MatterClusterMapper.ClustersUsedBy(clusters, [WaterHeaterType]).Should().Equal(clusters);
        MatterClusterMapper.ClustersUsedBy(clusters, []).Should().Equal(clusters);
    }

    [Fact]
    public void A_vacuums_clusters_are_still_read()
    {
        uint[] clusters =
        [
            MatterClusterMapper.ClusterRvcRunMode, MatterClusterMapper.ClusterRvcCleanMode,
            MatterClusterMapper.ClusterRvcOperationalState, MatterClusterMapper.ClusterServiceArea, OnOff,
        ];

        MatterClusterMapper.ClustersUsedBy(clusters, [MatterClusterMapper.DeviceTypeRoboticVacuumCleaner])
            .Should().Equal(clusters);
    }

    [Fact]
    public void A_null_phase_list_declares_no_phase()
    {
        Discover(Appliance((OperationalState, """{"0":null,"1":null,"4":0}"""))).Phase.Should().BeNull();
    }

    [Fact]
    public void A_heater_whose_OnOff_cluster_lacks_the_attribute_is_off_on_both_paths()
    {
        var clusters = WaterHeater((OnOff, "{}"));

        DiscoverHeater(clusters).IsOn.StateKey.Should().Be("on_off");
        HeaterState(clusters).IsOn.Should().BeFalse();
    }

    [Fact]
    public void Switching_an_appliance_writes_OnOff_and_the_verb_needs_the_operational_state_cluster_read()
    {
        Translate(Cmd(DeviceType.Appliance, Flag("appliance.isOn", true)), Appliance((OnOff, """{"0":false}"""))).Should().ContainSingle()
            .Which.ClusterId.Should().Be(OnOff);
        ClustersConsultedBy(Cmd(DeviceType.Appliance, Token("appliance.command", ApplianceCommandTokens.Start)), Appliance())
            .Should().Contain(OperationalState);
    }

    [Theory]
    [InlineData(0x0070u)]
    [InlineData(0x0078u)]
    [InlineData(0x007Bu)]
    public void Refrigerators_cooktops_and_ovens_are_appliances_with_their_own_class_and_power_switch(uint deviceType)
    {
        var clusters = Appliance((OnOff, """{"0":false}"""));

        MatterClusterMapper.Map(SourceId, "Cabinet", clusters, [deviceType]).Should().BeOfType<DiscoveredApplianceDevice>()
            .Which.IsOn.Should().NotBeNull();
        MatterStateTranslator.Translate(Guid.Empty, SourceId, "Cabinet", clusters, true, null, deviceType)
            .Should().BeOfType<ApplianceDevice>().Which.IsOn.Should().BeFalse();
    }

    [Fact]
    public void A_washer_that_published_only_a_switch_is_an_appliance_with_the_same_source_once_its_type_is_decided()
    {
        var clusters = Appliance((OnOff, """{"0":true}"""));

        MatterClusterMapper.Map(SourceId, "Washer", clusters, 0u).Should().BeOfType<DiscoveredSwitchDevice>();
        var rehomed = Discover(clusters);
        rehomed.SourceId.Should().Be(SourceId);
        rehomed.IsOn.Should().NotBeNull();
    }

    private static Dictionary<uint, string> WaterHeater(params (uint Cluster, string Json)[] extra)
    {
        var clusters = new Dictionary<uint, string> { [Thermostat] = ThermostatJson };
        foreach (var (cluster, json) in extra) clusters[cluster] = json;
        return clusters;
    }

    private const string ThermostatJson =
        """{"0":4550,"3":2000,"4":7000,"18":5500,"21":3000,"22":6500,"28":4,"65529":[0],"65531":[0,3,4,18,21,22,28]}""";
    private const string HeaterModesJson =
        """{"0":[{"0":"Off","1":0,"2":[{"1":16384}]},{"0":"Manual","1":1,"2":[{"1":16385}]}],"1":1,"65529":[0]}""";

    private static DiscoveredWaterHeaterDevice DiscoverHeater(IReadOnlyDictionary<uint, string> clusters) =>
        MatterClusterMapper.Map(SourceId, "Heater", clusters, [WaterHeaterType])
            .Should().BeOfType<DiscoveredWaterHeaterDevice>().Subject;

    private static WaterHeaterDevice HeaterState(IReadOnlyDictionary<uint, string> clusters) =>
        MatterStateTranslator.Translate(Guid.Empty, SourceId, "Heater", clusters, true, null, WaterHeaterType)
            .Should().BeOfType<WaterHeaterDevice>().Subject;

    [Fact]
    public void A_water_heater_wins_over_the_thermostat_it_carries_and_declares_what_its_clusters_serve()
    {
        var clusters = WaterHeater((WaterHeaterMode, HeaterModesJson));

        var device = DiscoverHeater(clusters);

        device.CurrentTemperature.Should().NotBeNull();
        device.TargetTemperature!.IsControllable.Should().BeTrue();
        device.Mode!.AllowedValues.Should().Equal("Off", "Manual");
        device.AwayMode.Should().BeNull();
        MatterClusterMapper.Map(SourceId, "Heater", clusters, [0x050D, WaterHeaterType, 0x0510])
            .Should().BeOfType<DiscoveredWaterHeaterDevice>();
    }

    [Fact]
    public void The_target_range_is_the_setpoint_limits_and_falls_back_to_the_absolute_ones()
    {
        var limited = DiscoverHeater(WaterHeater()).TargetTemperature!;
        (limited.MinValue, limited.MaxValue).Should().Be((30.0, 65.0));

        var absolute = DiscoverHeater(WaterHeater((Thermostat, """{"3":2000,"4":7000,"18":5500,"28":4}"""))).TargetTemperature!;
        (absolute.MinValue, absolute.MaxValue).Should().Be((20.0, 70.0));

        var unbounded = DiscoverHeater(WaterHeater((Thermostat, """{"18":5500,"28":4}"""))).TargetTemperature!;
        (unbounded.MinValue, unbounded.MaxValue).Should().Be((null, null));
    }

    [Fact]
    public void A_water_heater_declares_no_temperature_its_thermostat_does_not_serve()
    {
        var device = DiscoverHeater(WaterHeater((Thermostat, """{"28":0}""")));

        device.CurrentTemperature.Should().BeNull();
        device.TargetTemperature.Should().BeNull();
        device.Mode.Should().BeNull();
    }

    [Fact]
    public void A_water_heater_is_on_by_OnOff_when_served_and_by_heating_otherwise()
    {
        var withOnOff = WaterHeater((OnOff, """{"0":false}"""));

        HeaterState(withOnOff).IsOn.Should().BeFalse();
        DiscoverHeater(withOnOff).IsOn.StateKey.Should().Be("on_off");
        HeaterState(WaterHeater()).IsOn.Should().BeTrue();
        HeaterState(WaterHeater((Thermostat, """{"28":0}"""))).IsOn.Should().BeFalse();
        DiscoverHeater(WaterHeater()).IsOn.StateKey.Should().NotBe("on_off");
    }

    [Fact]
    public void A_water_heater_reports_its_temperatures_in_degrees_and_its_current_mode()
    {
        var state = HeaterState(WaterHeater((WaterHeaterMode, HeaterModesJson)));

        state.CurrentTemperature.Should().Be(45.5);
        state.TargetTemperature.Should().Be(55.0);
        state.Mode.Should().Be("Manual");
    }

    [Fact]
    public void A_water_heater_with_neither_OnOff_nor_a_system_mode_is_not_published()
    {
        var clusters = WaterHeater((Thermostat, """{"0":4550}"""));

        MatterClusterMapper.Map(SourceId, "Heater", clusters, [WaterHeaterType]).Should().BeOfType<DiscoveredUnknownDevice>();
        MatterStateTranslator.Translate(Guid.Empty, SourceId, "Heater", clusters, true, null, WaterHeaterType).Should().BeNull();
    }

    [Fact]
    public void Switching_a_water_heater_writes_OnOff_when_served_and_the_system_mode_otherwise()
    {
        var on = Cmd(DeviceType.WaterHeater, Flag("waterheater.isOn", true));
        var off = Cmd(DeviceType.WaterHeater, Flag("waterheater.isOn", false));

        Translate(on, WaterHeater((OnOff, """{"0":false}"""))).Should().ContainSingle().Which.ClusterId.Should().Be(OnOff);
        var heat = Translate(on, WaterHeater()).Should().ContainSingle().Subject;
        (heat.ClusterId, heat.AttributeId, heat.ValueJson).Should().Be((Thermostat, 0x001Cu, "4"));
        var stop = Translate(off, WaterHeater()).Should().ContainSingle().Subject;
        (stop.AttributeId, stop.ValueJson).Should().Be((0x001Cu, "0"));
    }

    [Fact]
    public void The_target_temperature_is_written_to_the_heating_setpoint_in_hundredths_of_a_degree()
    {
        var write = Translate(Cmd(DeviceType.WaterHeater, new DeviceCommandValue(
            "waterheater.targetTemperature", CapabilityKind.Number, NumberValue: 52.5)), WaterHeater()).Should().ContainSingle().Subject;

        (write.ClusterId, write.AttributeId, write.ValueJson).Should().Be((Thermostat, 0x0012u, "5250"));
    }

    [Fact]
    public void A_water_heater_mode_changes_through_its_own_mode_cluster()
    {
        var snapshot = WaterHeater((WaterHeaterMode, HeaterModesJson));

        TranslateInvokes(Cmd(DeviceType.WaterHeater, Open("waterheater.mode", "Off")), snapshot).Should().ContainSingle()
            .Which.Should().Be(new ClusterInvoke(WaterHeaterMode, 0x00, """{"0":0}"""));
        TranslateInvokes(Cmd(DeviceType.WaterHeater, Open("waterheater.mode", "Boost")), snapshot).Should().BeEmpty();
    }

    [Fact]
    public async Task A_stored_climate_water_heater_and_a_stored_switch_washer_are_published_again_as_their_new_types_at_the_same_source()
    {
        var h = MatterStateHarness.Create();
        const ulong nodeId = 940UL;
        h.Adapter.SetClusterForEndpoint(0, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":22,"1":1}],"1":[29],"3":[1,2]}""");
        void Endpoint(ushort id, uint deviceType, params (uint Cluster, string Json)[] clusters)
        {
            h.Adapter.SetClusterForEndpoint(id, MatterClusterMapper.ClusterDescriptor,
                $$"""{"0":[{"0":{{deviceType}},"1":1}],"1":[29{{string.Concat(clusters.Select(c => "," + c.Cluster))}}]}""");
            foreach (var (cluster, json) in clusters) h.Adapter.SetClusterForEndpoint(id, cluster, json);
        }

        Endpoint(1, WaterHeaterType, (Thermostat, ThermostatJson), (WaterHeaterMode, HeaterModesJson));
        Endpoint(2, Washer, (OnOff, """{"0":true}"""), (OperationalState, StateJson));
        var node = h.MakeNode(nodeId);
        await h.Plugin.FabricStore.SaveNodeAsync(node, CancellationToken.None);
        await h.Plugin.EmitDiscoveryForNodeAsync(node, "Node", CancellationToken.None);
        h.Sink.Discovered.Clear();

        await h.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);

        h.Sink.Discovered.OfType<DiscoveredWaterHeaterDevice>().Should().ContainSingle()
            .Which.SourceId.Should().Be(MatterPlugin.DeviceSourceId(nodeId, 1));
        h.Sink.Discovered.OfType<DiscoveredApplianceDevice>().Should().ContainSingle()
            .Which.SourceId.Should().Be(MatterPlugin.DeviceSourceId(nodeId, 2));
    }
}
