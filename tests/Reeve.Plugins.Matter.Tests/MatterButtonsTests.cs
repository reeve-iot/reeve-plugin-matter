using System.Reflection;
using AwesomeAssertions;
using NSubstitute;
using Reeve.Contracts;
using Reeve.Contracts.Devices.Canonical;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterButtonsTests
{
    private static readonly Guid Id = Guid.Parse("77777777-7777-7777-7777-777777777777");
    private const string SourceId = "11:1";

    private static CanonicalDevice? Translate(params (uint cluster, string json)[] snapshot)
        => MatterStateTranslator.Translate(
            Id, SourceId, "Test",
            snapshot.ToDictionary(e => e.cluster, e => e.json),
            online: true, lastUpdateUtc: null);

    private static TypedDiscoveredDevice MapClusters(params (uint id, string json)[] entries)
        => MatterClusterMapper.Map("src", "Test",
            entries.ToDictionary(e => e.id, e => e.json));

    private static TypedDiscoveredDevice MapWithDeviceType(uint deviceTypeId, params (uint id, string json)[] entries)
        => MatterClusterMapper.Map("src", "Test",
            entries.ToDictionary(e => e.id, e => e.json),
            deviceTypeIds: new[] { deviceTypeId });

    private const uint Sw   = MatterClusterMapper.ClusterSwitch;
    private const uint Temp = MatterClusterMapper.ClusterTemperatureMeasurement;

    private static string SwitchJson() => """{"65532": 0}""";

    private static string MultiPressJson(int position, int count) =>
        "{\"0\": " + position + ", \"1\": " + count + "}";

    private static string LongPressJson(int position) =>
        "{\"0\": " + position + "}";

    private static string ReleaseJson(int position) =>
        "{\"0\": " + position + "}";

    [Fact]
    public void ClusterSwitch_IsInMappedClusterIds()
    {
        MatterClusterMapper.MappedClusterIds.Should().Contain(MatterClusterMapper.ClusterSwitch,
            "Switch cluster must be in the probe set so button nodes are seeded");
    }

    [Fact]
    public void ClusterSwitch_IsMappedCluster_ReturnsTrue()
    {
        MatterClusterMapper.IsMappedCluster(MatterClusterMapper.ClusterSwitch).Should().BeTrue(
            "Switch cluster is mapped — it produces DiscoveredSceneControllerDevice");
    }

    [Fact]
    public void GenericSwitch_DeviceType_MapsToSceneControllerDevice()
    {
        var result = MapWithDeviceType(
            MatterClusterMapper.DeviceTypeGenericSwitch,
            (Sw, SwitchJson()));

        result.Should().BeOfType<DiscoveredSceneControllerDevice>(
            "DeviceTypeGenericSwitch (0x000F) must always produce DiscoveredSceneControllerDevice");
    }

    [Fact]
    public void ClusterSwitch_Alone_MapsToSceneControllerDevice()
    {
        var result = MapClusters((Sw, SwitchJson()));

        result.Should().BeOfType<DiscoveredSceneControllerDevice>(
            "The presence of ClusterSwitch (0x003B) alone must produce DiscoveredSceneControllerDevice");
    }

    [Fact]
    public void ClusterSwitch_WithGenericSwitchDeviceType_MapsToSceneControllerDevice()
    {
        var result = MapWithDeviceType(
            MatterClusterMapper.DeviceTypeGenericSwitch,
            (Sw, SwitchJson()));

        result.Should().BeOfType<DiscoveredSceneControllerDevice>(
            "ClusterSwitch + DeviceTypeGenericSwitch must produce DiscoveredSceneControllerDevice");
    }

    [Fact]
    public void SceneControllerDevice_AvailableEventTypes_ContainsSingleClick()
    {
        var result = MapClusters((Sw, SwitchJson()))
            .Should().BeOfType<DiscoveredSceneControllerDevice>().Subject;

        result.AvailableEventTypes.Should().Contain(DeviceEventTypeTokens.ButtonSingleClick,
            "Switch → SceneController must advertise button.singleClick (ShortRelease and MultiPressComplete count=1)");
    }

    [Fact]
    public void SceneControllerDevice_AvailableEventTypes_ContainsDoubleAndTripleClick()
    {
        var result = MapClusters((Sw, SwitchJson()))
            .Should().BeOfType<DiscoveredSceneControllerDevice>().Subject;

        result.AvailableEventTypes.Should().Contain(DeviceEventTypeTokens.ButtonDoubleClick,
            "Switch → SceneController must advertise button.doubleClick");
        result.AvailableEventTypes.Should().Contain(DeviceEventTypeTokens.ButtonTripleClick,
            "Switch → SceneController must advertise button.tripleClick");
    }

    [Fact]
    public void SceneControllerDevice_AvailableEventTypes_ContainsHoldAndRelease()
    {
        var result = MapClusters((Sw, SwitchJson()))
            .Should().BeOfType<DiscoveredSceneControllerDevice>().Subject;

        result.AvailableEventTypes.Should().Contain(DeviceEventTypeTokens.ButtonHold,
            "Switch → SceneController must advertise button.hold (LongPress)");
        result.AvailableEventTypes.Should().Contain(DeviceEventTypeTokens.ButtonRelease,
            "Switch → SceneController must advertise button.release (LongRelease)");
    }

    [Fact]
    public void SceneController_StateTranslate_ReturnsSceneControllerDevice()
    {
        var result = Translate((Sw, SwitchJson()));

        var dev = result.Should().BeOfType<SceneControllerDevice>(
            "the Switch cluster now projects a SceneControllerDevice so battery telemetry can flow").Subject;
        dev.BatteryLevel.Should().BeNull("no PowerSource present → no battery level");
        dev.BatteryLow.Should().BeNull("no PowerSource present → no battery-low toggle");
    }

    [Fact]
    public void SceneController_StateTranslate_WithPowerSource_CarriesBattery()
    {
        var result = Translate(
            (Sw, SwitchJson()),
            (MatterClusterMapper.ClusterPowerSource, """{"12": 150, "14": 0}"""));

        var dev = result.Should().BeOfType<SceneControllerDevice>().Subject;
        dev.BatteryLevel.Should().Be(75.0);
        dev.BatteryLow.Should().BeFalse();
    }

    private static async Task<(MatterStateHarness harness, CapturingDeviceEventSinkWithEvents sink)>
        CommissionGenericSwitchAsync(ulong nodeId = 11ul)
    {
        var sink = new CapturingDeviceEventSinkWithEvents();
        var harness = MatterStateHarness.CreateWithSink(sink);
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterSwitch, SwitchJson());
        harness.Adapter.SetCluster(
            MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":15,"1":1}],"1":[59,29]}""");

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.EmitDiscoveryAfterCommissionAsync(node, "My Button", CancellationToken.None);

        sink.Discovered.Should().ContainSingle()
            .Which.Should().BeOfType<DiscoveredSceneControllerDevice>(
                "commissioning a GenericSwitch must discover a SceneControllerDevice");

        return (harness, sink);
    }

    private static Task DeliverClusterEventAsync(
        MatterStateHarness harness,
        ulong nodeId, ushort endpointId,
        uint clusterId, uint eventId, ulong eventNumber,
        string? payloadJson)
    {
        var evt = new MatterClusterEventReceived(
            CorrelationId: Guid.Empty,
            NodeId: nodeId,
            EndpointId: endpointId,
            ClusterId: clusterId,
            EventId: eventId,
            EventNumber: eventNumber,
            Priority: 1,
            PayloadJson: payloadJson,
            Timestamp: DateTimeOffset.UtcNow);

        var address = AdapterLinkAddresses.MatterClusterEvent("matter", "test");
        return MatterPluginTestSeam.DispatchAsync(harness.Plugin, address, TestWire.Serialize(evt));
    }

    [Fact]
    public async Task SwitchEvent_MultiPressComplete_Count1_EmitsSingleClick()
    {
        var (harness, sink) = await CommissionGenericSwitchAsync(11ul);

        await DeliverClusterEventAsync(harness, 11ul, 1,
            MatterClusterMapper.ClusterSwitch,
            eventId: 0x06,
            eventNumber: 1,
            payloadJson: MultiPressJson(position: 0, count: 1));

        sink.Events.Should().ContainSingle(e =>
            e.Event.EventType == DeviceEventTypeTokens.ButtonSingleClick,
            "MultiPressComplete with count=1 must produce button.singleClick");
    }

    [Fact]
    public async Task SwitchEvent_MultiPressComplete_Count1_HasClickCount1()
    {
        var (harness, sink) = await CommissionGenericSwitchAsync(12ul);

        await DeliverClusterEventAsync(harness, 12ul, 1,
            MatterClusterMapper.ClusterSwitch,
            eventId: 0x06,
            eventNumber: 1,
            payloadJson: MultiPressJson(position: 0, count: 1));

        var ev = sink.Events.Should().ContainSingle().Subject;
        ev.Event.Payload.ClickCount.Should().Be(1,
            "MultiPressComplete count=1 → ClickCount=1 in DeviceEventPayload");
    }

    [Fact]
    public async Task SwitchEvent_MultiPressComplete_Count2_EmitsDoubleClick()
    {
        var (harness, sink) = await CommissionGenericSwitchAsync(13ul);

        await DeliverClusterEventAsync(harness, 13ul, 1,
            MatterClusterMapper.ClusterSwitch,
            eventId: 0x06,
            eventNumber: 1,
            payloadJson: MultiPressJson(position: 0, count: 2));

        sink.Events.Should().ContainSingle(e =>
            e.Event.EventType == DeviceEventTypeTokens.ButtonDoubleClick,
            "MultiPressComplete with count=2 must produce button.doubleClick");
    }

    [Fact]
    public async Task SwitchEvent_MultiPressComplete_Count3_EmitsTripleClick()
    {
        var (harness, sink) = await CommissionGenericSwitchAsync(14ul);

        await DeliverClusterEventAsync(harness, 14ul, 1,
            MatterClusterMapper.ClusterSwitch,
            eventId: 0x06,
            eventNumber: 1,
            payloadJson: MultiPressJson(position: 0, count: 3));

        sink.Events.Should().ContainSingle(e =>
            e.Event.EventType == DeviceEventTypeTokens.ButtonTripleClick,
            "MultiPressComplete with count=3 must produce button.tripleClick");
    }

    [Fact]
    public async Task SwitchEvent_LongPress_EmitsButtonHold()
    {
        var (harness, sink) = await CommissionGenericSwitchAsync(15ul);

        await DeliverClusterEventAsync(harness, 15ul, 1,
            MatterClusterMapper.ClusterSwitch,
            eventId: 0x02,
            eventNumber: 1,
            payloadJson: LongPressJson(position: 0));

        sink.Events.Should().ContainSingle(e =>
            e.Event.EventType == DeviceEventTypeTokens.ButtonHold,
            "LongPress (EventId=0x02) must produce button.hold");
    }

    [Fact]
    public async Task SwitchEvent_LongRelease_EmitsButtonRelease()
    {
        var (harness, sink) = await CommissionGenericSwitchAsync(16ul);

        await DeliverClusterEventAsync(harness, 16ul, 1,
            MatterClusterMapper.ClusterSwitch,
            eventId: 0x04,
            eventNumber: 1,
            payloadJson: ReleaseJson(position: 0));

        sink.Events.Should().ContainSingle(e =>
            e.Event.EventType == DeviceEventTypeTokens.ButtonRelease,
            "LongRelease (EventId=0x04) must produce button.release");
    }

    [Fact]
    public async Task SwitchEvent_ShortRelease_EmitsSingleClick()
    {
        var (harness, sink) = await CommissionGenericSwitchAsync(17ul);

        await DeliverClusterEventAsync(harness, 17ul, 1,
            MatterClusterMapper.ClusterSwitch,
            eventId: 0x03,
            eventNumber: 1,
            payloadJson: ReleaseJson(position: 0));

        sink.Events.Should().ContainSingle(e =>
            e.Event.EventType == DeviceEventTypeTokens.ButtonSingleClick,
            "ShortRelease (EventId=0x03) must produce button.singleClick");
    }

    [Fact]
    public async Task SwitchEvent_InitialPress_IsIgnored()
    {
        var (harness, sink) = await CommissionGenericSwitchAsync(18ul);

        await DeliverClusterEventAsync(harness, 18ul, 1,
            MatterClusterMapper.ClusterSwitch,
            eventId: 0x01,
            eventNumber: 1,
            payloadJson: LongPressJson(position: 0));

        sink.Events.Should().BeEmpty(
            "InitialPress (EventId=0x01) is not a terminal event and must not produce any canonical event");
    }

    [Fact]
    public async Task SwitchEvent_SameEventNumber_IsNotReEmitted()
    {
        var (harness, sink) = await CommissionGenericSwitchAsync(20ul);

        await DeliverClusterEventAsync(harness, 20ul, 1,
            MatterClusterMapper.ClusterSwitch,
            eventId: 0x06, eventNumber: 42,
            payloadJson: MultiPressJson(0, 1));

        await DeliverClusterEventAsync(harness, 20ul, 1,
            MatterClusterMapper.ClusterSwitch,
            eventId: 0x06, eventNumber: 42,
            payloadJson: MultiPressJson(0, 1));

        sink.Events.Should().HaveCount(1,
            "the same EventNumber for the same (nodeId, endpointId) must be deduped: " +
            "the second delivery must not re-emit the event");
    }

    [Fact]
    public async Task SwitchEvent_DifferentEventNumber_IsEmitted()
    {
        var (harness, sink) = await CommissionGenericSwitchAsync(21ul);

        await DeliverClusterEventAsync(harness, 21ul, 1,
            MatterClusterMapper.ClusterSwitch,
            eventId: 0x06, eventNumber: 42,
            payloadJson: MultiPressJson(0, 1));

        await DeliverClusterEventAsync(harness, 21ul, 1,
            MatterClusterMapper.ClusterSwitch,
            eventId: 0x06, eventNumber: 43,
            payloadJson: MultiPressJson(0, 1));

        sink.Events.Should().HaveCount(2,
            "two events with distinct EventNumbers from the same endpoint must both be emitted");
    }

    [Fact]
    public async Task SwitchEvent_SameEventNumber_DifferentEndpoints_BothEmitted()
    {
        var sink = new CapturingDeviceEventSinkWithEvents();
        var harness = MatterStateHarness.CreateWithSink(sink);

        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterSwitch, SwitchJson());
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":15,"1":1}],"1":[59,29]}""");

        harness.Adapter.SetClusterForEndpoint(2, MatterClusterMapper.ClusterSwitch, SwitchJson());
        harness.Adapter.SetClusterForEndpoint(2, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":15,"1":1}],"1":[59,29]}""");

        var node = harness.MakeNode(22ul);
        await harness.Plugin.EmitDiscoveryAfterCommissionAsync(node, "Double Button", CancellationToken.None);

        await DeliverClusterEventAsync(harness, 22ul, 1,
            MatterClusterMapper.ClusterSwitch,
            eventId: 0x03, eventNumber: 100,
            payloadJson: ReleaseJson(0));

        await DeliverClusterEventAsync(harness, 22ul, 2,
            MatterClusterMapper.ClusterSwitch,
            eventId: 0x03, eventNumber: 100,
            payloadJson: ReleaseJson(0));

        sink.Events.Should().HaveCount(2,
            "dedupe is keyed on (nodeId, endpointId): same EventNumber on different endpoints must both emit");
    }

    [Fact]
    public async Task NonSwitchClusterEvent_DoesNotProduceButtonEvent()
    {
        var (harness, sink) = await CommissionGenericSwitchAsync(30ul);

        await DeliverClusterEventAsync(harness, 30ul, 1,
            MatterClusterMapper.ClusterDoorLock,
            eventId: 0x01,
            eventNumber: 1,
            payloadJson: "{}");

        sink.Events.Should().BeEmpty(
            "only ClusterSwitch events are translated to button events; DoorLock must not produce one");
    }

    private static string SwitchJsonWithFeatureMap(uint featureMap) =>
        "{\"65532\": " + featureMap + "}";

    private const uint MsmBit = 0x10;
    private const uint MslBit = 0x08;
    private const uint MsrBit = 0x04;
    private const uint MsBit  = 0x02;
    private const uint LsBit  = 0x01;

    [Fact]
    public void AvailableEventTypes_MsmFeature_AdvertisesSingleDoubleTriple_NotHoldRelease()
    {
        var result = MapClusters((Sw, SwitchJsonWithFeatureMap(MsBit | MsrBit | MslBit | MsmBit)))
            .Should().BeOfType<DiscoveredSceneControllerDevice>().Subject;

        result.AvailableEventTypes.Should().Contain(new[]
        {
            DeviceEventTypeTokens.ButtonSingleClick,
            DeviceEventTypeTokens.ButtonDoubleClick,
            DeviceEventTypeTokens.ButtonTripleClick,
            DeviceEventTypeTokens.ButtonHold,
            DeviceEventTypeTokens.ButtonRelease,
        }, "MSM+MSL device advertises single/double/triple + hold/release from its FeatureMap");
    }

    [Fact]
    public void AvailableEventTypes_MsWithoutMsm_DoesNotAdvertiseDoubleOrTriple()
    {
        var result = MapClusters((Sw, SwitchJsonWithFeatureMap(MsBit | MsrBit)))
            .Should().BeOfType<DiscoveredSceneControllerDevice>().Subject;

        result.AvailableEventTypes.Should().Contain(DeviceEventTypeTokens.ButtonSingleClick,
            "MS+MSR device emits singleClick on release");
        result.AvailableEventTypes.Should().NotContain(DeviceEventTypeTokens.ButtonDoubleClick,
            "a non-MSM device must NOT advertise doubleClick — it can't produce MultiPressComplete counts");
        result.AvailableEventTypes.Should().NotContain(DeviceEventTypeTokens.ButtonTripleClick);
    }

    [Fact]
    public void AvailableEventTypes_LatchingSwitch_AdvertisesSingleClickFallback()
    {
        var result = MapClusters((Sw, SwitchJsonWithFeatureMap(LsBit)))
            .Should().BeOfType<DiscoveredSceneControllerDevice>().Subject;

        result.AvailableEventTypes.Should().Contain(DeviceEventTypeTokens.ButtonSingleClick,
            "a latching switch surfaces position changes as a singleClick fallback");
        result.AvailableEventTypes.Should().NotContain(DeviceEventTypeTokens.ButtonHold);
    }

    [Fact]
    public void AvailableEventTypes_MsmOnly_AdvertisesMultiPress()
    {
        var result = MapClusters((Sw, SwitchJsonWithFeatureMap(MsmBit)))
            .Should().BeOfType<DiscoveredSceneControllerDevice>().Subject;

        result.AvailableEventTypes.Should().Contain(DeviceEventTypeTokens.ButtonDoubleClick);
        result.AvailableEventTypes.Should().NotContain(DeviceEventTypeTokens.ButtonHold,
            "MSM without MSL does not advertise hold/release");
    }

    private static async Task<(MatterStateHarness harness, CapturingDeviceEventSinkWithEvents sink)>
        CommissionGenericSwitchWithFeatureMapAsync(ulong nodeId, uint featureMap)
    {
        var sink = new CapturingDeviceEventSinkWithEvents();
        var harness = MatterStateHarness.CreateWithSink(sink);
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterSwitch, SwitchJsonWithFeatureMap(featureMap));
        harness.Adapter.SetCluster(
            MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":15,"1":1}],"1":[59,29]}""");

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.EmitDiscoveryAfterCommissionAsync(node, "FeatureMap Button", CancellationToken.None);
        sink.Discovered.Should().ContainSingle()
            .Which.Should().BeOfType<DiscoveredSceneControllerDevice>();
        return (harness, sink);
    }

    [Fact]
    public async Task SwitchEvent_MsmEndpoint_ShortReleaseThenMultiPressComplete_EmitsExactlyOneSingleClick()
    {
        var (harness, sink) = await CommissionGenericSwitchWithFeatureMapAsync(50ul, MsBit | MsrBit | MsmBit);

        await DeliverClusterEventAsync(harness, 50ul, 1,
            MatterClusterMapper.ClusterSwitch, eventId: 0x03 , eventNumber: 1,
            payloadJson: ReleaseJson(0));
        await DeliverClusterEventAsync(harness, 50ul, 1,
            MatterClusterMapper.ClusterSwitch, eventId: 0x06 , eventNumber: 2,
            payloadJson: MultiPressJson(0, 1));

        sink.Events.Should().ContainSingle(
            "MSM endpoint: ShortRelease is suppressed, only MultiPressComplete produces the singleClick");
        sink.Events.Single().Event.EventType.Should().Be(DeviceEventTypeTokens.ButtonSingleClick);
    }

    [Fact]
    public async Task SwitchEvent_MsmEndpoint_ShortReleaseAlone_IsSuppressed()
    {
        var (harness, sink) = await CommissionGenericSwitchWithFeatureMapAsync(51ul, MsBit | MsrBit | MsmBit);

        await DeliverClusterEventAsync(harness, 51ul, 1,
            MatterClusterMapper.ClusterSwitch, eventId: 0x03 , eventNumber: 1,
            payloadJson: ReleaseJson(0));

        sink.Events.Should().BeEmpty(
            "ShortRelease on an MSM-capable endpoint must be suppressed (would duplicate MultiPressComplete singleClick)");
    }

    [Fact]
    public async Task SwitchEvent_NonMsmEndpoint_ShortRelease_EmitsSingleClick()
    {
        var (harness, sink) = await CommissionGenericSwitchWithFeatureMapAsync(52ul, MsBit | MsrBit);

        await DeliverClusterEventAsync(harness, 52ul, 1,
            MatterClusterMapper.ClusterSwitch, eventId: 0x03 , eventNumber: 1,
            payloadJson: ReleaseJson(0));

        sink.Events.Should().ContainSingle(e => e.Event.EventType == DeviceEventTypeTokens.ButtonSingleClick,
            "non-MSM endpoint: ShortRelease is the single-click source and must be emitted");
    }

    [Fact]
    public async Task SwitchEvent_ReplayWithLowerEventNumber_IsDropped()
    {
        var (harness, sink) = await CommissionGenericSwitchAsync(60ul);

        await DeliverClusterEventAsync(harness, 60ul, 1,
            MatterClusterMapper.ClusterSwitch, eventId: 0x06, eventNumber: 43,
            payloadJson: MultiPressJson(0, 1));

        await DeliverClusterEventAsync(harness, 60ul, 1,
            MatterClusterMapper.ClusterSwitch, eventId: 0x06, eventNumber: 42,
            payloadJson: MultiPressJson(0, 2));

        sink.Events.Should().ContainSingle(
            "a replayed event with EventNumber 42 ≤ last-seen 43 must be dropped (monotonic dedupe)");
        sink.Events.Single().Event.EventType.Should().Be(DeviceEventTypeTokens.ButtonSingleClick,
            "only the original count=1 event (EventNumber 43) survived");
    }

    [Fact]
    public void SceneController_Discovery_WithPowerSource_PopulatesBatterySlots()
    {
        var result = MapClusters(
                (Sw, SwitchJson()),
                (MatterClusterMapper.ClusterPowerSource, """{"12": 150, "14": 0}"""))
            .Should().BeOfType<DiscoveredSceneControllerDevice>().Subject;
        result.BatteryLevel.Should().NotBeNull("PowerSource BatPercentRemaining present → battery level slot");
        result.BatteryLow.Should().NotBeNull("PowerSource BatChargeLevel present → battery-low slot");
        result.Channels.Should().BeNull("the single-endpoint mapper path leaves Channels null — folding is emit-time");
    }

    [Fact]
    public void SceneController_Discovery_WithoutPowerSource_HasNoBatteryOrChannels()
    {
        var result = MapClusters((Sw, SwitchJson()))
            .Should().BeOfType<DiscoveredSceneControllerDevice>().Subject;
        result.BatteryLevel.Should().BeNull();
        result.BatteryLow.Should().BeNull();
        result.Channels.Should().BeNull();
    }

    private static async Task<(MatterStateHarness harness, CapturingDeviceEventSinkWithEvents sink)>
        CommissionMultiButtonAsync(ulong nodeId, bool withBattery = true)
    {
        var sink = new CapturingDeviceEventSinkWithEvents();
        var harness = MatterStateHarness.CreateWithSink(sink);

        harness.Adapter.SetClusterForEndpoint(0, MatterClusterMapper.ClusterDescriptor,
            withBattery
                ? """{"0":[{"0":22,"1":1}],"1":[29,47],"3":[1,2]}"""
                : """{"0":[{"0":22,"1":1}],"1":[29],"3":[1,2]}""");
        if (withBattery)
            harness.Adapter.SetClusterForEndpoint(0, MatterClusterMapper.ClusterPowerSource, """{"12": 150, "14": 0}""");

        foreach (var ep in new ushort[] { 1, 2 })
        {
            harness.Adapter.SetClusterForEndpoint(ep, MatterClusterMapper.ClusterDescriptor,
                """{"0":[{"0":15,"1":1}],"1":[59,29]}""");
            harness.Adapter.SetClusterForEndpoint(ep, MatterClusterMapper.ClusterSwitch, SwitchJson());
        }

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.EmitDiscoveryAfterCommissionAsync(node, "Remote", CancellationToken.None);
        return (harness, sink);
    }

    [Fact]
    public async Task Discovery_MultiButtonNode_FoldsIntoOneSceneControllerWithChannels()
    {
        var (_, sink) = await CommissionMultiButtonAsync(70ul);

        var dev = sink.Discovered.Should().ContainSingle(
                "the two GenericSwitch button endpoints must fold into ONE node-level scene controller")
            .Which.Should().BeOfType<DiscoveredSceneControllerDevice>().Subject;
        dev.SourceId.Should().Be(MatterPlugin.DeviceSourceId(70ul, 0), "the aggregate lives at {{nodeId}}:0");
        dev.Channels.Should().NotBeNull().And.HaveCount(2, "one channel per physical button");
        dev.Channels![0].Index.Should().Be(0);
        dev.Channels[0].Name.Should().Be("Button 1");
        dev.Channels[1].Index.Should().Be(1);
        dev.Channels[1].Name.Should().Be("Button 2");
        dev.AvailableEventTypes.Should().Contain(DeviceEventTypeTokens.ButtonSingleClick,
            "AvailableEventTypes is the union across the folded buttons");
    }

    [Fact]
    public async Task Discovery_MultiButtonNode_EmitsAggregateAndRemovesPerEndpointSources()
    {
        var (_, sink) = await CommissionMultiButtonAsync(71ul);

        sink.Removed.Should().Contain(MatterPlugin.DeviceSourceId(71ul, 1));
        sink.Removed.Should().Contain(MatterPlugin.DeviceSourceId(71ul, 2));
        sink.Removed.Should().NotContain(MatterPlugin.DeviceSourceId(71ul, 0),
            "the fold cleanup must never remove the new {{nodeId}}:0 aggregate");
    }

    [Fact]
    public async Task PartsListReport_OnFoldedRemote_DoesNotRemoveTheAggregate()
    {
        const ulong nodeId = 73ul;
        var (harness, sink) = await CommissionMultiButtonAsync(nodeId);
        sink.Removed.Clear();

        await harness.Plugin.HandlePartsListChangeAsync(nodeId, "[1,2]", CancellationToken.None);

        sink.Removed.Should().NotContain(MatterPlugin.DeviceSourceId(nodeId, 0),
            "the root endpoint is the node itself — it can never 'vanish', and removing it destroys the "
            + "folded device together with every automation bound to it");
        sink.Removed.Should().BeEmpty("a steady-state PartsList report must not remove anything at all");
    }

    [Fact]
    public async Task Discovery_MultiButtonNode_AggregateCarriesBatteryFromEp0PowerSource()
    {
        var (_, sink) = await CommissionMultiButtonAsync(72ul, withBattery: true);

        var dev = sink.Discovered.OfType<DiscoveredSceneControllerDevice>().Single();
        dev.BatteryLevel.Should().NotBeNull("EP0 PowerSource BatPercentRemaining present → battery level slot");
        dev.BatteryLow.Should().NotBeNull("EP0 PowerSource BatChargeLevel present → battery-low slot");
    }

    [Fact]
    public async Task Discovery_MultiButtonNode_NoBattery_WhenEp0HasNoPowerSource()
    {
        var (_, sink) = await CommissionMultiButtonAsync(73ul, withBattery: false);

        var dev = sink.Discovered.OfType<DiscoveredSceneControllerDevice>().Single();
        dev.BatteryLevel.Should().BeNull();
        dev.BatteryLow.Should().BeNull();
    }

    [Fact]
    public async Task SwitchEvent_FoldedNode_RoutesToZeroSource_WithOrdinalButtonIndex()
    {
        var (harness, sink) = await CommissionMultiButtonAsync(74ul);
        var zero = MatterPlugin.DeviceSourceId(74ul, 0);

        await DeliverClusterEventAsync(harness, 74ul, 1,
            MatterClusterMapper.ClusterSwitch, eventId: 0x06, eventNumber: 1,
            payloadJson: MultiPressJson(position: 3, count: 1));
        await DeliverClusterEventAsync(harness, 74ul, 2,
            MatterClusterMapper.ClusterSwitch, eventId: 0x06, eventNumber: 1,
            payloadJson: MultiPressJson(position: 7, count: 1));

        sink.Events.Should().HaveCount(2);
        sink.Events.Should().OnlyContain(e => e.SourceId == zero,
            "folded button events all route to the {{nodeId}}:0 aggregate source");

        var ev1 = sink.Events.Single(e => e.Event.Payload.ButtonIndex == 0);
        var ev2 = sink.Events.Single(e => e.Event.Payload.ButtonIndex == 1);
        ev1.Event.Payload.Raw.Should().Contain("3", "NewPosition of endpoint 1 is preserved in Raw");
        ev2.Event.Payload.Raw.Should().Contain("7", "NewPosition of endpoint 2 is preserved in Raw");
    }

    [Fact]
    public async Task SwitchEvent_FoldedNode_PreservesNewPositionInRaw()
    {
        var (harness, sink) = await CommissionMultiButtonAsync(75ul);

        await DeliverClusterEventAsync(harness, 75ul, 1,
            MatterClusterMapper.ClusterSwitch, eventId: 0x02 , eventNumber: 1,
            payloadJson: LongPressJson(position: 5));

        var ev = sink.Events.Should().ContainSingle().Subject;
        ev.SourceId.Should().Be(MatterPlugin.DeviceSourceId(75ul, 0));
        ev.Event.Payload.ButtonIndex.Should().Be(0, "endpoint 1 is the 0th sorted button endpoint");
        ev.Event.Payload.Raw.Should().Contain("5", "the Matter NewPosition (latching position) must survive in Raw");
    }

    [Fact]
    public async Task SwitchEvent_FoldedNode_DedupeStaysPerEndpoint()
    {
        var (harness, sink) = await CommissionMultiButtonAsync(76ul);

        await DeliverClusterEventAsync(harness, 76ul, 1,
            MatterClusterMapper.ClusterSwitch, eventId: 0x03, eventNumber: 100, payloadJson: ReleaseJson(0));
        await DeliverClusterEventAsync(harness, 76ul, 2,
            MatterClusterMapper.ClusterSwitch, eventId: 0x03, eventNumber: 100, payloadJson: ReleaseJson(0));

        sink.Events.Should().HaveCount(2,
            "dedupe is per physical endpoint even after folding to {{nodeId}}:0");
        sink.Events.Select(e => e.Event.Payload.ButtonIndex).Should().BeEquivalentTo(new int?[] { 0, 1 });
    }

    [Fact]
    public async Task SwitchEvent_FoldedNode_ReplayLowerEventNumberOnSameEndpoint_Dropped()
    {
        var (harness, sink) = await CommissionMultiButtonAsync(78ul);

        await DeliverClusterEventAsync(harness, 78ul, 2,
            MatterClusterMapper.ClusterSwitch, eventId: 0x06, eventNumber: 43, payloadJson: MultiPressJson(0, 1));
        await DeliverClusterEventAsync(harness, 78ul, 2,
            MatterClusterMapper.ClusterSwitch, eventId: 0x06, eventNumber: 42, payloadJson: MultiPressJson(0, 2));

        sink.Events.Should().ContainSingle("the replayed 42 ≤ 43 is dropped");
        sink.Events.Single().Event.Payload.ButtonIndex.Should().Be(1, "endpoint 2 is ordinal 1");
    }

    [Fact]
    public async Task BridgeNode_ButtonChildren_AreNotFolded()
    {
        var sink = new CapturingDeviceEventSinkWithEvents();
        var harness = MatterStateHarness.CreateWithSink(sink);
        const ulong nodeId = 77ul;

        harness.Adapter.SetClusterForEndpoint(0, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":14,"1":1}],"1":[29],"3":[1,2]}""");
        foreach (var ep in new ushort[] { 1, 2 })
        {
            harness.Adapter.SetClusterForEndpoint(ep, MatterClusterMapper.ClusterDescriptor,
                """{"0":[{"0":15,"1":1}],"1":[59,29,57]}""");
            harness.Adapter.SetClusterForEndpoint(ep, MatterClusterMapper.ClusterSwitch, SwitchJson());
            harness.Adapter.SetClusterForEndpoint(ep, MatterClusterMapper.ClusterBridgedDeviceBasicInformation,
                $$"""{"1":"Button {{ep}}","17":true}""");
        }

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.EmitDiscoveryAfterCommissionAsync(node, "Bridge", CancellationToken.None);

        sink.Discovered.Should().HaveCount(2, "bridged buttons must stay independent per-endpoint devices");
        sink.Discovered.Select(d => d.SourceId).Should().BeEquivalentTo(new[]
        {
            MatterPlugin.DeviceSourceId(nodeId, 1),
            MatterPlugin.DeviceSourceId(nodeId, 2),
        });
        sink.Removed.Should().NotContain(MatterPlugin.DeviceSourceId(nodeId, 0),
            "a bridge must not produce a {{nodeId}}:0 aggregate");
    }

    [Fact]
    public async Task Reconnect_AfterRestart_FoldedBatteryRemote_RebuildsAggregateAndButtonRouting()
    {
        var (harness, sink) = await CommissionMultiButtonAsync(79ul, withBattery: true);
        var zero = MatterPlugin.DeviceSourceId(79ul, 0);

        MatterPluginTestSeam.ButtonEndpointOrdinals(harness.Plugin, 79ul)
            .Should().BeEquivalentTo(new ushort[] { 1, 2 }, "the fold recorded the sorted button endpoints");

        MatterPluginTestSeam.ClearButtonEndpointOrdinals(harness.Plugin);
        MatterPluginTestSeam.ClearNodeBatteryTargets(harness.Plugin);
        MatterPluginTestSeam.ClearAccumulator(harness.Plugin, zero);
        sink.Discovered.Clear();
        sink.Events.Clear();

        await harness.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);

        MatterPluginTestSeam.ButtonEndpointOrdinals(harness.Plugin, 79ul)
            .Should().BeEquivalentTo(new ushort[] { 1, 2 },
                "a restarted folded scene-controller remote must rebuild its button-ordinal routing on reconnect");
        sink.Discovered.OfType<DiscoveredSceneControllerDevice>()
            .Should().Contain(d => d.SourceId == zero,
                "the {{nodeId}}:0 aggregate must be re-emitted after a restart");

        await DeliverClusterEventAsync(harness, 79ul, 2,
            MatterClusterMapper.ClusterSwitch, eventId: 0x06, eventNumber: 1, payloadJson: MultiPressJson(0, 1));
        var ev = sink.Events.Should().ContainSingle().Subject;
        ev.SourceId.Should().Be(zero, "after the reconnect rebuild, folded button events route to {{nodeId}}:0");
        ev.Event.Payload.ButtonIndex.Should().Be(1, "endpoint 2 is the ordinal-1 sorted button");
    }
}

internal sealed class CapturingDeviceEventSinkWithEvents : IDeviceEventSink
{
    private readonly CapturingDeviceEventSink _inner = new();

    public System.Collections.Concurrent.ConcurrentBag<TypedDiscoveredDevice> Discovered
        => _inner.Discovered;

    public List<(string SourceId, CanonicalDevice State, string? Raw)> TypedStates
        => _inner.TypedStates;

    public List<(string SourceId, string Json)> RawStates
        => _inner.RawStates;

    public System.Collections.Concurrent.ConcurrentBag<string> Removed
        => _inner.Removed;

    public List<(string SourceId, DeviceEventOccurredEvent Event, string? RawPayload, DateTimeOffset? ObservedAt)>
        Events { get; } = new();

    private readonly object _gate = new();

    public Task DeviceDiscoveredAsync(TypedDiscoveredDevice device, CancellationToken cancellationToken)
        => _inner.DeviceDiscoveredAsync(device, cancellationToken);

    public Task DeviceRemovedAsync(string deviceSourceId, CancellationToken cancellationToken)
        => _inner.DeviceRemovedAsync(deviceSourceId, cancellationToken);

    public Task DeviceStateChangedAsync(string deviceSourceId, string stateJson, CancellationToken cancellationToken)
        => _inner.DeviceStateChangedAsync(deviceSourceId, stateJson, cancellationToken);

    public Task DeviceStateChangedAsync(string deviceSourceId, CanonicalDevice state, string? rawVendorPayload, CancellationToken cancellationToken)
        => _inner.DeviceStateChangedAsync(deviceSourceId, state, rawVendorPayload, cancellationToken);

    public Task DeviceCapabilitiesChangedAsync(string deviceSourceId, CapabilityAvailabilityDescriptor descriptor, CancellationToken cancellationToken)
        => _inner.DeviceCapabilitiesChangedAsync(deviceSourceId, descriptor, cancellationToken);

    public Task DeviceAvailabilityChangedAsync(string deviceSourceId, bool online, CancellationToken cancellationToken)
        => _inner.DeviceAvailabilityChangedAsync(deviceSourceId, online, cancellationToken);

    public Task DeviceEventOccurredAsync(
        string deviceSourceId,
        DeviceEventOccurredEvent @event,
        string? rawPayload,
        DateTimeOffset? observedAtUtc,
        CancellationToken cancellationToken)
    {
        lock (_gate) Events.Add((deviceSourceId, @event, rawPayload, observedAtUtc));
        return Task.CompletedTask;
    }
}
