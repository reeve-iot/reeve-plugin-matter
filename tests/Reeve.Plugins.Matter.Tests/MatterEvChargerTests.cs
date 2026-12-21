using AwesomeAssertions;
using Reeve.Contracts.Devices.Canonical;
using Reeve.PluginAbstractions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterEvChargerTests
{
    private const uint Evse = MatterClusterMapper.ClusterEnergyEvse;
    private const uint EvseMode = MatterClusterMapper.ClusterEnergyEvseMode;
    private const uint Descriptor = MatterClusterMapper.ClusterDescriptor;
    private const uint Epm = MatterClusterMapper.ClusterElectricalPowerMeasurement;
    private const uint Eem = MatterClusterMapper.ClusterElectricalEnergyMeasurement;
    private const uint Type = MatterClusterMapper.DeviceTypeEvse;
    private const string SourceId = "1:1";

    private const string EvseJson =
        """{"0":3,"1":1,"2":0,"5":32000,"6":6000,"9":16000,"48":55,"65":600,"66":4200000,"65529":[1,2],"65531":[0,1,2,5,6,9,48,65,66]}""";
    private const string ModesJson =
        """{"0":[{"0":"Manual","1":0,"2":[]},{"0":"Solar","1":1,"2":[]}],"1":0,"65529":[0],"65531":[0,1]}""";
    private const string EpmJson = """{"8":7200000,"65531":[8]}""";
    private const string EemJson = """{"1":{"0":9000000},"65531":[1]}""";

    private static Dictionary<uint, string> Charger(string evse = EvseJson, params (uint Cluster, string Json)[] more)
    {
        var all = new Dictionary<uint, string> { [Evse] = evse, [EvseMode] = ModesJson };
        foreach (var (cluster, json) in more) all[cluster] = json;
        return all;
    }

    private static DiscoveredEvChargerDevice Discover(IReadOnlyDictionary<uint, string> clusters) =>
        MatterClusterMapper.Map(SourceId, "Garage", clusters, [Type]).Should().BeOfType<DiscoveredEvChargerDevice>().Subject;

    [Fact]
    public void An_EVSE_endpoint_is_an_EV_charger_declaring_only_what_the_device_serves()
    {
        var device = Discover(Charger(EvseJson, (Epm, EpmJson), (Eem, EemJson)));

        device.State!.AllowedValues.Should().Equal(EvChargerStateTokens.All);
        device.ChargingEnabled!.IsControllable.Should().BeTrue();
        (device.MaximumChargeCurrent!.MinValue, device.MaximumChargeCurrent.MaxValue).Should().Be((6d, 32d));
        device.SessionEnergy!.Unit.Should().Be("Wh");
        device.Mode!.AllowedValues.Should().Equal("Manual", "Solar");
        device.Power.Should().NotBeNull();
        device.Energy.Should().NotBeNull();
        device.StateOfCharge.Should().NotBeNull();

        var bare = Discover(Charger("""{"0":0,"65529":[],"65531":[0]}"""));
        (bare.ChargingEnabled, bare.MaximumChargeCurrent, bare.StateOfCharge, bare.Fault, bare.Power, bare.SessionEnergy)
            .Should().Be((null, null, null, null, null, null));
    }

    [Fact]
    public void Charging_that_cannot_be_enabled_and_disabled_is_shown_but_not_controllable()
    {
        var device = Discover(Charger("""{"1":1,"65529":[2],"65531":[1]}"""));

        device.ChargingEnabled!.IsControllable.Should().BeFalse();
    }

    [Fact]
    public void The_state_reads_the_charger_in_the_units_of_the_SDK()
    {
        var state = MatterStateTranslator.Translate(Guid.Empty, SourceId, "Garage", Charger(EvseJson, (Epm, EpmJson), (Eem, EemJson)), true, null, Type)
            .Should().BeOfType<EvChargerDevice>().Subject;

        (state.State, state.ChargingEnabled, state.MaximumChargeCurrent, state.CircuitCapacity, state.SessionEnergy, state.SessionDuration)
            .Should().Be((EvChargerStateTokens.PluggedInCharging, true, 16d, 32d, 4200d, 600));
        (state.Power, state.Energy, state.Mode, state.Fault, state.StateOfCharge).Should().Be((7200d, 9000d, "Manual", null, 55d));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(3, false)]
    [InlineData(4, false)]
    [InlineData(1, true)]
    [InlineData(5, true)]
    public void Charging_enabled_follows_the_supply_state(int supply, bool expected)
    {
        var state = MatterStateTranslator.Translate(Guid.Empty, SourceId, "Garage",
                Charger($$"""{"1":{{supply}},"65531":[1]}"""), true, null, Type)
            .Should().BeOfType<EvChargerDevice>().Subject;

        state.ChargingEnabled.Should().Be(expected);
    }

    [Fact]
    public void A_fault_is_named_and_no_error_is_nothing()
    {
        var faulted = MatterStateTranslator.Translate(Guid.Empty, SourceId, "Garage", Charger("""{"2":7,"65531":[2]}"""), true, null, Type)
            .Should().BeOfType<EvChargerDevice>().Subject;

        faulted.Fault.Should().Be("GroundFault");
    }

    private static DeviceCommand Command(params DeviceCommandValue[] values) => new(DeviceType.EvCharger, values);

    [Fact]
    public void Enabling_charging_sends_the_required_fields_and_disabling_sends_Disable()
    {
        var snapshot = Charger();

        MatterCommandTranslator.TranslateInvokes(
                Command(new DeviceCommandValue(MatterEvCharger.ChargingEnabledKey, CapabilityKind.Toggle, BoolValue: true)), snapshot, Type)
            .Should().ContainSingle().Which.Should().Be(new MatterCommandTranslator.ClusterInvoke(Evse, 0x02, """{"0":null,"1":6000,"2":32000}"""));
        MatterCommandTranslator.TranslateInvokes(
                Command(new DeviceCommandValue(MatterEvCharger.ChargingEnabledKey, CapabilityKind.Toggle, BoolValue: false)), snapshot, Type)
            .Should().ContainSingle().Which.Should().Be(new MatterCommandTranslator.ClusterInvoke(Evse, 0x01, MatterWriteCommandMapping.EmptyCommandPayload));
    }

    [Fact]
    public void Enabling_charging_without_the_current_limits_is_refused()
    {
        var enable = () => MatterCommandTranslator.TranslateInvokes(
            Command(new DeviceCommandValue(MatterEvCharger.ChargingEnabledKey, CapabilityKind.Toggle, BoolValue: true)),
            Charger("""{"1":0,"65529":[1,2],"65531":[1]}"""), Type);

        enable.Should().Throw<MatterCommandNotTranslatableException>();
    }

    [Fact]
    public void A_command_the_charger_does_not_list_is_refused_before_the_wire()
    {
        var snapshot = Charger("""{"1":1,"5":32000,"6":6000,"65529":[1],"65531":[1,5,6]}""");
        var invokes = MatterCommandTranslator.TranslateInvokes(
            Command(new DeviceCommandValue(MatterEvCharger.ChargingEnabledKey, CapabilityKind.Toggle, BoolValue: true)), snapshot, Type);

        MatterWireConformance.Refusals([], invokes, false, snapshot).Should().ContainSingle().Which.Should().Contain("0x02");
    }

    [Fact]
    public void The_maximum_current_is_written_in_milliamperes_inside_the_served_range_only()
    {
        var snapshot = Charger();

        MatterCommandTranslator.Translate(
                Command(new DeviceCommandValue(MatterEvCharger.MaximumChargeCurrentKey, CapabilityKind.Number, NumberValue: 10)), snapshot, deviceTypeId: Type)
            .Should().ContainSingle().Which.Should().Be(new MatterCommandTranslator.ClusterWrite(Evse, 9, "10000"));
        foreach (var amperes in new[] { 5d, 33d })
        {
            var write = () => MatterCommandTranslator.Translate(
                Command(new DeviceCommandValue(MatterEvCharger.MaximumChargeCurrentKey, CapabilityKind.Number, NumberValue: amperes)),
                snapshot, deviceTypeId: Type);
            write.Should().Throw<MatterCommandNotTranslatableException>();
        }
    }

    [Fact]
    public void A_mode_label_changes_to_the_mode_the_device_reports_for_it()
    {
        MatterCommandTranslator.TranslateInvokes(
                Command(new DeviceCommandValue(MatterEvCharger.ModeKey, CapabilityKind.OpenEnum, TokenValue: "Solar")), Charger(), Type)
            .Should().ContainSingle().Which.Should().Be(new MatterCommandTranslator.ClusterInvoke(EvseMode, 0x00, """{"0":1}"""));
    }

    [Fact]
    public async Task A_charger_and_its_electrical_sensor_endpoint_are_one_device_with_the_sensor_readings()
    {
        var h = MatterStateHarness.Create();
        h.Adapter.SetClusterForEndpoint(0, Descriptor, """{"0":[{"0":22,"1":1}],"1":[29],"3":[1,2]}""");
        h.Adapter.SetClusterForEndpoint(1, Descriptor, $$"""{"0":[{"0":{{Type}},"1":1}],"1":[29,153],"3":[2]}""");
        h.Adapter.SetClusterForEndpoint(1, Evse, EvseJson);
        h.Adapter.SetClusterForEndpoint(2, Descriptor, """{"0":[{"0":1296,"1":1}],"1":[29,144],"3":[]}""");
        h.Adapter.SetClusterForEndpoint(2, Epm, EpmJson);

        await h.Plugin.EmitDiscoveryForNodeAsync(h.MakeNode(971UL), "Node", CancellationToken.None);

        var charger = h.Sink.Discovered.Should().ContainSingle().Which.Should().BeOfType<DiscoveredEvChargerDevice>().Subject;
        charger.Power.Should().NotBeNull();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Enabling_and_disabling_charging_travel_as_timed_invokes(bool enable)
    {
        var h = MatterStateHarness.Create();
        h.Adapter.SetClusterForEndpoint(0, Descriptor, """{"0":[{"0":22,"1":1}],"1":[29],"3":[1]}""");
        h.Adapter.SetClusterForEndpoint(1, Descriptor, $$"""{"0":[{"0":{{Type}},"1":1}],"1":[29,153],"3":[]}""");
        h.Adapter.SetClusterForEndpoint(1, Evse, EvseJson);
        await h.Plugin.EmitDiscoveryForNodeAsync(h.MakeNode(971UL), "Node", CancellationToken.None);
        h.Adapter.InvokeRequests.Clear();

        await h.Plugin.SendDeviceCommandAsync(
            MatterPlugin.DeviceSourceId(971UL, 1),
            Command(new DeviceCommandValue("evcharger.chargingEnabled", CapabilityKind.Toggle, BoolValue: enable)),
            CancellationToken.None);

        h.Adapter.InvokeRequests.Should().ContainSingle(r => r.ClusterId == Evse).Which.TimedInvokeTimeoutMs.Should().BePositive();
    }
}
