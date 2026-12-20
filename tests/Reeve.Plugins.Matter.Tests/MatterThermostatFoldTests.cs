using AwesomeAssertions;
using Reeve.Contracts.Devices.Canonical;
using Reeve.PluginAbstractions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterThermostatFoldTests
{
    private const uint Descriptor = MatterClusterMapper.ClusterDescriptor;
    private const uint Thermostat = MatterClusterMapper.ClusterThermostat;
    private const uint Humidity = MatterClusterMapper.ClusterRelativeHumidityMeasurement;
    private const uint Temperature = MatterClusterMapper.ClusterTemperatureMeasurement;
    private const uint OnOff = MatterClusterMapper.ClusterOnOff;
    private const uint BridgedInfo = 0x0039;
    private const uint Identify = 0x0003;
    private const uint AggregatorType = 14;
    private const ulong NodeId = 900UL;

    private static void Parts(MatterStateHarness h, params ushort[] endpoints) =>
        h.Adapter.SetClusterForEndpoint(0, Descriptor,
            $$"""{"0":[{"0":22,"1":1}],"1":[{{Descriptor}}],"3":[{{string.Join(",", endpoints)}}]}""");

    private static void ThermostatEndpoint(MatterStateHarness h, ushort ep, params uint[] extra)
    {
        h.Adapter.SetClusterForEndpoint(ep, Descriptor,
            $$"""{"0":[{"0":769,"1":1}],"1":[{{Descriptor}},{{Thermostat}}{{string.Concat(extra.Select(c => "," + c))}}]}""");
        h.Adapter.SetClusterForEndpoint(ep, Thermostat, """{"0": 2100}""");
    }

    private static void MeasurementEndpoint(MatterStateHarness h, ushort ep, int? humidity, int? temperature, params uint[] extra)
    {
        var clusters = new List<uint>();
        if (humidity is not null) clusters.Add(Humidity);
        if (temperature is not null) clusters.Add(Temperature);
        clusters.AddRange(extra);
        h.Adapter.SetClusterForEndpoint(ep, Descriptor,
            $$"""{"0":[{"0":775,"1":1}],"1":[{{Descriptor}}{{string.Concat(clusters.Select(c => "," + c))}}]}""");
        if (humidity is { } hum) h.Adapter.SetClusterForEndpoint(ep, Humidity, $$"""{"0": {{hum}}}""");
        if (temperature is { } t) h.Adapter.SetClusterForEndpoint(ep, Temperature, $$"""{"0": {{t}}}""");
    }

    private static void Drop(MatterStateHarness h, ushort ep)
    {
        foreach (var cluster in new[] { Descriptor, Thermostat, Humidity, Temperature, OnOff })
            h.Adapter.RemoveClusterForEndpoint(ep, cluster);
    }

    private static MatterStateHarness SplitShapedNode()
    {
        var h = MatterStateHarness.Create();
        Parts(h, 1, 2);
        ThermostatEndpoint(h, 1);
        MeasurementEndpoint(h, 2, humidity: 3500, temperature: null);
        return h;
    }

    private static string Source(ushort ep) => MatterPlugin.DeviceSourceId(NodeId, ep);

    private static async Task Discover(MatterStateHarness h) =>
        await h.Plugin.EmitDiscoveryForNodeAsync(h.MakeNode(NodeId), "Thermostat", CancellationToken.None);

    private static async Task<StoredNode?> Stored(MatterStateHarness h) => await h.Plugin.FabricStore.GetNodeAsync(NodeId);

    private static DiscoveredClimateDevice LastClimate(MatterStateHarness h, ushort ep) =>
        h.Sink.Discovered.OfType<DiscoveredClimateDevice>().Last(d => d.SourceId == Source(ep));

    private static ClimateDevice LastClimateState(MatterStateHarness h) =>
        h.Sink.TypedStates.Last(s => s.SourceId == Source(1)).State.Should().BeOfType<ClimateDevice>().Subject;

    [Fact]
    public async Task AThermostatAndItsHumidityEndpoint_ArePublishedAsOneClimateDeviceWithHumidity()
    {
        var h = SplitShapedNode();

        await Discover(h);

        h.Sink.Discovered.Should().ContainSingle("the humidity endpoint is part of the thermostat")
            .Which.Should().BeOfType<DiscoveredClimateDevice>().Which.SourceId.Should().Be(Source(1));
        LastClimate(h, 1).CurrentHumidity.Should().NotBeNull();
        LastClimateState(h).CurrentHumidity.Should().Be(35);
        LastClimateState(h).CurrentTemperature.Should().Be(21);
        var stored = await Stored(h);
        stored!.Endpoints.Should().Equal((ushort)1);
        stored.EndpointStructure!.Single(r => r.EndpointId == 2).Outcome.Should().Be(MatterEndpointOutcomes.Component);
    }

    [Fact]
    public async Task APowerSourceOnTheHumidityEndpoint_DoesNotKeepItAsADevice()
    {
        var h = SplitShapedNode();
        h.Adapter.SetClusterForEndpoint(2, Descriptor,
            $$"""{"0":[{"0":775,"1":1}],"1":[{{Descriptor}},{{Humidity}},{{MatterClusterMapper.ClusterPowerSource}},{{Identify}}]}""");
        h.Adapter.SetClusterForEndpoint(2, MatterClusterMapper.ClusterPowerSource, """{"12": 180, "14": 0}""");

        await Discover(h);

        h.Sink.Discovered.Select(d => d.SourceId).Should().Equal(Source(1));
    }

    [Fact]
    public async Task TwoThermostatsOnOneNode_GiveTheHumidityToTheFirst()
    {
        var h = MatterStateHarness.Create();
        Parts(h, 1, 2, 3);
        ThermostatEndpoint(h, 1);
        ThermostatEndpoint(h, 2);
        MeasurementEndpoint(h, 3, humidity: 3500, temperature: null);

        await Discover(h);

        h.Sink.Discovered.Select(d => (d.SourceId, d.GetType())).Should().BeEquivalentTo(new[]
        {
            (Source(1), typeof(DiscoveredClimateDevice)), (Source(2), typeof(DiscoveredClimateDevice)),
        });
        LastClimate(h, 1).CurrentHumidity.Should().NotBeNull("the first device that can hold the reading takes it");
        LastClimate(h, 2).CurrentHumidity.Should().BeNull();
        (await Stored(h))!.Compositions.Should().ContainSingle().Which.Anchor.Should().Be(1);
    }

    [Fact]
    public async Task ABridge_KeepsEveryEndpointItsOwnDevice()
    {
        var h = MatterStateHarness.Create();
        Parts(h, 1, 2, 3);
        h.Adapter.SetClusterForEndpoint(1, Descriptor, $$"""{"0":[{"0":{{AggregatorType}},"1":1}],"1":[{{Descriptor}}]}""");
        ThermostatEndpoint(h, 2, BridgedInfo);
        MeasurementEndpoint(h, 3, humidity: 3500, temperature: null, BridgedInfo);

        await Discover(h);

        h.Sink.Discovered.Select(d => d.SourceId).Should().BeEquivalentTo(new[] { Source(2), Source(3) });
        (await Stored(h))!.Compositions.Should().BeNull();
    }

    [Fact]
    public async Task AnEndpointThatCarriesAnythingElse_IsNotFolded()
    {
        var h = MatterStateHarness.Create();
        Parts(h, 1, 2);
        ThermostatEndpoint(h, 1);
        MeasurementEndpoint(h, 2, humidity: 3500, temperature: null, OnOff);
        h.Adapter.SetClusterForEndpoint(2, OnOff, """{"0": false}""");

        await Discover(h);

        h.Sink.Discovered.Select(d => d.SourceId).Should().BeEquivalentTo(new[] { Source(1), Source(2) });
        LastClimate(h, 1).CurrentHumidity.Should().BeNull();
    }

    [Fact]
    public async Task AReportFromTheHumidityEndpoint_UpdatesTheClimateDevice_AndNoDeviceOfItsOwn()
    {
        var h = SplitShapedNode();
        await Discover(h);
        h.Sink.TypedStates.Clear();

        await h.DeliverSubscribeEventAsync(NodeId, 2, Humidity, 0, "4150");

        h.Sink.TypedStates.Select(s => s.SourceId).Should().NotBeEmpty().And.OnlyContain(id => id == Source(1));
        LastClimateState(h).CurrentHumidity.Should().Be(41.5);

        h.Sink.TypedStates.Clear();
        await h.DeliverSubscribeEventAsync(NodeId, 2, Temperature, 0, "1200");

        h.Sink.TypedStates.Should().BeEmpty("a retired endpoint carries nothing but the readings it handed over");
    }

    [Fact]
    public async Task AReportRoutesToTheClimateDevice_AfterARestart_BeforeAnyWalkRan()
    {
        var first = SplitShapedNode();
        await Discover(first);

        var sink = new CapturingDeviceEventSink();
        var restarted = MatterStateHarness.RestartOver(first, sink);
        await restarted.DeliverSubscribeEventAsync(NodeId, 1, Thermostat, 0, "2100");
        sink.TypedStates.Clear();
        await restarted.DeliverSubscribeEventAsync(NodeId, 2, Humidity, 0, "4000");

        sink.TypedStates.Should().NotBeEmpty();
        sink.TypedStates.Select(s => s.SourceId).Should().NotBeEmpty().And.OnlyContain(id => id == Source(1));
    }

    [Fact]
    public async Task APoll_ReadsTheHumidityFromItsEndpoint_IntoTheClimateDevice()
    {
        var h = SplitShapedNode();
        await Discover(h);
        h.Adapter.SetClusterForEndpoint(2, Humidity, """{"0": 5000}""");
        h.Sink.TypedStates.Clear();

        await h.Plugin.RefreshNodeStateAsync((await Stored(h))!, CancellationToken.None);

        LastClimateState(h).CurrentHumidity.Should().Be(50);
        h.Sink.TypedStates.Select(s => s.SourceId).Should().NotBeEmpty().And.OnlyContain(id => id == Source(1));
    }

    [Fact]
    public async Task ANodeAlreadySplit_RetiresItsSensorSourceOnTheFirstWalkThatReadsItWhole()
    {
        var h = SplitShapedNode();
        Parts(h, 1, 2, 3);
        await Discover(h);
        h.Sink.Discovered.Select(d => d.SourceId).Should().BeEquivalentTo(new[] { Source(1), Source(2) });
        (await Stored(h))!.Endpoints.Should().Equal((ushort)1, (ushort)2);
        h.Sink.Discovered.Clear();

        Parts(h, 1, 2);
        await Discover(h);

        h.Sink.Removed.Should().BeEmpty("the old member source is retired by the host, never deleted");
        LastClimate(h, 1).Replacements.Should().ContainSingle().Which.OldSourceId.Should().Be(Source(2));
        LastClimate(h, 1).CurrentHumidity.Should().NotBeNull();
        (await Stored(h))!.Endpoints.Should().Equal((ushort)1);
    }

    [Fact]
    public async Task APartialWalk_KeepsTheFold_EvenAfterARestart_AndNeverBringsTheSensorBack()
    {
        var first = SplitShapedNode();
        await Discover(first);

        var sink = new CapturingDeviceEventSink();
        var restarted = MatterStateHarness.RestartOver(first, sink);
        Drop(restarted, 2);
        await Discover(restarted);

        sink.Discovered.Select(d => d.SourceId).Should().Equal(Source(1));
        sink.Discovered.OfType<DiscoveredClimateDevice>().Single().CurrentHumidity.Should()
            .NotBeNull("the humidity endpoint went unread; that is no evidence it is gone");
        (await Stored(restarted))!.Compositions.Should().NotBeNull();
    }

    [Fact]
    public async Task ACompleteWalkThatNoLongerFindsTheHumidityEndpoint_DissolvesTheFold()
    {
        var h = SplitShapedNode();
        await Discover(h);
        Parts(h, 1);
        Drop(h, 2);
        h.Sink.Discovered.Clear();

        await Discover(h);

        LastClimate(h, 1).CurrentHumidity.Should().BeNull();
        (await Stored(h))!.Compositions.Should().BeNull();
    }

    [Fact]
    public async Task AHumidityEndpointThatVanishesFromThePartsList_IsAnsweredByAReWalk()
    {
        var h = SplitShapedNode();
        await Discover(h);
        Parts(h, 1);
        Drop(h, 2);
        h.Sink.Discovered.Clear();

        await h.Plugin.HandlePartsListChangeAsync(NodeId, "[1]", CancellationToken.None);

        LastClimate(h, 1).CurrentHumidity.Should().BeNull();
        (await Stored(h))!.Compositions.Should().BeNull();
    }

    [Fact]
    public async Task AReconnectReEmit_KeepsTheHumidityOnTheClimateDevice_AndRepublishesNoSensor()
    {
        var h = SplitShapedNode();
        await Discover(h);
        h.Sink.Discovered.Clear();

        var epoch = MatterPluginTestSeam.SessionEpoch(h.Plugin);
        await MatterPluginTestSeam.RunSessionEstablishedReEmit(h.Plugin, epoch, CancellationToken.None);

        h.Sink.Discovered.Select(d => d.SourceId).Should().NotBeEmpty().And.OnlyContain(id => id == Source(1));
        LastClimate(h, 1).CurrentHumidity.Should().NotBeNull();
    }

    [Fact]
    public async Task ASplitNodeWhoseInterviewsAreStored_IsFoldedByTheNextReconnect()
    {
        var h = SplitShapedNode();
        Parts(h, 1, 2, 3);
        await Discover(h);
        Parts(h, 1, 2);
        h.Sink.Discovered.Clear();

        var epoch = MatterPluginTestSeam.SessionEpoch(h.Plugin);
        await MatterPluginTestSeam.RunSessionEstablishedReEmit(h.Plugin, epoch, CancellationToken.None);

        h.Sink.Removed.Should().BeEmpty();
        LastClimate(h, 1).Replacements.Should().ContainSingle().Which.OldSourceId.Should().Be(Source(2));
        (await Stored(h))!.Compositions.Should().NotBeNull();
    }

    [Fact]
    public async Task AHumidityEndpointThatAnswersItsDescriptorButNotItsHumidity_KeepsTheFold()
    {
        var h = MatterStateHarness.Create();
        Parts(h, 1, 2);
        ThermostatEndpoint(h, 1);
        MeasurementEndpoint(h, 2, humidity: 3500, temperature: null);
        await Discover(h);
        h.Sink.Discovered.Clear();

        h.Adapter.RemoveClusterForEndpoint(2, Humidity);
        await Discover(h);

        LastClimate(h, 1).CurrentHumidity.Should().NotBeNull("an unread humidity cluster is no evidence the endpoint changed");
        (await Stored(h))!.Compositions.Should().NotBeNull();
        h.Sink.Discovered.Select(d => d.SourceId).Should().NotContain(Source(2));

        h.Sink.TypedStates.Clear();
        await h.DeliverSubscribeEventAsync(NodeId, 2, Humidity, 0, "4150");

        h.Sink.TypedStates.Select(s => s.SourceId).Should().NotBeEmpty().And.OnlyContain(id => id == Source(1));
    }

    [Fact]
    public async Task ARediscoverOfASplitNode_NamesTheSensorSourceAsReplaced()
    {
        var h = SplitShapedNode();
        Parts(h, 1, 2, 3);
        await Discover(h);
        Parts(h, 1, 2);
        var result = await h.Plugin.RedescribeDeviceAsync(Source(1), new RedescribeOptions(), CancellationToken.None);

        result.Should().BeOfType<RedescribeResult.Described>().Which.Devices.Single()
            .Should().BeOfType<DiscoveredClimateDevice>().Which.CurrentHumidity.Should().NotBeNull();
        h.Sink.Removed.Should().BeEmpty();
        ((DiscoveredClimateDevice)result.Should().BeOfType<RedescribeResult.Described>().Subject.Devices.Single())
            .Replacements.Should().ContainSingle().Which.OldSourceId.Should().Be(Source(2));
    }

    [Fact]
    public async Task AnyReportFromAFoldedEndpoint_ReachesNoDeviceOfItsOwn()
    {
        var h = SplitShapedNode();
        h.Adapter.SetClusterForEndpoint(2, Descriptor,
            $$"""{"0":[{"0":775,"1":1}],"1":[{{Descriptor}},{{Humidity}},{{MatterClusterMapper.ClusterPowerSource}}]}""");
        h.Adapter.SetClusterForEndpoint(2, MatterClusterMapper.ClusterPowerSource, """{"12": 180, "14": 0}""");
        await Discover(h);
        h.Sink.TypedStates.Clear();

        await h.DeliverSubscribeEventAsync(NodeId, 2, MatterClusterMapper.ClusterPowerSource, 12, "120");

        h.Sink.TypedStates.Select(s => s.SourceId).Should().NotBeEmpty().And.OnlyContain(id => id == Source(1));
        LastClimateState(h).BatteryLevel.Should().Be(60);
    }

    [Fact]
    public async Task AHumidityAStoredAnchorHoldsFromAnEarlierRelease_NeverOutranksTheMembersReading()
    {
        var h = SplitShapedNode();
        await Discover(h);
        MatterPluginTestSeam.SeedAccumulatorCluster(h.Plugin, Source(1), Humidity, """{"0": 9000}""");
        h.Sink.TypedStates.Clear();

        await h.DeliverSubscribeEventAsync(NodeId, 1, Thermostat, 0, "2200");
        LastClimateState(h).CurrentHumidity.Should().Be(35);

        await h.DeliverSubscribeEventAsync(NodeId, 2, Humidity, 0, "4150");
        LastClimateState(h).CurrentHumidity.Should().Be(41.5);
    }

    [Fact]
    public async Task AMemberReport_AfterARestartWithAnEmptyAnchor_PublishesNothing_UntilTheReEmitShowsTheClimateDevice()
    {
        var first = SplitShapedNode();
        await Discover(first);

        var sink = new CapturingDeviceEventSink();
        var restarted = MatterStateHarness.RestartOver(first, sink);
        await restarted.DeliverSubscribeEventAsync(NodeId, 2, Humidity, 0, "4000");
        await restarted.DeliverSubscribeEventAsync(NodeId, 2, Humidity, 0, "4200");

        sink.TypedStates.Where(s => s.SourceId == Source(1)).Should().BeEmpty();
        sink.RawStates.Should().BeEmpty();

        restarted.Adapter.SetClusterForEndpoint(2, Humidity, """{"0": 4200}""");
        var epoch = MatterPluginTestSeam.SessionEpoch(restarted.Plugin);
        await MatterPluginTestSeam.RunSessionEstablishedReEmit(restarted.Plugin, epoch, CancellationToken.None);

        sink.TypedStates.Last(s => s.SourceId == Source(1)).State
            .Should().BeOfType<ClimateDevice>().Which.CurrentHumidity.Should().Be(42);
    }
}
