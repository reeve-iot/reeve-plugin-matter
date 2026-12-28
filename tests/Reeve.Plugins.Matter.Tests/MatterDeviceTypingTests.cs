using AwesomeAssertions;
using Reeve.Contracts.Devices.Canonical;
using Reeve.PluginAbstractions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterDeviceTypingTests
{
    private static readonly Guid Id = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private const string SourceId = "42:1";

    private static IReadOnlyDictionary<uint, string> Clusters(params uint[] ids)
        => ids.ToDictionary(id => id, _ => "{}");

    private static IReadOnlyDictionary<uint, string> ClustersWithJson(params (uint id, string json)[] entries)
        => entries.ToDictionary(e => e.id, e => e.json);

    [Fact]
    public void ParseDescriptorDeviceTypes_ReturnsSingleEntry()
    {
        var list = MatterClusterMapper.ParseDescriptorDeviceTypes(
            """{"0":[{"0":256,"1":2}],"1":[6,29]}""");
        list.Should().BeEquivalentTo(new uint[] { 256u });
    }

    [Fact]
    public void ParseDescriptorDeviceTypes_ReturnsAllEntries()
    {
        var list = MatterClusterMapper.ParseDescriptorDeviceTypes(
            """{"0":[{"0":61442,"1":1},{"0":256,"1":2}],"1":[6,29]}""");
        list.Should().HaveCount(2);
        list.Should().ContainInOrder(new uint[] { 61442u, 256u });
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("""{"1":[6,29]}""")]
    [InlineData("""{"0":[]}""")]
    public void ParseDescriptorDeviceTypes_EmptyForAbsentOrMalformed(string? json)
    {
        MatterClusterMapper.ParseDescriptorDeviceTypes(json).Should().BeEmpty();
    }

    [Theory]
    [InlineData(0x0100u)]
    [InlineData(0x0101u)]
    [InlineData(0x010Cu)]
    [InlineData(0x010Du)]
    public void OnOffOnly_WithLightDeviceType_MapsToLight(uint deviceTypeId)
    {
        var result = MatterClusterMapper.Map("src", "Test",
            ClustersWithJson((MatterClusterMapper.ClusterOnOff, """{"0": true}""")),
            deviceTypeIds: new[] { deviceTypeId });

        result.Should().BeOfType<DiscoveredLightDevice>(
            $"device type 0x{deviceTypeId:X4} is a light type — must classify as Light even with OnOff-only clusters");
    }

    [Theory]
    [InlineData(0x010Au)]
    [InlineData(0x010Bu)]
    public void OnOffPlusLevel_WithPlugDeviceType_IsNotDimmableLight(uint deviceTypeId)
    {
        var result = MatterClusterMapper.Map("src", "Test",
            ClustersWithJson(
                (MatterClusterMapper.ClusterOnOff, """{"0": true}"""),
                (MatterClusterMapper.ClusterLevelControl, """{"0": 127}""")),
            deviceTypeIds: new[] { deviceTypeId });

        result.Should().NotBeOfType<DiscoveredLightDevice>(
            $"device type 0x{deviceTypeId:X4} is a plug/outlet type — must NOT classify as a dimmable light");
    }

    [Fact]
    public void OnOffOnly_WithLightType_InMultiEntryList_MapsToLight()
    {
        var result = MatterClusterMapper.Map("src", "Test",
            ClustersWithJson((MatterClusterMapper.ClusterOnOff, """{"0": true}""")),
            deviceTypeIds: new uint[] { 0xF002u, 0x0100u });
        result.Should().BeOfType<DiscoveredLightDevice>(
            "first TABLE HIT over any entry: 0x0100 (OnOffLight) is in the light table, must classify as Light");
    }

    [Fact]
    public void APlugListedBeforeAColourLight_StaysAnOutlet()
    {
        uint[] deviceTypes =
            [MatterClusterMapper.DeviceTypeOnOffPlugInUnit, MatterClusterMapper.DeviceTypeExtendedColorLight];
        var clusters = OnOffAndMaybeLevel(dimmable: true);

        var discovered = MatterClusterMapper.Map(SourceId, "Plug", clusters, deviceTypes);
        var classified = MatterPlugin.ClassifiedDeviceTypeId(deviceTypes, deviceTypes[0]);
        var state = MatterStateTranslator.Translate(Id, SourceId, "Plug", clusters,
            online: true, lastUpdateUtc: null, deviceTypeId: classified);

        classified.Should().Be(MatterClusterMapper.DeviceTypeOnOffPlugInUnit);
        discovered.Should().BeOfType<DiscoveredOutletDevice>();
        state.Should().BeOfType<OutletDevice>();
    }

    [Fact]
    public void EmptyDeviceTypeList_FallsBackToClusterLadder()
    {
        var result = MatterClusterMapper.Map("src", "Test",
            ClustersWithJson((MatterClusterMapper.ClusterOnOff, """{"0": true}""")),
            deviceTypeIds: Array.Empty<uint>());
        result.Should().BeOfType<DiscoveredSwitchDevice>(
            "empty device type list → cluster ladder unchanged → OnOff-only → Switch");
    }

    [Fact]
    public void UnknownDeviceType_FallsBackToClusterLadder()
    {
        var result = MatterClusterMapper.Map("src", "Test",
            ClustersWithJson((MatterClusterMapper.ClusterOnOff, """{"0": true}""")),
            deviceTypeIds: new uint[] { 0xFFFFu });
        result.Should().BeOfType<DiscoveredSwitchDevice>(
            "unknown device type → cluster ladder unchanged → OnOff-only → Switch");
    }

    [Fact]
    public void ExistingUintDeviceTypeId_ThermostatFallback_StillWorks()
    {
        var result = MatterClusterMapper.Map("src", "Test",
            Clusters(MatterClusterMapper.ClusterOnOff),
            deviceTypeId: MatterClusterMapper.DeviceTypeThermostat);
        result.Should().BeOfType<DiscoveredClimateDevice>(
            "existing single-uint deviceTypeId overload must still route 0x0301 → Climate");
    }

    [Theory]
    [InlineData(0x0100u)]
    [InlineData(0x010Cu)]
    [InlineData(0x010Du)]
    public void Translator_OnOffOnly_WithLightDeviceType_ProjectsLight(uint deviceTypeId)
    {
        var result = MatterStateTranslator.Translate(
            Id, SourceId, "Test",
            new Dictionary<uint, string>
            {
                [MatterClusterMapper.ClusterOnOff] = """{"0": true}"""
            },
            online: true, lastUpdateUtc: null, deviceTypeId: deviceTypeId);

        result.Should().BeOfType<LightDevice>(
            $"device type 0x{deviceTypeId:X4} → state translator must classify OnOff-only as Light, not Switch");
    }

    [Fact]
    public void Translator_OnOffOnly_NoDeviceType_ProjectsSwitch()
    {
        var result = MatterStateTranslator.Translate(
            Id, SourceId, "Test",
            new Dictionary<uint, string>
            {
                [MatterClusterMapper.ClusterOnOff] = """{"0": true}"""
            },
            online: true, lastUpdateUtc: null, deviceTypeId: 0u);

        result.Should().BeOfType<SwitchDevice>(
            "no device type → ladder → OnOff-only → Switch");
    }

    [Fact]
    public async Task Discovery_DeviceType268_ColorTemperatureLight_MapsToLight_NotSwitch()
    {
        var harness = MatterStateHarness.Create();
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":268,"1":2}],"1":[6,29]}""");
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");

        var node = harness.MakeNode(nodeId: 99);
        await harness.Plugin.EmitDiscoveryAfterCommissionAsync(node, "CT Light", CancellationToken.None);

        harness.Sink.Discovered.Should().ContainSingle().Which
            .Should().BeOfType<DiscoveredLightDevice>(
                "device type 268=0x010C is ColorTemperatureLight — must emit Light, NOT Switch");
    }

    [Fact]
    public async Task Discovery_BridgedPlug_EmitsStateInTheShapeItsOwnDescriptorDeclared()
    {
        var harness = MatterStateHarness.Create();
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":19,"1":1},{"0":266,"1":1}],"1":[6,8,29]}""");
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterLevelControl, """{"0": 127}""");

        await harness.Plugin.EmitDiscoveryAfterCommissionAsync(
            harness.MakeNode(nodeId: 0x5B), "Bridged plug", CancellationToken.None);

        harness.Sink.Discovered.Should().ContainSingle().Which.Should().BeOfType<DiscoveredOutletDevice>(
            "precondition: the plug device type is the first entry the mapper's table knows, and it wins over "
            + "the OnOff+Level ladder reading — without that this proves nothing about the state side");
        harness.Sink.TypedStates.Should().ContainSingle().Which.State.Should().BeOfType<OutletDevice>(
            "the backend keys state off the descriptor this same pass published, so a LightDevice here leaves "
            + "every key the outlet descriptor declared unfilled");
    }

    private static string ShapeOf(TypedDiscoveredDevice discovered) =>
        discovered.GetType().Name["Discovered".Length..];

    private static string ShapeOf(CanonicalDevice? state) => state?.GetType().Name ?? "UnknownDevice";

    private static IReadOnlyDictionary<uint, string> OnOffAndMaybeLevel(bool dimmable) => dimmable
        ? ClustersWithJson(
            (MatterClusterMapper.ClusterOnOff, """{"0": true}"""),
            (MatterClusterMapper.ClusterLevelControl, """{"0": 127}"""))
        : ClustersWithJson((MatterClusterMapper.ClusterOnOff, """{"0": true}"""));

    [Theory]
    [InlineData(0x010Bu, true)]
    [InlineData(0x0100u, false)]
    public void A_descriptor_that_never_answered_types_the_device_the_same_way_on_both_sides(
        uint deviceTypeId, bool dimmable)
    {
        var clusters = OnOffAndMaybeLevel(dimmable);

        var discovered = MatterClusterMapper.Map(SourceId, "Sleepy device", clusters, deviceTypeId);
        var state = MatterStateTranslator.Translate(Id, SourceId, "Sleepy device", clusters,
            online: true, lastUpdateUtc: null, deviceTypeId: deviceTypeId);

        ShapeOf(state).Should().Be(ShapeOf(discovered));
    }

    [Fact]
    public async Task A_descriptor_that_never_answered_still_types_the_node_the_same_way_on_both_sides()
    {
        var harness = MatterStateHarness.Create();
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");
        await harness.Plugin.EmitDiscoveryAfterCommissionAsync(
            harness.MakeNode(nodeId: 0x5E), "Sleepy light", CancellationToken.None);
        var discovered = harness.Sink.Discovered.Should().ContainSingle().Subject;
        var state = harness.Sink.TypedStates.Should().ContainSingle().Subject.State;
        ShapeOf(state).Should().Be(ShapeOf(discovered));
    }

    [Theory]
    [InlineData(0x010Bu, true)]
    [InlineData(0x0100u, false)]
    public void A_descriptor_that_answered_types_the_device_the_same_way_on_both_sides(
        uint deviceTypeId, bool dimmable)
    {
        var clusters = OnOffAndMaybeLevel(dimmable);

        var discovered = MatterClusterMapper.Map(SourceId, "Device", clusters, new[] { deviceTypeId });
        var state = MatterStateTranslator.Translate(Id, SourceId, "Device", clusters,
            online: true, lastUpdateUtc: null, deviceTypeId: deviceTypeId);

        ShapeOf(state).Should().Be(ShapeOf(discovered));
    }

    [Fact]
    public void BridgedThermostat_WithTheClusterReadUnanswered_StillMapsToClimate()
    {
        var result = MatterClusterMapper.Map("src", "Bridged thermostat", Clusters(),
            deviceTypeIds: new uint[] { 0x0013u, MatterClusterMapper.DeviceTypeThermostat });

        result.Should().BeOfType<DiscoveredClimateDevice>(
            "the device-type fallback exists precisely for the unanswered read, and a bridge must not disable it");
    }

    [Fact]
    public async Task Discovery_BridgedContactSensor_ReachesTheBackendWithAContactReading()
    {
        var harness = MatterStateHarness.Create();
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":19,"1":1},{"0":21,"1":1}],"1":[69,29]}""");
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterBooleanState, """{"0": false}""");

        await harness.Plugin.EmitDiscoveryAfterCommissionAsync(
            harness.MakeNode(nodeId: 0x5C), "Bridged contact", CancellationToken.None);

        harness.Sink.Discovered.Should().ContainSingle().Which.Should().BeOfType<DiscoveredSensorDevice>()
            .Which.ContactOpen.Should().NotBeNull("a bridged contact sensor still declares a contact slot");
        harness.Sink.TypedStates.Should().ContainSingle().Which.State.Should().BeOfType<SensorDevice>()
            .Which.ContactOpen.Should().BeTrue(
                "without the device type the reading has no canonical slot and the whole shape is dropped");
    }

    private const string Temperature = """{"0": 2150}""";
    private const string Humidity = """{"0": 4500}""";

    public static TheoryData<string, uint[], (uint, string)[], string> MeasurementBesideTheDefiningCluster => new()
    {
        { "smoke alarm with temperature and humidity", [0x0076u],
            [(MatterClusterMapper.ClusterSmokeCoAlarm, """{"1": 0, "2": 0, "65532": 3}"""),
             (MatterClusterMapper.ClusterTemperatureMeasurement, Temperature),
             (MatterClusterMapper.ClusterRelativeHumidityMeasurement, Humidity)],
            "SmokeCoDetectorDevice" },
        { "smoke alarm whose descriptor never answered", [],
            [(MatterClusterMapper.ClusterSmokeCoAlarm, """{"1": 0, "2": 0, "65532": 3}"""),
             (MatterClusterMapper.ClusterTemperatureMeasurement, Temperature)],
            "SmokeCoDetectorDevice" },
        { "sleepy smoke alarm whose alarm cluster read timed out", [0x0076u],
            [(MatterClusterMapper.ClusterTemperatureMeasurement, Temperature)],
            "SmokeCoDetectorDevice" },
        { "water valve with a flow sensor", [0x0042u],
            [(MatterClusterMapper.ClusterValveConfigurationAndControl, """{"4": 0}"""),
             (MatterClusterMapper.ClusterFlowMeasurement, """{"0": 12}""")],
            "ValveDevice" },
        { "pump with level control and a pressure sensor", [0x0303u],
            [(MatterClusterMapper.ClusterOnOff, """{"0": true}"""),
             (MatterClusterMapper.ClusterLevelControl, """{"0": 127}"""),
             (MatterClusterMapper.ClusterPressureMeasurement, """{"0": 1013}""")],
            "SwitchDevice" },
        { "mounted on/off control that meters power", [0x010Fu],
            [(MatterClusterMapper.ClusterOnOff, """{"0": true}"""),
             (MatterClusterMapper.ClusterElectricalPowerMeasurement, """{"8": 5000}""")],
            "SwitchDevice" },
        { "mounted dimmable load control that meters power", [0x0110u],
            [(MatterClusterMapper.ClusterOnOff, """{"0": true}"""),
             (MatterClusterMapper.ClusterLevelControl, """{"0": 127}"""),
             (MatterClusterMapper.ClusterElectricalPowerMeasurement, """{"8": 5000}""")],
            "SwitchDevice" },
        { "on/off endpoint of an unknown device type that also has a Switch cluster", [],
            [(MatterClusterMapper.ClusterOnOff, """{"0": true}"""),
             (MatterClusterMapper.ClusterSwitch, """{"65532": 2}""")],
            "SwitchDevice" },
        { "relay of an unknown device type that meters power", [0xFFF1u],
            [(MatterClusterMapper.ClusterOnOff, """{"0": true}"""),
             (MatterClusterMapper.ClusterElectricalPowerMeasurement, """{"8": 5000}""")],
            "SwitchDevice" },
        { "door lock with a temperature sensor", [0x000Au],
            [(MatterClusterMapper.ClusterDoorLock, """{"0": 1}"""),
             (MatterClusterMapper.ClusterTemperatureMeasurement, Temperature)],
            "LockDevice" },
        { "window covering with a light sensor", [0x0202u],
            [(MatterClusterMapper.ClusterWindowCovering, """{"14": 5000}"""),
             (MatterClusterMapper.ClusterIlluminanceMeasurement, """{"0": 20001}""")],
            "CoverDevice" },
        { "fan with a PM2.5 sensor", [0x002Bu],
            [(MatterClusterMapper.ClusterFanControl, """{"0": 1}"""),
             (MatterClusterMapper.ClusterPm25Concentration, """{"0": 12, "8": 4}""")],
            "FanDevice" },
        { "air purifier with a PM2.5 sensor", [0x002Du],
            [(MatterClusterMapper.ClusterFanControl, """{"0": 1}"""),
             (MatterClusterMapper.ClusterPm25Concentration, """{"0": 12, "8": 4}""")],
            "AirPurifierDevice" },
    };

    [Theory]
    [MemberData(nameof(MeasurementBesideTheDefiningCluster))]
    public void A_measurement_cluster_does_not_take_over_the_endpoint_it_sits_on(
        string device, uint[] deviceTypes, (uint, string)[] clusters, string expectedShape)
    {
        var snapshot = ClustersWithJson(clusters);
        var classifying = MatterClusterMapper.TryResolveClassifyingDeviceType(deviceTypes, out var dt) ? dt : 0u;

        var discovered = MatterClusterMapper.Map(SourceId, device, snapshot, deviceTypes);
        var state = MatterStateTranslator.Translate(Id, SourceId, device, snapshot,
            online: true, lastUpdateUtc: null, deviceTypeId: classifying);

        ShapeOf(discovered).Should().Be(expectedShape, $"a {device} is published by what it does");
        ShapeOf(state).Should().Be(expectedShape, $"the state of a {device} must fill the shape discovery published");
    }

    [Theory]
    [InlineData(0x0015u)]
    [InlineData(0x0043u)]
    [InlineData(0x0041u)]
    [InlineData(0x0044u)]
    public void A_boolean_state_sensor_that_also_measures_temperature_keeps_both_readings(uint deviceTypeId)
    {
        var snapshot = ClustersWithJson(
            (MatterClusterMapper.ClusterBooleanState, """{"0": true}"""),
            (MatterClusterMapper.ClusterTemperatureMeasurement, Temperature));

        var discovered = MatterClusterMapper.Map(SourceId, "Sensor", snapshot, new[] { deviceTypeId })
            .Should().BeOfType<DiscoveredSensorDevice>().Subject;
        var state = MatterStateTranslator.Translate(Id, SourceId, "Sensor", snapshot,
            online: true, lastUpdateUtc: null, deviceTypeId: deviceTypeId).Should().BeOfType<SensorDevice>().Subject;

        discovered.Temperature.Should().NotBeNull();
        state.Temperature.Should().Be(21.5);
        switch (deviceTypeId)
        {
            case MatterClusterMapper.DeviceTypeContactSensor:
                discovered.ContactOpen.Should().NotBeNull();
                state.ContactOpen.Should().BeFalse("BooleanState true is a closed contact");
                break;
            case MatterClusterMapper.DeviceTypeWaterLeakDetector:
                discovered.LeakDetected.Should().NotBeNull();
                state.LeakDetected.Should().BeTrue();
                break;
            case MatterClusterMapper.DeviceTypeWaterFreezeDetector:
                discovered.FreezeDetected.Should().NotBeNull();
                state.FreezeDetected.Should().BeTrue();
                break;
            default:
                discovered.RainDetected.Should().NotBeNull();
                state.RainDetected.Should().BeTrue();
                break;
        }
    }
}
