using AwesomeAssertions;
using Reeve.Contracts.Devices.Canonical;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterOutletTests
{
    private const string SourceId = "88:1";
    private const uint OnOff = MatterClusterMapper.ClusterOnOff;
    private const uint Level = MatterClusterMapper.ClusterLevelControl;
    private const uint Epm = MatterClusterMapper.ClusterElectricalPowerMeasurement;
    private const uint Eem = MatterClusterMapper.ClusterElectricalEnergyMeasurement;
    private const uint Descriptor = MatterClusterMapper.ClusterDescriptor;
    private const uint PlugType = MatterClusterMapper.DeviceTypeOnOffPlugInUnit;
    private const uint DimmablePlugType = MatterClusterMapper.DeviceTypeDimmablePlugInUnit;
    private const uint ElectricalSensorType = 0x0510;
    private const ulong NodeId = 920UL;

    private const string OnJson = """{"0":true}""";
    private const string EpmJson = """{"4":230000,"5":435,"8":100000}""";
    private const string EemJson = """{"1":{"0":5500000}}""";
    private const string EemWithoutImportedJson = """{"2":{"0":1000}}""";

    private static Dictionary<uint, string> Plug(params (uint Cluster, string Json)[] extra)
    {
        var clusters = new Dictionary<uint, string> { [OnOff] = OnJson };
        foreach (var (cluster, json) in extra) clusters[cluster] = json;
        return clusters;
    }

    private static DiscoveredOutletDevice Discover(IReadOnlyDictionary<uint, string> clusters, uint deviceType = PlugType) =>
        MatterClusterMapper.Map(SourceId, "Plug", clusters, [deviceType])
            .Should().BeOfType<DiscoveredOutletDevice>().Subject;

    private static OutletDevice State(IReadOnlyDictionary<uint, string> clusters, uint deviceType = PlugType) =>
        MatterStateTranslator.Translate(Guid.Empty, SourceId, "Plug", clusters, true, null, deviceType)
            .Should().BeOfType<OutletDevice>().Subject;

    private static string Source(ushort endpoint) => MatterPlugin.DeviceSourceId(NodeId, endpoint);

    private static void Parts(MatterStateHarness h, params ushort[] endpoints) =>
        h.Adapter.SetClusterForEndpoint(0, Descriptor,
            $$"""{"0":[{"0":22,"1":1}],"1":[{{Descriptor}}],"3":[{{string.Join(",", endpoints)}}]}""");

    private static void Endpoint(
        MatterStateHarness h, ushort endpoint, uint deviceType, params (uint Cluster, string Json)[] clusters)
    {
        h.Adapter.SetClusterForEndpoint(endpoint, Descriptor,
            $$"""{"0":[{"0":{{deviceType}},"1":1}],"1":[{{Descriptor}}{{string.Concat(clusters.Select(c => "," + c.Cluster))}}]}""");
        foreach (var (cluster, json) in clusters) h.Adapter.SetClusterForEndpoint(endpoint, cluster, json);
    }

    private static Task Discover(MatterStateHarness h) =>
        h.Plugin.EmitDiscoveryForNodeAsync(h.MakeNode(NodeId), "Node", CancellationToken.None);

    private static DeviceCommand Toggle(string path, int channel, bool on) =>
        new(DeviceType.Outlet, [DeviceCommandValue.Toggle(CanonicalPropertyKey.Format(path, channel, "isOn"), on)]);

    [Theory]
    [InlineData(PlugType)]
    [InlineData(DimmablePlugType)]
    public void A_plug_without_metering_is_an_outlet_with_one_channel_and_no_power_members(uint deviceType)
    {
        var device = Discover(Plug(), deviceType);
        var state = State(Plug(), deviceType);

        device.Channels.Should().ContainSingle().Which.Index.Should().Be(1);
        new object?[] { device.PowerWatts, device.VoltageVolts, device.CurrentAmperes, device.EnergyKWh }
            .Should().AllSatisfy(member => member.Should().BeNull());
        state.Channels.Should().ContainSingle().Which.IsOn.Should().BeTrue();
        state.Power.Should().BeNull();
    }

    private const string LevelJson = """{"0":127,"2":1,"3":254,"65531":[0]}""";

    private static DeviceCommand Brightness(int channel, double percent) =>
        new(DeviceType.Outlet, [DeviceCommandValue.Number(CanonicalPropertyKey.Format("outlet", channel, "brightness"), percent)]);

    [Fact]
    public void A_dimmable_plug_declares_a_brightness_member_with_the_range_of_its_level_control()
    {
        var clusters = Plug((Level, """{"0":127,"2":26,"3":228}"""));

        var channel = Discover(clusters, DimmablePlugType).Channels.Should().ContainSingle().Subject;

        var member = channel.Members.Should().ContainSingle().Subject;
        (member.Member, member.IsControllable, member.MinValue, member.MaxValue).Should().Be(("brightness", true, 10d, 90d));
        channel.ToChannelDeclaration().Members!.Select(m => m.Member).Should().Equal("isOn", "brightness");
        State(clusters, DimmablePlugType).Channels.Single().Brightness.Should().Be(50);
    }

    [Fact]
    public void A_plug_without_the_dimmable_type_or_without_level_control_declares_no_brightness()
    {
        Discover(Plug((Level, LevelJson)), PlugType).Channels.Single().Members.Should().BeNull();
        Discover(Plug(), DimmablePlugType).Channels.Single().Members.Should().BeNull();
        State(Plug((Level, LevelJson)), PlugType).Channels.Single().Brightness.Should().BeNull();
    }

    [Fact]
    public void A_brightness_write_converts_percent_to_a_level_and_zero_switches_off()
    {
        var clusters = Plug((Level, LevelJson));

        MatterCommandTranslator.Translate(Brightness(1, 50), clusters, deviceTypeId: DimmablePlugType)
            .Should().ContainSingle().Which.Should().Match<MatterCommandTranslator.ClusterWrite>(
                write => write.ClusterId == Level && write.ValueJson == "127");
        MatterCommandTranslator.Translate(Brightness(1, 0), clusters, deviceTypeId: DimmablePlugType)
            .Should().ContainSingle().Which.ClusterId.Should().Be(OnOff);
    }

    [Theory]
    [InlineData(101)]
    [InlineData(-1)]
    public void A_brightness_outside_the_percent_range_is_refused(double percent)
    {
        var act = () => MatterCommandTranslator.Translate(
            Brightness(1, percent), Plug((Level, LevelJson)), deviceTypeId: DimmablePlugType);

        act.Should().Throw<MatterCommandNotTranslatableException>();
    }

    [Fact]
    public void A_brightness_outside_the_range_the_device_serves_is_refused()
    {
        var clusters = Plug((Level, """{"0":127,"2":26,"3":228}"""));

        var act = () => MatterCommandTranslator.Translate(Brightness(1, 95), clusters, deviceTypeId: DimmablePlugType);

        act.Should().Throw<MatterCommandNotTranslatableException>();
    }

    [Fact]
    public void A_brightness_write_to_a_plug_without_the_member_or_to_another_channel_is_refused()
    {
        var plain = () => MatterCommandTranslator.Translate(Brightness(1, 50), Plug(), deviceTypeId: PlugType);
        var other = () => MatterCommandTranslator.Translate(
            Brightness(2, 50), Plug((Level, LevelJson)), deviceTypeId: DimmablePlugType);

        plain.Should().Throw<MatterCommandNotTranslatableException>();
        other.Should().Throw<MatterCommandNotTranslatableException>();
    }

    [Fact]
    public async Task Dimmable_plugs_of_one_strip_each_declare_brightness_and_a_write_reaches_that_endpoint()
    {
        var h = MatterStateHarness.Create();
        Parts(h, 1, 2);
        Endpoint(h, 1, DimmablePlugType, (OnOff, OnJson), (Level, LevelJson));
        Endpoint(h, 2, PlugType, (OnOff, OnJson));
        await Discover(h);
        h.Adapter.InvokeRequests.Clear();

        var strip = h.Sink.Discovered.Should().ContainSingle().Which.Should().BeOfType<DiscoveredOutletDevice>().Subject;
        strip.Channels.Single(c => c.Index == 1).Members.Should().ContainSingle();
        strip.Channels.Single(c => c.Index == 2).Members.Should().BeNull();
        h.Sink.TypedStates.Last(s => s.SourceId == Source(1)).State.Should().BeOfType<OutletDevice>().Subject
            .Channels.Single(c => c.Index == 1).Brightness.Should().Be(50);

        await h.Plugin.SendDeviceCommandAsync(Source(1), Brightness(1, 20), CancellationToken.None);
        h.Adapter.WriteRequests.Should().ContainSingle().Which.EndpointId.Should().Be((ushort)1);

        var refused = async () => await h.Plugin.SendDeviceCommandAsync(Source(1), Brightness(2, 20), CancellationToken.None);
        await refused.Should().ThrowAsync<MatterCommandNotTranslatableException>();
    }

    [Fact]
    public void A_plug_that_serves_power_and_energy_reports_them_in_canonical_units()
    {
        var clusters = Plug((Epm, EpmJson), (Eem, EemJson));

        var device = Discover(clusters);
        var state = State(clusters);

        new object?[] { device.PowerWatts, device.VoltageVolts, device.CurrentAmperes, device.EnergyKWh }
            .Should().NotContainNulls();
        state.Power!.Power.Should().Be(100);
        state.Power.Voltage.Should().Be(230);
        state.Power.Current.Should().BeApproximately(0.435, 1e-9);
        state.Power.Energy.Should().Be(5500, "the outlet's energy member is in watt-hours");
    }

    [Fact]
    public void Energy_is_declared_only_when_the_device_serves_the_imported_counter()
    {
        var device = Discover(Plug((Epm, EpmJson), (Eem, EemWithoutImportedJson)));

        device.PowerWatts.Should().NotBeNull();
        device.EnergyKWh.Should().BeNull();
        State(Plug((Eem, EemWithoutImportedJson))).Power.Should().BeNull();
    }

    [Fact]
    public void The_readings_a_plug_declares_are_not_left_as_unmapped_properties()
    {
        Discover(Plug((Epm, EpmJson), (Eem, EemJson))).UnmappedProperties.Should().BeNullOrEmpty();
    }

    [Fact]
    public void A_toggle_of_the_channel_writes_on_off_to_the_plug()
    {
        var writes = MatterCommandTranslator.Translate(Toggle("outlet", 1, false), Plug());

        writes.Should().ContainSingle().Which.Should().Match<MatterCommandTranslator.ClusterWrite>(
            write => write.ClusterId == OnOff && write.ValueJson == "false");
    }

    [Fact]
    public async Task A_plug_beside_an_electrical_sensor_endpoint_takes_its_readings_and_retires_the_sensor_source()
    {
        var h = MatterStateHarness.Create();
        Parts(h, 1, 2);
        Endpoint(h, 1, PlugType, (OnOff, OnJson));
        Endpoint(h, 2, ElectricalSensorType, (Epm, EpmJson), (Eem, EemJson));

        await Discover(h);

        var outlet = h.Sink.Discovered.Should().ContainSingle().Which.Should().BeOfType<DiscoveredOutletDevice>().Subject;
        outlet.SourceId.Should().Be(Source(1));
        new object?[] { outlet.PowerWatts, outlet.VoltageVolts, outlet.CurrentAmperes, outlet.EnergyKWh }.Should().NotContainNulls();
        outlet.Replacements!.Select(r => r.OldSourceId).Should().Equal(Source(2));
        var state = h.Sink.TypedStates.Last(s => s.SourceId == Source(1)).State.Should().BeOfType<OutletDevice>().Subject;
        state.Power!.Power.Should().Be(100);
        state.Power.Energy.Should().Be(5500);
    }

    [Fact]
    public async Task A_report_from_the_electrical_sensor_endpoint_updates_the_outlet_that_shows_it()
    {
        var h = MatterStateHarness.Create();
        Parts(h, 1, 2);
        Endpoint(h, 1, PlugType, (OnOff, OnJson));
        Endpoint(h, 2, ElectricalSensorType, (Epm, EpmJson));
        await Discover(h);
        h.Sink.TypedStates.Clear();

        await h.DeliverSubscribeEventAsync(NodeId, 2, Epm, 8, "250000");

        h.Sink.TypedStates.Select(s => s.SourceId).Should().NotBeEmpty().And.OnlyContain(id => id == Source(1));
        h.Sink.TypedStates.Last().State.Should().BeOfType<OutletDevice>().Which.Power!.Power.Should().Be(250);
    }

    [Fact]
    public async Task A_sensor_endpoint_whose_energy_counter_is_not_served_does_not_join_the_outlet()
    {
        var h = MatterStateHarness.Create();
        Parts(h, 1, 2);
        Endpoint(h, 1, PlugType, (OnOff, OnJson));
        Endpoint(h, 2, ElectricalSensorType, (Eem, EemWithoutImportedJson));

        await Discover(h);

        h.Sink.Discovered.OfType<DiscoveredOutletDevice>().Should().ContainSingle().Which.EnergyKWh.Should().BeNull();
    }

    [Fact]
    public async Task Plugs_of_one_node_fold_into_one_outlet_with_a_channel_per_endpoint_and_per_socket_power()
    {
        var h = MatterStateHarness.Create();
        Parts(h, 1, 2, 3);
        Endpoint(h, 1, PlugType, (OnOff, OnJson), (Epm, EpmJson));
        Endpoint(h, 2, PlugType, (OnOff, """{"0":false}"""), (Epm, """{"4":230000,"5":100,"8":40000}"""));
        Endpoint(h, 3, PlugType, (OnOff, OnJson));

        await Discover(h);

        var strip = h.Sink.Discovered.Should().ContainSingle().Which.Should().BeOfType<DiscoveredOutletDevice>().Subject;
        strip.SourceId.Should().Be(Source(1));
        strip.Channels.Select(c => c.Index).Should().Equal(1, 2, 3);
        strip.PowerWatts.Should().BeNull("a power reading belongs to one socket, not to the strip");

        var state = h.Sink.TypedStates.Last(s => s.SourceId == Source(1)).State.Should().BeOfType<OutletDevice>().Subject;
        state.Power.Should().BeNull();
        state.Channels.Select(c => (c.Index, c.IsOn)).Should().Equal((1, true), (2, false), (3, true));
        state.Channels[0].Power!.Power.Should().Be(100);
        state.Channels[1].Power!.Power.Should().Be(40);
        state.Channels[2].Power.Should().BeNull("this socket serves no metering");
    }

    [Fact]
    public async Task A_toggle_of_a_strip_channel_reaches_on_off_on_that_endpoint()
    {
        var h = MatterStateHarness.Create();
        Parts(h, 1, 2);
        Endpoint(h, 1, PlugType, (OnOff, OnJson));
        Endpoint(h, 2, PlugType, (OnOff, OnJson));
        await Discover(h);
        h.Adapter.InvokeRequests.Clear();

        await h.Plugin.SendDeviceCommandAsync(Source(1), Toggle("outlet", 2, false), CancellationToken.None);

        var invoke = h.Adapter.InvokeRequests.Should().ContainSingle().Subject;
        (invoke.EndpointId, invoke.ClusterId).Should().Be(((ushort)2, OnOff));
        h.Adapter.WriteRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task A_plug_alone_still_toggles_through_its_single_channel()
    {
        var h = MatterStateHarness.Create();
        Parts(h, 4);
        Endpoint(h, 4, PlugType, (OnOff, OnJson));
        await Discover(h);
        h.Adapter.InvokeRequests.Clear();

        await h.Plugin.SendDeviceCommandAsync(Source(4), Toggle("outlet", 1, false), CancellationToken.None);

        var invoke = h.Adapter.InvokeRequests.Should().ContainSingle().Subject;
        (invoke.EndpointId, invoke.ClusterId).Should().Be(((ushort)4, OnOff));
    }

    [Fact]
    public async Task A_plug_and_a_switch_on_one_node_fold_into_one_outlet()
    {
        var h = MatterStateHarness.Create();
        Parts(h, 1, 2);
        Endpoint(h, 1, MatterClusterMapper.DeviceTypeMountedOnOffControl, (OnOff, OnJson));
        Endpoint(h, 2, PlugType, (OnOff, OnJson), (Epm, EpmJson));

        await Discover(h);

        var strip = h.Sink.Discovered.Should().ContainSingle().Which.Should().BeOfType<DiscoveredOutletDevice>().Subject;
        strip.SourceId.Should().Be(Source(1));
        strip.Channels.Select(c => c.Index).Should().Equal(1, 2);
        var state = h.Sink.TypedStates.Last(s => s.SourceId == Source(1)).State.Should().BeOfType<OutletDevice>().Subject;
        state.Channels[1].Power!.Power.Should().Be(100);
    }

    [Fact]
    public async Task A_stored_switch_strip_of_plugs_is_republished_as_an_outlet_strip_at_the_same_source()
    {
        var h = MatterStateHarness.Create();
        Parts(h, 1, 2);
        Endpoint(h, 1, MatterClusterMapper.DeviceTypeMountedOnOffControl, (OnOff, OnJson));
        Endpoint(h, 2, MatterClusterMapper.DeviceTypeMountedOnOffControl, (OnOff, OnJson));
        await Discover(h);
        var before = h.Sink.Discovered.OfType<DiscoveredSwitchDevice>().Should().ContainSingle().Subject;

        Endpoint(h, 1, PlugType, (OnOff, OnJson));
        Endpoint(h, 2, PlugType, (OnOff, OnJson));
        h.Sink.Discovered.Clear();
        await Discover(h);

        var after = h.Sink.Discovered.Should().ContainSingle().Which.Should().BeOfType<DiscoveredOutletDevice>().Subject;
        after.SourceId.Should().Be(before.SourceId);
        after.Channels.Select(c => c.Index).Should().Equal(before.Channels.Select(c => c.Index));
        (after.Replacements ?? []).Select(r => (r.OldSourceId, r.OldChannelNumber, r.NewChannelNumber))
            .Should().BeEquivalentTo((before.Replacements ?? []).Select(r => (r.OldSourceId, r.OldChannelNumber, r.NewChannelNumber)));
    }

    [Fact]
    public async Task A_meter_that_serves_only_active_power_declares_and_shows_only_power_and_still_joins()
    {
        const string powerOnly = """{"8":100000}""";
        var clusters = Plug((Epm, powerOnly));
        var device = Discover(clusters);
        device.PowerWatts.Should().NotBeNull();
        device.VoltageVolts.Should().BeNull();
        device.CurrentAmperes.Should().BeNull();
        State(clusters).Power!.Voltage.Should().BeNull();
        var sensor = MatterClusterMapper.Map(SourceId, "S", new Dictionary<uint, string> { [Epm] = powerOnly })
            .Should().BeOfType<DiscoveredSensorDevice>().Subject;
        sensor.Voltage.Should().BeNull();
        sensor.Current.Should().BeNull();

        var h = MatterStateHarness.Create();
        Parts(h, 1, 2);
        Endpoint(h, 1, PlugType, (OnOff, OnJson));
        Endpoint(h, 2, ElectricalSensorType, (Epm, powerOnly));
        await Discover(h);
        h.Sink.Discovered.Should().ContainSingle().Which.Should().BeOfType<DiscoveredOutletDevice>()
            .Which.PowerWatts.Should().NotBeNull();
    }

    [Fact]
    public async Task A_plug_stored_before_the_outlet_mapping_is_published_as_an_outlet_on_the_first_reconnect()
    {
        var first = MatterStateHarness.Create();
        Parts(first, 1);
        Endpoint(first, 1, PlugType, (OnOff, OnJson), (Epm, EpmJson));
        var node = first.MakeNode(NodeId);
        await first.Plugin.FabricStore.SaveNodeAsync(node, CancellationToken.None);
        await first.Plugin.EmitDiscoveryForNodeAsync(node, "Node", CancellationToken.None);
        first.Sink.Discovered.Clear();

        await first.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);

        var outlet = first.Sink.Discovered.Should().ContainSingle().Which.Should().BeOfType<DiscoveredOutletDevice>().Subject;
        outlet.SourceId.Should().Be(Source(1));
        outlet.PowerWatts.Should().NotBeNull();
    }

    [Fact]
    public async Task A_stored_plug_whose_sensor_endpoint_now_joins_it_is_walked_again_on_reconnect()
    {
        var h = MatterStateHarness.Create();
        Parts(h, 1, 2);
        Endpoint(h, 1, PlugType, (OnOff, OnJson));
        Endpoint(h, 2, ElectricalSensorType, (Epm, EpmJson));
        var node = h.MakeNode(NodeId);
        await h.Plugin.FabricStore.SaveNodeAsync(node, CancellationToken.None);
        await h.Plugin.EmitDiscoveryForNodeAsync(node, "Node", CancellationToken.None);
        await h.Plugin.FabricStore.UpdateNodeAsync(
            NodeId,
            stored => stored with
            {
                Compositions = null,
                CompositionBuild = null,
                Endpoints = [1, 2],
                EndpointInterviews = (stored.EndpointInterviews ?? []).Append(
                    new StoredEndpointInterview(2, [ElectricalSensorType], [Descriptor, Epm])).ToArray(),
            },
            createIfNeverHere: node);
        var sink = new CapturingDeviceEventSink();
        var restarted = MatterStateHarness.RestartOver(h, sink);

        await MatterPluginTestSeam.RunSessionEstablishedReEmit(
            restarted.Plugin, MatterPluginTestSeam.SessionEpoch(restarted.Plugin), CancellationToken.None);

        sink.Discovered.OfType<DiscoveredOutletDevice>().Should().ContainSingle()
            .Which.PowerWatts.Should().NotBeNull();
    }

    [Fact]
    public void Brightness_at_the_top_of_the_range_never_writes_above_MaxLevel()
    {
        var clusters = new Dictionary<uint, string> { [MatterClusterMapper.ClusterLevelControl] = """{"0":100,"2":1,"3":200}""" };
        var (_, max) = MatterOutletBrightness.Range(clusters);

        var write = MatterOutletBrightness.Write(MatterClusterMapper.DeviceTypeDimmablePlugInUnit, clusters, max).Single();

        int.Parse(write.ValueJson).Should().BeLessThanOrEqualTo(200);
    }
}
