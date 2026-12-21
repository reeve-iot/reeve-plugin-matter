using AwesomeAssertions;
using Reeve.Contracts.Devices.Canonical;
using Reeve.PluginAbstractions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterApplianceChannelTests
{
    private const ulong NodeId = 951UL;
    private const uint Descriptor = MatterClusterMapper.ClusterDescriptor;
    private const uint OnOff = MatterClusterMapper.ClusterOnOff;
    private const uint Measured = MatterClusterMapper.ClusterTemperatureMeasurement;
    private const uint Control = MatterClusterMapper.ClusterTemperatureControl;
    private const uint Fridge = MatterClusterMapper.DeviceTypeRefrigerator;
    private const uint Cabinet = 0x0071u;
    private const uint Surface = 0x0077u;
    private const uint Cooktop = MatterClusterMapper.DeviceTypeCooktop;

    private const string SetpointControl =
        """{"0":400,"1":200,"2":800,"3":50,"65529":[0],"65531":[0,1,2,3]}""";
    private const string LevelControl =
        """{"4":1,"5":["Eco","Normal","Boost"],"65529":[0],"65531":[4,5]}""";
    private const string ReadOnlyControl = """{"0":400,"1":200,"2":800,"65529":[],"65531":[0,1,2]}""";
    private const string MeasuredJson = """{"0":450}""";

    private static string Src(ushort endpoint) => MatterPlugin.DeviceSourceId(NodeId, endpoint);

    private static void Endpoint(
        MatterStateHarness h, ushort id, uint deviceType, ushort[] parts, string? tagLabel, params (uint Cluster, string Json)[] clusters)
    {
        var tags = tagLabel is null ? "" : $$""","4":[{"0":null,"1":8,"2":1,"3":"{{tagLabel}}"}]""";
        h.Adapter.SetClusterForEndpoint(id, Descriptor,
            $$"""{"0":[{"0":{{deviceType}},"1":1}],"1":[29{{string.Concat(clusters.Select(c => "," + c.Cluster))}}],"3":[{{string.Join(",", parts)}}]{{tags}}}""");
        foreach (var (cluster, json) in clusters) h.Adapter.SetClusterForEndpoint(id, cluster, json);
    }

    private static async Task<MatterStateHarness> FridgeAsync()
    {
        var h = MatterStateHarness.Create();
        h.Adapter.SetClusterForEndpoint(0, Descriptor, """{"0":[{"0":22,"1":1}],"1":[29],"3":[1,2,3]}""");
        Endpoint(h, 1, Fridge, [2, 3], null);
        Endpoint(h, 2, Cabinet, [], "Fridge", (Control, SetpointControl), (Measured, MeasuredJson), (OnOff, """{"0":true}"""));
        Endpoint(h, 3, Cabinet, [], null, (Control, LevelControl));
        await h.Plugin.EmitDiscoveryForNodeAsync(h.MakeNode(NodeId), "Node", CancellationToken.None);
        return h;
    }

    [Fact]
    public async Task A_refrigerator_with_cabinets_is_one_appliance_with_a_channel_per_cabinet()
    {
        var h = await FridgeAsync();

        var device = h.Sink.Discovered.Should().ContainSingle().Which.Should().BeOfType<DiscoveredApplianceDevice>().Subject;
        device.SourceId.Should().Be(Src(1));
        device.DeviceClass!.AllowedValues.Should().Equal(ApplianceDeviceClassTokens.Refrigerator);
        device.Channels!.Select(c => (c.Index, c.Name)).Should().Equal((2, "Fridge"), (3, "Endpoint 3"));
        device.Channels![0].Members!.Select(m => m.Member).Should()
            .Equal("isOn", "currentTemperature", "targetTemperature");
        var target = device.Channels[0].Members!.Single(m => m.Member == "targetTemperature");
        (target.MinValue, target.MaxValue, target.Step, target.IsControllable).Should().Be((2d, 8d, 0.5, true));
        var level = device.Channels[1].Members!.Should().ContainSingle().Subject;
        (level.Member, level.IsControllable).Should().Be(("temperatureLevel", true));
        level.AllowedValues.Should().Equal("Eco", "Normal", "Boost");
        device.Channels[1].ToChannelDeclaration().Controllable.Should().BeFalse("a cabinet without On/Off declares no isOn");
    }

    [Fact]
    public async Task A_cabinet_battery_the_appliance_cannot_carry_is_forwarded_as_an_unmapped_property()
    {
        var h = MatterStateHarness.Create();
        h.Adapter.SetClusterForEndpoint(0, Descriptor, """{"0":[{"0":22,"1":1}],"1":[29],"3":[1,2]}""");
        Endpoint(h, 1, Fridge, [2], null);
        Endpoint(h, 2, Cabinet, [], null, (OnOff, """{"0":true}"""), (Measured, MeasuredJson),
            (MatterClusterMapper.ClusterPowerSource, """{"0":1,"12":180,"14":1,"31":[],"65531":[0,12,14]}"""));

        await h.Plugin.EmitDiscoveryForNodeAsync(h.MakeNode(NodeId), "Node", CancellationToken.None);

        var device = h.Sink.Discovered.Should().ContainSingle().Which.Should().BeOfType<DiscoveredApplianceDevice>().Subject;
        device.UnmappedProperties.Should().NotBeNullOrEmpty();
        h.Sink.TypedStates.Last(s => s.SourceId == Src(1)).State.UnmappedProperties.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task The_state_of_each_channel_comes_from_its_own_cabinet()
    {
        var h = await FridgeAsync();

        var state = h.Sink.TypedStates.Last(s => s.SourceId == Src(1)).State.Should().BeOfType<ApplianceDevice>().Subject;

        state.Channels!.Select(c => (c.Index, c.TargetTemperature, c.CurrentTemperature, c.TemperatureLevel, c.IsOn))
            .Should().Equal((2, 4d, 4.5, null, true), (3, null, null, "Normal", null));
        h.Sink.Discovered.Select(d => d.SourceId).Should().NotContain([Src(2), Src(3)]);
    }

    [Fact]
    public async Task A_target_temperature_is_sent_to_the_cabinet_that_owns_the_channel()
    {
        var h = await FridgeAsync();
        h.Adapter.InvokeRequests.Clear();

        await h.Plugin.SendDeviceCommandAsync(Src(1), Command(Number(2, "targetTemperature", 5.5)), CancellationToken.None);

        var invoke = h.Adapter.InvokeRequests.Should().ContainSingle().Subject;
        (invoke.EndpointId, invoke.ClusterId).Should().Be(((ushort)2, Control));
    }

    [Fact]
    public async Task A_temperature_level_is_sent_as_the_index_of_the_level()
    {
        var h = await FridgeAsync();
        h.Adapter.InvokeRequests.Clear();

        await h.Plugin.SendDeviceCommandAsync(
            Src(1), Command(new DeviceCommandValue(Key(3, "temperatureLevel"), CapabilityKind.OpenEnum, TokenValue: "Boost")),
            CancellationToken.None);

        var invoke = h.Adapter.InvokeRequests.Should().ContainSingle().Subject;
        (invoke.EndpointId, invoke.ClusterId).Should().Be(((ushort)3, Control));
        invoke.CommandJson.Should().Contain("\"1\":2");
    }

    [Fact]
    public async Task A_write_outside_the_range_or_to_a_member_the_channel_does_not_declare_is_refused()
    {
        var h = await FridgeAsync();
        h.Adapter.InvokeRequests.Clear();

        var tooWarm = () => h.Plugin.SendDeviceCommandAsync(Src(1), Command(Number(2, "targetTemperature", 12)), CancellationToken.None);
        var noOnOff = () => h.Plugin.SendDeviceCommandAsync(
            Src(1), Command(new DeviceCommandValue(Key(3, "isOn"), CapabilityKind.Toggle, BoolValue: true)), CancellationToken.None);
        var unknownLevel = () => h.Plugin.SendDeviceCommandAsync(
            Src(1), Command(new DeviceCommandValue(Key(3, "temperatureLevel"), CapabilityKind.OpenEnum, TokenValue: "Arctic")),
            CancellationToken.None);
        var unknownChannel = () => h.Plugin.SendDeviceCommandAsync(Src(1), Command(Number(9, "targetTemperature", 5)), CancellationToken.None);

        await tooWarm.Should().ThrowAsync<MatterCommandNotTranslatableException>();
        await noOnOff.Should().ThrowAsync<MatterCommandNotTranslatableException>();
        await unknownLevel.Should().ThrowAsync<MatterCommandNotTranslatableException>();
        await unknownChannel.Should().ThrowAsync<MatterCommandNotTranslatableException>();
        h.Adapter.InvokeRequests.Should().BeEmpty();
        h.Adapter.WriteRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task A_setpoint_the_device_cannot_be_told_to_change_is_declared_read_only()
    {
        var h = MatterStateHarness.Create();
        h.Adapter.SetClusterForEndpoint(0, Descriptor, """{"0":[{"0":22,"1":1}],"1":[29],"3":[1,2]}""");
        Endpoint(h, 1, Fridge, [2], null);
        Endpoint(h, 2, Cabinet, [], null, (Control, ReadOnlyControl));

        await h.Plugin.EmitDiscoveryForNodeAsync(h.MakeNode(NodeId), "Node", CancellationToken.None);

        h.Sink.Discovered.OfType<DiscoveredApplianceDevice>().Single().Channels!.Single().Members!
            .Single().IsControllable.Should().BeFalse();
    }

    [Fact]
    public async Task A_cabinet_with_no_refrigerator_above_it_is_not_given_a_channel()
    {
        var h = MatterStateHarness.Create();
        h.Adapter.SetClusterForEndpoint(0, Descriptor, """{"0":[{"0":22,"1":1}],"1":[29],"3":[1]}""");
        Endpoint(h, 1, Cabinet, [], null, (Measured, MeasuredJson), (Control, SetpointControl));

        await h.Plugin.EmitDiscoveryForNodeAsync(h.MakeNode(NodeId), "Node", CancellationToken.None);

        h.Sink.Discovered.Should().NotContain(d => d is DiscoveredApplianceDevice);
    }

    [Fact]
    public async Task A_cooktop_gets_a_channel_per_cook_surface_labelled_from_its_tag()
    {
        var h = MatterStateHarness.Create();
        h.Adapter.SetClusterForEndpoint(0, Descriptor, """{"0":[{"0":22,"1":1}],"1":[29],"3":[1,2,3]}""");
        Endpoint(h, 1, Cooktop, [2, 3], null, (OnOff, """{"0":false}"""));
        Endpoint(h, 2, Surface, [], "Front left", (Control, LevelControl));
        Endpoint(h, 3, Surface, [], null, (Control, LevelControl));

        await h.Plugin.EmitDiscoveryForNodeAsync(h.MakeNode(NodeId), "Node", CancellationToken.None);

        var device = h.Sink.Discovered.Should().ContainSingle().Which.Should().BeOfType<DiscoveredApplianceDevice>().Subject;
        device.DeviceClass!.AllowedValues.Should().Equal(ApplianceDeviceClassTokens.Cooktop);
        device.IsOn.Should().NotBeNull();
        device.Channels!.Select(c => c.Name).Should().Equal("Front left", "Endpoint 3");
    }

    [Fact]
    public async Task A_node_stored_before_channels_is_walked_once_and_its_cabinets_become_channels_of_the_refrigerator()
    {
        var h = MatterStateHarness.Create();
        h.Adapter.SetClusterForEndpoint(0, Descriptor, """{"0":[{"0":22,"1":1}],"1":[29],"3":[1,2]}""");
        Endpoint(h, 1, Fridge, [2], null);
        Endpoint(h, 2, Cabinet, [], null, (Measured, MeasuredJson), (Control, SetpointControl));
        MatterPluginTestSeam.SeedAccumulatorCluster(h.Plugin, Src(2), Measured, MeasuredJson);
        var node = h.MakeNode(NodeId) with
        {
            Endpoints = [2],
            EndpointInterviews = [new StoredEndpointInterview(2, [Cabinet], [Measured, Descriptor])],
            EndpointStructure =
            [
                new StoredEndpointStructure(1, [Fridge], [Descriptor], true, MatterEndpointOutcomes.Utility),
                new StoredEndpointStructure(2, [Cabinet], [Measured, Control, Descriptor], true, MatterEndpointOutcomes.Device),
            ],
            KnownPartsList = [1, 2],
            WalkComplete = true,
        };
        await h.Plugin.FabricStore.SaveNodeAsync(node, CancellationToken.None);

        await h.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);

        var device = h.Sink.Discovered.OfType<DiscoveredApplianceDevice>().Should().ContainSingle().Subject;
        device.SourceId.Should().Be(Src(1));
        device.Replacements.Should().ContainSingle().Which.Should().Match<SourceChannelReplacement>(
            r => r.OldSourceId == Src(2) && r.NewChannelNumber == 2 && r.OldChannelNumber == 1);
        var stored = await h.Plugin.FabricStore.GetNodeAsync(NodeId);
        stored!.Compositions.Should().ContainSingle().Which.Members.Select(m => m.EndpointId).Should().Equal(2);
        stored.EndpointStructure!.Should().OnlyContain(r => r.EndpointId == 0 || r.Parts != null);

        h.Sink.Discovered.Clear();
        h.Adapter.ReadRequests.Clear();
        await h.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);
        h.Sink.Discovered.OfType<DiscoveredApplianceDevice>().Should().ContainSingle();
        h.Adapter.ReadRequests.Should().NotContain(r => r.EndpointId == 0 && r.ClusterId == Descriptor, "the node is not walked a second time");
    }

    [Fact]
    public async Task A_refrigerator_endpoint_that_meters_power_keeps_the_power_reading_and_does_not_take_cabinets()
    {
        var h = MatterStateHarness.Create();
        h.Adapter.SetClusterForEndpoint(0, Descriptor, """{"0":[{"0":22,"1":1}],"1":[29],"3":[1,2]}""");
        Endpoint(h, 1, Fridge, [2], null, (MatterClusterMapper.ClusterElectricalPowerMeasurement, """{"8":42000,"65531":[8]}"""));
        Endpoint(h, 2, Cabinet, [], null, (Control, SetpointControl));

        await h.Plugin.EmitDiscoveryForNodeAsync(h.MakeNode(NodeId), "Node", CancellationToken.None);

        h.Sink.Discovered.OfType<DiscoveredApplianceDevice>().Should().OnlyContain(d => d.Channels == null || d.Channels.Count == 0);
        h.Sink.Discovered.Select(d => d.SourceId).Should().Contain([Src(1), Src(2)]);
    }

    [Fact]
    public async Task A_host_whose_first_declared_type_is_not_a_kitchen_type_is_not_composed_by_discovery_or_state()
    {
        var h = MatterStateHarness.Create();
        h.Adapter.SetClusterForEndpoint(0, Descriptor, """{"0":[{"0":22,"1":1}],"1":[29],"3":[1,2]}""");
        h.Adapter.SetClusterForEndpoint(1, Descriptor, """{"0":[{"0":769,"1":1},{"0":112,"1":1}],"1":[29],"3":[2]}""");
        Endpoint(h, 2, Cabinet, [], null, (Control, SetpointControl));

        await h.Plugin.EmitDiscoveryForNodeAsync(h.MakeNode(NodeId), "Node", CancellationToken.None);

        var discovered = h.Sink.Discovered.SingleOrDefault(d => d.SourceId == Src(1));
        var state = h.Sink.TypedStates.Where(s => s.SourceId == Src(1)).Select(s => s.State).LastOrDefault();
        (discovered is DiscoveredApplianceDevice).Should().Be(state is ApplianceDevice);
    }

    [Fact]
    public async Task A_node_past_the_walk_ceiling_with_a_kitchen_host_is_not_walked_again_by_the_upgrade_check()
    {
        var h = MatterStateHarness.Create();
        h.Adapter.SetClusterForEndpoint(0, Descriptor, """{"0":[{"0":22,"1":1}],"1":[29],"3":[1,2]}""");
        Endpoint(h, 1, Fridge, [2], null);
        Endpoint(h, 2, Cabinet, [], null, (Measured, MeasuredJson), (Control, SetpointControl));
        var node = h.MakeNode(NodeId) with
        {
            Endpoints = [2],
            EndpointInterviews = [new StoredEndpointInterview(2, [Cabinet], [Measured, Descriptor])],
            EndpointStructure =
            [
                new StoredEndpointStructure(1, [Fridge], [Descriptor], true, MatterEndpointOutcomes.Utility),
                new StoredEndpointStructure(2, [Cabinet], [Measured, Control, Descriptor], true, MatterEndpointOutcomes.Device),
            ],
            KnownPartsList = [1, 2],
            WalkComplete = true,
            EndpointsPastWalkCeiling = 3,
        };
        await h.Plugin.FabricStore.SaveNodeAsync(node, CancellationToken.None);
        h.Adapter.ReadRequests.Clear();

        await h.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);

        h.Adapter.ReadRequests.Should().NotContain(r => r.EndpointId == 0 && r.ClusterId == Descriptor);
    }

    private const string OffOnlyOnOff = """{"0":false,"65529":[0],"65531":[0]}""";
    private const string FullOnOff = """{"0":false,"65529":[0,1,2],"65531":[0]}""";

    private static async Task<MatterStateHarness> CooktopAsync(string surfaceOnOff, IReadOnlyCollection<ushort>? foldedBefore = null)
    {
        var h = MatterStateHarness.Create();
        h.Adapter.SetClusterForEndpoint(0, Descriptor, """{"0":[{"0":22,"1":1}],"1":[29],"3":[1,2,3]}""");
        Endpoint(h, 1, Cooktop, [2, 3], null);
        Endpoint(h, 2, Surface, [], null, (OnOff, surfaceOnOff));
        Endpoint(h, 3, Surface, [], null, (OnOff, surfaceOnOff));
        var node = h.MakeNode(NodeId);
        if (foldedBefore is not null) node = node with { FoldedSwitchEndpoints = foldedBefore.ToArray() };
        await h.Plugin.FabricStore.SaveNodeAsync(node, CancellationToken.None);
        await h.Plugin.EmitDiscoveryForNodeAsync(node, "Node", CancellationToken.None);
        return h;
    }

    [Fact]
    public async Task A_surface_that_lists_only_Off_is_refused_On_and_sent_nothing()
    {
        var h = await CooktopAsync(OffOnlyOnOff);
        h.Adapter.InvokeRequests.Clear();
        h.Adapter.WriteRequests.Clear();

        var turnOn = () => h.Plugin.SendDeviceCommandAsync(
            Src(1), Command(new DeviceCommandValue(Key(2, "isOn"), CapabilityKind.Toggle, BoolValue: true)), CancellationToken.None);

        (await turnOn.Should().ThrowAsync<MatterCommandNotTranslatableException>()).Which.Message.Should().Contain("0x01");
        h.Adapter.InvokeRequests.Should().BeEmpty();
        h.Adapter.WriteRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task A_surface_that_lists_only_Off_is_turned_off()
    {
        var h = await CooktopAsync(OffOnlyOnOff);
        h.Adapter.InvokeRequests.Clear();

        await h.Plugin.SendDeviceCommandAsync(
            Src(1), Command(new DeviceCommandValue(Key(2, "isOn"), CapabilityKind.Toggle, BoolValue: false)), CancellationToken.None);

        var invoke = h.Adapter.InvokeRequests.Should().ContainSingle().Subject;
        (invoke.EndpointId, invoke.CommandId).Should().Be(((ushort)2, 0u));
    }

    [Fact]
    public async Task A_surface_that_lists_On_is_turned_on()
    {
        var h = await CooktopAsync(FullOnOff);
        h.Adapter.InvokeRequests.Clear();

        await h.Plugin.SendDeviceCommandAsync(
            Src(1), Command(new DeviceCommandValue(Key(3, "isOn"), CapabilityKind.Toggle, BoolValue: true)), CancellationToken.None);

        h.Adapter.InvokeRequests.Should().ContainSingle().Which.CommandId.Should().Be(1u);
    }

    [Fact]
    public async Task One_refused_channel_value_keeps_the_whole_command_from_the_wire()
    {
        var h = await CooktopAsync(OffOnlyOnOff);
        h.Adapter.InvokeRequests.Clear();

        var mixed = () => h.Plugin.SendDeviceCommandAsync(
            Src(1),
            Command(new DeviceCommandValue(Key(2, "isOn"), CapabilityKind.Toggle, BoolValue: false),
                new DeviceCommandValue(Key(3, "isOn"), CapabilityKind.Toggle, BoolValue: true)),
            CancellationToken.None);

        await mixed.Should().ThrowAsync<MatterCommandNotTranslatableException>();
        h.Adapter.InvokeRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task A_cooktop_that_was_a_switch_strip_carries_the_channel_numbers_the_strip_had()
    {
        var h = await CooktopAsync(OffOnlyOnOff, foldedBefore: [2, 3]);

        var device = h.Sink.Discovered.OfType<DiscoveredApplianceDevice>().Should().ContainSingle().Subject;
        device.Replacements.Should().Contain(r => r.OldSourceId == Src(2) && r.OldChannelNumber == 2 && r.NewChannelNumber == 2);
        device.Replacements.Should().Contain(r => r.OldSourceId == Src(2) && r.OldChannelNumber == 3 && r.NewChannelNumber == 3);
        device.Replacements.Should().NotContain(r => r.OldChannelNumber == 1);
    }

    [Fact]
    public async Task A_surface_that_was_not_in_a_strip_is_replaced_from_its_own_single_channel()
    {
        var h = await CooktopAsync(OffOnlyOnOff);

        var device = h.Sink.Discovered.OfType<DiscoveredApplianceDevice>().Should().ContainSingle().Subject;
        device.Replacements.Should().Contain(r => r.OldSourceId == Src(3) && r.OldChannelNumber == 1 && r.NewChannelNumber == 3);
    }

    [Fact]
    public async Task A_refrigerator_with_a_water_filter_still_takes_its_cabinets()
    {
        var h = MatterStateHarness.Create();
        h.Adapter.SetClusterForEndpoint(0, Descriptor, """{"0":[{"0":22,"1":1}],"1":[29],"3":[1,2]}""");
        Endpoint(h, 1, Fridge, [2], null, (MatterClusterMapper.ClusterActivatedCarbonFilterMonitoring, """{"0":80,"65531":[0]}"""));
        Endpoint(h, 2, Cabinet, [], null, (Control, SetpointControl));

        await h.Plugin.EmitDiscoveryForNodeAsync(h.MakeNode(NodeId), "Node", CancellationToken.None);

        var device = h.Sink.Discovered.Should().ContainSingle().Which.Should().BeOfType<DiscoveredApplianceDevice>().Subject;
        device.SourceId.Should().Be(Src(1));
        device.Channels.Should().ContainSingle();
    }

    [Fact]
    public async Task A_target_temperature_off_the_step_is_refused()
    {
        var h = await FridgeAsync();
        h.Adapter.InvokeRequests.Clear();

        var offStep = () => h.Plugin.SendDeviceCommandAsync(Src(1), Command(Number(2, "targetTemperature", 5.25)), CancellationToken.None);
        await offStep.Should().ThrowAsync<MatterCommandNotTranslatableException>();
        h.Adapter.InvokeRequests.Should().BeEmpty();

        await h.Plugin.SendDeviceCommandAsync(Src(1), Command(Number(2, "targetTemperature", 5.5)), CancellationToken.None);
        h.Adapter.InvokeRequests.Should().ContainSingle();
    }

    [Theory]
    [InlineData("""{"4":[{"0":null,"1":8,"2":0}]}""", "Left")]
    [InlineData("""{"4":[{"0":null,"1":8,"2":1,"3":"Rear"}]}""", "Rear")]
    [InlineData("""{"4":[{"0":null,"1":7,"2":0}]}""", null)]
    [InlineData("""{"4":[{"0":null,"1":65,"2":1}]}""", "Freezer")]
    [InlineData("""{"4":[{"0":null,"1":65,"2":0},{"0":null,"1":8,"2":2}]}""", "Refrigerator Top")]
    [InlineData("""{"4":[{"0":null,"1":8,"2":3},{"0":null,"1":8,"2":6}]}""", "Bottom Column")]
    [InlineData("""{"4":[{"0":4660,"1":8,"2":0}]}""", null)]
    [InlineData("""{"3":[]}""", null)]
    public void A_channel_is_named_from_the_label_or_the_position_tag_of_its_endpoint(string descriptor, string? expected)
    {
        MatterApplianceChannelLabels.TagLabel(descriptor).Should().Be(expected);
    }

    private static string Key(int channel, string member) => CanonicalPropertyKey.Format("appliance", channel, member);

    private static DeviceCommandValue Number(int channel, string member, double value) =>
        DeviceCommandValue.Number(Key(channel, member), value);

    private static DeviceCommand Command(params DeviceCommandValue[] values) => new(DeviceType.Appliance, values);
}
