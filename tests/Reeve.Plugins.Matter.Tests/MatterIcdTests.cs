using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Reeve.Matter.Protocol;
using Reeve.Plugins.Matter;
using System.Text;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterIcdTests
{
    private static readonly System.Text.Json.JsonSerializerOptions CheckinJsonOptions = new()
    {
        PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    [Fact]
    public async Task IsIcd_True_RoundTrips_ThroughFabricStore()
    {
        var host = new FakePluginHostServices();
        var store = new MatterFabricStore(Guid.NewGuid(), host, NullLogger.Instance);

        var node = new StoredNode(Guid.NewGuid(), 1001UL, 0x1234, 0x5678, 0x0100U,
            null, DateTimeOffset.UtcNow,
            IsIcd: true);
        await store.SaveNodeAsync(node);

        var retrieved = await store.GetNodeAsync(1001UL);
        retrieved.Should().NotBeNull();
        retrieved!.IsIcd.Should().BeTrue("IsIcd=true must survive the serialize/deserialize round-trip");
    }

    [Fact]
    public async Task IsIcd_False_RoundTrips_ThroughFabricStore()
    {
        var host = new FakePluginHostServices();
        var store = new MatterFabricStore(Guid.NewGuid(), host, NullLogger.Instance);

        var node = new StoredNode(Guid.NewGuid(), 1002UL, 0x1234, 0x5678, 0x0100U,
            null, DateTimeOffset.UtcNow,
            IsIcd: false);
        await store.SaveNodeAsync(node);

        var retrieved = await store.GetNodeAsync(1002UL);
        retrieved.Should().NotBeNull();
        retrieved!.IsIcd.Should().BeFalse("IsIcd=false must survive the serialize/deserialize round-trip");
    }

    [Fact]
    public void IsIcd_DefaultsToFalse_WhenNotSupplied()
    {
        var node = new StoredNode(Guid.NewGuid(), 1003UL, 0x1234, 0x5678, 0x0100U,
            null, DateTimeOffset.UtcNow);

        node.IsIcd.Should().BeFalse("IsIcd must default to false");
    }

    [Fact]
    public async Task IsIcd_RecordWithoutIsIcdField_DeserializesToFalse()
    {
        var host = new FakePluginHostServices();
        var instanceId = Guid.NewGuid();
        var store = new MatterFabricStore(instanceId, host, NullLogger.Instance);

        var jsonWithoutField =
            """{"id":"22222222-2222-2222-2222-222222222222","nodeId":1004,"vendor":1,"product":2,"deviceType":3,"commissionedUtc":"2024-01-01T00:00:00+00:00","logicalDeviceId":"00000000-0000-0000-0000-000000000000"}""";
        await host.ObjectStorageFake.PutBytesAsync(MatterFabricStore.NodeKeyFor(instanceId, 1004), Encoding.UTF8.GetBytes(jsonWithoutField));

        var retrieved = await store.GetNodeAsync(1004UL);
        retrieved.Should().NotBeNull("a stored node without the isIcd field must still deserialize");
        retrieved!.IsIcd.Should().BeFalse("missing isIcd field must default to false");
        retrieved.NodeId.Should().Be(1004UL);
    }

    [Fact]
    public async Task NonIcdNode_AllReadsFail_IsEmittedOffline()
    {
        var harness = MatterStateHarness.Create();
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");

        var node = harness.MakeNode(0xA1);

        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None);
        harness.Sink.TypedStates[^1].State.Online.Should().BeTrue();

        harness.Adapter.ClearClusters();
        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None);

        harness.Sink.TypedStates[^1].State.Online.Should().BeFalse(
            "a non-ICD node with all reads failing must be emitted offline — unchanged existing behaviour");
    }

    [Fact]
    public async Task IcdNode_AllReadsFail_NoOfflineEmitted()
    {
        var harness = MatterStateHarness.Create();
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": false}""");

        var node = harness.MakeNode(0xA2) with { IsIcd = true };

        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None);
        var countAfterSeed = harness.Sink.TypedStates.Count;

        harness.Adapter.ClearClusters();
        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None);

        var newStates = harness.Sink.TypedStates.Skip(countAfterSeed).ToList();
        newStates.Should().NotContain(
            s => s.State.Online == false,
            "RefreshNodeStateAsync must never emit Online=false for an ICD node when reads fail — sleeping ICDs are expected to be unreachable");
    }

    [Fact]
    public async Task IcdNode_MultiEndpoint_AllReadsFail_NoOfflineEmitted()
    {
        var harness = MatterStateHarness.Create();

        harness.Adapter.SetClusterForEndpoint(0, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":22,"1":1}],"1":[29],"3":[1,2]}""");
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":256,"1":1}],"1":[6,29]}""");
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterOnOff, """{"0": true}""");
        harness.Adapter.SetClusterForEndpoint(2, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":256,"1":1}],"1":[6,29]}""");
        harness.Adapter.SetClusterForEndpoint(2, MatterClusterMapper.ClusterOnOff, """{"0": false}""");

        var nodeId = 0xA3UL;
        var node = harness.MakeNode(nodeId) with { IsIcd = true };
        await harness.Plugin.EmitDiscoveryAfterCommissionAsync(node, "ICD Two-ep", CancellationToken.None);

        var storedNode = await harness.Plugin.FabricStore.GetNodeAsync(nodeId);
        storedNode.Should().NotBeNull();
        var pollNode = storedNode! with { IsIcd = true };

        var countBefore = harness.Sink.TypedStates.Count;

        harness.Adapter.ClearClusters();
        await harness.Plugin.RefreshNodeStateAsync(pollNode, CancellationToken.None);

        var newStates = harness.Sink.TypedStates.Skip(countBefore).ToList();
        newStates.Should().NotContain(
            s => s.State.Online == false,
            "multi-endpoint ICD: no endpoint must be emitted offline when reads fail due to sleep");
    }

    [Fact]
    public async Task Commission_NodeWithIcdManagementCluster_SetsIsIcd_True()
    {
        var harness = MatterStateHarness.Create();

        harness.Adapter.SetClusterForEndpoint(0, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":22,"1":1}],"1":[70,29],"3":[1]}""");

        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":256,"1":1}],"1":[6,29]}""");
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterOnOff, """{"0": true}""");

        var node = harness.MakeNode(2001UL);
        await harness.Plugin.EmitDiscoveryAfterCommissionAsync(node, "ICD Light", CancellationToken.None);

        var stored = await harness.Plugin.FabricStore.GetNodeAsync(2001UL);
        stored.Should().NotBeNull("the node must be stored after commissioning");
        stored!.IsIcd.Should().BeTrue(
            "ICD Management cluster (0x0046) in EP0 ServerList means the node is an ICD device");
    }

    [Fact]
    public async Task Commission_NodeWithoutIcdManagementCluster_LeavesIsIcd_False()
    {
        var harness = MatterStateHarness.Create();

        harness.Adapter.SetClusterForEndpoint(0, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":22,"1":1}],"1":[29],"3":[1]}""");

        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":256,"1":1}],"1":[6,29]}""");
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterOnOff, """{"0": false}""");

        var node = harness.MakeNode(2002UL);
        await harness.Plugin.EmitDiscoveryAfterCommissionAsync(node, "Regular Light", CancellationToken.None);

        var stored = await harness.Plugin.FabricStore.GetNodeAsync(2002UL);
        stored.Should().NotBeNull();
        stored!.IsIcd.Should().BeFalse(
            "a node without ICD Management cluster (0x0046) in EP0 ServerList is not an ICD device");
    }

    [Fact]
    public async Task Commission_SingleEndpointNode_IcdClusterInServerList_SetsIsIcd_True()
    {
        var harness = MatterStateHarness.Create();

        harness.Adapter.SetCluster(MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":256,"1":1}],"1":[6,70,29]}""");
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": false}""");

        var node = harness.MakeNode(2003UL);
        await harness.Plugin.EmitDiscoveryAfterCommissionAsync(node, "Single ICD", CancellationToken.None);

        var stored = await harness.Plugin.FabricStore.GetNodeAsync(2003UL);
        stored.Should().NotBeNull();
        stored!.IsIcd.Should().BeTrue(
            "ICD Management cluster (0x0046) in the endpoint ServerList must set IsIcd=true even on single-endpoint nodes");
    }

    [Fact]
    public async Task SubscribeNodeAsync_MaxIntervalCeilingSeconds_IsAtMost300()
    {
        var harness = MatterStateHarness.Create();
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": false}""");
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterDescriptor,
            """{"0":[{"0":256,"1":1}],"1":[6]}""");

        var node = harness.MakeNode(9999UL);
        await harness.Plugin.EmitDiscoveryAfterCommissionAsync(node, "Pin Node", CancellationToken.None);

        var subscribeReqs = harness.Adapter.SubscribeRequests;
        subscribeReqs.Should().NotBeEmpty("EmitDiscoveryAfterCommissionAsync must issue a subscribe");

        var lastReq = subscribeReqs[^1];
        lastReq.MaxIntervalCeilingSeconds.Should().BeLessThanOrEqualTo(300,
            "MaxIntervalCeilingSeconds must stay ≤ 300 s so the keep-alive arrives before the freshness window expires");
    }

    [Fact]
    public async Task IcdCheckinEvent_RefreshesNodeLiveness()
    {
        var harness = MatterStateHarness.CreateWithTime();
        var nodeId = 0xBEEFUL;

        var notFreshBefore = GetNodeLiveness(harness.Plugin, nodeId);
        notFreshBefore.Should().BeNull(because: "before any check-in, the node has no liveness entry");

        var checkinEvt = new MatterIcdCheckinEvent(
            CorrelationId: Guid.Empty,
            NodeId: nodeId,
            IcdCounter: 42u,
            Timestamp: DateTimeOffset.UtcNow);

        await DispatchIcdCheckinAsync(harness, checkinEvt);

        var freshnessAfter = GetNodeLiveness(harness.Plugin, nodeId);
        freshnessAfter.Should().NotBeNull(
            because: "a MatterIcdCheckinEvent must refresh _nodeLivenessAt for the node");
        freshnessAfter!.Value.Should().BeCloseTo(DateTimeOffset.UtcNow, TimeSpan.FromSeconds(5),
            because: "liveness must be stamped at approximately 'now'");

        GetNodePushFreshness(harness.Plugin, nodeId).Should().BeNull(
            because: "a check-in is evidence AGAINST a live subscription, so it must never satisfy the "
            + "push-freshness gate that suppresses the resubscribe self-heal");
    }

    [Fact]
    public async Task IcdCheckinEvent_MultipleEvents_LivenessMonotonicallyAdvances()
    {
        var harness = MatterStateHarness.CreateWithTime();
        var nodeId = 0xCAFEUL;

        var evt1 = new MatterIcdCheckinEvent(Guid.Empty, nodeId, 1u, DateTimeOffset.UtcNow);
        await DispatchIcdCheckinAsync(harness, evt1);
        var t1 = GetNodeLiveness(harness.Plugin, nodeId);
        t1.Should().NotBeNull();

        harness.Time!.Advance(TimeSpan.FromMinutes(5));

        var evt2 = new MatterIcdCheckinEvent(Guid.Empty, nodeId, 2u, DateTimeOffset.UtcNow);
        await DispatchIcdCheckinAsync(harness, evt2);
        var t2 = GetNodeLiveness(harness.Plugin, nodeId);
        t2.Should().NotBeNull();

        t2!.Value.Should().BeAfter(t1!.Value,
            because: "each ICD check-in must advance the liveness timestamp forward in time");
    }

    private static DateTimeOffset? GetNodePushFreshness(MatterPlugin plugin, ulong nodeId)
        => GetNodeTimestamp(plugin, "_nodePushFreshness", nodeId);

    private static DateTimeOffset? GetNodeLiveness(MatterPlugin plugin, ulong nodeId)
        => GetNodeTimestamp(plugin, "_nodeLivenessAt", nodeId);

    private static DateTimeOffset? GetNodeTimestamp(MatterPlugin plugin, string fieldName, ulong nodeId)
    {
        var field = typeof(MatterPlugin).GetField(fieldName,
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        var dict = (System.Collections.Concurrent.ConcurrentDictionary<ulong, DateTimeOffset>)field.GetValue(plugin)!;
        return dict.TryGetValue(nodeId, out var ts) ? ts : null;
    }

    private static async Task DispatchIcdCheckinAsync(MatterStateHarness harness, MatterIcdCheckinEvent evt)
    {
        const string adapterType = "matter";
        const string adapterInstanceId = "test";
        var address = AdapterLinkAddresses.MatterIcdCheckin(adapterType, adapterInstanceId);
        var payload = System.Text.Json.JsonSerializer.Serialize(evt, CheckinJsonOptions);
        await MatterPluginTestSeam.DispatchAsync(harness.Plugin, address, payload);
    }
}
