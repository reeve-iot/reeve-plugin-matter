using AwesomeAssertions;
using Reeve.Contracts.Devices.Canonical;
using Reeve.PluginAbstractions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterApplianceUpgradeTests
{
    private const ulong NodeId = 941UL;
    private const uint Descriptor = MatterClusterMapper.ClusterDescriptor;
    private const uint OnOff = MatterClusterMapper.ClusterOnOff;
    private const uint OperationalState = MatterClusterMapper.ClusterOperationalState;
    private const uint WasherMode = MatterClusterMapper.ClusterLaundryWasherMode;
    private const uint Thermostat = MatterClusterMapper.ClusterThermostat;
    private const uint WaterHeaterMode = MatterClusterMapper.ClusterWaterHeaterMode;

    private const string StateJson =
        """{"0":["Rinse","Spin"],"1":1,"2":540,"4":1,"5":{"0":0},"65529":[0,1,2,3],"65531":[0,1,2,4,5]}""";
    private const string ModesJson =
        """{"0":[{"0":"Normal","1":0,"2":[{"1":16384}]},{"0":"Delicate","1":3,"2":[{"1":16385}]}],"1":3,"65529":[0]}""";
    private const string ThermostatJson =
        """{"0":4550,"3":2000,"4":7000,"18":5500,"21":3000,"22":6500,"28":4,"65529":[0],"65531":[0,3,4,18,21,22,28]}""";
    private const string HeaterModesJson =
        """{"0":[{"0":"Off","1":0,"2":[{"1":16384}]},{"0":"Manual","1":1,"2":[{"1":16385}]}],"1":1,"65529":[0]}""";

    private static string Src(ushort endpoint) => MatterPlugin.DeviceSourceId(NodeId, endpoint);

    private static async Task<MatterStateHarness> StoredByOlderBuildAsync(ushort[]? foldedSwitchEndpoints)
    {
        var h = MatterStateHarness.Create();
        h.Adapter.SetClusterForEndpoint(0, Descriptor, """{"0":[{"0":22,"1":1}],"1":[29],"3":[1,2,3]}""");
        void Endpoint(ushort id, uint deviceType, params (uint Cluster, string Json)[] clusters)
        {
            h.Adapter.SetClusterForEndpoint(id, Descriptor,
                $$"""{"0":[{"0":{{deviceType}},"1":1}],"1":[29{{string.Concat(clusters.Select(c => "," + c.Cluster))}}],"3":[]}""");
            foreach (var (cluster, json) in clusters) h.Adapter.SetClusterForEndpoint(id, cluster, json);
        }

        Endpoint(1, MatterClusterMapper.DeviceTypeWaterHeater, (Thermostat, ThermostatJson), (WaterHeaterMode, HeaterModesJson));
        Endpoint(2, MatterClusterMapper.DeviceTypeLaundryWasher, (OnOff, """{"0":true}"""), (OperationalState, StateJson), (WasherMode, ModesJson));
        Endpoint(3, MatterClusterMapper.DeviceTypeLaundryDryer, (OnOff, """{"0":false}"""), (OperationalState, StateJson), (WasherMode, ModesJson));

        MatterPluginTestSeam.SeedAccumulatorCluster(h.Plugin, Src(1), Thermostat, ThermostatJson);
        MatterPluginTestSeam.SeedAccumulatorCluster(h.Plugin, Src(2), OnOff, """{"0":true}""");
        MatterPluginTestSeam.SeedAccumulatorCluster(h.Plugin, Src(3), OnOff, """{"0":false}""");

        var node = h.MakeNode(NodeId) with
        {
            Endpoints = [1, 2, 3],
            EndpointInterviews =
            [
                new StoredEndpointInterview(1, [MatterClusterMapper.DeviceTypeWaterHeater], [Thermostat, WaterHeaterMode, 0x0094, Descriptor]),
                new StoredEndpointInterview(2, [MatterClusterMapper.DeviceTypeLaundryWasher], [OnOff, OperationalState, WasherMode, Descriptor]),
                new StoredEndpointInterview(3, [MatterClusterMapper.DeviceTypeLaundryDryer], [OnOff, OperationalState, WasherMode, Descriptor]),
            ],
            KnownPartsList = [1, 2, 3],
            WalkComplete = true,
            CompositionBuild = "2.5.0",
            FoldedSwitchEndpoints = foldedSwitchEndpoints,
        };
        await h.Plugin.FabricStore.SaveNodeAsync(node, CancellationToken.None);
        return h;
    }

    private static void AssertRehomed(MatterStateHarness h)
    {
        var appliances = h.Sink.Discovered.OfType<DiscoveredApplianceDevice>().ToList();
        appliances.Select(a => a.SourceId).Distinct().Should().BeEquivalentTo([Src(2), Src(3)]);
        appliances.Should().AllSatisfy(a =>
        {
            a.OperationalState.Should().NotBeNull("the upgrade must read OperationalState, which the older build never read");
            a.Command.Should().NotBeNull();
            a.Mode.Should().NotBeNull();
        });
        h.Sink.Discovered.OfType<DiscoveredWaterHeaterDevice>().Should().ContainSingle()
            .Which.Mode.Should().NotBeNull("the upgrade must read WaterHeaterMode, which the older build never read");
        h.Sink.Discovered.Should().NotContain(d => d is DiscoveredSwitchDevice || d is DiscoveredClimateDevice);
        h.Sink.TypedStates.Where(s => s.SourceId == Src(2) || s.SourceId == Src(3))
            .Should().NotContain(s => s.State is SwitchDevice);
        h.Sink.TypedStates.Where(s => s.SourceId == Src(1))
            .Should().NotContain(s => s.State is ClimateDevice);
    }

    [Fact]
    public async Task A_node_stored_by_an_older_build_is_published_with_its_new_types_and_their_new_members()
    {
        var h = await StoredByOlderBuildAsync(foldedSwitchEndpoints: null);

        await h.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);

        AssertRehomed(h);
    }

    [Fact]
    public async Task The_next_reconnect_publishes_the_same_types_again()
    {
        var h = await StoredByOlderBuildAsync(foldedSwitchEndpoints: null);
        await h.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);
        h.Sink.Discovered.Clear();
        h.Sink.TypedStates.Clear();

        await h.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);

        AssertRehomed(h);
    }

    [Fact]
    public async Task A_washer_and_dryer_an_older_build_folded_into_one_switch_strip_become_two_appliances()
    {
        var h = await StoredByOlderBuildAsync(foldedSwitchEndpoints: [2, 3]);

        await h.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);

        AssertRehomed(h);
        (await h.Plugin.FabricStore.GetNodeAsync(NodeId))!.FoldedSwitchEndpoints.Should().BeNullOrEmpty();
        h.Sink.Discovered.OfType<DiscoveredApplianceDevice>().Single(a => a.SourceId == Src(2)).Replacements
            .Should().BeNullOrEmpty();
    }

    private static async Task<Func<Task>> SendAsync(string responseJson, DeviceCommandValue value, uint cluster, string clusterJson)
    {
        var h = MatterStateHarness.Create();
        const ulong nodeId = 43;
        h.Adapter.SetClusterForEndpoint(0, Descriptor, """{"0":[{"0":22,"1":1}],"1":[29],"3":[1]}""");
        h.Adapter.SetClusterForEndpoint(1, Descriptor,
            $$"""{"0":[{"0":{{MatterClusterMapper.DeviceTypeLaundryWasher}},"1":1}],"1":[29,{{cluster}}],"3":[]}""");
        h.Adapter.SetClusterForEndpoint(1, cluster, clusterJson);
        var node = h.MakeNode(nodeId);
        await h.Plugin.FabricStore.SaveNodeAsync(node, CancellationToken.None);
        await h.Plugin.EmitDiscoveryForNodeAsync(node, "Node", CancellationToken.None);
        h.Adapter.InvokeResponseJson = responseJson;
        var source = MatterPlugin.DeviceSourceId(nodeId, 1);
        return () => h.Plugin.SendDeviceCommandAsync(source, new DeviceCommand(DeviceType.Appliance, [value]), CancellationToken.None);
    }

    private static DeviceCommandValue Start => new("appliance.command", CapabilityKind.Enum, TokenValue: ApplianceCommandTokens.Start);
    private static DeviceCommandValue Delicate => new("appliance.mode", CapabilityKind.OpenEnum, TextValue: "Delicate");

    [Theory]
    [InlineData("""{"0":{"0":1}}""", "*UnableToStartOrResume*")]
    [InlineData("""{"0":{"0":130,"1":"Door open"}}""", "*Door open*")]
    [InlineData("""{"0":{"0":66}}""", "*error 66*")]
    public async Task An_appliance_that_refuses_a_verb_fails_the_command(string response, string message)
    {
        var act = await SendAsync(response, Start, OperationalState, StateJson);

        (await act.Should().ThrowAsync<MatterCommandFailedException>()).WithMessage(message);
    }

    [Fact]
    public async Task An_appliance_that_answers_NoError_succeeds()
    {
        var act = await SendAsync("""{"0":{"0":0}}""", Start, OperationalState, StateJson);

        await act.Should().NotThrowAsync();
    }

    [Theory]
    [InlineData("""{"0":2}""", "*GenericFailure*")]
    [InlineData("""{"0":3,"1":"door open"}""", "*InvalidInMode: door open*")]
    [InlineData("""{"0":65}""", "*status 65*")]
    public async Task An_appliance_that_refuses_a_mode_change_fails_the_command(string response, string message)
    {
        var act = await SendAsync(response, Delicate, WasherMode, ModesJson);

        (await act.Should().ThrowAsync<MatterCommandFailedException>()).WithMessage(message);
    }

    [Fact]
    public async Task A_mode_change_answered_with_Success_succeeds()
    {
        var act = await SendAsync("""{"0":0}""", Delicate, WasherMode, ModesJson);

        await act.Should().NotThrowAsync();
    }
}
