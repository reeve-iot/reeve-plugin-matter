using AwesomeAssertions;
using Reeve.PluginAbstractions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterCompositionTests
{
    private const uint Thermostat = MatterClusterMapper.ClusterThermostat;
    private const uint Humidity = MatterClusterMapper.ClusterRelativeHumidityMeasurement;
    private const uint Temperature = MatterClusterMapper.ClusterTemperatureMeasurement;
    private const uint Illuminance = MatterClusterMapper.ClusterIlluminanceMeasurement;
    private const uint Occupancy = MatterClusterMapper.ClusterOccupancySensing;
    private const uint ThermostatType = MatterClusterMapper.DeviceTypeThermostat;
    private const uint TemperatureSensorType = 0x0302;
    private const uint BooleanState = MatterClusterMapper.ClusterBooleanState;
    private const uint AirQuality = MatterClusterMapper.ClusterAirQuality;
    private const uint Pm25 = MatterClusterMapper.ClusterPm25Concentration;
    private const uint FanControl = MatterClusterMapper.ClusterFanControl;

    private static ComposableEndpoint Endpoint(ushort id, uint deviceType, params uint[] clusters)
    {
        var attributes = clusters.ToDictionary(c => c, c => c == Thermostat ? """{"0":2100}""" : "{}");
        TypedDiscoveredDevice Map(IReadOnlyDictionary<uint, string> input) =>
            MatterClusterMapper.Map(MatterPlugin.DeviceSourceId(1, id), "Node", input, [deviceType]);
        return new ComposableEndpoint(id, Map(attributes) is DiscoveredSensorDevice, attributes, attributes, Map);
    }

    private static ComposableEndpoint Hot(ushort id, params uint[] extra) => Endpoint(id, ThermostatType, [Thermostat, .. extra]);

    private static ComposableEndpoint Fan(ushort id) => Endpoint(id, MatterClusterMapper.DeviceTypeFan, FanControl);

    private static ComposableEndpoint Probe(ushort id, params uint[] clusters) => Endpoint(id, TemperatureSensorType, clusters);

    private static IEnumerable<(ushort Anchor, (ushort Endpoint, uint[] Clusters)[] Members)> Shape(
        IReadOnlyList<StoredComposition> compositions) =>
        compositions.Select(c => (c.Anchor, c.Members.Select(m => (m.EndpointId, m.Clusters)).ToArray()));

    [Fact]
    public void AMeasurementEndpoint_JoinsTheDeviceThatCanHoldItsReading()
    {
        var result = MatterComposition.Decide([Hot(1), Probe(2, Humidity, Temperature)]);

        var composition = result.Single(c => c.Anchor == 1);
        composition.Members.Should().ContainSingle().Which.Should().BeEquivalentTo(
            new StoredComposedMember(2, [Humidity]), "the thermostat already shows a temperature");
    }

    [Fact]
    public void AThermostatAndAnEndpointOfTemperatureAndHumidity_GiveClimateWithHumidityAndASensorOfTheTemperature()
    {
        var result = MatterComposition.Decide([Hot(1), Probe(2, Humidity, Temperature)]);

        result.Select(c => c.Anchor).Should().Equal((ushort)1, (ushort)2);
        result[0].Members.Should().ContainSingle().Which.Clusters.Should().Equal(Humidity);
        result[1].Members.Should().BeEmpty("the sensor keeps the temperature of its own endpoint");
        MatterComposition.RetiredEndpoints(result).Should().BeEmpty("endpoint 2 still anchors the temperature");
        MatterComposition.ReadingsMovedElsewhere(result, 2).Should().Equal(Humidity);
    }

    [Fact]
    public void ALeakDetectorBesideATemperatureProbe_LosesNoReading()
    {
        var leak = Endpoint(2, MatterClusterMapper.DeviceTypeWaterLeakDetector, BooleanState, Humidity);

        var result = MatterComposition.Decide([Probe(1, Temperature), leak]);

        result.Select(c => c.Anchor).Should().Equal((ushort)1, (ushort)2);
        result[0].Members.Should().ContainSingle().Which.Should().BeEquivalentTo(new StoredComposedMember(2, [Humidity]));
        MatterComposition.ReadingsMovedElsewhere(result, 2).Should().Equal(Humidity);
        MatterComposition.RetiredEndpoints(result).Should().BeEmpty("the leak alarm stays on its own endpoint's device");
    }

    [Fact]
    public void TwoTemperatureProbes_TheSecondStartsAnotherSensor_AndKeepsItsOtherReadingsOnTheFirst()
    {
        var result = MatterComposition.Decide([Probe(1, Temperature), Probe(2, Temperature, Humidity)]);

        result.Select(c => c.Anchor).Should().Equal((ushort)1, (ushort)2);
        result[0].Members.Should().ContainSingle().Which.Should().BeEquivalentTo(new StoredComposedMember(2, [Humidity]));
        MatterComposition.RetiredEndpoints(result).Should().BeEmpty();
    }

    [Fact]
    public void AnAirQualityEndpointBesideAFan_StaysItsOwnDevice()
    {
        var airQuality = Endpoint(2, 0x002C, AirQuality, Pm25);

        MatterComposition.Decide([Fan(1), airQuality]).Should().BeEmpty();
    }

    [Fact]
    public void AMemberWithItsOwnBattery_HandsTheBatteryToTheDeviceHoldingItsReadings()
    {
        var attributes = new Dictionary<uint, string>
        {
            [Humidity] = "{}",
            [MatterClusterMapper.ClusterPowerSource] = """{"12":180,"14":1}""",
        };
        TypedDiscoveredDevice Map(IReadOnlyDictionary<uint, string> input) =>
            MatterClusterMapper.Map(MatterPlugin.DeviceSourceId(1, 2), "Node", input, [TemperatureSensorType]);
        var member = new ComposableEndpoint(2, true, attributes, attributes.Where(a => a.Key == Humidity).ToDictionary(), Map);

        var result = MatterComposition.Decide([Probe(1, Temperature), member]);

        result.Should().ContainSingle().Which.Members.Single().Clusters.Should().Contain(MatterClusterMapper.ClusterPowerSource);
    }

    [Fact]
    public void SeveralMeasurementEndpointsWithDisjointReadings_FormOneSensor()
    {
        var result = MatterComposition.Decide([Probe(1, Temperature), Probe(2, Humidity), Probe(3, Illuminance)]);

        var composition = result.Should().ContainSingle().Subject;
        composition.Anchor.Should().Be(1);
        composition.Members.Select(m => m.EndpointId).Should().Equal((ushort)2, (ushort)3);
    }

    [Fact]
    public void ASecondProbeThatBringsNothingNew_StaysSeparate()
        => MatterComposition.Decide([Probe(1, Temperature), Probe(2, Temperature)]).Should().BeEmpty();

    [Fact]
    public void AThermostatDoesNotTakeAnotherTemperatureReading()
        => MatterComposition.Decide([Hot(1), Probe(2, Temperature)]).Should().BeEmpty();

    [Fact]
    public void AReadingTheHostTypeHasNoFieldFor_KeepsTheEndpointSeparate()
        => MatterComposition.Decide([Hot(1), Probe(2, Illuminance)]).Should().BeEmpty();

    [Fact]
    public void AReadingTheHostAlreadyShows_KeepsItsEarlierSource()
    {
        var result = MatterComposition.Decide([Hot(1), Probe(2, Humidity), Probe(3, Humidity, Illuminance)]);

        var composition = result.Should().ContainSingle().Subject;
        composition.Members.Should().ContainSingle().Which.EndpointId.Should().Be(2);
        MatterComposition.ReadingsMovedElsewhere(result, 3).Should().BeEmpty("endpoint 3 keeps the readings the thermostat did not take");
    }

    [Fact]
    public void ADeviceThatCanHoldTheReadingAndComesFirst_TakesItBeforeALaterOne()
    {
        var result = MatterComposition.Decide([Hot(1), Hot(2), Probe(3, Humidity)]);

        result.Should().ContainSingle().Which.Anchor.Should().Be(1);
    }

    [Fact]
    public void TheDecisionDoesNotDependOnTheOrderTheEndpointsWereRead()
    {
        var one = MatterComposition.Decide([Hot(1), Probe(2, Humidity), Probe(3, Temperature, Illuminance)]);
        var other = MatterComposition.Decide([Probe(3, Temperature, Illuminance), Probe(2, Humidity), Hot(1)]);

        Shape(other).Should().BeEquivalentTo(Shape(one));
    }

    [Fact]
    public void AnEndpointThatIsNotMeasurementOnly_IsNeverAbsorbed()
        => MatterComposition.Decide([Hot(1), Probe(2, Humidity) with { IsMeasurement = false }]).Should().BeEmpty();

    [Fact]
    public void ADifferentReadingOfASensor_JoinsItWhateverItsDeviceType()
        => MatterComposition.Decide([Probe(1, Temperature), Probe(2, Occupancy)])
            .Should().ContainSingle().Which.Members.Single().Clusters.Should().Equal(Occupancy);

    [Fact]
    public void EachBridgedNode_GroupsOnlyTheEndpointsItsOwnPartsListNames()
    {
        var owners = MatterComposition.BridgedNodeOwners(new Dictionary<ushort, IReadOnlyList<ushort>>
        {
            [3] = new ushort[] { 4, 5 },
            [6] = new ushort[] { 7, 8 },
        });

        owners.Should().Contain(new KeyValuePair<ushort, ushort>(4, 3)).And.Contain(new KeyValuePair<ushort, ushort>(8, 6));
        var groups = owners.GroupBy(o => o.Value).ToDictionary(g => g.Key, g => g.Select(o => o.Key).ToHashSet());
        var endpoints = new[] { Probe(4, Temperature), Probe(5, Humidity), Probe(7, Temperature), Probe(8, Humidity) };

        var compositions = groups.SelectMany(g => MatterComposition.Decide(endpoints.Where(e => g.Value.Contains(e.EndpointId)).ToList()))
            .OrderBy(c => c.Anchor).ToList();

        compositions.Select(c => (c.Anchor, c.Members.Single().EndpointId))
            .Should().Equal(((ushort)4, (ushort)5), ((ushort)7, (ushort)8));
    }

    [Fact]
    public void AnEndpointNamedByTwoBridgedNodes_BelongsToNeither()
    {
        var owners = MatterComposition.BridgedNodeOwners(new Dictionary<ushort, IReadOnlyList<ushort>>
        {
            [3] = new ushort[] { 4, 9 },
            [6] = new ushort[] { 7, 9 },
        });

        owners.Should().NotContainKey(9);
        owners[4].Should().Be(3);
    }
}
