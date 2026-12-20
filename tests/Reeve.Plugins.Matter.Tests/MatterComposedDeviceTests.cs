using System.Text;
using System.Text.Json.Nodes;
using AwesomeAssertions;
using Reeve.Contracts.Devices.Canonical;
using Reeve.PluginAbstractions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterComposedDeviceTests
{
    private const uint Descriptor = MatterClusterMapper.ClusterDescriptor;
    private const uint Thermostat = MatterClusterMapper.ClusterThermostat;
    private const uint Humidity = MatterClusterMapper.ClusterRelativeHumidityMeasurement;
    private const uint Temperature = MatterClusterMapper.ClusterTemperatureMeasurement;
    private const uint Illuminance = MatterClusterMapper.ClusterIlluminanceMeasurement;
    private const ulong NodeId = 910UL;

    private static string Source(ushort ep) => MatterPlugin.DeviceSourceId(NodeId, ep);

    private static void Parts(MatterStateHarness h, params ushort[] endpoints) =>
        h.Adapter.SetClusterForEndpoint(0, Descriptor,
            $$"""{"0":[{"0":22,"1":1}],"1":[{{Descriptor}}],"3":[{{string.Join(",", endpoints)}}]}""");

    private static void Sensor(MatterStateHarness h, ushort ep, params (uint Cluster, string Json)[] clusters)
    {
        h.Adapter.SetClusterForEndpoint(ep, Descriptor,
            $$"""{"0":[{"0":770,"1":1}],"1":[{{Descriptor}}{{string.Concat(clusters.Select(c => "," + c.Cluster))}}]}""");
        foreach (var (cluster, json) in clusters) h.Adapter.SetClusterForEndpoint(ep, cluster, json);
    }

    private static void TypedEndpoint(MatterStateHarness h, ushort ep, uint deviceType, params (uint Cluster, string Json)[] clusters)
    {
        h.Adapter.SetClusterForEndpoint(ep, Descriptor,
            $$"""{"0":[{"0":{{deviceType}},"1":1}],"1":[{{Descriptor}}{{string.Concat(clusters.Select(c => "," + c.Cluster))}}]}""");
        foreach (var (cluster, json) in clusters) h.Adapter.SetClusterForEndpoint(ep, cluster, json);
    }

    private static void ThermostatEndpoint(MatterStateHarness h, ushort ep)
    {
        h.Adapter.SetClusterForEndpoint(ep, Descriptor,
            $$"""{"0":[{"0":769,"1":1}],"1":[{{Descriptor}},{{Thermostat}}]}""");
        h.Adapter.SetClusterForEndpoint(ep, Thermostat, """{"0": 2100}""");
    }

    private static Task Discover(MatterStateHarness h) =>
        h.Plugin.EmitDiscoveryForNodeAsync(h.MakeNode(NodeId), "Node", CancellationToken.None);

    private static async Task<StoredNode> Stored(MatterStateHarness h) => (await h.Plugin.FabricStore.GetNodeAsync(NodeId))!;

    private static MatterStateHarness SeveralSensorEndpoints()
    {
        var h = MatterStateHarness.Create();
        Parts(h, 1, 2, 3);
        Sensor(h, 1, (Temperature, """{"0": 2050}"""));
        Sensor(h, 2, (Humidity, """{"0": 4000}"""));
        Sensor(h, 3, (Illuminance, """{"0": 12000}"""));
        return h;
    }

    [Fact]
    public async Task SeveralMeasurementEndpoints_ArePublishedAsOneSensorThatRetiresTheOtherSources()
    {
        var h = SeveralSensorEndpoints();

        await Discover(h);

        var sensor = h.Sink.Discovered.Should().ContainSingle().Which.Should().BeOfType<DiscoveredSensorDevice>().Subject;
        sensor.SourceId.Should().Be(Source(1));
        new object?[] { sensor.Temperature, sensor.Humidity, sensor.Illuminance }.Should().NotContainNulls();
        sensor.Replacements!.Select(r => r.OldSourceId).Should().BeEquivalentTo(Source(2), Source(3));
        sensor.Replacements!.Should().OnlyContain(r => r.NewSourceId == Source(1) && r.OldChannelSourceId == null && r.OldChannelNumber == null);
        h.Sink.Removed.Should().BeEmpty();
    }

    [Fact]
    public async Task TheStateOfAComposedDevice_UnionsTheReadingsOfItsEndpoints()
    {
        var h = SeveralSensorEndpoints();
        await Discover(h);

        var state = h.Sink.TypedStates.Last(s => s.SourceId == Source(1)).State.Should().BeOfType<SensorDevice>().Subject;
        new object?[] { state.Temperature, state.Humidity, state.Illuminance }.Should().NotContainNulls();
    }

    [Fact]
    public async Task AReportFromAMemberEndpoint_ReEmitsTheStateOfItsDevice()
    {
        var h = SeveralSensorEndpoints();
        await Discover(h);
        h.Sink.TypedStates.Clear();

        await h.DeliverSubscribeEventAsync(NodeId, 3, Illuminance, 0, "20000");

        h.Sink.TypedStates.Select(s => s.SourceId).Should().NotBeEmpty().And.OnlyContain(id => id == Source(1));
    }

    [Fact]
    public async Task ACompositionSurvivesARestart_AndStillRoutesMemberReports()
    {
        var first = SeveralSensorEndpoints();
        await Discover(first);

        var sink = new CapturingDeviceEventSink();
        var restarted = MatterStateHarness.RestartOver(first, sink);
        await restarted.DeliverSubscribeEventAsync(NodeId, 1, Temperature, 0, "2050");
        sink.TypedStates.Clear();
        await restarted.DeliverSubscribeEventAsync(NodeId, 2, Humidity, 0, "5000");

        sink.TypedStates.Select(s => s.SourceId).Should().NotBeEmpty().And.OnlyContain(id => id == Source(1));
        (await Stored(restarted)).Compositions.Should().ContainSingle().Which.Members.Should().HaveCount(2);
    }

    [Fact]
    public async Task APartialWalk_KeepsTheComposition_AndNeverBringsTheMemberBack()
    {
        var first = SeveralSensorEndpoints();
        await Discover(first);

        var sink = new CapturingDeviceEventSink();
        var restarted = MatterStateHarness.RestartOver(first, sink);
        foreach (var cluster in new[] { Descriptor, Illuminance }) restarted.Adapter.RemoveClusterForEndpoint(3, cluster);
        await Discover(restarted);

        sink.Discovered.Select(d => d.SourceId).Should().Equal(Source(1));
        sink.Discovered.OfType<DiscoveredSensorDevice>().Single().Illuminance.Should().NotBeNull();
        (await Stored(restarted)).Compositions.Should().ContainSingle().Which.Members.Select(m => m.EndpointId)
            .Should().Equal((ushort)2, (ushort)3);
    }

    [Fact]
    public async Task ARecordFromABuildThatKnewOnlyTheThermostatFold_IsReadAsTheEquivalentComposition()
    {
        var h = MatterStateHarness.Create();
        Parts(h, 1, 2);
        ThermostatEndpoint(h, 1);
        Sensor(h, 2, (Humidity, """{"0": 3500}"""));
        await Discover(h);

        var key = MatterFabricStore.NodeKeyFor(h.InstanceId, NodeId);
        var record = JsonNode.Parse(await h.Storage.GetBytesAsync(key))!.AsObject();
        record.Remove("compositions");
        record["measurementFold"] = new JsonObject
        {
            ["anchor"] = 1, ["members"] = new JsonArray(2), ["humidityEndpoint"] = 2,
        };
        await h.Storage.PutBytesAsync(key, Encoding.UTF8.GetBytes(record.ToJsonString()), options: null);
        h.Plugin.FabricStore.ClearNodeCache();

        var node = await Stored(h);

        var composition = node.Compositions.Should().ContainSingle().Subject;
        composition.Anchor.Should().Be(1);
        composition.Members.Should().ContainSingle().Which.Should().BeEquivalentTo(new StoredComposedMember(2, [Humidity]));
    }

    [Fact]
    public async Task EveryPublishOfTheAnchor_CarriesTheReplacements()
    {
        var h = SeveralSensorEndpoints();
        await Discover(h);
        h.Sink.Discovered.Clear();

        var epoch = MatterPluginTestSeam.SessionEpoch(h.Plugin);
        await MatterPluginTestSeam.RunSessionEstablishedReEmit(h.Plugin, epoch, CancellationToken.None);

        h.Sink.Discovered.Should().NotBeEmpty().And.OnlyContain(d => d.SourceId == Source(1))
            .And.OnlyContain(d => d.Replacements!.Count == 2);
    }

    private static MatterStateHarness ThermostatBesideAnEndpointOfTemperatureAndHumidity()
    {
        var h = MatterStateHarness.Create();
        Parts(h, 1, 2);
        ThermostatEndpoint(h, 1);
        Sensor(h, 2, (Temperature, """{"0": 2050}"""), (Humidity, """{"0": 4000}"""));
        return h;
    }

    [Fact]
    public async Task AThermostatBesideAnEndpointOfTemperatureAndHumidity_ShowsTheHumidityOnClimateAndTheTemperatureOnASensor()
    {
        var h = ThermostatBesideAnEndpointOfTemperatureAndHumidity();

        await Discover(h);

        var climate = h.Sink.Discovered.OfType<DiscoveredClimateDevice>().Should().ContainSingle().Subject;
        climate.SourceId.Should().Be(Source(1));
        climate.CurrentHumidity.Should().NotBeNull();
        climate.Replacements.Should().BeNullOrEmpty("the sensor endpoint keeps its own device");
        var sensor = h.Sink.Discovered.OfType<DiscoveredSensorDevice>().Should().ContainSingle().Subject;
        sensor.SourceId.Should().Be(Source(2));
        sensor.Temperature.Should().NotBeNull();
        sensor.Humidity.Should().BeNull("the climate device holds the humidity");
        h.Sink.Removed.Should().BeEmpty();
    }

    [Fact]
    public async Task EachReadingOfASplitEndpoint_ReportsToTheDeviceThatHoldsIt()
    {
        var h = ThermostatBesideAnEndpointOfTemperatureAndHumidity();
        await Discover(h);
        h.Sink.TypedStates.Clear();

        await h.DeliverSubscribeEventAsync(NodeId, 2, Humidity, 0, "5000");
        h.Sink.TypedStates.Select(s => s.SourceId).Should().NotBeEmpty().And.OnlyContain(id => id == Source(1));
        h.Sink.TypedStates.Clear();

        await h.DeliverSubscribeEventAsync(NodeId, 2, Temperature, 0, "2200");
        h.Sink.TypedStates.Select(s => s.SourceId).Should().NotBeEmpty().And.OnlyContain(id => id == Source(2));
    }

    [Fact]
    public async Task ASplitEndpointStaysSplitAfterARestart()
    {
        var first = ThermostatBesideAnEndpointOfTemperatureAndHumidity();
        await Discover(first);

        var sink = new CapturingDeviceEventSink();
        var restarted = MatterStateHarness.RestartOver(first, sink);
        await restarted.DeliverSubscribeEventAsync(NodeId, 1, Thermostat, 0, "2100");
        sink.TypedStates.Clear();
        await restarted.DeliverSubscribeEventAsync(NodeId, 2, Humidity, 0, "5100");

        sink.TypedStates.Select(s => s.SourceId).Should().NotBeEmpty().And.OnlyContain(id => id == Source(1));
        (await Stored(restarted)).Compositions!.Select(c => c.Anchor).Should().Equal((ushort)1, (ushort)2);
    }

    [Fact]
    public async Task AReadingNoDeviceCanHold_IsNeverLost()
    {
        var h = MatterStateHarness.Create();
        Parts(h, 1, 2);
        Sensor(h, 1, (Temperature, """{"0": 2050}"""));
        Sensor(h, 2, (Temperature, """{"0": 2150}"""), (Humidity, """{"0": 4000}"""));

        await Discover(h);

        var sensors = h.Sink.Discovered.OfType<DiscoveredSensorDevice>().ToList();
        sensors.Select(d => d.SourceId).Should().BeEquivalentTo(Source(1), Source(2));
        sensors.Count(d => d.Temperature != null).Should().Be(2);
        sensors.Count(d => d.Humidity != null).Should().Be(1);
    }

    [Fact]
    public async Task ABridgedNodeWhoseEndpointsAreNotAllRead_DoesNotFreezeTheCompositionOfAnother()
    {
        var h = MatterStateHarness.Create();
        Parts(h, 1, 2, 3, 4, 5, 6, 7);
        h.Adapter.SetClusterForEndpoint(1, Descriptor, $$"""{"0":[{"0":14,"1":1}],"1":[{{Descriptor}}],"3":[2,3,4,5,6,7]}""");
        foreach (var (node, children) in new[] { ((ushort)2, new ushort[] { 3, 4 }), ((ushort)5, new ushort[] { 6, 7 }) })
        {
            h.Adapter.SetClusterForEndpoint(node, Descriptor,
                $$"""{"0":[{"0":19,"1":1}],"1":[{{Descriptor}},57],"3":[{{string.Join(",", children)}}]}""");
            h.Adapter.SetClusterForEndpoint(node, MatterClusterMapper.ClusterBridgedDeviceBasicInformation,
                $$"""{"3":"Probe {{node}}","5":"Probe {{node}}","17":true}""");
            Sensor(h, children[0], (Temperature, """{"0": 2050}"""));
            Sensor(h, children[1], (Humidity, """{"0": 4000}"""));
        }

        h.Adapter.RemoveClusterForEndpoint(7, Descriptor);
        await Discover(h);

        (await Stored(h)).Compositions!.Select(c => c.Anchor).Should().Equal((ushort)3);
    }

    [Fact]
    public async Task ABridgedNode_ComposesOnlyTheEndpointsItsOwnPartsListNames()
    {
        var h = MatterStateHarness.Create();
        Parts(h, 1, 2, 3, 4, 5, 6, 7);
        h.Adapter.SetClusterForEndpoint(1, Descriptor, $$"""{"0":[{"0":14,"1":1}],"1":[{{Descriptor}}],"3":[2,3,4,5,6,7]}""");
        foreach (var (node, children) in new[] { ((ushort)2, new ushort[] { 3, 4 }), ((ushort)5, new ushort[] { 6, 7 }) })
        {
            h.Adapter.SetClusterForEndpoint(node, Descriptor,
                $$"""{"0":[{"0":19,"1":1}],"1":[{{Descriptor}},57],"3":[{{string.Join(",", children)}}]}""");
            h.Adapter.SetClusterForEndpoint(node, MatterClusterMapper.ClusterBridgedDeviceBasicInformation,
                $$"""{"3":"Probe {{node}}","5":"Probe {{node}}","17":true}""");
            Sensor(h, children[0], (Temperature, """{"0": 2050}"""));
            Sensor(h, children[1], (Humidity, """{"0": 4000}"""));
        }

        await Discover(h);

        h.Sink.Discovered.Select(d => d.SourceId).Should().BeEquivalentTo(Source(3), Source(6));
        h.Sink.Discovered.OfType<DiscoveredSensorDevice>().Should().OnlyContain(d => d.Temperature != null && d.Humidity != null);
    }

    private static MatterStateHarness LeakDetectorBesideATemperatureProbe(string leakValue)
    {
        var h = MatterStateHarness.Create();
        Parts(h, 1, 2);
        Sensor(h, 1, (Temperature, """{"0": 2050}"""));
        TypedEndpoint(h, 2, MatterClusterMapper.DeviceTypeWaterLeakDetector,
            (MatterClusterMapper.ClusterBooleanState, leakValue), (Humidity, """{"0": 4000}"""));
        return h;
    }

    [Fact]
    public async Task ALeakDetectorWithHumidityBesideAProbe_KeepsTheLeakAlarmTypedAndLosesNothing()
    {
        var h = LeakDetectorBesideATemperatureProbe("""{"0": true}""");

        await Discover(h);

        var sensor = h.Sink.Discovered.Should().ContainSingle().Which.Should().BeOfType<DiscoveredSensorDevice>().Subject;
        new object?[] { sensor.Temperature, sensor.Humidity, sensor.LeakDetected }.Should().NotContainNulls();
        sensor.UnmappedProperties.Should().BeNullOrEmpty();
        sensor.Replacements!.Select(r => r.OldSourceId).Should().Equal(Source(2));
        var state = h.Sink.TypedStates.Last(s => s.SourceId == Source(1)).State.Should().BeOfType<SensorDevice>().Subject;
        state.LeakDetected.Should().BeTrue();
        state.Humidity.Should().Be(40);
        state.Temperature.Should().Be(20.5);
    }

    [Fact]
    public async Task AReportOfTheLeakAlarm_ReEmitsTheDeviceThatShowsItAsTheLeakAlarm()
    {
        var h = LeakDetectorBesideATemperatureProbe("""{"0": true}""");
        await Discover(h);
        h.Sink.TypedStates.Clear();

        await h.DeliverSubscribeEventAsync(NodeId, 2, MatterClusterMapper.ClusterBooleanState, 0, "false");

        h.Sink.TypedStates.Select(s => s.SourceId).Should().NotBeEmpty().And.OnlyContain(id => id == Source(1));
        h.Sink.TypedStates.Last().State.Should().BeOfType<SensorDevice>().Which.LeakDetected.Should().BeFalse();
    }

    [Fact]
    public async Task ABridgedNodeWhoseOwnDescriptorReadFails_KeepsItsStoredComposition()
    {
        var h = MatterStateHarness.Create();
        Parts(h, 1, 2, 3, 4);
        h.Adapter.SetClusterForEndpoint(1, Descriptor, $$"""{"0":[{"0":14,"1":1}],"1":[{{Descriptor}}],"3":[2,3,4]}""");
        h.Adapter.SetClusterForEndpoint(2, Descriptor, $$"""{"0":[{"0":19,"1":1}],"1":[{{Descriptor}},57],"3":[3,4]}""");
        h.Adapter.SetClusterForEndpoint(2, MatterClusterMapper.ClusterBridgedDeviceBasicInformation,
            """{"3":"Probe","5":"Probe","17":true}""");
        Sensor(h, 3, (Temperature, """{"0": 2050}"""));
        Sensor(h, 4, (Humidity, """{"0": 4000}"""));
        await Discover(h);
        (await Stored(h)).Compositions!.Select(c => c.Anchor).Should().Equal((ushort)3);
        h.Sink.Discovered.Clear();

        h.Adapter.RemoveClusterForEndpoint(2, Descriptor);
        await Discover(h);

        (await Stored(h)).Compositions!.Select(c => c.Anchor).Should().Equal((ushort)3);
        h.Sink.Discovered.Select(d => d.SourceId).Should().NotContain(Source(4), "the retired endpoint must not come back");
    }

    [Fact]
    public async Task ACompositionThatDissolves_LeavesNoMemberReadingOnTheAnchor()
    {
        var h = MatterStateHarness.Create();
        Parts(h, 1, 2);
        ThermostatEndpoint(h, 1);
        Sensor(h, 2, (Humidity, """{"0": 3500}"""));
        await Discover(h);
        h.Sink.TypedStates.Last(s => s.SourceId == Source(1)).State.Should().BeOfType<ClimateDevice>()
            .Which.CurrentHumidity.Should().Be(35);

        h.Adapter.SetClusterForEndpoint(2, Descriptor,
            $$"""{"0":[{"0":775,"1":1}],"1":[{{Descriptor}},{{Humidity}},{{MatterClusterMapper.ClusterOnOff}}]}""");
        h.Adapter.SetClusterForEndpoint(2, MatterClusterMapper.ClusterOnOff, """{"0": false}""");
        h.Sink.Discovered.Clear();
        h.Sink.TypedStates.Clear();
        await Discover(h);
        (await Stored(h)).Compositions.Should().BeNull("precondition: the walk dissolved it");
        await h.DeliverSubscribeEventAsync(NodeId, 1, Thermostat, 0, "2200");

        h.Sink.Discovered.OfType<DiscoveredClimateDevice>().Last(d => d.SourceId == Source(1)).CurrentHumidity.Should().BeNull();
        h.Sink.TypedStates.Last(s => s.SourceId == Source(1)).State.Should().BeOfType<ClimateDevice>()
            .Which.CurrentHumidity.Should().BeNull();
    }

    [Fact]
    public async Task ANodeWhoseStoredCompositionCarriesNoBuild_IsWalkedOnceByTheNextReconnect_AndMovesItsReadings()
    {
        var h = MatterStateHarness.Create();
        Parts(h, 1, 2, 3);
        TypedEndpoint(h, 1, MatterClusterMapper.DeviceTypeAirPurifier,
            (MatterClusterMapper.ClusterFanControl, """{"0": 1}"""));
        Sensor(h, 2, (Temperature, """{"0": 2050}"""));
        Sensor(h, 3, (Humidity, """{"0": 4000}"""));
        await Discover(h);
        var composed = (await Stored(h)).Compositions.Should().ContainSingle().Subject;
        composed.Anchor.Should().Be(1);

        var older = new[]
        {
            new StoredComposition(2, [new StoredComposedMember(3, [Humidity], [770u])]),
        };
        await h.Plugin.FabricStore.UpdateNodeAsync(NodeId, n => n with { Compositions = older, CompositionBuild = null });
        h.Sink.Discovered.Clear();
        h.Sink.TypedStates.Clear();

        var epoch = MatterPluginTestSeam.SessionEpoch(h.Plugin);
        await MatterPluginTestSeam.RunSessionEstablishedReEmit(h.Plugin, epoch, CancellationToken.None);

        (await Stored(h)).Compositions!.Select(c => c.Anchor).Should().Equal((ushort)1);
        var purifier = h.Sink.Discovered.OfType<DiscoveredAirPurifierDevice>().Last(d => d.SourceId == Source(1));
        purifier.Temperature.Should().NotBeNull();
        purifier.Humidity.Should().NotBeNull();
        purifier.Replacements!.Select(r => r.OldSourceId).Should().BeEquivalentTo(Source(2), Source(3));
        h.Sink.Removed.Should().BeEmpty();
        (await Stored(h)).CompositionBuild.Should().Be(MatterPlugin.RunningBuild);

        h.Adapter.ReadRequests.Clear();
        await MatterPluginTestSeam.RunSessionEstablishedReEmit(h.Plugin, epoch, CancellationToken.None);
        DescriptorReads(h).Should().Be(0, "the composition was decided by the build that runs now");
    }

    private static int DescriptorReads(MatterStateHarness h) =>
        h.Adapter.ReadRequests.Count(r => r.ClusterId == Descriptor);

    [Fact]
    public async Task ANodeWithRetiredMembers_IsNotWalkedAgainByReconnectsOfTheSameBuild()
    {
        var h = SeveralSensorEndpoints();
        await Discover(h);
        (await Stored(h)).CompositionBuild.Should().Be(MatterPlugin.RunningBuild);
        var epoch = MatterPluginTestSeam.SessionEpoch(h.Plugin);
        h.Adapter.ReadRequests.Clear();

        await MatterPluginTestSeam.RunSessionEstablishedReEmit(h.Plugin, epoch, CancellationToken.None);
        await MatterPluginTestSeam.RunSessionEstablishedReEmit(h.Plugin, epoch, CancellationToken.None);

        DescriptorReads(h).Should().Be(0);
        (await Stored(h)).Compositions.Should().ContainSingle().Which.Members.Should().HaveCount(2);
    }

    [Fact]
    public async Task ANodeWhoseStoredCompositionWasDecidedByAnotherBuild_IsWalkedOnce()
    {
        var h = SeveralSensorEndpoints();
        await Discover(h);
        await h.Plugin.FabricStore.UpdateNodeAsync(NodeId, n => n with { CompositionBuild = "an-older-build" });
        var epoch = MatterPluginTestSeam.SessionEpoch(h.Plugin);
        h.Adapter.ReadRequests.Clear();

        await MatterPluginTestSeam.RunSessionEstablishedReEmit(h.Plugin, epoch, CancellationToken.None);
        var first = DescriptorReads(h);
        await MatterPluginTestSeam.RunSessionEstablishedReEmit(h.Plugin, epoch, CancellationToken.None);

        first.Should().BeGreaterThan(0);
        DescriptorReads(h).Should().Be(first);
        (await Stored(h)).CompositionBuild.Should().Be(MatterPlugin.RunningBuild);
    }

    private static async Task<(int First, int Second)> ReconnectTwice(MatterStateHarness h)
    {
        var epoch = MatterPluginTestSeam.SessionEpoch(h.Plugin);
        h.Adapter.ReadRequests.Clear();
        await MatterPluginTestSeam.RunSessionEstablishedReEmit(h.Plugin, epoch, CancellationToken.None);
        var first = DescriptorReads(h);
        h.Adapter.ReadRequests.Clear();
        await MatterPluginTestSeam.RunSessionEstablishedReEmit(h.Plugin, epoch, CancellationToken.None);
        return (first, DescriptorReads(h));
    }

    [Fact]
    public async Task ALegacyFoldRecord_IsWalkedOnceByTheNextReconnect_AndStampedByIt()
    {
        var h = MatterStateHarness.Create();
        Parts(h, 1, 2);
        ThermostatEndpoint(h, 1);
        Sensor(h, 2, (Humidity, """{"0": 3500}"""));
        await Discover(h);
        var key = MatterFabricStore.NodeKeyFor(h.InstanceId, NodeId);
        var record = JsonNode.Parse(await h.Storage.GetBytesAsync(key))!.AsObject();
        record.Remove("compositions");
        record.Remove("compositionBuild");
        record["measurementFold"] = new JsonObject { ["anchor"] = 1, ["members"] = new JsonArray(2), ["humidityEndpoint"] = 2 };
        await h.Storage.PutBytesAsync(key, Encoding.UTF8.GetBytes(record.ToJsonString()), options: null);
        h.Plugin.FabricStore.ClearNodeCache();

        var (first, second) = await ReconnectTwice(h);

        first.Should().BeGreaterThan(0);
        second.Should().Be(0);
        (await Stored(h)).CompositionBuild.Should().Be(MatterPlugin.RunningBuild);
    }

    [Fact]
    public async Task ABridgedNodeWhoseStoredCompositionWasDecidedByAnotherBuild_IsWalkedOnce()
    {
        var h = MatterStateHarness.Create();
        Parts(h, 1, 2, 3, 4);
        h.Adapter.SetClusterForEndpoint(1, Descriptor, $$"""{"0":[{"0":14,"1":1}],"1":[{{Descriptor}}],"3":[2,3,4]}""");
        h.Adapter.SetClusterForEndpoint(2, Descriptor, $$"""{"0":[{"0":19,"1":1}],"1":[{{Descriptor}},57],"3":[3,4]}""");
        h.Adapter.SetClusterForEndpoint(2, MatterClusterMapper.ClusterBridgedDeviceBasicInformation,
            """{"3":"Probe","5":"Probe","17":true}""");
        Sensor(h, 3, (Temperature, """{"0": 2050}"""));
        Sensor(h, 4, (Humidity, """{"0": 4000}"""));
        await Discover(h);
        await h.Plugin.FabricStore.UpdateNodeAsync(NodeId, n => n with { CompositionBuild = null });

        var (first, second) = await ReconnectTwice(h);

        first.Should().BeGreaterThan(0);
        second.Should().Be(0);
        (await Stored(h)).CompositionBuild.Should().Be(MatterPlugin.RunningBuild);
    }

    [Fact]
    public async Task APartialWalk_LeavesTheStampOfAStoredCompositionAlone()
    {
        var h = SeveralSensorEndpoints();
        await Discover(h);
        await h.Plugin.FabricStore.UpdateNodeAsync(NodeId, n => n with { CompositionBuild = "an-older-build" });
        foreach (var cluster in new[] { Descriptor, Illuminance }) h.Adapter.RemoveClusterForEndpoint(3, cluster);

        await Discover(h);

        (await Stored(h)).CompositionBuild.Should().Be("an-older-build");
    }

    [Fact]
    public async Task APartialWalk_StampsAFirstCompositionThatKeptNothingOlder()
    {
        var h = MatterStateHarness.Create();
        Parts(h, 1, 2, 3, 4, 5, 6, 7);
        h.Adapter.SetClusterForEndpoint(1, Descriptor, $$"""{"0":[{"0":14,"1":1}],"1":[{{Descriptor}}],"3":[2,3,4,5,6,7]}""");
        foreach (var (node, children) in new[] { ((ushort)2, new ushort[] { 3, 4 }), ((ushort)5, new ushort[] { 6, 7 }) })
        {
            h.Adapter.SetClusterForEndpoint(node, Descriptor,
                $$"""{"0":[{"0":19,"1":1}],"1":[{{Descriptor}},57],"3":[{{string.Join(",", children)}}]}""");
            h.Adapter.SetClusterForEndpoint(node, MatterClusterMapper.ClusterBridgedDeviceBasicInformation,
                $$"""{"3":"Probe {{node}}","5":"Probe {{node}}","17":true}""");
            Sensor(h, children[0], (Temperature, """{"0": 2050}"""));
            Sensor(h, children[1], (Humidity, """{"0": 4000}"""));
        }
        h.Adapter.RemoveClusterForEndpoint(7, Humidity);

        await Discover(h);

        var stored = await Stored(h);
        stored.Compositions.Should().NotBeNull();
        stored.CompositionBuild.Should().Be(MatterPlugin.RunningBuild);
    }
}
