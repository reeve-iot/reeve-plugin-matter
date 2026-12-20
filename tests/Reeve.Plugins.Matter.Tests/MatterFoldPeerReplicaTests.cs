using AwesomeAssertions;
using Reeve.Contracts.Devices.Canonical;
using Reeve.PluginAbstractions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterFoldPeerReplicaTests
{
    private const uint Descriptor = MatterClusterMapper.ClusterDescriptor;
    private const uint Thermostat = MatterClusterMapper.ClusterThermostat;
    private const uint Humidity = MatterClusterMapper.ClusterRelativeHumidityMeasurement;
    private const uint OnOff = MatterClusterMapper.ClusterOnOff;
    private const ulong NodeId = 900UL;

    private static readonly TimeSpan PastRevalidation = MatterFabricStore.NodeRevalidationInterval + TimeSpan.FromSeconds(1);

    private static void Parts(MatterStateHarness h, params ushort[] endpoints) =>
        h.Adapter.SetClusterForEndpoint(0, Descriptor,
            $$"""{"0":[{"0":22,"1":1}],"1":[{{Descriptor}}],"3":[{{string.Join(",", endpoints)}}]}""");

    private static MatterStateHarness ThermostatNode(params ushort[] parts)
    {
        var h = MatterStateHarness.Create();
        Parts(h, parts);
        h.Adapter.SetClusterForEndpoint(1, Descriptor, $$"""{"0":[{"0":769,"1":1}],"1":[{{Descriptor}},{{Thermostat}}]}""");
        h.Adapter.SetClusterForEndpoint(1, Thermostat, """{"0": 2100}""");
        h.Adapter.SetClusterForEndpoint(2, Descriptor, $$"""{"0":[{"0":775,"1":1}],"1":[{{Descriptor}},{{Humidity}}]}""");
        h.Adapter.SetClusterForEndpoint(2, Humidity, """{"0": 3500}""");
        return h;
    }

    private static MatterStateHarness Peer(MatterStateHarness owner, IDeviceEventSink sink) =>
        MatterStateHarness.CreateWithManualTime(
            storage: owner.Storage, instanceId: owner.InstanceId, deviceEvents: sink, adapter: owner.Adapter);

    private static string Source(ushort ep) => MatterPlugin.DeviceSourceId(NodeId, ep);

    private static Task Discover(MatterStateHarness h) =>
        h.Plugin.EmitDiscoveryForNodeAsync(h.MakeNode(NodeId), "Node", CancellationToken.None);

    private static async Task<StoredNode> Stored(MatterStateHarness h) => (await h.Plugin.FabricStore.GetNodeAsync(NodeId))!;

    [Fact]
    public async Task APeerThatLookedBeforeTheFold_RoutesHumidityToTheClimateDevice_OnceItsMemoryHasAgedOut()
    {
        var owner = ThermostatNode(1, 2, 3);
        await Discover(owner);
        (await Stored(owner)).Compositions.Should().BeNull();
        var sink = new CapturingDeviceEventSink();
        var peer = Peer(owner, sink);
        await peer.DeliverSubscribeEventAsync(NodeId, 2, Humidity, 0, "3600");

        Parts(owner, 1, 2);
        await Discover(owner);
        (await Stored(owner)).Compositions.Should().NotBeNull();
        await peer.DeliverSubscribeEventAsync(NodeId, 1, Thermostat, 0, "2100");
        peer.Time!.Advance(PastRevalidation);
        sink.TypedStates.Clear();
        await peer.DeliverSubscribeEventAsync(NodeId, 2, Humidity, 0, "4100");

        sink.TypedStates.Should().NotBeEmpty();
        sink.TypedStates.Select(s => s.SourceId).Should().NotBeEmpty().And.OnlyContain(id => id == Source(1));
    }

    [Fact]
    public async Task APeerThatHoldsAFoldTheOwnerDissolved_StopsRoutingHumidityToTheClimateDevice()
    {
        var owner = ThermostatNode(1, 2);
        await Discover(owner);
        var sink = new CapturingDeviceEventSink();
        var peer = Peer(owner, sink);
        await peer.DeliverSubscribeEventAsync(NodeId, 1, Thermostat, 0, "2100");
        sink.TypedStates.Clear();
        await peer.DeliverSubscribeEventAsync(NodeId, 2, Humidity, 0, "3600");
        sink.TypedStates.Select(s => s.SourceId).Should().NotBeEmpty().And.OnlyContain(id => id == Source(1), "precondition: the fold is held");

        owner.Adapter.SetClusterForEndpoint(2, Descriptor,
            $$"""{"0":[{"0":775,"1":1}],"1":[{{Descriptor}},{{Humidity}},{{OnOff}}]}""");
        owner.Adapter.SetClusterForEndpoint(2, OnOff, """{"0": false}""");
        await Discover(owner);
        (await Stored(owner)).Compositions.Should().BeNull("precondition: the owner dissolved it");
        peer.Time!.Advance(PastRevalidation);
        sink.TypedStates.Clear();
        await peer.DeliverSubscribeEventAsync(NodeId, 2, Humidity, 0, "4100");

        sink.TypedStates.Select(s => s.SourceId).Should().NotBeEmpty().And.OnlyContain(id => id == Source(2));
    }

    [Fact]
    public async Task ASessionTakenOverByAPeerThatLookedEarlier_KeepsTheHumidityOnTheClimateDevice()
    {
        var owner = ThermostatNode(1, 2, 3);
        await Discover(owner);
        var sink = new CapturingDeviceEventSink();
        var peer = Peer(owner, sink);
        await peer.DeliverSubscribeEventAsync(NodeId, 2, Humidity, 0, "3600");
        await peer.DeliverSubscribeEventAsync(NodeId, 1, Thermostat, 0, "2100");

        Parts(owner, 1, 2);
        await Discover(owner);
        sink.Discovered.Clear();

        var epoch = MatterPluginTestSeam.SessionEpoch(peer.Plugin);
        await MatterPluginTestSeam.RunSessionEstablishedReEmit(peer.Plugin, epoch, CancellationToken.None);

        sink.Discovered.Select(d => d.SourceId).Should().Contain(Source(1), "precondition: the peer re-emitted the node");
        sink.Discovered.OfType<DiscoveredClimateDevice>().Last(d => d.SourceId == Source(1))
            .CurrentHumidity.Should().NotBeNull("the stored fold says the humidity belongs to this device");
        sink.Discovered.Select(d => d.SourceId).Should().NotContain(Source(2));
    }

    private static async Task<(MatterStateHarness Owner, MatterStateHarness Peer, CapturingDeviceEventSink Sink)> PeerHoldingNoFold()
    {
        var owner = ThermostatNode(1, 2, 3);
        await Discover(owner);
        var sink = new CapturingDeviceEventSink();
        var peer = Peer(owner, sink);
        await peer.DeliverSubscribeEventAsync(NodeId, 2, Humidity, 0, "3600");
        Parts(owner, 1, 2);
        await Discover(owner);
        (await Stored(owner)).Compositions.Should().NotBeNull("precondition: the owner folded");
        sink.Discovered.Clear();
        return (owner, peer, sink);
    }

    [Fact]
    public async Task APartialWalkOnAPeerWhoseMemoryIsStillFresh_KeepsTheFoldTheOwnerFormed()
    {
        var (owner, peer, sink) = await PeerHoldingNoFold();
        owner.Adapter.RemoveClusterForEndpoint(2, Descriptor);
        owner.Adapter.RemoveClusterForEndpoint(2, Humidity);

        await Discover(peer);

        sink.Discovered.OfType<DiscoveredClimateDevice>().Last(d => d.SourceId == Source(1)).CurrentHumidity.Should().NotBeNull();
        (await Stored(peer)).Compositions.Should().NotBeNull();
    }

    [Fact]
    public async Task ABlindPassOnAPeerWhoseMemoryIsStillFresh_PublishesNothingForAFoldedNode()
    {
        var (owner, peer, sink) = await PeerHoldingNoFold();
        owner.Adapter.RemoveClusterForEndpoint(0, Descriptor);

        await Discover(peer);

        sink.Discovered.Should().BeEmpty("ep-1 alone would publish the folded thermostat without its humidity");
        (await Stored(peer)).Compositions.Should().NotBeNull();
    }

    [Fact]
    public async Task AStoreThatCannotBeReadWhenMemoryAgesOut_LeavesTheFoldRoutingAsItWas()
    {
        var owner = ThermostatNode(1, 2);
        await Discover(owner);
        var sink = new CapturingDeviceEventSink();
        var peer = Peer(owner, sink);
        await peer.DeliverSubscribeEventAsync(NodeId, 1, Thermostat, 0, "2100");
        await peer.DeliverSubscribeEventAsync(NodeId, 2, Humidity, 0, "3600");
        peer.Time!.Advance(PastRevalidation);
        var storage = (FakeObjectStorage)owner.Storage;
        sink.TypedStates.Clear();

        storage.FailReads = true;
        try
        {
            await peer.DeliverSubscribeEventAsync(NodeId, 2, Humidity, 0, "4100");
        }
        finally
        {
            storage.FailReads = false;
        }

        sink.TypedStates.Should().NotBeEmpty();
        sink.TypedStates.Select(s => s.SourceId).Should().NotBeEmpty().And.OnlyContain(id => id == Source(1));
    }

    private static MatterStateHarness StripNode(params ushort[] parts)
    {
        var h = MatterStateHarness.Create();
        Parts(h, parts);
        foreach (ushort ep in new ushort[] { 1, 2 })
        {
            h.Adapter.SetClusterForEndpoint(ep, Descriptor, $$"""{"0":[{"0":271,"1":1}],"1":[{{OnOff}},{{Descriptor}}]}""");
            h.Adapter.SetClusterForEndpoint(ep, OnOff, """{"0": false}""");
        }

        return h;
    }

    private static DeviceCommand Toggle(int channel, bool on) =>
        new(DeviceType.Switch, [DeviceCommandValue.Toggle(CanonicalPropertyKey.Format("switch", channel, "isOn"), on)]);

    [Fact]
    public async Task APeerThatLookedBeforeTheStripWasFolded_AddressesItsChannels_OnceItsMemoryHasAgedOut()
    {
        var owner = StripNode(1, 2, 3);
        await Discover(owner);
        (await Stored(owner)).FoldedSwitchEndpoints.Should().BeNullOrEmpty();
        var peer = Peer(owner, new CapturingDeviceEventSink());
        await peer.Plugin.SendDeviceCommandAsync(Source(1), Toggle(1, true), CancellationToken.None);
        owner.Adapter.InvokeRequests.Last().EndpointId.Should().Be((ushort)1, "precondition: the peer sees plain plugs");

        Parts(owner, 1, 2);
        await Discover(owner);
        (await Stored(owner)).FoldedSwitchEndpoints.Should().Equal((ushort)1, (ushort)2);
        peer.Time!.Advance(PastRevalidation);
        owner.Adapter.InvokeRequests.Clear();
        await peer.Plugin.SendDeviceCommandAsync(Source(1), Toggle(2, true), CancellationToken.None);

        owner.Adapter.InvokeRequests.Should().ContainSingle().Which.EndpointId.Should().Be((ushort)2);
    }
}
