using System.Globalization;
using AwesomeAssertions;
using NSubstitute;
using Reeve.PluginAbstractions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterBridgedDiscoveryTests
{
    [Fact]
    public async Task BridgeNode_ChildrenDiscovered_WithNodeLabelFriendlyNames()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 100UL;

        harness.Adapter.SetClusterForEndpoint(0, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":14,"1":1}],"1":[29],"3":[1,2]}""");

        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":256,"1":2}],"1":[6,29,57]}""");
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterOnOff, """{"0": true}""");
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterBridgedDeviceBasicInformation,
            """{"5":"Kitchen Light","17":true}""");

        harness.Adapter.SetClusterForEndpoint(2, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":256,"1":2}],"1":[6,29,57]}""");
        harness.Adapter.SetClusterForEndpoint(2, MatterClusterMapper.ClusterOnOff, """{"0": false}""");
        harness.Adapter.SetClusterForEndpoint(2, MatterClusterMapper.ClusterBridgedDeviceBasicInformation,
            """{"5":"Living Room Light","17":true}""");

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Bridge Hub", CancellationToken.None);

        harness.Sink.Discovered.Should().HaveCount(2, "bridge has 2 child endpoints");
        var sourceIds = harness.Sink.Discovered.Select(d => d.SourceId).ToHashSet();
        sourceIds.Should().Contain($"{nodeId}:1");
        sourceIds.Should().Contain($"{nodeId}:2");
    }

    [Fact]
    public async Task BridgeNode_ChildFriendlyName_FromNodeLabel()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 101UL;

        harness.Adapter.SetClusterForEndpoint(0, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":14,"1":1}],"1":[29],"3":[1]}""");

        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":256,"1":2}],"1":[6,29,57]}""");
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterOnOff, """{"0": true}""");
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterBridgedDeviceBasicInformation,
            """{"5":"Office Lamp","17":true}""");

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Bridge Hub", CancellationToken.None);

        var discovered = harness.Sink.Discovered.Should().ContainSingle().Subject;
        discovered.FriendlyName.Should().Be("Office Lamp",
            "BridgedDeviceBasicInformation NodeLabel (attr 1) must be used as the child's friendly name");
    }

    [Fact]
    public async Task BridgeNode_ChildWithoutNodeLabel_FallsBackToParentName()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 102UL;

        harness.Adapter.SetClusterForEndpoint(0, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":14,"1":1}],"1":[29],"3":[1]}""");

        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":256,"1":2}],"1":[6,29,57]}""");
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterOnOff, """{"0": true}""");
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterBridgedDeviceBasicInformation,
            """{"17":true}""");

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Bridge Hub", CancellationToken.None);

        var discovered = harness.Sink.Discovered.Should().ContainSingle().Subject;
        discovered.FriendlyName.Should().Be("Bridge Hub",
            "when NodeLabel is absent, fall back to the parent node's friendly name");
    }

    [Fact]
    public async Task BridgedReachable_False_EmitsAvailabilityOffline()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 110UL;

        harness.Adapter.SetClusterForEndpoint(0, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":14,"1":1}],"1":[29],"3":[1]}""");
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":256,"1":2}],"1":[6,29,57]}""");
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterOnOff, """{"0": true}""");
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterBridgedDeviceBasicInformation,
            """{"5":"Bridged Light","17":true}""");

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Bridge Hub", CancellationToken.None);

        await harness.DeliverSubscribeEventAsync(nodeId, endpointId: 1,
            MatterClusterMapper.ClusterBridgedDeviceBasicInformation, attribute: 17, valueJson: "false");

        harness.Sink.AvailabilityChanges.Should().Contain(
            c => c.SourceId == $"{nodeId}:1" && !c.Online,
            "Reachable=false must emit DeviceAvailabilityChangedAsync(sourceId, online:false)");
    }

    [Fact]
    public async Task BridgedReachable_True_EmitsAvailabilityOnline()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 111UL;

        harness.Adapter.SetClusterForEndpoint(0, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":14,"1":1}],"1":[29],"3":[1]}""");
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":256,"1":2}],"1":[6,29,57]}""");
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterOnOff, """{"0": true}""");
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterBridgedDeviceBasicInformation,
            """{"5":"Bridged Light","17":false}""");

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Bridge Hub", CancellationToken.None);

        await harness.DeliverSubscribeEventAsync(nodeId, endpointId: 1,
            MatterClusterMapper.ClusterBridgedDeviceBasicInformation, attribute: 17, valueJson: "true");

        harness.Sink.AvailabilityChanges.Should().Contain(
            c => c.SourceId == $"{nodeId}:1" && c.Online,
            "Reachable=true must emit DeviceAvailabilityChangedAsync(sourceId, online:true)");
    }

    [Fact]
    public async Task BridgedReachable_OnlyAffectsTheSingleSource_NotNodeWide()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 112UL;

        harness.Adapter.SetClusterForEndpoint(0, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":14,"1":1}],"1":[29],"3":[1,2]}""");
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":256,"1":2}],"1":[6,29,57]}""");
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterOnOff, """{"0": true}""");
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterBridgedDeviceBasicInformation,
            """{"5":"Light A","17":true}""");
        harness.Adapter.SetClusterForEndpoint(2, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":256,"1":2}],"1":[6,29,57]}""");
        harness.Adapter.SetClusterForEndpoint(2, MatterClusterMapper.ClusterOnOff, """{"0": false}""");
        harness.Adapter.SetClusterForEndpoint(2, MatterClusterMapper.ClusterBridgedDeviceBasicInformation,
            """{"5":"Light B","17":true}""");

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Bridge Hub", CancellationToken.None);

        await harness.DeliverSubscribeEventAsync(nodeId, endpointId: 1,
            MatterClusterMapper.ClusterBridgedDeviceBasicInformation, attribute: 17, valueJson: "false");

        harness.Sink.AvailabilityChanges.Should().Contain(
            c => c.SourceId == $"{nodeId}:1" && !c.Online);
        harness.Sink.AvailabilityChanges.Should().NotContain(
            c => c.SourceId == $"{nodeId}:2",
            "Reachable report on ep-1 must not affect ep-2 availability");
    }

    [Fact]
    public async Task DynamicPartsList_NewEndpoint_EmitsDiscovery()
    {
        var harness = MatterStateHarness.CreateWithTime();
        const ulong nodeId = 120UL;

        harness.Adapter.SetClusterForEndpoint(0, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":14,"1":1}],"1":[29],"3":[1]}""");
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":256,"1":2}],"1":[6,29]}""");
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterOnOff, """{"0": true}""");

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Bridge Hub", CancellationToken.None);
        harness.Sink.Discovered.Should().ContainSingle("initial walk: one endpoint");

        harness.Adapter.SetClusterForEndpoint(2, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":256,"1":2}],"1":[6,29]}""");
        harness.Adapter.SetClusterForEndpoint(2, MatterClusterMapper.ClusterOnOff, """{"0": false}""");
        harness.Adapter.SetClusterForEndpoint(0, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":14,"1":1}],"1":[29],"3":[1,2]}""");

        await harness.DeliverSubscribeEventAsync(nodeId, endpointId: 0,
            MatterClusterMapper.ClusterDescriptor, attribute: 3, valueJson: "[1,2]");

        harness.Sink.Discovered.Should().ContainSingle("re-walk is debounced — must not fire before the window");

        harness.Time!.Advance(TimeSpan.FromSeconds(6));
        await harness.Plugin.LastPartsListRewalkTask;

        harness.Sink.Discovered.Count.Should().BeGreaterThan(1,
            "dynamic PartsList growth must trigger discovery of the new endpoint after the debounce window");
        harness.Sink.Discovered.Should().Contain(d => d.SourceId == $"{nodeId}:2",
            "the new endpoint-2 must be discovered after PartsList expand event");
    }

    [Fact]
    public async Task DynamicPartsList_VanishedEndpoint_EmitsRemoval()
    {
        var harness = MatterStateHarness.CreateWithTime();
        const ulong nodeId = 121UL;

        harness.Adapter.SetClusterForEndpoint(0, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":14,"1":1}],"1":[29],"3":[1,2]}""");
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":256,"1":2}],"1":[6,29]}""");
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterOnOff, """{"0": true}""");
        harness.Adapter.SetClusterForEndpoint(2, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":256,"1":2}],"1":[6,29]}""");
        harness.Adapter.SetClusterForEndpoint(2, MatterClusterMapper.ClusterOnOff, """{"0": false}""");

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Bridge Hub", CancellationToken.None);
        harness.Sink.Discovered.Should().HaveCount(2, "initial walk: two endpoints");

        harness.Adapter.SetClusterForEndpoint(0, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":14,"1":1}],"1":[29],"3":[1]}""");

        harness.Sink.Removed.Clear();
        await harness.DeliverSubscribeEventAsync(nodeId, endpointId: 0,
            MatterClusterMapper.ClusterDescriptor, attribute: 3, valueJson: "[1]");

        harness.Time!.Advance(TimeSpan.FromSeconds(6));
        await harness.Plugin.LastPartsListRewalkTask;

        harness.Sink.Removed.Should().Contain($"{nodeId}:2",
            "vanished endpoint-2 must be removed via DeviceRemovedAsync");
    }

    [Fact]
    public async Task DynamicPartsList_BurstOfReports_CoalescedIntoOneRewalk()
    {
        var harness = MatterStateHarness.CreateWithTime();
        const ulong nodeId = 140UL;

        harness.Adapter.SetClusterForEndpoint(0, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":14,"1":1}],"1":[29],"3":[1]}""");
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":256,"1":2}],"1":[6,29]}""");
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterOnOff, """{"0": true}""");

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Bridge Hub", CancellationToken.None);

        harness.Adapter.SetClusterForEndpoint(2, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":256,"1":2}],"1":[6,29]}""");
        harness.Adapter.SetClusterForEndpoint(2, MatterClusterMapper.ClusterOnOff, """{"0": false}""");
        harness.Adapter.SetClusterForEndpoint(3, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":256,"1":2}],"1":[6,29]}""");
        harness.Adapter.SetClusterForEndpoint(3, MatterClusterMapper.ClusterOnOff, """{"0": false}""");
        harness.Adapter.SetClusterForEndpoint(0, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":14,"1":1}],"1":[29],"3":[1,2,3]}""");

        harness.Adapter.ReadRequests.Clear();

        await harness.DeliverSubscribeEventAsync(nodeId, endpointId: 0,
            MatterClusterMapper.ClusterDescriptor, attribute: 3, valueJson: "[1,2]");
        harness.Time!.Advance(TimeSpan.FromSeconds(1));
        await harness.DeliverSubscribeEventAsync(nodeId, endpointId: 0,
            MatterClusterMapper.ClusterDescriptor, attribute: 3, valueJson: "[1,2,3]");

        var rootReadsBeforeWindow = harness.Adapter.ReadRequests.Count(r =>
            r.EndpointId == 0 && r.ClusterId == MatterClusterMapper.ClusterDescriptor);
        rootReadsBeforeWindow.Should().Be(0, "no re-walk may fire before the debounce window elapses");

        harness.Time!.Advance(TimeSpan.FromSeconds(6));
        await harness.Plugin.LastPartsListRewalkTask;

        var rootReadsAfterWindow = harness.Adapter.ReadRequests.Count(r =>
            r.EndpointId == 0 && r.ClusterId == MatterClusterMapper.ClusterDescriptor);
        rootReadsAfterWindow.Should().Be(1,
            "a burst of PartsList reports must coalesce into exactly ONE full re-walk (one root Descriptor read)");

        harness.Sink.Discovered.Should().Contain(d => d.SourceId == $"{nodeId}:3",
            "the single re-walk uses the latest reported PartsList (which includes ep-3)");
    }

    [Fact]
    public async Task DynamicPartsList_UtilityOnlyEndpoint_DoesNotRewalkForever()
    {
        var harness = MatterStateHarness.CreateWithTime();
        const ulong nodeId = 141UL;

        harness.Adapter.SetClusterForEndpoint(0, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":14,"1":1}],"1":[29],"3":[1,2]}""");
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":256,"1":2}],"1":[6,29]}""");
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterOnOff, """{"0": true}""");
        harness.Adapter.SetClusterForEndpoint(2, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":18,"1":1}],"1":[29,42]}""");

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Ceiling Light", CancellationToken.None);

        harness.Sink.Discovered.Should().ContainSingle("only the real application endpoint ep-1 is emitted")
            .Which.SourceId.Should().Be($"{nodeId}:1");

        harness.Adapter.ReadRequests.Clear();
        harness.Sink.Discovered.Clear();
        await harness.DeliverSubscribeEventAsync(nodeId, endpointId: 0,
            MatterClusterMapper.ClusterDescriptor, attribute: 3, valueJson: "[1,2]");
        harness.Time!.Advance(TimeSpan.FromSeconds(6));
        await harness.Plugin.LastPartsListRewalkTask;

        harness.Adapter.ReadRequests.Count(r =>
                r.EndpointId == 0 && r.ClusterId == MatterClusterMapper.ClusterDescriptor)
            .Should().Be(0,
                "an UNCHANGED PartsList must never trigger a re-walk — a utility-only endpoint that discovery "
                + "deliberately skips is not a topology change, and re-walking it resubscribes the node and "
                + "replays its whole event buffer forever");
        harness.Sink.Discovered.Should().BeEmpty("nothing changed, so nothing may be re-emitted");
    }

    [Fact]
    public async Task DynamicPartsList_RecordWithUtilityEndpoint_ConvergesAfterOneRewalk()
    {
        var harness = MatterStateHarness.CreateWithTime();
        const ulong nodeId = 142UL;

        harness.Adapter.SetClusterForEndpoint(0, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":14,"1":1}],"1":[29],"3":[1,2]}""");
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":256,"1":2}],"1":[6,29]}""");
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterOnOff, """{"0": true}""");
        harness.Adapter.SetClusterForEndpoint(2, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":18,"1":1}],"1":[29,42]}""");

        var withoutBaselines = harness.MakeNode(nodeId) with { Endpoints = new ushort[] { 1 }, KnownPartsList = null };
        await harness.Plugin.FabricStore.SaveNodeAsync(withoutBaselines, CancellationToken.None);

        harness.Adapter.ReadRequests.Clear();
        await harness.DeliverSubscribeEventAsync(nodeId, endpointId: 0,
            MatterClusterMapper.ClusterDescriptor, attribute: 3, valueJson: "[1,2]");
        harness.Time!.Advance(TimeSpan.FromSeconds(6));
        await harness.Plugin.LastPartsListRewalkTask;

        harness.Adapter.ReadRequests.Count(r =>
                r.EndpointId == 0 && r.ClusterId == MatterClusterMapper.ClusterDescriptor)
            .Should().Be(1, "a record has no baseline, so the first report costs one re-walk");

        harness.Adapter.ReadRequests.Clear();
        await harness.DeliverSubscribeEventAsync(nodeId, endpointId: 0,
            MatterClusterMapper.ClusterDescriptor, attribute: 3, valueJson: "[1,2]");
        harness.Time!.Advance(TimeSpan.FromSeconds(6));
        await harness.Plugin.LastPartsListRewalkTask;

        harness.Adapter.ReadRequests.Count(r =>
                r.EndpointId == 0 && r.ClusterId == MatterClusterMapper.ClusterDescriptor)
            .Should().Be(0, "the loop must break itself after one re-walk — no operator action, no re-commission");
    }

    [Fact]
    public async Task DynamicPartsList_EndpointThatDidNotAnswer_IsRetriedNotMasked()
    {
        var harness = MatterStateHarness.CreateWithTime();
        const ulong nodeId = 143UL;

        harness.Adapter.SetClusterForEndpoint(0, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":14,"1":1}],"1":[29],"3":[1,2]}""");
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":256,"1":2}],"1":[6,29]}""");
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterOnOff, """{"0": true}""");

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Ceiling Light", CancellationToken.None);
        harness.Sink.Discovered.Should().ContainSingle("only ep-1 answered");

        harness.Adapter.SetClusterForEndpoint(2, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":256,"1":2}],"1":[6,29]}""");
        harness.Adapter.SetClusterForEndpoint(2, MatterClusterMapper.ClusterOnOff, """{"0": false}""");

        harness.Sink.Discovered.Clear();
        await harness.DeliverSubscribeEventAsync(nodeId, endpointId: 0,
            MatterClusterMapper.ClusterDescriptor, attribute: 3, valueJson: "[1,2]");
        harness.Time!.Advance(TimeSpan.FromSeconds(6));
        await harness.Plugin.LastPartsListRewalkTask;

        harness.Sink.Discovered.Should().Contain(d => d.SourceId == $"{nodeId}:2",
            "an endpoint that never answered must NOT be recorded as known — it has to be retried and "
            + "discovered once it wakes up");
    }

    [Fact]
    public async Task ServerListChange_OnEndpoint_TriggersFullReinterview()
    {
        var harness = MatterStateHarness.CreateWithTime();
        const ulong nodeId = 130UL;

        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":256,"1":2}],"1":[6,29]}""");
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterOnOff, """{"0": true}""");

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Light", CancellationToken.None);
        harness.Sink.Discovered.Should().ContainSingle("initial discovery: one device");
        harness.Sink.Discovered.Clear();

        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":256,"1":2}],"1":[6,8,29]}""");
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterLevelControl, """{"0": 128}""");

        await harness.DeliverSubscribeEventAsync(nodeId, endpointId: 1,
            MatterClusterMapper.ClusterDescriptor, attribute: 1, valueJson: "[6,8,29]");

        harness.Sink.Discovered.Should().BeEmpty(
            "the ServerList re-interview must be offloaded off the ingest pump, not run inline on delivery");

        harness.Time!.Advance(TimeSpan.FromSeconds(6));
        await harness.Plugin.LastReinterviewTask;

        harness.Sink.Discovered.Should().NotBeEmpty(
            "a changed ServerList must trigger a full re-interview that re-emits the (re-typed) device");
        harness.Sink.Discovered.Should().Contain(d => d.SourceId == $"{nodeId}:1",
            "the re-interview must re-emit endpoint-1");
    }

    [Fact]
    public async Task ServerListChange_BurstOfReports_CoalescesIntoOneReinterview()
    {
        var harness = MatterStateHarness.CreateWithTime();
        const ulong nodeId = 132UL;

        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":256,"1":2}],"1":[6,29]}""");
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterOnOff, """{"0": true}""");

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Light", CancellationToken.None);

        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":256,"1":2}],"1":[6,8,29]}""");
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterLevelControl, """{"0": 128}""");
        harness.Sink.Discovered.Clear();

        for (var i = 0; i < 3; i++)
            await harness.DeliverSubscribeEventAsync(nodeId, endpointId: 1,
                MatterClusterMapper.ClusterDescriptor, attribute: 1, valueJson: "[6,8,29]");

        harness.Sink.Discovered.Should().BeEmpty("all three reports are debounced — nothing fires before the window");

        harness.Time!.Advance(TimeSpan.FromSeconds(6));
        await harness.Plugin.LastReinterviewTask;

        harness.Sink.Discovered.Count.Should().Be(1,
            "a burst of ServerList reports must coalesce into a single re-interview after the debounce window");
    }

    [Fact]
    public async Task ServerListReport_Unchanged_DoesNotReinterview()
    {
        var harness = MatterStateHarness.CreateWithTime();
        const ulong nodeId = 131UL;

        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":256,"1":2}],"1":[6,29]}""");
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterOnOff, """{"0": true}""");

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Light", CancellationToken.None);
        harness.Sink.Discovered.Clear();

        await harness.DeliverSubscribeEventAsync(nodeId, endpointId: 1,
            MatterClusterMapper.ClusterDescriptor, attribute: 1, valueJson: "[6,29]");

        harness.Time!.Advance(TimeSpan.FromSeconds(6));
        await harness.Plugin.LastReinterviewTask;

        harness.Plugin.LastReinterviewTask.Should().BeSameAs(Task.CompletedTask,
            "an unchanged ServerList report must not arm a re-interview timer");
        harness.Sink.Discovered.Should().BeEmpty(
            "an unchanged ServerList report (resubscribe replay) must NOT trigger a re-interview");
    }

    private const string NoDeviceIssueCode = "matter_node_exposes_no_device";

    [Fact]
    public async Task NodeExposingOnlyAnEmptyAggregator_DiscoversNothing_ButRaisesAnIssueNamingWhatItFound()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 12345678901234567890UL;

        harness.Adapter.SetClusterForEndpoint(0, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":22,"1":1}],"1":[29],"3":[1]}""");
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":14,"1":1}],"1":[3,29]}""");

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Device One", CancellationToken.None);

        harness.Sink.Discovered.Should().BeEmpty(
            "an empty bridge exposes no device, and inventing one would be worse than saying nothing");

        await harness.IssueRegistry.Received(1).RaiseIssueAsync(
            Arg.Is<Reeve.PluginAbstractions.Repairs.IssueReport>(report =>
                report.Code == NoDeviceIssueCode
                && report.Subject == NoDeviceIssueSubject(nodeId)
                && report.Message.Contains(nodeId.ToString())
                && report.Message.Contains("Device One")
                && report.FixHint != null
                && (report.FixHint.Contains("bridge", StringComparison.OrdinalIgnoreCase)
                    || report.FixHint.Contains("vendor's app", StringComparison.OrdinalIgnoreCase))),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task NodeThatLaterExposesADevice_ClearsTheIssue()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 200UL;

        harness.Adapter.SetClusterForEndpoint(0, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":22,"1":1}],"1":[29],"3":[1]}""");
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":14,"1":1}],"1":[3,29]}""");

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Empty Bridge", CancellationToken.None);
        await harness.IssueRegistry.Received().RaiseIssueAsync(
            Arg.Is<Reeve.PluginAbstractions.Repairs.IssueReport>(report =>
                report.Code == NoDeviceIssueCode && report.Subject == NoDeviceIssueSubject(nodeId)),
            Arg.Any<CancellationToken>());

        harness.Adapter.SetClusterForEndpoint(0, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":22,"1":1}],"1":[29],"3":[1,2]}""");
        harness.Adapter.SetClusterForEndpoint(2, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":256,"1":2}],"1":[6,29,57]}""");
        harness.Adapter.SetClusterForEndpoint(2, MatterClusterMapper.ClusterOnOff, """{"0": true}""");
        harness.Adapter.SetClusterForEndpoint(2, MatterClusterMapper.ClusterBridgedDeviceBasicInformation,
            """{"5":"Bridged Lamp","17":true}""");

        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Empty Bridge", CancellationToken.None);

        harness.Sink.Discovered.Should().NotBeEmpty("the bridged child must now be discovered");
        await harness.IssueRegistry.Received(1).ClearIssueAsync(
            NoDeviceIssueCode, NoDeviceIssueSubject(nodeId), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AnOrdinaryNodeWithDevices_NeverRaisesTheIssue()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 201UL;

        harness.Adapter.SetClusterForEndpoint(0, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":22,"1":1}],"1":[29],"3":[1]}""");
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":256,"1":2}],"1":[6,29]}""");
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterOnOff, """{"0": true}""");

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Light", CancellationToken.None);

        await harness.IssueRegistry.DidNotReceive().RaiseIssueAsync(
            Arg.Any<Reeve.PluginAbstractions.Repairs.IssueReport>(),
            Arg.Any<CancellationToken>());
    }

    private static string NoDeviceIssueSubject(ulong nodeId) =>
        "matter-node:" + nodeId.ToString(CultureInfo.InvariantCulture);
}
