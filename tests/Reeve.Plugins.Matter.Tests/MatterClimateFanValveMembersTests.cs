using AwesomeAssertions;
using Reeve.Contracts.Devices.Canonical;
using Reeve.PluginAbstractions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterClimateFanValveMembersTests
{
    private const string SourceId = "77:1";
    private const uint Thermostat = MatterClusterMapper.ClusterThermostat;
    private const uint FanControl = MatterClusterMapper.ClusterFanControl;
    private const uint Valve = MatterClusterMapper.ClusterValveConfigurationAndControl;

    private const string PresetsFeatures = "256";
    private const string PresetList =
        """[{"0":"0a","1":1,"2":"Home","5":true},{"0":"0b","1":2,"2":"Away","5":true},{"0":"0c","1":3,"2":"Night","5":false},{"0":"0d","1":4,"2":"Wake","5":false},{"0":"0e","1":254,"2":"Mine","5":false}]""";

    private const string PresetTypes = """[{"0":1,"1":2},{"0":2,"1":1},{"0":3,"1":1},{"0":4,"1":1},{"0":254,"1":1}]""";

    private static string ThermostatJson(string extra = "") =>
        "{\"0\":2100,\"28\":4,\"65532\":3" + (extra.Length == 0 ? "" : "," + extra) + "}";

    private static string PresetThermostat(string active = "null", string accepted = "[0,6]") =>
        "{\"0\":2100,\"28\":4,\"65532\":" + (3 + 256) + ",\"72\":" + PresetTypes + ",\"78\":" + active + ",\"80\":" + PresetList + ",\"65529\":" + accepted + "}";

    private static string FanJson(string sequence, string mode = "0") => "{\"0\":" + mode + ",\"1\":" + sequence + ",\"2\":0,\"3\":0}";

    private static Dictionary<uint, string> Clusters(params (uint Cluster, string Json)[] entries) =>
        entries.ToDictionary(e => e.Cluster, e => e.Json);

    private static DiscoveredClimateDevice DiscoverClimate(Dictionary<uint, string> clusters, uint type = MatterClusterMapper.DeviceTypeThermostat) =>
        MatterClusterMapper.Map(SourceId, "T", clusters, [type]).Should().BeOfType<DiscoveredClimateDevice>().Subject;

    private static ClimateDevice ClimateState(Dictionary<uint, string> clusters, uint type = MatterClusterMapper.DeviceTypeThermostat) =>
        MatterStateTranslator.Translate(Guid.Empty, SourceId, "T", clusters, true, null, type).Should().BeOfType<ClimateDevice>().Subject;

    private static DeviceCommand Climate(DeviceCommandValue value) => new(DeviceType.Climate, [value]);

    [Fact]
    public void A_room_air_conditioner_is_a_climate_device()
    {
        var clusters = Clusters((Thermostat, ThermostatJson()));

        DiscoverClimate(clusters, MatterClusterMapper.DeviceTypeRoomAirConditioner).Should().NotBeNull();
        ClimateState(clusters, MatterClusterMapper.DeviceTypeRoomAirConditioner).Should().NotBeNull();
    }

    [Theory]
    [InlineData(new uint[] { 0x0309, 0x0510 })]
    [InlineData(new uint[] { 0x0510, 0x0309 })]
    public void A_heat_pump_endpoint_that_carries_its_electrical_sensor_stays_a_sensor(uint[] types)
    {
        var clusters = Clusters(
            (MatterClusterMapper.ClusterElectricalPowerMeasurement, """{"0":2,"1":1,"2":[],"4":230000,"5":1000,"8":230000}"""),
            (MatterClusterMapper.ClusterElectricalEnergyMeasurement, """{"0":{"0":1000},"1":{"0":5000}}"""));

        MatterClusterMapper.Map(SourceId, "HP", clusters, types).Should().BeOfType<DiscoveredSensorDevice>();
    }

    [Theory]
    [InlineData(0, ClimateRunningStateTokens.Idle)]
    [InlineData(1, ClimateRunningStateTokens.Heat)]
    [InlineData(8, ClimateRunningStateTokens.Heat)]
    [InlineData(2, ClimateRunningStateTokens.Cool)]
    [InlineData(16, ClimateRunningStateTokens.Cool)]
    [InlineData(4, ClimateRunningStateTokens.Fan)]
    [InlineData(32, ClimateRunningStateTokens.Fan)]
    [InlineData(64, ClimateRunningStateTokens.Fan)]
    [InlineData(5, ClimateRunningStateTokens.Heat)]
    [InlineData(6, ClimateRunningStateTokens.Cool)]
    [InlineData(128, ClimateRunningStateTokens.Idle)]
    public void The_running_state_is_read_from_the_relay_bits_the_spec_names(int relays, string token)
    {
        var clusters = Clusters((Thermostat, ThermostatJson($"\"41\":{relays}")));

        DiscoverClimate(clusters).RunningState!.AllowedValues.Should().Equal(
            ClimateRunningStateTokens.Idle, ClimateRunningStateTokens.Heat, ClimateRunningStateTokens.Cool, ClimateRunningStateTokens.Fan);
        ClimateState(clusters).RunningState.Should().Be(token);
    }

    [Fact]
    public void A_thermostat_that_does_not_serve_the_relay_state_declares_no_running_state()
    {
        var clusters = Clusters((Thermostat, ThermostatJson()));

        DiscoverClimate(clusters).RunningState.Should().BeNull();
        ClimateState(clusters).RunningState.Should().BeNull();
    }

    [Fact]
    public void Only_the_presets_whose_scenario_has_the_same_meaning_in_the_catalog_are_offered()
    {
        var clusters = Clusters((Thermostat, PresetThermostat()));

        var preset = DiscoverClimate(clusters).Preset!;

        preset.AllowedValues.Should().Equal(ClimatePresetTokens.Home, ClimatePresetTokens.Away, ClimatePresetTokens.Sleep);
        preset.IsControllable.Should().BeTrue();
    }

    [Theory]
    [InlineData("\"0a\"", ClimatePresetTokens.Home)]
    [InlineData("\"0B\"", ClimatePresetTokens.Away)]
    [InlineData("\"0c\"", ClimatePresetTokens.Sleep)]
    [InlineData("\"0d\"", null)]
    [InlineData("\"0e\"", null)]
    [InlineData("null", null)]
    public void The_active_preset_is_the_token_of_the_preset_the_handle_names(string handle, string? token)
    {
        ClimateState(Clusters((Thermostat, PresetThermostat(handle)))).Preset.Should().Be(token);
    }

    [Fact]
    public void A_thermostat_without_the_presets_feature_declares_no_preset_even_when_it_serves_a_list()
    {
        var json = "{\"0\":2100,\"28\":4,\"65532\":3,\"72\":" + PresetTypes + ",\"78\":\"0a\",\"80\":" + PresetList + "}";
        var clusters = Clusters((Thermostat, json));

        DiscoverClimate(clusters).Preset.Should().BeNull();
        ClimateState(clusters).Preset.Should().BeNull();
    }

    [Fact]
    public void A_thermostat_that_does_not_accept_the_preset_command_declares_the_preset_as_read_only()
    {
        DiscoverClimate(Clusters((Thermostat, PresetThermostat(accepted: "[0]")))).Preset!.IsControllable.Should().BeFalse();
    }

    [Theory]
    [InlineData(ClimatePresetTokens.Home, "0a")]
    [InlineData(ClimatePresetTokens.Away, "0b")]
    [InlineData(ClimatePresetTokens.Sleep, "0c")]
    public void Choosing_a_preset_invokes_set_active_preset_with_its_handle(string token, string handle)
    {
        var invoke = MatterCommandTranslator.TranslateInvokes(
            Climate(DeviceCommandValue.Enum("climate.preset", token)), Clusters((Thermostat, PresetThermostat())))
            .Should().ContainSingle().Subject;

        invoke.ClusterId.Should().Be(Thermostat);
        invoke.CommandId.Should().Be(0x06u);
        invoke.CommandJson.Should().Be("{\"0\":\"" + handle + "\"}");
    }

    [Theory]
    [InlineData(ClimatePresetTokens.Eco)]
    [InlineData(ClimatePresetTokens.Boost)]
    public void A_preset_the_thermostat_does_not_offer_reaches_no_wire(string token)
    {
        MatterCommandTranslator.TranslateInvokes(
            Climate(DeviceCommandValue.Enum("climate.preset", token)), Clusters((Thermostat, PresetThermostat())))
            .Should().BeEmpty();
    }

    [Theory]
    [InlineData(0, "low,medium,high")]
    [InlineData(1, "low,high")]
    [InlineData(2, "low,medium,high,auto")]
    [InlineData(3, "low,high,auto")]
    [InlineData(4, "high,auto")]
    [InlineData(5, "high")]
    public void The_fan_modes_offered_are_those_of_the_fan_mode_sequence(int sequence, string offered)
    {
        var clusters = Clusters((Thermostat, ThermostatJson()), (FanControl, FanJson(sequence.ToString())));

        DiscoverClimate(clusters).FanMode!.AllowedValues.Should().Equal(offered.Split(','));
    }

    [Theory]
    [InlineData("1", ClimateFanModeTokens.Low)]
    [InlineData("2", ClimateFanModeTokens.Medium)]
    [InlineData("3", ClimateFanModeTokens.High)]
    [InlineData("5", ClimateFanModeTokens.Auto)]
    [InlineData("0", null)]
    [InlineData("6", null)]
    public void The_thermostat_reports_the_fan_mode_its_fan_control_is_in(string mode, string? token)
    {
        ClimateState(Clusters((Thermostat, ThermostatJson()), (FanControl, FanJson("2", mode)))).FanMode.Should().Be(token);
    }

    [Fact]
    public void A_thermostat_without_a_fan_control_declares_and_reports_no_fan_mode()
    {
        var clusters = Clusters((Thermostat, ThermostatJson()));

        DiscoverClimate(clusters).FanMode.Should().BeNull();
        ClimateState(clusters).FanMode.Should().BeNull();
    }

    [Theory]
    [InlineData(ClimateFanModeTokens.Low, "1")]
    [InlineData(ClimateFanModeTokens.Medium, "2")]
    [InlineData(ClimateFanModeTokens.High, "3")]
    [InlineData(ClimateFanModeTokens.Auto, "5")]
    public void Choosing_a_fan_mode_writes_the_fan_control_mode(string token, string wire)
    {
        var clusters = Clusters((Thermostat, ThermostatJson()), (FanControl, FanJson("2")));

        var write = MatterCommandTranslator.Translate(Climate(DeviceCommandValue.Enum("climate.fanMode", token)), clusters)
            .Should().ContainSingle().Subject;

        write.ClusterId.Should().Be(FanControl);
        write.AttributeId.Should().Be(0u);
        write.ValueJson.Should().Be(wire);
    }

    [Theory]
    [InlineData(ClimateFanModeTokens.Auto)]
    [InlineData(ClimateFanModeTokens.Turbo)]
    public void A_fan_mode_the_sequence_does_not_contain_is_not_written(string token)
    {
        var clusters = Clusters((Thermostat, ThermostatJson()), (FanControl, FanJson("0")));

        MatterCommandTranslator.Translate(Climate(DeviceCommandValue.Enum("climate.fanMode", token)), clusters).Should().BeEmpty();
    }

    [Fact]
    public void The_presets_offered_are_the_scenarios_the_device_supports_whatever_its_editable_list_holds()
    {
        var emptied = "{\"0\":2100,\"28\":4,\"65532\":259,\"72\":" + PresetTypes + ",\"78\":null,\"80\":[]}";

        DiscoverClimate(Clusters((Thermostat, emptied))).Preset!.AllowedValues
            .Should().Equal(ClimatePresetTokens.Home, ClimatePresetTokens.Away, ClimatePresetTokens.Sleep);
    }

    [Fact]
    public void The_active_preset_reads_as_its_own_scenario_even_when_it_is_not_the_first_of_that_scenario()
    {
        var presets = """[{"0":"0a","1":1,"2":"Home","5":true},{"0":"0f","1":1,"2":"Home evening","5":false}]""";
        var json = "{\"0\":2100,\"28\":4,\"65532\":259,\"72\":" + PresetTypes + ",\"78\":\"0f\",\"80\":" + presets + ",\"65529\":[0,6]}";

        ClimateState(Clusters((Thermostat, json))).Preset.Should().Be(ClimatePresetTokens.Home);
    }

    [Fact]
    public void A_scenario_with_several_presets_is_set_through_the_first_one_the_device_lists()
    {
        var presets = """[{"0":"0f","1":1},{"0":"0a","1":1}]""";
        var json = "{\"0\":2100,\"28\":4,\"65532\":259,\"72\":" + PresetTypes + ",\"80\":" + presets + "}";

        MatterCommandTranslator.TranslateInvokes(
            Climate(DeviceCommandValue.Enum("climate.preset", ClimatePresetTokens.Home)), Clusters((Thermostat, json)))
            .Should().ContainSingle().Which.CommandJson.Should().Be("{\"0\":\"0f\"}");
    }

    [Fact]
    public void A_supported_scenario_with_no_preset_in_the_list_is_not_sent()
    {
        var json = "{\"0\":2100,\"28\":4,\"65532\":259,\"72\":" + PresetTypes + ",\"80\":[]}";

        MatterCommandTranslator.TranslateInvokes(
            Climate(DeviceCommandValue.Enum("climate.preset", ClimatePresetTokens.Home)), Clusters((Thermostat, json)))
            .Should().BeEmpty();
    }

    [Fact]
    public void A_thermostat_whose_own_read_failed_declares_the_fan_mode_that_state_fills()
    {
        var clusters = Clusters((FanControl, FanJson("2", "3")));

        var discovered = MatterClusterMapper.Map(SourceId, "T", clusters, [MatterClusterMapper.DeviceTypeThermostat])
            .Should().BeOfType<DiscoveredClimateDevice>().Subject;

        discovered.FanMode!.AllowedValues.Should().Equal("low", "medium", "high", "auto");
        ClimateState(clusters).FanMode.Should().Be(ClimateFanModeTokens.High);
    }

    [Fact]
    public void The_active_preset_is_reported_only_when_its_scenario_is_one_the_device_declares_as_supported()
    {
        var types = """[{"0":2,"1":1},{"0":3,"1":1}]""";
        var json = "{\"0\":2100,\"28\":4,\"65532\":259,\"72\":" + types + ",\"78\":\"0a\",\"80\":" + PresetList + "}";

        ClimateState(Clusters((Thermostat, json))).Preset.Should().BeNull();
    }

    [Fact]
    public void A_thermostat_whose_own_read_failed_and_has_no_fan_declares_and_reports_no_fan_mode()
    {
        var clusters = Clusters((MatterClusterMapper.ClusterRelativeHumidityMeasurement, """{"0":4000}"""));

        MatterClusterMapper.Map(SourceId, "T", clusters, [MatterClusterMapper.DeviceTypeThermostat])
            .Should().BeOfType<DiscoveredClimateDevice>().Which.FanMode.Should().BeNull();
        ClimateState(clusters).FanMode.Should().BeNull();
    }

    [Fact]
    public void Climate_never_declares_a_target_humidity()
    {
        DiscoverClimate(Clusters((Thermostat, PresetThermostat()))).TargetHumidity.Should().BeNull();
    }

    private static string RockingFan(int support, int setting, int windSupport = 0, int windSetting = 0)
    {
        var fan = "{\"0\":0,\"1\":0,\"2\":0,\"3\":0";
        if (support != 0) fan += $",\"7\":{support},\"8\":{setting}";
        if (windSupport != 0) fan += $",\"9\":{windSupport},\"10\":{windSetting}";
        return fan + "}";
    }

    private static (DeviceType Type, uint DeviceType, string Root)[] FanLikes =>
    [
        (DeviceType.Fan, MatterClusterMapper.DeviceTypeFan, "fan"),
        (DeviceType.AirPurifier, MatterClusterMapper.DeviceTypeAirPurifier, "airpurifier"),
    ];

    public static TheoryData<string> FanKinds => new() { "fan", "airpurifier" };

    private static (bool? Oscillating, string? Preset, DiscoveredToggleFeature? DiscoveredOscillating, DiscoveredEnumFeature? DiscoveredPreset)
        Observe(string kind, string fanJson)
    {
        var (_, deviceType, _) = FanLikes.Single(f => f.Root == kind);
        var clusters = Clusters((FanControl, fanJson));
        var discovered = MatterClusterMapper.Map(SourceId, "F", clusters, [deviceType]);
        var state = MatterStateTranslator.Translate(Guid.Empty, SourceId, "F", clusters, true, null, deviceType);
        return state switch
        {
            FanDevice fan => (fan.Oscillating, fan.PresetMode, ((DiscoveredFanDevice)discovered).Oscillating, ((DiscoveredFanDevice)discovered).PresetMode),
            AirPurifierDevice purifier => (purifier.Oscillating, purifier.PresetMode,
                ((DiscoveredAirPurifierDevice)discovered).Oscillating, ((DiscoveredAirPurifierDevice)discovered).PresetMode),
            _ => throw new InvalidOperationException(),
        };
    }

    [Theory]
    [MemberData(nameof(FanKinds))]
    public void A_fan_that_rocks_reports_oscillating_from_the_rock_setting(string kind)
    {
        var rocking = Observe(kind, RockingFan(support: 3, setting: 2));
        var still = Observe(kind, RockingFan(support: 3, setting: 0));

        rocking.DiscoveredOscillating!.IsControllable.Should().BeTrue();
        rocking.Oscillating.Should().BeTrue();
        still.Oscillating.Should().BeFalse();
    }

    [Theory]
    [MemberData(nameof(FanKinds))]
    public void A_fan_without_rock_support_declares_and_reports_no_oscillating(string kind)
    {
        var fan = Observe(kind, RockingFan(support: 0, setting: 0));

        fan.DiscoveredOscillating.Should().BeNull();
        fan.Oscillating.Should().BeNull();
    }

    [Theory]
    [MemberData(nameof(FanKinds))]
    public void Turning_oscillation_on_writes_every_supported_rock_bit_and_off_writes_none(string kind)
    {
        var (type, _, root) = FanLikes.Single(f => f.Root == kind);
        var clusters = Clusters((FanControl, RockingFan(support: 5, setting: 0)));

        var on = MatterCommandTranslator.Translate(new DeviceCommand(type, [DeviceCommandValue.Toggle($"{root}.oscillating", true)]), clusters)
            .Should().ContainSingle().Subject;
        var off = MatterCommandTranslator.Translate(new DeviceCommand(type, [DeviceCommandValue.Toggle($"{root}.oscillating", false)]), clusters)
            .Should().ContainSingle().Subject;

        on.ClusterId.Should().Be(FanControl);
        on.AttributeId.Should().Be(8u);
        on.ValueJson.Should().Be("5");
        off.ValueJson.Should().Be("0");
    }

    [Theory]
    [MemberData(nameof(FanKinds))]
    public void Oscillation_is_not_written_to_a_fan_that_does_not_rock(string kind)
    {
        var (type, _, root) = FanLikes.Single(f => f.Root == kind);

        MatterCommandTranslator.Translate(
            new DeviceCommand(type, [DeviceCommandValue.Toggle($"{root}.oscillating", true)]),
            Clusters((FanControl, RockingFan(support: 0, setting: 0)))).Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(FanKinds))]
    public void A_fan_offers_the_wind_modes_its_wind_support_names(string kind)
    {
        Observe(kind, RockingFan(0, 0, windSupport: 3)).DiscoveredPreset!.AllowedValues.Should().Equal("sleep_wind", "natural_wind");
        Observe(kind, RockingFan(0, 0, windSupport: 2)).DiscoveredPreset!.AllowedValues.Should().Equal("natural_wind");
        Observe(kind, RockingFan(0, 0)).DiscoveredPreset.Should().BeNull();
    }

    [Theory]
    [MemberData(nameof(FanKinds))]
    public void The_preset_mode_is_the_one_wind_mode_that_is_on(string kind)
    {
        Observe(kind, RockingFan(0, 0, windSupport: 3, windSetting: 1)).Preset.Should().Be("sleep_wind");
        Observe(kind, RockingFan(0, 0, windSupport: 3, windSetting: 2)).Preset.Should().Be("natural_wind");
        Observe(kind, RockingFan(0, 0, windSupport: 3, windSetting: 0)).Preset.Should().BeNull();
        Observe(kind, RockingFan(0, 0, windSupport: 3, windSetting: 3)).Preset.Should().BeNull();
    }

    [Theory]
    [MemberData(nameof(FanKinds))]
    public void Choosing_a_wind_mode_writes_the_wind_setting_bit(string kind)
    {
        var (type, _, root) = FanLikes.Single(f => f.Root == kind);
        var clusters = Clusters((FanControl, RockingFan(0, 0, windSupport: 3)));

        var write = MatterCommandTranslator.Translate(
            new DeviceCommand(type, [DeviceCommandValue.OpenEnum($"{root}.presetMode", "natural_wind")]), clusters)
            .Should().ContainSingle().Subject;

        write.ClusterId.Should().Be(FanControl);
        write.AttributeId.Should().Be(10u);
        write.ValueJson.Should().Be("2");
    }

    [Theory]
    [MemberData(nameof(FanKinds))]
    public void A_wind_mode_the_fan_does_not_support_is_not_written(string kind)
    {
        var (type, _, root) = FanLikes.Single(f => f.Root == kind);

        MatterCommandTranslator.Translate(
            new DeviceCommand(type, [DeviceCommandValue.OpenEnum($"{root}.presetMode", "sleep_wind")]),
            Clusters((FanControl, RockingFan(0, 0, windSupport: 2)))).Should().BeEmpty();
    }

    [Fact]
    public void A_valve_declares_the_motions_matter_can_command_and_reports_no_motion_state()
    {
        var clusters = Clusters((Valve, """{"4":2,"5":1}"""));
        var discovered = MatterClusterMapper.Map(SourceId, "V", clusters, [MatterClusterMapper.DeviceTypeWaterValve])
            .Should().BeOfType<DiscoveredValveDevice>().Subject;
        var state = MatterStateTranslator.Translate(Guid.Empty, SourceId, "V", clusters, true, null, MatterClusterMapper.DeviceTypeWaterValve)
            .Should().BeOfType<ValveDevice>().Subject;

        discovered.State!.AllowedValues.Should().Equal(ValveStateTokens.Opening, ValveStateTokens.Closing);
        discovered.State.AllowedValues.Should().NotContain(ValveStateTokens.Stopped);
        state.State.Should().BeNull();
    }

    [Theory]
    [InlineData(ValveStateTokens.Opening, "1", 0x00u)]
    [InlineData(ValveStateTokens.Closing, "0", 0x01u)]
    public void Commanding_a_valve_motion_sends_open_or_close(string token, string target, uint command)
    {
        var write = MatterCommandTranslator.Translate(
            new DeviceCommand(DeviceType.Valve, [DeviceCommandValue.Enum("valve.state", token)]))
            .Should().ContainSingle().Subject;

        write.ClusterId.Should().Be(Valve);
        write.ValueJson.Should().Be(target);
        MatterWriteCommandMapping.TryMap(write.ClusterId, write.AttributeId, write.ValueJson, out var commandId, out _)
            .Should().BeTrue();
        commandId.Should().Be(command);
    }

    [Fact]
    public void A_valve_cannot_be_commanded_to_stop()
    {
        MatterCommandTranslator.Translate(
            new DeviceCommand(DeviceType.Valve, [DeviceCommandValue.Enum("valve.state", ValveStateTokens.Stopped)])).Should().BeEmpty();
    }
}
