using System.Reflection;
using AwesomeAssertions;
using NSubstitute;
using Reeve.Contracts.Devices.Canonical;
using Reeve.Matter.Protocol;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterStatePollingTests
{
    private static void SetNodePushFreshness(MatterPlugin plugin, ulong nodeId, DateTimeOffset value)
    {
        var field = typeof(MatterPlugin).GetField("_nodePushFreshness",
            BindingFlags.NonPublic | BindingFlags.Instance)!;
        var dict = (System.Collections.Concurrent.ConcurrentDictionary<ulong, DateTimeOffset>?)
            field.GetValue(plugin);
        dict?.AddOrUpdate(nodeId, value, (_, _) => value);
    }

    [Theory]
    [InlineData(MatterClusterReadErrorCodes.PeerUnreachable)]
    [InlineData(MatterClusterReadErrorCodes.NotReady)]
    public async Task RefreshNodeState_ANodeWithoutAnInterview_StopsReadingAtTheFirstAnswerThatSaysNobodyIsThere(string code)
    {
        var harness = MatterStateHarness.Create();
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");
        var node = harness.MakeNode(0x78);
        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None);
        harness.Sink.TypedStates.Clear();
        harness.Adapter.ReadRequests.Clear();
        harness.Adapter.ReadFailureCode = code;
        harness.Adapter.ClearClusters();

        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None);

        harness.Adapter.ReadRequests.Should().ContainSingle("the other clusters would fail the same way");
        harness.Sink.TypedStates.Should().ContainSingle().Which.State.Online.Should().BeFalse();
    }

    [Fact]
    public async Task RefreshNodeState_ANodeWithoutAnInterview_KeepsReadingPastAnAnswerThatOnlyMissesTheCluster()
    {
        var harness = MatterStateHarness.Create();
        var node = harness.MakeNode(0x79);

        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None);

        harness.Adapter.ReadRequests.Should().HaveCount(MatterClusterMapper.MappedClusterIds.Count);
    }

    [Fact]
    public async Task RefreshNodeState_AnInterviewedNodeThatIsUnreachable_ReadsOnceAndStillReportsEveryEndpointOffline()
    {
        var harness = MatterStateHarness.Create();
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");
        var node = harness.MakeNode(0x7A) with
        {
            Endpoints = new ushort[] { 1, 2 },
            EndpointInterviews =
            [
                new StoredEndpointInterview(1, new uint[] { 0x0100 }, new uint[] { MatterClusterMapper.ClusterOnOff }),
                new StoredEndpointInterview(2, new uint[] { 0x0100 }, new uint[] { MatterClusterMapper.ClusterOnOff }),
            ],
        };
        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None);
        harness.Sink.TypedStates.Clear();
        harness.Adapter.ReadRequests.Clear();
        harness.Adapter.ReadFailureCode = MatterClusterReadErrorCodes.PeerUnreachable;
        harness.Adapter.ClearClusters();

        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None);

        harness.Adapter.ReadRequests.Should().ContainSingle();
        harness.Sink.TypedStates.Select(s => s.SourceId).Should().BeEquivalentTo(
            [MatterPlugin.DeviceSourceId(0x7A, 1), MatterPlugin.DeviceSourceId(0x7A, 2)]);
        harness.Sink.TypedStates.Should().OnlyContain(s => !s.State.Online);
    }

    [Fact]
    public async Task RefreshNodeState_RereadsClusters_AndReemitsTypedState_Online()
    {
        var harness = MatterStateHarness.Create();
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");
        var node = harness.MakeNode(0x77);

        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None);

        var emitted = harness.Sink.TypedStates.Should().ContainSingle(
            "a refresh re-reads clusters and re-emits typed state to keep the device fresh").Subject;
        emitted.State.Online.Should().BeTrue("the node answered a cluster read, so it is reachable");
    }

    [Fact]
    public async Task RefreshNodeState_PushFreshWithSnapshot_ReEmitsState_NoClusterRead()
    {
        var harness = MatterStateHarness.CreateWithTime();
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");
        var node = harness.MakeNode(0xF1);

        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None);
        harness.Sink.TypedStates.Should().ContainSingle("initial poll emits state");
        var readsBefore = harness.Adapter.ReadRequests.Count;

        harness.Time!.Advance(TimeSpan.FromSeconds(100));
        SetNodePushFreshness(harness.Plugin, node.NodeId, harness.Time.GetUtcNow());

        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None, skipIfFresh: true);

        harness.Sink.TypedStates.Should().HaveCount(2,
            "an unchanged push-fresh node must be re-published before the host's freshness window lapses");
        harness.Adapter.ReadRequests.Count.Should().Be(readsBefore,
            "re-emitting a cached snapshot must not issue any cluster reads");
        harness.Sink.TypedStates[^1].State.Online.Should().BeTrue(
            "re-emitting the accumulated snapshot means the device is online (subscription alive)");
    }

    [Fact]
    public async Task RefreshNodeState_PushFresh_MultiEndpoint_ReEmitsAllEndpointSources()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 0xF7;

        var node = new StoredNode(Guid.NewGuid(), nodeId, 0x1234, 0x5678, 0x0100u,
            LogicalDeviceId: Guid.NewGuid(), DateTimeOffset.UtcNow,
            Endpoints: new ushort[] { 1, 2 });

        await harness.Plugin.FabricStore.SaveNodeAsync(node, CancellationToken.None);
        await harness.DeliverSubscribeEventAsync(nodeId, 1, MatterClusterMapper.ClusterOnOff, 0, "true");
        await harness.DeliverSubscribeEventAsync(nodeId, 2, MatterClusterMapper.ClusterOnOff, 0, "false");

        SetNodePushFreshness(harness.Plugin, nodeId, DateTimeOffset.UtcNow.AddMinutes(-1));
        var readsBefore = harness.Adapter.ReadRequests.Count;

        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None, skipIfFresh: true);

        harness.Adapter.ReadRequests.Count.Should().Be(readsBefore,
            "re-emitting cached snapshots must not issue any cluster reads");
        harness.Sink.TypedStates.Select(s => s.SourceId).Should().Contain(MatterPlugin.DeviceSourceId(nodeId, 1),
            "ep-1 source must be re-emitted under push-freshness");
        harness.Sink.TypedStates.Select(s => s.SourceId).Should().Contain(MatterPlugin.DeviceSourceId(nodeId, 2),
            "ep-2 source must ALSO be re-emitted (its freshness must not go stale under push)");
    }

    [Fact]
    public async Task RefreshNodeState_PushFreshButNoSnapshot_FallsThroughToRealRead()
    {
        var harness = MatterStateHarness.Create();
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");
        var node = harness.MakeNode(0xF2);

        SetNodePushFreshness(harness.Plugin, node.NodeId, DateTimeOffset.UtcNow.AddMinutes(-1));
        var readsBefore = harness.Adapter.ReadRequests.Count;

        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None, skipIfFresh: true);

        harness.Adapter.ReadRequests.Count.Should().BeGreaterThan(readsBefore,
            "a push-fresh node with NO accumulator snapshot must still perform a real cluster read to seed state");
        harness.Sink.TypedStates.Should().ContainSingle(
            "the real cluster read must produce a state emission");
    }

    [Fact]
    public async Task RefreshNodeState_PreviouslyReachable_ThenAllReadsFail_EmitsOffline()
    {
        var harness = MatterStateHarness.Create();
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");
        var node = harness.MakeNode(0x88);

        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None);
        harness.Sink.TypedStates[^1].State.Online.Should().BeTrue();

        harness.Adapter.ClearClusters();
        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None);

        harness.Sink.TypedStates[^1].State.Online.Should().BeFalse(
            "when no cluster responds the node is unreachable and must be surfaced offline, not stale-but-online");
    }

    [Fact]
    public async Task RefreshNodeState_EmptyObjectRead_IsNotSeededIntoAccumulator()
    {
        var harness = MatterStateHarness.Create();

        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": false}""");
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterTemperatureMeasurement, "{}");

        var node = harness.MakeNode(0xC1);
        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None);

        var sourceId = $"{node.NodeId}:1";
        var snapshot = MatterPluginTestSeam.AccumulatorSnapshot(harness.Plugin, sourceId);

        snapshot.Should().ContainKey(MatterClusterMapper.ClusterOnOff,
            "OnOff returned real attribute data and must be seeded into the accumulator");
        snapshot.Should().NotContainKey(MatterClusterMapper.ClusterTemperatureMeasurement,
            "a '{{}}' response is not presence — HasAnyAttribute must filter it out before seeding");
    }

    [Fact]
    public async Task StatePoll_WhenTheStoredNodeReadFails_StillSweepsTheNodesTheLastGoodReadReturned()
    {
        var storage = new UnreliableObjectStorage();
        var harness = MatterStateHarness.CreateWithManualTime(storage: storage);
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterDescriptor, """{"0":[{"0":256,"1":2}],"1":[6,29]}""");
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");

        var node = harness.MakeNode(0x5A) with { UniqueId = "resolved" };
        await harness.Plugin.FabricStore.SaveNodeAsync(node, CancellationToken.None);
        MatterPluginTestSeam.SetStoredNodesInterviewed(harness.Plugin, true);

        await harness.Plugin.PollOnceAsync(CancellationToken.None);
        var sweptOnAHealthyPass = harness.Sink.TypedStates.Count;
        sweptOnAHealthyPass.Should().BeGreaterThan(0,
            "precondition: the settled sweep must refresh the node while storage is healthy");

        storage.FailReadsOf(MatterFabricStore.NodeIndexKeyFor(harness.InstanceId));
        await harness.Plugin.PollOnceAsync(CancellationToken.None);

        harness.Sink.TypedStates.Count.Should().BeGreaterThan(sweptOnAHealthyPass,
            "the node index being unreadable says nothing about the node itself; skipping every node for the "
            + "whole pass leaves the fleet unrefreshed for as long as storage is unhappy");
    }

    [Fact]
    public async Task StatePoll_WhenTheStoredNodeReadIsUnreadableRatherThanFaulted_KeepsTheFallbackItHad()
    {
        var storage = new UnreliableObjectStorage();
        var (harness, node) = await SweptOnceAsync(storage);
        var sweptOnAHealthyPass = harness.Sink.TypedStates.Count;

        await storage.PutBytesAsync(MatterFabricStore.NodeIndexKeyFor(harness.InstanceId),
            System.Text.Encoding.UTF8.GetBytes("not an index"), options: null, CancellationToken.None);
        await harness.Plugin.PollOnceAsync(CancellationToken.None);

        storage.FailReadsOf(MatterFabricStore.NodeIndexKeyFor(harness.InstanceId));
        await harness.Plugin.PollOnceAsync(CancellationToken.None);

        harness.Sink.TypedStates.Count.Should().BeGreaterThan(sweptOnAHealthyPass,
            "an unreadable index is not evidence the fabric is empty, so a pass that read one must not be "
            + "allowed to replace the node list the last GOOD read returned with nothing");
        harness.Sink.TypedStates[^1].SourceId.Should().Be(MatterPlugin.DeviceSourceId(node.NodeId, 1));
    }

    [Fact]
    public async Task StatePoll_AfterANodeIsRemoved_TheFallbackNeverSweepsItAgain()
    {
        var storage = new UnreliableObjectStorage();
        var (harness, node) = await SweptOnceAsync(storage);

        await harness.DeliverDecommissionResponseAsync(node.NodeId, success: true);
        var afterRemoval = harness.Sink.TypedStates.Count;

        storage.FailReadsOf(MatterFabricStore.NodeIndexKeyFor(harness.InstanceId));
        await harness.Plugin.PollOnceAsync(CancellationToken.None);

        harness.Sink.TypedStates.Skip(afterRemoval).Should().BeEmpty(
            "the source has already been reported removed, so a state change for it re-animates a device the "
            + "backend was told is gone");
    }

    [Fact]
    public async Task StatePoll_WhenARemovalLandsDuringTheStoreRead_TheFallbackDoesNotResurrectTheNode()
    {
        var storage = new UnreliableObjectStorage();
        var (harness, node) = await SweptOnceAsync(storage);

        storage.AfterReadOf(MatterFabricStore.NodeKeyFor(harness.InstanceId, node.NodeId), () =>
            harness.DeliverDecommissionResponseAsync(node.NodeId, success: true).GetAwaiter().GetResult());
        await harness.Plugin.PollOnceAsync(CancellationToken.None);
        var afterRemoval = harness.Sink.TypedStates.Count;

        storage.FailReadsOf(MatterFabricStore.NodeIndexKeyFor(harness.InstanceId));
        await harness.Plugin.PollOnceAsync(CancellationToken.None);

        harness.Sink.TypedStates.Skip(afterRemoval).Should().BeEmpty(
            "a removal that raced the read is still a removal; publishing the pre-removal list over it sweeps "
            + "a decommissioned node for as long as storage stays unhappy");
    }

    private static async Task<(MatterStateHarness Harness, StoredNode Node)> SweptOnceAsync(
        UnreliableObjectStorage storage)
    {
        var harness = MatterStateHarness.CreateWithManualTime(storage: storage);
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterDescriptor, """{"0":[{"0":256,"1":2}],"1":[6,29]}""");
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");

        var node = harness.MakeNode(0x5A) with { UniqueId = "resolved" };
        await harness.Plugin.FabricStore.SaveNodeAsync(node, CancellationToken.None);
        MatterPluginTestSeam.SetStoredNodesInterviewed(harness.Plugin, true);

        await harness.Plugin.PollOnceAsync(CancellationToken.None);
        harness.Sink.TypedStates.Should().NotBeEmpty(
            "precondition: the settled sweep must refresh the node while storage is healthy");
        return (harness, node);
    }

    private sealed class UnreliableObjectStorage : Reeve.PluginAbstractions.ObjectStorage.IObjectStorage
    {
        private readonly FakeObjectStorage _inner = new();
        private string? _failingKey;
        private string? _hookedKey;
        private Action? _afterRead;

        public void FailReadsOf(string key) => _failingKey = key;

        public void AfterReadOf(string key, Action action)
        {
            _hookedKey = key;
            _afterRead = action;
        }

        private void GuardRead(string key)
        {
            if (_failingKey is not null && string.Equals(key, _failingKey, StringComparison.Ordinal))
                throw new IOException("object storage read failed");
        }

        private void FireAfterRead(string key)
        {
            if (_hookedKey is null || !string.Equals(key, _hookedKey, StringComparison.Ordinal)) return;
            var action = _afterRead;
            _hookedKey = null;
            _afterRead = null;
            action?.Invoke();
        }

        public Task<bool> ExistsAsync(string key, CancellationToken ct = default) => _inner.ExistsAsync(key, ct);

        public async Task<Reeve.PluginAbstractions.ObjectStorage.ObjectMetadata?> GetMetadataAsync(string key, CancellationToken ct = default)
        {
            var metadata = await _inner.GetMetadataAsync(key, ct);
            FireAfterRead(key);
            return metadata;
        }

        public async Task<byte[]?> GetBytesAsync(string key, CancellationToken ct = default)
        {
            GuardRead(key);
            var bytes = await _inner.GetBytesAsync(key, ct);
            FireAfterRead(key);
            return bytes;
        }

        public Task PutBytesAsync(string key, ReadOnlyMemory<byte> data,
            Reeve.PluginAbstractions.ObjectStorage.PutOptions? options = null, CancellationToken ct = default)
            => _inner.PutBytesAsync(key, data, options, ct);

        public Task<Stream?> OpenReadAsync(string key, CancellationToken ct = default)
        {
            GuardRead(key);
            return _inner.OpenReadAsync(key, ct);
        }

        public Task PutStreamAsync(string key, Stream source, long? sizeHint = null,
            Reeve.PluginAbstractions.ObjectStorage.PutOptions? options = null, CancellationToken ct = default)
            => _inner.PutStreamAsync(key, source, sizeHint, options, ct);

        public Task<bool> DeleteAsync(string key, CancellationToken ct = default) => _inner.DeleteAsync(key, ct);

        public IAsyncEnumerable<string> ListKeysAsync(string? keyPrefix = null, CancellationToken ct = default)
            => _inner.ListKeysAsync(keyPrefix, ct);

        public Reeve.PluginAbstractions.ObjectStorage.ObjectStorageLimits Limits => _inner.Limits;
    }
}
