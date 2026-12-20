using AwesomeAssertions;
using Reeve.Contracts.Devices.Canonical;
using Reeve.PluginAbstractions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterComposedEndpointBatteryTests
{
    private const uint Descriptor = MatterClusterMapper.ClusterDescriptor;
    private const uint PowerSource = MatterClusterMapper.ClusterPowerSource;
    private const uint BooleanState = MatterClusterMapper.ClusterBooleanState;
    private const uint Identify = 0x0003;

    private const int RootNodeDt = 22;
    private const int ContactSensorDt = 21;
    private const int PowerSourceDt = 17;
    private const int TemperatureSensorDt = 770;
    private const uint TemperatureMeasurement = MatterClusterMapper.ClusterTemperatureMeasurement;
    private static readonly WorkloadInstanceRef Instance =
        new(Guid.Parse("11111111-2222-3333-4444-555555555555"), MatterPlugin.AdapterWorkloadId);

    private static async Task<MatterStateHarness> DiscoverSensorWithBatteryEndpointAsync(ulong nodeId, string endpointList)
    {
        var harness = MatterStateHarness.Create();
        harness.Adapter.SetClusterForEndpoint(0, Descriptor,
            $$"""{"0":[{"0":{{RootNodeDt}},"1":5}],"1":[62,31,52,101,63,51,60,48,40,{{Descriptor}}],"2":[],"3":[2,1]}""");
        harness.Adapter.SetClusterForEndpoint(1, Descriptor,
            $$"""{"0":[{"0":{{ContactSensorDt}},"1":2}],"1":[{{BooleanState}},{{Identify}},{{Descriptor}}],"2":[],"3":[]}""");
        harness.Adapter.SetClusterForEndpoint(1, BooleanState, """{"0": false}""");
        harness.Adapter.SetClusterForEndpoint(2, Descriptor,
            $$"""{"0":[{"0":{{PowerSourceDt}},"1":1}],"1":[{{PowerSource}},{{Descriptor}}],"2":[],"3":[]}""");
        harness.Adapter.SetClusterForEndpoint(2, PowerSource,
            $$"""{"0":1,"1":0,"2":"Battery","11":3000,"12":200,"14":0,"15":false,"16":1,"31":{{endpointList}},"65532":2}""");

        await harness.Plugin.EmitDiscoveryForNodeAsync(harness.MakeNode(nodeId), "Door Sensor", CancellationToken.None);
        return harness;
    }

    [Theory]
    [InlineData("[1,2]")]
    [InlineData("[]")]
    [InlineData("[2]")]
    public async Task A_contact_sensor_with_its_battery_on_a_separate_power_source_endpoint_is_one_device_with_the_battery(
        string endpointList)
    {
        const ulong nodeId = 300UL;
        var harness = await DiscoverSensorWithBatteryEndpointAsync(nodeId, endpointList);

        harness.Sink.Discovered.Should().ContainSingle(
            "the sensor and its power source endpoint are one product, so Reeve shows one device");
        var sensor = harness.Sink.Discovered.Single()
            .Should().BeOfType<DiscoveredSensorDevice>().Subject;
        sensor.SourceId.Should().Be($"{nodeId}:1");
        sensor.ContactOpen.Should().NotBeNull();
        sensor.BatteryLevel.Should().NotBeNull("the battery of the node belongs to its only device");
        sensor.BatteryLow.Should().NotBeNull("the battery charge level of the node belongs to its only device");
    }

    private static void AddTemperatureSensorOnEndpointThree(MatterStateHarness harness)
    {
        harness.Adapter.SetClusterForEndpoint(0, Descriptor,
            $$"""{"0":[{"0":{{RootNodeDt}},"1":5}],"1":[62,31,52,101,63,51,60,48,40,{{Descriptor}}],"2":[],"3":[3,2,1]}""");
        harness.Adapter.SetClusterForEndpoint(3, Descriptor,
            $$"""{"0":[{"0":{{TemperatureSensorDt}},"1":2}],"1":[{{TemperatureMeasurement}},{{Descriptor}}],"2":[],"3":[]}""");
        harness.Adapter.SetClusterForEndpoint(3, TemperatureMeasurement, """{"0": 2150}""");
    }

    private static void AddContactSensorOnEndpointThree(MatterStateHarness harness)
    {
        harness.Adapter.SetClusterForEndpoint(0, Descriptor,
            $$"""{"0":[{"0":{{RootNodeDt}},"1":5}],"1":[62,31,52,101,63,51,60,48,40,{{Descriptor}}],"2":[],"3":[3,2,1]}""");
        harness.Adapter.SetClusterForEndpoint(3, Descriptor,
            $$"""{"0":[{"0":{{ContactSensorDt}},"1":2}],"1":[{{BooleanState}},{{Descriptor}}],"2":[],"3":[]}""");
        harness.Adapter.SetClusterForEndpoint(3, BooleanState, """{"0": false}""");
    }

    private static async Task<MatterStateHarness> DiscoverTwoSensorsAsync(ulong nodeId, string endpointList)
    {
        var harness = MatterStateHarness.Create();
        harness.Adapter.SetClusterForEndpoint(1, Descriptor,
            $$"""{"0":[{"0":{{ContactSensorDt}},"1":2}],"1":[{{BooleanState}},{{Identify}},{{Descriptor}}],"2":[],"3":[]}""");
        harness.Adapter.SetClusterForEndpoint(1, BooleanState, """{"0": false}""");
        harness.Adapter.SetClusterForEndpoint(2, Descriptor,
            $$"""{"0":[{"0":{{PowerSourceDt}},"1":1}],"1":[{{PowerSource}},{{Descriptor}}],"2":[],"3":[]}""");
        harness.Adapter.SetClusterForEndpoint(2, PowerSource,
            $$"""{"0":1,"1":0,"2":"Battery","11":3000,"12":200,"14":0,"15":false,"16":1,"31":{{endpointList}},"65532":2}""");
        AddContactSensorOnEndpointThree(harness);
        await harness.Plugin.EmitDiscoveryForNodeAsync(harness.MakeNode(nodeId), "Combo Sensor", CancellationToken.None);
        return harness;
    }

    private static bool CarriesBattery(MatterStateHarness harness, string sourceId) =>
        harness.Sink.Discovered.Last(d => d.SourceId == sourceId) switch
        {
            DiscoveredSensorDevice sensor => sensor.BatteryLevel is not null,
            _ => throw new InvalidOperationException("not a sensor"),
        };

    [Fact]
    public async Task A_power_source_naming_one_application_endpoint_gives_the_battery_to_that_endpoint_only()
    {
        const ulong nodeId = 301UL;
        var harness = await DiscoverTwoSensorsAsync(nodeId, "[1,2]");

        harness.Sink.Discovered.Select(d => d.SourceId).Distinct()
            .Should().BeEquivalentTo([$"{nodeId}:1", $"{nodeId}:3"]);
        CarriesBattery(harness, $"{nodeId}:1").Should().BeTrue();
        CarriesBattery(harness, $"{nodeId}:3").Should().BeFalse();
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("[2]")]
    public async Task A_power_source_naming_no_application_endpoint_powers_the_whole_node(string endpointList)
    {
        const ulong nodeId = 302UL;
        var harness = await DiscoverTwoSensorsAsync(nodeId, endpointList);

        CarriesBattery(harness, $"{nodeId}:1").Should().BeTrue();
        CarriesBattery(harness, $"{nodeId}:3").Should().BeTrue();
    }

    [Fact]
    public async Task A_power_source_report_from_the_power_source_endpoint_updates_the_battery_of_the_sensor()
    {
        const ulong nodeId = 303UL;
        var harness = await DiscoverSensorWithBatteryEndpointAsync(nodeId, "[2]");

        harness.Sink.TypedStates.Clear();
        await harness.DeliverSubscribeEventAsync(nodeId, endpointId: 2, PowerSource, attribute: 12, valueJson: "150");

        harness.Sink.TypedStates.Should().ContainSingle(s => s.SourceId == $"{nodeId}:1")
            .Which.State.Should().BeOfType<SensorDevice>()
            .Which.BatteryLevel.Should().Be(75.0);
        harness.Sink.TypedStates.Should().NotContain(s => s.SourceId == $"{nodeId}:2");
    }

    [Fact]
    public async Task The_battery_routing_from_the_power_source_endpoint_survives_a_restart_from_a_checkpoint()
    {
        const ulong nodeId = 304UL;
        var owner = await DiscoverSensorWithBatteryEndpointAsync(nodeId, "[2]");
        var checkpoint = await owner.Plugin.CreateCheckpointAsync(Instance, CancellationToken.None);
        checkpoint.Should().NotBeNull();

        var restarted = MatterStateHarness.Create();
        await restarted.Plugin.FabricStore.SaveNodeAsync(restarted.MakeNode(nodeId), CancellationToken.None);
        await restarted.Plugin.RestoreCheckpointAsync(Instance, checkpoint!.Json, CancellationToken.None);
        restarted.Sink.TypedStates.Clear();
        await restarted.DeliverSubscribeEventAsync(nodeId, endpointId: 2, PowerSource, attribute: 12, valueJson: "100");

        restarted.Sink.TypedStates.Should().ContainSingle(s => s.SourceId == $"{nodeId}:1")
            .Which.State.Should().BeOfType<SensorDevice>()
            .Which.BatteryLevel.Should().Be(50.0);
    }

    [Fact]
    public async Task A_checkpoint_of_an_endpoint_zero_battery_routes_endpoint_zero_reports_after_a_restart()
    {
        const ulong nodeId = 305UL;
        var harness = MatterStateHarness.Create();
        harness.Adapter.SetClusterForEndpoint(0, Descriptor,
            $$"""{"0":[{"0":{{RootNodeDt}},"1":1}],"1":[{{Descriptor}},{{PowerSource}}],"3":[1]}""");
        harness.Adapter.SetClusterForEndpoint(0, PowerSource, """{"12": 200, "14": 0}""");
        harness.Adapter.SetClusterForEndpoint(1, Descriptor,
            $$"""{"0":[{"0":{{ContactSensorDt}},"1":1}],"1":[{{BooleanState}},{{Descriptor}}]}""");
        harness.Adapter.SetClusterForEndpoint(1, BooleanState, """{"0": false}""");
        await harness.Plugin.EmitDiscoveryForNodeAsync(harness.MakeNode(nodeId), "Door Sensor", CancellationToken.None);
        var checkpoint = await harness.Plugin.CreateCheckpointAsync(Instance, CancellationToken.None);

        var restarted = MatterStateHarness.Create();
        await restarted.Plugin.RestoreCheckpointAsync(Instance, checkpoint!.Json, CancellationToken.None);
        restarted.Sink.TypedStates.Clear();
        await restarted.DeliverSubscribeEventAsync(nodeId, endpointId: 0, PowerSource, attribute: 12, valueJson: "100");

        restarted.Sink.TypedStates.Should().ContainSingle(s => s.SourceId == $"{nodeId}:1");
    }

    [Fact]
    public async Task A_reconnect_from_the_stored_interviews_keeps_one_device_with_the_battery_and_its_routing()
    {
        const ulong nodeId = 306UL;
        var harness = await DiscoverSensorWithBatteryEndpointAsync(nodeId, "[2]");
        MatterPluginTestSeam.ClearNodeBatteryTargets(harness.Plugin);
        harness.Sink.Discovered.Clear();
        harness.Sink.TypedStates.Clear();

        await harness.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);

        MatterPluginTestSeam.NodeBatteryTargets(harness.Plugin, nodeId).Should().BeEquivalentTo([$"{nodeId}:1"]);
        harness.Sink.Discovered.Select(d => d.SourceId).Distinct().Should().BeEquivalentTo([$"{nodeId}:1"]);
        CarriesBattery(harness, $"{nodeId}:1").Should().BeTrue();

        await harness.DeliverSubscribeEventAsync(nodeId, endpointId: 2, PowerSource, attribute: 12, valueJson: "150");
        harness.Sink.TypedStates.Should().Contain(s => s.SourceId == $"{nodeId}:1")
            .Which.State.Should().BeOfType<SensorDevice>().Which.BatteryLevel.Should().Be(75.0);
    }

    [Fact]
    public async Task The_endpoint_view_shows_the_power_source_endpoint_as_a_power_source_with_its_values()
    {
        const ulong nodeId = 307UL;
        var harness = await DiscoverSensorWithBatteryEndpointAsync(nodeId, "[2]");

        var payload = (await harness.Plugin.BuildViewAsync(MatterEndpointView.ViewId, CancellationToken.None))!.Payload;

        var ep2 = payload[payload.IndexOf("### ep2", StringComparison.Ordinal)..];
        ep2.Should().Contain("**power-source**").And.Contain("a power source of this node's devices");
        ep2.Should().Contain("Bat percent remaining");
    }

    private const string WiredPowerSourceJson = """{"0":1,"1":0,"2":"Mains","5":230000,"31":[]}""";

    private static StoredNode LegacyNodeWithPowerSourceDevice(MatterStateHarness harness, ulong nodeId) =>
        harness.MakeNode(nodeId) with
        {
            Endpoints = [1, 2],
            EndpointInterviews =
            [
                new(1, [ContactSensorDt], [BooleanState, Identify, Descriptor]),
                new(2, [PowerSourceDt], [PowerSource, Descriptor]),
            ],
        };

    private static async Task<MatterStateHarness> LegacyStoredNodeAsync(ulong nodeId, string powerSourceJson)
    {
        var harness = MatterStateHarness.Create();
        harness.Adapter.SetClusterForEndpoint(1, BooleanState, """{"0": false}""");
        harness.Adapter.SetClusterForEndpoint(2, PowerSource, powerSourceJson);
        MatterPluginTestSeam.SeedAccumulatorCluster(harness.Plugin, $"{nodeId}:1", BooleanState, """{"0": false}""");
        MatterPluginTestSeam.SeedAccumulatorCluster(harness.Plugin, $"{nodeId}:2", PowerSource, powerSourceJson);
        await harness.Plugin.FabricStore.SaveNodeAsync(LegacyNodeWithPowerSourceDevice(harness, nodeId), CancellationToken.None);
        return harness;
    }

    [Fact]
    public async Task A_wired_power_source_endpoint_is_not_a_device_and_the_node_is_not_a_battery_node()
    {
        const ulong nodeId = 310UL;
        var harness = MatterStateHarness.Create();
        harness.Adapter.SetClusterForEndpoint(0, Descriptor,
            $$"""{"0":[{"0":{{RootNodeDt}},"1":5}],"1":[{{Descriptor}}],"2":[],"3":[2,1]}""");
        harness.Adapter.SetClusterForEndpoint(1, Descriptor,
            $$"""{"0":[{"0":{{ContactSensorDt}},"1":2}],"1":[{{BooleanState}},{{Descriptor}}],"2":[],"3":[]}""");
        harness.Adapter.SetClusterForEndpoint(1, BooleanState, """{"0": false}""");
        harness.Adapter.SetClusterForEndpoint(2, Descriptor,
            $$"""{"0":[{"0":{{PowerSourceDt}},"1":1}],"1":[{{PowerSource}},{{Descriptor}}],"2":[],"3":[]}""");
        harness.Adapter.SetClusterForEndpoint(2, PowerSource, WiredPowerSourceJson);

        await harness.Plugin.EmitDiscoveryForNodeAsync(harness.MakeNode(nodeId), "Wired Sensor", CancellationToken.None);

        harness.Sink.Discovered.Select(d => d.SourceId).Distinct().Should().BeEquivalentTo([$"{nodeId}:1"]);
        harness.Sink.Discovered.Single().Should().BeOfType<DiscoveredSensorDevice>()
            .Which.BatteryLevel.Should().BeNull();
        MatterPluginTestSeam.NodeBatteryTargets(harness.Plugin, nodeId).Should().BeNull();
    }

    [Theory]
    [InlineData(WiredPowerSourceJson)]
    [InlineData("""{"0":1,"1":0,"2":"Battery","12":200,"14":0,"31":[]}""")]
    public async Task A_node_stored_by_an_older_build_with_its_power_source_as_a_device_settles_on_reconnect(string powerSourceJson)
    {
        const ulong nodeId = 311UL;
        var harness = await LegacyStoredNodeAsync(nodeId, powerSourceJson);

        await harness.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);

        MatterPluginTestSeam.StoredNodesInterviewed(harness.Plugin).Should().BeTrue(
            "a live read that shows no battery, or a battery that is established, settles the node");
        harness.Sink.Removed.Should().Contain($"{nodeId}:2");
        harness.Sink.Discovered.Select(d => d.SourceId).Distinct().Should().NotContain($"{nodeId}:2");
    }

    [Fact]
    public async Task A_battery_naming_an_endpoint_that_was_not_read_never_widens_to_the_other_endpoints()
    {
        const ulong nodeId = 312UL;
        var harness = MatterStateHarness.Create();
        harness.Adapter.SetClusterForEndpoint(2, Descriptor,
            $$"""{"0":[{"0":{{PowerSourceDt}},"1":1}],"1":[{{PowerSource}},{{Descriptor}}],"2":[],"3":[]}""");
        harness.Adapter.SetClusterForEndpoint(2, PowerSource,
            """{"0":1,"1":0,"2":"Battery","12":200,"14":0,"31":[1,2]}""");
        AddTemperatureSensorOnEndpointThree(harness);

        await harness.Plugin.EmitDiscoveryForNodeAsync(harness.MakeNode(nodeId), "Partial", CancellationToken.None);

        CarriesBattery(harness, $"{nodeId}:3").Should().BeFalse();
    }

    [Fact]
    public async Task The_power_source_with_the_lowest_order_supplies_the_battery()
    {
        const ulong nodeId = 313UL;
        var harness = MatterStateHarness.Create();
        harness.Adapter.SetClusterForEndpoint(0, Descriptor,
            $$"""{"0":[{"0":{{RootNodeDt}},"1":5}],"1":[{{Descriptor}}],"2":[],"3":[4,3,2,1]}""");
        harness.Adapter.SetClusterForEndpoint(1, Descriptor,
            $$"""{"0":[{"0":{{ContactSensorDt}},"1":2}],"1":[{{BooleanState}},{{Descriptor}}],"2":[],"3":[]}""");
        harness.Adapter.SetClusterForEndpoint(1, BooleanState, """{"0": false}""");
        foreach (var (endpoint, order, percent) in new[] { (2, 1, 100), (3, 0, 180) })
        {
            harness.Adapter.SetClusterForEndpoint((ushort)endpoint, Descriptor,
                $$"""{"0":[{"0":{{PowerSourceDt}},"1":1}],"1":[{{PowerSource}},{{Descriptor}}],"2":[],"3":[]}""");
            harness.Adapter.SetClusterForEndpoint((ushort)endpoint, PowerSource,
                $$"""{"0":1,"1":{{order}},"2":"Battery","12":{{percent}},"14":0,"31":[]}""");
        }
        harness.Adapter.SetClusterForEndpoint(4, Descriptor,
            $$"""{"0":[{"0":{{PowerSourceDt}},"1":1}],"1":[{{PowerSource}},{{Descriptor}}],"2":[],"3":[]}""");
        harness.Adapter.SetClusterForEndpoint(4, PowerSource, WiredPowerSourceJson);

        await harness.Plugin.EmitDiscoveryForNodeAsync(harness.MakeNode(nodeId), "Two Batteries", CancellationToken.None);

        harness.Sink.TypedStates.Clear();
        await harness.DeliverSubscribeEventAsync(nodeId, endpointId: 3, PowerSource, attribute: 12, valueJson: "120");
        harness.Sink.TypedStates.Should().ContainSingle(s => s.SourceId == $"{nodeId}:1")
            .Which.State.Should().BeOfType<SensorDevice>().Which.BatteryLevel.Should().Be(60.0);
    }

    [Fact]
    public async Task A_bridge_with_its_aggregator_on_endpoint_one_keeps_every_child_as_it_was()
    {
        const ulong nodeId = 314UL;
        const int Aggregator = 14, BridgedNode = 19, OnOffLightDt = 256;
        var harness = MatterStateHarness.Create();
        harness.Adapter.SetClusterForEndpoint(0, Descriptor,
            $$"""{"0":[{"0":{{RootNodeDt}},"1":5}],"1":[{{Descriptor}}],"2":[],"3":[1,2,3,4]}""");
        harness.Adapter.SetClusterForEndpoint(1, Descriptor,
            $$"""{"0":[{"0":{{Aggregator}},"1":2}],"1":[{{Descriptor}}],"2":[],"3":[2,3,4]}""");
        harness.Adapter.SetClusterForEndpoint(2, Descriptor,
            $$"""{"0":[{"0":{{OnOffLightDt}},"1":2},{"0":{{BridgedNode}},"1":2}],"1":[{{MatterClusterMapper.ClusterOnOff}},{{Descriptor}}],"2":[],"3":[]}""");
        harness.Adapter.SetClusterForEndpoint(2, MatterClusterMapper.ClusterOnOff, """{"0": true}""");
        harness.Adapter.SetClusterForEndpoint(3, Descriptor,
            $$"""{"0":[{"0":{{BridgedNode}},"1":2},{"0":{{PowerSourceDt}},"1":1}],"1":[{{PowerSource}},{{Descriptor}}],"2":[],"3":[]}""");
        harness.Adapter.SetClusterForEndpoint(3, PowerSource, """{"0":1,"1":0,"2":"Battery","12":200,"14":0,"31":[]}""");
        AddTemperatureSensorOnEndpointFour(harness);

        await harness.Plugin.EmitDiscoveryForNodeAsync(harness.MakeNode(nodeId), "Bridge", CancellationToken.None);

        harness.Sink.Removed.Should().NotContain($"{nodeId}:3");
        harness.Sink.Discovered.Select(d => d.SourceId).Should().Contain($"{nodeId}:3");
        CarriesBattery(harness, $"{nodeId}:4").Should().BeFalse("a bridge has no battery source of its own");
        MatterPluginTestSeam.NodeBatteryTargets(harness.Plugin, nodeId).Should().BeNull();
    }

    private static void AddTemperatureSensorOnEndpointFour(MatterStateHarness harness)
    {
        harness.Adapter.SetClusterForEndpoint(4, Descriptor,
            $$"""{"0":[{"0":{{TemperatureSensorDt}},"1":2}],"1":[{{TemperatureMeasurement}},{{Descriptor}}],"2":[],"3":[]}""");
        harness.Adapter.SetClusterForEndpoint(4, TemperatureMeasurement, """{"0": 2150}""");
    }

    [Fact]
    public async Task A_battery_source_endpoint_that_differs_from_the_remembered_one_is_healed_on_reconnect()
    {
        const ulong nodeId = 315UL;
        var harness = await DiscoverSensorWithBatteryEndpointAsync(nodeId, "[2]");
        var checkpoint = await harness.Plugin.CreateCheckpointAsync(Instance, CancellationToken.None);
        var olderBuild = System.Text.Json.Nodes.JsonNode.Parse(checkpoint!.Json)!.AsObject();
        olderBuild.Remove("batterySourceEndpoints");

        var restarted = MatterStateHarness.Create();
        restarted.Adapter.SetClusterForEndpoint(2, PowerSource,
            """{"0":1,"1":0,"2":"Battery","12":200,"14":0,"31":[2]}""");
        restarted.Adapter.SetClusterForEndpoint(1, BooleanState, """{"0": false}""");
        await restarted.Plugin.FabricStore.SaveNodeAsync(
            (await harness.Plugin.FabricStore.GetNodeAsync(nodeId))!, CancellationToken.None);
        await restarted.Plugin.RestoreCheckpointAsync(Instance, olderBuild.ToJsonString(), CancellationToken.None);
        await restarted.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);

        restarted.Sink.TypedStates.Clear();
        await restarted.DeliverSubscribeEventAsync(nodeId, endpointId: 2, PowerSource, attribute: 12, valueJson: "100");
        restarted.Sink.TypedStates.Should().ContainSingle(s => s.SourceId == $"{nodeId}:1");
    }

    [Fact]
    public async Task A_sleeping_battery_source_endpoint_of_a_stored_node_keeps_the_reconnect_open_until_it_answers()
    {
        const ulong nodeId = 316UL;
        var harness = MatterStateHarness.Create();
        harness.Adapter.SetClusterForEndpoint(1, BooleanState, """{"0": false}""");
        MatterPluginTestSeam.SeedAccumulatorCluster(harness.Plugin, $"{nodeId}:1", BooleanState, """{"0": false}""");
        MatterPluginTestSeam.SeedAccumulatorCluster(harness.Plugin, $"{nodeId}:2", PowerSource, """{"12":200,"14":0}""");
        await harness.Plugin.FabricStore.SaveNodeAsync(LegacyNodeWithPowerSourceDevice(harness, nodeId), CancellationToken.None);

        await harness.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);

        MatterPluginTestSeam.StoredNodesInterviewed(harness.Plugin).Should().BeFalse(
            "an endpoint that did not answer is not an endpoint without a battery");
        MatterPluginTestSeam.NodeBatteryTargets(harness.Plugin, nodeId).Should().BeNull();

        harness.Adapter.SetClusterForEndpoint(2, PowerSource, """{"0":1,"1":0,"12":200,"14":0,"31":[]}""");
        await harness.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);

        MatterPluginTestSeam.StoredNodesInterviewed(harness.Plugin).Should().BeTrue();
        MatterPluginTestSeam.NodeBatteryTargets(harness.Plugin, nodeId).Should().BeEquivalentTo([$"{nodeId}:1"]);
    }

    [Fact]
    public async Task An_older_builds_checkpoint_is_repointed_to_the_only_power_source_endpoint_without_reading_it()
    {
        const ulong nodeId = 317UL;
        var harness = await DiscoverSensorWithBatteryEndpointAsync(nodeId, "[2]");
        var checkpoint = await harness.Plugin.CreateCheckpointAsync(Instance, CancellationToken.None);
        var olderBuild = System.Text.Json.Nodes.JsonNode.Parse(checkpoint!.Json)!.AsObject();
        olderBuild.Remove("batterySourceEndpoints");

        var restarted = MatterStateHarness.Create();
        restarted.Adapter.SetClusterForEndpoint(1, BooleanState, """{"0": false}""");
        await restarted.Plugin.FabricStore.SaveNodeAsync(
            (await harness.Plugin.FabricStore.GetNodeAsync(nodeId))!, CancellationToken.None);
        await restarted.Plugin.RestoreCheckpointAsync(Instance, olderBuild.ToJsonString(), CancellationToken.None);
        await restarted.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);

        restarted.Sink.TypedStates.Clear();
        await restarted.DeliverSubscribeEventAsync(nodeId, endpointId: 2, PowerSource, attribute: 12, valueJson: "100");
        restarted.Sink.TypedStates.Should().ContainSingle(s => s.SourceId == $"{nodeId}:1");
    }

    [Fact]
    public async Task A_node_stored_with_its_power_source_as_an_application_endpoint_stops_polling_it_after_the_reconnect()
    {
        const ulong nodeId = 318UL;
        var harness = await LegacyStoredNodeAsync(nodeId, WiredPowerSourceJson);

        await harness.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);

        var stored = (await harness.Plugin.FabricStore.GetNodeAsync(nodeId))!;
        stored.Endpoints.Should().BeEquivalentTo(new ushort[] { 1 });
        harness.Sink.Removed.Where(id => id == $"{nodeId}:2").Should().HaveCount(1);

        await harness.Plugin.RefreshNodeStateAsync(stored, CancellationToken.None);
        MatterPluginTestSeam.AccumulatorSnapshot(harness.Plugin, $"{nodeId}:2").Should().BeEmpty();
    }

    private static void ConfigureSensorAndPowerSourceEndpoints(MatterStateHarness harness, bool powerSourceAnswers)
    {
        harness.Adapter.SetClusterForEndpoint(0, Descriptor,
            $$"""{"0":[{"0":{{RootNodeDt}},"1":5}],"1":[{{Descriptor}}],"2":[],"3":[2,1]}""");
        harness.Adapter.SetClusterForEndpoint(1, Descriptor,
            $$"""{"0":[{"0":{{ContactSensorDt}},"1":2}],"1":[{{BooleanState}},{{Descriptor}}],"2":[],"3":[]}""");
        harness.Adapter.SetClusterForEndpoint(1, BooleanState, """{"0": false}""");
        harness.Adapter.SetClusterForEndpoint(2, Descriptor,
            $$"""{"0":[{"0":{{PowerSourceDt}},"1":1}],"1":[{{PowerSource}},{{Descriptor}}],"2":[],"3":[]}""");
        if (powerSourceAnswers)
            harness.Adapter.SetClusterForEndpoint(2, PowerSource, """{"0":1,"1":0,"12":200,"14":0,"31":[]}""");
    }

    [Fact]
    public async Task A_full_walk_whose_power_source_endpoint_does_not_answer_keeps_the_node_unsettled()
    {
        const ulong nodeId = 319UL;
        var owner = MatterStateHarness.Create();
        ConfigureSensorAndPowerSourceEndpoints(owner, powerSourceAnswers: true);
        await owner.Plugin.EmitDiscoveryForNodeAsync(owner.MakeNode(nodeId), "Door", CancellationToken.None);
        var stored = (await owner.Plugin.FabricStore.GetNodeAsync(nodeId))!;

        var sleeping = MatterStateHarness.Create();
        ConfigureSensorAndPowerSourceEndpoints(sleeping, powerSourceAnswers: false);
        await sleeping.Plugin.FabricStore.SaveNodeAsync(stored, CancellationToken.None);
        typeof(MatterPlugin).GetField("_observationIncomplete", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .SetValue(sleeping.Plugin, true);

        await sleeping.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);

        MatterPluginTestSeam.StoredNodesInterviewed(sleeping.Plugin).Should().BeFalse();

        ConfigureSensorAndPowerSourceEndpoints(sleeping, powerSourceAnswers: true);
        await sleeping.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);

        MatterPluginTestSeam.StoredNodesInterviewed(sleeping.Plugin).Should().BeTrue();
        MatterPluginTestSeam.NodeBatteryTargets(sleeping.Plugin, nodeId).Should().BeEquivalentTo([$"{nodeId}:1"]);
    }

    [Fact]
    public async Task A_power_source_endpoint_the_device_no_longer_lists_stops_keeping_the_node_unsettled()
    {
        const ulong nodeId = 320UL;
        var harness = MatterStateHarness.Create();
        harness.Adapter.SetClusterForEndpoint(1, BooleanState, """{"0": false}""");
        MatterPluginTestSeam.SeedAccumulatorCluster(harness.Plugin, $"{nodeId}:1", BooleanState, """{"0": false}""");
        MatterPluginTestSeam.SeedAccumulatorCluster(harness.Plugin, $"{nodeId}:2", PowerSource, """{"12":200,"14":0}""");
        await harness.Plugin.FabricStore.SaveNodeAsync(LegacyNodeWithPowerSourceDevice(harness, nodeId), CancellationToken.None);
        await harness.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);
        MatterPluginTestSeam.StoredNodesInterviewed(harness.Plugin).Should().BeFalse();

        await harness.Plugin.HandlePartsListChangeAsync(nodeId, "[1]", CancellationToken.None);
        await harness.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);

        var stored = (await harness.Plugin.FabricStore.GetNodeAsync(nodeId))!;
        stored.EndpointInterviews!.Select(iv => iv.EndpointId).Should().BeEquivalentTo(new ushort[] { 1 });
        MatterPluginTestSeam.StoredNodesInterviewed(harness.Plugin).Should().BeTrue(
            "an endpoint the device no longer has cannot keep the node waiting for its answer");
    }
}
