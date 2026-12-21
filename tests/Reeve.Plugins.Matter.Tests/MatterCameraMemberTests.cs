using AwesomeAssertions;
using Reeve.Contracts;
using Reeve.Contracts.Devices.Canonical;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterCameraMemberTests
{
    private const ulong NodeId = 961UL;
    private const uint Descriptor = MatterClusterMapper.ClusterDescriptor;
    private const uint OnOff = MatterClusterMapper.ClusterOnOff;
    private const uint Level = MatterClusterMapper.ClusterLevelControl;
    private const uint Av = MatterClusterMapper.ClusterCameraAvStreamManagement;
    private const uint Switch = MatterClusterMapper.ClusterSwitch;
    private const uint FloodlightCamera = 0x0144u;
    private const uint VideoDoorbell = 0x0143u;
    private const uint Doorbell = 0x0148u;
    private const uint DimmableLight = 0x0101u;
    private const uint ExtendedColorLight = 0x010Du;

    private const string AvJson = """{"0":2,"65529":[],"65531":[0]}""";
    private const string OnOffJson = """{"0":false,"65529":[0,1,2],"65531":[0]}""";
    private const string LevelJson = """{"0":127,"2":10,"3":200,"65529":[0,1,4],"65531":[0,2,3]}""";
    private const string SwitchJson = """{"0":0,"1":2,"2":0,"65528":[],"65529":[],"65531":[0,1,2]}""";

    private static string Src(ushort endpoint) => MatterPlugin.DeviceSourceId(NodeId, endpoint);

    private static void Endpoint(
        MatterStateHarness h, ushort id, uint deviceType, ushort[] parts, params (uint Cluster, string Json)[] clusters)
    {
        h.Adapter.SetClusterForEndpoint(id, Descriptor,
            $$"""{"0":[{"0":{{deviceType}},"1":1}],"1":[29{{string.Concat(clusters.Select(c => "," + c.Cluster))}}],"3":[{{string.Join(",", parts)}}]}""");
        foreach (var (cluster, json) in clusters) h.Adapter.SetClusterForEndpoint(id, cluster, json);
    }

    private static async Task<MatterStateHarness> NodeAsync(Action<MatterStateHarness> build, ushort[] topLevel)
    {
        var h = MatterStateHarness.Create();
        h.Adapter.SetClusterForEndpoint(0, Descriptor, $$"""{"0":[{"0":22,"1":1}],"1":[29],"3":[{{string.Join(",", topLevel)}}]}""");
        build(h);
        await h.Plugin.EmitDiscoveryForNodeAsync(h.MakeNode(NodeId), "Node", CancellationToken.None);
        return h;
    }

    private static Task<MatterStateHarness> FloodlightChildAsync(uint lightType = DimmableLight, string level = LevelJson) =>
        NodeAsync(h =>
        {
            Endpoint(h, 1, FloodlightCamera, [2], (Av, AvJson));
            Endpoint(h, 2, lightType, [], (OnOff, OnOffJson), (Level, level));
        }, [1, 2]);

    private static DiscoveredCameraDevice Camera(MatterStateHarness h) =>
        h.Sink.Discovered.Should().ContainSingle().Which.Should().BeOfType<DiscoveredCameraDevice>().Subject;

    [Fact]
    public async Task A_light_on_the_camera_endpoint_is_the_camera_light()
    {
        var h = await NodeAsync(h => Endpoint(h, 1, FloodlightCamera, [], (Av, AvJson), (OnOff, OnOffJson), (Level, LevelJson)), [1]);

        var camera = Camera(h);
        camera.Light!.IsControllable.Should().BeTrue();
        (camera.LightBrightness!.MinValue, camera.LightBrightness.MaxValue).Should().Be((4d, 79d));
        camera.AvailableEventTypes.Should().BeNull();
    }

    [Fact]
    public async Task A_light_child_joins_the_camera_and_is_not_a_device_of_its_own()
    {
        var h = await FloodlightChildAsync();

        var camera = Camera(h);
        camera.SourceId.Should().Be(Src(1));
        camera.Light.Should().NotBeNull();
        camera.LightBrightness.Should().NotBeNull();
        camera.Replacements.Should().ContainSingle(r => r.OldSourceId == Src(2));
        var state = h.Sink.TypedStates.Last(s => s.SourceId == Src(1)).State.Should().BeOfType<CameraDevice>().Subject;
        (state.Light, state.LightBrightness).Should().Be((false, 50));
    }

    [Fact]
    public async Task A_light_child_without_a_level_declares_no_brightness()
    {
        var h = await NodeAsync(h =>
        {
            Endpoint(h, 1, FloodlightCamera, [2], (Av, AvJson));
            Endpoint(h, 2, 0x0100u, [], (OnOff, OnOffJson));
        }, [1, 2]);

        var camera = Camera(h);
        camera.Light.Should().NotBeNull();
        camera.LightBrightness.Should().BeNull();
    }

    [Fact]
    public async Task A_colour_light_that_the_camera_cannot_carry_stays_its_own_device()
    {
        var h = await NodeAsync(h =>
        {
            Endpoint(h, 1, FloodlightCamera, [2], (Av, AvJson));
            Endpoint(h, 2, ExtendedColorLight, [], (OnOff, OnOffJson), (Level, LevelJson), (MatterClusterMapper.ClusterColorControl, """{"0":0,"1":0,"8":0}"""));
        }, [1, 2]);

        h.Sink.Discovered.Select(d => d.GetType()).Should().BeEquivalentTo([typeof(DiscoveredCameraDevice), typeof(DiscoveredLightDevice)]);
        h.Sink.Discovered.OfType<DiscoveredCameraDevice>().Single().Light.Should().BeNull();
    }

    [Fact]
    public async Task A_second_light_does_not_join_a_camera_that_already_has_one()
    {
        var h = await NodeAsync(h =>
        {
            Endpoint(h, 1, FloodlightCamera, [2, 3], (Av, AvJson));
            Endpoint(h, 2, DimmableLight, [], (OnOff, OnOffJson), (Level, LevelJson));
            Endpoint(h, 3, DimmableLight, [], (OnOff, OnOffJson), (Level, LevelJson));
        }, [1, 2, 3]);

        h.Sink.Discovered.Should().HaveCount(2);
        h.Sink.Discovered.OfType<DiscoveredCameraDevice>().Single().Light.Should().NotBeNull();
        h.Sink.Discovered.Select(d => d.SourceId).Should().Contain(Src(3));
    }

    [Fact]
    public async Task The_light_is_written_on_the_endpoint_that_serves_it()
    {
        var h = await FloodlightChildAsync();
        h.Adapter.InvokeRequests.Clear();
        h.Adapter.WriteRequests.Clear();

        await h.Plugin.SendDeviceCommandAsync(
            Src(1), new DeviceCommand(DeviceType.Camera, [new DeviceCommandValue("camera.light", CapabilityKind.Toggle, BoolValue: true)]),
            CancellationToken.None);
        await h.Plugin.SendDeviceCommandAsync(
            Src(1), new DeviceCommand(DeviceType.Camera, [new DeviceCommandValue("camera.lightBrightness", CapabilityKind.Number, NumberValue: 50)]),
            CancellationToken.None);

        h.Adapter.InvokeRequests.Concat<object>(h.Adapter.WriteRequests).Should().NotBeEmpty();
        h.Adapter.InvokeRequests.Should().OnlyContain(r => r.EndpointId == 2);
        h.Adapter.WriteRequests.Should().OnlyContain(r => r.EndpointId == 2);
    }

    [Fact]
    public async Task A_brightness_outside_the_served_range_or_without_a_light_is_refused_and_sends_nothing()
    {
        var h = await FloodlightChildAsync();
        var noLight = await NodeAsync(h => Endpoint(h, 1, FloodlightCamera, [], (Av, AvJson)), [1]);
        h.Adapter.InvokeRequests.Clear();
        h.Adapter.WriteRequests.Clear();

        var tooDim = () => h.Plugin.SendDeviceCommandAsync(
            Src(1), new DeviceCommand(DeviceType.Camera, [new DeviceCommandValue("camera.lightBrightness", CapabilityKind.Number, NumberValue: 2)]),
            CancellationToken.None);
        var none = () => noLight.Plugin.SendDeviceCommandAsync(
            Src(1), new DeviceCommand(DeviceType.Camera, [new DeviceCommandValue("camera.light", CapabilityKind.Toggle, BoolValue: true)]),
            CancellationToken.None);

        await tooDim.Should().ThrowAsync<MatterCommandNotTranslatableException>();
        await none.Should().ThrowAsync<MatterCommandNotTranslatableException>();
        h.Adapter.InvokeRequests.Should().BeEmpty();
        h.Adapter.WriteRequests.Should().BeEmpty();
    }

    private static Task<MatterStateHarness> DoorbellChildAsync(uint hostType = VideoDoorbell, uint childType = Doorbell) =>
        NodeAsync(h =>
        {
            Endpoint(h, 1, hostType, [2], (Av, AvJson));
            Endpoint(h, 2, childType, [], (Switch, SwitchJson));
        }, [1, 2]);

    [Theory]
    [InlineData(VideoDoorbell, Doorbell)]
    [InlineData(VideoDoorbell, 0x000Fu)]
    [InlineData(0x0141u, Doorbell)]
    public async Task A_switch_on_a_camera_doorbell_joins_the_camera_and_the_camera_declares_the_press(uint host, uint child)
    {
        var h = await DoorbellChildAsync(host, child);

        var camera = Camera(h);
        camera.SourceId.Should().Be(Src(1));
        camera.AvailableEventTypes.Should().Equal(DeviceEventTypeTokens.CameraDoorbellPressed);
    }

    [Fact]
    public async Task A_press_of_the_doorbell_child_is_raised_on_the_camera_and_a_long_press_is_not()
    {
        var h = await DoorbellChildAsync();

        await Deliver(h, eventId: 0x03, number: 1);
        await Deliver(h, eventId: 0x02, number: 2);

        var raised = h.Sink.Events.Should().ContainSingle().Subject;
        raised.Event.EventType.Should().Be(DeviceEventTypeTokens.CameraDoorbellPressed);
        raised.SourceId.Should().Be(Src(1));
    }

    [Fact]
    public async Task A_doorbell_without_a_camera_stays_a_button()
    {
        var h = await NodeAsync(h => Endpoint(h, 1, Doorbell, [], (Switch, SwitchJson)), [1]);

        h.Sink.Discovered.Should().ContainSingle().Which.Should().BeOfType<DiscoveredSceneControllerDevice>();
        await Deliver(h, eventId: 0x03, number: 1, endpoint: 1);
        h.Sink.Events.Should().ContainSingle().Which.Event.EventType.Should().Be(DeviceEventTypeTokens.ButtonSingleClick);
    }

    [Fact]
    public async Task A_camera_without_a_switch_declares_no_event_types()
    {
        var h = await FloodlightChildAsync();

        Camera(h).AvailableEventTypes.Should().BeNull();
    }

    [Fact]
    public async Task A_doorbell_child_that_leaves_in_a_re_interview_leaves_the_camera_and_comes_back_as_a_button()
    {
        var h = await DoorbellChildAsync();
        h.Sink.Discovered.Clear();
        h.Adapter.SetClusterForEndpoint(1, Descriptor, """{"0":[{"0":323,"1":1}],"1":[29,1361],"3":[]}""");

        await h.Plugin.EmitDiscoveryForNodeAsync(h.MakeNode(NodeId), "Node", CancellationToken.None);

        var camera = h.Sink.Discovered.OfType<DiscoveredCameraDevice>().Should().ContainSingle().Subject;
        camera.AvailableEventTypes.Should().BeNull();
        h.Sink.Discovered.Should().Contain(d => d is DiscoveredSceneControllerDevice);
    }

    [Fact]
    public async Task A_doorbell_child_that_appears_in_a_re_interview_joins_the_camera()
    {
        var h = await NodeAsync(h => Endpoint(h, 1, VideoDoorbell, [], (Av, AvJson)), [1]);
        Camera(h).AvailableEventTypes.Should().BeNull();
        h.Sink.Discovered.Clear();
        h.Adapter.SetClusterForEndpoint(0, Descriptor, """{"0":[{"0":22,"1":1}],"1":[29],"3":[1,2]}""");
        Endpoint(h, 1, VideoDoorbell, [2], (Av, AvJson));
        Endpoint(h, 2, Doorbell, [], (Switch, SwitchJson));

        await h.Plugin.EmitDiscoveryForNodeAsync(h.MakeNode(NodeId), "Node", CancellationToken.None);

        h.Sink.Discovered.OfType<DiscoveredCameraDevice>().Should().ContainSingle()
            .Which.AvailableEventTypes.Should().Equal(DeviceEventTypeTokens.CameraDoorbellPressed);
        h.Sink.Discovered.Should().NotContain(d => d.SourceId == Src(2));
    }

    [Fact]
    public async Task A_member_with_a_battery_forwards_it_as_an_unmapped_property_of_the_camera()
    {
        var h = await NodeAsync(h =>
        {
            Endpoint(h, 1, VideoDoorbell, [2], (Av, AvJson));
            Endpoint(h, 2, DimmableLight, [], (OnOff, OnOffJson), (MatterClusterMapper.ClusterPowerSource, """{"0":1,"12":180,"14":1,"31":[],"65531":[0,12,14]}"""));
        }, [1, 2]);

        Camera(h).UnmappedProperties.Should().NotBeNull().And.NotBeEmpty();
    }

    [Fact]
    public async Task A_node_stored_with_a_camera_and_a_light_as_two_devices_is_walked_once_and_the_light_joins_the_camera()
    {
        var h = MatterStateHarness.Create();
        h.Adapter.SetClusterForEndpoint(0, Descriptor, """{"0":[{"0":22,"1":1}],"1":[29],"3":[1,2]}""");
        Endpoint(h, 1, FloodlightCamera, [2], (Av, AvJson));
        Endpoint(h, 2, DimmableLight, [], (OnOff, OnOffJson), (Level, LevelJson));
        MatterPluginTestSeam.SeedAccumulatorCluster(h.Plugin, Src(2), OnOff, OnOffJson);
        MatterPluginTestSeam.SeedAccumulatorCluster(h.Plugin, Src(2), Level, LevelJson);
        MatterPluginTestSeam.SeedAccumulatorCluster(h.Plugin, Src(1), Av, AvJson);
        var node = h.MakeNode(NodeId) with
        {
            Endpoints = [1, 2],
            EndpointInterviews =
            [
                new StoredEndpointInterview(1, [FloodlightCamera], [Av, Descriptor]),
                new StoredEndpointInterview(2, [DimmableLight], [OnOff, Level, Descriptor]),
            ],
            EndpointStructure =
            [
                new StoredEndpointStructure(1, [FloodlightCamera], [Av, Descriptor], true, MatterEndpointOutcomes.Device),
                new StoredEndpointStructure(2, [DimmableLight], [OnOff, Level, Descriptor], true, MatterEndpointOutcomes.Device),
            ],
            KnownPartsList = [1, 2],
            WalkComplete = true,
        };
        await h.Plugin.FabricStore.SaveNodeAsync(node, CancellationToken.None);

        await h.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);

        var camera = h.Sink.Discovered.OfType<DiscoveredCameraDevice>().Should().ContainSingle().Subject;
        camera.Light.Should().NotBeNull();
        camera.Replacements.Should().ContainSingle(r => r.OldSourceId == Src(2));
        var stored = await h.Plugin.FabricStore.GetNodeAsync(NodeId);
        stored!.Compositions.Should().ContainSingle().Which.Kind.Should().Be("members");

        h.Sink.Discovered.Clear();
        h.Adapter.ReadRequests.Clear();
        await h.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);
        h.Sink.Discovered.OfType<DiscoveredCameraDevice>().Should().ContainSingle();
        h.Adapter.ReadRequests.Should().NotContain(r => r.EndpointId == 0 && r.ClusterId == Descriptor, "the node is not walked a second time");
    }

    private static Task Deliver(MatterStateHarness h, uint eventId, ulong number, ushort endpoint = 2)
    {
        var evt = new MatterClusterEventReceived(
            Guid.Empty, NodeId, endpoint, Switch, eventId, number, 1, eventId == 0x06 ? """{"0":0,"1":1}""" : """{"0":0}""", DateTimeOffset.UtcNow);
        return MatterPluginTestSeam.DispatchAsync(
            h.Plugin, AdapterLinkAddresses.MatterClusterEvent("matter", "test"), TestWire.Serialize(evt));
    }
}
