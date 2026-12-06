using AwesomeAssertions;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterSceneControllerFoldIdempotenceTests
{
    private const uint Descriptor = MatterClusterMapper.ClusterDescriptor;
    private const uint Switch = MatterClusterMapper.ClusterSwitch;
    private const uint PowerSource = MatterClusterMapper.ClusterPowerSource;

    private static string SwitchJson() => """{"65532": 0}""";

    private const string RootDescriptorWithParts = """{"0":[{"0":22,"1":1}],"1":[29,47],"3":[1,2]}""";

    private const string RootDescriptorNoParts = """{"0":[{"0":22,"1":1}],"1":[29,47]}""";

    private const string Ep0PowerSourceJson = """{"12": 150, "14": 0}""";

    private static string Src(ulong nodeId, ushort endpointId) => MatterPlugin.DeviceSourceId(nodeId, endpointId);

    private static (MatterStateHarness Harness, CapturingDeviceEventSinkWithEvents Sink) TwoButtonRemote(
        string rootDescriptorJson = RootDescriptorWithParts)
    {
        var sink = new CapturingDeviceEventSinkWithEvents();
        var harness = MatterStateHarness.CreateWithSink(sink);

        harness.Adapter.SetClusterForEndpoint(0, Descriptor, rootDescriptorJson);
        harness.Adapter.SetClusterForEndpoint(0, PowerSource, Ep0PowerSourceJson);
        foreach (var ep in new ushort[] { 1, 2 })
        {
            harness.Adapter.SetClusterForEndpoint(ep, Descriptor, """{"0":[{"0":15,"1":1}],"1":[59,29]}""");
            harness.Adapter.SetClusterForEndpoint(ep, Switch, SwitchJson());
        }
        return (harness, sink);
    }

    private static Task RediscoverFromStoreAsync(MatterStateHarness harness, ulong nodeId) =>
        harness.Plugin.ReinterviewNodeAsync(nodeId, CancellationToken.None);

    [Fact]
    public async Task Emission_ForFoldedRemote_RunTwice_YieldsOneAggregateAndNoPerEndpointDevice()
    {
        const ulong nodeId = 9101ul;
        var (harness, sink) = TwoButtonRemote();

        await harness.Plugin.EmitDiscoveryAfterCommissionAsync(harness.MakeNode(nodeId), "Remote", CancellationToken.None);
        await RediscoverFromStoreAsync(harness, nodeId);

        sink.Discovered.Select(d => d.SourceId).Distinct().Should().BeEquivalentTo(new[] { Src(nodeId, 0) },
            "every pass must converge on the ONE {{nodeId}}:0 aggregate — never a per-endpoint button device");
        sink.Discovered.Should().NotBeEmpty().And.OnlyContain(d => d is DiscoveredSceneControllerDevice);
        sink.Discovered.OfType<DiscoveredSceneControllerDevice>().Should().NotBeEmpty()
            .And.OnlyContain(d => d.Channels != null && d.Channels.Count == 2,
                "the aggregate keeps one channel per physical button on every pass");
    }

    [Fact]
    public async Task Emission_ForFoldedRemote_WhenPartsListUnreadable_DoesNotResurrectThePerEndpointDevice()
    {
        const ulong nodeId = 9102ul;
        var (harness, sink) = TwoButtonRemote();
        await harness.Plugin.EmitDiscoveryAfterCommissionAsync(harness.MakeNode(nodeId), "Remote", CancellationToken.None);
        sink.Discovered.Clear();
        sink.Removed.Clear();

        harness.Adapter.SetClusterForEndpoint(0, Descriptor, RootDescriptorNoParts);
        await RediscoverFromStoreAsync(harness, nodeId);

        sink.Discovered.Should().NotContain(d => d.SourceId == Src(nodeId, 1),
            "a degraded pass must never emit a per-endpoint device for a node whose buttons are folded "
            + "into {{nodeId}}:0 — that is the duplicate remote");
        sink.Discovered.Select(d => d.SourceId).Distinct().Should().BeSubsetOf(new[] { Src(nodeId, 0) });
    }

    [Fact]
    public async Task Emission_ForFoldedRemote_WhenNoClusterIsReadable_DoesNotEmitAnEmptyShell()
    {
        const ulong nodeId = 9103ul;
        var (harness, sink) = TwoButtonRemote();
        await harness.Plugin.EmitDiscoveryAfterCommissionAsync(harness.MakeNode(nodeId), "Remote", CancellationToken.None);
        sink.Discovered.Clear();

        harness.Adapter.ClearClusters();
        await RediscoverFromStoreAsync(harness, nodeId);

        sink.Discovered.Should().NotContain(d => d.SourceId == Src(nodeId, 1),
            "an unreadable pass must not create a capability-less {{nodeId}}:1 shell for a folded remote");
        sink.Discovered.OfType<DiscoveredUnknownDevice>().Should().BeEmpty(
            "the folded remote must never degrade into an Unknown device");
        MatterPluginTestSeam.ButtonEndpointOrdinals(harness.Plugin, nodeId)
            .Should().BeEquivalentTo(new ushort[] { 1, 2 },
                "a degraded pass must keep the button-ordinal routing it cannot re-derive");
    }

    [Fact]
    public async Task Emission_ThatLosesTheAdapterSessionMidWalk_LeavesNoPerEndpointSceneController()
    {
        const ulong nodeId = 9104ul;
        var (harness, sink) = TwoButtonRemote();

        harness.Adapter.NoSessionAfterReads = 3;
        await harness.Plugin.EmitDiscoveryAfterCommissionAsync(harness.MakeNode(nodeId), "Remote", CancellationToken.None);

        sink.Discovered.Should().NotContain(d => d.SourceId == Src(nodeId, 1) || d.SourceId == Src(nodeId, 2),
            "a pass that dies mid-emission must not leave a per-endpoint scene-controller device behind");

        harness.Adapter.NoSessionAfterReads = null;
        await harness.Plugin.EmitDiscoveryAfterCommissionAsync(harness.MakeNode(nodeId), "Remote", CancellationToken.None);

        sink.Discovered.Select(d => d.SourceId).Distinct().Should().BeEquivalentTo(new[] { Src(nodeId, 0) },
            "after the failure and the retry there is exactly ONE device: the {{nodeId}}:0 aggregate");
    }

    [Fact]
    public async Task Emission_FirstPassWithoutAPartsList_EmitsTheAggregateNotAPerEndpointDevice()
    {
        const ulong nodeId = 9105ul;
        var (harness, sink) = TwoButtonRemote(RootDescriptorNoParts);

        await harness.Plugin.EmitDiscoveryAfterCommissionAsync(harness.MakeNode(nodeId), "Remote", CancellationToken.None);

        sink.Discovered.Should().NotContain(d => d.SourceId == Src(nodeId, 1),
            "the ep-1 fallback must fold a scene controller into {{nodeId}}:0 instead of emitting {{nodeId}}:1");
        var dev = sink.Discovered.Should().ContainSingle().Which
            .Should().BeOfType<DiscoveredSceneControllerDevice>().Subject;
        dev.SourceId.Should().Be(Src(nodeId, 0));
        dev.BatteryLevel.Should().NotBeNull("the EP0 battery belongs to the aggregate");

        harness.Adapter.SetClusterForEndpoint(0, Descriptor, RootDescriptorWithParts);
        sink.Discovered.Clear();
        await RediscoverFromStoreAsync(harness, nodeId);

        sink.Discovered.Select(d => d.SourceId).Distinct().Should().BeEquivalentTo(new[] { Src(nodeId, 0) });
        sink.Discovered.OfType<DiscoveredSceneControllerDevice>().Should().NotBeEmpty()
            .And.OnlyContain(d => d.Channels != null && d.Channels.Count == 2);
    }

    [Fact]
    public async Task CommissionWithoutPartsList_SessionDrop_Fold_ThenBlindPass_NeverEmitsADuplicate()
    {
        const ulong nodeId = 9110ul;
        var (harness, sink) = TwoButtonRemote(RootDescriptorNoParts);
        var node = harness.MakeNode(nodeId);

        await harness.Plugin.EmitDiscoveryAfterCommissionAsync(node, "Remote", CancellationToken.None);

        harness.Adapter.NoSessionAfterReads = 1;
        await harness.Plugin.EmitDiscoveryAfterCommissionAsync(node, "Remote", CancellationToken.None);
        harness.Adapter.NoSessionAfterReads = null;

        harness.Adapter.SetClusterForEndpoint(0, Descriptor, RootDescriptorWithParts);
        await harness.Plugin.EmitDiscoveryAfterCommissionAsync(node, "Remote", CancellationToken.None);

        harness.Adapter.ClearClusters();
        await RediscoverFromStoreAsync(harness, nodeId);

        sink.Discovered.Select(d => d.SourceId).Distinct().Should().BeEquivalentTo(new[] { Src(nodeId, 0) },
            "across the whole rediscovery the backend must only ever hear about the {{nodeId}}:0 aggregate — a "
            + "per-endpoint device it has to delete again is the duplicate remote the operator saw");
        MatterPluginTestSeam.ButtonEndpointOrdinals(harness.Plugin, nodeId)
            .Should().BeEquivalentTo(new ushort[] { 1, 2 },
                "the readable pass's ordinal map survives the later blind pass");
    }

    [Fact]
    public async Task Emission_ForFoldedRemote_OnABlindPass_DoesNotShrinkTheAggregatesChannels()
    {
        const ulong nodeId = 9111ul;
        var (harness, sink) = TwoButtonRemote();
        await harness.Plugin.EmitDiscoveryAfterCommissionAsync(harness.MakeNode(nodeId), "Remote", CancellationToken.None);
        sink.Discovered.Clear();

        harness.Adapter.SetClusterForEndpoint(0, Descriptor, RootDescriptorNoParts);
        await RediscoverFromStoreAsync(harness, nodeId);

        sink.Discovered.OfType<DiscoveredSceneControllerDevice>()
            .Should().NotContain(d => d.Channels != null && d.Channels.Count < 2,
                "a blind pass must never re-emit the aggregate with fewer channels than the remote has");
        MatterPluginTestSeam.ButtonEndpointOrdinals(harness.Plugin, nodeId)
            .Should().BeEquivalentTo(new ushort[] { 1, 2 }, "and it must not shrink the ordinal map either");
    }

    [Fact]
    public async Task Emission_ForGenuineSingleEndpointSceneController_IsUnchanged()
    {
        const ulong nodeId = 9106ul;
        var sink = new CapturingDeviceEventSinkWithEvents();
        var harness = MatterStateHarness.CreateWithSink(sink);

        harness.Adapter.SetClusterForEndpoint(0, Descriptor, """{"0":[{"0":22,"1":1}],"1":[29],"3":[1]}""");
        harness.Adapter.SetClusterForEndpoint(1, Descriptor, """{"0":[{"0":15,"1":1}],"1":[59,29]}""");
        harness.Adapter.SetClusterForEndpoint(1, Switch, SwitchJson());

        await harness.Plugin.EmitDiscoveryAfterCommissionAsync(harness.MakeNode(nodeId), "Remote", CancellationToken.None);

        var dev = sink.Discovered.Should().ContainSingle().Which
            .Should().BeOfType<DiscoveredSceneControllerDevice>().Subject;
        dev.SourceId.Should().Be(Src(nodeId, 0));
        dev.Channels.Should().NotBeNull().And.HaveCount(1);
    }

    [Fact]
    public async Task Emission_ForNonSceneControllerOnTheSingleEndpointPath_StillUsesEp1()
    {
        const ulong nodeId = 9107ul;
        var sink = new CapturingDeviceEventSinkWithEvents();
        var harness = MatterStateHarness.CreateWithSink(sink);

        harness.Adapter.SetClusterForEndpoint(1, Descriptor, """{"0":[{"0":256,"1":1}],"1":[6,29]}""");
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterOnOff, """{"0": true}""");

        await harness.Plugin.EmitDiscoveryAfterCommissionAsync(harness.MakeNode(nodeId), "Lamp", CancellationToken.None);

        sink.Discovered.Should().ContainSingle().Which.SourceId.Should().Be(Src(nodeId, 1),
            "a single-endpoint non-button device is unaffected by the scene-controller fold");
        sink.Removed.Should().NotContain(Src(nodeId, 1));
    }

    [Fact]
    public async Task Emission_ForBridgedButtons_WhenPartsListUnreadable_IsNotFolded()
    {
        const ulong nodeId = 9108ul;
        var sink = new CapturingDeviceEventSinkWithEvents();
        var harness = MatterStateHarness.CreateWithSink(sink);

        harness.Adapter.SetClusterForEndpoint(0, Descriptor, """{"0":[{"0":14,"1":1}],"1":[29]}""");
        harness.Adapter.SetClusterForEndpoint(1, Descriptor, """{"0":[{"0":15,"1":1}],"1":[59,29,57]}""");
        harness.Adapter.SetClusterForEndpoint(1, Switch, SwitchJson());
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterBridgedDeviceBasicInformation,
            """{"1":"Button 1","17":true}""");

        await harness.Plugin.EmitDiscoveryAfterCommissionAsync(harness.MakeNode(nodeId), "Bridge", CancellationToken.None);

        sink.Discovered.Should().ContainSingle().Which.SourceId.Should().Be(Src(nodeId, 1),
            "a bridged button must not be folded into a {{nodeId}}:0 aggregate");
        MatterPluginTestSeam.ButtonEndpointOrdinals(harness.Plugin, nodeId).Should().BeNull(
            "a bridge never gets fold routing");
    }

    private static Task DeliverMultiPressAsync(
        MatterStateHarness harness, ulong nodeId, ushort endpointId, int position, int count,
        ulong eventNumber = 1)
    {
        var evt = new MatterClusterEventReceived(
            CorrelationId: Guid.Empty, NodeId: nodeId, EndpointId: endpointId, ClusterId: Switch,
            EventId: 0x06 , EventNumber: eventNumber, Priority: 1,
            PayloadJson: $"{{\"0\": {position}, \"1\": {count}}}", Timestamp: DateTimeOffset.UtcNow);
        return MatterPluginTestSeam.DispatchAsync(harness.Plugin,
            AdapterLinkAddresses.MatterClusterEvent("matter", "test"), TestWire.Serialize(evt));
    }

    [Fact]
    public async Task Fold_PersistsTheButtonEndpointOrdinals_OnTheNodeRecord()
    {
        const ulong nodeId = 9112ul;
        var (harness, _) = TwoButtonRemote();
        await harness.Plugin.EmitDiscoveryAfterCommissionAsync(harness.MakeNode(nodeId), "Remote", CancellationToken.None);

        var stored = await harness.FabricStore().GetNodeAsync(nodeId, CancellationToken.None);
        stored!.FoldedButtonEndpoints.Should().BeEquivalentTo(new ushort[] { 1, 2 },
            "the fold's ordinal list is the only record of which physical button is which — it must be durable, "
            + "not only in memory");
    }

    [Fact]
    public async Task ProcessRestart_FirstButtonPress_RoutesToTheAggregateWithTheOriginalOrdinal()
    {
        const ulong nodeId = 9113ul;
        var (first, _) = TwoButtonRemote();
        await first.Plugin.EmitDiscoveryAfterCommissionAsync(first.MakeNode(nodeId), "Remote", CancellationToken.None);
        MatterPluginTestSeam.ButtonEndpointOrdinals(first.Plugin, nodeId)
            .Should().BeEquivalentTo(new ushort[] { 1, 2 }, "the fold ran and numbered the buttons");

        var sink = new CapturingDeviceEventSinkWithEvents();
        var restarted = MatterStateHarness.RestartOver(first, sink);
        MatterPluginTestSeam.ButtonEndpointOrdinals(restarted.Plugin, nodeId)
            .Should().BeNull("a fresh process starts with no in-memory fold state at all");

        await DeliverMultiPressAsync(restarted, nodeId, endpointId: 2, position: 7, count: 1);

        var ev = sink.Events.Should().ContainSingle().Subject;
        ev.SourceId.Should().Be(Src(nodeId, 0),
            "the press must reach the aggregate, not {{nodeId}}:2 — a source the fold removed");
        ev.Event.Payload.ButtonIndex.Should().Be(1,
            "endpoint 2 is the ordinal-1 button, exactly as the fold numbered it before the restart "
            + "(NOT the Matter latching position 7)");
    }

    [Fact]
    public async Task ProcessRestart_OrdinalsAreStable_ForEveryButton()
    {
        const ulong nodeId = 9114ul;
        var (first, _) = TwoButtonRemote();
        await first.Plugin.EmitDiscoveryAfterCommissionAsync(first.MakeNode(nodeId), "Remote", CancellationToken.None);

        var sink = new CapturingDeviceEventSinkWithEvents();
        var restarted = MatterStateHarness.RestartOver(first, sink);

        await DeliverMultiPressAsync(restarted, nodeId, endpointId: 1, position: 3, count: 1);
        await DeliverMultiPressAsync(restarted, nodeId, endpointId: 2, position: 7, count: 1);

        sink.Events.Should().HaveCount(2);
        sink.Events.Should().OnlyContain(e => e.SourceId == Src(nodeId, 0));
        sink.Events.Select(e => e.Event.Payload.ButtonIndex).Should().BeEquivalentTo(new int?[] { 0, 1 },
            "a rehydrated map must reproduce the SAME ordinal for the same physical button (index into the "
            + "sorted endpoint-id list), so an automation bound to button 2 still fires on button 2");
    }

    [Fact]
    public async Task ProcessRestart_RecordWithoutFoldedIds_RoutesPerEndpointUntilOneReInterview()
    {
        const ulong nodeId = 9115ul;
        var (first, _) = TwoButtonRemote();
        await first.Plugin.EmitDiscoveryAfterCommissionAsync(first.MakeNode(nodeId), "Remote", CancellationToken.None);

        var store = first.FabricStore();
        var withoutBaselines = (await store.GetNodeAsync(nodeId, CancellationToken.None))! with { FoldedButtonEndpoints = null };
        await store.SaveNodeAsync(withoutBaselines, CancellationToken.None);

        var sink = new CapturingDeviceEventSinkWithEvents();
        var restarted = MatterStateHarness.RestartOver(first, sink);

        await DeliverMultiPressAsync(restarted, nodeId, endpointId: 2, position: 7, count: 1);
        sink.Events.Should().ContainSingle().Which.SourceId.Should().Be(Src(nodeId, 2),
            "a record carries no folded-button ids, so routing cannot be rehydrated for it");

        await restarted.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);
        sink.Events.Clear();
        await DeliverMultiPressAsync(restarted, nodeId, endpointId: 2, position: 7, count: 1, eventNumber: 2);

        sink.Events.Should().ContainSingle().Which.SourceId.Should().Be(Src(nodeId, 0),
            "after one re-interview the fold is re-established AND its ordinals are now persisted");
        (await restarted.FabricStore().GetNodeAsync(nodeId, CancellationToken.None))!
            .FoldedButtonEndpoints.Should().BeEquivalentTo(new ushort[] { 1, 2 },
                "so the NEXT restart needs no re-interview at all");
    }

    [Fact]
    public async Task RecordWithNeitherDurableField_OneSettlingWalk_FixesRoutingAndStopsReWalking()
    {
        const ulong nodeId = 9116ul;
        var (first, _) = TwoButtonRemote();
        await first.Plugin.EmitDiscoveryAfterCommissionAsync(first.MakeNode(nodeId), "Remote", CancellationToken.None);

        var store = first.FabricStore();
        var withoutBaselines = (await store.GetNodeAsync(nodeId, CancellationToken.None))! with
        {
            KnownPartsList = null,
            FoldedButtonEndpoints = null,
        };
        await store.SaveNodeAsync(withoutBaselines, CancellationToken.None);
        withoutBaselines.Endpoints.Should().Equal(new ushort[] { 0 }, "the record is folded, just without either baseline");

        var sink = new CapturingDeviceEventSinkWithEvents();
        var restarted = MatterStateHarness.RestartOver(first, sink);

        await restarted.Plugin.HandlePartsListChangeAsync(nodeId, "[1,2]", CancellationToken.None);

        var settled = (await restarted.FabricStore().GetNodeAsync(nodeId, CancellationToken.None))!;
        settled.KnownPartsList.Should().BeEquivalentTo(new ushort[] { 1, 2 },
            "the settling walk records the topology baseline");
        settled.FoldedButtonEndpoints.Should().BeEquivalentTo(new ushort[] { 1, 2 },
            "and the SAME walk records the button routing — one pass repairs both");

        sink.Discovered.Select(d => d.SourceId).Distinct().Should().BeEquivalentTo(new[] { Src(nodeId, 0) });
        await DeliverMultiPressAsync(restarted, nodeId, endpointId: 2, position: 7, count: 1);
        var ev = sink.Events.Should().ContainSingle().Subject;
        ev.SourceId.Should().Be(Src(nodeId, 0));
        ev.Event.Payload.ButtonIndex.Should().Be(1);

        restarted.Adapter.ReadRequests.Clear();
        sink.Discovered.Clear();
        await restarted.Plugin.HandlePartsListChangeAsync(nodeId, "[1,2]", CancellationToken.None);
        restarted.Adapter.ReadRequests.Should().BeEmpty("the topology is unchanged — nothing to re-walk");
        sink.Discovered.Should().BeEmpty();
    }

    private static async Task<(MatterStateHarness Harness, CapturingDeviceEventSinkWithEvents Sink)>
        RestartOverFoldedRecordAsync(ulong nodeId)
    {
        var (first, _) = TwoButtonRemote();
        await first.Plugin.EmitDiscoveryAfterCommissionAsync(first.MakeNode(nodeId), "Remote", CancellationToken.None);

        var store = first.FabricStore();
        var withoutBaselines = (await store.GetNodeAsync(nodeId, CancellationToken.None))! with
        {
            KnownPartsList = null,
            FoldedButtonEndpoints = null,
        };
        await store.SaveNodeAsync(withoutBaselines, CancellationToken.None);

        var sink = new CapturingDeviceEventSinkWithEvents();
        return (MatterStateHarness.RestartOver(first, sink), sink);
    }

    [Fact]
    public async Task FoldedRecord_WhenNothingIsReadable_DoesNotEmitAnEmptyShell()
    {
        const ulong nodeId = 9117ul;
        var (restarted, sink) = await RestartOverFoldedRecordAsync(nodeId);

        restarted.Adapter.ClearClusters();
        await restarted.Plugin.ReinterviewNodeAsync(nodeId, CancellationToken.None);

        sink.Discovered.Should().NotContain(d => d.SourceId == Src(nodeId, 1),
            "Endpoints=[0] still marks the node folded even with no persisted button ids, so a blind pass must "
            + "not emit a per-endpoint device");
        sink.Discovered.OfType<DiscoveredUnknownDevice>().Should().BeEmpty();
    }

    [Fact]
    public async Task FoldedRecord_WhenOnlyOneButtonIsReadable_DoesNotShrinkTheAggregate()
    {
        const ulong nodeId = 9118ul;
        var (restarted, sink) = await RestartOverFoldedRecordAsync(nodeId);

        restarted.Adapter.SetClusterForEndpoint(0, Descriptor, RootDescriptorNoParts);
        await restarted.Plugin.ReinterviewNodeAsync(nodeId, CancellationToken.None);

        sink.Discovered.Should().NotContain(d => d.SourceId == Src(nodeId, 1),
            "a folded remote never gets a per-endpoint device back");
        sink.Discovered.OfType<DiscoveredSceneControllerDevice>()
            .Should().NotContain(d => d.Channels != null && d.Channels.Count < 2,
                "and it must not be re-advertised with fewer channels than the operator's remote has buttons");
    }

    [Fact]
    public async Task WarmReconnect_WithTheOrdinalMapIntact_DoesNotReInterview()
    {
        const ulong nodeId = 9109ul;
        var (harness, _) = TwoButtonRemote();
        await harness.Plugin.EmitDiscoveryAfterCommissionAsync(harness.MakeNode(nodeId), "Remote", CancellationToken.None);

        MatterPluginTestSeam.ButtonEndpointOrdinals(harness.Plugin, nodeId)
            .Should().BeEquivalentTo(new ushort[] { 1, 2 });

        harness.Adapter.ReadRequests.Clear();
        await harness.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);

        harness.Adapter.ReadRequests.Should().NotContain(r => r.ClusterId == Descriptor,
            "a WARM reconnect of a folded remote must not re-read the Descriptor — the stored-interview path "
            + "already has everything it needs (no redundant re-interview)");
    }
}
