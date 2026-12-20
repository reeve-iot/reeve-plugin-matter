using AwesomeAssertions;
using Reeve.Contracts.Devices.Canonical;
using Reeve.PluginAbstractions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterEnergyAqiTests
{
    private static readonly Guid Id = Guid.Parse("66666666-6666-6666-6666-666666666666");
    private const string SourceId = "9:1";

    private static CanonicalDevice? Translate(params (uint cluster, string json)[] snapshot)
        => MatterStateTranslator.Translate(
            Id, SourceId, "Test",
            snapshot.ToDictionary(e => e.cluster, e => e.json),
            online: true, lastUpdateUtc: null);

    private static TypedDiscoveredDevice MapClusters(params (uint id, string json)[] entries)
        => MatterClusterMapper.Map("src", "Test",
            entries.ToDictionary(e => e.id, e => e.json));

    private const uint Eem = MatterClusterMapper.ClusterElectricalEnergyMeasurement;
    private const uint Aq  = MatterClusterMapper.ClusterAirQuality;
    private const uint Temp = MatterClusterMapper.ClusterTemperatureMeasurement;

    private static string EemJsonWithImported(long mwh) =>
        "{\"1\": {\"0\": " + mwh + "}}";
    private static string AqJson(int ordinal) =>
        "{\"0\": " + ordinal + "}";

    [Fact]
    public void ClusterElectricalEnergyMeasurement_In_SensorClusterIds()
    {
        MatterClusterMapper.SensorClusterIds.Should().Contain(
            MatterClusterMapper.ClusterElectricalEnergyMeasurement,
            "EEM routes to Sensor; SensorClusterIds drives Map() and Translate() consistency");
    }

    [Fact]
    public void ClusterAirQuality_In_SensorClusterIds()
    {
        MatterClusterMapper.SensorClusterIds.Should().Contain(
            MatterClusterMapper.ClusterAirQuality,
            "AirQuality routes to Sensor; SensorClusterIds drives Map() and Translate() consistency");
    }

    [Fact]
    public void ClusterElectricalEnergyMeasurement_In_MappedClusterIds()
    {
        MatterClusterMapper.MappedClusterIds.Should().Contain(
            MatterClusterMapper.ClusterElectricalEnergyMeasurement,
            "EEM must be probed during discovery");
    }

    [Fact]
    public void ClusterAirQuality_In_MappedClusterIds()
    {
        MatterClusterMapper.MappedClusterIds.Should().Contain(
            MatterClusterMapper.ClusterAirQuality,
            "AirQuality must be probed during discovery");
    }

    [Fact]
    public void EEM_Alone_Maps_To_SensorDevice_With_Energy_Slot()
    {
        var result = MapClusters((Eem, EemJsonWithImported(1_000_000)));
        var sensor = result.Should().BeOfType<DiscoveredSensorDevice>().Subject;
        sensor.Energy.Should().NotBeNull(
            "EEM with CumulativeEnergyImported → Energy discovery slot must be declared");
    }

    [Fact]
    public void EEM_NoImportedAttr_Still_Maps_To_Sensor()
    {
        var result = MapClusters((Eem, "{}"));
        result.Should().BeOfType<DiscoveredSensorDevice>(
            "EEM presence alone routes to DiscoveredSensorDevice regardless of attribute data");
    }

    [Fact]
    public void AirQuality_Alone_Does_Not_Declare_AirQualityIndex_Slot()
    {
        var result = MapClusters((Aq, AqJson(1)));
        var sensor = result.Should().BeOfType<DiscoveredSensorDevice>().Subject;
        sensor.AirQualityIndex.Should().BeNull(
            "Matter's 1–6 AirQuality enum must NOT populate the 0–500 US-AQI AirQualityIndex slot");
    }

    [Fact]
    public void AirQuality_Alone_Surfaces_Enum_As_Unmapped_Property()
    {
        var result = MapClusters((Aq, AqJson(4)));
        var sensor = result.Should().BeOfType<DiscoveredSensorDevice>().Subject;
        sensor.UnmappedProperties.Should().NotBeNull();
        sensor.UnmappedProperties!.Should().Contain(
            p => p.Key == "matter_air_quality_enum",
            "the AirQualityEnum ordinal must be surfaced as an honest unmapped property");
    }

    [Theory]
    [InlineData(0, 0.0)]
    [InlineData(1_000_000, 1000.0)]
    [InlineData(5_500_000, 5500.0)]
    [InlineData(1_500, 1.5)]
    public void A_cumulative_energy_of_N_milliwatt_hours_shows_N_over_1000_watt_hours_on_a_Sensor_and_an_Outlet(
        long milliwattHours, double wattHours)
    {
        var sensor = Translate((Eem, EemJsonWithImported(milliwattHours))).Should().BeOfType<SensorDevice>().Subject;
        var outlet = MatterStateTranslator.Translate(
            Guid.Empty, "1:1", "Plug",
            new Dictionary<uint, string>
            {
                [MatterClusterMapper.ClusterOnOff] = """{"0":true}""",
                [Eem] = EemJsonWithImported(milliwattHours),
            },
            true, null, MatterClusterMapper.DeviceTypeOnOffPlugInUnit).Should().BeOfType<OutletDevice>().Subject;

        sensor.Energy.Should().BeApproximately(wattHours, 1e-9);
        outlet.Power!.Energy.Should().BeApproximately(wattHours, 1e-9);
    }

    [Fact]
    public void A_Sensor_declares_its_energy_in_watt_hours()
    {
        var discovered = MatterClusterMapper.Map(
            "1:1", "Meter", new Dictionary<uint, string> { [Eem] = EemJsonWithImported(1) }, 0u)
            .Should().BeOfType<DiscoveredSensorDevice>().Subject;

        discovered.Energy!.Unit.Should().Be("Wh");
    }

    [Fact]
    public void EEM_Absent_Energy_Null()
    {
        var d = Translate((Temp, """{"0": 2200}"""));
        var sensor = d.Should().BeOfType<SensorDevice>().Subject;
        sensor.Energy.Should().BeNull(
            "absent EEM → Energy must be null, never fabricated");
    }

    [Fact]
    public void EEM_NoImportedAttr_Energy_Null()
    {
        var d = Translate((Eem, """{"2": {"0": 500}}"""));
        var sensor = d.Should().BeOfType<SensorDevice>().Subject;
        sensor.Energy.Should().BeNull(
            "EEM without CumulativeEnergyImported → Energy null (anti-fabrication)");
    }

    [Fact]
    public void EEM_ImportedStructMissingField0_Energy_Null()
    {
        var d = Translate((Eem, """{"1": {"99": 999}}"""));
        var sensor = d.Should().BeOfType<SensorDevice>().Subject;
        sensor.Energy.Should().BeNull(
            "struct field '0' absent → Energy null (anti-fabrication)");
    }

    [Fact]
    public void EEM_WithTemperature_AccumulatesIntoOneSensor()
    {
        var d = Translate(
            (Temp, """{"0": 2200}"""),
            (Eem, EemJsonWithImported(2_000_000)));
        var sensor = d.Should().BeOfType<SensorDevice>().Subject;
        sensor.Temperature.Should().BeApproximately(22.0, 1e-6, "temperature from Thermostat attr");
        sensor.Energy.Should().Be(2000.0, "energy from EEM CumulativeEnergyImported in watt-hours");
    }

    private static CanonicalUnmappedProperty? AqEnum(SensorDevice s) =>
        s.UnmappedProperties?.FirstOrDefault(p => p.Key == "matter_air_quality_enum");

    [Fact]
    public void AirQuality_Ordinal_1_Good_Surfaced_As_UnmappedEnum_Not_Index()
    {
        var d = Translate((Aq, AqJson(1)));
        var sensor = d.Should().BeOfType<SensorDevice>().Subject;
        sensor.AirQualityIndex.Should().BeNull(
            "1–6 enum must not be written into the 0–500 US-AQI AirQualityIndex slot");
        AqEnum(sensor).Should().NotBeNull("ordinal 1 (Good) → unmapped enum property");
        AqEnum(sensor)!.CurrentValue.Should().Be("1");
    }

    [Fact]
    public void AirQuality_Ordinal_6_ExtremelyPoor_Surfaced_As_UnmappedEnum_Not_Index()
    {
        var d = Translate((Aq, AqJson(6)));
        var sensor = d.Should().BeOfType<SensorDevice>().Subject;
        sensor.AirQualityIndex.Should().BeNull(
            "ExtremelyPoor=6 on a 0–500 slot reads as near-perfect — must not be written there");
        AqEnum(sensor)!.CurrentValue.Should().Be("6", "ordinal 6 (ExtremelyPoor) → unmapped enum");
    }

    [Fact]
    public void AirQuality_Ordinal_3_Moderate_Surfaced_As_UnmappedEnum()
    {
        var d = Translate((Aq, AqJson(3)));
        var sensor = d.Should().BeOfType<SensorDevice>().Subject;
        sensor.AirQualityIndex.Should().BeNull();
        AqEnum(sensor)!.CurrentValue.Should().Be("3");
    }

    [Fact]
    public void AirQuality_Ordinal_0_Unknown_Produces_No_Enum_And_No_Index()
    {
        var d = Translate((Aq, AqJson(0)));
        var sensor = d.Should().BeOfType<SensorDevice>().Subject;
        sensor.AirQualityIndex.Should().BeNull("AirQualityEnum ordinal 0 (Unknown) → no index");
        AqEnum(sensor).Should().BeNull("Unknown ordinal → no unmapped enum property");
    }

    [Fact]
    public void AirQuality_Ordinal_OutOfRange_Produces_No_Enum_And_No_Index()
    {
        var d = Translate((Aq, AqJson(7)));
        var sensor = d.Should().BeOfType<SensorDevice>().Subject;
        sensor.AirQualityIndex.Should().BeNull();
        AqEnum(sensor).Should().BeNull("out-of-range ordinal → no unmapped enum property");
    }

    [Fact]
    public void AirQuality_Absent_AirQualityIndex_Null()
    {
        var d = Translate((Temp, """{"0": 2200}"""));
        var sensor = d.Should().BeOfType<SensorDevice>().Subject;
        sensor.AirQualityIndex.Should().BeNull(
            "absent AirQuality cluster → AirQualityIndex null (anti-fabrication)");
        AqEnum(sensor).Should().BeNull();
    }

    [Fact]
    public void AirQuality_WithTemperature_AccumulatesIntoOneSensor()
    {
        var d = Translate(
            (Temp, """{"0": 2200}"""),
            (Aq, AqJson(2)));
        var sensor = d.Should().BeOfType<SensorDevice>().Subject;
        sensor.Temperature.Should().BeApproximately(22.0, 1e-6);
        sensor.AirQualityIndex.Should().BeNull();
        AqEnum(sensor)!.CurrentValue.Should().Be("2", "AirQuality ordinal 2 (Fair) → unmapped enum");
    }

    [Fact]
    public void EEM_Alone_Maps_To_DiscoveredSensorDevice()
    {
        MatterClusterMapper.Map("src", "Test",
            new Dictionary<uint, string> { [Eem] = "{}" })
            .Should().BeOfType<DiscoveredSensorDevice>(
                "EEM must produce DiscoveredSensorDevice (SensorClusterIds invariant)");
    }

    [Fact]
    public void AirQuality_Alone_Maps_To_DiscoveredSensorDevice()
    {
        MatterClusterMapper.Map("src", "Test",
            new Dictionary<uint, string> { [Aq] = AqJson(1) })
            .Should().BeOfType<DiscoveredSensorDevice>(
                "AirQuality must produce DiscoveredSensorDevice (SensorClusterIds invariant)");
    }
}
