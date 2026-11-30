using System.Text.Json;
using AwesomeAssertions;
using Reeve.Matter.Protocol;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterExpiredAddressCacheIsNotUnreachableTests
{
    private const ulong TalkingNode = 0x7B;

    [Fact]
    public async Task A_node_whose_subscription_is_pushing_is_re_emitted_even_with_no_address()
    {
        var harness = await DiscoveredLightAsync(TalkingNode);
        await DeliverNoAddressAsync(harness);
        await harness.DeliverSubscribeEventAsync(
            TalkingNode, endpointId: 1, MatterClusterMapper.ClusterOnOff, attribute: 0, "true");

        await harness.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);

        harness.Sink.Discovered.Should().ContainSingle(
            "a node whose subscription is delivering reports is reachable, whatever the address cache holds");
    }

    [Fact]
    public async Task A_node_whose_subscription_is_pushing_is_not_listed_as_having_no_operational_address()
    {
        var harness = await DiscoveredLightAsync(TalkingNode);
        await harness.DeliverSubscribeEventAsync(
            TalkingNode, endpointId: 1, MatterClusterMapper.ClusterOnOff, attribute: 0, "true");

        await DeliverNoAddressAsync(harness);

        (await StatusMarkdownAsync(harness)).Should().NotContain("no address");
    }

    [Fact]
    public async Task A_node_whose_subscription_is_pushing_is_not_warned_about_as_orphaned()
    {
        var messages = new List<string>();
        var harness = MatterStateHarness.CreateWithLogger(new CapturingLogger(messages));
        await harness.DeliverSubscribeEventAsync(
            TalkingNode, endpointId: 1, MatterClusterMapper.ClusterOnOff, attribute: 0, "true");
        messages.Clear();

        await DeliverNoAddressAsync(harness);

        messages.Should().NotContain(m => m.Contains("has no operational address"));
    }

    [Fact]
    public async Task A_battery_node_with_an_expired_address_cache_but_live_traffic_durably_settles()
    {
        const ulong BatteryNode = 0xC8;
        var harness = MatterStateHarness.Create();
        ConfigureBatteryThermostat(harness);

        await harness.Plugin.EmitDiscoveryForNodeAsync(
            harness.MakeNode(BatteryNode), "Acme Thermostat", CancellationToken.None);
        MatterPluginTestSeam.ClearNodeBatteryTargets(harness.Plugin);

        await harness.DeliverSubscribeEventAsync(
            BatteryNode, endpointId: 1, MatterClusterMapper.ClusterThermostat, attribute: 0, "2100");
        await DeliverNoAddressAsync(harness, BatteryNode);

        await harness.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);

        MatterPluginTestSeam.StoredNodesInterviewed(harness.Plugin).Should().BeTrue(
            "a node whose subscription is delivering reports settles, so the retry budget is not spent on it");
    }

    private static void ConfigureBatteryThermostat(MatterStateHarness harness)
    {
        const uint Descriptor = MatterClusterMapper.ClusterDescriptor;
        const uint PowerSource = MatterClusterMapper.ClusterPowerSource;
        const uint Thermostat = MatterClusterMapper.ClusterThermostat;

        harness.Adapter.SetClusterForEndpoint(0, Descriptor,
            $$"""{"0":[{"0":22,"1":1}],"1":[{{Descriptor}},{{PowerSource}}],"3":[1]}""");
        harness.Adapter.SetClusterForEndpoint(0, PowerSource, """{"12": 200, "14": 0}""");
        harness.Adapter.SetClusterForEndpoint(1, Descriptor,
            $$"""{"0":[{"0":769,"1":1}],"1":[{{Descriptor}},{{Thermostat}}]}""");
        harness.Adapter.SetClusterForEndpoint(1, Thermostat, """{"0": 2100}""");
    }

    private static async Task<string> StatusMarkdownAsync(MatterStateHarness harness)
    {
        var content = await harness.Plugin.BuildViewAsync("status", CancellationToken.None);
        content.Should().NotBeNull();
        return content!.Payload;
    }

    private static async Task<MatterStateHarness> DiscoveredLightAsync(ulong nodeId)
    {
        var harness = MatterStateHarness.Create();
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterDescriptor, """{"0":[{"0":256,"1":2}],"1":[6,29]}""");
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");

        await harness.Plugin.EmitDiscoveryForNodeAsync(harness.MakeNode(nodeId), "Light", CancellationToken.None);
        harness.Sink.Discovered.Clear();
        return harness;
    }

    private static Task DeliverNoAddressAsync(MatterStateHarness harness, ulong nodeId = TalkingNode)
    {
        var evt = new MatterNodeReachabilityEvent(
            new[]
            {
                new MatterNodeReachability(
                    NodeId: nodeId, AddressCount: 0, IsReachable: true, IsResolving: false, TimeOfflineMs: 0),
            },
            Timestamp: DateTimeOffset.UtcNow);

        return harness.Plugin.IngestAdapterDataFrameAsync(
            MatterAdapterSessionFrames.DataKinds.NodeReachability,
            JsonSerializer.Serialize(evt, MatterAdapterSessionFrames.PayloadOptions));
    }
}
