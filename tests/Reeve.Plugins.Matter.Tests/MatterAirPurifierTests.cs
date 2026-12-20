using AwesomeAssertions;
using Reeve.Contracts.Devices.Canonical;
using Reeve.PluginAbstractions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterAirPurifierTests
{
    private const string SourceId = "77:1";
    private const uint Hepa = MatterClusterMapper.ClusterHepaFilterMonitoring;
    private const uint Carbon = MatterClusterMapper.ClusterActivatedCarbonFilterMonitoring;
    private const uint FanControl = MatterClusterMapper.ClusterFanControl;
    private const uint OnOff = MatterClusterMapper.ClusterOnOff;
    private const uint AirQuality = MatterClusterMapper.ClusterAirQuality;
    private const uint Temperature = MatterClusterMapper.ClusterTemperatureMeasurement;
    private const uint Humidity = MatterClusterMapper.ClusterRelativeHumidityMeasurement;
    private const uint Pm25 = MatterClusterMapper.ClusterPm25Concentration;
    private const uint CarbonMonoxide = MatterClusterMapper.ClusterCarbonMonoxideConcentration;
    private const uint AirQualitySensorType = 0x002C;
    private const uint TemperatureSensorType = 0x0302;
    private const uint PurifierType = MatterClusterMapper.DeviceTypeAirPurifier;

    private const string FilterJson = """{"0":40,"1":1,"2":1,"65528":[],"65529":[0],"65531":[0,1,2]}""";
    private const string FilterWithoutResetJson = """{"0":40,"2":1,"65529":[],"65531":[0,2]}""";
    private const string FanJson = """{"0":0,"2":0,"3":0,"11":0,"65531":[0,2,3,11]}""";

    private static Dictionary<uint, string> Purifier(params (uint Cluster, string Json)[] extra)
    {
        var clusters = new Dictionary<uint, string> { [FanControl] = FanJson };
        foreach (var (cluster, json) in extra) clusters[cluster] = json;
        return clusters;
    }

    private static DiscoveredAirPurifierDevice Discover(IReadOnlyDictionary<uint, string> clusters) =>
        MatterClusterMapper.Map(SourceId, "Purifier", clusters, [PurifierType])
            .Should().BeOfType<DiscoveredAirPurifierDevice>().Subject;

    private static AirPurifierDevice State(IReadOnlyDictionary<uint, string> clusters) =>
        MatterStateTranslator.Translate(Guid.Empty, SourceId, "Purifier", clusters, true, null, PurifierType)
            .Should().BeOfType<AirPurifierDevice>().Subject;

    private static DeviceCommand Command(string key, CapabilityKind kind, string? token = null, bool? flag = null) =>
        new(DeviceType.AirPurifier, [new DeviceCommandValue(key, kind, TokenValue: token, BoolValue: flag)]);

    [Fact]
    public void A_purifier_with_both_filters_declares_each_filter_and_the_resets_it_accepts()
    {
        var device = Discover(Purifier((OnOff, """{"0":false}"""), (Hepa, FilterJson), (Carbon, FilterJson)));

        device.State.IsControllable.Should().BeTrue();
        device.HepaFilterLife.Should().NotBeNull();
        device.CarbonFilterLife.Should().NotBeNull();
        device.HepaFilterChange!.AllowedValues.Should().Equal(FilterChangeIndicationTokens.All);
        device.CarbonFilterChange.Should().NotBeNull();
        device.HepaFilterLife!.StateKey.Should().NotBe(device.CarbonFilterLife!.StateKey);
        device.Command!.AllowedValues.Should().Equal(AirPurifierCommandTokens.ResetHepaFilter, AirPurifierCommandTokens.ResetCarbonFilter);
    }

    [Fact]
    public void A_filter_that_does_not_accept_the_reset_declares_its_life_but_no_reset_verb()
    {
        var device = Discover(Purifier((Hepa, FilterWithoutResetJson), (Carbon, FilterJson)));

        device.HepaFilterLife.Should().NotBeNull();
        device.Command!.AllowedValues.Should().Equal(AirPurifierCommandTokens.ResetCarbonFilter);
    }

    [Fact]
    public void A_fan_only_purifier_declares_only_what_it_serves()
    {
        var device = Discover(Purifier());

        device.FanMode.Should().NotBeNull();
        device.SpeedPercent.Should().NotBeNull();
        device.Direction.Should().NotBeNull();
        new object?[]
        {
            device.HepaFilterLife, device.CarbonFilterLife, device.HepaFilterChange, device.CarbonFilterChange, device.Command,
            device.AirQuality, device.Temperature, device.Humidity, device.Pm25, device.Co2, device.Voc,
        }.Should().AllSatisfy(member => member.Should().BeNull());
    }

    [Fact]
    public void A_purifier_reports_the_readings_of_the_clusters_it_serves_and_the_air_quality_ordinal()
    {
        var clusters = Purifier(
            (Temperature, """{"0":2150}"""), (Humidity, """{"0":4800}"""),
            (Pm25, """{"0":12.0,"8":0,"10":1,"11":1}"""), (AirQuality, """{"0":3}"""));

        var device = Discover(clusters);
        var state = State(clusters);

        device.Temperature.Should().NotBeNull();
        device.AirQuality!.AllowedValues.Should().Equal(AirQualityTokens.All);
        device.UnmappedProperties.Should().BeNullOrEmpty("the air quality is typed on a purifier");
        state.Temperature.Should().Be(21.5);
        state.Humidity.Should().Be(48);
        state.AirQuality.Should().Be(AirQualityTokens.Moderate);
    }

    [Fact]
    public void An_unknown_air_quality_is_not_reported()
    {
        State(Purifier((AirQuality, """{"0":0}"""))).AirQuality.Should().BeNull();
    }

    [Theory]
    [InlineData(0, 100, FilterChangeIndicationTokens.Ok)]
    [InlineData(1, 35, FilterChangeIndicationTokens.Warning)]
    [InlineData(2, 0, FilterChangeIndicationTokens.Critical)]
    public void Each_filter_reports_its_life_and_change_indication_apart(int indication, int condition, string token)
    {
        var state = State(Purifier(
            (Hepa, $$"""{"0":{{condition}},"2":{{indication}}}"""), (Carbon, """{"0":77,"2":0}""")));

        state.HepaFilterLife.Should().Be(condition);
        state.HepaFilterChange.Should().Be(token);
        state.CarbonFilterLife.Should().Be(77);
        state.CarbonFilterChange.Should().Be(FilterChangeIndicationTokens.Ok);
    }

    [Theory]
    [InlineData("""{"0":0}""", false)]
    [InlineData("""{"0":3}""", true)]
    [InlineData("""{"0":5}""", true)]
    public void Without_OnOff_the_purifier_is_on_while_its_fan_runs(string fanJson, bool expected)
    {
        State(new Dictionary<uint, string> { [FanControl] = fanJson }).IsOn.Should().Be(expected);
    }

    [Fact]
    public void OnOff_decides_whether_the_purifier_is_on_when_the_device_has_it()
    {
        var clusters = Purifier((OnOff, """{"0":false}"""));
        clusters[FanControl] = """{"0":3}""";

        State(clusters).IsOn.Should().BeFalse();
        Discover(clusters).State.StateKey.Should().Be("on_off");
        Discover(Purifier()).State.StateKey.Should().Be("fan_mode_on");
    }

    [Fact]
    public void Switching_on_writes_OnOff_when_the_device_has_it_and_the_fan_mode_otherwise()
    {
        var on = Command("airpurifier.isOn", CapabilityKind.Toggle, flag: true);

        MatterCommandTranslator.Translate(on, Purifier((OnOff, """{"0":false}"""))).Should().ContainSingle()
            .Which.ClusterId.Should().Be(OnOff);
        var viaFan = MatterCommandTranslator.Translate(on, Purifier()).Should().ContainSingle().Subject;
        (viaFan.ClusterId, viaFan.ValueJson).Should().Be((FanControl, "4"));
    }

    [Theory]
    [InlineData(AirPurifierCommandTokens.ResetHepaFilter, Hepa)]
    [InlineData(AirPurifierCommandTokens.ResetCarbonFilter, Carbon)]
    public void A_reset_invokes_ResetCondition_on_the_cluster_of_its_filter_and_writes_nothing(string verb, uint cluster)
    {
        var snapshot = Purifier((Hepa, FilterJson), (Carbon, FilterJson));
        var command = Command("airpurifier.command", CapabilityKind.Enum, verb);

        MatterCommandTranslator.TranslateInvokes(command, snapshot).Should().ContainSingle()
            .Which.Should().Be(new MatterCommandTranslator.ClusterInvoke(cluster, 0x00, "{}"));
        MatterCommandTranslator.Translate(command, snapshot).Should().BeEmpty();
    }

    [Fact]
    public void A_reset_of_a_filter_the_device_lacks_is_not_sent()
    {
        var command = Command("airpurifier.command", CapabilityKind.Enum, AirPurifierCommandTokens.ResetCarbonFilter);

        MatterCommandTranslator.TranslateInvokes(command, Purifier((Hepa, FilterJson))).Should().BeEmpty();
        MatterCommandTranslator.TranslateInvokes(command, null).Should().BeEmpty();
        MatterCommandTranslator.ReachesTheWire(DeviceType.AirPurifier, command.Values[0], Purifier((Hepa, FilterJson)))
            .Should().BeFalse();
    }

    [Fact]
    public void The_cluster_a_reset_needs_is_one_the_command_asks_to_have_read()
    {
        var command = Command("airpurifier.command", CapabilityKind.Enum, AirPurifierCommandTokens.ResetHepaFilter);

        MatterCommandTranslator.ClustersConsultedBy(command, Purifier()).Should().Contain(Hepa);
    }

    private static ComposableEndpoint Endpoint(ushort id, uint deviceType, params (uint Cluster, string Json)[] clusters)
    {
        var attributes = clusters.ToDictionary(c => c.Cluster, c => c.Json);
        TypedDiscoveredDevice Map(IReadOnlyDictionary<uint, string> input) =>
            MatterClusterMapper.Map(MatterPlugin.DeviceSourceId(1, id), "Node", input, [deviceType]);
        TypedDiscoveredDevice MapWithoutContext(IReadOnlyDictionary<uint, string> input) =>
            MatterClusterMapper.Map(MatterPlugin.DeviceSourceId(1, id), "Node", input, 0u);
        return new ComposableEndpoint(
            id, Map(attributes) is DiscoveredSensorDevice, attributes, attributes, Map, MapWithoutContext, [deviceType]);
    }

    private static TypedDiscoveredDevice Shown(
        IReadOnlyCollection<ComposableEndpoint> group, IReadOnlyList<StoredComposition> compositions, ushort anchor)
    {
        var byId = group.ToDictionary(e => e.EndpointId);
        var composition = compositions.Single(c => c.Anchor == anchor);
        var members = composition.Members.Select(m =>
            new ComposedMember(m.EndpointId, m.Clusters.ToDictionary(c => c, c => byId[m.EndpointId].Clusters[c])));
        return MatterComposition.Project<TypedDiscoveredDevice>(
            (endpoint, clusters) => byId[endpoint].Map(clusters),
            (first, second) => first is DiscoveredSensorDevice a && second is DiscoveredSensorDevice b
                ? MatterDeviceFields.Merge(a, b)
                : null,
            device => device is DiscoveredSensorDevice, anchor,
            MatterComposition.OwnReadings(compositions, anchor, byId[anchor].Clusters), members)!;
    }

    [Fact]
    public void The_readings_of_the_sensor_endpoints_of_a_purifier_land_on_the_purifier_and_nothing_is_lost()
    {
        var group = new[]
        {
            Endpoint(1, PurifierType, (FanControl, FanJson)),
            Endpoint(2, AirQualitySensorType, (AirQuality, """{"0":2}"""), (Pm25, """{"0":9.0,"8":0,"10":1,"11":1}"""),
                (CarbonMonoxide, """{"0":1.0,"8":0,"10":0,"11":1}""")),
            Endpoint(3, TemperatureSensorType, (Temperature, """{"0":2000}""")),
        };

        var result = MatterComposition.Decide(group);

        var purifier = Shown(group, result, 1).Should().BeOfType<DiscoveredAirPurifierDevice>().Subject;
        new object?[] { purifier.Temperature, purifier.Pm25, purifier.AirQuality }.Should().NotContainNulls();
        MatterComposition.DeviceOf(result, 3, Temperature).Should().Be(1);
        MatterComposition.DeviceOf(result, 2, AirQuality).Should().Be(1);
        MatterComposition.DeviceOf(result, 2, CarbonMonoxide).Should().Be(2, "a purifier has no carbon monoxide field, so a sensor keeps it");
        MatterComposition.RetiredEndpoints(result).Should().Equal((ushort)3);
    }

    [Fact]
    public void A_fan_takes_none_of_those_readings_because_it_has_no_field_for_them()
    {
        var group = new[]
        {
            Endpoint(1, MatterClusterMapper.DeviceTypeFan, (FanControl, FanJson)),
            Endpoint(2, AirQualitySensorType, (AirQuality, """{"0":2}"""), (Pm25, """{"0":9.0,"8":0,"10":1,"11":1}""")),
        };

        MatterComposition.Decide(group).Should().BeEmpty();
    }

    [Fact]
    public void A_reading_that_a_sensor_shows_only_as_an_untyped_property_stays_with_the_sensor_when_the_host_has_no_field_for_it()
    {
        var group = new[]
        {
            Endpoint(1, MatterClusterMapper.DeviceTypeThermostat, (MatterClusterMapper.ClusterThermostat, """{"0":2100}""")),
            Endpoint(2, AirQualitySensorType, (AirQuality, """{"0":2}""")),
        };

        MatterComposition.Decide(group).Should().BeEmpty();
    }
}
