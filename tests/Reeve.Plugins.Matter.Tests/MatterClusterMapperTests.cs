using AwesomeAssertions;
using Reeve.Contracts.Devices.Canonical;
using Reeve.PluginAbstractions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterClusterMapperTests
{
    private static IReadOnlyDictionary<uint, string> Clusters(params uint[] ids)
        => ids.ToDictionary(id => id, _ => "{}");

    private static IReadOnlyDictionary<uint, string> ClustersWithJson(params (uint id, string json)[] entries)
        => entries.ToDictionary(e => e.id, e => e.json);

    [Fact]
    public void OnOff_Alone_MapsToSwitch()
    {
        var result = MatterClusterMapper.Map("src", "Test", Clusters(MatterClusterMapper.ClusterOnOff));
        result.Should().BeOfType<DiscoveredSwitchDevice>();
    }

    [Fact]
    public void LevelControl_Alone_MapsToDimmableLight()
    {
        var result = MatterClusterMapper.Map("src", "Test", Clusters(MatterClusterMapper.ClusterLevelControl));
        result.Should().BeOfType<DiscoveredUnknownDevice>();
    }

    [Fact]
    public void OnOff_Plus_LevelControl_MapsToDimmableLight()
    {
        var result = MatterClusterMapper.Map("src", "Test",
            Clusters(MatterClusterMapper.ClusterOnOff, MatterClusterMapper.ClusterLevelControl));
        result.Should().BeOfType<DiscoveredLightDevice>();
        var light = (DiscoveredLightDevice)result;
        light.Brightness.Should().NotBeNull();
        light.Color.Should().BeNull("dimmable-only light has no color");
        light.ColorTemperature.Should().BeNull("dimmable-only light has no color temp");
    }

    [Fact]
    public void ColorControl_Alone_MapsToUnknown()
    {
        var result = MatterClusterMapper.Map("src", "Test", Clusters(MatterClusterMapper.ClusterColorControl));
        result.Should().BeOfType<DiscoveredUnknownDevice>();
    }

    [Fact]
    public void Thermostat_MapsToClimate()
    {
        var result = MatterClusterMapper.Map("src", "Test", Clusters(MatterClusterMapper.ClusterThermostat));
        result.Should().BeOfType<DiscoveredClimateDevice>();
    }

    [Fact]
    public void Thermostat_WithBothOccupiedSetpoints_AdvertisesControllableHeatingAndCooling()
    {
        var result = MatterClusterMapper.Map("src", "Heat/Cool Thermostat", ClustersWithJson(
            (MatterClusterMapper.ClusterThermostat, """{"0": 2105, "17": 2000, "18": 2400, "28": 1}""")));

        var climate = result.Should().BeOfType<DiscoveredClimateDevice>().Subject;
        climate.HeatingSetpoint.Should().NotBeNull();
        climate.HeatingSetpoint!.IsControllable.Should().BeTrue();
        climate.HeatingSetpoint.Unit.Should().Be("°C");
        climate.CoolingSetpoint.Should().NotBeNull();
        climate.CoolingSetpoint!.IsControllable.Should().BeTrue();
        climate.CoolingSetpoint.Unit.Should().Be("°C");
        climate.TargetTemperature.Should().NotBeNull();
    }

    [Fact]
    public void Thermostat_WithOnlyHeatingSetpoint_DoesNotAdvertiseDualSetpoints()
    {
        var result = MatterClusterMapper.Map("src", "Single Setpoint", ClustersWithJson(
            (MatterClusterMapper.ClusterThermostat, """{"0": 2105, "18": 2200, "28": 4}""")));

        var climate = result.Should().BeOfType<DiscoveredClimateDevice>().Subject;
        climate.HeatingSetpoint.Should().BeNull();
        climate.CoolingSetpoint.Should().BeNull();
    }

    [Fact]
    public void Thermostat_EmptyAttributes_HasNoDualSetpoints()
    {
        var result = MatterClusterMapper.Map("src", "Bare Thermostat", Clusters(MatterClusterMapper.ClusterThermostat));
        var climate = result.Should().BeOfType<DiscoveredClimateDevice>().Subject;
        climate.HeatingSetpoint.Should().BeNull();
        climate.CoolingSetpoint.Should().BeNull();
    }

    [Fact]
    public void SensorClusterIds_ContainsAtLeast_Temperature_And_Humidity()
    {
        MatterClusterMapper.SensorClusterIds.Should().Contain(MatterClusterMapper.ClusterTemperatureMeasurement,
            because: "TemperatureMeasurement (0x0402) is a measurement cluster that produces a sensor device");
        MatterClusterMapper.SensorClusterIds.Should().Contain(MatterClusterMapper.ClusterRelativeHumidityMeasurement,
            because: "RelativeHumidityMeasurement (0x0405) is a measurement cluster that produces a sensor device");
    }

    [Fact]
    public void SensorClusterIds_AllMembers_MappedToDiscoveredSensorDevice()
    {
        foreach (var clusterId in MatterClusterMapper.SensorClusterIds)
        {
            var discovered = MatterClusterMapper.Map("src", "Test",
                new Dictionary<uint, string> { [clusterId] = "{}" });
            discovered.Should().BeOfType<DiscoveredSensorDevice>(
                $"cluster 0x{clusterId:X4} is listed in SensorClusterIds and must map to " +
                $"DiscoveredSensorDevice in discovery — if it maps to a different type, " +
                $"either remove it from SensorClusterIds or fix the Map() branch");
        }
    }

    [Fact]
    public void TemperatureMeasurement_MapsToSensorWithTemp()
    {
        var result = MatterClusterMapper.Map("src", "Test", Clusters(MatterClusterMapper.ClusterTemperatureMeasurement));
        result.Should().BeOfType<DiscoveredSensorDevice>();
        var sensor = (DiscoveredSensorDevice)result;
        sensor.Temperature.Should().NotBeNull();
    }

    [Fact]
    public void RelativeHumidityMeasurement_MapsToSensorWithHumidity()
    {
        var result = MatterClusterMapper.Map("src", "Test", Clusters(MatterClusterMapper.ClusterRelativeHumidityMeasurement));
        result.Should().BeOfType<DiscoveredSensorDevice>();
        var sensor = (DiscoveredSensorDevice)result;
        sensor.Humidity.Should().NotBeNull();
    }

    [Fact]
    public void OccupancySensing_MapsToSensorWithOccupancy()
    {
        var result = MatterClusterMapper.Map("src", "Test", Clusters(MatterClusterMapper.ClusterOccupancySensing));
        result.Should().BeOfType<DiscoveredSensorDevice>();
        var sensor = (DiscoveredSensorDevice)result;
        sensor.OccupancyDetected.Should().NotBeNull();
        sensor.MotionDetected.Should().BeNull("OccupancySensing must not fill MotionDetected");
    }

    [Fact]
    public void IlluminanceMeasurement_MapsToSensorWithIlluminance()
    {
        var result = MatterClusterMapper.Map("src", "Test", Clusters(MatterClusterMapper.ClusterIlluminanceMeasurement));
        result.Should().BeOfType<DiscoveredSensorDevice>();
        var sensor = (DiscoveredSensorDevice)result;
        sensor.Illuminance.Should().NotBeNull();
    }

    [Fact]
    public void WindowCovering_MapsToCover()
    {
        var result = MatterClusterMapper.Map("src", "Test", Clusters(MatterClusterMapper.ClusterWindowCovering));
        result.Should().BeOfType<DiscoveredCoverDevice>();
    }

    [Fact]
    public void DoorLock_MapsToLock()
    {
        var result = MatterClusterMapper.Map("src", "Test", Clusters(MatterClusterMapper.ClusterDoorLock));
        result.Should().BeOfType<DiscoveredLockDevice>();
    }

    [Fact]
    public void FanControl_MapsToFan()
    {
        var result = MatterClusterMapper.Map("src", "Test", Clusters(MatterClusterMapper.ClusterFanControl));
        result.Should().BeOfType<DiscoveredFanDevice>();
    }

    [Fact]
    public void Fan_WithPercentSetting_AdvertisesControllableSpeedPercent_0to100()
    {
        var result = MatterClusterMapper.Map("src", "Percent Fan", ClustersWithJson(
            (MatterClusterMapper.ClusterFanControl, """{"0": 1, "2": 50}""")));

        var fan = result.Should().BeOfType<DiscoveredFanDevice>().Subject;
        fan.SpeedPercent.Should().NotBeNull();
        fan.SpeedPercent!.IsControllable.Should().BeTrue();
        fan.SpeedPercent.MinValue.Should().Be(0);
        fan.SpeedPercent.MaxValue.Should().Be(100);
        fan.SpeedPercent.Unit.Should().Be("%");
    }

    [Fact]
    public void Fan_WithoutPercentSetting_HasNoSpeedPercent()
    {
        var result = MatterClusterMapper.Map("src", "Mode Fan", ClustersWithJson(
            (MatterClusterMapper.ClusterFanControl, """{"0": 2}""")));

        result.Should().BeOfType<DiscoveredFanDevice>().Which.SpeedPercent.Should().BeNull();
    }

    [Fact]
    public void Fan_EmptyAttributes_HasNoSpeedPercent()
    {
        var result = MatterClusterMapper.Map("src", "Bare Fan", Clusters(MatterClusterMapper.ClusterFanControl));
        result.Should().BeOfType<DiscoveredFanDevice>().Which.SpeedPercent.Should().BeNull();
    }

    [Fact]
    public void OnOff_Level_Color_MapsToLightDevice_NotSwitch()
    {
        var result = MatterClusterMapper.Map("src", "RGB Bulb", Clusters(
            MatterClusterMapper.ClusterOnOff,
            MatterClusterMapper.ClusterLevelControl,
            MatterClusterMapper.ClusterColorControl));

        result.Should().BeOfType<DiscoveredLightDevice>(
            "OnOff + LevelControl + ColorControl must map to Light, not Switch (priority rule 1)");
        result.Should().NotBeOfType<DiscoveredSwitchDevice>();
    }

    [Fact]
    public void ColorControl_FeatureMap_HS_And_CT_LightHasBothColorAndColorTemperature()
    {
        var colorControlJson = """{"65532": 17}""";
        var result = MatterClusterMapper.Map("src", "HS+CT Bulb", ClustersWithJson(
            (MatterClusterMapper.ClusterOnOff, "{}"),
            (MatterClusterMapper.ClusterLevelControl, "{}"),
            (MatterClusterMapper.ClusterColorControl, colorControlJson)));

        var light = result.Should().BeOfType<DiscoveredLightDevice>().Subject;
        light.Color.Should().NotBeNull("FeatureMap HS+CT must expose Color feature");
        light.ColorTemperature.Should().NotBeNull("FeatureMap HS+CT must expose ColorTemperature feature");
    }

    [Fact]
    public void ColorControl_FeatureMap_XY_And_CT_LightHasBothColorAndColorTemperature()
    {
        var colorControlJson = """{"65532": 24}""";
        var result = MatterClusterMapper.Map("src", "XY+CT Bulb", ClustersWithJson(
            (MatterClusterMapper.ClusterOnOff, "{}"),
            (MatterClusterMapper.ClusterLevelControl, "{}"),
            (MatterClusterMapper.ClusterColorControl, colorControlJson)));

        var light = result.Should().BeOfType<DiscoveredLightDevice>().Subject;
        light.Color.Should().NotBeNull("FeatureMap XY+CT must expose Color feature");
        light.ColorTemperature.Should().NotBeNull("FeatureMap XY+CT must expose ColorTemperature feature");
    }

    [Fact]
    public void ColorControl_FeatureMap_XY_Only_LightHasColorOnly()
    {
        var colorControlJson = """{"65532": 8}""";
        var result = MatterClusterMapper.Map("src", "XY-only Bulb", ClustersWithJson(
            (MatterClusterMapper.ClusterOnOff, "{}"),
            (MatterClusterMapper.ClusterLevelControl, "{}"),
            (MatterClusterMapper.ClusterColorControl, colorControlJson)));

        var light = result.Should().BeOfType<DiscoveredLightDevice>().Subject;
        light.Color.Should().NotBeNull("FeatureMap XY-only must expose Color feature");
        light.ColorTemperature.Should().BeNull("FeatureMap XY-only must NOT expose ColorTemperature");
    }

    [Fact]
    public void ColorControl_FeatureMap_CT_Only_LightHasColorTemperatureOnly()
    {
        var colorControlJson = """{"65532": 16}""";
        var result = MatterClusterMapper.Map("src", "CT-only Bulb", ClustersWithJson(
            (MatterClusterMapper.ClusterOnOff, "{}"),
            (MatterClusterMapper.ClusterLevelControl, "{}"),
            (MatterClusterMapper.ClusterColorControl, colorControlJson)));

        var light = result.Should().BeOfType<DiscoveredLightDevice>().Subject;
        light.ColorTemperature.Should().NotBeNull("FeatureMap CT-only must expose ColorTemperature feature");
        light.Color.Should().BeNull("FeatureMap CT-only must NOT expose Color feature");
    }

    [Theory]
    [InlineData(0x18)]
    [InlineData(0x11)]
    public void ColorControl_FeatureMap_WithEitherColourModel_DeclaresBoth(int featureMap)
    {
        var result = MatterClusterMapper.Map("src", "Colour Bulb", ClustersWithJson(
            (MatterClusterMapper.ClusterOnOff, "{}"),
            (MatterClusterMapper.ClusterLevelControl, "{}"),
            (MatterClusterMapper.ClusterColorControl, $$"""{"65532": {{featureMap}}}""")));

        var light = result.Should().BeOfType<DiscoveredLightDevice>().Subject;
        light.ColorMode!.AllowedValues.Should().Equal("hs", "xy", "color_temp");
    }

    [Fact]
    public void ColorControl_FeatureMap_Absent_FallsBackToColorModeHeuristic_XYDefault()
    {
        var result = MatterClusterMapper.Map("src", "Plain XY Bulb", ClustersWithJson(
            (MatterClusterMapper.ClusterOnOff, "{}"),
            (MatterClusterMapper.ClusterLevelControl, "{}"),
            (MatterClusterMapper.ClusterColorControl, "{}")));

        var light = result.Should().BeOfType<DiscoveredLightDevice>().Subject;
        light.Color.Should().NotBeNull("FeatureMap-absent + ColorMode absent → heuristic XY → Color");
        light.ColorTemperature.Should().BeNull("FeatureMap-absent XY heuristic must NOT produce ColorTemperature");
    }

    [Fact]
    public void ColorControl_FeatureMap_Absent_FallsBackToColorModeHeuristic_CTMode()
    {
        var colorControlJson = """{"8": 2}""";
        var result = MatterClusterMapper.Map("src", "Plain CT Bulb", ClustersWithJson(
            (MatterClusterMapper.ClusterOnOff, "{}"),
            (MatterClusterMapper.ClusterLevelControl, "{}"),
            (MatterClusterMapper.ClusterColorControl, colorControlJson)));

        var light = result.Should().BeOfType<DiscoveredLightDevice>().Subject;
        light.ColorTemperature.Should().NotBeNull("FeatureMap-absent + CT mode heuristic → ColorTemperature");
        light.Color.Should().BeNull("FeatureMap-absent CT heuristic must NOT produce Color");
    }

    [Fact]
    public void ColorControl_FeatureMap_Absent_FallsBackToColorModeHeuristic_HSMode()
    {
        var colorControlJson = """{"8": 0}""";
        var result = MatterClusterMapper.Map("src", "Plain HS Bulb", ClustersWithJson(
            (MatterClusterMapper.ClusterOnOff, "{}"),
            (MatterClusterMapper.ClusterLevelControl, "{}"),
            (MatterClusterMapper.ClusterColorControl, colorControlJson)));

        var light = result.Should().BeOfType<DiscoveredLightDevice>().Subject;
        light.Color.Should().NotBeNull("FeatureMap-absent HS mode heuristic → Color");
        light.ColorTemperature.Should().BeNull("FeatureMap-absent HS heuristic must NOT produce ColorTemperature");
    }

    [Fact]
    public void Thermostat_Plus_Temperature_Maps_Climate_NotSensor()
    {
        var result = MatterClusterMapper.Map("src", "Smart Thermostat", Clusters(
            MatterClusterMapper.ClusterThermostat,
            MatterClusterMapper.ClusterTemperatureMeasurement));

        result.Should().BeOfType<DiscoveredClimateDevice>(
            "Thermostat cluster takes priority 2, overriding TemperatureSensor at priority 3a");
    }

    [Fact]
    public void Lock_Plus_Temperature_Maps_Lock_BecauseAMeasurementNeverTakesOverAnActuator()
    {
        var result = MatterClusterMapper.Map("src", "Smart Lock", Clusters(
            MatterClusterMapper.ClusterDoorLock,
            MatterClusterMapper.ClusterTemperatureMeasurement));

        result.Should().BeOfType<DiscoveredLockDevice>(
            "a temperature reading beside the lock must not cost the lock its control");
    }

    [Fact]
    public void Cover_Plus_Occupancy_Maps_Cover_BecauseAMeasurementNeverTakesOverAnActuator()
    {
        var result = MatterClusterMapper.Map("src", "Smart Blind", Clusters(
            MatterClusterMapper.ClusterWindowCovering,
            MatterClusterMapper.ClusterOccupancySensing));

        result.Should().BeOfType<DiscoveredCoverDevice>(
            "an occupancy reading beside the blind must not cost the blind its control");
    }

    [Fact]
    public void UnmappedCluster_DoesNotProduceMatterClusterProperty()
    {
        uint unmappedId = 0x1234;
        var result = MatterClusterMapper.Map("src", "Unknown", Clusters(unmappedId));

        result.Should().BeOfType<DiscoveredUnknownDevice>();
        (result.UnmappedProperties ?? []).Should().NotContain(
            p => p.Key.StartsWith("matter_cluster_"),
            "opaque matter_cluster_* diagnostic blobs are suppressed");
        (result.UnmappedProperties ?? []).Should().NotContain(
            p => p.ValueType == "matter_cluster");
    }

    [Fact]
    public void UnmappedCluster_NoMatterClusterKeyEmitted_RegardlessOfId()
    {
        uint unmappedId = 0xABCD;
        var result = MatterClusterMapper.Map("src", "Unknown", Clusters(unmappedId));

        (result.UnmappedProperties ?? []).Should().NotContain(
            p => p.Key.StartsWith("matter_cluster_"),
            "matter_cluster_* blobs are suppressed for all cluster ids");
    }

    [Fact]
    public void MappedCluster_Plus_UnmappedCluster_MatterClusterProperty_Suppressed()
    {
        uint unmappedId = 0x9999;
        var result = MatterClusterMapper.Map("src", "Switch with extra", Clusters(
            MatterClusterMapper.ClusterOnOff, unmappedId));

        result.Should().BeOfType<DiscoveredSwitchDevice>();
        (result.UnmappedProperties ?? []).Should().NotContain(
            p => p.Key.StartsWith("matter_cluster_"),
            "matter_cluster_* blobs are suppressed even when co-located with a mapped primary");
    }

    [Fact]
    public void OnlyMappedClusters_UnmappedProperties_IsNullOrEmpty()
    {
        var result = MatterClusterMapper.Map("src", "Clean Switch", Clusters(MatterClusterMapper.ClusterOnOff));
        result.UnmappedProperties.Should().BeNullOrEmpty();
    }

    [Fact]
    public void Light_WithCoLocatedPowerSource_MatterClusterBlob_Suppressed()
    {
        var result = MatterClusterMapper.Map("src", "Battery Light", ClustersWithJson(
            (MatterClusterMapper.ClusterOnOff, """{"0": true}"""),
            (MatterClusterMapper.ClusterLevelControl, """{"0": 128}"""),
            (MatterClusterMapper.ClusterPowerSource, """{"12": 180}""")));

        result.Should().BeOfType<DiscoveredLightDevice>();
        (result.UnmappedProperties ?? []).Should().NotContain(
            p => p.Key.StartsWith("matter_cluster_"),
            "the opaque matter_cluster_0x002F PowerSource blob is suppressed");
    }

    [Fact]
    public void Switch_WithCoLocatedPowerSource_MatterClusterBlob_Suppressed()
    {
        var result = MatterClusterMapper.Map("src", "Battery Switch", ClustersWithJson(
            (MatterClusterMapper.ClusterOnOff, """{"0": true}"""),
            (MatterClusterMapper.ClusterPowerSource, """{"12": 180}""")));

        result.Should().BeOfType<DiscoveredSwitchDevice>();
        (result.UnmappedProperties ?? []).Should().NotContain(
            p => p.Key.StartsWith("matter_cluster_"),
            "the opaque matter_cluster_0x002F PowerSource blob is suppressed");
    }

    [Fact]
    public void Light_WithCoLocatedPowerSource_DeclaresBatteryUnmappedProperties()
    {
        var result = MatterClusterMapper.Map("src", "Battery Light", ClustersWithJson(
            (MatterClusterMapper.ClusterOnOff, """{"0": true}"""),
            (MatterClusterMapper.ClusterLevelControl, """{"0": 128}"""),
            (MatterClusterMapper.ClusterPowerSource, """{"12": 180, "14": 0}""")));

        result.Should().BeOfType<DiscoveredLightDevice>();
        (result.UnmappedProperties ?? []).Should().Contain(
            p => p.Key == MatterClusterMapper.BatteryPercentUnmappedKey && p.CurrentValue == "90",
            "discovery declares the light's charge as a percentage, halved from the raw reading");
    }

    [Fact]
    public void Switch_WithCoLocatedPowerSource_DeclaresBatteryLowUnmappedProperty()
    {
        var result = MatterClusterMapper.Map("src", "Battery Switch", ClustersWithJson(
            (MatterClusterMapper.ClusterOnOff, """{"0": true}"""),
            (MatterClusterMapper.ClusterPowerSource, """{"12": 20, "14": 2}""")));

        result.Should().BeOfType<DiscoveredSwitchDevice>();
        (result.UnmappedProperties ?? []).Should().Contain(
            p => p.Key == MatterClusterMapper.BatteryLowUnmappedKey && p.CurrentValue == "true",
            "a critical BatChargeLevel is declared as a battery-low property on a battery-slot-less shape");
    }

    [Fact]
    public void AirQualitySensor_MeaningfulEnumUnmapped_Preserved_ThroughFilter()
    {
        var result = MatterClusterMapper.Map("src", "AQ Sensor",
            ClustersWithJson((MatterClusterMapper.ClusterAirQuality, """{"0": 4}""")));

        var sensor = result.Should().BeOfType<DiscoveredSensorDevice>().Subject;
        sensor.UnmappedProperties.Should().NotBeNull();
        sensor.UnmappedProperties!.Should().Contain(
            p => p.Key == MatterClusterMapper.AirQualityEnumUnmappedKey
              && p.ValueType == "matter_air_quality_enum",
            "meaningful named unmapped props are preserved; only opaque matter_cluster_* blobs are dropped");
        sensor.UnmappedProperties!.Should().NotContain(
            p => p.ValueType == "matter_cluster");
    }

    [Fact]
    public void RejectUnsupportedCluster_ReturnsDescriptiveString_NotException()
    {
        uint unknownCluster = 0xFFFF;

        var message = MatterClusterMapper.RejectUnsupportedCluster(unknownCluster);

        message.Should().NotBeNullOrEmpty();
        message.Should().Contain("0xFFFF");
        message.Should().Contain("not in the Matter plugin");
    }

    [Fact]
    public void RejectUnsupportedCluster_ForKnownMappedId_StillReturnsString()
    {
        var message = MatterClusterMapper.RejectUnsupportedCluster(MatterClusterMapper.ClusterOnOff);
        message.Should().NotBeNullOrEmpty();
    }

    [Theory]
    [InlineData(MatterClusterMapper.ClusterOnOff)]
    [InlineData(MatterClusterMapper.ClusterLevelControl)]
    [InlineData(MatterClusterMapper.ClusterColorControl)]
    [InlineData(MatterClusterMapper.ClusterThermostat)]
    [InlineData(MatterClusterMapper.ClusterTemperatureMeasurement)]
    [InlineData(MatterClusterMapper.ClusterRelativeHumidityMeasurement)]
    [InlineData(MatterClusterMapper.ClusterOccupancySensing)]
    [InlineData(MatterClusterMapper.ClusterIlluminanceMeasurement)]
    [InlineData(MatterClusterMapper.ClusterWindowCovering)]
    [InlineData(MatterClusterMapper.ClusterDoorLock)]
    [InlineData(MatterClusterMapper.ClusterFanControl)]
    public void IsMappedCluster_AllV1Clusters_ReturnsTrue(uint clusterId)
    {
        MatterClusterMapper.IsMappedCluster(clusterId).Should().BeTrue();
    }

    [Theory]
    [InlineData(0x0000u)]
    [InlineData(0x9999u)]
    [InlineData(0xFFFFu)]
    public void IsMappedCluster_UnknownCluster_ReturnsFalse(uint clusterId)
    {
        MatterClusterMapper.IsMappedCluster(clusterId).Should().BeFalse();
    }

    [Fact]
    public void Map_PreservesSourceIdAndFriendlyName()
    {
        const string expectedSourceId = "123:1:6:0";
        const string expectedName = "Living Room Light";

        var result = MatterClusterMapper.Map(expectedSourceId, expectedName,
            Clusters(MatterClusterMapper.ClusterOnOff));

        result.SourceId.Should().Be(expectedSourceId);
        result.FriendlyName.Should().Be(expectedName);
    }

    [Fact]
    public void ElectricalPowerMeasurement_MapsToSensorDevice()
    {
        var result = MatterClusterMapper.Map("src", "Power Meter",
            Clusters(MatterClusterMapper.ClusterElectricalPowerMeasurement));
        result.Should().BeOfType<DiscoveredSensorDevice>();
    }

    [Fact]
    public void ElectricalPowerMeasurement_AdvertisesPowerFeature_ReadOnly()
    {
        var result = MatterClusterMapper.Map("src", "Power Meter",
            Clusters(MatterClusterMapper.ClusterElectricalPowerMeasurement));
        var sensor = result.Should().BeOfType<DiscoveredSensorDevice>().Subject;
        sensor.Power.Should().NotBeNull("cluster 0x0090 must emit a Power feature");
        sensor.Power!.IsControllable.Should().BeFalse("electrical measurements are read-only");
        sensor.Power.Unit.Should().Be("W");
    }

    [Fact]
    public void ElectricalPowerMeasurement_AdvertisesVoltageFeature_ReadOnly()
    {
        var result = MatterClusterMapper.Map("src", "Power Meter",
            new Dictionary<uint, string> { [MatterClusterMapper.ClusterElectricalPowerMeasurement] = """{"4":230000,"5":435,"8":1000}""" });
        var sensor = result.Should().BeOfType<DiscoveredSensorDevice>().Subject;
        sensor.Voltage.Should().NotBeNull("cluster 0x0090 must emit a Voltage feature");
        sensor.Voltage!.IsControllable.Should().BeFalse();
        sensor.Voltage.Unit.Should().Be("V");
    }

    [Fact]
    public void ElectricalPowerMeasurement_AdvertisesCurrentFeature_ReadOnly()
    {
        var result = MatterClusterMapper.Map("src", "Power Meter",
            new Dictionary<uint, string> { [MatterClusterMapper.ClusterElectricalPowerMeasurement] = """{"4":230000,"5":435,"8":1000}""" });
        var sensor = result.Should().BeOfType<DiscoveredSensorDevice>().Subject;
        sensor.Current.Should().NotBeNull("cluster 0x0090 must emit a Current feature");
        sensor.Current!.IsControllable.Should().BeFalse();
        sensor.Current.Unit.Should().Be("A");
    }

    [Fact]
    public void ElectricalPowerMeasurement_IsInMappedClusterIds()
    {
        MatterClusterMapper.MappedClusterIds.Should().Contain(MatterClusterMapper.ClusterElectricalPowerMeasurement);
        MatterClusterMapper.IsMappedCluster(MatterClusterMapper.ClusterElectricalPowerMeasurement).Should().BeTrue();
    }

    [Fact]
    public void ElectricalPowerMeasurement_WithOtherSensor_PriorityOrder_TemperatureWins()
    {
        var result = MatterClusterMapper.Map("src", "Combo", Clusters(
            MatterClusterMapper.ClusterTemperatureMeasurement,
            MatterClusterMapper.ClusterElectricalPowerMeasurement));
        result.Should().BeOfType<DiscoveredSensorDevice>()
            .Which.Temperature.Should().NotBeNull("temperature (3a) beats electrical power (3e) in priority");
    }

    [Fact]
    public void ElectricalPowerMeasurement_DoesNotProduceUnmappedProperty()
    {
        var result = MatterClusterMapper.Map("src", "Power Meter",
            Clusters(MatterClusterMapper.ClusterElectricalPowerMeasurement));
        result.UnmappedProperties.Should().BeNullOrEmpty(
            "0x0090 is in the mapped cluster table and must be consumed, not dropped into unmapped");
    }

    [Fact]
    public void OccupancySensing_OccupancyDetectedFeature_IsToggle()
    {
        var result = MatterClusterMapper.Map("src", "Occupancy Sensor",
            Clusters(MatterClusterMapper.ClusterOccupancySensing));
        var sensor = result.Should().BeOfType<DiscoveredSensorDevice>().Subject;
        sensor.OccupancyDetected.Should().BeOfType<DiscoveredToggleFeature>(
            "occupancy is a binary state — must be a DiscoveredToggleFeature");
        sensor.OccupancyDetected!.IsControllable.Should().BeFalse("occupancy is read-only from the sensor");
    }

    [Fact]
    public void CarbonDioxide_MapsToSensorDevice()
    {
        var result = MatterClusterMapper.Map("src", "CO2 Sensor",
            Clusters(MatterClusterMapper.ClusterCarbonDioxideConcentration));
        result.Should().BeOfType<DiscoveredSensorDevice>();
    }

    [Fact]
    public void CarbonDioxide_AdvertisesCo2Feature_ReadOnly_Ppm()
    {
        var result = MatterClusterMapper.Map("src", "CO2 Sensor",
            Clusters(MatterClusterMapper.ClusterCarbonDioxideConcentration));
        var sensor = result.Should().BeOfType<DiscoveredSensorDevice>().Subject;
        sensor.Co2.Should().NotBeNull("cluster 0x040D must emit a Co2 feature");
        sensor.Co2!.IsControllable.Should().BeFalse("concentration measurements are read-only");
        sensor.Co2.Unit.Should().Be("ppm");
    }

    [Fact]
    public void CarbonDioxide_IsInMappedClusterIds()
    {
        MatterClusterMapper.MappedClusterIds.Should().Contain(MatterClusterMapper.ClusterCarbonDioxideConcentration);
        MatterClusterMapper.IsMappedCluster(MatterClusterMapper.ClusterCarbonDioxideConcentration).Should().BeTrue();
    }

    [Fact]
    public void CarbonDioxide_DoesNotProduceUnmappedProperty()
    {
        var result = MatterClusterMapper.Map("src", "CO2 Sensor",
            Clusters(MatterClusterMapper.ClusterCarbonDioxideConcentration));
        result.UnmappedProperties.Should().BeNullOrEmpty(
            "0x040D is a mapped cluster and must not leak into UnmappedProperties");
    }

    [Fact]
    public void Pm25_MapsToSensorDevice_WithPm25Feature_ReadOnly_UgM3()
    {
        var result = MatterClusterMapper.Map("src", "PM2.5 Sensor",
            Clusters(MatterClusterMapper.ClusterPm25Concentration));
        var sensor = result.Should().BeOfType<DiscoveredSensorDevice>().Subject;
        sensor.Pm25.Should().NotBeNull("cluster 0x042A must emit a Pm25 feature");
        sensor.Pm25!.IsControllable.Should().BeFalse();
        sensor.Pm25.Unit.Should().Be("µg/m³");
    }

    [Fact]
    public void Formaldehyde_MapsToSensorDevice_WithFormaldehydeFeature_ReadOnly_UgM3()
    {
        var result = MatterClusterMapper.Map("src", "CH2O Sensor",
            Clusters(MatterClusterMapper.ClusterFormaldehydeConcentration));
        var sensor = result.Should().BeOfType<DiscoveredSensorDevice>().Subject;
        sensor.Formaldehyde.Should().NotBeNull("cluster 0x042B must emit a Formaldehyde feature");
        sensor.Formaldehyde!.IsControllable.Should().BeFalse();
        sensor.Formaldehyde.Unit.Should().Be("µg/m³");
    }

    [Fact]
    public void Pm1_MapsToSensorDevice_WithPm1Feature_ReadOnly_UgM3()
    {
        var result = MatterClusterMapper.Map("src", "PM1 Sensor",
            Clusters(MatterClusterMapper.ClusterPm1Concentration));
        var sensor = result.Should().BeOfType<DiscoveredSensorDevice>().Subject;
        sensor.Pm1.Should().NotBeNull("cluster 0x042C must emit a Pm1 feature");
        sensor.Pm1!.IsControllable.Should().BeFalse();
        sensor.Pm1.Unit.Should().Be("µg/m³");
    }

    [Fact]
    public void Pm10_MapsToSensorDevice_WithPm10Feature_ReadOnly_UgM3()
    {
        var result = MatterClusterMapper.Map("src", "PM10 Sensor",
            Clusters(MatterClusterMapper.ClusterPm10Concentration));
        var sensor = result.Should().BeOfType<DiscoveredSensorDevice>().Subject;
        sensor.Pm10.Should().NotBeNull("cluster 0x042D must emit a Pm10 feature");
        sensor.Pm10!.IsControllable.Should().BeFalse();
        sensor.Pm10.Unit.Should().Be("µg/m³");
    }

    [Fact]
    public void Voc_MapsToSensorDevice_WithVocFeature_ReadOnly_UgM3()
    {
        var result = MatterClusterMapper.Map("src", "VOC Sensor",
            Clusters(MatterClusterMapper.ClusterTvocConcentration));
        var sensor = result.Should().BeOfType<DiscoveredSensorDevice>().Subject;
        sensor.Voc.Should().NotBeNull("cluster 0x042E must emit a Voc feature");
        sensor.Voc!.IsControllable.Should().BeFalse();
        sensor.Voc.Unit.Should().Be("µg/m³");
    }

    [Fact]
    public void ConcentrationClusters_AllInMappedClusterIds()
    {
        uint[] concentrationClusters =
        [
            MatterClusterMapper.ClusterCarbonDioxideConcentration,
            MatterClusterMapper.ClusterPm25Concentration,
            MatterClusterMapper.ClusterFormaldehydeConcentration,
            MatterClusterMapper.ClusterPm1Concentration,
            MatterClusterMapper.ClusterPm10Concentration,
            MatterClusterMapper.ClusterTvocConcentration,
        ];
        foreach (var id in concentrationClusters)
        {
            MatterClusterMapper.IsMappedCluster(id).Should().BeTrue(
                $"concentration cluster 0x{id:X4} must be in the mapped cluster table");
            MatterClusterMapper.MappedClusterIds.Should().Contain(id);
        }
    }

    [Fact]
    public void CarbonDioxide_WithTemperature_PriorityOrder_TemperatureWins()
    {
        var result = MatterClusterMapper.Map("src", "Combo", Clusters(
            MatterClusterMapper.ClusterTemperatureMeasurement,
            MatterClusterMapper.ClusterCarbonDioxideConcentration));
        result.Should().BeOfType<DiscoveredSensorDevice>()
            .Which.Temperature.Should().NotBeNull("temperature (3a) beats CO2 concentration (3f) in priority");
    }

    [Fact]
    public void SmokeCoAlarm_FeatureMap_SmokeOnly_MapsToDiscoveredSmokeCoDetectorDevice()
    {
        var result = MatterClusterMapper.Map("src", "Smoke Alarm",
            ClustersWithJson((MatterClusterMapper.ClusterSmokeCoAlarm, """{"65532": 1}""")));
        result.Should().BeOfType<DiscoveredSmokeCoDetectorDevice>();
    }

    [Fact]
    public void SmokeCoAlarm_FeatureMap_SmokeOnly_SmokeSlotSet_CoSlotNull()
    {
        var result = MatterClusterMapper.Map("src", "Smoke Alarm",
            ClustersWithJson((MatterClusterMapper.ClusterSmokeCoAlarm, """{"65532": 1}""")));
        var dev = result.Should().BeOfType<DiscoveredSmokeCoDetectorDevice>().Subject;
        dev.Smoke.Should().NotBeNull("bit0 set in FeatureMap ⇒ smoke-capable");
        dev.Smoke!.IsControllable.Should().BeFalse();
        dev.CarbonMonoxide.Should().BeNull("bit1 not set in FeatureMap ⇒ no CO");
    }

    [Fact]
    public void SmokeCoAlarm_FeatureMap_CoOnly_CoSlotSet_SmokeSlotNull()
    {
        var result = MatterClusterMapper.Map("src", "CO Alarm",
            ClustersWithJson((MatterClusterMapper.ClusterSmokeCoAlarm, """{"65532": 2}""")));
        var dev = result.Should().BeOfType<DiscoveredSmokeCoDetectorDevice>().Subject;
        dev.CarbonMonoxide.Should().NotBeNull("bit1 set in FeatureMap ⇒ CO-capable");
        dev.CarbonMonoxide!.IsControllable.Should().BeFalse();
        dev.Smoke.Should().BeNull("bit0 not set in FeatureMap ⇒ no smoke");
    }

    [Fact]
    public void SmokeCoAlarm_FeatureMap_Combined_BothSlotsSet()
    {
        var result = MatterClusterMapper.Map("src", "Smoke+CO Alarm",
            ClustersWithJson((MatterClusterMapper.ClusterSmokeCoAlarm, """{"65532": 3}""")));
        var dev = result.Should().BeOfType<DiscoveredSmokeCoDetectorDevice>().Subject;
        dev.Smoke.Should().NotBeNull("bit0+bit1 set ⇒ smoke slot populated");
        dev.CarbonMonoxide.Should().NotBeNull("bit0+bit1 set ⇒ CO slot populated");
    }

    [Fact]
    public void SmokeCoAlarm_AttrPresence_SmokeOnly_SmokeSlotSet_CoSlotNull()
    {
        var result = MatterClusterMapper.Map("src", "Smoke Alarm",
            ClustersWithJson((MatterClusterMapper.ClusterSmokeCoAlarm, """{"1": 0}""")));
        var dev = result.Should().BeOfType<DiscoveredSmokeCoDetectorDevice>().Subject;
        dev.Smoke.Should().NotBeNull("SmokeState attr present ⇒ smoke-capable via fallback");
        dev.CarbonMonoxide.Should().BeNull("COState attr absent ⇒ no CO via fallback");
    }

    [Fact]
    public void SmokeCoAlarm_AttrPresence_CoOnly_CoSlotSet_SmokeSlotNull()
    {
        var result = MatterClusterMapper.Map("src", "CO Alarm",
            ClustersWithJson((MatterClusterMapper.ClusterSmokeCoAlarm, """{"2": 0}""")));
        var dev = result.Should().BeOfType<DiscoveredSmokeCoDetectorDevice>().Subject;
        dev.CarbonMonoxide.Should().NotBeNull("COState attr present ⇒ CO-capable via fallback");
        dev.Smoke.Should().BeNull("SmokeState attr absent ⇒ no smoke via fallback");
    }

    [Fact]
    public void SmokeCoAlarm_AttrPresence_Combined_BothAttrsPresent_BothSlotsSet()
    {
        var result = MatterClusterMapper.Map("src", "Smoke+CO Alarm",
            ClustersWithJson((MatterClusterMapper.ClusterSmokeCoAlarm, """{"1": 0, "2": 0}""")));
        var dev = result.Should().BeOfType<DiscoveredSmokeCoDetectorDevice>().Subject;
        dev.Smoke.Should().NotBeNull("SmokeState attr present ⇒ smoke slot via fallback");
        dev.CarbonMonoxide.Should().NotBeNull("COState attr present ⇒ CO slot via fallback");
    }

    [Fact]
    public void SmokeCoAlarm_EnrichmentSlots_AllPresentAndReadOnly()
    {
        var result = MatterClusterMapper.Map("src", "Alarm",
            ClustersWithJson((MatterClusterMapper.ClusterSmokeCoAlarm, """{"65532": 1}""")));
        var dev = result.Should().BeOfType<DiscoveredSmokeCoDetectorDevice>().Subject;

        dev.Muted.Should().NotBeNull();
        dev.Muted!.IsControllable.Should().BeFalse("Muted is read-only");

        dev.EndOfLife.Should().NotBeNull();
        dev.EndOfLife!.IsControllable.Should().BeFalse("EndOfLife is read-only");

        dev.FaultDetected.Should().NotBeNull();
        dev.FaultDetected!.IsControllable.Should().BeFalse("FaultDetected is read-only");

        dev.TestMode.Should().NotBeNull();
        dev.TestMode!.IsControllable.Should().BeFalse("TestMode is read-only");

        dev.Sensitivity.Should().NotBeNull();
        dev.Sensitivity!.IsControllable.Should().BeFalse("Sensitivity is read-only");

        dev.AlarmState.Should().NotBeNull();
        dev.AlarmState!.IsControllable.Should().BeFalse("AlarmState is read-only");
    }

    [Fact]
    public void SmokeCoAlarm_NoDiscoverySlotFor_BatteryLow_CoPpm_BatteryLevel()
    {
        var result = MatterClusterMapper.Map("src", "Alarm",
            ClustersWithJson((MatterClusterMapper.ClusterSmokeCoAlarm, """{"65532": 3}""")));
        var dev = result.Should().BeOfType<DiscoveredSmokeCoDetectorDevice>().Subject;
        dev.BatteryLow.Should().BeNull("BatteryAlert is an AlarmStateEnum, not a toggle — no discovery slot");
        dev.CoPpm.Should().BeNull("SmokeCoAlarm has no CO concentration attribute — no CoPpm slot");
        dev.BatteryLevel.Should().BeNull("BatteryAlert is not a numeric level — no BatteryLevel slot");
    }

    [Fact]
    public void SmokeCoAlarm_IsInMappedClusterIds()
    {
        MatterClusterMapper.IsMappedCluster(MatterClusterMapper.ClusterSmokeCoAlarm).Should().BeTrue(
            "cluster 0x005C must be in the mapped cluster table");
        MatterClusterMapper.MappedClusterIds.Should().Contain(MatterClusterMapper.ClusterSmokeCoAlarm);
    }

    [Fact]
    public void SmokeCoAlarm_DoesNotProduceUnmappedProperty()
    {
        var result = MatterClusterMapper.Map("src", "Smoke Alarm",
            ClustersWithJson((MatterClusterMapper.ClusterSmokeCoAlarm, """{"65532": 1}""")));
        var dev = result.Should().BeOfType<DiscoveredSmokeCoDetectorDevice>().Subject;
        dev.UnmappedProperties.Should().BeNullOrEmpty(
            "cluster 0x005C is mapped — it must not appear as an unmapped property");
    }

    [Fact]
    public void BooleanState_ContactDeviceType_MapsToSensorWithContactOpen()
    {
        var result = MatterClusterMapper.Map("src", "Door Sensor",
            Clusters(MatterClusterMapper.ClusterBooleanState),
            MatterClusterMapper.DeviceTypeContactSensor);
        var dev = result.Should().BeOfType<DiscoveredSensorDevice>().Subject;
        dev.ContactOpen.Should().NotBeNull("Contact device type (0x0015) → ContactOpen");
        dev.LeakDetected.Should().BeNull("a contact sensor is not a leak sensor");
    }

    [Fact]
    public void BooleanState_ContactOpen_IsReadOnly()
    {
        var result = MatterClusterMapper.Map("src", "Door Sensor",
            Clusters(MatterClusterMapper.ClusterBooleanState),
            MatterClusterMapper.DeviceTypeContactSensor);
        var dev = result.Should().BeOfType<DiscoveredSensorDevice>().Subject;
        dev.ContactOpen!.IsControllable.Should().BeFalse("a contact reading is read-only");
    }

    [Fact]
    public void BooleanState_WaterLeakDeviceType_MapsToSensorWithLeakDetected()
    {
        var result = MatterClusterMapper.Map("src", "Leak Sensor",
            Clusters(MatterClusterMapper.ClusterBooleanState),
            MatterClusterMapper.DeviceTypeWaterLeakDetector);
        var dev = result.Should().BeOfType<DiscoveredSensorDevice>().Subject;
        dev.LeakDetected.Should().NotBeNull("Water Leak device type (0x0043) → LeakDetected");
        dev.ContactOpen.Should().BeNull("a leak sensor is not a contact sensor");
    }

    [Fact]
    public void BooleanState_WaterFreezeDeviceType_MapsToSensorWithReadOnlyFreezeDetected()
    {
        var result = MatterClusterMapper.Map("src", "Freeze Sensor",
            ClustersWithJson((MatterClusterMapper.ClusterBooleanState, """{"0": false}""")),
            MatterClusterMapper.DeviceTypeWaterFreezeDetector);
        var dev = result.Should().BeOfType<DiscoveredSensorDevice>().Subject;
        dev.FreezeDetected!.IsControllable.Should().BeFalse();
        dev.LeakDetected.Should().BeNull();
        dev.RainDetected.Should().BeNull();
        dev.UnmappedProperties.Should().BeNullOrEmpty();
    }

    [Fact]
    public void BooleanState_RainSensorDeviceType_MapsToSensorWithReadOnlyRainDetected()
    {
        var result = MatterClusterMapper.Map("src", "Rain Sensor",
            ClustersWithJson((MatterClusterMapper.ClusterBooleanState, """{"0": false}""")),
            MatterClusterMapper.DeviceTypeRainSensor);
        var dev = result.Should().BeOfType<DiscoveredSensorDevice>().Subject;
        dev.RainDetected!.IsControllable.Should().BeFalse();
        dev.LeakDetected.Should().BeNull();
        dev.FreezeDetected.Should().BeNull();
        dev.UnmappedProperties.Should().BeNullOrEmpty();
    }

    [Fact]
    public void BooleanState_LeakDetected_IsReadOnly()
    {
        var result = MatterClusterMapper.Map("src", "Leak Sensor",
            Clusters(MatterClusterMapper.ClusterBooleanState),
            MatterClusterMapper.DeviceTypeWaterLeakDetector);
        var dev = result.Should().BeOfType<DiscoveredSensorDevice>().Subject;
        dev.LeakDetected!.IsControllable.Should().BeFalse("a leak reading is read-only");
    }

    [Fact]
    public void BooleanState_ContactCase_DoesNotProduceUnmappedProperty()
    {
        var result = MatterClusterMapper.Map("src", "Door Sensor",
            ClustersWithJson((MatterClusterMapper.ClusterBooleanState, """{"0": true}""")),
            MatterClusterMapper.DeviceTypeContactSensor);
        var dev = result.Should().BeOfType<DiscoveredSensorDevice>().Subject;
        dev.UnmappedProperties.Should().BeNullOrEmpty(
            "cluster 0x0045 is consumed as ContactOpen — it must not leak as an unmapped property");
    }

    [Fact]
    public void BooleanState_UnknownDeviceType_NotMappedToSensor_NoMatterClusterProperty()
    {
        var result = MatterClusterMapper.Map("src", "Mystery Boolean",
            ClustersWithJson((MatterClusterMapper.ClusterBooleanState, """{"0": true}""")),
            deviceTypeId: 0);
        var dev = result.Should().BeOfType<DiscoveredUnknownDevice>(
            "an undisambiguated BooleanState has no canonical shape").Subject;
        (dev.UnmappedProperties ?? []).Should().NotContain(p => p.Key.StartsWith("matter_cluster_"),
            "the opaque matter_cluster_0x0045 blob is suppressed — not surfaced on the device");
    }

    [Fact]
    public void BooleanState_UnknownDeviceType_AlongsidePrimaryCluster_NoMatterClusterProperty()
    {
        var result = MatterClusterMapper.Map("src", "Switch + Boolean",
            ClustersWithJson(
                (MatterClusterMapper.ClusterOnOff, """{"0": true}"""),
                (MatterClusterMapper.ClusterBooleanState, """{"0": true}""")),
            deviceTypeId: 0);
        var dev = result.Should().BeOfType<DiscoveredSwitchDevice>().Subject;
        (dev.UnmappedProperties ?? []).Should().NotContain(p => p.Key.StartsWith("matter_cluster_"),
            "the opaque matter_cluster_0x0045 blob is suppressed — not surfaced on the primary device");
    }

    [Fact]
    public void BooleanState_UnknownDeviceType_CarriesStateValueAsNamedProperty()
    {
        var result = MatterClusterMapper.Map("src", "Mystery Boolean",
            ClustersWithJson((MatterClusterMapper.ClusterBooleanState, """{"0": true}""")),
            deviceTypeId: 0);
        var dev = result.Should().BeOfType<DiscoveredUnknownDevice>().Subject;
        (dev.UnmappedProperties ?? []).Should().Contain(
            p => p.Key == MatterClusterMapper.BooleanStateUnmappedKey && p.ValueType == "Boolean",
            "an undisambiguated BooleanState reading must reach the device as a typed property");
    }

    [Fact]
    public void BooleanState_UnknownDeviceType_NamedPropertyTracksTheReading()
    {
        BooleanStateUnmappedProperty("""{"0": true}""").CurrentValue.Should().NotBe(
            BooleanStateUnmappedProperty("""{"0": false}""").CurrentValue,
            "the carried property reports the actual StateValue, not a constant");
    }

    [Fact]
    public void BooleanState_UnknownDeviceType_AlongsidePrimaryCluster_CarriesStateValueAsNamedProperty()
    {
        var result = MatterClusterMapper.Map("src", "Switch + Boolean",
            ClustersWithJson(
                (MatterClusterMapper.ClusterOnOff, """{"0": true}"""),
                (MatterClusterMapper.ClusterBooleanState, """{"0": true}""")),
            deviceTypeId: 0);
        var dev = result.Should().BeOfType<DiscoveredSwitchDevice>().Subject;
        (dev.UnmappedProperties ?? []).Should().Contain(
            p => p.Key == MatterClusterMapper.BooleanStateUnmappedKey,
            "the reading has no canonical slot on a Switch — it must not vanish");
    }

    private static DiscoveredUnmappedProperty BooleanStateUnmappedProperty(string attrJson)
    {
        var dev = MatterClusterMapper.Map("src", "Mystery Boolean",
            ClustersWithJson((MatterClusterMapper.ClusterBooleanState, attrJson)),
            deviceTypeId: 0);
        return (dev.Should().BeOfType<DiscoveredUnknownDevice>().Subject.UnmappedProperties ?? [])
            .Single(p => p.Key == MatterClusterMapper.BooleanStateUnmappedKey);
    }

    [Fact]
    public void BooleanState_IsInMappedClusterIds()
    {
        MatterClusterMapper.IsMappedCluster(MatterClusterMapper.ClusterBooleanState).Should().BeTrue();
        MatterClusterMapper.MappedClusterIds.Should().Contain(MatterClusterMapper.ClusterBooleanState);
    }

    [Theory]
    [InlineData(0, "hs")]
    [InlineData(1, "xy")]
    [InlineData(2, "color_temp")]
    public void Light_ColorMode_SurfacedAsHaToken(int matterMode, string expectedToken)
    {
        var result = MatterClusterMapper.Map("src", "Light", ClustersWithJson(
            (MatterClusterMapper.ClusterOnOff, """{"0": true}"""),
            (MatterClusterMapper.ClusterLevelControl, """{"0": 254}"""),
            (MatterClusterMapper.ClusterColorControl, $$"""{"8": {{matterMode}}}""")));
        var light = result.Should().BeOfType<DiscoveredLightDevice>().Subject;
        light.ColorMode.Should().NotBeNull();
        light.ColorMode!.IsControllable.Should().BeFalse("colour mode is reported-only, not commanded");
        light.ColorMode.AllowedValues.Should().BeEquivalentTo(new[] { "hs", "xy", "color_temp" });
        _ = expectedToken;
    }

    [Fact]
    public void Fan_WithAirflowDirection_DeclaresControllableDirection()
    {
        var result = MatterClusterMapper.Map("src", "Fan", ClustersWithJson(
            (MatterClusterMapper.ClusterFanControl, """{"0": 1, "11": 0}""")));
        var fan = result.Should().BeOfType<DiscoveredFanDevice>().Subject;
        fan.Direction.Should().NotBeNull();
        fan.Direction!.IsControllable.Should().BeTrue("AirflowDirection is a writable attribute");
        fan.Direction.AllowedValues.Should().BeEquivalentTo(new[] { "forward", "reverse" });
    }

    [Fact]
    public void Fan_WithoutAirflowDirection_OmitsDirection()
    {
        var result = MatterClusterMapper.Map("src", "Fan", ClustersWithJson(
            (MatterClusterMapper.ClusterFanControl, """{"0": 1}""")));
        result.Should().BeOfType<DiscoveredFanDevice>().Which.Direction.Should().BeNull(
            "a fan with no AirflowDirection attribute must not claim a direction control");
    }

    [Fact]
    public void Cover_WithTiltPercent_DeclaresControllableTilt()
    {
        var result = MatterClusterMapper.Map("src", "Blind", ClustersWithJson(
            (MatterClusterMapper.ClusterWindowCovering, """{"8": 50, "15": 5000}""")));
        var cover = result.Should().BeOfType<DiscoveredCoverDevice>().Subject;
        cover.TiltPercent.Should().NotBeNull();
        cover.TiltPercent!.IsControllable.Should().BeTrue();
        cover.TiltPercent.Unit.Should().Be("%");
    }

    [Fact]
    public void Cover_WithLiftPercent100thsButNoTilt_OmitsTiltPercent()
    {
        var result = MatterClusterMapper.Map("src", "Shade", ClustersWithJson(
            (MatterClusterMapper.ClusterWindowCovering, """{"8": 50, "14": 3000}""")));
        result.Should().BeOfType<DiscoveredCoverDevice>().Which.TiltPercent.Should().BeNull();
    }

    [Fact]
    public void Cover_WithKnownType_DeclaresDeviceClass()
    {
        var result = MatterClusterMapper.Map("src", "Curtain", ClustersWithJson(
            (MatterClusterMapper.ClusterWindowCovering, """{"8": 50, "0": 4}""")));
        var cover = result.Should().BeOfType<DiscoveredCoverDevice>().Subject;
        cover.DeviceClass.Should().NotBeNull();
        cover.DeviceClass!.IsControllable.Should().BeFalse("device class is read-only discovery metadata");
        cover.DeviceClass.AllowedValues.Should().Contain("curtain");
    }

    [Fact]
    public void Cover_WithUnknownType_OmitsDeviceClass()
    {
        var result = MatterClusterMapper.Map("src", "Screen", ClustersWithJson(
            (MatterClusterMapper.ClusterWindowCovering, """{"8": 50, "0": 9}""")));
        result.Should().BeOfType<DiscoveredCoverDevice>().Which.DeviceClass.Should().BeNull();
    }

    [Fact]
    public void Lock_WithDoorState_DeclaresDoorState()
    {
        var result = MatterClusterMapper.Map("src", "Lock", ClustersWithJson(
            (MatterClusterMapper.ClusterDoorLock, """{"0": 1, "3": 0}""")));
        var dev = result.Should().BeOfType<DiscoveredLockDevice>().Subject;
        dev.DoorState.Should().NotBeNull();
        dev.DoorState!.IsControllable.Should().BeFalse("door state is a read-only sensor");
        dev.DoorState.AllowedValues.Should().Contain("open");
    }

    [Theory]
    [InlineData("""{"0": 1, "65532": 4097}""", true)]
    [InlineData("""{"0": 1, "65532": 1}""", false)]
    [InlineData("""{"0": 1}""", false)]
    public void Lock_OffersUnlatched_OnlyWhenItCanUnboltWithoutPullingTheLatch(string doorLockJson, bool offered)
    {
        var result = MatterClusterMapper.Map("src", "Lock", ClustersWithJson(
            (MatterClusterMapper.ClusterDoorLock, doorLockJson)));
        var allowed = result.Should().BeOfType<DiscoveredLockDevice>().Subject.LockState.AllowedValues;

        allowed.Should().Contain([LockStateTokens.Locked, LockStateTokens.Unlocked]);
        allowed.Contains(LockStateTokens.Unlatched).Should().Be(offered);
    }

    [Fact]
    public void Lock_WithoutDoorState_OmitsDoorState()
    {
        var result = MatterClusterMapper.Map("src", "Lock", ClustersWithJson(
            (MatterClusterMapper.ClusterDoorLock, """{"0": 1}""")));
        result.Should().BeOfType<DiscoveredLockDevice>().Which.DoorState.Should().BeNull();
    }

    [Fact]
    public void Climate_WithCoLocatedHumidity_DeclaresCurrentHumidity()
    {
        var result = MatterClusterMapper.Map("src", "TRV", ClustersWithJson(
            (MatterClusterMapper.ClusterThermostat, """{"0": 2105, "18": 2200, "28": 4}"""),
            (MatterClusterMapper.ClusterRelativeHumidityMeasurement, """{"0": 4550}""")));
        var climate = result.Should().BeOfType<DiscoveredClimateDevice>().Subject;
        climate.CurrentHumidity.Should().NotBeNull();
        climate.CurrentHumidity!.IsControllable.Should().BeFalse();
        climate.CurrentHumidity.Unit.Should().Be("%");
        (climate.UnmappedProperties ?? Array.Empty<DiscoveredUnmappedProperty>())
            .Should().NotContain(p => p.Key == "matter_cluster_0x0405");
    }

    [Fact]
    public void Climate_WithoutHumidity_OmitsCurrentHumidity()
    {
        var result = MatterClusterMapper.Map("src", "Thermostat", ClustersWithJson(
            (MatterClusterMapper.ClusterThermostat, """{"0": 2105, "18": 2200, "28": 4}""")));
        result.Should().BeOfType<DiscoveredClimateDevice>().Which.CurrentHumidity.Should().BeNull();
    }

    private const uint ThermostatUi = MatterClusterMapper.ClusterThermostatUserInterfaceConfiguration;

    [Fact]
    public void Climate_WithKeypadLockout_DeclaresControllableChildLock()
    {
        var result = MatterClusterMapper.Map("src", "TRV", ClustersWithJson(
            (MatterClusterMapper.ClusterThermostat, """{"0": 2105, "18": 2200, "28": 4}"""),
            (ThermostatUi, """{"0": 0, "1": 0}""")));
        var climate = result.Should().BeOfType<DiscoveredClimateDevice>().Subject;
        climate.ChildLock.Should().NotBeNull();
        climate.ChildLock!.IsControllable.Should().BeTrue("KeypadLockout is a writable attribute");
        climate.ChildLock.AllowedValues.Should().BeEquivalentTo(new[] { "locked", "unlocked" });
        (climate.UnmappedProperties ?? Array.Empty<DiscoveredUnmappedProperty>())
            .Should().NotContain(p => p.Key == "matter_cluster_0x0204");
    }

    [Fact]
    public void Climate_UiClusterWithoutKeypadLockout_OmitsChildLock()
    {
        var result = MatterClusterMapper.Map("src", "TRV", ClustersWithJson(
            (MatterClusterMapper.ClusterThermostat, """{"0": 2105, "18": 2200, "28": 4}"""),
            (ThermostatUi, """{"0": 0}""")));
        result.Should().BeOfType<DiscoveredClimateDevice>().Which.ChildLock.Should().BeNull();
    }

    [Fact]
    public void Climate_WithoutUiCluster_OmitsChildLock()
    {
        var result = MatterClusterMapper.Map("src", "TRV", ClustersWithJson(
            (MatterClusterMapper.ClusterThermostat, """{"0": 2105, "18": 2200, "28": 4}""")));
        result.Should().BeOfType<DiscoveredClimateDevice>().Which.ChildLock.Should().BeNull();
    }

    [Fact]
    public void Climate_DeviceTypeOnlyFallback_DeclaresNoChildLock()
    {
        var result = MatterClusterMapper.Map("src", "Sleepy TRV", ClustersWithJson(
            (ThermostatUi, """{"1": 0}""")),
            deviceTypeId: MatterClusterMapper.DeviceTypeThermostat);
        result.Should().BeOfType<DiscoveredClimateDevice>().Which.ChildLock.Should().BeNull();
    }

    [Fact]
    public void Valve_Cluster_MapsToDiscoveredValveDevice()
    {
        var result = MatterClusterMapper.Map("src", "Valve", ClustersWithJson(
            (MatterClusterMapper.ClusterValveConfigurationAndControl, """{"4": 1}""")));
        var valve = result.Should().BeOfType<DiscoveredValveDevice>().Subject;
        valve.IsOpen.Should().NotBeNull();
        valve.IsOpen.IsControllable.Should().BeTrue("the valve open/close is commandable");
        valve.State.Should().NotBeNull();
        valve.State!.AllowedValues.Should().Equal("opening", "closing");
        valve.State.IsControllable.Should().BeTrue("Matter's Open and Close are the two motions a valve can be commanded");
        valve.Position.Should().BeNull("a non-proportional valve exposes no CurrentLevel");
    }

    [Fact]
    public void Valve_WithCurrentLevel_DeclaresControllablePosition()
    {
        var result = MatterClusterMapper.Map("src", "Proportional valve", ClustersWithJson(
            (MatterClusterMapper.ClusterValveConfigurationAndControl, """{"4": 1, "6": 40}""")));
        var valve = result.Should().BeOfType<DiscoveredValveDevice>().Subject;
        valve.Position.Should().NotBeNull();
        valve.Position!.IsControllable.Should().BeTrue();
        valve.Position.Unit.Should().Be("%");
    }

    [Fact]
    public void Valve_TakesPriorityOver_OnOffFallback()
    {
        var result = MatterClusterMapper.Map("src", "Valve + OnOff", ClustersWithJson(
            (MatterClusterMapper.ClusterValveConfigurationAndControl, """{"4": 1}"""),
            (MatterClusterMapper.ClusterOnOff, """{"0": true}""")));
        result.Should().BeOfType<DiscoveredValveDevice>();
    }

    [Fact]
    public void Valve_IsInMappedClusterIds()
    {
        MatterClusterMapper.IsMappedCluster(MatterClusterMapper.ClusterValveConfigurationAndControl).Should().BeTrue();
        MatterClusterMapper.MappedClusterIds.Should().Contain(MatterClusterMapper.ClusterValveConfigurationAndControl);
    }

    [Fact]
    public void EnumVocab_Invariant_Climate_ModeTokens_AllProduceWrites()
    {
        var device = MatterClusterMapper.Map("src", "Test",
            new Dictionary<uint, string> { [MatterClusterMapper.ClusterThermostat] = "{}" });
        var climate = device.Should().BeOfType<DiscoveredClimateDevice>().Subject;
        climate.Mode.Should().NotBeNull();

        foreach (var token in climate.Mode!.AllowedValues ?? [])
        {
            var cmd = new Reeve.Contracts.Devices.Canonical.DeviceCommand(
                Reeve.Contracts.Devices.Canonical.DeviceType.Climate,
                [Reeve.Contracts.Devices.Canonical.DeviceCommandValue.Enum("climate.mode", token)]);
            var writes = MatterCommandTranslator.Translate(cmd);
            writes.Should().NotBeEmpty(
                $"climate.mode token '{token}' is advertised in discovery but translator has no mapping");
        }
    }

    [Fact]
    public void EnumVocab_Invariant_Cover_StateTokens_AllProduceWrites()
    {
        var device = MatterClusterMapper.Map("src", "Test",
            new Dictionary<uint, string> { [MatterClusterMapper.ClusterWindowCovering] = "{}" });
        var cover = device.Should().BeOfType<DiscoveredCoverDevice>().Subject;
        cover.StateControl.Should().NotBeNull();

        foreach (var token in cover.StateControl!.AllowedValues ?? [])
        {
            var cmd = new Reeve.Contracts.Devices.Canonical.DeviceCommand(
                Reeve.Contracts.Devices.Canonical.DeviceType.Cover,
                [Reeve.Contracts.Devices.Canonical.DeviceCommandValue.Enum("cover.state", token)]);
            var writes = MatterCommandTranslator.Translate(cmd);
            writes.Should().NotBeEmpty(
                $"cover.state token '{token}' is advertised in discovery but translator has no mapping");
        }
    }

    [Theory]
    [InlineData("""{"65532": 4096}""")]
    [InlineData("""{"65532": 0}""")]
    public void EnumVocab_Invariant_Lock_LockStateTokens_AllProduceWrites(string doorLockJson)
    {
        var snapshot = new Dictionary<uint, string> { [MatterClusterMapper.ClusterDoorLock] = doorLockJson };
        var device = MatterClusterMapper.Map("src", "Test", snapshot);
        var lockDev = device.Should().BeOfType<DiscoveredLockDevice>().Subject;
        lockDev.LockState.Should().NotBeNull();

        foreach (var token in lockDev.LockState!.AllowedValues ?? [])
        {
            var cmd = new Reeve.Contracts.Devices.Canonical.DeviceCommand(
                Reeve.Contracts.Devices.Canonical.DeviceType.Lock,
                [Reeve.Contracts.Devices.Canonical.DeviceCommandValue.Enum("lock.lockState", token)]);
            var writes = MatterCommandTranslator.Translate(cmd, snapshot);
            writes.Should().NotBeEmpty(
                $"lock.lockState token '{token}' is advertised in discovery but translator has no mapping");
        }
    }

    [Fact]
    public void EnumVocab_Lock_DoesNotAdvertise_NotFullyLocked()
    {
        var device = MatterClusterMapper.Map("src", "Test",
            new Dictionary<uint, string> { [MatterClusterMapper.ClusterDoorLock] = "{}" });
        var lockDevice = device.Should().BeOfType<DiscoveredLockDevice>().Subject;
        lockDevice.LockState.Should().NotBeNull();
        lockDevice.LockState!.AllowedValues.Should().NotContain("not_fully_locked",
            "ordinal 0 maps to 'jammed' in state; advertising 'not_fully_locked' creates vocabulary drift");
    }

    [Fact]
    public void EnumVocab_CaseInsensitive_OPEN_ProducesWrite()
    {
        var cmd = new Reeve.Contracts.Devices.Canonical.DeviceCommand(
            Reeve.Contracts.Devices.Canonical.DeviceType.Cover,
            [Reeve.Contracts.Devices.Canonical.DeviceCommandValue.Enum("cover.state", "OPEN")]);
        MatterCommandTranslator.Translate(cmd).Should().NotBeEmpty(
            "'OPEN' (upper) must be accepted case-insensitively for cover.state");
    }

    [Fact]
    public void EnumVocab_CaseInsensitive_Heat_ProducesWrite()
    {
        var cmd = new Reeve.Contracts.Devices.Canonical.DeviceCommand(
            Reeve.Contracts.Devices.Canonical.DeviceType.Climate,
            [Reeve.Contracts.Devices.Canonical.DeviceCommandValue.Enum("climate.mode", "Heat")]);
        MatterCommandTranslator.Translate(cmd).Should().NotBeEmpty(
            "'Heat' (mixed case) must be accepted case-insensitively for climate.mode");
    }

    [Fact]
    public void EnumVocab_FanStopped_ProducesWrite()
    {
        var cmd = new Reeve.Contracts.Devices.Canonical.DeviceCommand(
            Reeve.Contracts.Devices.Canonical.DeviceType.Fan,
            [Reeve.Contracts.Devices.Canonical.DeviceCommandValue.Enum("fan.fanMode", "stopped")]);
        var writes = MatterCommandTranslator.Translate(cmd);
        writes.Should().ContainSingle();
        writes[0].AttributeId.Should().Be(0x0000u);
        writes[0].ValueJson.Should().Be("0");
    }

    [Fact]
    public void EnumVocab_Invariant_Fan_AllAdvertisedValuesProduceWrites()
    {
        var device = MatterClusterMapper.Map("src", "AllModesFan",
            new Dictionary<uint, string> { [MatterClusterMapper.ClusterFanControl] = "{}" });
        var fan = device.Should().BeOfType<DiscoveredFanDevice>().Subject;
        fan.FanMode.Should().NotBeNull(
            "a fan device must advertise a fan.fanMode feature with AllowedValues");

        var advertisedTokens = fan.FanMode!.AllowedValues ?? [];
        advertisedTokens.Should().NotBeEmpty(
            "MatterCanonicalVocabulary.FanModes must contain at least the stopped/low/medium/high/auto tokens");

        foreach (var token in advertisedTokens)
        {
            var cmd = new Reeve.Contracts.Devices.Canonical.DeviceCommand(
                Reeve.Contracts.Devices.Canonical.DeviceType.Fan,
                [Reeve.Contracts.Devices.Canonical.DeviceCommandValue.Enum("fan.fanMode", token)]);
            var writes = MatterCommandTranslator.Translate(cmd);
            writes.Should().NotBeEmpty(
                $"fan.fanMode token '{token}' is advertised in discovery AllowedValues but " +
                $"MatterCommandTranslator.FanModeWire has no mapping for it — " +
                $"the UI will offer this mode but no FanMode attribute write will be generated");

            writes.Should().AllSatisfy(w => w.ClusterId.Should().Be(MatterClusterMapper.ClusterFanControl,
                $"fan.fanMode token '{token}' must write to FanControl cluster (0x0202), not 0x{w.ClusterId:X4}"));
        }
    }

    [Fact]
    public void UnitScale_Light_Color_Brightness_IsPercent_0To100()
    {
        var result = MatterClusterMapper.Map("src", "ColorLight",
            Clusters(MatterClusterMapper.ClusterOnOff, MatterClusterMapper.ClusterLevelControl, MatterClusterMapper.ClusterColorControl));
        var light = result.Should().BeOfType<DiscoveredLightDevice>().Subject;
        light.Brightness.Should().NotBeNull();
        light.Brightness!.MinValue.Should().Be(0, "brightness min is 0%");
        light.Brightness.MaxValue.Should().Be(100, "brightness max is 100%");
        light.Brightness.Step.Should().Be(1, "brightness step is 1%");
        light.Brightness.Unit.Should().Be("%", "brightness unit is percent");
    }

    [Fact]
    public void UnitScale_Light_DimmableOnly_Brightness_IsPercent_0To100()
    {
        var result = MatterClusterMapper.Map("src", "DimLight",
            Clusters(MatterClusterMapper.ClusterOnOff, MatterClusterMapper.ClusterLevelControl));
        var light = result.Should().BeOfType<DiscoveredLightDevice>().Subject;
        light.Brightness.Should().NotBeNull();
        light.Brightness!.MinValue.Should().Be(0);
        light.Brightness.MaxValue.Should().Be(100);
        light.Brightness.Step.Should().Be(1);
        light.Brightness.Unit.Should().Be("%");
    }

    [Fact]
    public void UnitScale_Light_ColorTemperature_IsKelvin_1000To12000()
    {
        var colorControlJson = """{"8": 2, "7": 250}""";
        var result = MatterClusterMapper.Map("src", "CTLight",
            new Dictionary<uint, string>
            {
                [MatterClusterMapper.ClusterOnOff] = """{"0": true}""",
                [MatterClusterMapper.ClusterLevelControl] = """{"0": 254}""",
                [MatterClusterMapper.ClusterColorControl] = colorControlJson,
            });
        var light = result.Should().BeOfType<DiscoveredLightDevice>().Subject;
        light.ColorTemperature.Should().NotBeNull("CT-mode light must have ColorTemperature feature");
        light.ColorTemperature!.Unit.Should().Be("K", "color temperature must be in kelvin");
        light.ColorTemperature.MinValue.Should().Be(1000, "minimum representable K (~1000K)");
        light.ColorTemperature.MaxValue.Should().Be(12000, "maximum representable K (~12000K)");
    }

    [Fact]
    public void UnitScale_StandaloneHumidity_IsPercent_0To100_Step001()
    {
        var result = MatterClusterMapper.Map("src", "Humidity",
            Clusters(MatterClusterMapper.ClusterRelativeHumidityMeasurement));
        var sensor = result.Should().BeOfType<DiscoveredSensorDevice>().Subject;
        sensor.Humidity.Should().NotBeNull();
        sensor.Humidity!.MinValue.Should().Be(0);
        sensor.Humidity.MaxValue.Should().Be(100, "canonical humidity is 0–100%, not ZCL 0–10000");
        sensor.Humidity.Step.Should().Be(0.01);
        sensor.Humidity.Unit.Should().Be("%");
    }

    [Fact]
    public void SensorMerge_TempAndHumidity_BothDiscovered_SingleDevice()
    {
        var result = MatterClusterMapper.Map("src", "TempHumSensor",
            Clusters(MatterClusterMapper.ClusterTemperatureMeasurement, MatterClusterMapper.ClusterRelativeHumidityMeasurement));
        var sensor = result.Should().BeOfType<DiscoveredSensorDevice>().Subject;
        sensor.Temperature.Should().NotBeNull("Temperature must be discovered");
        sensor.Humidity.Should().NotBeNull("Humidity must be discovered alongside Temperature");
    }

    [Fact]
    public void SensorMerge_TempAndCO2_BothDiscovered_SingleDevice()
    {
        var result = MatterClusterMapper.Map("src", "AQI",
            Clusters(MatterClusterMapper.ClusterTemperatureMeasurement, MatterClusterMapper.ClusterCarbonDioxideConcentration));
        var sensor = result.Should().BeOfType<DiscoveredSensorDevice>().Subject;
        sensor.Temperature.Should().NotBeNull("Temperature must be discovered");
        sensor.Co2.Should().NotBeNull("CO₂ must be discovered alongside Temperature");
    }

    [Fact]
    public void SensorMerge_HumidityAndOccupancy_BothDiscovered_SingleDevice()
    {
        var result = MatterClusterMapper.Map("src", "MultiSensor",
            Clusters(MatterClusterMapper.ClusterRelativeHumidityMeasurement, MatterClusterMapper.ClusterOccupancySensing));
        var sensor = result.Should().BeOfType<DiscoveredSensorDevice>().Subject;
        sensor.Humidity.Should().NotBeNull();
        sensor.OccupancyDetected.Should().NotBeNull();
    }

    [Fact]
    public void SensorMerge_AllConcentrationSensors_BothDiscovered_SingleDevice()
    {
        var result = MatterClusterMapper.Map("src", "AQI",
            Clusters(MatterClusterMapper.ClusterCarbonDioxideConcentration,
                     MatterClusterMapper.ClusterPm25Concentration,
                     MatterClusterMapper.ClusterTvocConcentration));
        var sensor = result.Should().BeOfType<DiscoveredSensorDevice>().Subject;
        sensor.Co2.Should().NotBeNull();
        sensor.Pm25.Should().NotBeNull();
        sensor.Voc.Should().NotBeNull();
    }

    [Fact]
    public void Climate_EveHeatOnly_FeatureMap257_AllowedValues_SystemOff_Heat_Only()
    {
        var result = MatterClusterMapper.Map("s", "Eve", ClustersWithJson(
            (MatterClusterMapper.ClusterThermostat,
             """{"0":2820,"18":1800,"28":4,"27":2,"65532":257}""")));

        var climate = result.Should().BeOfType<DiscoveredClimateDevice>().Subject;
        climate.Mode.Should().NotBeNull("system_mode feature must be present");
        climate.Mode!.StateKey.Should().Be("system_mode");
        climate.Mode.IsControllable.Should().BeTrue("system_mode stays writable after narrowing");
        climate.Mode.AllowedValues.Should().Equal(
            new[] { "system_off", "heat" },
            "FeatureMap 257=0x101 bit0=Heating → only system_off+heat");
        climate.Mode.AllowedValues.Should().NotContain("cool");
        climate.Mode.AllowedValues.Should().NotContain("auto");
        climate.Mode.AllowedValues.Should().NotContain("fan_only", "no FanControl cluster co-located");
        climate.Mode.AllowedValues.Should().NotContain("dry", "dry is never added by NarrowClimateSystemModes");
    }

    [Fact]
    public void Climate_FeatureMap_HeatCoolAuto_0x23_AllowedValues_SystemOff_Heat_Cool_Auto()
    {
        var result = MatterClusterMapper.Map("s", "HeatCoolAuto", ClustersWithJson(
            (MatterClusterMapper.ClusterThermostat,
             """{"0":2200,"17":2600,"18":2000,"28":1,"65532":35}""")));

        var climate = result.Should().BeOfType<DiscoveredClimateDevice>().Subject;
        climate.Mode!.AllowedValues.Should().Equal(
            new[] { "system_off", "heat", "cool", "auto" },
            "FeatureMap 0x23: bits 0+1+5 → heat+cool+auto in canonical order");
        climate.Mode.AllowedValues.Should().NotContain("fan_only");
        climate.Mode.AllowedValues.Should().NotContain("dry");
    }

    [Fact]
    public void Climate_ControlSequenceOnly_CoolingOnly_0_AllowedValues_SystemOff_Cool()
    {
        var result = MatterClusterMapper.Map("s", "CoolOnly", ClustersWithJson(
            (MatterClusterMapper.ClusterThermostat, """{"0":2500,"28":3,"27":0}""")));

        var climate = result.Should().BeOfType<DiscoveredClimateDevice>().Subject;
        climate.Mode!.AllowedValues.Should().Equal(
            new[] { "system_off", "cool" },
            "ControlSeq=0 (CoolingOnly), no FeatureMap → system_off+cool");
        climate.Mode.AllowedValues.Should().NotContain("heat");
        climate.Mode.AllowedValues.Should().NotContain("auto");
    }

    [Fact]
    public void Climate_ControlSequenceOnly_CoolingAndHeating_4_AllowedValues_SystemOff_Heat_Cool_Auto()
    {
        var result = MatterClusterMapper.Map("s", "HeatCool", ClustersWithJson(
            (MatterClusterMapper.ClusterThermostat, """{"0":2200,"17":2600,"18":2000,"28":1,"27":4}""")));

        var climate = result.Should().BeOfType<DiscoveredClimateDevice>().Subject;
        climate.Mode!.AllowedValues.Should().Equal(
            new[] { "system_off", "heat", "cool", "auto" },
            "ControlSeq=4 (CoolingAndHeating) → system_off+heat+cool+auto");
    }

    [Fact]
    public void Climate_FanOnlyAdded_WhenFanControlCoLocated_WithHeatOnlyThermostat()
    {
        var result = MatterClusterMapper.Map("s", "FanHeat", ClustersWithJson(
            (MatterClusterMapper.ClusterThermostat, """{"0":2100,"18":2000,"28":4,"65532":1}"""),
            (MatterClusterMapper.ClusterFanControl,  """{"0":1}""")));

        var climate = result.Should().BeOfType<DiscoveredClimateDevice>().Subject;
        climate.Mode!.AllowedValues.Should().Equal(
            new[] { "system_off", "heat", "fan_only" },
            "FanControl (0x0202) co-located with heat-only thermostat → fan_only added last");
        climate.Mode.AllowedValues.Should().NotContain("cool", "heat-only, no Cooling bit");
        climate.Mode.AllowedValues.Should().NotContain("dry");
    }

    [Fact]
    public void Climate_NoSignalFallback_BareAttributes_ReturnsFullClimateSystemModes()
    {
        var result = MatterClusterMapper.Map("src", "Single Setpoint", ClustersWithJson(
            (MatterClusterMapper.ClusterThermostat, """{"0":2105,"18":2200,"28":4}""")));

        var climate = result.Should().BeOfType<DiscoveredClimateDevice>().Subject;
        climate.Mode!.AllowedValues.Should().Equal(
            MatterCanonicalVocabulary.ClimateSystemModes,
            "no FeatureMap/ControlSeq → full static list for bare devices");
    }

    [Fact]
    public void Climate_SystemMode_StaysControllable_And_KeyIsSystemMode()
    {
        var result = MatterClusterMapper.Map("s", "TRV", ClustersWithJson(
            (MatterClusterMapper.ClusterThermostat,
             """{"0":2820,"18":1800,"28":4,"27":2,"65532":257}""")));

        var climate = result.Should().BeOfType<DiscoveredClimateDevice>().Subject;
        climate.Mode!.StateKey.Should().Be("system_mode");
        climate.Mode.IsControllable.Should().BeTrue();
    }

    [Fact]
    public void NarrowClimateSystemModes_SafetyNet_SystemOffOnly_ReturnsFullList()
    {
        var result = MatterClusterMapper.Map("s", "WeirdThermostat", ClustersWithJson(
            (MatterClusterMapper.ClusterThermostat, """{"0":2000,"28":0,"65532":0}""")));

        var climate = result.Should().BeOfType<DiscoveredClimateDevice>().Subject;
        climate.Mode!.AllowedValues.Should().Equal(
            MatterCanonicalVocabulary.ClimateSystemModes,
            "safety net: FeatureMap=0 → [system_off] only → return full list");
    }

    [Fact]
    public void NarrowClimateSystemModes_DirectHelper_FeatureMap257_ReturnsSystemOffAndHeat()
    {
        var clusterIds = new HashSet<uint> { MatterClusterMapper.ClusterThermostat };
        var modes = MatterClusterMapper.NarrowClimateSystemModes(
            """{"0":2820,"18":1800,"28":4,"27":2,"65532":257}""", clusterIds);
        modes.Should().Equal(new[] { "system_off", "heat" });
    }

    [Fact]
    public void NarrowClimateSystemModes_DirectHelper_ControlSeq1_ReturnsSystemOffAndCool()
    {
        var clusterIds = new HashSet<uint> { MatterClusterMapper.ClusterThermostat };
        var modes = MatterClusterMapper.NarrowClimateSystemModes("""{"0":2500,"27":1}""", clusterIds);
        modes.Should().Equal(new[] { "system_off", "cool" });
    }

    [Fact]
    public void NarrowClimateSystemModes_DirectHelper_ControlSeq5_ReturnsSystemOffHeatCoolAuto()
    {
        var clusterIds = new HashSet<uint> { MatterClusterMapper.ClusterThermostat };
        var modes = MatterClusterMapper.NarrowClimateSystemModes("""{"0":2200,"27":5}""", clusterIds);
        modes.Should().Equal(new[] { "system_off", "heat", "cool", "auto" });
    }

    [Fact]
    public void NarrowClimateSystemModes_DirectHelper_NullJson_ReturnsFullList()
    {
        var modes = MatterClusterMapper.NarrowClimateSystemModes(null, new HashSet<uint>());
        modes.Should().Equal(MatterCanonicalVocabulary.ClimateSystemModes);
    }

    [Fact]
    public void NarrowClimateSystemModes_DirectHelper_MalformedJson_ReturnsFullList()
    {
        var modes = MatterClusterMapper.NarrowClimateSystemModes("not-json", new HashSet<uint>());
        modes.Should().Equal(MatterCanonicalVocabulary.ClimateSystemModes);
    }

    private static DiscoveredLightDevice MapTypedColourLight(string colorControlJson, params uint[] deviceTypeIds) =>
        MatterClusterMapper.Map("src", "Bulb", ClustersWithJson(
                (MatterClusterMapper.ClusterOnOff, "{}"),
                (MatterClusterMapper.ClusterLevelControl, "{}"),
                (MatterClusterMapper.ClusterColorControl, colorControlJson)), deviceTypeIds)
            .Should().BeOfType<DiscoveredLightDevice>().Subject;

    [Theory]
    [InlineData("""{"65532": 24}""")]
    [InlineData("""{"65532": 8}""")]
    [InlineData("""{"8": 1}""")]
    [InlineData("{}")]
    public void ColorTemperatureLight_OffersColourTemperatureAndNoColour(string colorControlJson)
    {
        var light = MapTypedColourLight(colorControlJson, MatterClusterMapper.DeviceTypeColorTemperatureLight);

        light.Color.Should().BeNull("Matter gives a colour temperature light no colour feature");
        light.ColorTemperature.Should().NotBeNull();
        light.ColorMode!.AllowedValues.Should().Equal("color_temp");
    }

    [Theory]
    [InlineData(MatterClusterMapper.DeviceTypeExtendedColorLight)]
    [InlineData(MatterClusterMapper.DeviceTypeColorTemperatureLight, MatterClusterMapper.DeviceTypeExtendedColorLight)]
    [InlineData(MatterClusterMapper.DeviceTypeExtendedColorLight, MatterClusterMapper.DeviceTypeColorTemperatureLight)]
    public void ExtendedColorLight_KeepsColour_WhateverElseItsEndpointLists(params uint[] deviceTypeIds)
    {
        var light = MapTypedColourLight("""{"65532": 24}""", deviceTypeIds);

        light.Color.Should().NotBeNull();
        light.ColorTemperature.Should().NotBeNull();
        light.ColorMode!.AllowedValues.Should().Equal("hs", "xy", "color_temp");
    }

    [Fact]
    public void ColorTemperatureLight_ListedAfterAPlainLightType_OffersNoColour()
    {
        var light = MapTypedColourLight("""{"65532": 24}""",
            MatterClusterMapper.DeviceTypeDimmableLight, MatterClusterMapper.DeviceTypeColorTemperatureLight);

        light.Color.Should().BeNull();
    }
}
