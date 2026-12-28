using AwesomeAssertions;
using Reeve.Contracts.Devices.Canonical;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterStateTranslatorTests
{
    private static readonly Guid Id = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private const string SourceId = "5:1";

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

    [Fact]
    public void OnOffOnly_ProjectsSwitch()
    {
        var d = Translate((MatterClusterMapper.ClusterOnOff, """{"0": true}"""));
        var sw = d.Should().BeOfType<SwitchDevice>().Subject;
        sw.Channels.Should().ContainSingle();
        sw.Channels[0].IsOn.Should().BeTrue();
    }

    [Fact]
    public void OnOffPlusLevel_ProjectsDimmableLight()
    {
        var d = Translate(
            (MatterClusterMapper.ClusterOnOff, """{"0": true}"""),
            (MatterClusterMapper.ClusterLevelControl, """{"0": 254}"""));
        var light = d.Should().BeOfType<LightDevice>().Subject;
        light.IsOn.Should().BeTrue();
        light.Brightness.Should().Be(100);
        light.Color.Should().BeNull();
        light.ColorTemperature.Should().BeNull();
    }

    [Fact]
    public void Thermostat_TakesPriorityOver_TemperatureSensor()
    {
        var d = Translate(
            (MatterClusterMapper.ClusterThermostat, """{"0": 2105, "18": 2200, "28": 4}"""),
            (MatterClusterMapper.ClusterTemperatureMeasurement, """{"0": 2105}"""));
        d.Should().BeOfType<ClimateDevice>();
    }

    [Fact]
    public void Light_Level_ConvertsZclToPercent()
    {
        var d = Translate(
            (MatterClusterMapper.ClusterOnOff, """{"0": true}"""),
            (MatterClusterMapper.ClusterLevelControl, """{"0": 127}"""));
        d.Should().BeOfType<LightDevice>().Which.Brightness.Should().Be(50);
    }

    [Fact]
    public void Light_CtMode_ConvertsMiredsToKelvin()
    {
        var d = Translate(
            (MatterClusterMapper.ClusterOnOff, """{"0": true}"""),
            (MatterClusterMapper.ClusterLevelControl, """{"0": 254}"""),
            (MatterClusterMapper.ClusterColorControl, """{"8": 2, "7": 250}"""));
        var light = d.Should().BeOfType<LightDevice>().Subject;
        light.ColorTemperature.Should().Be(4000);
        light.Color.Should().BeNull("CT-mode light reports colour temperature, not RGB");
    }

    [Fact]
    public void Light_XyMode_ProducesColor()
    {
        var d = Translate(
            (MatterClusterMapper.ClusterOnOff, """{"0": true}"""),
            (MatterClusterMapper.ClusterLevelControl, """{"0": 254}"""),
            (MatterClusterMapper.ClusterColorControl, """{"8": 1, "3": 41942, "4": 21626}"""));
        var light = d.Should().BeOfType<LightDevice>().Subject;
        light.Color.Should().NotBeNull();
        light.Color!.Model.Should().Be(ColorModel.Xy);
        light.Color.X.Should().BeApproximately(41942 / 65535.0, 1e-6);
        light.Color.Y.Should().BeApproximately(21626 / 65535.0, 1e-6);
    }

    [Fact]
    public void TemperatureSensor_ConvertsCentiDegreesToCelsius()
    {
        var d = Translate((MatterClusterMapper.ClusterTemperatureMeasurement, """{"0": 2105}"""));
        d.Should().BeOfType<SensorDevice>().Which.Temperature.Should().Be(21.05);
    }

    [Fact]
    public void HumiditySensor_ConvertsCentiPercentToPercent()
    {
        var d = Translate((MatterClusterMapper.ClusterRelativeHumidityMeasurement, """{"0": 5500}"""));
        d.Should().BeOfType<SensorDevice>().Which.Humidity.Should().Be(55);
    }

    [Fact]
    public void OccupancySensor_ReadsBit0_IntoOccupancyDetected()
    {
        var occupied = Translate((MatterClusterMapper.ClusterOccupancySensing, """{"0": 1}"""));
        var occSensor = occupied.Should().BeOfType<SensorDevice>().Subject;
        occSensor.OccupancyDetected.Should().BeTrue();
        occSensor.MotionDetected.Should().BeNull("OccupancySensing must not populate MotionDetected");

        var clear = Translate((MatterClusterMapper.ClusterOccupancySensing, """{"0": 0}"""));
        var clearSensor = clear.Should().BeOfType<SensorDevice>().Subject;
        clearSensor.OccupancyDetected.Should().BeFalse();
        clearSensor.MotionDetected.Should().BeNull();
    }

    [Fact]
    public void IlluminanceSensor_DecodesLogScaledMeasuredValueToLux()
    {
        var d = Translate((MatterClusterMapper.ClusterIlluminanceMeasurement, """{"0": 850}"""));
        d.Should().BeOfType<SensorDevice>().Which.Illuminance.Should().Be(1.2);
    }

    [Fact]
    public void IlluminanceSensor_DecodesKnownAnchor_100Lux()
    {
        var d = Translate((MatterClusterMapper.ClusterIlluminanceMeasurement, """{"0": 20001}"""));
        d.Should().BeOfType<SensorDevice>().Which.Illuminance.Should().Be(100.0);
    }

    [Fact]
    public void IlluminanceSensor_RawZero_IsBelowRange_ZeroLux()
    {
        var d = Translate((MatterClusterMapper.ClusterIlluminanceMeasurement, """{"0": 0}"""));
        d.Should().BeOfType<SensorDevice>().Which.Illuminance.Should().Be(0.0);
    }

    [Fact]
    public void IlluminanceSensor_NullMeasuredValue_IsUnknown()
    {
        var d = Translate((MatterClusterMapper.ClusterIlluminanceMeasurement, """{"0": null}"""));
        d.Should().BeOfType<SensorDevice>().Which.Illuminance.Should().BeNull();
    }

    [Fact]
    public void Climate_ConvertsTemperaturesAndSystemMode()
    {
        var d = Translate((MatterClusterMapper.ClusterThermostat, """{"0": 2105, "18": 2200, "28": 4}"""));
        var climate = d.Should().BeOfType<ClimateDevice>().Subject;
        climate.CurrentTemperature.Should().Be(21.05);
        climate.TargetTemperature.Should().Be(22.0);
        climate.Mode.Should().Be(ClimateModeTokens.Heat);
    }

    [Fact]
    public void Climate_SystemModeOff_MapsToSystemOffToken()
    {
        var d = Translate((MatterClusterMapper.ClusterThermostat, """{"28": 0}"""));
        d.Should().BeOfType<ClimateDevice>().Which.Mode.Should().Be(ClimateModeTokens.SystemOff);
    }

    [Fact]
    public void Climate_DualSetpoints_ConvertCentiDegreesToCelsius()
    {
        var d = Translate((MatterClusterMapper.ClusterThermostat, """{"0": 2105, "17": 2000, "18": 2400, "28": 1}"""));
        var climate = d.Should().BeOfType<ClimateDevice>().Subject;
        climate.HeatingSetpoint.Should().Be(24.0, "attr 0x0012 (\"18\") is OccupiedHeatingSetpoint");
        climate.CoolingSetpoint.Should().Be(20.0, "attr 0x0011 (\"17\") is OccupiedCoolingSetpoint");
        climate.TargetTemperature.Should().Be(24.0, "heating setpoint (0x0012) wins over cooling setpoint (0x0011)");
    }

    [Fact]
    public void Climate_SingleSetpoint_LeavesHeatingSetpointNull()
    {
        var d = Translate((MatterClusterMapper.ClusterThermostat, """{"0": 2105, "18": 2200, "28": 4}"""));
        var climate = d.Should().BeOfType<ClimateDevice>().Subject;
        climate.TargetTemperature.Should().Be(22.0, "heating (0x0012) is the primary target-temp axis");
        climate.HeatingSetpoint.Should().Be(22.0, "attr 0x0012 is present and maps to HeatingSetpoint");
        climate.CoolingSetpoint.Should().BeNull("attr 0x0011 (cooling) was not reported by this heat-only device");
    }

    [Fact]
    public void Cover_Position_PrefersLiftPercent100ths_InvertedToOpenAxis()
    {
        var d = Translate((MatterClusterMapper.ClusterWindowCovering, """{"14": 2500}"""));
        d.Should().BeOfType<CoverDevice>().Which.Position.Should().Be(75);
    }

    [Fact]
    public void Cover_Position_Prefers100thsOverLegacyPercentage_WhenBothPresent()
    {
        var d = Translate((MatterClusterMapper.ClusterWindowCovering, """{"8": 100, "14": 2500}"""));
        d.Should().BeOfType<CoverDevice>().Which.Position.Should().Be(75);
    }

    [Fact]
    public void Cover_Position_FallsBackToLegacyLiftPercentage_WhenNo100ths()
    {
        var open = Translate((MatterClusterMapper.ClusterWindowCovering, """{"8": 0}"""));
        open.Should().BeOfType<CoverDevice>().Which.Position.Should().Be(100);

        var closed = Translate((MatterClusterMapper.ClusterWindowCovering, """{"8": 100}"""));
        closed.Should().BeOfType<CoverDevice>().Which.Position.Should().Be(0);
    }

    [Fact]
    public void Cover_Position_AbsentLift_IsNullNotZero()
    {
        var d = Translate((MatterClusterMapper.ClusterWindowCovering, """{"0": 6}"""));
        d.Should().BeOfType<CoverDevice>().Which.Position.Should().BeNull();
    }

    [Fact]
    public void Lock_MapsLockStateEnumToToken()
    {
        Translate((MatterClusterMapper.ClusterDoorLock, """{"0": 1}"""))
            .Should().BeOfType<LockDevice>().Which.LockState.Should().Be(LockStateTokens.Locked);

        Translate((MatterClusterMapper.ClusterDoorLock, """{"0": 2}"""))
            .Should().BeOfType<LockDevice>().Which.LockState.Should().Be(LockStateTokens.Unlocked);
    }

    [Fact]
    public void Lock_NotFullyLocked_MapsToJammed()
    {
        Translate((MatterClusterMapper.ClusterDoorLock, """{"0": 0}"""))
            .Should().BeOfType<LockDevice>().Which.LockState.Should().Be(LockStateTokens.Jammed);
    }

    [Fact]
    public void Lock_MissingState_DefaultsToUnknown()
    {
        Translate((MatterClusterMapper.ClusterDoorLock, """{}"""))
            .Should().BeOfType<LockDevice>().Which.LockState.Should().Be(LockStateTokens.Unknown);
    }

    [Fact]
    public void Fan_MapsFanModeAndOnState()
    {
        var d = Translate((MatterClusterMapper.ClusterFanControl, """{"0": 2}"""));
        var fan = d.Should().BeOfType<FanDevice>().Subject;
        fan.IsOn.Should().BeTrue();
        fan.FanMode.Should().Be(FanModeTokens.Medium);
    }

    [Fact]
    public void Fan_ModeOff_IsNotOn_AndStoppedToken()
    {
        var d = Translate((MatterClusterMapper.ClusterFanControl, """{"0": 0}"""));
        var fan = d.Should().BeOfType<FanDevice>().Subject;
        fan.IsOn.Should().BeFalse();
        fan.FanMode.Should().Be(FanModeTokens.Stopped);
    }

    [Fact]
    public void Fan_ReportsPercent_FromPercentCurrent_Preferred()
    {
        var d = Translate((MatterClusterMapper.ClusterFanControl, """{"0": 2, "2": 80, "3": 75}"""));
        d.Should().BeOfType<FanDevice>().Which.Percent.Should().Be(75);
    }

    [Fact]
    public void Fan_ReportsPercent_FallsBackToPercentSetting_WhenNoCurrent()
    {
        var d = Translate((MatterClusterMapper.ClusterFanControl, """{"0": 2, "2": 40}"""));
        d.Should().BeOfType<FanDevice>().Which.Percent.Should().Be(40);
    }

    [Fact]
    public void Fan_NoPercentAttributes_LeavesPercentNull()
    {
        var d = Translate((MatterClusterMapper.ClusterFanControl, """{"0": 2}"""));
        d.Should().BeOfType<FanDevice>().Which.Percent.Should().BeNull();
    }

    [Fact]
    public void UnmappedCluster_OpaqueBlob_Suppressed_NotSurfacedAsProperty()
    {
        var d = Translate(
            (MatterClusterMapper.ClusterOnOff, """{"0": true}"""),
            (0x1234u, """{"5": 99}"""));
        d.Should().BeOfType<SwitchDevice>();
        (d!.UnmappedProperties ?? Array.Empty<CanonicalUnmappedProperty>())
            .Should().NotContain(p => p.Key.StartsWith("matter_cluster_", System.StringComparison.Ordinal),
                "opaque matter_cluster_* diagnostic blobs are suppressed on the state path");
    }

    [Fact]
    public void UnmappedCluster_PowerSourceBlob_OnSwitch_Suppressed()
    {
        var d = Translate(
            (MatterClusterMapper.ClusterOnOff, """{"0": true}"""),
            (MatterClusterMapper.ClusterPowerSource, """{"12": 180, "14": 0}"""));
        d.Should().BeOfType<SwitchDevice>();
        (d!.UnmappedProperties ?? Array.Empty<CanonicalUnmappedProperty>())
            .Should().NotContain(p => p.Key.StartsWith("matter_cluster_", System.StringComparison.Ordinal),
                "the opaque matter_cluster_0x002F PowerSource blob is suppressed on the state path");
    }

    [Fact]
    public void Light_WithPowerSource_SurfacesBatteryPercent()
    {
        var d = Translate(
            (MatterClusterMapper.ClusterOnOff, """{"0": true}"""),
            (MatterClusterMapper.ClusterLevelControl, """{"0": 254}"""),
            (MatterClusterMapper.ClusterColorControl, """{"8": 0, "0": 127, "1": 254}"""),
            (MatterClusterMapper.ClusterPowerSource, """{"12": 180, "14": 0}"""));

        var light = d.Should().BeOfType<LightDevice>().Subject;
        (light.UnmappedProperties ?? Array.Empty<CanonicalUnmappedProperty>())
            .Should().Contain(
                p => p.Key == MatterClusterMapper.BatteryPercentUnmappedKey
                  && p.ValueType == UnmappedPropertyValueType.Number
                  && p.CurrentValue == "90",
                "a battery-powered light reports its charge as a typed percentage, halved from the raw reading");
    }

    [Fact]
    public void Switch_WithPowerSource_SurfacesBatteryLow()
    {
        var d = Translate(
            (MatterClusterMapper.ClusterOnOff, """{"0": true}"""),
            (MatterClusterMapper.ClusterPowerSource, """{"12": 20, "14": 2}"""));

        var sw = d.Should().BeOfType<SwitchDevice>().Subject;
        (sw.UnmappedProperties ?? Array.Empty<CanonicalUnmappedProperty>())
            .Should().Contain(
                p => p.Key == MatterClusterMapper.BatteryLowUnmappedKey
                  && p.ValueType == UnmappedPropertyValueType.Boolean
                  && p.CurrentValue == "true",
                "a critical BatChargeLevel reaches a battery-slot-less shape as a typed battery-low flag");
    }

    [Fact]
    public void Light_WithoutPowerSource_SurfacesNoBatteryProperties()
    {
        var d = Translate(
            (MatterClusterMapper.ClusterOnOff, """{"0": true}"""),
            (MatterClusterMapper.ClusterLevelControl, """{"0": 254}"""));

        var light = d.Should().BeOfType<LightDevice>().Subject;
        (light.UnmappedProperties ?? Array.Empty<CanonicalUnmappedProperty>())
            .Should().NotContain(
                p => p.Key == MatterClusterMapper.BatteryPercentUnmappedKey
                  || p.Key == MatterClusterMapper.BatteryLowUnmappedKey,
                "a mains-powered light invents no battery reading");
    }

    [Fact]
    public void UnknownOnlyClusters_ReturnNull_ForRawFallback()
    {
        Translate((0x9999u, """{"0": 1}""")).Should().BeNull();
    }

    [Fact]
    public void Translate_StampsIdentityFields()
    {
        var d = Translate((MatterClusterMapper.ClusterOnOff, """{"0": false}"""));
        d!.Id.Should().Be(Id);
        d.SourceId.Should().Be(SourceId);
        d.FriendlyName.Should().Be("Test");
        d.Online.Should().BeTrue();
    }

    [Fact]
    public void MalformedAttributeJson_DoesNotThrow_TreatedAsMissing()
    {
        var d = MatterStateTranslator.Translate(
            Id, SourceId, "Test",
            new Dictionary<uint, string> { [MatterClusterMapper.ClusterOnOff] = "not json" },
            online: true, lastUpdateUtc: null);
        d.Should().BeOfType<SwitchDevice>().Which.Channels[0].IsOn.Should().BeFalse();
    }

    [Fact]
    public void ElectricalPower_ConvertsMilliWattsToWatts()
    {
        var d = Translate((MatterClusterMapper.ClusterElectricalPowerMeasurement, """{"8": 1500, "4": 230000, "5": 2500}"""));
        d.Should().BeOfType<SensorDevice>().Which.Power.Should().Be(1.5);
    }

    [Fact]
    public void ElectricalPower_ConvertsMilliVoltsToVolts()
    {
        var d = Translate((MatterClusterMapper.ClusterElectricalPowerMeasurement, """{"8": 1500, "4": 230000, "5": 2500}"""));
        d.Should().BeOfType<SensorDevice>().Which.Voltage.Should().Be(230.0);
    }

    [Fact]
    public void ElectricalPower_ConvertsMilliAmperesToAmperes()
    {
        var d = Translate((MatterClusterMapper.ClusterElectricalPowerMeasurement, """{"8": 1500, "4": 230000, "5": 2500}"""));
        d.Should().BeOfType<SensorDevice>().Which.Current.Should().Be(2.5);
    }

    [Fact]
    public void ElectricalPower_AllThreeFields_FullSnapshot()
    {
        var d = Translate((MatterClusterMapper.ClusterElectricalPowerMeasurement, """{"8": 1500, "4": 230000, "5": 2500}"""));
        var sensor = d.Should().BeOfType<SensorDevice>().Subject;
        sensor.Power.Should().Be(1.5, "1500 mW ÷ 1000 = 1.5 W");
        sensor.Voltage.Should().Be(230.0, "230000 mV ÷ 1000 = 230 V");
        sensor.Current.Should().Be(2.5, "2500 mA ÷ 1000 = 2.5 A");
    }

    [Fact]
    public void ElectricalPower_PartialSnapshot_OnlyActivePower_VoltageAndCurrentNull()
    {
        var d = Translate((MatterClusterMapper.ClusterElectricalPowerMeasurement, """{"8": 500}"""));
        var sensor = d.Should().BeOfType<SensorDevice>().Subject;
        sensor.Power.Should().Be(0.5, "500 mW ÷ 1000 = 0.5 W");
        sensor.Voltage.Should().BeNull("attr key '4' was not in the snapshot");
        sensor.Current.Should().BeNull("attr key '5' was not in the snapshot");
    }

    [Fact]
    public void ElectricalPower_EmptyAttributeSnapshot_AllFieldsNull()
    {
        var d = Translate((MatterClusterMapper.ClusterElectricalPowerMeasurement, """{}"""));
        var sensor = d.Should().BeOfType<SensorDevice>().Subject;
        sensor.Power.Should().BeNull();
        sensor.Voltage.Should().BeNull();
        sensor.Current.Should().BeNull();
    }

    [Fact]
    public void ElectricalPower_ZeroValues_ProduceZeroNotNull()
    {
        var d = Translate((MatterClusterMapper.ClusterElectricalPowerMeasurement, """{"8": 0, "4": 0, "5": 0}"""));
        var sensor = d.Should().BeOfType<SensorDevice>().Subject;
        sensor.Power.Should().Be(0.0);
        sensor.Voltage.Should().Be(0.0);
        sensor.Current.Should().Be(0.0);
    }

    [Fact]
    public void OccupancySensor_Bitmap_HighBitsIgnored_OnlyBit0Counts()
    {
        var d = Translate((MatterClusterMapper.ClusterOccupancySensing, """{"0": 7}"""));
        d.Should().BeOfType<SensorDevice>().Which.OccupancyDetected.Should().BeTrue(
            "bit 0 of 0x07 is 1 → occupied");
    }

    [Fact]
    public void OccupancySensor_MissingAttribute_OccupancyDetectedNull()
    {
        var d = Translate((MatterClusterMapper.ClusterOccupancySensing, """{}"""));
        d.Should().BeOfType<SensorDevice>().Which.OccupancyDetected.Should().BeNull(
            "missing attribute must stay null, not default to false");
    }

    [Fact]
    public void Co2_PpmUnit_PassThrough()
    {
        var d = Translate((MatterClusterMapper.ClusterCarbonDioxideConcentration, """{"0": 800, "8": 0}"""));
        d.Should().BeOfType<SensorDevice>().Which.Co2.Should().Be(800);
    }

    [Fact]
    public void Co2_PpbUnit_DividedBy1000()
    {
        var d = Translate((MatterClusterMapper.ClusterCarbonDioxideConcentration, """{"0": 800000, "8": 1}"""));
        d.Should().BeOfType<SensorDevice>().Which.Co2.Should().Be(800);
    }

    [Fact]
    public void Co2_PptUnit_DividedBy1e6()
    {
        var d = Translate((MatterClusterMapper.ClusterCarbonDioxideConcentration, """{"0": 800000000, "8": 2}"""));
        d.Should().BeOfType<SensorDevice>().Which.Co2.Should().Be(800);
    }

    [Fact]
    public void Co2_IncompatibleUnit_UgM3_YieldsNull()
    {
        var d = Translate((MatterClusterMapper.ClusterCarbonDioxideConcentration, """{"0": 5, "8": 4}"""));
        d.Should().BeOfType<SensorDevice>().Which.Co2.Should().BeNull(
            "a MASS unit (UG_M3) is incompatible with the CO2 ppm target — must return null");
    }

    [Fact]
    public void Co2_IncompatibleUnit_MgM3_YieldsNull()
    {
        var d = Translate((MatterClusterMapper.ClusterCarbonDioxideConcentration, """{"0": 0.001, "8": 3}"""));
        d.Should().BeOfType<SensorDevice>().Which.Co2.Should().BeNull(
            "a MASS unit (MG_M3) is incompatible with the CO2 ppm target — must return null");
    }

    [Fact]
    public void Co2_AbsentMeasurementUnit_FallsBackToPpmPassThrough()
    {
        var d = Translate((MatterClusterMapper.ClusterCarbonDioxideConcentration, """{"0": 800}"""));
        d.Should().BeOfType<SensorDevice>().Which.Co2.Should().Be(800,
            "absent MeasurementUnit defaults to PPM for CO2 — value must pass through unchanged");
    }

    [Fact]
    public void Co2_AbsentMeasuredValue_YieldsNullCo2()
    {
        var d = Translate((MatterClusterMapper.ClusterCarbonDioxideConcentration, """{"8": 0}"""));
        d.Should().BeOfType<SensorDevice>().Which.Co2.Should().BeNull(
            "absent MeasuredValue must stay null, not zero-fill");
    }

    [Fact]
    public void Pm25_UgM3Unit_PassThrough()
    {
        var d = Translate((MatterClusterMapper.ClusterPm25Concentration, """{"0": 12.5, "8": 4}"""));
        d.Should().BeOfType<SensorDevice>().Which.Pm25.Should().Be(12.5);
    }

    [Fact]
    public void Pm25_MgM3Unit_MultipliedBy1000()
    {
        var d = Translate((MatterClusterMapper.ClusterPm25Concentration, """{"0": 0.0125, "8": 3}"""));
        d.Should().BeOfType<SensorDevice>().Which.Pm25.Should().BeApproximately(12.5, 1e-9);
    }

    [Fact]
    public void Pm25_NgM3Unit_DividedBy1000()
    {
        var d = Translate((MatterClusterMapper.ClusterPm25Concentration, """{"0": 12500, "8": 5}"""));
        d.Should().BeOfType<SensorDevice>().Which.Pm25.Should().BeApproximately(12.5, 1e-9);
    }

    [Fact]
    public void Pm25_IncompatibleUnit_Ppm_YieldsNull()
    {
        var d = Translate((MatterClusterMapper.ClusterPm25Concentration, """{"0": 5, "8": 0}"""));
        d.Should().BeOfType<SensorDevice>().Which.Pm25.Should().BeNull(
            "a VOLUMETRIC unit (PPM) is incompatible with the PM2.5 µg/m³ target — must return null");
    }

    [Fact]
    public void Pm25_IncompatibleUnit_Ppb_YieldsNull()
    {
        var d = Translate((MatterClusterMapper.ClusterPm25Concentration, """{"0": 5000, "8": 1}"""));
        d.Should().BeOfType<SensorDevice>().Which.Pm25.Should().BeNull(
            "a VOLUMETRIC unit (PPB) is incompatible with the PM2.5 µg/m³ target — must return null");
    }

    [Fact]
    public void Pm25_AbsentMeasurementUnit_FallsBackToUgM3PassThrough()
    {
        var d = Translate((MatterClusterMapper.ClusterPm25Concentration, """{"0": 12.5}"""));
        d.Should().BeOfType<SensorDevice>().Which.Pm25.Should().Be(12.5,
            "absent MeasurementUnit defaults to UG_M3 for PM2.5 — value must pass through unchanged");
    }

    [Fact]
    public void Formaldehyde_UgM3Unit_PassThrough()
    {
        var d = Translate((MatterClusterMapper.ClusterFormaldehydeConcentration, """{"0": 25.0, "8": 4}"""));
        d.Should().BeOfType<SensorDevice>().Which.Formaldehyde.Should().Be(25.0);
    }

    [Fact]
    public void Formaldehyde_IncompatibleUnit_Ppm_YieldsNull()
    {
        var d = Translate((MatterClusterMapper.ClusterFormaldehydeConcentration, """{"0": 0.02, "8": 0}"""));
        d.Should().BeOfType<SensorDevice>().Which.Formaldehyde.Should().BeNull(
            "PPM is incompatible with Formaldehyde µg/m³ target");
    }

    [Fact]
    public void Formaldehyde_AbsentMeasurementUnit_FallsBackToUgM3()
    {
        var d = Translate((MatterClusterMapper.ClusterFormaldehydeConcentration, """{"0": 25.0}"""));
        d.Should().BeOfType<SensorDevice>().Which.Formaldehyde.Should().Be(25.0);
    }

    [Fact]
    public void Pm1_MgM3Unit_MultipliedBy1000()
    {
        var d = Translate((MatterClusterMapper.ClusterPm1Concentration, """{"0": 0.005, "8": 3}"""));
        d.Should().BeOfType<SensorDevice>().Which.Pm1.Should().BeApproximately(5.0, 1e-9);
    }

    [Fact]
    public void Pm1_IncompatibleUnit_Ppm_YieldsNull()
    {
        var d = Translate((MatterClusterMapper.ClusterPm1Concentration, """{"0": 1, "8": 0}"""));
        d.Should().BeOfType<SensorDevice>().Which.Pm1.Should().BeNull(
            "PPM is incompatible with PM1 µg/m³ target");
    }

    [Fact]
    public void Pm1_AbsentMeasurementUnit_FallsBackToUgM3()
    {
        var d = Translate((MatterClusterMapper.ClusterPm1Concentration, """{"0": 3.2}"""));
        d.Should().BeOfType<SensorDevice>().Which.Pm1.Should().Be(3.2);
    }

    [Fact]
    public void Pm10_NgM3Unit_DividedBy1000()
    {
        var d = Translate((MatterClusterMapper.ClusterPm10Concentration, """{"0": 30000, "8": 5}"""));
        d.Should().BeOfType<SensorDevice>().Which.Pm10.Should().BeApproximately(30.0, 1e-9);
    }

    [Fact]
    public void Pm10_IncompatibleUnit_Ppb_YieldsNull()
    {
        var d = Translate((MatterClusterMapper.ClusterPm10Concentration, """{"0": 30000, "8": 1}"""));
        d.Should().BeOfType<SensorDevice>().Which.Pm10.Should().BeNull(
            "PPB is incompatible with PM10 µg/m³ target");
    }

    [Fact]
    public void Pm10_AbsentMeasurementUnit_FallsBackToUgM3()
    {
        var d = Translate((MatterClusterMapper.ClusterPm10Concentration, """{"0": 30.0}"""));
        d.Should().BeOfType<SensorDevice>().Which.Pm10.Should().Be(30.0);
    }

    [Fact]
    public void Voc_UgM3Unit_PassThrough()
    {
        var d = Translate((MatterClusterMapper.ClusterTvocConcentration, """{"0": 150.0, "8": 4}"""));
        d.Should().BeOfType<SensorDevice>().Which.Voc.Should().Be(150.0);
    }

    [Fact]
    public void Voc_IncompatibleUnit_Ppm_YieldsNull()
    {
        var d = Translate((MatterClusterMapper.ClusterTvocConcentration, """{"0": 0.15, "8": 0}"""));
        d.Should().BeOfType<SensorDevice>().Which.Voc.Should().BeNull(
            "PPM is incompatible with VOC µg/m³ target");
    }

    [Fact]
    public void Voc_AbsentMeasurementUnit_FallsBackToUgM3()
    {
        var d = Translate((MatterClusterMapper.ClusterTvocConcentration, """{"0": 150.0}"""));
        d.Should().BeOfType<SensorDevice>().Which.Voc.Should().Be(150.0);
    }

    [Fact]
    public void SmokeCoAlarm_SmokeState_Critical_SmokeDetectedTrue()
    {
        var d = Translate((MatterClusterMapper.ClusterSmokeCoAlarm, """{"1": 2}"""));
        d.Should().BeOfType<SmokeCoDetectorDevice>().Which.SmokeDetected.Should().BeTrue(
            "Critical smoke state (=2) must set SmokeDetected=true");
    }

    [Fact]
    public void SmokeCoAlarm_SmokeState_Normal_SmokeDetectedFalse()
    {
        var d = Translate((MatterClusterMapper.ClusterSmokeCoAlarm, """{"1": 0}"""));
        d.Should().BeOfType<SmokeCoDetectorDevice>().Which.SmokeDetected.Should().BeFalse(
            "Normal smoke state (=0) must set SmokeDetected=false");
    }

    [Fact]
    public void SmokeCoAlarm_SmokeState_Warning_SmokeDetectedTrue_AlarmStateWarning()
    {
        var d = Translate((MatterClusterMapper.ClusterSmokeCoAlarm, """{"1": 1}"""));
        var dev = d.Should().BeOfType<SmokeCoDetectorDevice>().Subject;
        dev.SmokeDetected.Should().BeTrue("Warning (=1) is non-zero — SmokeDetected must be true");
        dev.AlarmState.Should().Be("warning", "AlarmState maps Warning=1 → 'warning' token");
    }

    [Fact]
    public void SmokeCoAlarm_CoState_Critical_CoDetectedTrue()
    {
        var d = Translate((MatterClusterMapper.ClusterSmokeCoAlarm, """{"2": 2}"""));
        d.Should().BeOfType<SmokeCoDetectorDevice>().Which.CoDetected.Should().BeTrue(
            "Critical CO state (=2) must set CoDetected=true");
    }

    [Fact]
    public void SmokeCoAlarm_Combined_SmokeOnly_Critical_AlarmStateCritical()
    {
        var d = Translate((MatterClusterMapper.ClusterSmokeCoAlarm, """{"1": 2, "2": 0}"""));
        var dev = d.Should().BeOfType<SmokeCoDetectorDevice>().Subject;
        dev.SmokeDetected.Should().BeTrue();
        dev.CoDetected.Should().BeFalse();
        dev.AlarmState.Should().Be("critical", "higher of SmokeState(2) and COState(0) is critical");
    }

    [Fact]
    public void SmokeCoAlarm_Combined_BothCritical_BothDetectedTrue_AlarmStateCritical()
    {
        var d = Translate((MatterClusterMapper.ClusterSmokeCoAlarm, """{"1": 2, "2": 2}"""));
        var dev = d.Should().BeOfType<SmokeCoDetectorDevice>().Subject;
        dev.SmokeDetected.Should().BeTrue();
        dev.CoDetected.Should().BeTrue();
        dev.AlarmState.Should().Be("critical");
    }

    [Fact]
    public void SmokeCoAlarm_Combined_SmokeWarning_CoNormal_AlarmStateWarning()
    {
        var d = Translate((MatterClusterMapper.ClusterSmokeCoAlarm, """{"1": 1, "2": 0}"""));
        var dev = d.Should().BeOfType<SmokeCoDetectorDevice>().Subject;
        dev.AlarmState.Should().Be("warning", "higher of Warning(1) and Normal(0) is warning");
        dev.SmokeDetected.Should().BeTrue("Warning (=1) is non-zero — SmokeDetected is true");
        dev.CoDetected.Should().BeFalse();
    }

    [Fact]
    public void SmokeCoAlarm_SmokeOnly_CoDetectedIsNull()
    {
        var d = Translate((MatterClusterMapper.ClusterSmokeCoAlarm, """{"1": 0}"""));
        d.Should().BeOfType<SmokeCoDetectorDevice>().Which.CoDetected.Should().BeNull(
            "COState attr absent ⇒ CoDetected should be null, not false");
    }

    [Fact]
    public void SmokeCoAlarm_CoOnly_SmokeDetectedIsNull()
    {
        var d = Translate((MatterClusterMapper.ClusterSmokeCoAlarm, """{"2": 0}"""));
        d.Should().BeOfType<SmokeCoDetectorDevice>().Which.SmokeDetected.Should().BeNull(
            "SmokeState attr absent ⇒ SmokeDetected should be null, not false");
    }

    [Fact]
    public void SmokeCoAlarm_DeviceMuted_True_MutedTrue()
    {
        var d = Translate((MatterClusterMapper.ClusterSmokeCoAlarm, """{"4": true}"""));
        d.Should().BeOfType<SmokeCoDetectorDevice>().Which.Muted.Should().BeTrue();
    }

    [Fact]
    public void SmokeCoAlarm_DeviceMuted_False_MutedFalse()
    {
        var d = Translate((MatterClusterMapper.ClusterSmokeCoAlarm, """{"4": false}"""));
        d.Should().BeOfType<SmokeCoDetectorDevice>().Which.Muted.Should().BeFalse();
    }

    [Fact]
    public void SmokeCoAlarm_EndOfServiceAlert_Expired_EndOfLifeTrue()
    {
        var d = Translate((MatterClusterMapper.ClusterSmokeCoAlarm, """{"7": 1}"""));
        d.Should().BeOfType<SmokeCoDetectorDevice>().Which.EndOfLife.Should().BeTrue(
            "EndOfServiceAlert=Expired(1) ⇒ EndOfLife=true");
    }

    [Fact]
    public void SmokeCoAlarm_EndOfServiceAlert_Normal_EndOfLifeFalse()
    {
        var d = Translate((MatterClusterMapper.ClusterSmokeCoAlarm, """{"7": 0}"""));
        d.Should().BeOfType<SmokeCoDetectorDevice>().Which.EndOfLife.Should().BeFalse(
            "EndOfServiceAlert=Normal(0) ⇒ EndOfLife=false");
    }

    [Fact]
    public void SmokeCoAlarm_HardwareFaultAlert_True_FaultDetectedTrue()
    {
        var d = Translate((MatterClusterMapper.ClusterSmokeCoAlarm, """{"6": true}"""));
        d.Should().BeOfType<SmokeCoDetectorDevice>().Which.FaultDetected.Should().BeTrue();
    }

    [Fact]
    public void SmokeCoAlarm_TestInProgress_True_TestModeTrue()
    {
        var d = Translate((MatterClusterMapper.ClusterSmokeCoAlarm, """{"5": true}"""));
        d.Should().BeOfType<SmokeCoDetectorDevice>().Which.TestMode.Should().BeTrue();
    }

    [Fact]
    public void SmokeCoAlarm_Sensitivity_High_Ordinal0()
    {
        var d = Translate((MatterClusterMapper.ClusterSmokeCoAlarm, """{"11": 0}"""));
        d.Should().BeOfType<SmokeCoDetectorDevice>().Which.Sensitivity.Should().Be("high",
            "SmokeSensitivityLevel ordinal 0 is assumed to be High per the ASSUMPTION in the impl");
    }

    [Fact]
    public void SmokeCoAlarm_Sensitivity_Standard_Ordinal1()
    {
        var d = Translate((MatterClusterMapper.ClusterSmokeCoAlarm, """{"11": 1}"""));
        d.Should().BeOfType<SmokeCoDetectorDevice>().Which.Sensitivity.Should().Be("standard");
    }

    [Fact]
    public void SmokeCoAlarm_Sensitivity_Low_Ordinal2()
    {
        var d = Translate((MatterClusterMapper.ClusterSmokeCoAlarm, """{"11": 2}"""));
        d.Should().BeOfType<SmokeCoDetectorDevice>().Which.Sensitivity.Should().Be("low",
            "SmokeSensitivityLevel ordinal 2 is assumed to be Low per the ASSUMPTION in the impl");
    }

    [Fact]
    public void SmokeCoAlarm_BatteryAlert_NonZero_BatteryLowTrue()
    {
        var d = Translate((MatterClusterMapper.ClusterSmokeCoAlarm, """{"3": 1}"""));
        d.Should().BeOfType<SmokeCoDetectorDevice>().Which.BatteryLow.Should().BeTrue(
            "BatteryAlert != 0 ⇒ BatteryLow=true");
    }

    [Fact]
    public void SmokeCoAlarm_BatteryAlert_Zero_BatteryLowFalse()
    {
        var d = Translate((MatterClusterMapper.ClusterSmokeCoAlarm, """{"3": 0}"""));
        d.Should().BeOfType<SmokeCoDetectorDevice>().Which.BatteryLow.Should().BeFalse();
    }

    [Fact]
    public void SmokeCoAlarm_NoStateAttrs_AlarmStateNull()
    {
        var d = Translate((MatterClusterMapper.ClusterSmokeCoAlarm, """{"4": false}"""));
        d.Should().BeOfType<SmokeCoDetectorDevice>().Which.AlarmState.Should().BeNull(
            "No alarm state attrs present ⇒ AlarmState is null (unknown), not 'normal'");
    }

    [Fact]
    public void SmokeCoAlarm_CoPpmAndBatteryLevel_AlwaysNull()
    {
        var d = Translate((MatterClusterMapper.ClusterSmokeCoAlarm, """{"1": 2, "2": 2, "3": 1}"""));
        var dev = d.Should().BeOfType<SmokeCoDetectorDevice>().Subject;
        dev.CoPpm.Should().BeNull("SmokeCoAlarm has no CO concentration attribute");
        dev.BatteryLevel.Should().BeNull("BatteryAlert is an enum, not a numeric level");
    }

    [Fact]
    public void BooleanState_Contact_StateValueTrue_ContactOpenFalse()
    {
        var d = TranslateAs(MatterClusterMapper.DeviceTypeContactSensor,
            (MatterClusterMapper.ClusterBooleanState, """{"0": true}"""));
        var dev = d.Should().BeOfType<SensorDevice>().Subject;
        dev.ContactOpen.Should().BeFalse("StateValue=true ⇒ contact closed ⇒ NOT open");
        dev.LeakDetected.Should().BeNull("a contact sensor does not report leak");
    }

    [Fact]
    public void BooleanState_Contact_StateValueFalse_ContactOpenTrue()
    {
        var d = TranslateAs(MatterClusterMapper.DeviceTypeContactSensor,
            (MatterClusterMapper.ClusterBooleanState, """{"0": false}"""));
        var dev = d.Should().BeOfType<SensorDevice>().Subject;
        dev.ContactOpen.Should().BeTrue("StateValue=false ⇒ contact open");
    }

    [Fact]
    public void BooleanState_Contact_NumericStateValue1_ContactOpenFalse()
    {
        var d = TranslateAs(MatterClusterMapper.DeviceTypeContactSensor,
            (MatterClusterMapper.ClusterBooleanState, """{"0": 1}"""));
        d.Should().BeOfType<SensorDevice>().Which.ContactOpen.Should().BeFalse();
    }

    [Fact]
    public void BooleanState_Contact_AbsentStateValue_ContactOpenNull()
    {
        var d = TranslateAs(MatterClusterMapper.DeviceTypeContactSensor,
            (MatterClusterMapper.ClusterBooleanState, "{}"));
        d.Should().BeOfType<SensorDevice>().Which.ContactOpen.Should().BeNull(
            "no StateValue ⇒ unknown, not false");
    }

    [Fact]
    public void BooleanState_Leak_StateValueTrue_LeakDetectedTrue()
    {
        var d = TranslateAs(MatterClusterMapper.DeviceTypeWaterLeakDetector,
            (MatterClusterMapper.ClusterBooleanState, """{"0": true}"""));
        var dev = d.Should().BeOfType<SensorDevice>().Subject;
        dev.LeakDetected.Should().BeTrue("StateValue=true ⇒ leak (pass-through, not inverted)");
        dev.ContactOpen.Should().BeNull("a leak sensor does not report contact");
    }

    [Fact]
    public void BooleanState_Leak_StateValueFalse_LeakDetectedFalse()
    {
        var d = TranslateAs(MatterClusterMapper.DeviceTypeWaterLeakDetector,
            (MatterClusterMapper.ClusterBooleanState, """{"0": false}"""));
        d.Should().BeOfType<SensorDevice>().Which.LeakDetected.Should().BeFalse();
    }

    [Fact]
    public void BooleanState_Leak_AbsentStateValue_LeakDetectedNull()
    {
        var d = TranslateAs(MatterClusterMapper.DeviceTypeWaterLeakDetector,
            (MatterClusterMapper.ClusterBooleanState, "{}"));
        d.Should().BeOfType<SensorDevice>().Which.LeakDetected.Should().BeNull("no StateValue ⇒ unknown");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BooleanState_Freeze_StateValueIsFreezeDetected(bool stateValue)
    {
        var d = TranslateAs(MatterClusterMapper.DeviceTypeWaterFreezeDetector,
            (MatterClusterMapper.ClusterBooleanState, $$"""{"0": {{(stateValue ? "true" : "false")}}}"""));
        var dev = d.Should().BeOfType<SensorDevice>().Subject;
        dev.FreezeDetected.Should().Be(stateValue);
        dev.LeakDetected.Should().BeNull();
        dev.RainDetected.Should().BeNull();
        dev.ContactOpen.Should().BeNull();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BooleanState_Rain_StateValueIsRainDetected(bool stateValue)
    {
        var d = TranslateAs(MatterClusterMapper.DeviceTypeRainSensor,
            (MatterClusterMapper.ClusterBooleanState, $$"""{"0": {{(stateValue ? "true" : "false")}}}"""));
        var dev = d.Should().BeOfType<SensorDevice>().Subject;
        dev.RainDetected.Should().Be(stateValue);
        dev.LeakDetected.Should().BeNull();
        dev.FreezeDetected.Should().BeNull();
        dev.ContactOpen.Should().BeNull();
    }

    [Fact]
    public void BooleanState_UnknownDeviceType_ReturnsNull_ForRawFallback()
    {
        var d = Translate((MatterClusterMapper.ClusterBooleanState, """{"0": true}"""));
        d.Should().BeNull("an undisambiguated BooleanState has no canonical shape");
    }

    [Fact]
    public void BooleanState_UnknownDeviceType_AlongsidePrimaryCluster_CarriesStateValueAsNamedProperty()
    {
        var d = Translate(
            (MatterClusterMapper.ClusterOnOff, """{"0": true}"""),
            (MatterClusterMapper.ClusterBooleanState, """{"0": true}"""));
        d.Should().BeOfType<SwitchDevice>();
        (d!.UnmappedProperties ?? Array.Empty<CanonicalUnmappedProperty>()).Should().Contain(
            p => p.Key == MatterClusterMapper.BooleanStateUnmappedKey
                 && p.ValueType == UnmappedPropertyValueType.Boolean,
            "the BooleanState reading must reach the projected device as a typed property");
    }

    [Fact]
    public void BooleanState_UnknownDeviceType_NamedPropertyTracksTheReading()
    {
        BooleanStateUnmappedProperty("""{"0": true}""").CurrentValue.Should().NotBe(
            BooleanStateUnmappedProperty("""{"0": false}""").CurrentValue,
            "the carried property reports the actual StateValue, not a constant");
    }

    [Fact]
    public void BooleanState_ContactDeviceType_DoesNotAlsoCarryTheNamedProperty()
    {
        var d = TranslateAs(MatterClusterMapper.DeviceTypeContactSensor,
            (MatterClusterMapper.ClusterBooleanState, """{"0": true}"""));
        (d!.UnmappedProperties ?? Array.Empty<CanonicalUnmappedProperty>()).Should().NotContain(
            p => p.Key == MatterClusterMapper.BooleanStateUnmappedKey,
            "cluster 0x0045 is consumed as ContactOpen — it must not also leak as an unmapped property");
    }

    [Fact]
    public void BooleanState_AndPowerSource_OnSwitch_BothNamedPropertiesSurvive()
    {
        var d = Translate(
            (MatterClusterMapper.ClusterOnOff, """{"0": true}"""),
            (MatterClusterMapper.ClusterPowerSource, """{"12": 180, "14": 0}"""),
            (MatterClusterMapper.ClusterBooleanState, """{"0": true}"""));
        var keys = (d!.UnmappedProperties ?? Array.Empty<CanonicalUnmappedProperty>()).Select(p => p.Key);
        keys.Should().Contain([
            MatterClusterMapper.BooleanStateUnmappedKey,
            MatterClusterMapper.BatteryPercentUnmappedKey,
            MatterClusterMapper.BatteryLowUnmappedKey]);
    }

    private static CanonicalUnmappedProperty BooleanStateUnmappedProperty(string attrJson)
    {
        var d = Translate(
            (MatterClusterMapper.ClusterOnOff, """{"0": true}"""),
            (MatterClusterMapper.ClusterBooleanState, attrJson));
        return (d!.UnmappedProperties ?? Array.Empty<CanonicalUnmappedProperty>())
            .Single(p => p.Key == MatterClusterMapper.BooleanStateUnmappedKey);
    }

    [Theory]
    [InlineData(0, "hs")]
    [InlineData(1, "xy")]
    [InlineData(2, "color_temp")]
    public void Light_ColorMode_ProjectsHaToken(int matterMode, string expectedToken)
    {
        var d = Translate(
            (MatterClusterMapper.ClusterOnOff, """{"0": true}"""),
            (MatterClusterMapper.ClusterLevelControl, """{"0": 254}"""),
            (MatterClusterMapper.ClusterColorControl, $$"""{"8": {{matterMode}}, "3": 20000, "4": 20000, "7": 250}"""));
        d.Should().BeOfType<LightDevice>().Which.ColorMode.Should().Be(expectedToken);
    }

    [Fact]
    public void Light_UnknownColorMode_ColorModeNull()
    {
        var d = Translate(
            (MatterClusterMapper.ClusterOnOff, """{"0": true}"""),
            (MatterClusterMapper.ClusterLevelControl, """{"0": 254}"""),
            (MatterClusterMapper.ClusterColorControl, """{"8": 7, "3": 20000, "4": 20000}"""));
        d.Should().BeOfType<LightDevice>().Which.ColorMode.Should().BeNull();
    }

    [Theory]
    [InlineData(0, "forward")]
    [InlineData(1, "reverse")]
    public void Fan_AirflowDirection_ProjectsToken(int ordinal, string expected)
    {
        var d = Translate((MatterClusterMapper.ClusterFanControl, $$"""{"0": 3, "11": {{ordinal}}}"""));
        d.Should().BeOfType<FanDevice>().Which.Direction.Should().Be(expected);
    }

    [Fact]
    public void Fan_NoAirflowDirection_DirectionNull()
    {
        var d = Translate((MatterClusterMapper.ClusterFanControl, """{"0": 3}"""));
        d.Should().BeOfType<FanDevice>().Which.Direction.Should().BeNull();
    }

    [Theory]
    [InlineData(0, "unlocked")]
    [InlineData(1, "locked")]
    [InlineData(3, "locked")]
    [InlineData(5, "locked")]
    public void Climate_KeypadLockout_ProjectsChildLock(int level, string expected)
    {
        var d = Translate(
            (MatterClusterMapper.ClusterThermostat, """{"0": 2105, "18": 2200, "28": 4}"""),
            (MatterClusterMapper.ClusterThermostatUserInterfaceConfiguration, $$"""{"1": {{level}}}"""));
        d.Should().BeOfType<ClimateDevice>().Which.ChildLock.Should().Be(expected);
    }

    [Fact]
    public void Climate_NoKeypadLockout_ChildLockNull()
    {
        var d = Translate(
            (MatterClusterMapper.ClusterThermostat, """{"0": 2105, "18": 2200, "28": 4}"""),
            (MatterClusterMapper.ClusterThermostatUserInterfaceConfiguration, """{"0": 0}"""));
        d.Should().BeOfType<ClimateDevice>().Which.ChildLock.Should().BeNull();
    }

    [Fact]
    public void Cover_TiltPercent100ths_IsInvertedToCanonicalOpenAxis()
    {
        var d = Translate((MatterClusterMapper.ClusterWindowCovering, """{"14": 0, "15": 2500}"""));
        d.Should().BeOfType<CoverDevice>().Which.TiltPercent.Should().Be(75);
    }

    [Fact]
    public void Cover_LiftPercent100thsPresentButNoTilt_TiltPercentNull()
    {
        var d = Translate((MatterClusterMapper.ClusterWindowCovering, """{"14": 5000}"""));
        d.Should().BeOfType<CoverDevice>().Which.TiltPercent.Should().BeNull();
    }

    [Theory]
    [InlineData(0, "shade")]
    [InlineData(4, "curtain")]
    [InlineData(8, "blind")]
    public void Cover_Type_ProjectsDeviceClass(int typeOrdinal, string expected)
    {
        var d = Translate((MatterClusterMapper.ClusterWindowCovering, $$"""{"8": 0, "0": {{typeOrdinal}}}"""));
        d.Should().BeOfType<CoverDevice>().Which.DeviceClass.Should().Be(expected);
    }

    [Fact]
    public void Cover_UnknownType_DeviceClassNull()
    {
        var d = Translate((MatterClusterMapper.ClusterWindowCovering, """{"8": 0, "0": 9}"""));
        d.Should().BeOfType<CoverDevice>().Which.DeviceClass.Should().BeNull();
    }

    [Theory]
    [InlineData(0, "open")]
    [InlineData(1, "closed")]
    [InlineData(5, "ajar")]
    public void Lock_DoorState_ProjectsToken(int ordinal, string expected)
    {
        var d = Translate((MatterClusterMapper.ClusterDoorLock, $$"""{"0": 1, "3": {{ordinal}}}"""));
        d.Should().BeOfType<LockDevice>().Which.DoorState.Should().Be(expected);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void Lock_UnmappedDoorState_DoorStateNull(int ordinal)
    {
        var d = Translate((MatterClusterMapper.ClusterDoorLock, $$"""{"0": 1, "3": {{ordinal}}}"""));
        d.Should().BeOfType<LockDevice>().Which.DoorState.Should().BeNull(
            "Matter door-jammed/forced/error ordinals have no canonical token and are not fabricated");
    }

    [Fact]
    public void Lock_NoDoorState_DoorStateNull()
    {
        var d = Translate((MatterClusterMapper.ClusterDoorLock, """{"0": 1}"""));
        d.Should().BeOfType<LockDevice>().Which.DoorState.Should().BeNull();
    }

    [Fact]
    public void Climate_CoLocatedHumidity_ProjectsCurrentHumidity_CentiPercentToPercent()
    {
        var d = Translate(
            (MatterClusterMapper.ClusterThermostat, """{"0": 2105, "18": 2200, "28": 4}"""),
            (MatterClusterMapper.ClusterRelativeHumidityMeasurement, """{"0": 4550}"""));
        var climate = d.Should().BeOfType<ClimateDevice>().Subject;
        climate.CurrentHumidity.Should().Be(45.5);
        (climate.UnmappedProperties ?? Array.Empty<CanonicalUnmappedProperty>())
            .Should().NotContain(p => p.Key == "matter_cluster_0x0405");
    }

    [Fact]
    public void Climate_NoHumidityCluster_CurrentHumidityNull()
    {
        var d = Translate((MatterClusterMapper.ClusterThermostat, """{"0": 2105, "18": 2200, "28": 4}"""));
        d.Should().BeOfType<ClimateDevice>().Which.CurrentHumidity.Should().BeNull();
    }

    [Fact]
    public void Valve_CurrentStateOpen_IsOpenTrue()
    {
        var d = Translate((MatterClusterMapper.ClusterValveConfigurationAndControl, """{"4": 1}"""));
        var valve = d.Should().BeOfType<ValveDevice>().Subject;
        valve.IsOpen.Should().BeTrue();
        valve.State.Should().BeNull("Matter's directionless Transitioning has no canonical valve.state token");
    }

    [Fact]
    public void Valve_CurrentStateClosed_IsOpenFalse()
    {
        var d = Translate((MatterClusterMapper.ClusterValveConfigurationAndControl, """{"4": 0}"""));
        d.Should().BeOfType<ValveDevice>().Which.IsOpen.Should().BeFalse();
    }

    [Fact]
    public void Valve_Transitioning_IsOpenFalse_StateNull()
    {
        var d = Translate((MatterClusterMapper.ClusterValveConfigurationAndControl, """{"4": 2}"""));
        var valve = d.Should().BeOfType<ValveDevice>().Subject;
        valve.IsOpen.Should().BeFalse();
        valve.State.Should().BeNull();
    }

    [Fact]
    public void Valve_CurrentLevel_ProjectsPosition()
    {
        var d = Translate((MatterClusterMapper.ClusterValveConfigurationAndControl, """{"4": 1, "6": 40}"""));
        d.Should().BeOfType<ValveDevice>().Which.Position.Should().Be(40);
    }

    [Fact]
    public void Valve_TakesPriorityOver_OnOffFallback()
    {
        var d = Translate(
            (MatterClusterMapper.ClusterValveConfigurationAndControl, """{"4": 1}"""),
            (MatterClusterMapper.ClusterOnOff, """{"0": true}"""));
        d.Should().BeOfType<ValveDevice>();
    }

    [Fact]
    public void Climate_SystemMode7_MapsFanOnly()
    {
        var d = Translate((MatterClusterMapper.ClusterThermostat, """{"28": 7}"""));
        d.Should().BeOfType<ClimateDevice>().Which.Mode.Should().Be(ClimateModeTokens.FanOnly);
    }

    [Fact]
    public void Climate_SystemMode8_MapsDry()
    {
        var d = Translate((MatterClusterMapper.ClusterThermostat, """{"28": 8}"""));
        d.Should().BeOfType<ClimateDevice>().Which.Mode.Should().Be(ClimateModeTokens.Dry);
    }

    [Fact]
    public void Climate_SystemMode9_Sleep_MapsToNull()
    {
        var d = Translate((MatterClusterMapper.ClusterThermostat, """{"28": 9}"""));
        d.Should().BeOfType<ClimateDevice>().Which.Mode.Should().BeNull();
    }

    [Fact]
    public void Safety_SmokeState0_Normal_SmokeDetectedFalse()
    {
        var d = Translate((MatterClusterMapper.ClusterSmokeCoAlarm, """{"1": 0}"""));
        d.Should().BeOfType<SmokeCoDetectorDevice>().Which.SmokeDetected.Should().BeFalse(
            "Normal (=0) must leave SmokeDetected false");
    }

    [Fact]
    public void Safety_SmokeState1_Warning_SmokeDetectedTrue()
    {
        var d = Translate((MatterClusterMapper.ClusterSmokeCoAlarm, """{"1": 1}"""));
        d.Should().BeOfType<SmokeCoDetectorDevice>().Which.SmokeDetected.Should().BeTrue(
            "Warning (=1) is a non-zero alarm state — SmokeDetected must be true");
    }

    [Fact]
    public void Safety_SmokeState2_Critical_SmokeDetectedTrue()
    {
        var d = Translate((MatterClusterMapper.ClusterSmokeCoAlarm, """{"1": 2}"""));
        d.Should().BeOfType<SmokeCoDetectorDevice>().Which.SmokeDetected.Should().BeTrue(
            "Critical (=2) must set SmokeDetected=true");
    }

    [Fact]
    public void Safety_SmokeStateAbsent_SmokeDetectedNull()
    {
        var d = Translate((MatterClusterMapper.ClusterSmokeCoAlarm, """{"2": 0}"""));
        d.Should().BeOfType<SmokeCoDetectorDevice>().Which.SmokeDetected.Should().BeNull(
            "SmokeState attr absent → SmokeDetected is null");
    }

    [Fact]
    public void Safety_CoState0_Normal_CoDetectedFalse()
    {
        var d = Translate((MatterClusterMapper.ClusterSmokeCoAlarm, """{"2": 0}"""));
        d.Should().BeOfType<SmokeCoDetectorDevice>().Which.CoDetected.Should().BeFalse(
            "Normal (=0) must leave CoDetected false");
    }

    [Fact]
    public void Safety_CoState1_Warning_CoDetectedTrue()
    {
        var d = Translate((MatterClusterMapper.ClusterSmokeCoAlarm, """{"2": 1}"""));
        d.Should().BeOfType<SmokeCoDetectorDevice>().Which.CoDetected.Should().BeTrue(
            "Warning (=1) is a non-zero alarm state — CoDetected must be true");
    }

    [Fact]
    public void Safety_CoState2_Critical_CoDetectedTrue()
    {
        var d = Translate((MatterClusterMapper.ClusterSmokeCoAlarm, """{"2": 2}"""));
        d.Should().BeOfType<SmokeCoDetectorDevice>().Which.CoDetected.Should().BeTrue(
            "Critical (=2) must set CoDetected=true");
    }

    [Fact]
    public void Safety_CoStateAbsent_CoDetectedNull()
    {
        var d = Translate((MatterClusterMapper.ClusterSmokeCoAlarm, """{"1": 0}"""));
        d.Should().BeOfType<SmokeCoDetectorDevice>().Which.CoDetected.Should().BeNull(
            "COState attr absent → CoDetected is null");
    }

    [Fact]
    public void Safety_LockState0_NotFullyLocked_MapsToJammed()
    {
        var d = Translate((MatterClusterMapper.ClusterDoorLock, """{"0": 0}"""));
        d.Should().BeOfType<LockDevice>().Which.LockState.Should().Be(LockStateTokens.Jammed);
    }

    [Fact]
    public void Safety_LockState1_Locked_MapsToLocked()
    {
        var d = Translate((MatterClusterMapper.ClusterDoorLock, """{"0": 1}"""));
        d.Should().BeOfType<LockDevice>().Which.LockState.Should().Be(LockStateTokens.Locked);
    }

    [Fact]
    public void Safety_LockState2_Unlocked_MapsToUnlocked()
    {
        var d = Translate((MatterClusterMapper.ClusterDoorLock, """{"0": 2}"""));
        d.Should().BeOfType<LockDevice>().Which.LockState.Should().Be(LockStateTokens.Unlocked);
    }

    [Fact]
    public void Safety_LockState3_Unlatched_MapsToUnlatched()
    {
        var d = Translate((MatterClusterMapper.ClusterDoorLock, """{"0": 3}"""));
        d.Should().BeOfType<LockDevice>().Which.LockState.Should().Be(LockStateTokens.Unlatched,
            "Unlatched (=3) is a distinct physical state from Unlocked (=2)");
    }

    [Fact]
    public void Safety_LockStateAbsent_MapsToUnknown()
    {
        var d = Translate((MatterClusterMapper.ClusterDoorLock, """{}"""));
        d.Should().BeOfType<LockDevice>().Which.LockState.Should().Be(LockStateTokens.Unknown);
    }

    [Fact]
    public void Light_HueSaturationMode_ProducesHsColorValue()
    {
        var d = Translate(
            (MatterClusterMapper.ClusterOnOff, """{"0": true}"""),
            (MatterClusterMapper.ClusterLevelControl, """{"0": 254}"""),
            (MatterClusterMapper.ClusterColorControl, """{"8": 0, "0": 127, "1": 127}"""));
        var light = d.Should().BeOfType<LightDevice>().Subject;
        light.Color.Should().NotBeNull("HS mode must produce a Color value");
        light.Color!.Model.Should().Be(ColorModel.HueSaturation,
            "ColorMode=0 (HS) must report ColorModel.HueSaturation, not XY or RGB");
        light.Color.Hue.Should().NotBeNull("Hue must be populated for HS mode");
        light.Color.Saturation.Should().NotBeNull("Saturation must be populated for HS mode");
        light.Color.Hue!.Value.Should().BeApproximately(127.0 / 254.0 * 360.0, 1.0,
            "ZCL hue is 0..254 mapped to 0..360°");
        light.Color.Saturation!.Value.Should().BeApproximately(127.0 / 254.0 * 100.0, 1.0,
            "ZCL saturation is 0..254 mapped to 0..100%");
    }

    [Fact]
    public void Light_HueSaturationMode_NoHueSatAttrs_ProducesNullColor()
    {
        var d = Translate(
            (MatterClusterMapper.ClusterOnOff, """{"0": true}"""),
            (MatterClusterMapper.ClusterLevelControl, """{"0": 254}"""),
            (MatterClusterMapper.ClusterColorControl, """{"8": 0}"""));
        var light = d.Should().BeOfType<LightDevice>().Subject;
        light.Color.Should().BeNull(
            "HS mode without CurrentHue/CurrentSaturation attrs must produce null Color");
    }

    [Fact]
    public void SensorMerge_TempAndHumidity_BothEmittedInSingleSensorDevice()
    {
        var d = Translate(
            (MatterClusterMapper.ClusterTemperatureMeasurement, """{"0": 2150}"""),
            (MatterClusterMapper.ClusterRelativeHumidityMeasurement, """{"0": 6200}"""));
        var sensor = d.Should().BeOfType<SensorDevice>().Subject;
        sensor.Temperature.Should().BeApproximately(21.50, 0.01, "2150 centi-°C = 21.50 °C");
        sensor.Humidity.Should().BeApproximately(62.00, 0.01, "6200 centi-% = 62.00 %");
    }

    [Fact]
    public void SensorMerge_TempAndCO2_BothEmittedInSingleSensorDevice()
    {
        var d = Translate(
            (MatterClusterMapper.ClusterTemperatureMeasurement, """{"0": 1800}"""),
            (MatterClusterMapper.ClusterCarbonDioxideConcentration, """{"0": 800.0, "8": 0}"""));
        var sensor = d.Should().BeOfType<SensorDevice>().Subject;
        sensor.Temperature.Should().BeApproximately(18.00, 0.01, "1800 centi-°C = 18.00 °C");
        sensor.Co2.Should().NotBeNull("CO₂ must be present alongside temperature");
    }

    [Fact]
    public void SceneController_SwitchClusterOnly_ReturnsSceneControllerDeviceWithNullBattery()
    {
        var d = Translate((MatterClusterMapper.ClusterSwitch, """{"65532": 0}"""));
        var dev = d.Should().BeOfType<SceneControllerDevice>(
            "the Switch cluster now projects a SceneControllerDevice so battery telemetry can flow").Subject;
        dev.BatteryLevel.Should().BeNull("no PowerSource cluster present → no numeric battery level");
        dev.BatteryLow.Should().BeNull("no PowerSource cluster present → no battery-low toggle");
    }

    [Fact]
    public void SceneController_WithPowerSource_ProjectsBatteryLevelAndLow()
    {
        var d = Translate(
            (MatterClusterMapper.ClusterSwitch, """{"65532": 0}"""),
            (MatterClusterMapper.ClusterPowerSource, """{"12": 150, "14": 0}"""));
        var dev = d.Should().BeOfType<SceneControllerDevice>().Subject;
        dev.BatteryLevel.Should().Be(75.0, "150 half-percents / 2 = 75 %");
        dev.BatteryLow.Should().BeFalse("BatChargeLevel=0 (OK) ⇒ not low");
    }

    [Fact]
    public void SceneController_WithCriticalBatteryChargeLevel_BatteryLowTrue()
    {
        var d = Translate(
            (MatterClusterMapper.ClusterSwitch, """{"65532": 0}"""),
            (MatterClusterMapper.ClusterPowerSource, """{"12": 40, "14": 2}"""));
        var dev = d.Should().BeOfType<SceneControllerDevice>().Subject;
        dev.BatteryLevel.Should().Be(20.0, "40 half-percents / 2 = 20 %");
        dev.BatteryLow.Should().BeTrue("BatChargeLevel=2 (Critical) ≥ 1 ⇒ low");
    }

    [Fact]
    public void Camera_WithOccupancy_ProjectsCameraNotSensor()
    {
        var d = Translate(
            (MatterClusterMapper.ClusterCameraAvStreamManagement, """{"21": false}"""),
            (MatterClusterMapper.ClusterOccupancySensing, """{"0": 0}"""));

        d.Should().BeOfType<CameraDevice>(
            "the AV cluster decides, and it arrives with the snapshot rather than from a discovery cache");
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(0, false)]
    [InlineData(2, false)]
    [InlineData(3, true)]
    public void Camera_Motion_ReadsOnlyTheOccupiedBit(int bitmap, bool expected)
    {
        var d = Translate(
            (MatterClusterMapper.ClusterCameraAvStreamManagement, """{"21": false}"""),
            (MatterClusterMapper.ClusterOccupancySensing, $$"""{"0": {{bitmap}}}"""));

        d.Should().BeOfType<CameraDevice>().Subject.Motion.Should().Be(expected,
            "Occupancy is a bitmap8 whose other bits carry no occupancy meaning");
    }

    [Fact]
    public void Camera_Occupancy_BecomesMotion()
    {
        var detected = Translate(
            (MatterClusterMapper.ClusterCameraAvStreamManagement, """{"21": false}"""),
            (MatterClusterMapper.ClusterOccupancySensing, """{"0": 1}"""));
        detected.Should().BeOfType<CameraDevice>().Subject.Motion.Should().BeTrue();

        var clear = Translate(
            (MatterClusterMapper.ClusterCameraAvStreamManagement, """{"21": false}"""),
            (MatterClusterMapper.ClusterOccupancySensing, """{"0": 0}"""));
        clear.Should().BeOfType<CameraDevice>().Subject.Motion.Should().BeFalse();
    }

    [Fact]
    public void Camera_PtzPosition_IsDecomposedFromTheStruct()
    {
        var d = Translate(
            (MatterClusterMapper.ClusterCameraAvStreamManagement, """{"21": false}"""),
            (MatterClusterMapper.ClusterCameraAvSettingsUserLevelManagement,
                """{"0": {"0": -30, "1": 12, "2": 41}, "4": 81}"""));

        var cam = d.Should().BeOfType<CameraDevice>().Subject;
        cam.Pan.Should().Be(-30, "pan is int16 degrees on the wire and degrees in the canonical shape");
        cam.Tilt.Should().Be(12);
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(41, 50)]
    [InlineData(81, 100)]
    public void Camera_Zoom_IsScaledFromTheDeviceRangeToPercent(int deviceZoom, int expectedPercent)
    {
        var d = Translate(
            (MatterClusterMapper.ClusterCameraAvStreamManagement, """{"21": false}"""),
            (MatterClusterMapper.ClusterCameraAvSettingsUserLevelManagement,
                $$"""{"0": {"0": 0, "1": 0, "2": {{deviceZoom}}}, "4": 81}"""));

        d.Should().BeOfType<CameraDevice>().Subject.Zoom.Should().Be(expectedPercent);
    }

    [Fact]
    public void Camera_Zoom_WithoutTheDeviceCeiling_IsNotGuessed()
    {
        var d = Translate(
            (MatterClusterMapper.ClusterCameraAvStreamManagement, """{"21": false}"""),
            (MatterClusterMapper.ClusterCameraAvSettingsUserLevelManagement, """{"0": {"0": 0, "1": 0, "2": 41}}"""));

        d.Should().BeOfType<CameraDevice>().Subject.Zoom.Should().BeNull(
            "without ZoomMax the raw step cannot be turned into a percent, and a guess would read as one");
    }

    [Fact]
    public void Camera_PrivacyNightVisionAndTalk_ComeFromTheAvCluster()
    {
        var d = Translate(
            (MatterClusterMapper.ClusterCameraAvStreamManagement,
                """{"21": true, "20": false, "19": true, "22": 2, "12": 24, "9": 2, "29": false, "25": true}"""));

        var cam = d.Should().BeOfType<CameraDevice>().Subject;
        cam.PrivacyShutter.Should().BeTrue();
        cam.LivestreamPrivacy.Should().BeFalse();
        cam.RecordingPrivacy.Should().BeTrue();
        cam.NightVision.Should().Be(TriStateAutoTokens.Auto);
        cam.FrameRate.Should().Be(24);
        cam.TwoWayTalk.Should().Be(TwoWayTalkTokens.FullDuplex);
        cam.MicrophoneMuted.Should().BeFalse();
        cam.SpeakerMuted.Should().BeTrue();
    }

    [Fact]
    public void Camera_ChimeSound_IsResolvedFromTheInstalledList()
    {
        var d = Translate(
            (MatterClusterMapper.ClusterCameraAvStreamManagement, """{"21": false}"""),
            (MatterClusterMapper.ClusterChime,
                """{"0": [{"0": 0, "1": "Ding"}, {"0": 3, "1": "Westminster"}], "1": 3}"""));

        d.Should().BeOfType<CameraDevice>().Subject.ChimeSound.Should().Be("Westminster");
    }

    [Fact]
    public void Camera_ChimeSound_SelectedButNotInstalled_IsNotReported()
    {
        var d = Translate(
            (MatterClusterMapper.ClusterCameraAvStreamManagement, """{"21": false}"""),
            (MatterClusterMapper.ClusterChime, """{"0": [{"0": 0, "1": "Ding"}], "1": 7}"""));

        d.Should().BeOfType<CameraDevice>().Subject.ChimeSound.Should().BeNull();
    }

    [Fact]
    public void Camera_PtzPreset_ReportsThePresetTheCameraIsStandingOn()
    {
        var d = Translate(
            (MatterClusterMapper.ClusterCameraAvStreamManagement, """{"21": false}"""),
            (MatterClusterMapper.ClusterCameraAvSettingsUserLevelManagement, """{"0": {"0": 30, "1": -5, "2": 4}, "4": 81, "2": [{"0": 1, "1": "Door", "2": {"0": 0, "1": 0, "2": 1}}, {"0": 4, "1": "Garden", "2": {"0": 30, "1": -5, "2": 4}}]}"""));

        d.Should().BeOfType<CameraDevice>().Subject.PtzPreset.Should().Be("Garden");
    }

    [Fact]
    public void Camera_PtzPreset_MatchingOnlySomeAxes_IsNotReported()
    {
        var d = Translate(
            (MatterClusterMapper.ClusterCameraAvStreamManagement, """{"21": false}"""),
            (MatterClusterMapper.ClusterCameraAvSettingsUserLevelManagement, """{"0": {"0": 30, "1": 12, "2": 4}, "2": [{"0": 4, "1": "Garden", "2": {"0": 30, "1": -5, "2": 4}}]}"""));

        d.Should().BeOfType<CameraDevice>().Subject.PtzPreset.Should().BeNull();
    }

    [Fact]
    public void Camera_PtzPreset_WithNoPresetsAtAll_IsNotReported()
    {
        var d = Translate(
            (MatterClusterMapper.ClusterCameraAvStreamManagement, """{"21": false}"""),
            (MatterClusterMapper.ClusterCameraAvSettingsUserLevelManagement, """{"0": {"0": 30, "1": -5, "2": 4}, "2": []}"""));

        d.Should().BeOfType<CameraDevice>().Subject.PtzPreset.Should().BeNull();
    }

    [Fact]
    public void Camera_PtzPreset_APresetWithoutSettings_IsSkippedNotMatched()
    {
        var d = Translate(
            (MatterClusterMapper.ClusterCameraAvStreamManagement, """{"21": false}"""),
            (MatterClusterMapper.ClusterCameraAvSettingsUserLevelManagement, """{"0": {"0": 30, "1": -5, "2": 4}, "2": [{"0": 1, "1": "Nameless"}, {"0": 4, "1": "Garden", "2": {"0": 30, "1": -5, "2": 4}}]}"""));

        d.Should().BeOfType<CameraDevice>().Subject.PtzPreset.Should().Be("Garden");
    }

    [Fact]
    public void Camera_PtzPreset_WithAnAxisMissingFromThePosition_IsNotReported()
    {
        var d = Translate(
            (MatterClusterMapper.ClusterCameraAvStreamManagement, """{"21": false}"""),
            (MatterClusterMapper.ClusterCameraAvSettingsUserLevelManagement, """{"0": {"0": 30, "1": -5}, "2": [{"0": 4, "1": "Garden", "2": {"0": 30, "1": -5, "2": 0}}]}"""));

        d.Should().BeOfType<CameraDevice>().Subject.PtzPreset.Should().BeNull();
    }

    [Fact]
    public void Camera_PtzPreset_APresetWhoseSettingsAreNotAStruct_IsSkipped()
    {
        var d = Translate(
            (MatterClusterMapper.ClusterCameraAvStreamManagement, """{"21": false}"""),
            (MatterClusterMapper.ClusterCameraAvSettingsUserLevelManagement, """{"0": {"0": 30, "1": -5, "2": 4}, "2": [{"0": 4, "1": "Garden", "2": 5}]}"""));

        d.Should().BeOfType<CameraDevice>().Subject.PtzPreset.Should().BeNull();
    }

    [Fact]
    public void Camera_Volumes_AreScaledFromTheDeviceCeiling()
    {
        var d = Translate(
            (MatterClusterMapper.ClusterCameraAvStreamManagement,
                """{"30": 10, "31": 40, "26": 15, "27": 20}"""));

        var cam = d.Should().BeOfType<CameraDevice>().Subject;
        cam.MicrophoneVolume.Should().Be(25);
        cam.SpeakerVolume.Should().Be(75);
    }

    [Theory]
    [InlineData("""{"9": 1}""", true)]
    [InlineData("""{"9": 0}""", false)]
    [InlineData("""{"9": 7}""", null)]
    [InlineData("""{"4": 81}""", null)]
    public void Camera_PtzMoving_ComesFromMovementState(string ptzJson, bool? expected)
    {
        var d = Translate(
            (MatterClusterMapper.ClusterCameraAvStreamManagement, """{"21": false}"""),
            (MatterClusterMapper.ClusterCameraAvSettingsUserLevelManagement, ptzJson));

        d.Should().BeOfType<CameraDevice>().Subject.PtzMoving.Should().Be(expected);
    }

    [Fact]
    public void Occupancy_WithoutACameraCluster_StillProjectsSensor()
    {
        var d = Translate((MatterClusterMapper.ClusterOccupancySensing, """{"0": 1}"""));

        d.Should().BeOfType<SensorDevice>("a plain occupancy sensor is unaffected by the camera branch")
            .Subject.OccupancyDetected.Should().BeTrue();
    }

    [Fact]
    public void Camera_KnownOnlyByItsDeviceType_StillProjectsCamera()
    {
        var d = TranslateAs(MatterClusterMapper.DeviceTypeCamera,
            (MatterClusterMapper.ClusterOccupancySensing, """{"0": 1}"""));

        d.Should().BeOfType<CameraDevice>("a camera whose AV cluster has not reported yet is still a camera")
            .Subject.Motion.Should().BeTrue();
    }

    [Fact]
    public void Camera_CarryingLightClusters_StillProjectsCamera()
    {
        var d = TranslateAs(MatterClusterMapper.DeviceTypeFloodlightCamera,
            (MatterClusterMapper.ClusterCameraAvStreamManagement, """{"21": false}"""),
            (MatterClusterMapper.ClusterOnOff, """{"0": true}"""),
            (MatterClusterMapper.ClusterLevelControl, """{"0": 128}"""),
            (MatterClusterMapper.ClusterColorControl, """{"8": 2}"""));

        d.Should().BeOfType<CameraDevice>("discovery types a floodlight camera as a camera, and state must agree");
    }

    [Fact]
    public void Camera_TheRemainingAvSettings_AreReported()
    {
        var d = Translate(
            (MatterClusterMapper.ClusterCameraAvStreamManagement,
                """{"37": true, "38": false, "23": 1, "13": true, "35": false, "36": true, "34": 180, "33": true, "39": false}"""));

        var cam = d.Should().BeOfType<CameraDevice>().Subject;
        cam.Recording.Should().BeTrue();
        cam.SnapshotRecording.Should().BeFalse();
        cam.NightVisionIllumination.Should().Be(TriStateAutoTokens.On);
        cam.HdrMode.Should().BeTrue();
        cam.ImageFlipHorizontal.Should().BeFalse();
        cam.ImageFlipVertical.Should().BeTrue();
        cam.ImageRotation.Should().Be(180);
        cam.MicrophoneAgc.Should().BeTrue();
        cam.StatusLight.Should().BeFalse();
    }

    [Fact]
    public void Camera_ChimeAndZoneSettings_AreReported()
    {
        var d = Translate(
            (MatterClusterMapper.ClusterCameraAvStreamManagement, """{"21": false}"""),
            (MatterClusterMapper.ClusterChime, """{"2": true}"""),
            (MatterClusterMapper.ClusterZoneManagement, """{"5": 3, "4": 10}"""));

        var cam = d.Should().BeOfType<CameraDevice>().Subject;
        cam.ChimeEnabled.Should().BeTrue();
        cam.MotionSensitivity.Should().Be(3, "sensitivity is an index on the device's own 1..SensitivityMax scale");
    }

    [Theory]
    [InlineData(5, 0)]
    [InlineData(10, 100)]
    [InlineData(8, 60)]
    public void Camera_Volumes_AreScaledAcrossTheDeviceFloorAndCeiling(int level, int expectedPercent)
    {
        var d = Translate(
            (MatterClusterMapper.ClusterCameraAvStreamManagement,
                $$"""{"30": {{level}}, "31": 10, "32": 5}"""));

        d.Should().BeOfType<CameraDevice>().Subject.MicrophoneVolume.Should().Be(expectedPercent);
    }

    [Fact]
    public void Camera_Volumes_WithoutTheDeviceCeiling_AreNotGuessed()
    {
        var d = Translate(
            (MatterClusterMapper.ClusterCameraAvStreamManagement, """{"30": 10, "26": 15}"""));

        var cam = d.Should().BeOfType<CameraDevice>().Subject;
        cam.MicrophoneVolume.Should().BeNull("without MicrophoneMaxLevel the level is not a percentage of anything");
        cam.SpeakerVolume.Should().BeNull();
    }

    [Theory]
    [InlineData(0, TriStateAutoTokens.Off)]
    [InlineData(1, TriStateAutoTokens.On)]
    [InlineData(2, TriStateAutoTokens.Auto)]
    [InlineData(9, null)]
    public void Camera_NightVision_CarriesEveryTriState(int ordinal, string? expected)
    {
        var d = Translate(
            (MatterClusterMapper.ClusterCameraAvStreamManagement, $$"""{"22": {{ordinal}}}"""));

        d.Should().BeOfType<CameraDevice>().Subject.NightVision.Should().Be(expected);
    }

    [Theory]
    [InlineData(0, TwoWayTalkTokens.None)]
    [InlineData(1, TwoWayTalkTokens.HalfDuplex)]
    [InlineData(2, TwoWayTalkTokens.FullDuplex)]
    [InlineData(9, null)]
    public void Camera_TwoWayTalk_CarriesEverySupportedMode(int ordinal, string? expected)
    {
        var d = Translate(
            (MatterClusterMapper.ClusterCameraAvStreamManagement, $$"""{"9": {{ordinal}}}"""));

        d.Should().BeOfType<CameraDevice>().Subject.TwoWayTalk.Should().Be(expected);
    }

    [Fact]
    public void Camera_ValuesOutsideTheDeviceRange_StayInsideTheCanonicalRange()
    {
        var d = Translate(
            (MatterClusterMapper.ClusterCameraAvStreamManagement, """{"30": 99, "31": 10}"""),
            (MatterClusterMapper.ClusterCameraAvSettingsUserLevelManagement,
                """{"0": {"0": 0, "1": 0, "2": 200}, "4": 81}"""));

        var cam = d.Should().BeOfType<CameraDevice>().Subject;
        cam.Zoom.Should().Be(100, "canonical Zoom is Range(0,100) whatever the device reports");
        cam.MicrophoneVolume.Should().Be(100);
    }

    [Fact]
    public void Camera_WithUnreadableClusterJson_ReportsNothingRatherThanFailing()
    {
        var d = Translate(
            (MatterClusterMapper.ClusterCameraAvStreamManagement, "{not json"),
            (MatterClusterMapper.ClusterCameraAvSettingsUserLevelManagement, """{"0": 7, "4": 81}"""));

        var cam = d.Should().BeOfType<CameraDevice>().Subject;
        cam.PrivacyShutter.Should().BeNull();
        cam.Pan.Should().BeNull("MptzPosition is a struct, and a scalar there carries no axis");
    }

    [Fact]
    public void An_energy_plug_reports_as_the_outlet_it_was_discovered_as()
    {
        var d = TranslateAs(MatterClusterMapper.DeviceTypeOnOffPlugInUnit,
            (MatterClusterMapper.ClusterOnOff, """{"0": true}"""),
            (MatterClusterMapper.ClusterElectricalPowerMeasurement, """{"8": 1500}"""));

        var outlet = d.Should().BeOfType<OutletDevice>().Subject;
        outlet.Channels.Should().ContainSingle().Which.IsOn.Should().BeTrue();
    }

    [Fact]
    public void A_dimmable_plug_reports_as_an_outlet_rather_than_the_light_its_clusters_look_like()
    {
        var d = TranslateAs(MatterClusterMapper.DeviceTypeDimmablePlugInUnit,
            (MatterClusterMapper.ClusterOnOff, """{"0": true}"""),
            (MatterClusterMapper.ClusterLevelControl, """{"0": 127}"""));

        d.Should().BeOfType<OutletDevice>("a plug device type is an Outlet on both ladders, never a light");
    }

    [Fact]
    public void A_light_that_also_senses_occupancy_still_reports_as_a_light()
    {
        var d = TranslateAs(MatterClusterMapper.DeviceTypeOnOffLight,
            (MatterClusterMapper.ClusterOnOff, """{"0": true}"""),
            (MatterClusterMapper.ClusterOccupancySensing, """{"0": 1}"""));

        d.Should().BeOfType<LightDevice>().Which.IsOn.Should().BeTrue();
    }

    [Fact]
    public void A_button_remote_that_also_measures_temperature_still_reports_as_a_scene_controller()
    {
        var d = TranslateAs(MatterClusterMapper.DeviceTypeGenericSwitch,
            (MatterClusterMapper.ClusterSwitch, """{"65532": 0}"""),
            (MatterClusterMapper.ClusterTemperatureMeasurement, """{"0": 2100}"""));

        d.Should().BeOfType<SceneControllerDevice>();
    }

    [Fact]
    public void A_sleepy_thermostat_whose_cluster_has_not_answered_yet_still_reports_as_a_climate_device()
    {
        var d = TranslateAs(MatterClusterMapper.DeviceTypeThermostat,
            (MatterClusterMapper.ClusterRelativeHumidityMeasurement, """{"0": 4550}"""));

        d.Should().BeOfType<ClimateDevice>().Which.CurrentHumidity.Should().Be(45.5);
    }

    [Fact]
    public void The_target_temperature_read_back_names_the_setpoint_the_write_went_to()
    {
        var snapshot = new Dictionary<uint, string>
        {
            [MatterClusterMapper.ClusterThermostat] =
                """{"0": 2105, "17": 2400, "18": 2100, "28": 3, "65532": 3}""",
        };

        var write = MatterCommandTranslator.Translate(
            new DeviceCommand(DeviceType.Climate,
                [DeviceCommandValue.Number("climate.targetTemperature", 24.0)]),
            snapshot).Should().ContainSingle().Subject;
        var climate = MatterStateTranslator
            .Translate(Id, SourceId, "Test", snapshot, online: true, lastUpdateUtc: null)
            .Should().BeOfType<ClimateDevice>().Subject;

        write.AttributeId.Should().Be(0x0011u, "SystemMode 3 (Cool) on a dual-capable device");
        climate.TargetTemperature.Should().Be(24.0, "the read-back must name the setpoint the write went to");
    }

    private static LightDevice TranslateTypedColourLight(int colorMode, uint deviceTypeId) =>
        MatterStateTranslator.Translate(
                Guid.NewGuid(), "9:1", "Bulb",
                new Dictionary<uint, string>
                {
                    [MatterClusterMapper.ClusterOnOff] = """{"0": true}""",
                    [MatterClusterMapper.ClusterLevelControl] = """{"0": 127}""",
                    [MatterClusterMapper.ClusterColorControl] =
                        $$"""{"0": 0, "1": 254, "3": 20000, "4": 20000, "7": 250, "8": {{colorMode}}}""",
                },
                online: true, lastUpdateUtc: null, deviceTypeId: deviceTypeId)
            .Should().BeOfType<LightDevice>().Subject;

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void ColorTemperatureLight_ReportsColourTemperature_WhateverColorModeItIsIn(int colorMode)
    {
        var light = TranslateTypedColourLight(colorMode, MatterClusterMapper.DeviceTypeColorTemperatureLight);

        light.Color.Should().BeNull();
        light.ColorTemperature.Should().Be(4000);
        light.ColorMode.Should().Be("color_temp");
    }

    [Fact]
    public void ExtendedColorLight_InXyMode_ReportsItsColour()
    {
        var light = TranslateTypedColourLight(1, MatterClusterMapper.DeviceTypeExtendedColorLight);

        light.Color!.Model.Should().Be(ColorModel.Xy);
        light.ColorTemperature.Should().BeNull();
        light.ColorMode.Should().Be("xy");
    }
}
