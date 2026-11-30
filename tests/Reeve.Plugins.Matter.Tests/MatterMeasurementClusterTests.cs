using AwesomeAssertions;
using Reeve.Contracts.Devices.Canonical;
using Reeve.PluginAbstractions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterMeasurementClusterTests
{
    private static readonly Guid Id = Guid.NewGuid();

    private static DiscoveredSensorDevice Discover(uint clusterId) =>
        MatterClusterMapper.Map("src", "Sensor", new Dictionary<uint, string> { [clusterId] = "{}" })
            .Should().BeOfType<DiscoveredSensorDevice>().Subject;

    private static SensorDevice Translate(uint clusterId, string json) =>
        MatterStateTranslator.Translate(Id, "src", "Sensor",
                new Dictionary<uint, string> { [clusterId] = json }, online: true, lastUpdateUtc: null)
            .Should().BeOfType<SensorDevice>().Subject;

    [Theory]
    [InlineData(MatterClusterMapper.ClusterPressureMeasurement)]
    [InlineData(MatterClusterMapper.ClusterFlowMeasurement)]
    [InlineData(MatterClusterMapper.ClusterSoilMeasurement)]
    [InlineData(MatterClusterMapper.ClusterCarbonMonoxideConcentration)]
    [InlineData(MatterClusterMapper.ClusterNitrogenDioxideConcentration)]
    [InlineData(MatterClusterMapper.ClusterOzoneConcentration)]
    [InlineData(MatterClusterMapper.ClusterRadonConcentration)]
    public void Cluster_is_probed_and_counted_as_a_sensor(uint clusterId)
    {
        MatterClusterMapper.IsMappedCluster(clusterId).Should().BeTrue();
        MatterClusterMapper.MappedClusterIds.Should().Contain(clusterId);
        MatterClusterMapper.SensorClusterIds.Should().Contain(clusterId);
    }

    [Fact]
    public void Discovery_declares_each_slot_read_only_in_its_unit()
    {
        Discover(MatterClusterMapper.ClusterPressureMeasurement).Pressure!.Unit.Should().Be("hPa");
        Discover(MatterClusterMapper.ClusterFlowMeasurement).Flow!.Unit.Should().Be("m³/h");
        Discover(MatterClusterMapper.ClusterCarbonMonoxideConcentration).CarbonMonoxide!.Unit.Should().Be("ppm");
        Discover(MatterClusterMapper.ClusterNitrogenDioxideConcentration).NitrogenDioxide!.Unit.Should().Be("µg/m³");
        Discover(MatterClusterMapper.ClusterOzoneConcentration).Ozone!.Unit.Should().Be("µg/m³");
        Discover(MatterClusterMapper.ClusterRadonConcentration).Radon!.Unit.Should().Be("Bq/m³");

        var soil = Discover(MatterClusterMapper.ClusterSoilMeasurement).SoilMoisture!;
        soil.IsControllable.Should().BeFalse();
        soil.MinValue.Should().Be(0);
        soil.MaxValue.Should().Be(100);
    }

    [Fact]
    public void Pressure_measured_value_is_already_hectopascal()
        => Translate(MatterClusterMapper.ClusterPressureMeasurement, """{"0": 1013}""").Pressure.Should().Be(1013);

    [Fact]
    public void Flow_measured_value_is_tenths_of_a_cubic_metre_per_hour()
        => Translate(MatterClusterMapper.ClusterFlowMeasurement, """{"0": 15}""").Flow.Should().Be(1.5);

    [Fact]
    public void Soil_moisture_is_attribute_one_in_percent()
        => Translate(MatterClusterMapper.ClusterSoilMeasurement, """{"1": 42}""").SoilMoisture.Should().Be(42);

    [Fact]
    public void Soil_moisture_null_stays_null()
        => Translate(MatterClusterMapper.ClusterSoilMeasurement, """{"1": null}""").SoilMoisture.Should().BeNull();

    [Theory]
    [InlineData("""{"0": 4, "8": 0}""", 4d)]
    [InlineData("""{"0": 4000, "8": 1}""", 4d)]
    [InlineData("""{"0": 4}""", 4d)]
    public void Carbon_monoxide_converts_volumetric_units_to_ppm(string json, double expected)
        => Translate(MatterClusterMapper.ClusterCarbonMonoxideConcentration, json).CarbonMonoxide.Should().Be(expected);

    [Fact]
    public void Carbon_monoxide_in_a_mass_unit_is_not_guessed()
        => Translate(MatterClusterMapper.ClusterCarbonMonoxideConcentration, """{"0": 4, "8": 4}""")
            .CarbonMonoxide.Should().BeNull();

    [Fact]
    public void Nitrogen_dioxide_and_ozone_take_mass_units()
    {
        Translate(MatterClusterMapper.ClusterNitrogenDioxideConcentration, """{"0": 21, "8": 4}""")
            .NitrogenDioxide.Should().Be(21);
        Translate(MatterClusterMapper.ClusterOzoneConcentration, """{"0": 0.06, "8": 3}""")
            .Ozone.Should().BeApproximately(60, 1e-9);
    }

    [Fact]
    public void Nitrogen_dioxide_in_ppb_is_not_guessed()
        => Translate(MatterClusterMapper.ClusterNitrogenDioxideConcentration, """{"0": 11, "8": 1}""")
            .NitrogenDioxide.Should().BeNull();

    [Theory]
    [InlineData("""{"0": 110, "8": 7}""", 110d)]
    [InlineData("""{"0": 110}""", 110d)]
    [InlineData("""{"0": 110, "8": 4}""", null)]
    public void Radon_reads_only_becquerel_per_cubic_metre(string json, double? expected)
        => Translate(MatterClusterMapper.ClusterRadonConcentration, json).Radon.Should().Be(expected);

    [Fact]
    public void A_smoke_co_alarm_with_a_co_measurement_reports_its_concentration()
    {
        var clusters = new Dictionary<uint, string>
        {
            [MatterClusterMapper.ClusterSmokeCoAlarm] = """{"1": 0}""",
            [MatterClusterMapper.ClusterCarbonMonoxideConcentration] = """{"0": 35, "8": 0}""",
        };

        MatterClusterMapper.Map("src", "Alarm", clusters)
            .Should().BeOfType<DiscoveredSmokeCoDetectorDevice>().Which.CoPpm!.Unit.Should().Be("ppm");
        MatterStateTranslator.Translate(Id, "src", "Alarm", clusters, online: true, lastUpdateUtc: null)
            .Should().BeOfType<SmokeCoDetectorDevice>().Which.CoPpm.Should().Be(35);
    }
}
