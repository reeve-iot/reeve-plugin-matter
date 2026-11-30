using AwesomeAssertions;
using NSubstitute;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;
using Reeve.PluginAbstractions.Repairs;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterLargeBridgeWalkTests
{
    private const uint Descriptor = MatterClusterMapper.ClusterDescriptor;
    private const int Ceiling = MatterPlugin.MaxWalkedEndpoints;

    [Fact]
    public async Task ABridgeWithFortyDevices_DiscoversEveryOne()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 401UL;
        var devices = Range(2, 40);
        ConfigureBridge(harness, devices);

        await harness.Plugin.EmitDiscoveryForNodeAsync(harness.MakeNode(nodeId), "Bridge", CancellationToken.None);

        DiscoveredSources(harness).Should().Equal(Sources(nodeId, devices));
    }

    [Fact]
    public async Task TheSubscriptionPrimeOfAFortyDeviceBridge_DoesNotWalkItAgain()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 402UL;
        var devices = Range(2, 40);
        ConfigureBridge(harness, devices);
        await harness.Plugin.EmitDiscoveryForNodeAsync(harness.MakeNode(nodeId), "Bridge", CancellationToken.None);
        harness.Adapter.ReadRequests.Clear();

        await harness.Plugin.HandlePartsListChangeAsync(nodeId, PartsListJson(devices), CancellationToken.None);

        harness.Adapter.ReadRequests.Should().BeEmpty("nothing on the bridge changed, so a re-walk only feeds the loop");
    }

    [Fact]
    public async Task ABridgePastTheCeiling_SaysWhatItLeftOut_InTheIssueAndTheEndpointView()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 403UL;
        var devices = Range(2, Ceiling + 2);
        ConfigureBridge(harness, devices);

        await harness.Plugin.EmitDiscoveryForNodeAsync(harness.MakeNode(nodeId), "Big bridge", CancellationToken.None);

        var walked = devices.Take(Ceiling - 1).ToList();
        DiscoveredSources(harness).Should().Equal(Sources(nodeId, walked));
        await harness.IssueRegistry.Received().RaiseIssueAsync(
            MatterPlugin.PartsListPastCeilingIssueCode, IssueSeverity.Warning,
            Arg.Is<string>(m => m.Contains($"node {nodeId}") && m.Contains("3 more")),
            Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<IReadOnlyDictionary<string, object?>?>(),
            Arg.Any<CancellationToken>());
        (await EndpointView(harness)).Should().Contain("3 more endpoint(s)");
    }

    [Fact]
    public async Task ANodePastTheCeilingThatYieldsNoDevice_StillSaysWhatItLeftOut()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 415UL;
        var endpoints = Range(1, Ceiling + 3);
        SetRootPartsList(harness, endpoints.Skip(1));
        foreach (var endpoint in endpoints)
            harness.Adapter.SetClusterForEndpoint(endpoint, Descriptor, """{"0":[{"0":17,"1":1}],"1":[29]}""");

        await harness.Plugin.EmitDiscoveryForNodeAsync(harness.MakeNode(nodeId), "Hub", CancellationToken.None);

        harness.Sink.Discovered.Should().BeEmpty("precondition: this walk produces no device");
        (await EndpointView(harness)).Should().Contain("3 more endpoint(s)");
    }

    [Fact]
    public async Task TheSubscriptionPrimeOfABridgePastTheCeiling_NeitherWalksItAgainNorRemovesAnything()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 404UL;
        var devices = Range(2, Ceiling + 2);
        ConfigureBridge(harness, devices);
        await harness.Plugin.EmitDiscoveryForNodeAsync(harness.MakeNode(nodeId), "Big bridge", CancellationToken.None);
        harness.Adapter.ReadRequests.Clear();
        harness.Sink.Removed.Clear();

        await harness.Plugin.HandlePartsListChangeAsync(nodeId, PartsListJson(devices), CancellationToken.None);

        harness.Adapter.ReadRequests.Should().BeEmpty(
            "the endpoints past the ceiling are left out on purpose, and re-walking for them never reaches them");
        harness.Sink.Removed.Should().BeEmpty();
    }

    [Fact]
    public async Task ABridgeThatShrinksUnderTheCeiling_DiscoversWhatWasLeftOut_AndRetractsTheIssue()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 405UL;
        var devices = Range(2, Ceiling + 2);
        ConfigureBridge(harness, devices);
        await harness.Plugin.EmitDiscoveryForNodeAsync(harness.MakeNode(nodeId), "Big bridge", CancellationToken.None);
        var leftOut = devices.Skip(Ceiling - 1).ToList();
        harness.Sink.Discovered.Clear();
        harness.IssueRegistry.ClearReceivedCalls();

        var shrunk = devices.Skip(3).ToList();
        SetRootPartsList(harness, shrunk);
        await harness.Plugin.HandlePartsListChangeAsync(nodeId, PartsListJson(shrunk), CancellationToken.None);

        DiscoveredSources(harness).Should().Contain(leftOut.Select(ep => Src(nodeId, ep)));
        await harness.IssueRegistry.Received().ClearIssueAsync(
            MatterPlugin.PartsListPastCeilingIssueCode, Arg.Any<CancellationToken>());
        (await EndpointView(harness)).Should().NotContain("more endpoint(s)");
    }

    [Fact]
    public async Task AnEndpointPastTheCeiling_IsStillWalkedWhenItMovesUnder_AfterAReportThatOnlyTrimmedTheList()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 406UL;
        var devices = Range(2, Ceiling + 2);
        ConfigureBridge(harness, devices);
        await harness.Plugin.EmitDiscoveryForNodeAsync(harness.MakeNode(nodeId), "Big bridge", CancellationToken.None);
        var firstLeftOut = devices[Ceiling - 1];

        var trimmed = devices.SkipLast(1).ToList();
        SetRootPartsList(harness, trimmed);
        await harness.Plugin.HandlePartsListChangeAsync(nodeId, PartsListJson(trimmed), CancellationToken.None);
        harness.Sink.Discovered.Clear();

        var moved = trimmed.Skip(1).ToList();
        SetRootPartsList(harness, moved);
        await harness.Plugin.HandlePartsListChangeAsync(nodeId, PartsListJson(moved), CancellationToken.None);

        DiscoveredSources(harness).Should().Contain(Src(nodeId, firstLeftOut),
            "no walk has ever read it, so the trim must not have recorded it as known");
    }

    [Fact]
    public async Task ABridgeThatDropsOnlyWhatWasPastTheCeiling_RetractsTheIssue_WithoutAWalk()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 410UL;
        var devices = Range(2, Ceiling + 2);
        ConfigureBridge(harness, devices);
        await harness.Plugin.EmitDiscoveryForNodeAsync(harness.MakeNode(nodeId), "Big bridge", CancellationToken.None);
        harness.IssueRegistry.ClearReceivedCalls();
        harness.Adapter.ReadRequests.Clear();

        var underCeiling = devices.Take(Ceiling - 1).ToList();
        await harness.Plugin.HandlePartsListChangeAsync(nodeId, PartsListJson(underCeiling), CancellationToken.None);

        harness.Adapter.ReadRequests.Should().BeEmpty("every endpoint still listed was already walked");
        await harness.IssueRegistry.Received().ClearIssueAsync(
            MatterPlugin.PartsListPastCeilingIssueCode, Arg.Any<CancellationToken>());
        (await EndpointView(harness)).Should().NotContain("more endpoint(s)");
    }

    [Fact]
    public async Task RemovingANodePastTheCeiling_RetractsTheIssue()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 407UL;
        ConfigureBridge(harness, Range(2, Ceiling + 2));
        await harness.Plugin.EmitDiscoveryForNodeAsync(harness.MakeNode(nodeId), "Big bridge", CancellationToken.None);
        harness.IssueRegistry.ClearReceivedCalls();

        await harness.DeliverDecommissionResponseAsync(nodeId, success: true);

        await harness.IssueRegistry.Received().ClearIssueAsync(
            MatterPlugin.PartsListPastCeilingIssueCode, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ABridgeThatFallsSilentMidWalk_IsNotProbedToTheEnd_AndKeepsEveryDeviceItCouldNotRead()
    {
        var harness = MatterStateHarness.CreateWithManualTime();
        const ulong nodeId = 408UL;
        var devices = Range(2, 40);
        ConfigureBridge(harness, devices);
        await harness.Plugin.EmitDiscoveryForNodeAsync(harness.MakeNode(nodeId), "Bridge", CancellationToken.None);

        FallSilentFrom(harness, devices, 10);
        harness.Adapter.ReadRequests.Clear();
        var stored = await harness.FabricStore().GetNodeAsync(nodeId, CancellationToken.None);

        await harness.Plugin.EmitDiscoveryForNodeAsync(stored!, "Bridge", CancellationToken.None);

        var endpointsRead = harness.Adapter.ReadRequests.Select(r => r.EndpointId).Distinct().ToList();
        endpointsRead.Should().Contain(new ushort[] { 10, 11 }, "the walk has to try before it can give up");
        endpointsRead.Should().NotContain(ep => ep > 11,
            "two endpoints in a row timed out empty; each further one would cost a full blind probe");
        (await EndpointView(harness)).Should().Contain("ep12 — `0x010A` — **device**",
            "an endpoint nobody could read keeps what the last read found, vendor pack fields included");

        await harness.DeliverDecommissionResponseAsync(nodeId, success: true);
        harness.Sink.Removed.Should().Contain(devices.Where(ep => ep >= 10).Select(ep => Src(nodeId, ep)),
            "a device the walk could not read still exists, so removing its node has to remove it too");
    }

    [Fact]
    public async Task EndpointsThatFailFast_DoNotStopTheWalk()
    {
        var harness = MatterStateHarness.CreateWithManualTime();
        const ulong nodeId = 413UL;
        var devices = Range(2, 20);
        ConfigureBridge(harness, devices);
        SetRootPartsList(harness, devices.Take(3).Concat(new ushort[] { 90, 91 }).Concat(devices.Skip(3)));

        await harness.Plugin.EmitDiscoveryForNodeAsync(harness.MakeNode(nodeId), "Bridge", CancellationToken.None);

        DiscoveredSources(harness).Should().Equal(Sources(nodeId, devices));
    }

    [Fact]
    public async Task AFirstWalkThatStopsShort_ListsWhatItDidNotReadInTheEndpointView()
    {
        var harness = MatterStateHarness.CreateWithManualTime();
        const ulong nodeId = 414UL;
        var devices = Range(2, 20);
        ConfigureBridge(harness, devices);
        FallSilentFrom(harness, devices, 10);

        await harness.Plugin.EmitDiscoveryForNodeAsync(harness.MakeNode(nodeId), "Bridge", CancellationToken.None);

        (await EndpointView(harness)).Should().Contain("ep12 — _none advertised_ — **not-read**");
    }

    [Fact]
    public async Task AfterAWalkThatStoppedShort_AReconnectStillReEmitsTheDevicesItCouldNotRead()
    {
        var harness = MatterStateHarness.CreateWithManualTime();
        const ulong nodeId = 412UL;
        var devices = Range(2, 20);
        ConfigureBridge(harness, devices);
        await harness.Plugin.EmitDiscoveryForNodeAsync(harness.MakeNode(nodeId), "Bridge", CancellationToken.None);
        FallSilentFrom(harness, devices, 10);
        var stored = await harness.FabricStore().GetNodeAsync(nodeId, CancellationToken.None);
        await harness.Plugin.EmitDiscoveryForNodeAsync(stored!, "Bridge", CancellationToken.None);
        harness.Sink.Discovered.Clear();
        harness.Adapter.ReadRequests.Clear();

        await harness.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);

        harness.Adapter.ReadRequests.Should().BeEmpty("precondition: this is the stored-interview path, not a walk");
        DiscoveredSources(harness).Should().Contain(devices.Where(ep => ep >= 10).Select(ep => Src(nodeId, ep)));
    }

    [Fact]
    public async Task Endpoint1PastWhereTheWalkStopped_KeepsItsDevice()
    {
        var harness = MatterStateHarness.CreateWithManualTime();
        const ulong nodeId = 409UL;
        ushort[] partsList = [2, 3, 1];
        harness.Adapter.SetClusterForEndpoint(0, Descriptor, """{"0":[{"0":22,"1":1}],"1":[29,40],"3":[2,3,1]}""");
        foreach (var ep in partsList)
            ConfigureLight(harness, ep);
        await harness.Plugin.EmitDiscoveryForNodeAsync(harness.MakeNode(nodeId), "Lights", CancellationToken.None);
        harness.Sink.Discovered.Select(d => d.SourceId).Should().Contain(Src(nodeId, 1), "precondition");

        harness.Adapter.ClearClusters();
        harness.Adapter.SetClusterForEndpoint(0, Descriptor, """{"0":[{"0":22,"1":1}],"1":[29,40],"3":[2,3,1]}""");
        ReadsTimeOutOn(harness, ep => ep != 0);
        harness.Sink.Removed.Clear();
        var stored = await harness.FabricStore().GetNodeAsync(nodeId, CancellationToken.None);

        await harness.Plugin.EmitDiscoveryForNodeAsync(stored!, "Lights", CancellationToken.None);

        harness.Sink.Removed.Should().NotContain(Src(nodeId, 1),
            "endpoint 1 is in the PartsList; the walk merely stopped before reading it");
    }

    [Fact]
    public async Task AFoldedRemoteWhoseWalkStopsShort_KeepsRoutingTheButtonsItDidNotReach()
    {
        var sink = new CapturingDeviceEventSinkWithEvents();
        var harness = MatterStateHarness.CreateWithManualTime(deviceEvents: sink);
        const ulong nodeId = 411UL;
        harness.Adapter.SetClusterForEndpoint(0, Descriptor, """{"0":[{"0":22,"1":1}],"1":[29],"3":[1,2,3,4]}""");
        foreach (var ep in new ushort[] { 1, 2, 3, 4 })
            ConfigureButton(harness, ep);
        await harness.Plugin.EmitDiscoveryForNodeAsync(harness.MakeNode(nodeId), "Remote", CancellationToken.None);

        harness.Adapter.ClearClusters();
        harness.Adapter.SetClusterForEndpoint(0, Descriptor, """{"0":[{"0":22,"1":1}],"1":[29],"3":[1,2,3,4]}""");
        ConfigureButton(harness, 1);
        ConfigureButton(harness, 4);
        ReadsTimeOutOn(harness, ep => ep is 2 or 3);
        var stored = await harness.FabricStore().GetNodeAsync(nodeId, CancellationToken.None);
        await harness.Plugin.EmitDiscoveryForNodeAsync(stored!, "Remote", CancellationToken.None);
        sink.Events.Clear();

        var press = new MatterClusterEventReceived(
            CorrelationId: Guid.Empty, NodeId: nodeId, EndpointId: 4, ClusterId: MatterClusterMapper.ClusterSwitch,
            EventId: 0x06, EventNumber: 1, Priority: 1, PayloadJson: """{"0": 1, "1": 1}""",
            Timestamp: DateTimeOffset.UtcNow);
        await MatterPluginTestSeam.DispatchAsync(harness.Plugin,
            AdapterLinkAddresses.MatterClusterEvent("matter", "test"), TestWire.Serialize(press));

        var routed = sink.Events.Should().ContainSingle().Subject;
        routed.SourceId.Should().Be(Src(nodeId, 0));
        routed.Event.Payload.ButtonIndex.Should().Be(3, "button 4 is still the fourth button of the remote");
        PublishedChannelCounts(sink, nodeId).Should().NotBeEmpty().And.OnlyContain(count => count == 4,
            "a pass that saw two buttons must not publish the remote as having two");
    }

    [Fact]
    public async Task AFoldedRemoteWithOneButtonUnread_KeepsNumberingTheOthersAsBefore()
    {
        var sink = new CapturingDeviceEventSinkWithEvents();
        var harness = MatterStateHarness.CreateWithSink(sink);
        const ulong nodeId = 416UL;
        harness.Adapter.SetClusterForEndpoint(0, Descriptor, """{"0":[{"0":22,"1":1}],"1":[29],"3":[1,2,3,4]}""");
        foreach (var ep in new ushort[] { 1, 2, 3, 4 })
            ConfigureButton(harness, ep);
        await harness.Plugin.EmitDiscoveryForNodeAsync(harness.MakeNode(nodeId), "Remote", CancellationToken.None);

        harness.Adapter.ClearClusters();
        harness.Adapter.SetClusterForEndpoint(0, Descriptor, """{"0":[{"0":22,"1":1}],"1":[29],"3":[1,2,3,4]}""");
        foreach (var ep in new ushort[] { 1, 3, 4 })
            ConfigureButton(harness, ep);
        var stored = await harness.FabricStore().GetNodeAsync(nodeId, CancellationToken.None);
        await harness.Plugin.EmitDiscoveryForNodeAsync(stored!, "Remote", CancellationToken.None);
        sink.Events.Clear();

        var press = new MatterClusterEventReceived(
            CorrelationId: Guid.Empty, NodeId: nodeId, EndpointId: 4, ClusterId: MatterClusterMapper.ClusterSwitch,
            EventId: 0x06, EventNumber: 1, Priority: 1, PayloadJson: """{"0": 1, "1": 1}""",
            Timestamp: DateTimeOffset.UtcNow);
        await MatterPluginTestSeam.DispatchAsync(harness.Plugin,
            AdapterLinkAddresses.MatterClusterEvent("matter", "test"), TestWire.Serialize(press));

        sink.Events.Should().ContainSingle().Which.Event.Payload.ButtonIndex.Should().Be(3,
            "a button that did not answer once is still the remote's second button");
        PublishedChannelCounts(sink, nodeId).Should().NotBeEmpty().And.OnlyContain(count => count == 4,
            "the aggregate published must declare the button that press routes to");
        await harness.IssueRegistry.DidNotReceive().RaiseIssueAsync(
            Arg.Any<IssueReport>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ALightWithButtons_WhoseButtonGoesUnread_KeepsTheAggregatesBatteryAndPlaceOnTheNode()
    {
        var sink = new CapturingDeviceEventSinkWithEvents();
        var harness = MatterStateHarness.CreateWithSink(sink);
        const ulong nodeId = 418UL;
        const string root = """{"0":[{"0":22,"1":1}],"1":[29,47],"3":[1,2,3,4]}""";
        harness.Adapter.SetClusterForEndpoint(0, Descriptor, root);
        harness.Adapter.SetClusterForEndpoint(0, MatterClusterMapper.ClusterPowerSource, """{"12": 150, "14": 0}""");
        ConfigureLight(harness, 1);
        foreach (var ep in new ushort[] { 2, 3, 4 })
            ConfigureButton(harness, ep);
        await harness.Plugin.EmitDiscoveryForNodeAsync(harness.MakeNode(nodeId), "Light switch", CancellationToken.None);

        harness.Adapter.ClearClusters();
        harness.Adapter.SetClusterForEndpoint(0, Descriptor, root);
        harness.Adapter.SetClusterForEndpoint(0, MatterClusterMapper.ClusterPowerSource, """{"12": 150, "14": 0}""");
        ConfigureLight(harness, 1);
        ConfigureButton(harness, 2);
        ConfigureButton(harness, 4);
        var stored = await harness.FabricStore().GetNodeAsync(nodeId, CancellationToken.None);
        await harness.Plugin.EmitDiscoveryForNodeAsync(stored!, "Light switch", CancellationToken.None);
        sink.TypedStates.Clear();

        await harness.DeliverSubscribeEventAsync(nodeId, 0, MatterClusterMapper.ClusterPowerSource, 12, "100");
        sink.TypedStates.Select(s => s.SourceId).Should().Contain(Src(nodeId, 0),
            "the remote's battery still belongs to the aggregate the pass kept");

        await harness.DeliverDecommissionResponseAsync(nodeId, success: true);
        sink.Removed.Should().Contain(Src(nodeId, 0), "the kept aggregate is still the node's device");
    }

    [Fact]
    public async Task ADeviceWhoseDescriptorAnswersButWhoseClustersDoNot_KeepsItsPlaceOnTheNode()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 417UL;
        var devices = Range(2, 6);
        ConfigureBridge(harness, devices);
        await harness.Plugin.EmitDiscoveryForNodeAsync(harness.MakeNode(nodeId), "Bridge", CancellationToken.None);

        harness.Adapter.ClearClusters();
        ConfigureBridge(harness, devices.Where(ep => ep != 4).ToList());
        SetRootPartsList(harness, devices);
        harness.Adapter.SetClusterForEndpoint(4, Descriptor, """{"0":[{"0":266,"1":4}],"1":[3,4,6,29,57,98]}""");
        var stored = await harness.FabricStore().GetNodeAsync(nodeId, CancellationToken.None);
        await harness.Plugin.EmitDiscoveryForNodeAsync(stored!, "Bridge", CancellationToken.None);

        (await EndpointView(harness)).Should().Contain("ep4 — `0x010A` — **device**",
            "the last reading stands; a read that came back empty is not a new verdict");
        await harness.DeliverDecommissionResponseAsync(nodeId, success: true);
        harness.Sink.Removed.Should().Contain(Src(nodeId, 4),
            "an unanswered read says nothing about whether the device is there");
    }

    private static void FallSilentFrom(MatterStateHarness harness, IReadOnlyList<ushort> devices, ushort first)
    {
        harness.Adapter.ClearClusters();
        ConfigureBridge(harness, devices.Where(ep => ep < first).ToList());
        SetRootPartsList(harness, devices);
        ReadsTimeOutOn(harness, ep => ep >= first);
    }

    private static void ReadsTimeOutOn(MatterStateHarness harness, Func<ushort, bool> silent) =>
        harness.Adapter.OnCommand = command =>
        {
            if (command.CommandKind != MatterAdapterSessionFrames.CommandKinds.ClusterRead) return;
            var read = MatterAdapterSessionFrames.ReadPayload(command.PayloadJson, MatterProtocolJson.Default.MatterClusterReadRequest)!;
            if (silent(read.EndpointId)) harness.Time!.Advance(MatterPlugin.ClusterReadAwaitTimeout);
        };

    private static List<int> PublishedChannelCounts(CapturingDeviceEventSinkWithEvents sink, ulong nodeId) =>
        sink.Discovered.OfType<DiscoveredSceneControllerDevice>()
            .Where(d => d.SourceId == Src(nodeId, 0)).Select(d => d.Channels?.Count ?? 0).ToList();

    private static List<ushort> Range(int first, int count) =>
        Enumerable.Range(first, count).Select(i => (ushort)i).ToList();

    private static string Src(ulong nodeId, ushort endpoint) => MatterPlugin.DeviceSourceId(nodeId, endpoint);

    private static string PartsListJson(IEnumerable<ushort> devices) =>
        "[" + string.Join(",", new ushort[] { 1 }.Concat(devices)) + "]";

    private static List<string> DiscoveredSources(MatterStateHarness harness) =>
        harness.Sink.Discovered.Select(d => d.SourceId).Distinct().Order(StringComparer.Ordinal).ToList();

    private static List<string> Sources(ulong nodeId, IEnumerable<ushort> endpoints) =>
        endpoints.Select(ep => Src(nodeId, ep)).Order(StringComparer.Ordinal).ToList();

    private static async Task<string> EndpointView(MatterStateHarness harness) =>
        (await harness.Plugin.BuildViewAsync(MatterEndpointView.ViewId, CancellationToken.None))!.Payload;

    private static void ConfigureBridge(MatterStateHarness harness, IReadOnlyList<ushort> devices)
    {
        SetRootPartsList(harness, devices);
        harness.Adapter.SetClusterForEndpoint(1, Descriptor,
            $$"""{"0":[{"0":14,"1":2}],"1":[29],"3":[{{string.Join(",", devices)}}]}""");
        foreach (var endpoint in devices)
        {
            harness.Adapter.SetClusterForEndpoint(endpoint, Descriptor, """{"0":[{"0":266,"1":4}],"1":[3,4,6,29,57,98]}""");
            harness.Adapter.SetClusterForEndpoint(endpoint, MatterClusterMapper.ClusterOnOff, """{"0":true}""");
            harness.Adapter.SetClusterForEndpoint(endpoint, MatterClusterMapper.ClusterBridgedDeviceBasicInformation,
                $$"""{"5":"Plug {{endpoint}}"}""");
        }
    }

    private static void SetRootPartsList(MatterStateHarness harness, IEnumerable<ushort> devices) =>
        harness.Adapter.SetClusterForEndpoint(0, Descriptor,
            $$"""{"0":[{"0":22,"1":1}],"1":[29,40],"3":{{PartsListJson(devices)}}}""");

    private static void ConfigureButton(MatterStateHarness harness, ushort endpoint)
    {
        harness.Adapter.SetClusterForEndpoint(endpoint, Descriptor, """{"0":[{"0":15,"1":1}],"1":[59,29]}""");
        harness.Adapter.SetClusterForEndpoint(endpoint, MatterClusterMapper.ClusterSwitch, """{"65532": 0}""");
    }

    private static void ConfigureLight(MatterStateHarness harness, ushort endpoint)
    {
        harness.Adapter.SetClusterForEndpoint(endpoint, Descriptor, """{"0":[{"0":256,"1":2}],"1":[6,29]}""");
        harness.Adapter.SetClusterForEndpoint(endpoint, MatterClusterMapper.ClusterOnOff, """{"0":true}""");
    }
}
