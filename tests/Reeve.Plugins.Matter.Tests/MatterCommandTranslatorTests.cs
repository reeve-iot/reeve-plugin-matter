using System.Globalization;
using AwesomeAssertions;
using Reeve.Contracts.Devices.Canonical;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterCommandTranslatorTests
{
    private static DeviceCommand Cmd(DeviceType type, params DeviceCommandValue[] values)
        => new(type, values);

    private static MatterCommandTranslator.ClusterWrite Single(DeviceCommand command)
        => MatterCommandTranslator.Translate(command).Should().ContainSingle().Subject;

    [Fact]
    public void Light_IsOn_True_WritesOnOffCluster()
    {
        var w = Single(Cmd(DeviceType.Light, DeviceCommandValue.Toggle("light.isOn", true)));
        w.ClusterId.Should().Be(MatterClusterMapper.ClusterOnOff);
        w.AttributeId.Should().Be(0x0000u);
        w.ValueJson.Should().Be("true");
    }

    [Fact]
    public void Light_IsOn_False_WritesOnOffFalse()
    {
        var w = Single(Cmd(DeviceType.Light, DeviceCommandValue.Toggle("light.isOn", false)));
        w.ValueJson.Should().Be("false");
    }

    [Fact]
    public void Light_Brightness_Percent_ConvertsToZclLevel()
    {
        var w = Single(Cmd(DeviceType.Light, DeviceCommandValue.Number("light.brightness", 50)));
        w.ClusterId.Should().Be(MatterClusterMapper.ClusterLevelControl);
        w.AttributeId.Should().Be(0x0000u);
        w.ValueJson.Should().Be("127");
    }

    [Fact]
    public void Light_Brightness_Full_Is254()
    {
        var w = Single(Cmd(DeviceType.Light, DeviceCommandValue.Number("light.brightness", 100)));
        w.ValueJson.Should().Be("254");
    }

    [Fact]
    public void Light_ColorTemperature_Kelvin_ConvertsToMireds()
    {
        var w = Single(Cmd(DeviceType.Light, DeviceCommandValue.Number("light.colorTemperature", 4000)));
        w.ClusterId.Should().Be(MatterClusterMapper.ClusterColorControl);
        w.AttributeId.Should().Be(0x0007u);
        w.ValueJson.Should().Be("250");
    }

    [Fact]
    public void Light_Color_WritesCurrentXAndCurrentY()
    {
        var writes = MatterCommandTranslator.Translate(
            Cmd(DeviceType.Light, DeviceCommandValue.Color("light.color", new ColorValue(255, 0, 0))));

        writes.Should().HaveCount(2);
        writes.Should().Contain(w => w.ClusterId == MatterClusterMapper.ClusterColorControl && w.AttributeId == 0x0003u);
        writes.Should().Contain(w => w.ClusterId == MatterClusterMapper.ClusterColorControl && w.AttributeId == 0x0004u);
    }

    [Fact]
    public void Light_MultipleCapabilities_FanOutToMultipleWrites()
    {
        var writes = MatterCommandTranslator.Translate(Cmd(DeviceType.Light,
            DeviceCommandValue.Toggle("light.isOn", true),
            DeviceCommandValue.Number("light.brightness", 100)));

        writes.Should().HaveCount(2);
        writes.Should().Contain(w => w.ClusterId == MatterClusterMapper.ClusterOnOff && w.ValueJson == "true");
        writes.Should().Contain(w => w.ClusterId == MatterClusterMapper.ClusterLevelControl && w.ValueJson == "254");
    }

    [Fact]
    public void Switch_ChannelToggle_WritesOnOff()
    {
        var w = Single(Cmd(DeviceType.Switch, DeviceCommandValue.Toggle("switch.channels[0].isOn", true)));
        w.ClusterId.Should().Be(MatterClusterMapper.ClusterOnOff);
        w.AttributeId.Should().Be(0x0000u);
        w.ValueJson.Should().Be("true");
    }

    [Fact]
    public void Outlet_ChannelToggle_WritesOnOff()
    {
        var w = Single(Cmd(DeviceType.Outlet, DeviceCommandValue.Toggle("outlet.channels[0].isOn", false)));
        w.ClusterId.Should().Be(MatterClusterMapper.ClusterOnOff);
        w.ValueJson.Should().Be("false");
    }

    [Fact]
    public void Lock_Locked_WritesDoorLockTarget0()
    {
        var w = Single(Cmd(DeviceType.Lock, DeviceCommandValue.Enum("lock.lockState", LockStateTokens.Locked)));
        w.ClusterId.Should().Be(MatterClusterMapper.ClusterDoorLock);
        w.ValueJson.Should().Be("0");
    }

    [Fact]
    public void Lock_Unlocked_WritesNothing_WhenTheLockFeaturesAreUnknown()
    {
        MatterCommandTranslator.Translate(
            Cmd(DeviceType.Lock, DeviceCommandValue.Enum("lock.lockState", LockStateTokens.Unlocked)))
            .Should().BeEmpty("without the FeatureMap the plain unlock and the latch-pulling one cannot be told apart");
    }

    [Fact]
    public void Lock_Unlock_ConsultsTheDoorLockCluster()
    {
        MatterCommandTranslator.ClustersConsultedBy(
            Cmd(DeviceType.Lock, DeviceCommandValue.Enum("lock.lockState", LockStateTokens.Unlocked)),
            new Dictionary<uint, string>())
            .Should().Contain(MatterClusterMapper.ClusterDoorLock,
                "a cold replica must read the lock's FeatureMap before choosing the unlock command");
    }

    [Fact]
    public void Lock_Jammed_IsReportedOnly_NotCommandable()
    {
        MatterCommandTranslator.Translate(
            Cmd(DeviceType.Lock, DeviceCommandValue.Enum("lock.lockState", LockStateTokens.Jammed)))
            .Should().BeEmpty();
    }

    [Fact]
    public void Cover_Open_WritesWindowCoveringMotion0()
    {
        var w = Single(Cmd(DeviceType.Cover, DeviceCommandValue.Enum("cover.state", CoverStateTokens.Open)));
        w.ClusterId.Should().Be(MatterClusterMapper.ClusterWindowCovering);
        w.AttributeId.Should().Be(0x0001u);
        w.ValueJson.Should().Be("0");
    }

    [Fact]
    public void Cover_Position_InvertsCanonicalOpenAxisToMatterLift()
    {
        var w = Single(Cmd(DeviceType.Cover, DeviceCommandValue.Number("cover.position", 100)));
        w.ClusterId.Should().Be(MatterClusterMapper.ClusterWindowCovering);
        w.AttributeId.Should().Be(0x000Bu);
        w.ValueJson.Should().Be("0");
    }

    [Fact]
    public void Cover_Position_Closed_IsFullLift()
    {
        var w = Single(Cmd(DeviceType.Cover, DeviceCommandValue.Number("cover.position", 0)));
        w.ValueJson.Should().Be("10000");
    }

    [Fact]
    public void Climate_Heat_WritesSystemMode4()
    {
        var w = Single(Cmd(DeviceType.Climate, DeviceCommandValue.Enum("climate.mode", ClimateModeTokens.Heat)));
        w.ClusterId.Should().Be(MatterClusterMapper.ClusterThermostat);
        w.AttributeId.Should().Be(0x001Cu);
        w.ValueJson.Should().Be("4");
    }

    [Fact]
    public void Climate_SystemOff_WritesSystemMode0()
    {
        var w = Single(Cmd(DeviceType.Climate, DeviceCommandValue.Enum("climate.mode", ClimateModeTokens.SystemOff)));
        w.ValueJson.Should().Be("0");
    }

    [Fact]
    public void Climate_Dry_WritesSystemMode8()
    {
        var w = Single(Cmd(DeviceType.Climate, DeviceCommandValue.Enum("climate.mode", ClimateModeTokens.Dry)));
        w.ClusterId.Should().Be(MatterClusterMapper.ClusterThermostat);
        w.AttributeId.Should().Be(0x001Cu);
        w.ValueJson.Should().Be("8");
    }

    [Fact]
    public void Climate_FanOnly_WritesSystemMode7()
    {
        var w = Single(Cmd(DeviceType.Climate, DeviceCommandValue.Enum("climate.mode", ClimateModeTokens.FanOnly)));
        w.ClusterId.Should().Be(MatterClusterMapper.ClusterThermostat);
        w.AttributeId.Should().Be(0x001Cu);
        w.ValueJson.Should().Be("7");
    }

    [Fact]
    public void Climate_TargetTemperature_WritesOccupiedHeatingSetpoint0x0012_CentiDegrees()
    {
        var w = Single(Cmd(DeviceType.Climate, DeviceCommandValue.Number("climate.targetTemperature", 21.5)));
        w.ClusterId.Should().Be(MatterClusterMapper.ClusterThermostat);
        w.AttributeId.Should().Be(0x0012u);
        w.ValueJson.Should().Be("2150");
    }

    [Fact]
    public void Climate_HeatingSetpoint_WritesOccupiedHeatingSetpoint0x0012_CentiDegrees()
    {
        var w = Single(Cmd(DeviceType.Climate, DeviceCommandValue.Number("climate.heatingSetpoint", 20.0)));
        w.ClusterId.Should().Be(MatterClusterMapper.ClusterThermostat);
        w.AttributeId.Should().Be(0x0012u);
        w.ValueJson.Should().Be("2000");
    }

    [Fact]
    public void Climate_CoolingSetpoint_WritesOccupiedCoolingSetpoint0x0011_CentiDegrees()
    {
        var w = Single(Cmd(DeviceType.Climate, DeviceCommandValue.Number("climate.coolingSetpoint", 24.5)));
        w.ClusterId.Should().Be(MatterClusterMapper.ClusterThermostat);
        w.AttributeId.Should().Be(0x0011u);
        w.ValueJson.Should().Be("2450");
    }

    [Fact]
    public void Climate_DualSetpoints_FanOutToBothHeatingAndCoolingAttributes()
    {
        var writes = MatterCommandTranslator.Translate(Cmd(DeviceType.Climate,
            DeviceCommandValue.Number("climate.heatingSetpoint", 19),
            DeviceCommandValue.Number("climate.coolingSetpoint", 26)));

        writes.Should().HaveCount(2);
        writes.Should().Contain(w => w.ClusterId == MatterClusterMapper.ClusterThermostat
            && w.AttributeId == 0x0012u && w.ValueJson == "1900");
        writes.Should().Contain(w => w.ClusterId == MatterClusterMapper.ClusterThermostat
            && w.AttributeId == 0x0011u && w.ValueJson == "2600");
    }

    [Fact]
    public void Fan_FanMode_Medium_WritesFanMode2()
    {
        var w = Single(Cmd(DeviceType.Fan, DeviceCommandValue.Enum("fan.fanMode", FanModeTokens.Medium)));
        w.ClusterId.Should().Be(MatterClusterMapper.ClusterFanControl);
        w.AttributeId.Should().Be(0x0000u);
        w.ValueJson.Should().Be("2");
    }

    [Fact]
    public void Fan_IsOn_False_WritesFanMode0()
    {
        var w = Single(Cmd(DeviceType.Fan, DeviceCommandValue.Toggle("fan.isOn", false)));
        w.ClusterId.Should().Be(MatterClusterMapper.ClusterFanControl);
        w.ValueJson.Should().Be("0");
    }

    [Fact]
    public void Fan_Percent_WritesPercentSetting0x0002_IdentityScale()
    {
        var w = Single(Cmd(DeviceType.Fan, DeviceCommandValue.Number("fan.percent", 65)));
        w.ClusterId.Should().Be(MatterClusterMapper.ClusterFanControl);
        w.AttributeId.Should().Be(0x0002u);
        w.ValueJson.Should().Be("65");
    }

    [Theory]
    [InlineData(0, "0")]
    [InlineData(100, "100")]
    [InlineData(33.4, "33")]
    [InlineData(150, "100")]
    [InlineData(-5, "0")]
    public void Fan_Percent_ClampsAndRounds(double percent, string expected)
    {
        var w = Single(Cmd(DeviceType.Fan, DeviceCommandValue.Number("fan.percent", percent)));
        w.AttributeId.Should().Be(0x0002u);
        w.ValueJson.Should().Be(expected);
    }

    [Fact]
    public void Fan_PercentAndMode_FanOutToSeparateAttributes()
    {
        var writes = MatterCommandTranslator.Translate(Cmd(DeviceType.Fan,
            DeviceCommandValue.Enum("fan.fanMode", FanModeTokens.High),
            DeviceCommandValue.Number("fan.percent", 80)));

        writes.Should().HaveCount(2);
        writes.Should().Contain(w => w.AttributeId == 0x0000u && w.ValueJson == "3");
        writes.Should().Contain(w => w.AttributeId == 0x0002u && w.ValueJson == "80");
    }

    [Fact]
    public void Sensor_HasNoControllableCapability_ProducesNoWrites()
    {
        MatterCommandTranslator.Translate(
            Cmd(DeviceType.Sensor, DeviceCommandValue.Number("sensor.temperature", 20)))
            .Should().BeEmpty();
    }

    [Fact]
    public void Translate_NullCommand_Throws()
    {
        var act = () => MatterCommandTranslator.Translate(null!);
        act.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void Light_Brightness_Zero_EmitsOnOffFalse_NotLevelWrite()
    {
        var writes = MatterCommandTranslator.Translate(
            Cmd(DeviceType.Light, DeviceCommandValue.Number("light.brightness", 0)));
        writes.Should().ContainSingle();
        writes[0].ClusterId.Should().Be(MatterClusterMapper.ClusterOnOff);
        writes[0].ValueJson.Should().Be("false");
    }

    [Fact]
    public void Light_Brightness_OnePct_EmitsLevelAtLeastOne()
    {
        var writes = MatterCommandTranslator.Translate(
            Cmd(DeviceType.Light, DeviceCommandValue.Number("light.brightness", 0.4)));
        writes.Should().ContainSingle();
        writes[0].ClusterId.Should().Be(MatterClusterMapper.ClusterLevelControl);
        int.Parse(writes[0].ValueJson).Should().BeGreaterThanOrEqualTo(1, "level floor ≥1 must apply");
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(50, 127)]
    [InlineData(100, 254)]
    [InlineData(150, 254)]
    public void PercentToZclLevel_Clamps(double percent, int expected)
        => MatterCommandTranslator.PercentToZclLevel(percent).Should().Be(expected);

    [Theory]
    [InlineData(4000, 250)]
    [InlineData(2700, 370)]
    [InlineData(6500, 154)]
    public void KelvinToMireds_Converts(double kelvin, int expected)
        => MatterCommandTranslator.KelvinToMireds(kelvin).Should().Be(expected);

    [Theory]
    [InlineData(0, 0)]
    [InlineData(50, 50)]
    [InlineData(100, 100)]
    [InlineData(150, 100)]
    [InlineData(-1, 0)]
    public void PercentToFanPercent_IsIdentity_Clamped(double percent, int expected)
        => MatterCommandTranslator.PercentToFanPercent(percent).Should().Be(expected);

    [Theory]
    [InlineData(22.0, 2200)]
    [InlineData(19.5, 1950)]
    [InlineData(0, 0)]
    public void CelsiusToCentiDegrees_Converts(double celsius, int expected)
        => MatterCommandTranslator.CelsiusToCentiDegrees(celsius).Should().Be(expected);

    [Fact]
    public void PercentLevel_RoundTrips_Through_State_And_Command()
    {
        var level = MatterCommandTranslator.PercentToZclLevel(100);
        MatterStateTranslator.ZclLevelToPercent(level).Should().Be(100);
    }

    [Fact]
    public void KelvinMireds_RoundTrips_AtCommonPoint()
    {
        var mireds = MatterCommandTranslator.KelvinToMireds(4000);
        MatterStateTranslator.MiredsToKelvin(mireds).Should().Be(4000);
    }

    [Theory]
    [InlineData("forward", "0")]
    [InlineData("reverse", "1")]
    public void Fan_Direction_WritesAirflowDirection(string token, string expected)
    {
        var w = Single(Cmd(DeviceType.Fan, DeviceCommandValue.Enum("fan.direction", token)));
        w.ClusterId.Should().Be(MatterClusterMapper.ClusterFanControl);
        w.AttributeId.Should().Be(0x000Bu);
        w.ValueJson.Should().Be(expected);
    }

    [Fact]
    public void Cover_TiltPercent_WritesInvertedTilt100ths()
    {
        var w = Single(Cmd(DeviceType.Cover, DeviceCommandValue.Number("cover.tiltPercent", 25)));
        w.ClusterId.Should().Be(MatterClusterMapper.ClusterWindowCovering);
        w.AttributeId.Should().Be(0x000Cu);
        w.ValueJson.Should().Be("7500");
    }

    [Theory]
    [InlineData(0, "10000")]
    [InlineData(100, "0")]
    [InlineData(150, "0")]
    [InlineData(-5, "10000")]
    public void Cover_TiltPercent_ClampsToClusterRange(double pct, string expected)
    {
        var w = Single(Cmd(DeviceType.Cover, DeviceCommandValue.Number("cover.tiltPercent", pct)));
        w.AttributeId.Should().Be(0x000Cu);
        w.ValueJson.Should().Be(expected);
    }

    [Fact]
    public void Cover_PositionAndTilt_FanOutToSeparateAttributes()
    {
        var writes = MatterCommandTranslator.Translate(Cmd(DeviceType.Cover,
            DeviceCommandValue.Number("cover.position", 100),
            DeviceCommandValue.Number("cover.tiltPercent", 30)));
        writes.Should().HaveCount(2);
        writes.Should().Contain(w => w.AttributeId == 0x000Bu && w.ValueJson == "0");
        writes.Should().Contain(w => w.AttributeId == 0x000Cu && w.ValueJson == "7000");
    }

    [Fact]
    public void Valve_IsOpen_True_WritesTargetStateOpen()
    {
        var w = Single(Cmd(DeviceType.Valve, DeviceCommandValue.Toggle("valve.isOpen", true)));
        w.ClusterId.Should().Be(MatterClusterMapper.ClusterValveConfigurationAndControl);
        w.AttributeId.Should().Be(0x0001u);
        w.ValueJson.Should().Be("1");
    }

    [Fact]
    public void Valve_IsOpen_False_WritesTargetStateClosed()
    {
        var w = Single(Cmd(DeviceType.Valve, DeviceCommandValue.Toggle("valve.isOpen", false)));
        w.ClusterId.Should().Be(MatterClusterMapper.ClusterValveConfigurationAndControl);
        w.AttributeId.Should().Be(0x0001u);
        w.ValueJson.Should().Be("0");
    }

    private const uint ThermostatUi = MatterClusterMapper.ClusterThermostatUserInterfaceConfiguration;

    private static IReadOnlyDictionary<uint, string> UiSnapshot(string attrs)
        => new Dictionary<uint, string> { [ThermostatUi] = attrs };

    [Fact]
    public void Climate_ChildLockUnlocked_WritesNoLockout()
    {
        var w = Single(Cmd(DeviceType.Climate, DeviceCommandValue.Enum("climate.childLock", ChildLockTokens.Unlocked)));
        w.ClusterId.Should().Be(ThermostatUi);
        w.AttributeId.Should().Be(0x0001u);
        w.ValueJson.Should().Be("0");
    }

    [Fact]
    public void Climate_ChildLockUnlocked_IgnoresHeldLevel()
    {
        var writes = MatterCommandTranslator.Translate(
            Cmd(DeviceType.Climate, DeviceCommandValue.Enum("climate.childLock", ChildLockTokens.Unlocked)),
            UiSnapshot("""{"1": 3}"""));
        writes.Should().ContainSingle().Which.ValueJson.Should().Be("0");
    }

    [Theory]
    [InlineData(null, "1")]
    [InlineData("""{"0": 0}""", "1")]
    [InlineData("""{"1": 0}""", "1")]
    [InlineData("""{"1": 1}""", "1")]
    [InlineData("""{"1": 3}""", "3")]
    [InlineData("""{"1": 5}""", "5")]
    public void Climate_ChildLockLocked_KeepsTheHeldLevelElseOne(string? snapshotAttrs, string expected)
    {
        var writes = MatterCommandTranslator.Translate(
            Cmd(DeviceType.Climate, DeviceCommandValue.Enum("climate.childLock", ChildLockTokens.Locked)),
            snapshotAttrs is null ? null : UiSnapshot(snapshotAttrs));
        var w = writes.Should().ContainSingle().Subject;
        w.ClusterId.Should().Be(ThermostatUi);
        w.AttributeId.Should().Be(0x0001u);
        w.ValueJson.Should().Be(expected);
    }

    [Fact]
    public void Climate_ChildLockLocked_ConsultsTheUiCluster()
    {
        var consulted = MatterCommandTranslator.ClustersConsultedBy(
            Cmd(DeviceType.Climate, DeviceCommandValue.Enum("climate.childLock", ChildLockTokens.Locked)),
            new Dictionary<uint, string>());
        consulted.Should().Contain(ThermostatUi, "the level to keep lives there and a cold replica must read it");
    }

    private static IReadOnlyDictionary<uint, string> ThermostatSnapshot(string featureMap, string? systemMode = null)
    {
        var attrs = $"{{\"65532\":{featureMap}" + (systemMode is not null ? $",\"28\":{systemMode}" : "") + "}";
        return new Dictionary<uint, string> { [MatterClusterMapper.ClusterThermostat] = attrs };
    }

    [Fact]
    public void Climate_TargetTemp_HeatOnlyFeatureMap_WritesToHeatingSetpoint()
    {
        var w = MatterCommandTranslator.Translate(
            Cmd(DeviceType.Climate, DeviceCommandValue.Number("climate.targetTemperature", 21.0)),
            ThermostatSnapshot("1")).Should().ContainSingle().Subject;
        w.AttributeId.Should().Be(0x0012u, "HEAT-only device → OccupiedHeatingSetpoint");
        w.ValueJson.Should().Be("2100");
    }

    [Fact]
    public void Climate_TargetTemp_CoolOnlyFeatureMap_WritesToCoolingSetpoint()
    {
        var w = MatterCommandTranslator.Translate(
            Cmd(DeviceType.Climate, DeviceCommandValue.Number("climate.targetTemperature", 24.0)),
            ThermostatSnapshot("2")).Should().ContainSingle().Subject;
        w.AttributeId.Should().Be(0x0011u, "COOL-only device → OccupiedCoolingSetpoint");
        w.ValueJson.Should().Be("2400");
    }

    [Fact]
    public void Climate_TargetTemp_DualFeatureMap_SystemModeCool_WritesToCoolingSetpoint()
    {
        var w = MatterCommandTranslator.Translate(
            Cmd(DeviceType.Climate, DeviceCommandValue.Number("climate.targetTemperature", 23.0)),
            ThermostatSnapshot("3", "3")).Should().ContainSingle().Subject;
        w.AttributeId.Should().Be(0x0011u, "dual device in cool mode → OccupiedCoolingSetpoint");
    }

    [Fact]
    public void Climate_TargetTemp_DualFeatureMap_SystemModeHeat_WritesToHeatingSetpoint()
    {
        var w = MatterCommandTranslator.Translate(
            Cmd(DeviceType.Climate, DeviceCommandValue.Number("climate.targetTemperature", 20.0)),
            ThermostatSnapshot("3", "4")).Should().ContainSingle().Subject;
        w.AttributeId.Should().Be(0x0012u, "dual device in heat mode → OccupiedHeatingSetpoint");
    }

    [Fact]
    public void Climate_TargetTemp_NoSnapshot_UsesHeatingSetpoint()
    {
        var w = Single(Cmd(DeviceType.Climate, DeviceCommandValue.Number("climate.targetTemperature", 21.5)));
        w.AttributeId.Should().Be(0x0012u, "no-snapshot fallback must keep routing to heating setpoint");
    }

    [Fact]
    public void Climate_TargetTemp_DualFeatureMap_SystemMode_Precooling_WritesToCoolingSetpoint()
    {
        var w = MatterCommandTranslator.Translate(
            Cmd(DeviceType.Climate, DeviceCommandValue.Number("climate.targetTemperature", 20.0)),
            ThermostatSnapshot("3", "6")).Should().ContainSingle().Subject;
        w.AttributeId.Should().Be(0x0011u,
            "SystemMode=6 (Precooling) on dual-mode device must route to OccupiedCoolingSetpoint (0x0011), " +
            "not the heating setpoint — Precooling is a cooling-preparatory mode");
    }

    [Fact]
    public void Climate_TargetTemp_DualFeatureMap_SystemMode_EmergencyHeat_WritesToHeatingSetpoint()
    {
        var w = MatterCommandTranslator.Translate(
            Cmd(DeviceType.Climate, DeviceCommandValue.Number("climate.targetTemperature", 25.0)),
            ThermostatSnapshot("3", "5")).Should().ContainSingle().Subject;
        w.AttributeId.Should().Be(0x0012u,
            "SystemMode=5 (EmergencyHeat) on dual-mode device must route to OccupiedHeatingSetpoint (0x0012)");
        w.ValueJson.Should().Be("2500", "25°C = 2500 centi-degrees");
    }

    [Fact]
    public void Light_Color_HueSaturationModel_WritesCurrentHueAndCurrentSaturation()
    {
        var color = new ColorValue(0, 0, 128, ColorModel.HueSaturation, Hue: 180.0, Saturation: 50.0);
        var writes = MatterCommandTranslator.Translate(
            Cmd(DeviceType.Light, DeviceCommandValue.Color("light.color", color)));

        writes.Should().HaveCount(2, "HS color produces two writes: one for Hue, one for Saturation");
        writes.Should().Contain(w => w.ClusterId == MatterClusterMapper.ClusterColorControl && w.AttributeId == 0x0000u,
            "CurrentHue is attribute 0x0000 in the ColorControl cluster");
        writes.Should().Contain(w => w.ClusterId == MatterClusterMapper.ClusterColorControl && w.AttributeId == 0x0001u,
            "CurrentSaturation is attribute 0x0001 in the ColorControl cluster");
        var hueWrite = writes.Single(w => w.AttributeId == 0x0000u);
        var satWrite = writes.Single(w => w.AttributeId == 0x0001u);
        int.Parse(hueWrite.ValueJson).Should().Be(127, "Hue 180° maps to ZCL 127");
        int.Parse(satWrite.ValueJson).Should().Be(127, "Saturation 50% maps to ZCL 127");
    }

    [Fact]
    public void Light_Color_XyModel_StillWritesCurrentXAndCurrentY()
    {
        var writes = MatterCommandTranslator.Translate(
            Cmd(DeviceType.Light, DeviceCommandValue.Color("light.color", new ColorValue(255, 0, 0))));
        writes.Should().HaveCount(2);
        writes.Should().Contain(w => w.ClusterId == MatterClusterMapper.ClusterColorControl && w.AttributeId == 0x0003u);
        writes.Should().Contain(w => w.ClusterId == MatterClusterMapper.ClusterColorControl && w.AttributeId == 0x0004u);
    }

    private const int XyOnlyFeatureMap = 0x18;
    private const int HueSaturationOnlyFeatureMap = 0x11;

    private static Dictionary<uint, string> ColourSnapshot(int featureMap) => new()
    {
        [MatterClusterMapper.ClusterColorControl] = $$"""{"65532": {{featureMap}}}""",
    };

    private static Dictionary<uint, int> ColourAttributes(ColorValue color, IReadOnlyDictionary<uint, string>? snapshot) =>
        MatterCommandTranslator.Translate(Cmd(DeviceType.Light, DeviceCommandValue.Color("light.color", color)), snapshot)
            .ToDictionary(w => w.AttributeId, w => int.Parse(w.ValueJson, CultureInfo.InvariantCulture));

    [Theory]
    [InlineData(0.0, 0.64, 0.33)]
    [InlineData(120.0, 0.30, 0.60)]
    [InlineData(240.0, 0.15, 0.06)]
    public void Light_HueSaturationColor_ToAnXyOnlyLight_IsWrittenAsTheChromaticityOfThatHue(double hue, double x, double y)
    {
        var color = new ColorValue(0, 0, 0, ColorModel.HueSaturation, Hue: hue, Saturation: 100.0);

        var writes = ColourAttributes(color, ColourSnapshot(XyOnlyFeatureMap));

        writes.Keys.Should().BeEquivalentTo([0x0003u, 0x0004u]);
        (writes[0x0003] / 65535.0).Should().BeApproximately(x, 0.002);
        (writes[0x0004] / 65535.0).Should().BeApproximately(y, 0.002);
    }

    [Fact]
    public void Light_HueSaturationColor_ToAnXyOnlyLight_FollowsTheHueNotTheRgbOrXyCarriedBesideIt()
    {
        var color = new ColorValue(255, 0, 0, ColorModel.HueSaturation, Hue: 240.0, Saturation: 100.0, X: 0.64, Y: 0.33);

        var writes = ColourAttributes(color, ColourSnapshot(XyOnlyFeatureMap));

        (writes[0x0003] / 65535.0).Should().BeApproximately(0.15, 0.002);
        (writes[0x0004] / 65535.0).Should().BeApproximately(0.06, 0.002);
    }

    [Theory]
    [InlineData((byte)255, (byte)0, (byte)0, 0, 254)]
    [InlineData((byte)0, (byte)255, (byte)0, 85, 254)]
    [InlineData((byte)0, (byte)0, (byte)255, 169, 254)]
    [InlineData((byte)255, (byte)0, (byte)255, 212, 254)]
    [InlineData((byte)255, (byte)128, (byte)128, 0, 127)]
    [InlineData((byte)255, (byte)255, (byte)255, 0, 0)]
    public void Light_RgbColor_ToAHueSaturationOnlyLight_IsWrittenAsHueAndSaturation(
        byte red, byte green, byte blue, int hue, int saturation)
    {
        var writes = ColourAttributes(new ColorValue(red, green, blue), ColourSnapshot(HueSaturationOnlyFeatureMap));

        writes.Should().BeEquivalentTo(new Dictionary<uint, int> { [0x0000] = hue, [0x0001] = saturation });
    }

    [Theory]
    [InlineData((byte)0, (byte)0, (byte)0)]
    [InlineData((byte)255, (byte)0, (byte)0)]
    public void Light_XyColor_ToAHueSaturationOnlyLight_FollowsTheXy(byte red, byte green, byte blue)
    {
        var color = new ColorValue(red, green, blue, ColorModel.Xy, X: 0.15, Y: 0.06);

        var writes = ColourAttributes(color, ColourSnapshot(HueSaturationOnlyFeatureMap));

        writes.Keys.Should().BeEquivalentTo([0x0000u, 0x0001u]);
        writes[0x0000].Should().BeCloseTo(169, 2);
        writes[0x0001].Should().BeCloseTo(254, 2);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("{}")]
    [InlineData("""{"65532": 25}""")]
    [InlineData("""{"65532": 16}""")]
    public void Light_Color_WithBothModelsOrNoneKnown_KeepsTheModelOfTheCommand(string? colorControlJson)
    {
        var snapshot = colorControlJson is null
            ? null
            : new Dictionary<uint, string> { [MatterClusterMapper.ClusterColorControl] = colorControlJson };

        ColourAttributes(new ColorValue(0, 0, 0, ColorModel.HueSaturation, Hue: 180.0, Saturation: 50.0), snapshot)
            .Keys.Should().BeEquivalentTo([0x0000u, 0x0001u]);
        ColourAttributes(new ColorValue(255, 0, 0), snapshot)
            .Keys.Should().BeEquivalentTo([0x0003u, 0x0004u]);
    }

    private const uint Av = MatterClusterMapper.ClusterCameraAvStreamManagement;
    private const uint Ptz = MatterClusterMapper.ClusterCameraAvSettingsUserLevelManagement;
    private const uint Chime = MatterClusterMapper.ClusterChime;

    private static DeviceCommandValue OpenEnum(string key, string token)
        => DeviceCommandValue.Enum(key, token) with { Kind = CapabilityKind.OpenEnum };

    private static IReadOnlyList<MatterCommandTranslator.ClusterWrite> CameraWrites(
        DeviceCommandValue[] values, params (uint cluster, string json)[] snapshot)
        => MatterCommandTranslator.Translate(
            Cmd(DeviceType.Camera, values),
            snapshot.ToDictionary(e => e.cluster, e => e.json));

    [Fact]
    public void Camera_NightVision_WritesTheTriStateOrdinal()
    {
        var w = CameraWrites([DeviceCommandValue.Enum("camera.nightVision", TriStateAutoTokens.Auto)])
            .Should().ContainSingle().Subject;

        w.ClusterId.Should().Be(Av);
        w.AttributeId.Should().Be(22u);
        w.ValueJson.Should().Be("2");
    }

    [Fact]
    public void Camera_LivestreamPrivacy_WritesTheSoftPrivacyAttribute()
    {
        var w = CameraWrites([DeviceCommandValue.Toggle("camera.livestreamPrivacy", true)])
            .Should().ContainSingle().Subject;

        w.ClusterId.Should().Be(Av);
        w.AttributeId.Should().Be(20u);
        w.ValueJson.Should().Be("true");
    }

    [Fact]
    public void Camera_LivestreamPrivacy_Off_WritesFalse()
    {
        var w = CameraWrites([DeviceCommandValue.Toggle("camera.livestreamPrivacy", false)])
            .Should().ContainSingle().Subject;

        w.ValueJson.Should().Be("false");
    }

    [Theory]
    [InlineData(TriStateAutoTokens.Off, "0")]
    [InlineData(TriStateAutoTokens.On, "1")]
    [InlineData(TriStateAutoTokens.Auto, "2")]
    public void Camera_NightVision_CarriesEveryTriState(string token, string expected)
    {
        var w = CameraWrites([DeviceCommandValue.Enum("camera.nightVision", token)])
            .Should().ContainSingle().Subject;

        w.ValueJson.Should().Be(expected);
    }

    [Fact]
    public void Camera_MicrophoneVolume_IsScaledToTheDeviceCeiling()
    {
        var w = CameraWrites(
            [DeviceCommandValue.Number("camera.microphoneVolume", 25)],
            (Av, """{"31": 40}""")).Should().ContainSingle().Subject;

        w.ClusterId.Should().Be(Av);
        w.AttributeId.Should().Be(30u);
        w.ValueJson.Should().Be("10", "25 % of a ceiling of 40");
    }

    [Fact]
    public void Camera_SpeakerVolume_IsScaledToItsOwnCeiling()
    {
        var w = CameraWrites(
            [DeviceCommandValue.Number("camera.speakerVolume", 25)],
            (Av, """{"31": 40, "27": 20}""")).Should().ContainSingle().Subject;

        w.ClusterId.Should().Be(Av);
        w.AttributeId.Should().Be(26u);
        w.ValueJson.Should().Be("5", "25 % of a ceiling of 20");
    }

    [Theory]
    [InlineData(0, "5")]
    [InlineData(100, "10")]
    [InlineData(60, "8")]
    public void Camera_Volume_IsPlacedBetweenTheDeviceFloorAndCeiling(double percent, string expected)
    {
        var w = CameraWrites(
            [DeviceCommandValue.Number("camera.microphoneVolume", percent)],
            (Av, """{"31": 10, "32": 5}""")).Should().ContainSingle().Subject;

        w.ValueJson.Should().Be(expected);
    }

    [Fact]
    public void Camera_VolumeOutsideTheCanonicalRange_StaysWithinTheDeviceRange()
    {
        var w = CameraWrites(
            [DeviceCommandValue.Number("camera.microphoneVolume", 250)],
            (Av, """{"31": 40}""")).Should().ContainSingle().Subject;

        w.ValueJson.Should().Be("40", "the device level can never exceed the ceiling it published");
    }

    [Fact]
    public void Camera_TheRemainingAvSettings_AreWritten()
    {
        var writes = CameraWrites(
        [
            DeviceCommandValue.Toggle("camera.recording", true),
            DeviceCommandValue.Toggle("camera.snapshotRecording", false),
            DeviceCommandValue.Enum("camera.nightVisionIllumination", TriStateAutoTokens.On),
            DeviceCommandValue.Toggle("camera.hdrMode", true),
            DeviceCommandValue.Toggle("camera.imageFlipHorizontal", true),
            DeviceCommandValue.Toggle("camera.imageFlipVertical", false),
            DeviceCommandValue.Number("camera.imageRotation", 180),
            DeviceCommandValue.Toggle("camera.microphoneAgc", true),
            DeviceCommandValue.Toggle("camera.statusLight", false),
        ]);

        writes.Should().NotBeEmpty().And.OnlyContain(w => w.ClusterId == Av);
        Value(writes, 37u).Should().Be("true");
        Value(writes, 38u).Should().Be("false");
        Value(writes, 23u).Should().Be("1");
        Value(writes, 13u).Should().Be("true");
        Value(writes, 35u).Should().Be("true");
        Value(writes, 36u).Should().Be("false");
        Value(writes, 34u).Should().Be("180");
        Value(writes, 33u).Should().Be("true");
        Value(writes, 39u).Should().Be("false");
    }

    [Fact]
    public void Camera_ChimeAndZoneSettings_AreWrittenOnTheirOwnClusters()
    {
        var writes = CameraWrites(
        [
            DeviceCommandValue.Toggle("camera.chimeEnabled", true),
            DeviceCommandValue.Number("camera.motionSensitivity", 3),
        ]);

        writes.Should().Contain(w => w.ClusterId == MatterClusterMapper.ClusterChime && w.ValueJson == "true");
        writes.Should().Contain(w => w.ClusterId == MatterClusterMapper.ClusterZoneManagement && w.ValueJson == "3");
    }

    private static string Value(IReadOnlyList<MatterCommandTranslator.ClusterWrite> writes, uint attributeId)
        => writes.Single(w => w.AttributeId == attributeId).ValueJson;

    [Fact]
    public void Camera_Pan_BecomesTheSyntheticMptzWrite()
    {
        var w = CameraWrites([DeviceCommandValue.Number("camera.pan", -30)])
            .Should().ContainSingle().Subject;

        w.ClusterId.Should().Be(Ptz);
        w.AttributeId.Should().Be(0u);
        Mptz(w).Should().Equal(new Dictionary<string, int> { ["0"] = -30 },
            "only the axis that was commanded travels");
    }

    [Fact]
    public void Camera_PanTiltAndZoom_CollapseIntoOneMovement()
    {
        var w = CameraWrites(
            [
                DeviceCommandValue.Number("camera.pan", 10),
                DeviceCommandValue.Number("camera.tilt", -5),
                DeviceCommandValue.Number("camera.zoom", 50),
            ],
            (Ptz, """{"4": 81}""")).Should().ContainSingle().Subject;

        Mptz(w).Should().Equal(new Dictionary<string, int> { ["0"] = 10, ["1"] = -5, ["2"] = 41 },
            "50 % of the 1..81 step range is 41");
    }

    [Fact]
    public void Camera_Zoom_WithoutTheDeviceCeiling_LeavesTheOtherAxesAlone()
    {
        var w = CameraWrites(
        [
            DeviceCommandValue.Number("camera.pan", 10),
            DeviceCommandValue.Number("camera.zoom", 50),
        ]).Should().ContainSingle().Subject;

        Mptz(w).Should().Equal(new Dictionary<string, int> { ["0"] = 10 },
            "a percent cannot become a step without the node's ZoomMax");
    }

    [Fact]
    public void Camera_Zoom_WithASingleStepRange_IsNotSent()
    {
        CameraWrites([DeviceCommandValue.Number("camera.zoom", 50)], (Ptz, """{"4": 1}"""))
            .Should().BeEmpty("a range of one step spans nothing to place a percentage on");
    }

    [Fact]
    public void Camera_Zoom_OutsideTheCanonicalRange_StaysWithinTheDeviceRange()
    {
        var w = CameraWrites([DeviceCommandValue.Number("camera.zoom", 250)], (Ptz, """{"4": 81}"""))
            .Should().ContainSingle().Subject;

        Mptz(w)["2"].Should().Be(81);
    }

    [Fact]
    public void Camera_PtzPreset_ResolvesTheNameToTheDevicesOwnId()
    {
        var w = CameraWrites(
                [OpenEnum("camera.ptzPreset", "Garden")],
                (Ptz, """{"2": [{"0": 1, "1": "Door"}, {"0": 4, "1": "Garden"}]}"""))
            .Should().ContainSingle().Subject;

        w.ClusterId.Should().Be(Ptz);
        w.AttributeId.Should().Be(2u);
        w.ValueJson.Should().Be("4");
    }

    [Fact]
    public void Camera_PtzPreset_ArrivingAsAClosedEnum_StillResolves()
    {
        CameraWrites(
                [DeviceCommandValue.Enum("camera.ptzPreset", "Door")],
                (Ptz, """{"2": [{"0": 1, "1": "Door"}]}"""))
            .Should().ContainSingle().Subject.ValueJson.Should().Be("1");
    }

    [Fact]
    public void Camera_PtzPreset_TheDeviceDoesNotOffer_SendsNothing()
    {
        CameraWrites(
                [OpenEnum("camera.ptzPreset", "Nowhere")],
                (Ptz, """{"2": [{"0": 1, "1": "Door"}]}"""))
            .Should().BeEmpty();
    }

    [Fact]
    public void Camera_PtzPreset_WithoutTheDevicesList_SendsNothing()
    {
        CameraWrites([OpenEnum("camera.ptzPreset", "Door")]).Should().BeEmpty();
    }

    [Fact]
    public void Camera_ChimeSound_ResolvesTheNameToTheInstalledId()
    {
        var w = CameraWrites(
                [OpenEnum("camera.chimeSound", "Westminster")],
                (Chime, """{"0": [{"0": 0, "1": "Ding"}, {"0": 3, "1": "Westminster"}]}"""))
            .Should().ContainSingle().Subject;

        w.ClusterId.Should().Be(Chime);
        w.AttributeId.Should().Be(1u);
        w.ValueJson.Should().Be("3");
    }

    [Fact]
    public void Camera_ChimeSound_TheDeviceHasNotInstalled_SendsNothing()
    {
        CameraWrites(
                [OpenEnum("camera.chimeSound", "Westminster")],
                (Chime, """{"0": [{"0": 0, "1": "Ding"}]}"""))
            .Should().BeEmpty();
    }

    [Fact]
    public void Camera_WithUnreadableSnapshotJson_SendsNothingRatherThanFailing()
    {
        CameraWrites([DeviceCommandValue.Number("camera.zoom", 50)], (Ptz, "{not json"))
            .Should().BeEmpty();
    }

    private static Dictionary<string, int> Mptz(MatterCommandTranslator.ClusterWrite write)
    {
        using var doc = System.Text.Json.JsonDocument.Parse(write.ValueJson);
        return doc.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetInt32());
    }

    [Theory]
    [InlineData(MatterClusterMapper.DeviceTypeColorTemperatureLight, true)]
    [InlineData(MatterClusterMapper.DeviceTypeExtendedColorLight, false)]
    [InlineData(0u, false)]
    [InlineData(MatterClusterMapper.DeviceTypeDimmableLight, false)]
    public void AColour_HasNowhereToGoOnlyOnAColourTemperatureLight_WhenTheLightOffersXy(uint deviceTypeId, bool refused)
    {
        var command = new DeviceCommand(DeviceType.Light,
            [new DeviceCommandValue("light.color", CapabilityKind.Color, ColorValue: new ColorValue(255, 0, 0))]);
        var snapshot = new Dictionary<uint, string>
        {
            [MatterClusterMapper.ClusterColorControl] = """{"65532": 24}""",
        };

        MatterCommandTranslator.ColorIsTemperatureOnly(command, snapshot, deviceTypeId).Should().Be(refused);
        MatterCommandTranslator.ClustersConsultedBy(command, snapshot, deviceTypeId: deviceTypeId)
            .Should().Contain(MatterClusterMapper.ClusterColorControl);
    }
}
