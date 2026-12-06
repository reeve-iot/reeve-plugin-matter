using AwesomeAssertions;
using Reeve.Contracts.Devices.Canonical;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterSwitchChannelsTests
{
    private const uint OnOff = MatterClusterMapper.ClusterOnOff;
    private const uint FixedLabel = 0x0040;
    private const uint UserLabel = 0x0041;
    private const uint BridgedInfo = 0x0039;
    private const uint AggregatorType = 14;

    private static string Plug(params uint[] extraClusters) =>
        $$"""{"0":[{"0":266,"1":1}],"1":[6,29{{string.Concat(extraClusters.Select(c => "," + c))}}]}""";

    private static void Node(MatterStateHarness h, IEnumerable<ushort> endpoints, uint rootType = 22)
    {
        var parts = string.Join(",", endpoints);
        h.Adapter.SetClusterForEndpoint(0, MatterClusterMapper.ClusterDescriptor,
            $$"""{"0":[{"0":{{rootType}},"1":1}],"1":[29],"3":[{{parts}}]}""");
    }

    private static void PlugEndpoint(MatterStateHarness h, ushort endpoint, bool on, params uint[] extraClusters)
    {
        h.Adapter.SetClusterForEndpoint(endpoint, MatterClusterMapper.ClusterDescriptor, Plug(extraClusters));
        h.Adapter.SetClusterForEndpoint(endpoint, OnOff, $$"""{"0": {{(on ? "true" : "false")}}}""");
    }

    private static string Source(ulong node, ushort endpoint) => MatterPlugin.DeviceSourceId(node, endpoint);

    private static async Task<StoredNode> Discover(MatterStateHarness h, ulong nodeId)
    {
        var node = h.MakeNode(nodeId);
        await h.Plugin.EmitDiscoveryForNodeAsync(node, "Strip", CancellationToken.None);
        return node;
    }

    private static DiscoveredSwitchDevice OnlySwitch(MatterStateHarness h) =>
        h.Sink.Discovered.Should().ContainSingle().Which.Should().BeOfType<DiscoveredSwitchDevice>().Subject;

    private static SwitchDevice LastState(MatterStateHarness h, string source) =>
        h.Sink.TypedStates.Last(s => s.SourceId == source).State.Should().BeOfType<SwitchDevice>().Subject;

    private static DeviceCommand Toggles(params (int Channel, bool On)[] values) =>
        new(DeviceType.Switch, values.Select(v =>
            DeviceCommandValue.Toggle(CanonicalPropertyKey.Format("switch", v.Channel, "isOn"), v.On)).ToArray());

    [Fact]
    public async Task OnOffEndpointsOfOneNode_AreOneDevice_WithAChannelPerEndpointNumberedByEndpoint()
    {
        var h = MatterStateHarness.Create();
        const ulong nodeId = 601UL;
        Node(h, [2, 5, 9]);
        foreach (ushort ep in new ushort[] { 2, 5, 9 }) PlugEndpoint(h, ep, on: false);

        await Discover(h, nodeId);

        var device = OnlySwitch(h);
        device.SourceId.Should().Be(Source(nodeId, 2), "the device is addressed by its lowest endpoint");
        device.Channels.Select(c => c.Index).Should().Equal(2, 5, 9);
        device.Channels.Select(c => c.SourceId).Should().OnlyHaveUniqueItems().And.NotContainNulls();
        device.Channels.Should().NotBeEmpty().And.OnlyContain(c => c.IsControllable);
    }

    [Fact]
    public async Task ALoneOnOffEndpoint_StaysTheSingleChannelDeviceItWas()
    {
        var h = MatterStateHarness.Create();
        Node(h, [3]);
        PlugEndpoint(h, 3, on: false);

        await Discover(h, 602UL);

        OnlySwitch(h).Channels.Should().ContainSingle().Which.Index.Should().Be(1);
    }

    [Fact]
    public async Task ChannelLabels_ComeFromFixedLabel_AndTheUsersLabelWins()
    {
        var h = MatterStateHarness.Create();
        Node(h, [1, 2, 3]);
        PlugEndpoint(h, 1, on: false, FixedLabel);
        PlugEndpoint(h, 2, on: false, FixedLabel, UserLabel);
        PlugEndpoint(h, 3, on: false);
        h.Adapter.SetClusterForEndpoint(1, FixedLabel, """{"0":[{"0":"name","1":"Kettle"}]}""");
        h.Adapter.SetClusterForEndpoint(2, FixedLabel, """{"0":[{"0":"name","1":"Socket B"}]}""");
        h.Adapter.SetClusterForEndpoint(2, UserLabel, """{"0":[{"0":"label","1":"Toaster"}]}""");

        await Discover(h, 603UL);

        OnlySwitch(h).Channels.ToDictionary(c => c.Index, c => c.Name).Should().Equal(new Dictionary<int, string>
        {
            [1] = "Kettle",
            [2] = "Toaster",
            [3] = MatterStrips.DefaultLabel(3),
        });
    }

    [Fact]
    public async Task TwoEndpointsTheNodeNamesAlike_AreStillTellableApart()
    {
        var h = MatterStateHarness.Create();
        Node(h, [1, 2]);
        foreach (ushort ep in new ushort[] { 1, 2 })
        {
            PlugEndpoint(h, ep, on: false, FixedLabel);
            h.Adapter.SetClusterForEndpoint(ep, FixedLabel, """{"0":[{"0":"name","1":"Outlet"}]}""");
        }

        await Discover(h, 604UL);

        OnlySwitch(h).Channels.Select(c => c.Name).Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public async Task Replacements_NameEachOldDeviceByItsExactSourceIdAndTheChannelItActuallyHad()
    {
        var h = MatterStateHarness.Create();
        const ulong nodeId = 605UL;
        Node(h, [1, 2, 3]);
        foreach (ushort ep in new ushort[] { 1, 2, 3 }) PlugEndpoint(h, ep, on: false);

        await Discover(h, nodeId);

        var before = MatterClusterMapper.Map(Source(nodeId, 2), "old",
            new Dictionary<uint, string> { [OnOff] = """{"0": false}""" }, [266u]);
        var oldChannel = before.Should().BeOfType<DiscoveredSwitchDevice>().Which.Channels.Single().Index;

        var device = OnlySwitch(h);
        device.Replacements.Should().NotBeNull();
        device.Replacements!.Select(r => (r.OldSourceId, r.NewSourceId, r.NewChannelNumber, r.OldChannelNumber))
            .Should().BeEquivalentTo(new[]
            {
                (Source(nodeId, 2), Source(nodeId, 1), 2, (int?)oldChannel),
                (Source(nodeId, 3), Source(nodeId, 1), 3, (int?)oldChannel),
            });
        device.Replacements!.Should().NotBeEmpty().And.OnlyContain(r => r.OldChannelSourceId == null,
            "the old channels carried no id of their own");
    }

    [Fact]
    public async Task ABridge_StaysOneDevicePerEndpoint_WhereverItsAggregatorIs()
    {
        var root = MatterStateHarness.Create();
        Node(root, [1, 2, 3], rootType: AggregatorType);
        foreach (ushort ep in new ushort[] { 1, 2, 3 }) PlugEndpoint(root, ep, on: false);
        await Discover(root, 606UL);
        root.Sink.Discovered.Should().HaveCount(3);

        var child = MatterStateHarness.Create();
        Node(child, [1, 2, 3]);
        child.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterDescriptor, $$"""{"0":[{"0":{{AggregatorType}},"1":1}],"1":[29]}""");
        PlugEndpoint(child, 2, on: false);
        PlugEndpoint(child, 3, on: false);
        await Discover(child, 607UL);
        child.Sink.Discovered.Select(d => d.SourceId).Should().BeEquivalentTo(new[] { Source(607UL, 2), Source(607UL, 3) });

        var bridged = MatterStateHarness.Create();
        Node(bridged, [2, 3]);
        PlugEndpoint(bridged, 2, on: false, BridgedInfo);
        PlugEndpoint(bridged, 3, on: false, BridgedInfo);
        await Discover(bridged, 608UL);
        bridged.Sink.Discovered.Should().HaveCount(2);
    }

    [Fact]
    public async Task LightsOnOneNode_StayOneDevicePerEndpoint()
    {
        var h = MatterStateHarness.Create();
        Node(h, [1, 2]);
        foreach (ushort ep in new ushort[] { 1, 2 })
        {
            h.Adapter.SetClusterForEndpoint(ep, MatterClusterMapper.ClusterDescriptor, """{"0":[{"0":256,"1":2}],"1":[6,29]}""");
            h.Adapter.SetClusterForEndpoint(ep, OnOff, """{"0": false}""");
        }

        await Discover(h, 609UL);

        h.Sink.Discovered.Should().HaveCount(2).And.AllBeOfType<DiscoveredLightDevice>();
    }

    [Fact]
    public async Task AReportForOneEndpoint_ChangesOnlyItsChannel_AndTheStateIsOneDevices()
    {
        var h = MatterStateHarness.Create();
        const ulong nodeId = 610UL;
        Node(h, [1, 2, 3]);
        PlugEndpoint(h, 1, on: true);
        PlugEndpoint(h, 2, on: true);
        PlugEndpoint(h, 3, on: false);
        await Discover(h, nodeId);
        h.Sink.TypedStates.Clear();

        await h.DeliverSubscribeEventAsync(nodeId, 3, OnOff, 0, "true");

        var state = LastState(h, Source(nodeId, 1));
        state.Channels.ToDictionary(c => c.Index, c => c.IsOn).Should().Equal(new Dictionary<int, bool>
        {
            [1] = true, [2] = true, [3] = true,
        });
        h.Sink.TypedStates.Select(s => s.SourceId).Should().NotBeEmpty().And.OnlyContain(id => id == Source(nodeId, 1),
            "an endpoint that is a channel has no state of its own");

        await h.DeliverSubscribeEventAsync(nodeId, 2, OnOff, 0, "false");

        LastState(h, Source(nodeId, 1)).Channels.ToDictionary(c => c.Index, c => c.IsOn).Should().Equal(
            new Dictionary<int, bool> { [1] = true, [2] = false, [3] = true });
    }

    [Fact]
    public async Task AfterARestart_APrimingReportThatArrivesChannelByChannel_NeverPublishesAnUnheardChannelAsOff()
    {
        var first = MatterStateHarness.Create();
        const ulong nodeId = 611UL;
        Node(first, [1, 2, 3]);
        foreach (ushort ep in new ushort[] { 1, 2, 3 }) PlugEndpoint(first, ep, on: true);
        await Discover(first, nodeId);

        var sink = new CapturingDeviceEventSink();
        var restarted = MatterStateHarness.RestartOver(first, sink);

        await restarted.DeliverSubscribeEventAsync(nodeId, 3, OnOff, 0, "true");
        await restarted.DeliverSubscribeEventAsync(nodeId, 1, OnOff, 0, "true");
        sink.TypedStates.Should().BeEmpty("channel 2 has not been heard from, and the host has no way to say so");

        await restarted.DeliverSubscribeEventAsync(nodeId, 2, OnOff, 0, "true");

        sink.TypedStates.Should().ContainSingle().Which.State.Should().BeOfType<SwitchDevice>().Which.Channels
            .Should().NotBeEmpty().And.OnlyContain(c => c.IsOn).And.HaveCount(3);
        sink.TypedStates.Single().SourceId.Should().Be(Source(nodeId, 1));
    }

    [Fact]
    public async Task ACommandToAChannel_ReachesThatEndpoint_AndOnlyThat()
    {
        var h = MatterStateHarness.Create();
        const ulong nodeId = 612UL;
        Node(h, [2, 5, 9]);
        foreach (ushort ep in new ushort[] { 2, 5, 9 }) PlugEndpoint(h, ep, on: false);
        await Discover(h, nodeId);
        h.Adapter.InvokeRequests.Clear();

        await h.Plugin.SendDeviceCommandAsync(Source(nodeId, 2), Toggles((5, true)), CancellationToken.None);

        var invoke = h.Adapter.InvokeRequests.Should().ContainSingle().Subject;
        (invoke.NodeId, invoke.EndpointId, invoke.ClusterId).Should().Be((nodeId, (ushort)5, OnOff));
        h.Adapter.WriteRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task ACommandForSeveralChannels_ReachesEachOfThem()
    {
        var h = MatterStateHarness.Create();
        const ulong nodeId = 613UL;
        Node(h, [2, 5, 9]);
        foreach (ushort ep in new ushort[] { 2, 5, 9 }) PlugEndpoint(h, ep, on: false);
        await Discover(h, nodeId);
        h.Adapter.InvokeRequests.Clear();

        await h.Plugin.SendDeviceCommandAsync(Source(nodeId, 2), Toggles((2, true), (9, false)), CancellationToken.None);

        h.Adapter.InvokeRequests.Select(r => r.EndpointId).Should().Equal((ushort)2, (ushort)9);
        h.Adapter.InvokeRequests[0].CommandId.Should().NotBe(h.Adapter.InvokeRequests[1].CommandId, "one turns on, the other off");
    }

    [Theory]
    [InlineData("switch.channels[7].isOn")]
    [InlineData("switch.channels[05].isOn")]
    [InlineData("switch.channels[5].brightness")]
    [InlineData("switch.isOn")]
    public async Task ACommandForAChannelTheSwitchDoesNotHave_IsRefused_NotAcceptedAndDropped(string key)
    {
        var h = MatterStateHarness.Create();
        const ulong nodeId = 614UL;
        Node(h, [2, 5, 9]);
        foreach (ushort ep in new ushort[] { 2, 5, 9 }) PlugEndpoint(h, ep, on: false);
        await Discover(h, nodeId);
        h.Adapter.InvokeRequests.Clear();

        var act = () => h.Plugin.SendDeviceCommandAsync(Source(nodeId, 2),
            new DeviceCommand(DeviceType.Switch, [DeviceCommandValue.Toggle(key, true)]), CancellationToken.None);

        await act.Should().ThrowAsync<MatterCommandNotTranslatableException>();
        h.Adapter.InvokeRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task ACommandWithOneUnknownChannel_SendsNothingAtAll()
    {
        var h = MatterStateHarness.Create();
        const ulong nodeId = 615UL;
        Node(h, [1, 2]);
        foreach (ushort ep in new ushort[] { 1, 2 }) PlugEndpoint(h, ep, on: false);
        await Discover(h, nodeId);
        h.Adapter.InvokeRequests.Clear();

        var act = () => h.Plugin.SendDeviceCommandAsync(Source(nodeId, 1), Toggles((1, true), (4, true)), CancellationToken.None);

        await act.Should().ThrowAsync<MatterCommandNotTranslatableException>();
        h.Adapter.InvokeRequests.Should().BeEmpty("channel 1 is valid, but a command is all or nothing");
    }

    [Fact]
    public async Task Redescribe_AddsAnEndpointAsAChannel_WithoutRediscoveryOrResubscribeOrLosingState()
    {
        var h = MatterStateHarness.Create();
        const ulong nodeId = 616UL;
        Node(h, [1, 2]);
        PlugEndpoint(h, 1, on: true);
        PlugEndpoint(h, 2, on: true);
        await Discover(h, nodeId);

        Node(h, [1, 2, 3]);
        PlugEndpoint(h, 3, on: false);
        var discovered = h.Sink.Discovered.Count;
        var subscribes = h.Adapter.SubscribeRequests.Count;
        var states = h.Sink.TypedStates.Count;

        var result = await h.Plugin.RedescribeDeviceAsync(Source(nodeId, 1), new RedescribeOptions(), CancellationToken.None);

        var described = result.Should().BeOfType<RedescribeResult.Described>().Subject;
        described.Devices.Should().ContainSingle().Which.Should().BeOfType<DiscoveredSwitchDevice>()
            .Which.Channels.Select(c => c.Index).Should().Equal(1, 2, 3);
        h.Sink.Discovered.Should().HaveCount(discovered, "a re-description hands the descriptor back; the host applies it");
        h.Adapter.SubscribeRequests.Should().HaveCount(subscribes);
        h.Sink.TypedStates.Should().HaveCount(states);

        await h.DeliverSubscribeEventAsync(nodeId, 3, OnOff, 0, "true");
        LastState(h, Source(nodeId, 1)).Channels.ToDictionary(c => c.Index, c => c.IsOn).Should().Equal(
            new Dictionary<int, bool> { [1] = true, [2] = true, [3] = true });
    }

    [Fact]
    public async Task Redescribe_DropsAVanishedEndpointFromTheChannels()
    {
        var h = MatterStateHarness.Create();
        const ulong nodeId = 617UL;
        Node(h, [1, 2, 3]);
        foreach (ushort ep in new ushort[] { 1, 2, 3 }) PlugEndpoint(h, ep, on: false);
        await Discover(h, nodeId);

        Node(h, [1, 3]);
        var result = await h.Plugin.RedescribeDeviceAsync(Source(nodeId, 1), new RedescribeOptions(), CancellationToken.None);

        result.Should().BeOfType<RedescribeResult.Described>().Which.Devices.Single()
            .Should().BeOfType<DiscoveredSwitchDevice>().Which.Channels.Select(c => c.Index).Should().Equal(1, 3);
    }

    [Fact]
    public async Task Redescribe_OfANodeAPeerHolds_IsLeftToThePeer()
    {
        var h = MatterStateHarness.Create();
        Node(h, [1, 2]);
        foreach (ushort ep in new ushort[] { 1, 2 }) PlugEndpoint(h, ep, on: false);
        await Discover(h, 618UL);
        h.Adapter.Ownership = WorkloadSessionOwnership.Remote;

        var result = await h.Plugin.RedescribeDeviceAsync(Source(618UL, 1), new RedescribeOptions(), CancellationToken.None);

        result.Should().BeOfType<RedescribeResult.NotOwner>();
    }

    [Fact]
    public async Task Redescribe_OfANodeThatIsNotKnown_IsUnreachableNotEmpty()
    {
        var h = MatterStateHarness.Create();

        var result = await h.Plugin.RedescribeDeviceAsync(Source(619UL, 1), new RedescribeOptions(), CancellationToken.None);

        result.Should().BeOfType<RedescribeResult.Unreachable>();
    }

    [Fact]
    public async Task AfterAReconnect_TheStripIsRepublishedAsOneDevice_NotSplitBackIntoEndpoints()
    {
        var first = MatterStateHarness.Create();
        const ulong nodeId = 620UL;
        Node(first, [1, 2]);
        foreach (ushort ep in new ushort[] { 1, 2 }) PlugEndpoint(first, ep, on: false);
        await Discover(first, nodeId);

        var sink = new CapturingDeviceEventSink();
        var restarted = MatterStateHarness.RestartOver(first, sink);
        await restarted.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);

        sink.Discovered.Should().ContainSingle().Which.SourceId.Should().Be(Source(nodeId, 1));
        sink.Discovered.Single().Should().BeOfType<DiscoveredSwitchDevice>().Which.Channels.Should().HaveCount(2);
    }

    [Fact]
    public async Task APoll_ReportsTheStripOnce_UnderItsOwnSource()
    {
        var h = MatterStateHarness.Create();
        const ulong nodeId = 621UL;
        Node(h, [1, 2, 3]);
        foreach (ushort ep in new ushort[] { 1, 2, 3 }) PlugEndpoint(h, ep, on: false);
        var node = await Discover(h, nodeId);
        h.Sink.TypedStates.Clear();
        PlugEndpoint(h, 3, on: true);

        await h.Plugin.RefreshNodeStateAsync((await h.Plugin.FabricStore.GetNodeAsync(nodeId))!, CancellationToken.None);

        h.Sink.TypedStates.Should().ContainSingle().Which.SourceId.Should().Be(Source(nodeId, 1));
        LastState(h, Source(nodeId, 1)).Channels.ToDictionary(c => c.Index, c => c.IsOn).Should().Equal(
            new Dictionary<int, bool> { [1] = false, [2] = false, [3] = true });
    }

    private static void Unreadable(MatterStateHarness h, params ushort[] endpoints)
    {
        foreach (var ep in endpoints)
        {
            h.Adapter.RemoveClusterForEndpoint(ep, MatterClusterMapper.ClusterDescriptor);
            h.Adapter.RemoveClusterForEndpoint(ep, OnOff);
        }
    }

    private static async Task<StoredNode?> Stored(MatterStateHarness h, ulong nodeId) =>
        await h.Plugin.FabricStore.GetNodeAsync(nodeId);

    private static async Task<MatterStateHarness> FoldedStrip(ulong nodeId, params ushort[] endpoints)
    {
        var h = MatterStateHarness.Create();
        Node(h, endpoints);
        foreach (var ep in endpoints) PlugEndpoint(h, ep, on: false);
        await Discover(h, nodeId);
        OnlySwitch(h).Channels.Should().HaveCount(endpoints.Length);
        return h;
    }

    [Fact]
    public async Task AWalkThatReadNoneOfTheStripsEndpoints_KeepsTheStrip_StoredAndRouted()
    {
        const ulong nodeId = 630UL;
        var h = await FoldedStrip(nodeId, 1, 2, 3);
        Unreadable(h, 1, 2, 3);
        h.Sink.Discovered.Clear();
        h.Adapter.InvokeRequests.Clear();

        await Discover(h, nodeId);

        h.Sink.Discovered.Should().BeEmpty("a blind walk must not publish a smaller model, or any model");
        (await Stored(h, nodeId))!.FoldedSwitchEndpoints.Should().Equal((ushort)1, (ushort)2, (ushort)3);
        await h.Plugin.SendDeviceCommandAsync(Source(nodeId, 1), Toggles((2, true)), CancellationToken.None);
        h.Adapter.InvokeRequests.Should().ContainSingle().Which.EndpointId.Should().Be((ushort)2);
    }

    [Fact]
    public async Task AWalkThatMissedOneOfTheStripsEndpoints_DoesNotShrinkTheStrip()
    {
        const ulong nodeId = 631UL;
        var h = await FoldedStrip(nodeId, 1, 2, 3);
        Unreadable(h, 3);
        h.Sink.Discovered.Clear();

        await Discover(h, nodeId);

        h.Sink.Discovered.Should().BeEmpty();
        (await Stored(h, nodeId))!.FoldedSwitchEndpoints.Should().Equal((ushort)1, (ushort)2, (ushort)3);
    }

    [Fact]
    public async Task ANodeThatGaveNoPartsList_IsNotRepublishedAsOneChannel_NorRedescribedAsOne()
    {
        const ulong nodeId = 632UL;
        var h = await FoldedStrip(nodeId, 1, 2, 3);
        h.Adapter.RemoveClusterForEndpoint(0, MatterClusterMapper.ClusterDescriptor);
        h.Sink.Discovered.Clear();

        await Discover(h, nodeId);
        var result = await h.Plugin.RedescribeDeviceAsync(Source(nodeId, 1), new RedescribeOptions(), CancellationToken.None);

        h.Sink.Discovered.Should().BeEmpty("the single-endpoint fallback would publish the anchor with one channel");
        result.Should().NotBeOfType<RedescribeResult.Described>();
        (await Stored(h, nodeId))!.FoldedSwitchEndpoints.Should().Equal((ushort)1, (ushort)2, (ushort)3);
    }

    [Fact]
    public async Task ARedescribeFromAPartialWalk_FailsInsteadOfDescribingAShrunkStrip()
    {
        const ulong nodeId = 633UL;
        var h = await FoldedStrip(nodeId, 1, 2, 3);
        Unreadable(h, 2);

        var result = await h.Plugin.RedescribeDeviceAsync(Source(nodeId, 1), new RedescribeOptions(), CancellationToken.None);

        result.Should().NotBeOfType<RedescribeResult.Described>();
    }

    [Fact]
    public async Task TheFirstFold_NeedsEveryEndpointRead_SoAnUnreadAnchorCannotBeSkipped()
    {
        const ulong nodeId = 634UL;
        var h = MatterStateHarness.Create();
        Node(h, [1, 2, 3]);
        foreach (ushort ep in new ushort[] { 1, 2, 3 }) PlugEndpoint(h, ep, on: false);
        Unreadable(h, 1);

        await Discover(h, nodeId);

        h.Sink.Discovered.Select(d => d.SourceId).Should().BeEquivalentTo(new[] { Source(nodeId, 2), Source(nodeId, 3) },
            "folding {{2,3}} under endpoint 2 would put the strip where the complete node does not");
        h.Sink.Discovered.Should().NotBeEmpty().And.OnlyContain(d => d.Replacements == null || d.Replacements.Count == 0);

        PlugEndpoint(h, 1, on: false);
        h.Sink.Discovered.Clear();
        await Discover(h, nodeId);

        var strip = OnlySwitch(h);
        strip.SourceId.Should().Be(Source(nodeId, 1));
        strip.Channels.Select(c => c.Index).Should().Equal(1, 2, 3);
        strip.Replacements!.Select(r => (r.OldSourceId, r.OldChannelNumber)).Should().BeEquivalentTo(new[]
        {
            (Source(nodeId, 2), (int?)1), (Source(nodeId, 3), (int?)1),
        });
    }

    [Fact]
    public async Task ABridgeWhoseDescriptorsWouldNotAnswer_IsNotFoldedIntoOneDevice()
    {
        const ulong nodeId = 635UL;
        var h = MatterStateHarness.Create();
        Node(h, [1, 2, 3]);
        Unreadable(h, 1);
        foreach (ushort ep in new ushort[] { 2, 3 })
            h.Adapter.SetClusterForEndpoint(ep, OnOff, """{"0": false}""");
        var node = h.MakeNode(nodeId) with { DeviceTypeId = 266 };

        await h.Plugin.EmitDiscoveryForNodeAsync(node, "Bridge", CancellationToken.None);

        h.Sink.Discovered.OfType<DiscoveredSwitchDevice>().Should().NotBeEmpty().And.OnlyContain(d => d.Channels.Count == 1);
        h.Sink.Discovered.Should().NotContain(d => d.Replacements != null && d.Replacements.Count > 0);
    }

    [Fact]
    public async Task ACommandToAReplacedMemberSource_IsRefused_NotRoutedByItsOldChannelNumber()
    {
        const ulong nodeId = 636UL;
        var h = await FoldedStrip(nodeId, 1, 2);
        h.Adapter.InvokeRequests.Clear();

        var act = () => h.Plugin.SendDeviceCommandAsync(Source(nodeId, 2), Toggles((1, true)), CancellationToken.None);

        await act.Should().ThrowAsync<MatterCommandNotTranslatableException>();
        h.Adapter.InvokeRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task AStripTheHostRefused_RoutesNothing_SoTheEndpointsDevicesStillReachTheirOwnEndpoint()
    {
        const ulong nodeId = 637UL;
        var h = MatterStateHarness.Create();
        Node(h, [1, 2]);
        foreach (ushort ep in new ushort[] { 1, 2 }) PlugEndpoint(h, ep, on: false);
        h.Sink.RefuseDiscovery = d => d.SourceId == Source(nodeId, 1) ? new InvalidOperationException("refused") : null;
        try { await Discover(h, nodeId); } catch (InvalidOperationException) { }
        h.Adapter.InvokeRequests.Clear();

        await h.Plugin.SendDeviceCommandAsync(Source(nodeId, 2), Toggles((1, true)), CancellationToken.None);

        h.Adapter.InvokeRequests.Should().ContainSingle().Which.EndpointId.Should().Be((ushort)2);
    }

    [Fact]
    public async Task AChannelNumberTheLoneSwitchDoesNotHave_IsRefused_NotWrittenToItsOnlyEndpoint()
    {
        const ulong nodeId = 638UL;
        var h = MatterStateHarness.Create();
        Node(h, [1]);
        PlugEndpoint(h, 1, on: false);
        await Discover(h, nodeId);
        h.Adapter.InvokeRequests.Clear();

        var act = () => h.Plugin.SendDeviceCommandAsync(Source(nodeId, 1), Toggles((2, true)), CancellationToken.None);
        await act.Should().ThrowAsync<MatterCommandNotTranslatableException>();
        h.Adapter.InvokeRequests.Should().BeEmpty();

        await h.Plugin.SendDeviceCommandAsync(Source(nodeId, 1), Toggles((1, true)), CancellationToken.None);
        h.Adapter.InvokeRequests.Should().ContainSingle().Which.EndpointId.Should().Be((ushort)1);
    }

    [Fact]
    public async Task AStripWhoseLowestEndpointIsNotOne_ReplacesOnlyTheEndpointsThatWereDevices()
    {
        const ulong nodeId = 639UL;
        var h = await FoldedStrip(nodeId, 2, 5, 9);

        OnlySwitch(h).Replacements!.Select(r => (r.OldSourceId, r.NewChannelNumber, r.OldChannelNumber))
            .Should().BeEquivalentTo(new[]
            {
                (Source(nodeId, 5), 5, (int?)1), (Source(nodeId, 9), 9, (int?)1),
            }, "the anchor's own source is the new device and is not replaced");
    }

    [Fact]
    public async Task WhenTheAnchorChanges_EachChannelOfTheOldStripMovesChannelForChannel()
    {
        const ulong nodeId = 640UL;
        var h = await FoldedStrip(nodeId, 1, 2, 3);
        Node(h, [2, 3]);
        Unreadable(h, 1);
        h.Sink.Discovered.Clear();

        await Discover(h, nodeId);

        var moved = OnlySwitch(h);
        moved.SourceId.Should().Be(Source(nodeId, 2));
        moved.Replacements!.Where(r => r.OldSourceId == Source(nodeId, 1))
            .Select(r => (r.NewSourceId, r.NewChannelNumber, r.OldChannelNumber)).Should().BeEquivalentTo(new[]
            {
                (Source(nodeId, 2), 2, (int?)2), (Source(nodeId, 2), 3, (int?)3),
            });
    }

    [Fact]
    public async Task WhenTheAnchorEndpointVanishes_ItsDeviceIsLeftToTheReplacement_NotRemoved()
    {
        const ulong nodeId = 641UL;
        var h = await FoldedStrip(nodeId, 1, 2, 3);
        Node(h, [2, 3]);
        Unreadable(h, 1);
        h.Sink.Discovered.Clear();

        await h.Plugin.HandlePartsListChangeAsync(nodeId, "[2,3]", CancellationToken.None);

        h.Sink.Removed.Should().NotContain(Source(nodeId, 1), "the strip that replaces it retires it, references and all");
        OnlySwitch(h).SourceId.Should().Be(Source(nodeId, 2));
    }

    [Fact]
    public async Task AStripNodeWithNoKnownAddress_IsNotWalkedOnReconnect()
    {
        const ulong nodeId = 642UL;
        var h = await FoldedStrip(nodeId, 1, 2);
        await h.Plugin.IngestAdapterDataFrameAsync(MatterAdapterSessionFrames.DataKinds.NodeReachability,
            System.Text.Json.JsonSerializer.Serialize(
                new Reeve.Matter.Protocol.MatterNodeReachabilityEvent(
                    [new Reeve.Matter.Protocol.MatterNodeReachability(nodeId, AddressCount: 0, IsReachable: true, IsResolving: false, TimeOfflineMs: 0)],
                    DateTimeOffset.UtcNow),
                MatterAdapterSessionFrames.PayloadOptions));
        h.Sink.Discovered.Clear();
        h.Adapter.ReadRequests.Clear();

        await h.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);

        h.Adapter.ReadRequests.Should().BeEmpty("a node with nowhere to send to would only time the walk out");
    }

    [Fact]
    public async Task APollOfAStripThatAnswersNothing_ReportsItOfflineOnce()
    {
        const ulong nodeId = 643UL;
        var h = await FoldedStrip(nodeId, 1, 2);
        h.Sink.TypedStates.Clear();
        h.Adapter.ClearClusters();

        await h.Plugin.RefreshNodeStateAsync((await Stored(h, nodeId))!, CancellationToken.None);

        var offline = h.Sink.TypedStates.Should().ContainSingle().Subject;
        offline.SourceId.Should().Be(Source(nodeId, 1));
        offline.State.Online.Should().BeFalse();
    }

    [Fact]
    public async Task ARedescribeThatAddsAChannel_StoresTheFoldItSets()
    {
        const ulong nodeId = 644UL;
        var h = await FoldedStrip(nodeId, 1, 2);
        Node(h, [1, 2, 3]);
        PlugEndpoint(h, 3, on: false);

        var result = await h.Plugin.RedescribeDeviceAsync(Source(nodeId, 1), new RedescribeOptions(), CancellationToken.None);

        result.Should().BeOfType<RedescribeResult.Described>();
        (await Stored(h, nodeId))!.FoldedSwitchEndpoints.Should().Equal((ushort)1, (ushort)2, (ushort)3);
    }

    private const uint PowerMeasurement = MatterClusterMapper.ClusterElectricalPowerMeasurement;

    private static async Task<MatterStateHarness> FoldedMeteredStrip(ulong nodeId)
    {
        var h = MatterStateHarness.Create();
        Node(h, [1, 2, 3]);
        foreach (ushort ep in new ushort[] { 1, 2, 3 })
        {
            PlugEndpoint(h, ep, on: false, PowerMeasurement);
            h.Adapter.SetClusterForEndpoint(ep, PowerMeasurement, """{"8": 1000}""");
        }

        await Discover(h, nodeId);
        OnlySwitch(h).Channels.Should().HaveCount(3);
        return h;
    }

    [Theory]
    [InlineData((ushort)2)]
    [InlineData((ushort)1)]
    public async Task AnEndpointWhoseOnOffReadFailed_IsNoVerdict_SoTheStripIsNeitherShrunkNorReAnchored(ushort silentEndpoint)
    {
        const ulong nodeId = 650UL;
        var h = await FoldedMeteredStrip(nodeId);
        h.Adapter.RemoveClusterForEndpoint(silentEndpoint, OnOff);
        h.Sink.Discovered.Clear();
        h.Sink.Removed.Clear();

        await Discover(h, nodeId);

        h.Sink.Discovered.Should().BeEmpty("the Descriptor answered but the channel was not read, so nothing was decided");
        h.Sink.Removed.Should().BeEmpty();
        (await Stored(h, nodeId))!.FoldedSwitchEndpoints.Should().Equal((ushort)1, (ushort)2, (ushort)3);
        await h.Plugin.SendDeviceCommandAsync(Source(nodeId, 1), Toggles((silentEndpoint, true)), CancellationToken.None);
        h.Adapter.InvokeRequests.Should().ContainSingle().Which.EndpointId.Should().Be(silentEndpoint);
    }

    [Fact]
    public async Task TheFirstFold_WaitsForAnEndpointWhoseOnOffReadFailed()
    {
        const ulong nodeId = 651UL;
        var h = MatterStateHarness.Create();
        Node(h, [1, 2]);
        foreach (ushort ep in new ushort[] { 1, 2 })
        {
            PlugEndpoint(h, ep, on: false, PowerMeasurement);
            h.Adapter.SetClusterForEndpoint(ep, PowerMeasurement, """{"8": 1000}""");
        }

        h.Adapter.RemoveClusterForEndpoint(1, OnOff);

        await Discover(h, nodeId);

        h.Sink.Discovered.OfType<DiscoveredSwitchDevice>().Should().NotContain(d => d.Channels.Count > 1);
        h.Sink.Discovered.Should().NotBeEmpty().And.OnlyContain(d => d.Replacements == null || d.Replacements.Count == 0);
        (await Stored(h, nodeId))!.FoldedSwitchEndpoints.Should().BeNull();
    }

    [Fact]
    public async Task AFoldRedescribeMade_SurvivesARestartAndAPartialWalk_AsTheSameOneStrip()
    {
        const ulong nodeId = 652UL;
        var h = MatterStateHarness.Create();
        Node(h, [1, 2, 3]);
        foreach (ushort ep in new ushort[] { 1, 2, 3 }) PlugEndpoint(h, ep, on: false);
        Unreadable(h, 3);
        await Discover(h, nodeId);
        h.Sink.Discovered.Should().NotBeEmpty().And.OnlyContain(d => ((DiscoveredSwitchDevice)d).Channels.Count == 1, "the first walk was partial");
        PlugEndpoint(h, 3, on: false);

        var result = await h.Plugin.RedescribeDeviceAsync(Source(nodeId, 1), new RedescribeOptions(), CancellationToken.None);
        result.Should().BeOfType<RedescribeResult.Described>().Which.Devices.Single()
            .Should().BeOfType<DiscoveredSwitchDevice>().Which.Channels.Select(c => c.Index).Should().Equal(1, 2, 3);

        var sink = new CapturingDeviceEventSink();
        var restarted = MatterStateHarness.RestartOver(h, sink);
        Unreadable(h, 2);
        await Discover(restarted, nodeId);

        sink.Discovered.Should().BeEmpty("a partial walk keeps the strip the redescribe established");
        (await Stored(restarted, nodeId))!.FoldedSwitchEndpoints.Should().Equal((ushort)1, (ushort)2, (ushort)3);
        await restarted.Plugin.SendDeviceCommandAsync(Source(nodeId, 1), Toggles((3, true)), CancellationToken.None);
        restarted.Adapter.InvokeRequests.Should().ContainSingle().Which.EndpointId.Should().Be((ushort)3);
    }

    [Fact]
    public async Task ARedescribeThatShrinksTheStrip_StoresTheSmallerFold()
    {
        const ulong nodeId = 653UL;
        var h = await FoldedStrip(nodeId, 1, 2);
        h.Adapter.SetClusterForEndpoint(2, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":269,"1":1}],"1":[6,8,29]}""");
        h.Adapter.SetClusterForEndpoint(2, MatterClusterMapper.ClusterLevelControl, """{"0": 10}""");

        await h.Plugin.RedescribeDeviceAsync(Source(nodeId, 1), new RedescribeOptions(), CancellationToken.None);

        (await Stored(h, nodeId))!.FoldedSwitchEndpoints.Should().Equal((ushort)1);
    }

    [Fact]
    public async Task AStaleNodeRecord_DoesNotBringBackAStripACompleteWalkDissolved()
    {
        const ulong nodeId = 658UL;
        var h = await FoldedStrip(nodeId, 1, 2);
        var stale = (await Stored(h, nodeId))!;
        foreach (ushort ep in new ushort[] { 1, 2 })
        {
            h.Adapter.SetClusterForEndpoint(ep, MatterClusterMapper.ClusterDescriptor, """{"0":[{"0":269,"1":1}],"1":[6,8,29]}""");
            h.Adapter.SetClusterForEndpoint(ep, MatterClusterMapper.ClusterLevelControl, """{"0": 10}""");
        }

        await Discover(h, nodeId);
        (await Stored(h, nodeId))!.FoldedSwitchEndpoints.Should().BeNull();

        await h.Plugin.RefreshNodeStateAsync(stale, CancellationToken.None);
        h.Adapter.InvokeRequests.Clear();
        await h.Plugin.SendDeviceCommandAsync(Source(nodeId, 2), Toggles((1, true)), CancellationToken.None);

        h.Adapter.InvokeRequests.Should().ContainSingle().Which.EndpointId.Should().Be((ushort)2);
    }

    [Fact]
    public async Task AStripTheNodeGenuinelyShrinks_IsAcceptedByTheNextCompleteWalk()
    {
        const ulong nodeId = 657UL;
        var h = await FoldedStrip(nodeId, 1, 2, 3);
        Node(h, [1, 3]);
        Unreadable(h, 2);
        h.Sink.Discovered.Clear();

        await Discover(h, nodeId);

        OnlySwitch(h).Channels.Select(c => c.Index).Should().Equal(1, 3);
        (await Stored(h, nodeId))!.FoldedSwitchEndpoints.Should().Equal((ushort)1, (ushort)3);
    }

    [Fact]
    public async Task AWalkThatLosesOnlyTheAnchor_DoesNotRemoveTheStripsDevice()
    {
        const ulong nodeId = 654UL;
        var h = await FoldedStrip(nodeId, 1, 2, 3);
        Node(h, [2, 3]);
        Unreadable(h, 3);
        h.Sink.Removed.Clear();

        await Discover(h, nodeId);

        h.Sink.Removed.Should().NotContain(Source(nodeId, 1), "the partial walk keeps the strip, and the strip is that device");
        (await Stored(h, nodeId))!.FoldedSwitchEndpoints.Should().Equal((ushort)1, (ushort)2, (ushort)3);
    }

    [Fact]
    public async Task AChannelTheNodeNoLongerLists_DoesNotHoldTheStripsStateBack_OnAPartialWalk()
    {
        const ulong nodeId = 655UL;
        var h = await FoldedStrip(nodeId, 1, 2, 3);
        Node(h, [1, 3]);
        Unreadable(h, 3);
        h.Sink.Discovered.Clear();
        h.Sink.TypedStates.Clear();

        await h.Plugin.HandlePartsListChangeAsync(nodeId, "[1,3]", CancellationToken.None);
        await h.DeliverSubscribeEventAsync(nodeId, 1, OnOff, 0, "true");

        h.Sink.Discovered.Should().BeEmpty();
        (await Stored(h, nodeId))!.FoldedSwitchEndpoints.Should().Equal((ushort)1, (ushort)3);
        LastState(h, Source(nodeId, 1)).Channels.Select(c => c.Index).Should().Equal(1, 3);
    }

    [Fact]
    public async Task AStoreThatCannotAnswer_HoldsTheSwitchesReports_NotEveryDevicesOnTheNode()
    {
        const ulong nodeId = 656UL;
        var h = MatterStateHarness.Create();
        Node(h, [1, 2]);
        PlugEndpoint(h, 1, on: false);
        h.Adapter.SetClusterForEndpoint(2, MatterClusterMapper.ClusterDescriptor, """{"0":[{"0":257,"1":1}],"1":[6,8,29]}""");
        h.Adapter.SetClusterForEndpoint(2, OnOff, """{"0": false}""");
        h.Adapter.SetClusterForEndpoint(2, MatterClusterMapper.ClusterLevelControl, """{"0": 10}""");
        await Discover(h, nodeId);

        var sink = new CapturingDeviceEventSink();
        var restarted = MatterStateHarness.RestartOver(h, sink);
        ((FakeObjectStorage)h.Storage).FailReads = true;

        await restarted.DeliverSubscribeEventAsync(nodeId, 2, OnOff, 0, "true");
        await restarted.DeliverSubscribeEventAsync(nodeId, 2, MatterClusterMapper.ClusterLevelControl, 0, "20");
        await restarted.DeliverSubscribeEventAsync(nodeId, 1, OnOff, 0, "true");

        sink.TypedStates.Should().Contain(s => s.SourceId == Source(nodeId, 2), "a light is never a strip's channel");
        sink.TypedStates.Should().NotContain(s => s.SourceId == Source(nodeId, 1),
            "whether the plug is a strip's anchor is not known, and sending it as one channel would shrink the strip");
    }

    [Fact]
    public async Task ARedescribeWithNoAdapterSessionHere_IsLeftToAPeer_NotAnsweredUnreachable()
    {
        var h = MatterStateHarness.CreateWithoutSession();

        var result = await h.Plugin.RedescribeDeviceAsync(Source(645UL, 1), new RedescribeOptions(), CancellationToken.None);

        result.Should().BeOfType<RedescribeResult.NotOwner>();
    }
}
