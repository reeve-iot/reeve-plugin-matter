using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Reeve.PluginAbstractions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterInterviewPersistTests
{
    [Fact]
    public async Task Interview_RoundTrip_SingleEndpoint()
    {
        var host = new FakePluginHostServices();
        var store = new MatterFabricStore(Guid.NewGuid(), host, NullLogger.Instance);

        var interview = new StoredEndpointInterview(
            EndpointId: 1,
            DeviceTypes: new uint[] { 0x0100u },
            ServerList: new uint[] { MatterClusterMapper.ClusterOnOff, MatterClusterMapper.ClusterDescriptor });

        var node = new StoredNode(
            Guid.NewGuid(), 10UL, 0x1234, 0x5678, 0x0100U,
            null, DateTimeOffset.UtcNow,
            EndpointInterviews: new[] { interview });

        await store.SaveNodeAsync(node);
        var retrieved = await store.GetNodeAsync(10UL);

        retrieved.Should().NotBeNull();
        retrieved!.EndpointInterviews.Should().HaveCount(1, "single interview must survive round-trip");
        var ri = retrieved.EndpointInterviews![0];
        ri.EndpointId.Should().Be(1);
        ri.DeviceTypes.Should().BeEquivalentTo(new uint[] { 0x0100u });
        ri.ServerList.Should().BeEquivalentTo(new uint[]
            { MatterClusterMapper.ClusterOnOff, MatterClusterMapper.ClusterDescriptor });
    }

    [Fact]
    public async Task Interview_RoundTrip_MultipleEndpoints()
    {
        var host = new FakePluginHostServices();
        var store = new MatterFabricStore(Guid.NewGuid(), host, NullLogger.Instance);

        var interviews = new[]
        {
            new StoredEndpointInterview(1, new uint[] { 0x0100u }, new uint[] { 6u, 29u }),
            new StoredEndpointInterview(2, new uint[] { 0x0100u }, new uint[] { 6u, 29u }),
        };

        var node = new StoredNode(
            Guid.NewGuid(), 11UL, 1, 2, 3U,
            null, DateTimeOffset.UtcNow,
            EndpointInterviews: interviews);

        await store.SaveNodeAsync(node);
        var retrieved = await store.GetNodeAsync(11UL);

        retrieved!.EndpointInterviews.Should().HaveCount(2);
        retrieved.EndpointInterviews![0].EndpointId.Should().Be(1);
        retrieved.EndpointInterviews![1].EndpointId.Should().Be(2);
    }

    [Fact]
    public async Task Interview_NullByDefault()
    {
        var node = new StoredNode(
            Guid.NewGuid(), 12UL, 1, 2, 3U,
            null, DateTimeOffset.UtcNow);

        node.EndpointInterviews.Should().BeNull("EndpointInterviews defaults to null");
    }

    [Fact]
    public async Task Node_WithoutInterviews_DeserializesToNull()
    {
        var host = new FakePluginHostServices();
        var instanceId = Guid.NewGuid();
        var store = new MatterFabricStore(instanceId, host, NullLogger.Instance);

        const string jsonWithoutField =
            """{"id":"33333333-3333-3333-3333-333333333333","nodeId":13,"vendor":1,"product":2,"deviceType":3,"commissionedUtc":"2024-01-01T00:00:00+00:00","logicalDeviceId":"00000000-0000-0000-0000-000000000000"}""";
        await host.ObjectStorageFake.PutBytesAsync(MatterFabricStore.NodeKeyFor(instanceId, 13),
            System.Text.Encoding.UTF8.GetBytes(jsonWithoutField));

        var retrieved = await store.GetNodeAsync(13UL);

        retrieved.Should().NotBeNull("record without 'endpointInterviews' must still deserialize");
        retrieved!.EndpointInterviews.Should().BeNull("missing field → null (null default)");
    }

    [Fact]
    public async Task SingleEndpointDiscovery_PersistsInterview()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 20UL;

        harness.Adapter.SetCluster(MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":256,"1":2}],"1":[6,29]}""");
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.EmitDiscoveryAfterCommissionAsync(node, "Light", CancellationToken.None);

        var stored = await harness.Plugin.FabricStore.GetNodeAsync(nodeId);
        stored.Should().NotBeNull();
        stored!.EndpointInterviews.Should().NotBeNullOrEmpty(
            "a successful Descriptor read must persist EndpointInterviews on the node record");

        var ep1 = stored.EndpointInterviews!.FirstOrDefault(i => i.EndpointId == 1);
        ep1.Should().NotBeNull("endpoint-1 interview must be present");
        ep1!.ServerList.Should().Contain(MatterClusterMapper.ClusterOnOff,
            "the persisted ServerList must include OnOff which was in the Descriptor ServerList");
    }

    [Fact]
    public async Task MultiEndpointDiscovery_PersistsInterviewPerEndpoint()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 21UL;

        harness.Adapter.SetClusterForEndpoint(0, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":22,"1":1}],"1":[29],"3":[1,2]}""");
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":256,"1":2}],"1":[6,29]}""");
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterOnOff, """{"0": true}""");
        harness.Adapter.SetClusterForEndpoint(2, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":256,"1":2}],"1":[6,29]}""");
        harness.Adapter.SetClusterForEndpoint(2, MatterClusterMapper.ClusterOnOff, """{"0": false}""");

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Two Gang", CancellationToken.None);

        var stored = await harness.Plugin.FabricStore.GetNodeAsync(nodeId);
        stored!.EndpointInterviews.Should().HaveCount(2,
            "multi-endpoint walk must persist an interview for each application endpoint");
    }

    [Fact]
    public async Task Poll_WithStoredInterview_UsesOnlyAdvertisedClusters()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 30UL;

        harness.Adapter.SetCluster(MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":256,"1":2}],"1":[6,29]}""");
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");

        var node = harness.MakeNode(nodeId);

        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Light", CancellationToken.None);
        var readsAfterDiscovery = harness.Adapter.ReadRequests.Count;

        var storedNode = await harness.Plugin.FabricStore.GetNodeAsync(nodeId);
        storedNode!.EndpointInterviews.Should().NotBeNullOrEmpty("interview must be persisted after discovery");

        harness.Adapter.ReadRequests.Clear();

        await harness.Plugin.RefreshNodeStateAsync(storedNode!, CancellationToken.None);

        var mappedFromServerList = storedNode!.EndpointInterviews![0].ServerList
            .Intersect(MatterClusterMapper.MappedClusterIds)
            .Count();
        harness.Adapter.ReadRequests.Count.Should().BeLessThanOrEqualTo(mappedFromServerList + 2,
            "poll with stored interview must read only advertised+mapped clusters, not the full blind set");
        harness.Adapter.ReadRequests.Count.Should().BeLessThan(MatterClusterMapper.MappedClusterIds.Count,
            $"with a 2-cluster ServerList the poll should read <<{MatterClusterMapper.MappedClusterIds.Count} clusters");
    }

    [Fact]
    public async Task Poll_WithoutStoredInterview_UsesFullBlindSet()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 31UL;

        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");

        var node = harness.MakeNode(nodeId);
        harness.Adapter.ReadRequests.Clear();

        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None);

        harness.Adapter.ReadRequests.Count.Should().BeGreaterThanOrEqualTo(
            MatterClusterMapper.MappedClusterIds.Count / 2,
            "no stored interview → full blind set probe");
    }

    [Fact]
    public async Task Reconnect_WithStoredInterview_ReEmitsDiscovery_WithoutDescriptorReread()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 40UL;

        harness.Adapter.SetCluster(MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":256,"1":2}],"1":[6,29]}""");
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Light", CancellationToken.None);

        harness.Sink.Discovered.Clear();
        harness.Adapter.ReadRequests.Clear();

        await harness.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);

        harness.Sink.Discovered.Should().ContainSingle(
            "reconnect must re-emit discovery for the node");

        var descriptorReads = harness.Adapter.ReadRequests
            .Count(r => r.ClusterId == MatterClusterMapper.ClusterDescriptor);
        descriptorReads.Should().Be(0,
            "reconnect with stored interview must NOT re-read the Descriptor cluster");
    }

    [Fact]
    public async Task Reconnect_ColdStart_EmptyAccumulator_ReEmitsCorrectType_NotUnknown()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 42UL;

        harness.Adapter.SetCluster(MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":256,"1":2}],"1":[6,29]}""");
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Light", CancellationToken.None);

        harness.Sink.Discovered.Should().ContainSingle()
            .Which.Should().BeOfType<DiscoveredLightDevice>("initial discovery types an OnOff light as a Light");

        var sourceId = $"{nodeId}:1";
        MatterPluginTestSeam.ClearAccumulator(harness.Plugin, sourceId);
        MatterPluginTestSeam.AccumulatorSnapshot(harness.Plugin, sourceId).Should().BeEmpty(
            "cold restart lost the in-memory accumulator");

        harness.Sink.Discovered.Clear();
        harness.Adapter.ReadRequests.Clear();

        await harness.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);

        var reEmitted = harness.Sink.Discovered.Should().ContainSingle(
            "cold reconnect must still re-emit the node").Subject;
        reEmitted.Should().BeOfType<DiscoveredLightDevice>(
            "empty accumulator must NOT regress the device to DiscoveredUnknownDevice — it must recover the Light type");
        reEmitted.Should().NotBeOfType<DiscoveredUnknownDevice>();
    }

    [Fact]
    public async Task Reconnect_WithoutStoredInterview_FallsBackToFullDiscovery()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 41UL;

        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.FabricStore.SaveNodeAsync(node, CancellationToken.None);

        harness.Sink.Discovered.Clear();
        harness.Adapter.ReadRequests.Clear();

        await harness.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);

        harness.Sink.Discovered.Should().ContainSingle(
            "reconnect without stored interview → full discovery path emits the device");
    }
}
