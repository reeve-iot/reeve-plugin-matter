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
        var attributes = clusters.ToDictionary(
            c => c, c => c == Thermostat ? """{"0":2100}""" : c == BooleanState ? """{"0":true}""" : "{}");
        TypedDiscoveredDevice Map(IReadOnlyDictionary<uint, string> input) =>
            MatterClusterMapper.Map(MatterPlugin.DeviceSourceId(1, id), "Node", input, [deviceType]);
        TypedDiscoveredDevice MapWithoutContext(IReadOnlyDictionary<uint, string> input) =>
            MatterClusterMapper.Map(MatterPlugin.DeviceSourceId(1, id), "Node", input, 0u);
        return new ComposableEndpoint(
            id, Map(attributes) is DiscoveredSensorDevice, attributes, attributes, Map, MapWithoutContext, [deviceType]);
    }

    private static ComposableEndpoint Hot(ushort id, params uint[] extra) => Endpoint(id, ThermostatType, [Thermostat, .. extra]);

    private static ComposableEndpoint Fan(ushort id) => Endpoint(id, MatterClusterMapper.DeviceTypeFan, FanControl);

    private static ComposableEndpoint Probe(ushort id, params uint[] clusters) => Endpoint(id, TemperatureSensorType, clusters);

    private static DiscoveredSensorDevice Shown(IReadOnlyCollection<ComposableEndpoint> group, IReadOnlyList<StoredComposition> compositions, ushort anchor)
    {
        var byId = group.ToDictionary(e => e.EndpointId);
        var composition = compositions.Single(c => c.Anchor == anchor);
        var own = MatterComposition.OwnReadings(compositions, anchor, byId[anchor].Clusters);
        var members = composition.Members.Select(m =>
            new ComposedMember(m.EndpointId, m.Clusters.ToDictionary(c => c, c => byId[m.EndpointId].Clusters[c])));
        return (DiscoveredSensorDevice)MatterComposition.Project<TypedDiscoveredDevice>(
            (endpoint, clusters) => byId[endpoint].Map(clusters),
            (first, second) => first is DiscoveredSensorDevice a && second is DiscoveredSensorDevice b
                ? MatterDeviceFields.Merge(a, b)
                : null,
            device => device is DiscoveredSensorDevice, anchor, own, members)!;
    }

    private static IEnumerable<(ushort Anchor, (ushort Endpoint, uint[] Clusters)[] Members)> Shape(
        IReadOnlyList<StoredComposition> compositions) =>
        compositions.Select(c => (c.Anchor, c.Members.Select(m => (m.EndpointId, m.Clusters)).ToArray()));

    [Fact]
    public void AMeasurementEndpoint_JoinsTheDeviceThatCanHoldItsReading()
    {
        var result = MatterComposition.Decide([Hot(1), Probe(2, Humidity, Temperature)]);

        var composition = result.Single(c => c.Anchor == 1);
        composition.Members.Should().ContainSingle().Which.Should().BeEquivalentTo(
            new StoredComposedMember(2, [Humidity], [TemperatureSensorType]), "the thermostat already shows a temperature");
    }

    [Fact]
    public void AThermostatAndAnEndpointOfTemperatureAndHumidity_GiveClimateWithHumidityAndASensorOfTheTemperature()
    {
        var result = MatterComposition.Decide([Hot(1), Probe(2, Humidity, Temperature)]);

        result.Select(c => c.Anchor).Should().Equal((ushort)1, (ushort)2);
        result[0].Members.Should().ContainSingle().Which.Clusters.Should().Equal(Humidity);
        result[1].Members.Should().BeEmpty("the sensor keeps the temperature of its own endpoint");
        MatterComposition.RetiredEndpoints(result).Should().BeEmpty("endpoint 2 still anchors the temperature");
        MatterComposition.DeviceOf(result, 2, Humidity).Should().Be(1);
        MatterComposition.DeviceOf(result, 2, Temperature).Should().Be(2);
    }

    [Fact]
    public void ALeakDetectorBesideATemperatureProbe_KeepsTheLeakAlarmTyped_AndLosesNoReading()
    {
        var group = new[] { Probe(1, Temperature), Endpoint(2, MatterClusterMapper.DeviceTypeWaterLeakDetector, BooleanState, Humidity) };

        var result = MatterComposition.Decide(group);

        var composition = result.Should().ContainSingle().Subject;
        composition.Anchor.Should().Be(1);
        composition.Members.Should().ContainSingle().Which.Clusters.Should().BeEquivalentTo([BooleanState, Humidity]);
        MatterComposition.RetiredEndpoints(result).Should().Equal((ushort)2);
        var shown = Shown(group, result, 1);
        new object?[] { shown.Temperature, shown.Humidity, shown.LeakDetected }.Should().NotContainNulls();
        shown.UnmappedProperties.Should().BeNullOrEmpty("the alarm is a typed field, not an untyped boolean");
    }

    [Fact]
    public void ALeakDetectorOnTheLowerEndpoint_GivesTheSameDevice()
    {
        var group = new[] { Endpoint(1, MatterClusterMapper.DeviceTypeWaterLeakDetector, BooleanState, Humidity), Probe(2, Temperature) };

        var result = MatterComposition.Decide(group);

        var shown = Shown(group, result, result.Single().Anchor);
        new object?[] { shown.Temperature, shown.Humidity, shown.LeakDetected }.Should().NotContainNulls();
    }

    [Fact]
    public void AContactSensorBesideATemperatureProbe_KeepsTheContactTyped_AndLosesNoReading()
    {
        var group = new[] { Probe(1, Temperature), Endpoint(2, MatterClusterMapper.DeviceTypeContactSensor, BooleanState, Humidity) };

        var result = MatterComposition.Decide(group);

        var shown = Shown(group, result, result.Single().Anchor);
        new object?[] { shown.Temperature, shown.Humidity, shown.ContactOpen }.Should().NotContainNulls();
        shown.UnmappedProperties.Should().BeNullOrEmpty();
    }

    [Fact]
    public void TwoContactSensors_StayTwoDevices_BecauseTheirFieldIsTaken()
    {
        var group = new[]
        {
            Endpoint(1, MatterClusterMapper.DeviceTypeContactSensor, BooleanState),
            Endpoint(2, MatterClusterMapper.DeviceTypeContactSensor, BooleanState),
        };

        MatterComposition.Decide(group).Should().BeEmpty();
    }

    [Fact]
    public void AHumidityNextToAThermostat_JoinsTheClimateDevice_ButAnAlarmNeverDoes()
    {
        var group = new[] { Hot(1), Endpoint(2, MatterClusterMapper.DeviceTypeWaterLeakDetector, BooleanState, Humidity) };

        var result = MatterComposition.Decide(group);

        result.Single(c => c.Anchor == 1).Members.Should().ContainSingle().Which.Clusters.Should().Equal(Humidity);
        MatterComposition.DeviceOf(result, 2, Humidity).Should().Be(1);
        MatterComposition.DeviceOf(result, 2, BooleanState).Should().Be(2);
        MatterComposition.RetiredEndpoints(result).Should().BeEmpty("the leak alarm stays on the leak endpoint's own device");
    }

    [Fact]
    public void TwoTemperatureProbes_TheSecondStartsAnotherSensor_AndKeepsItsOtherReadingsOnTheFirst()
    {
        var result = MatterComposition.Decide([Probe(1, Temperature), Probe(2, Temperature, Humidity)]);

        result.Select(c => c.Anchor).Should().Equal((ushort)1, (ushort)2);
        result[0].Members.Should().ContainSingle().Which.Should().BeEquivalentTo(new StoredComposedMember(2, [Humidity], [TemperatureSensorType]));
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
        var member = new ComposableEndpoint(
            2, true, attributes, attributes.Where(a => a.Key == Humidity).ToDictionary(), Map, Map);

        var result = MatterComposition.Decide([Probe(1, Temperature), member]);

        result.Should().ContainSingle().Which.Members.Single().Clusters.Should().Contain(MatterClusterMapper.ClusterPowerSource);
    }

    [Fact]
    public void ABatteryAMemberDoesNotServe_IsNotTakenFromIt()
    {
        var attributes = new Dictionary<uint, string>
        {
            [Humidity] = "{}",
            [MatterClusterMapper.ClusterPowerSource] = """{"12":180,"14":1}""",
        };
        TypedDiscoveredDevice Map(IReadOnlyDictionary<uint, string> input) =>
            MatterClusterMapper.Map(MatterPlugin.DeviceSourceId(1, 2), "Node", input, [TemperatureSensorType]);
        var member = new ComposableEndpoint(
            2, true, attributes, attributes.Where(a => a.Key == Humidity).ToDictionary(), Map, Map,
            Served: new HashSet<uint> { Humidity });

        var result = MatterComposition.Decide([Probe(1, Temperature), member]);

        result.Should().ContainSingle().Which.Members.Single().Clusters.Should().Equal(Humidity);
    }

    [Fact]
    public void AReadingThatMapsDifferentlyWithoutItsEndpointsContext_NeverJoinsAnotherDevice()
    {
        var attributes = new Dictionary<uint, string> { [Humidity] = "{}" };
        TypedDiscoveredDevice Map(IReadOnlyDictionary<uint, string> input) =>
            MatterClusterMapper.Map(MatterPlugin.DeviceSourceId(1, 2), "Node", input, [TemperatureSensorType]);
        TypedDiscoveredDevice MapWithoutContext(IReadOnlyDictionary<uint, string> input) =>
            MatterClusterMapper.Map(MatterPlugin.DeviceSourceId(1, 2), "Node", new Dictionary<uint, string>(), 0u);
        var member = new ComposableEndpoint(2, true, attributes, attributes, Map, MapWithoutContext, [TemperatureSensorType]);

        MatterComposition.Decide([Hot(1), member]).Should().BeEmpty();
    }

    [Fact]
    public void AReadingTheAssignmentGivesAMember_IsNeverTheAnchorsOwnReading()
    {
        var group = new[] { Hot(1), Probe(2, Humidity) };
        var result = MatterComposition.Decide(group);
        var held = new Dictionary<uint, string> { [Thermostat] = "{}", [Humidity] = "{}" };

        MatterComposition.OwnReadings(result, 1, held).Keys.Should().Equal(Thermostat);
        MatterComposition.DeviceShowing(result, 2, Humidity).Should().Be((ushort)1);
        MatterComposition.DeviceShowing(result, 1, Humidity).Should().BeNull();
        MatterComposition.DeviceShowing(result, 2, Temperature).Should().BeNull("the endpoint is retired and the reading is assigned to no device");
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
        MatterComposition.DeviceOf(result, 3, Humidity).Should().Be(3);
        MatterComposition.DeviceOf(result, 3, Illuminance).Should().Be(3, "endpoint 3 keeps the readings the thermostat did not take");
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
