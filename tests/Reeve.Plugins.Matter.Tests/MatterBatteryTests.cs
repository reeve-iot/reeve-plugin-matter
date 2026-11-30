using AwesomeAssertions;
using Reeve.Contracts.Devices.Canonical;
using Reeve.PluginAbstractions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterBatteryTests
{
    private static readonly Guid Id = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private const string SourceId = "7:1";

    private static CanonicalDevice? Translate(params (uint cluster, string json)[] snapshot)
        => MatterStateTranslator.Translate(
            Id, SourceId, "Test",
            snapshot.ToDictionary(e => e.cluster, e => e.json),
            online: true, lastUpdateUtc: null);

    private static CanonicalDevice? TranslateAs(uint deviceTypeId, params (uint cluster, string json)[] snapshot)
        => MatterStateTranslator.Translate(
            Id, SourceId, "Test",
            snapshot.ToDictionary(e => e.cluster, e => e.json),
            online: true, lastUpdateUtc: null, deviceTypeId: deviceTypeId);

    private static TypedDiscoveredDevice MapWithBattery(params (uint id, string json)[] entries)
        => MatterClusterMapper.Map("src", "Test",
            entries.ToDictionary(e => e.id, e => e.json));

    private static TypedDiscoveredDevice MapWithBatteryTyped(uint deviceTypeId, params (uint id, string json)[] entries)
        => MatterClusterMapper.Map("src", "Test",
            entries.ToDictionary(e => e.id, e => e.json),
            [deviceTypeId]);

    private static string BatPctJson(int value) => $$$"""{"{{{12}}}": {{{value}}}}""";
    private static string BatLevelJson(int level) => $$$"""{"{{{14}}}": {{{level}}}}""";
    private static string BatCombinedJson(int pct, int level) => $$$"""{"{{{12}}}": {{{pct}}}, "{{{14}}}": {{{level}}}}""";

    private static string EmptyCluster => "{}";

    private const uint Ps = MatterClusterMapper.ClusterPowerSource;
    private const uint OnOff = MatterClusterMapper.ClusterOnOff;
    private const uint Level = MatterClusterMapper.ClusterLevelControl;
    private const uint Temp = MatterClusterMapper.ClusterTemperatureMeasurement;
    private const uint DoorLock = MatterClusterMapper.ClusterDoorLock;
    private const uint Cover = MatterClusterMapper.ClusterWindowCovering;
    private const uint Thermostat = MatterClusterMapper.ClusterThermostat;
    private const uint Valve = MatterClusterMapper.ClusterValveConfigurationAndControl;
    private const uint Fan = MatterClusterMapper.ClusterFanControl;
    private const uint SmokeCoAlarm = MatterClusterMapper.ClusterSmokeCoAlarm;
    private const uint BoolState = MatterClusterMapper.ClusterBooleanState;

    [Fact]
    public void PowerSource_BatPercent_142_Produces_71point0()
    {
        var d = Translate(
            (Temp, """{"0": 2200}"""),
            (Ps, BatPctJson(142)));
        var sensor = d.Should().BeOfType<SensorDevice>().Subject;
        sensor.BatteryLevel.Should().Be(71.0,
            "BatPercentRemaining=142 is half-percents: 142÷2 = 71.0 exactly");
    }

    [Fact]
    public void PowerSource_BatPercent_0_Produces_0point0()
    {
        var d = Translate(
            (Temp, """{"0": 2200}"""),
            (Ps, BatPctJson(0)));
        var sensor = d.Should().BeOfType<SensorDevice>().Subject;
        sensor.BatteryLevel.Should().Be(0.0,
            "BatPercentRemaining=0 → 0.0 %");
    }

    [Fact]
    public void PowerSource_BatPercent_200_Produces_100point0()
    {
        var d = Translate(
            (Temp, """{"0": 2200}"""),
            (Ps, BatPctJson(200)));
        var sensor = d.Should().BeOfType<SensorDevice>().Subject;
        sensor.BatteryLevel.Should().Be(100.0,
            "BatPercentRemaining=200 → 100.0 % (maximum)");
    }

    [Fact]
    public void PowerSource_Absent_BatteryLevel_Null()
    {
        var d = Translate((Temp, """{"0": 2200}"""));
        var sensor = d.Should().BeOfType<SensorDevice>().Subject;
        sensor.BatteryLevel.Should().BeNull(
            "absent PowerSource → BatteryLevel must be null, never fabricated");
    }

    [Fact]
    public void PowerSource_NoBatPercentAttr_BatteryLevel_Null()
    {
        var d = Translate(
            (Temp, """{"0": 2200}"""),
            (Ps, BatLevelJson(0)));
        var sensor = d.Should().BeOfType<SensorDevice>().Subject;
        sensor.BatteryLevel.Should().BeNull(
            "PowerSource without BatPercentRemaining attr → BatteryLevel must be null");
    }

    [Fact]
    public void PowerSource_BatChargeLevel_0_BatteryLow_False()
    {
        var d = Translate(
            (Temp, """{"0": 2200}"""),
            (Ps, BatLevelJson(0)));
        var sensor = d.Should().BeOfType<SensorDevice>().Subject;
        sensor.BatteryLow.Should().BeFalse(
            "BatChargeLevel=0 (OK) → BatteryLow=false");
    }

    [Fact]
    public void PowerSource_BatChargeLevel_1_BatteryLow_True()
    {
        var d = Translate(
            (Temp, """{"0": 2200}"""),
            (Ps, BatLevelJson(1)));
        var sensor = d.Should().BeOfType<SensorDevice>().Subject;
        sensor.BatteryLow.Should().BeTrue(
            "BatChargeLevel=1 (Warning) → BatteryLow=true");
    }

    [Fact]
    public void PowerSource_BatChargeLevel_2_BatteryLow_True()
    {
        var d = Translate(
            (Temp, """{"0": 2200}"""),
            (Ps, BatLevelJson(2)));
        var sensor = d.Should().BeOfType<SensorDevice>().Subject;
        sensor.BatteryLow.Should().BeTrue(
            "BatChargeLevel=2 (Critical) → BatteryLow=true");
    }

    [Fact]
    public void PowerSource_NoBatChargeLevelAttr_BatteryLow_Null()
    {
        var d = Translate(
            (Temp, """{"0": 2200}"""),
            (Ps, BatPctJson(100)));
        var sensor = d.Should().BeOfType<SensorDevice>().Subject;
        sensor.BatteryLow.Should().BeNull(
            "absent BatChargeLevel → BatteryLow null, never fabricated");
    }

    [Fact]
    public void Lock_WithPowerSource_Gets_BatteryLevel_And_BatteryLow()
    {
        var d = Translate(
            (DoorLock, """{"0": 1}"""),
            (Ps, BatCombinedJson(142, 1)));
        var lock1 = d.Should().BeOfType<LockDevice>().Subject;
        lock1.BatteryLevel.Should().Be(71.0, "Lock gets BatteryLevel from PowerSource");
        lock1.BatteryLow.Should().BeTrue("Lock gets BatteryLow from PowerSource");
    }

    [Fact]
    public void Contact_Sensor_WithPowerSource_Gets_BatteryLevel_And_BatteryLow()
    {
        var d = TranslateAs(MatterClusterMapper.DeviceTypeContactSensor,
            (BoolState, """{"0": false}"""),
            (Ps, BatCombinedJson(142, 0)));
        var sensor = d.Should().BeOfType<SensorDevice>().Subject;
        sensor.ContactOpen.Should().BeTrue("false StateValue → ContactOpen=true (inverted)");
        sensor.BatteryLevel.Should().Be(71.0, "Contact sensor gets BatteryLevel");
        sensor.BatteryLow.Should().BeFalse("BatChargeLevel=0 → BatteryLow=false");
    }

    [Fact]
    public void SmokeCo_WithPowerSource_Gets_BatteryLevel()
    {
        var d = Translate(
            (SmokeCoAlarm, """{"1": 0, "2": 0}"""),
            (Ps, BatCombinedJson(142, 1)));
        var smoke = d.Should().BeOfType<SmokeCoDetectorDevice>().Subject;
        smoke.BatteryLevel.Should().Be(71.0,
            "SmokeCo gets BatteryLevel from PowerSource BatPercentRemaining");
        smoke.BatteryLow.Should().BeTrue(
            "SmokeCo gets BatteryLow from PowerSource BatChargeLevel ≥ 1");
    }

    [Fact]
    public void Cover_WithPowerSource_Gets_BatteryLow_Only()
    {
        var d = Translate(
            (Cover, """{"14": 5000}"""),
            (Ps, BatCombinedJson(142, 1)));
        var cover = d.Should().BeOfType<CoverDevice>().Subject;
        cover.BatteryLow.Should().BeTrue("Cover gets BatteryLow from PowerSource");
    }

    [Fact]
    public void Climate_WithPowerSource_Gets_BatteryLow_And_BatteryLevel()
    {
        var d = Translate(
            (Thermostat, """{"0": 2100, "28": 4}"""),
            (Ps, BatCombinedJson(142, 2)));
        var climate = d.Should().BeOfType<ClimateDevice>().Subject;
        climate.BatteryLow.Should().BeTrue("Climate gets BatteryLow from PowerSource");
        climate.BatteryLevel.Should().Be(71.0,
            "BatPercentRemaining=142 is half-percents: 142÷2 = 71.0");
    }

    [Fact]
    public void Climate_WithPowerSource_BatPercent200_Produces_100point0()
    {
        var d = Translate(
            (Thermostat, """{"0": 2100, "28": 4}"""),
            (Ps, BatCombinedJson(200, 0)));
        var climate = d.Should().BeOfType<ClimateDevice>().Subject;
        climate.BatteryLevel.Should().Be(100.0,
            "BatPercentRemaining=200 → 100.0 % (Acme Thermostat full battery)");
        climate.BatteryLow.Should().BeFalse("BatChargeLevel=0 (OK) → BatteryLow=false");
    }

    [Fact]
    public void Valve_WithPowerSource_Gets_BatteryLow_Only()
    {
        var d = Translate(
            (Valve, """{"4": 1}"""),
            (Ps, BatCombinedJson(100, 1)));
        var valve = d.Should().BeOfType<ValveDevice>().Subject;
        valve.BatteryLow.Should().BeTrue("Valve gets BatteryLow from PowerSource");
    }

    [Fact]
    public void Fan_WithPowerSource_Gets_BatteryLow_Only()
    {
        var d = Translate(
            (Fan, """{"0": 1}"""),
            (Ps, BatCombinedJson(100, 1)));
        var fan = d.Should().BeOfType<FanDevice>().Subject;
        fan.BatteryLow.Should().BeTrue("Fan gets BatteryLow from PowerSource");
    }

    [Fact]
    public void Light_WithPowerSource_NoBatterySlot_MatterClusterBlobSuppressed()
    {
        var d = Translate(
            (OnOff, """{"0": true}"""),
            (Level, """{"0": 127}"""),
            (Ps, BatCombinedJson(142, 1)));
        var light = d.Should().BeOfType<LightDevice>().Subject;
        (light.UnmappedProperties ?? []).Should().NotContain(
            p => p.Key.StartsWith("matter_cluster_", System.StringComparison.Ordinal),
            "opaque matter_cluster_0x002F PowerSource blob is suppressed on the state path");
    }

    [Fact]
    public void Switch_WithPowerSource_NoBatterySlot_MatterClusterBlobSuppressed()
    {
        var d = Translate(
            (OnOff, """{"0": true}"""),
            (Ps, BatCombinedJson(142, 1)));
        var sw = d.Should().BeOfType<SwitchDevice>().Subject;
        (sw.UnmappedProperties ?? []).Should().NotContain(
            p => p.Key.StartsWith("matter_cluster_", System.StringComparison.Ordinal),
            "opaque matter_cluster_0x002F PowerSource blob is suppressed on the state path");
    }

    [Fact]
    public void PowerSource_Alone_Does_Not_Map_To_Sensor()
    {
        var result = MatterClusterMapper.Map("src", "Test",
            new Dictionary<uint, string> { [Ps] = BatPctJson(100) });
        result.Should().NotBeOfType<DiscoveredSensorDevice>(
            "PowerSource is enrichment — it must not trigger Sensor classification");
    }

    [Fact]
    public void PowerSource_NotIn_SensorClusterIds()
    {
        MatterClusterMapper.SensorClusterIds.Should().NotContain(
            MatterClusterMapper.ClusterPowerSource,
            "PowerSource is an enrichment cluster, not a measurement sensor");
    }

    [Fact]
    public void PowerSource_In_MappedClusterIds()
    {
        MatterClusterMapper.MappedClusterIds.Should().Contain(
            MatterClusterMapper.ClusterPowerSource,
            "PowerSource must be seeded/probed so battery data reaches the translator");
    }

    [Fact]
    public void Sensor_Discovery_WithPowerSource_Gets_BatteryLevel_And_BatteryLow_Slots()
    {
        var result = MapWithBattery(
            (Temp, """{"0": 2200}"""),
            (Ps, BatCombinedJson(100, 0)));
        var sensor = result.Should().BeOfType<DiscoveredSensorDevice>().Subject;
        sensor.BatteryLevel.Should().NotBeNull(
            "BatPercentRemaining present → BatteryLevel discovery slot must be declared");
        sensor.BatteryLow.Should().NotBeNull(
            "BatChargeLevel present → BatteryLow discovery slot must be declared");
    }

    [Fact]
    public void Sensor_Discovery_WithPowerSource_NoBatPercent_NoBatteryLevelSlot()
    {
        var result = MapWithBattery(
            (Temp, """{"0": 2200}"""),
            (Ps, BatLevelJson(0)));
        var sensor = result.Should().BeOfType<DiscoveredSensorDevice>().Subject;
        sensor.BatteryLevel.Should().BeNull(
            "no BatPercentRemaining attr → no BatteryLevel slot in discovery (anti-fabrication)");
        sensor.BatteryLow.Should().NotBeNull(
            "BatChargeLevel present → BatteryLow slot declared");
    }

    [Fact]
    public void Lock_Discovery_WithPowerSource_Gets_BatteryLevel_And_BatteryLow_Slots()
    {
        var result = MapWithBattery(
            (DoorLock, """{"0": 1}"""),
            (Ps, BatCombinedJson(100, 0)));
        var lock1 = result.Should().BeOfType<DiscoveredLockDevice>().Subject;
        lock1.BatteryLevel.Should().NotBeNull("Lock gets BatteryLevel discovery slot");
        lock1.BatteryLow.Should().NotBeNull("Lock gets BatteryLow discovery slot");
    }

    [Fact]
    public void Cover_Discovery_WithPowerSource_Gets_BatteryLow_Slot_Only()
    {
        var result = MapWithBattery(
            (Cover, """{"14": 5000}"""),
            (Ps, BatCombinedJson(100, 0)));
        var cover = result.Should().BeOfType<DiscoveredCoverDevice>().Subject;
        cover.BatteryLow.Should().NotBeNull("Cover gets BatteryLow discovery slot");
    }

    [Fact]
    public void Climate_Discovery_WithPowerSource_Gets_BatteryLevel_And_BatteryLow_Slots()
    {
        var result = MapWithBattery(
            (Thermostat, """{"0": 2100}"""),
            (Ps, BatCombinedJson(200, 0)));
        var climate = result.Should().BeOfType<DiscoveredClimateDevice>().Subject;
        climate.BatteryLevel.Should().NotBeNull(
            "BatPercentRemaining present → BatteryLevel discovery slot must be declared on Climate");
        climate.BatteryLow.Should().NotBeNull(
            "BatChargeLevel present → BatteryLow discovery slot must be declared on Climate");
    }

    [Fact]
    public void Climate_Discovery_WithPowerSource_NoBatPercent_NoBatteryLevelSlot()
    {
        var result = MapWithBattery(
            (Thermostat, """{"0": 2100}"""),
            (Ps, BatLevelJson(0)));
        var climate = result.Should().BeOfType<DiscoveredClimateDevice>().Subject;
        climate.BatteryLevel.Should().BeNull(
            "no BatPercentRemaining attr → no Climate BatteryLevel slot (anti-fabrication)");
        climate.BatteryLow.Should().NotBeNull(
            "BatChargeLevel present → BatteryLow slot declared");
    }

    [Fact]
    public void Light_Discovery_WithPowerSource_NoSlot_MatterClusterBlobSuppressed()
    {
        var result = MapWithBattery(
            (OnOff, """{"0": true}"""),
            (Level, """{"0": 200}"""),
            (Ps, BatCombinedJson(100, 0)));
        var light = result.Should().BeOfType<DiscoveredLightDevice>().Subject;
        (light.UnmappedProperties ?? []).Should().NotContain(
            p => p.Key.StartsWith("matter_cluster_"),
            "opaque matter_cluster_0x002F PowerSource blob is suppressed in discovery");
    }

    [Fact]
    public void PowerSource_JsonNull_BatPercent_Treated_As_Absent()
    {
        var d = Translate(
            (Temp, """{"0": 2200}"""),
            (Ps, """{"12": null}"""));
        var sensor = d.Should().BeOfType<SensorDevice>().Subject;
        sensor.BatteryLevel.Should().BeNull(
            "JSON null BatPercentRemaining must be treated as absent, never fabricated");
    }
}
