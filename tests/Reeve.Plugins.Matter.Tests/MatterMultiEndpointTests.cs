using AwesomeAssertions;
using Reeve.PluginAbstractions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterMultiEndpointTests
{
    [Fact]
    public async Task TwoGangNode_EmitsTwoDiscoveredDevices_WithDistinctSourceIds()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 42UL;

        harness.Adapter.SetClusterForEndpoint(0, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":22,"1":1}],"1":[29],"3":[1,2]}""");

        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":256,"1":2}],"1":[6,29]}""");
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterOnOff,
            """{"0": true}""");

        harness.Adapter.SetClusterForEndpoint(2, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":256,"1":2}],"1":[6,29]}""");
        harness.Adapter.SetClusterForEndpoint(2, MatterClusterMapper.ClusterOnOff,
            """{"0": false}""");

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Two Gang Switch", CancellationToken.None);

        harness.Sink.Discovered.Should().HaveCount(2, "two-gang node has two application endpoints");

        var sourceIds = harness.Sink.Discovered.Select(d => d.SourceId).ToHashSet();
        sourceIds.Should().Contain($"{nodeId}:1", "endpoint 1 must use sourceId '{nodeId}:1'");
        sourceIds.Should().Contain($"{nodeId}:2", "endpoint 2 must use sourceId '{nodeId}:2'");
    }

    [Fact]
    public async Task SingleEndpointNode_WalkSucceeds_Ep1SourceIdByteIdentical()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 43UL;

        harness.Adapter.SetClusterForEndpoint(0, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":22,"1":1}],"1":[29],"3":[1]}""");

        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":256,"1":2}],"1":[6,29]}""");
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterOnOff,
            """{"0": true}""");

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Single Light", CancellationToken.None);

        harness.Sink.Discovered.Should().ContainSingle()
            .Which.SourceId.Should().Be($"{nodeId}:1",
                "endpoint-1 sourceId must be byte-identical to the pre-Task-2 path");
    }

    [Fact]
    public async Task PartsListFailure_FallsBackToEndpoint1OnlyPath()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 44UL;

        harness.Adapter.SetCluster(MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":256,"1":2}],"1":[6,29]}""");
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": false}""");

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Fallback Light", CancellationToken.None);

        harness.Sink.Discovered.Should().ContainSingle(
            "PartsList failure → endpoint-1-only fallback path");
        harness.Sink.Discovered.Single().SourceId.Should().Be($"{nodeId}:1");
    }

    [Fact]
    public async Task EmptyPartsList_FallsBackToEndpoint1OnlyPath()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 45UL;

        harness.Adapter.SetClusterForEndpoint(0, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":22,"1":1}],"1":[29],"3":[]}""");

        harness.Adapter.SetCluster(MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":256,"1":2}],"1":[6,29]}""");
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Empty PartsList", CancellationToken.None);

        harness.Sink.Discovered.Should().ContainSingle("empty PartsList → fallback to ep-1 path");
        harness.Sink.Discovered.Single().SourceId.Should().Be($"{nodeId}:1");
    }

    [Fact]
    public async Task PhantomLimb_Ep1NotInPartsList_EmitsRemovalForEp1()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 46UL;

        harness.Adapter.SetClusterForEndpoint(0, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":22,"1":1}],"1":[29],"3":[2]}""");

        harness.Adapter.SetClusterForEndpoint(2, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":256,"1":2}],"1":[6,29]}""");
        harness.Adapter.SetClusterForEndpoint(2, MatterClusterMapper.ClusterOnOff, """{"0": true}""");

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Ep2 Only Node", CancellationToken.None);

        harness.Sink.Discovered.Should().ContainSingle()
            .Which.SourceId.Should().Be($"{nodeId}:2");

        harness.Sink.Removed.Should().Contain($"{nodeId}:1",
            "ep-1 is not in PartsList after a successful walk → must emit DeviceRemovedAsync('{nodeId}:1')");
    }

    [Fact]
    public async Task PhantomLimb_NotEmitted_WhenPartsListReadFails()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 47UL;

        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Offline Node", CancellationToken.None);

        harness.Sink.Removed.Should().NotContain($"{nodeId}:1",
            "PartsList read failure must NEVER trigger a phantom-limb removal");
    }

    [Fact]
    public async Task PhantomLimb_Ep1UtilityOnly_EmitsRemovalForEp1()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 48UL;

        harness.Adapter.SetClusterForEndpoint(0, MatterClusterMapper.ClusterDescriptor,
            "{\"0\":[{\"0\":22,\"1\":1}],\"1\":[29],\"3\":[1,2]}");

        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterDescriptor,
            "{\"0\":[{\"0\":14,\"1\":1}],\"1\":[3,29,37]}");

        harness.Adapter.SetClusterForEndpoint(2, MatterClusterMapper.ClusterDescriptor,
            "{\"0\":[{\"0\":256,\"1\":2}],\"1\":[6,29]}");
        harness.Adapter.SetClusterForEndpoint(2, MatterClusterMapper.ClusterOnOff, "{\"0\": true}");

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Utility Ep1 Node", CancellationToken.None);

        harness.Sink.Discovered.Should().ContainSingle()
            .Which.SourceId.Should().Be($"{nodeId}:2");

        harness.Sink.Removed.Should().Contain($"{nodeId}:1",
            "endpoint 1 answered and produced no device, so a source left over from an earlier pass is stale");
    }

    [Fact]
    public async Task ABlindPass_InventsNoDevice_WhereAReadablePassFoundNone()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 54UL;

        var node = harness.MakeNode(nodeId) with { Endpoints = new ushort[] { 2 } };
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Unreachable Ep2 Node", CancellationToken.None);

        harness.Sink.Discovered.Should().NotContain(d => d.SourceId == $"{nodeId}:1",
            "a guess must not contradict what a pass that could read found");
    }

    [Fact]
    public async Task ASettledEndpointGoneQuiet_StillGetsItsDevice()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 58UL;

        var node = harness.MakeNode(nodeId) with { Endpoints = new ushort[] { 1 } };
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Quiet Node", CancellationToken.None);

        harness.Sink.Discovered.Should().ContainSingle()
            .Which.SourceId.Should().Be($"{nodeId}:1");
    }

    [Fact]
    public async Task ARetractedEndpoint_StaysRetracted_AcrossARestart()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 57UL;

        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterDescriptor,
            "{\"0\":[{\"0\":14,\"1\":1}],\"1\":[3,29,37]}");

        var node = harness.MakeNode(nodeId) with { Endpoints = new ushort[] { 2 } };
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Restarted Node", CancellationToken.None);

        harness.Sink.Discovered.Should().NotContain(d => d.SourceId == $"{nodeId}:1",
            "the retraction outlives the process because the node record does, not because a dictionary did");
    }

    [Fact]
    public async Task ABlindPass_StillInventsADevice_ForANodeNeverInterviewed()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 56UL;

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Newly Commissioned", CancellationToken.None);

        harness.Sink.Discovered.Should().ContainSingle()
            .Which.SourceId.Should().Be($"{nodeId}:1");
    }

    [Fact]
    public async Task AnAnsweringEndpointWithNothingMapped_StillGetsADevice()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 55UL;

        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterDescriptor,
            "{\"0\":[{\"0\":768,\"1\":1}],\"1\":[3,29]}");

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Unsupported Node", CancellationToken.None);

        harness.Sink.Discovered.Should().ContainSingle()
            .Which.SourceId.Should().Be($"{nodeId}:1");
    }

    [Fact]
    public async Task PhantomLimb_Retraction_IsNotUndoneByABlindPass()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 52UL;

        harness.Adapter.SetClusterForEndpoint(0, MatterClusterMapper.ClusterDescriptor,
            "{\"0\":[{\"0\":22,\"1\":1}],\"1\":[29],\"3\":[1,2]}");
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterDescriptor,
            "{\"0\":[{\"0\":14,\"1\":1}],\"1\":[3,29,37]}");
        harness.Adapter.SetClusterForEndpoint(2, MatterClusterMapper.ClusterDescriptor,
            "{\"0\":[{\"0\":256,\"1\":2}],\"1\":[6,29]}");
        harness.Adapter.SetClusterForEndpoint(2, MatterClusterMapper.ClusterOnOff, "{\"0\": true}");

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Utility Ep1 Node", CancellationToken.None);
        harness.Sink.Removed.Should().Contain($"{nodeId}:1");

        harness.Adapter.ClearClusters();
        harness.Sink.Discovered.Clear();
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Utility Ep1 Node", CancellationToken.None);

        harness.Sink.Discovered.Should().NotContain(d => d.SourceId == $"{nodeId}:1",
            "a pass that read nothing must not re-invent the device the walk retracted on the pass that read");
    }

    [Fact]
    public async Task PhantomLimb_Retraction_DoesNotSilenceARealDeviceAppearingLater()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 53UL;

        harness.Adapter.SetClusterForEndpoint(0, MatterClusterMapper.ClusterDescriptor,
            "{\"0\":[{\"0\":22,\"1\":1}],\"1\":[29],\"3\":[1,2]}");
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterDescriptor,
            "{\"0\":[{\"0\":14,\"1\":1}],\"1\":[3,29,37]}");
        harness.Adapter.SetClusterForEndpoint(2, MatterClusterMapper.ClusterDescriptor,
            "{\"0\":[{\"0\":256,\"1\":2}],\"1\":[6,29]}");
        harness.Adapter.SetClusterForEndpoint(2, MatterClusterMapper.ClusterOnOff, "{\"0\": true}");

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Utility Ep1 Node", CancellationToken.None);
        harness.Sink.Removed.Should().Contain($"{nodeId}:1");

        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterDescriptor,
            "{\"0\":[{\"0\":256,\"1\":2}],\"1\":[6,29]}");
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterOnOff, "{\"0\": true}");
        harness.Sink.Discovered.Clear();
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Utility Ep1 Node", CancellationToken.None);

        harness.Sink.Discovered.Should().Contain(d => d.SourceId == $"{nodeId}:1",
            "the endpoint answers with a mapped cluster now, so it carries a device again");
    }

    [Fact]
    public async Task PhantomLimb_NotEmitted_WhenEp1DescriptorUnreadable()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 49UL;

        harness.Adapter.SetClusterForEndpoint(0, MatterClusterMapper.ClusterDescriptor,
            "{\"0\":[{\"0\":22,\"1\":1}],\"1\":[29],\"3\":[1,2]}");

        harness.Adapter.SetClusterForEndpoint(2, MatterClusterMapper.ClusterDescriptor,
            "{\"0\":[{\"0\":256,\"1\":2}],\"1\":[6,29]}");
        harness.Adapter.SetClusterForEndpoint(2, MatterClusterMapper.ClusterOnOff, "{\"0\": true}");

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Unreadable Ep1 Node", CancellationToken.None);

        harness.Sink.Discovered.Should().ContainSingle("the walk ran to the end", string.Empty)
            .Which.SourceId.Should().Be($"{nodeId}:2");
        harness.Sink.Removed.Should().NotContain($"{nodeId}:1",
            "an endpoint that did not answer says nothing about whether its device exists");
    }

    [Fact]
    public async Task PhantomLimb_NotEmitted_WhenEp1ClustersDoNotAnswer()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 50UL;

        harness.Adapter.SetClusterForEndpoint(0, MatterClusterMapper.ClusterDescriptor,
            "{\"0\":[{\"0\":22,\"1\":1}],\"1\":[29],\"3\":[1,2]}");

        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterDescriptor,
            "{\"0\":[{\"0\":769,\"1\":1}],\"1\":[29,513]}");

        harness.Adapter.SetClusterForEndpoint(2, MatterClusterMapper.ClusterDescriptor,
            "{\"0\":[{\"0\":256,\"1\":2}],\"1\":[6,29]}");
        harness.Adapter.SetClusterForEndpoint(2, MatterClusterMapper.ClusterOnOff, "{\"0\": true}");

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Silent Thermostat Node", CancellationToken.None);

        harness.Sink.Discovered.Should().ContainSingle("the walk ran to the end", string.Empty)
            .Which.SourceId.Should().Be($"{nodeId}:2");
        harness.Sink.Removed.Should().NotContain($"{nodeId}:1",
            "an endpoint whose advertised clusters went unanswered was not read, so no verdict was reached");
    }

    [Fact]
    public async Task PhantomLimb_NotEmitted_WhenAnotherEndpointIsTheUtilityOne()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 51UL;

        harness.Adapter.SetClusterForEndpoint(0, MatterClusterMapper.ClusterDescriptor,
            "{\"0\":[{\"0\":22,\"1\":1}],\"1\":[29],\"3\":[1,2]}");

        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterDescriptor,
            "{\"0\":[{\"0\":256,\"1\":2}],\"1\":[6,29]}");
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterOnOff, "{\"0\": true}");

        harness.Adapter.SetClusterForEndpoint(2, MatterClusterMapper.ClusterDescriptor,
            "{\"0\":[{\"0\":14,\"1\":1}],\"1\":[3,29,37]}");

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Utility Ep2 Node", CancellationToken.None);

        harness.Sink.Discovered.Should().ContainSingle()
            .Which.SourceId.Should().Be($"{nodeId}:1");
        harness.Sink.Removed.Should().NotContain($"{nodeId}:1",
            "ep-1 published a device on this very walk");
    }

    [Fact]
    public async Task StoredNode_Endpoints_RoundTrip()
    {
        var host = new FakePluginHostServices();
        var store = new MatterFabricStore(Guid.NewGuid(), host,
            NullLogger.Instance);

        var node = new StoredNode(
            Guid.NewGuid(), 50UL, 0x1234, 0x5678, 0x0100U,
            null, DateTimeOffset.UtcNow,
            Endpoints: new ushort[] { 1, 2, 3 });

        await store.SaveNodeAsync(node);
        var retrieved = await store.GetNodeAsync(50UL);

        retrieved.Should().NotBeNull();
        retrieved!.Endpoints.Should().BeEquivalentTo(new ushort[] { 1, 2, 3 },
            "Endpoints must survive the StoredNode persistence round-trip");
    }

    [Fact]
    public async Task StoredNode_Endpoints_NullByDefault()
    {
        var node = new StoredNode(
            Guid.NewGuid(), 51UL, 0x1234, 0x5678, 0x0100U,
            null, DateTimeOffset.UtcNow);

        node.Endpoints.Should().BeNull("Endpoints defaults to null");
    }

    [Fact]
    public async Task StoredNode_WithoutEndpoints_DeserializesToNull()
    {
        var host = new FakePluginHostServices();
        var instanceId = Guid.NewGuid();
        var store = new MatterFabricStore(instanceId, host,
            NullLogger.Instance);

        const string jsonWithoutField =
            """{"id":"22222222-2222-2222-2222-222222222222","nodeId":52,"vendor":1,"product":2,"deviceType":3,"commissionedUtc":"2024-01-01T00:00:00+00:00","logicalDeviceId":"00000000-0000-0000-0000-000000000000"}""";
        await host.ObjectStorageFake.PutBytesAsync(MatterFabricStore.NodeKeyFor(instanceId, 52),
            System.Text.Encoding.UTF8.GetBytes(jsonWithoutField));

        var retrieved = await store.GetNodeAsync(52UL);

        retrieved.Should().NotBeNull("record without 'endpoints' must still deserialize");
        retrieved!.Endpoints.Should().BeNull(
            "missing 'endpoints' field → null (null default)");
    }

    [Fact]
    public async Task Removal_WithPersistedEndpoints_RemovesAllEndpointSources()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 60UL;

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

        harness.Sink.Removed.Clear();
        await harness.DeliverDecommissionResponseAsync(nodeId, success: true);

        harness.Sink.Removed.Should().Contain($"{nodeId}:1",
            "decommission must remove the ep-1 source");
        harness.Sink.Removed.Should().Contain($"{nodeId}:2",
            "decommission must remove the ep-2 source (persisted in Endpoints)");
    }

    [Fact]
    public async Task Removal_WithoutPersistedEndpoints_FallsBackToEndpoint1()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 61UL;

        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Plain Node", CancellationToken.None);

        harness.Sink.Removed.Clear();
        await harness.DeliverDecommissionResponseAsync(nodeId, success: true);

        harness.Sink.Removed.Should().Contain($"{nodeId}:1",
            "no Endpoints persisted → fallback removes sourceId '{nodeId}:1'");
        harness.Sink.Removed.Should().NotContain($"{nodeId}:2",
            "no Endpoints persisted → must not remove non-existent ep-2 source");
    }

    [Fact]
    public async Task TwoGang_Ep2SubscribeEvent_HitsAnnouncedEp2Source()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 70UL;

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

        await harness.DeliverSubscribeEventAsync(nodeId, endpointId: 2,
            MatterClusterMapper.ClusterOnOff, attribute: 0, valueJson: "true");

        harness.Sink.TypedStates
            .Should().Contain(s => s.SourceId == $"{nodeId}:2",
                "subscribe report for ep-2 must update the '{nodeId}:2' source");
    }
}
