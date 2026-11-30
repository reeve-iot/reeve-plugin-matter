using System.Collections.Concurrent;
using System.Text.Json;
using AwesomeAssertions;
using Reeve.Adapters.Protocol;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterSharedSessionHealthTests
{
    private const ulong NodeId = 0x6;
    private const ulong SitNodeId = 0x2;

    [Fact]
    public async Task The_owner_publishes_what_it_observed()
    {
        var (harness, cache) = await SettledPluginAsync(WorkloadSessionOwnership.Local);
        await harness.DeliverSubscribeEventAsync(NodeId, 1, MatterClusterMapper.ClusterOnOff, 0, "true");

        await harness.Plugin.FlushSessionHealthAsync(CancellationToken.None);

        cache.Writes.Should().Be(1);
        var published = MatterSessionHealth.Deserialize(cache.LastValue!);
        published!.Nodes.Should().ContainKey(NodeId.ToString());
        published.Nodes[NodeId.ToString()].LastPushUtc.Should().NotBeNull();
    }

    [Fact]
    public async Task The_publish_loop_is_what_publishes_it()
    {
        var (harness, cache) = await SettledPluginAsync(WorkloadSessionOwnership.Local);
        await harness.DeliverSubscribeEventAsync(NodeId, 1, MatterClusterMapper.ClusterOnOff, 0, "true");

        using var cts = new CancellationTokenSource();
        var loop = MatterPluginTestSeam.RunSessionHealthPublishLoop(harness.Plugin, cts.Token);

        for (var attempt = 0; attempt < 200 && cache.Writes == 0; attempt++)
        {
            harness.Time!.Advance(TimeSpan.FromSeconds(5));
            await Task.Delay(10);
        }

        await cts.CancelAsync();
        await loop;
        cache.Writes.Should().BeGreaterThan(0, "the loop ticks and the flush is in its body");
    }

    [Fact]
    public async Task A_peer_replica_never_publishes()
    {
        var (harness, cache) = await SettledPluginAsync(WorkloadSessionOwnership.Remote);
        await harness.DeliverSubscribeEventAsync(NodeId, 1, MatterClusterMapper.ClusterOnOff, 0, "true");

        await harness.Plugin.FlushSessionHealthAsync(CancellationToken.None);

        cache.Writes.Should().Be(0,
            "a replica that lost the session mid-flush would otherwise overwrite the real owner's blob with "
            + "what it saw before the handover, republishing stale state as current");
    }

    [Fact]
    public async Task A_replica_that_does_not_hold_the_session_asks_who_does_once_per_heartbeat()
    {
        var (harness, _) = await SettledPluginAsync(WorkloadSessionOwnership.Remote);
        var sender = new OwnershipStubSender { Ownership = WorkloadSessionOwnership.Remote };
        MatterPluginTestSeam.InjectCommandSender(harness.Plugin, sender);

        using var cts = new CancellationTokenSource();
        var loop = MatterPluginTestSeam.RunSessionHealthPublishLoop(harness.Plugin, cts.Token);

        const int minutes = 10;
        for (var tick = 0; tick < minutes * 12; tick++)
        {
            await harness.DeliverSubscribeEventAsync(NodeId, 1, MatterClusterMapper.ClusterOnOff, 0, "true");
            harness.Time!.Advance(TimeSpan.FromSeconds(5));
            await Task.Delay(10);
        }

        await cts.CancelAsync();
        await loop;
        sender.OwnershipChecks.Should().BeInRange(1, minutes + 1,
            "a replica told it does not hold the session asks again on the heartbeat, not on every tick");
    }

    [Fact]
    public async Task A_replica_that_takes_the_session_over_publishes_within_one_heartbeat()
    {
        var (harness, cache) = await SettledPluginAsync(WorkloadSessionOwnership.Remote);
        var sender = new OwnershipStubSender { Ownership = WorkloadSessionOwnership.Remote };
        MatterPluginTestSeam.InjectCommandSender(harness.Plugin, sender);
        await harness.DeliverSubscribeEventAsync(NodeId, 1, MatterClusterMapper.ClusterOnOff, 0, "true");
        await harness.Plugin.FlushSessionHealthAsync(CancellationToken.None);

        sender.Ownership = WorkloadSessionOwnership.Local;
        harness.Time!.Advance(TimeSpan.FromMinutes(1));
        await harness.Plugin.FlushSessionHealthAsync(CancellationToken.None);

        cache.Writes.Should().Be(1,
            "readers stop trusting a blob after three minutes, so the new holder must be publishing well before");
    }

    [Fact]
    public async Task The_holder_publishes_a_fresh_edge_within_five_seconds()
    {
        var (harness, cache) = await SettledPluginAsync(WorkloadSessionOwnership.Local);
        await harness.DeliverSubscribeEventAsync(NodeId, 1, MatterClusterMapper.ClusterOnOff, 0, "true");
        await harness.Plugin.FlushSessionHealthAsync(CancellationToken.None);

        harness.Time!.Advance(TimeSpan.FromMinutes(10));
        await harness.Plugin.FlushSessionHealthAsync(CancellationToken.None);
        harness.Time.Advance(TimeSpan.FromSeconds(5));
        await harness.DeliverSubscribeEventAsync(NodeId, 1, MatterClusterMapper.ClusterOnOff, 0, "false");
        await harness.Plugin.FlushSessionHealthAsync(CancellationToken.None);

        cache.Writes.Should().Be(3, "the fresh edge publishes before another heartbeat");
    }

    [Fact]
    public async Task A_health_verdict_change_is_published_before_the_heartbeat()
    {
        var (harness, cache) = await SettledPluginAsync(WorkloadSessionOwnership.Local);
        await harness.Plugin.FlushSessionHealthAsync(CancellationToken.None);
        var health = new AdapterHealthMessage("matter", "test", AdapterStatus.Degraded, "1.0.0",
            Capabilities: Array.Empty<string>(), LastErrorMessage: "test degradation",
            Timestamp: harness.Time!.GetUtcNow());
        await harness.Plugin.IngestAdapterDataFrameAsync(MatterAdapterSessionFrames.DataKinds.AdapterHealth,
            JsonSerializer.Serialize(health, WireJson.ReflectionPayloadOptions));

        harness.Time!.Advance(TimeSpan.FromSeconds(5));
        await harness.Plugin.FlushSessionHealthAsync(CancellationToken.None);

        cache.Writes.Should().Be(2);
        MatterSessionHealth.Deserialize(cache.LastValue!)!.OwnerHealthStatus.Should().Be("Degraded");
    }

    [Fact]
    public async Task A_time_driven_no_address_edge_is_published_before_the_heartbeat()
    {
        var (harness, cache) = await SettledPluginAsync(WorkloadSessionOwnership.Local);
        await harness.Plugin.FlushSessionHealthAsync(CancellationToken.None);
        harness.Time!.Advance(TimeSpan.FromSeconds(30));
        await DeliverNoAddressAsync(harness, NodeId);
        await harness.DeliverSubscribeEventAsync(NodeId, 1, MatterClusterMapper.ClusterOnOff, 0, "true");
        await harness.Plugin.FlushSessionHealthAsync(CancellationToken.None);
        harness.Time.Advance(TimeSpan.FromMinutes(9) + TimeSpan.FromSeconds(30));
        await DeliverNoAddressAsync(harness, NodeId);
        await harness.Plugin.FlushSessionHealthAsync(CancellationToken.None);
        var writesBeforeEdge = cache.Writes;

        harness.Time.Advance(TimeSpan.FromSeconds(30));
        await harness.Plugin.FlushSessionHealthAsync(CancellationToken.None);

        cache.Writes.Should().Be(writesBeforeEdge + 1);
        MatterSessionHealth.Deserialize(cache.LastValue!)!.Nodes[NodeId.ToString()].HasNoKnownAddress.Should().BeTrue();
    }

    [Fact]
    public async Task Identical_thread_status_with_fresh_border_router_address_lists_does_not_publish()
    {
        var (harness, cache) = await SettledPluginAsync(WorkloadSessionOwnership.Local);
        MatterThreadStatusEvent Report() => new(true, "mesh", null, harness.Time!.GetUtcNow())
        {
            Source = MatterThreadSources.BorderRouter,
            BorderRouters =
            [
                new MatterBorderRouter("router", "0011223344556677", "8899AABBCCDDEEFF")
                {
                    Addresses = new[] { "fd00::1", "192.0.2.1" },
                },
            ],
        };

        await harness.Plugin.IngestAdapterDataFrameAsync(MatterAdapterSessionFrames.DataKinds.ThreadStatus,
            JsonSerializer.Serialize(Report(), MatterAdapterSessionFrames.PayloadOptions));
        await harness.Plugin.FlushSessionHealthAsync(CancellationToken.None);
        var writes = cache.Writes;

        harness.Time!.Advance(TimeSpan.FromSeconds(30));
        await harness.Plugin.IngestAdapterDataFrameAsync(MatterAdapterSessionFrames.DataKinds.ThreadStatus,
            JsonSerializer.Serialize(Report(), MatterAdapterSessionFrames.PayloadOptions));
        await harness.Plugin.FlushSessionHealthAsync(CancellationToken.None);

        cache.Writes.Should().Be(writes, "fresh address lists with equal contents describe the same Thread state");
    }

    [Fact]
    public async Task A_border_router_whose_active_timestamp_changed_publishes()
    {
        var (harness, cache) = await SettledPluginAsync(WorkloadSessionOwnership.Local);
        MatterThreadStatusEvent Report(string timestamp) => new(true, "mesh", null, harness.Time!.GetUtcNow())
        {
            Source = MatterThreadSources.BorderRouter,
            BorderRouters = [new MatterBorderRouter("router", "0011223344556677", "8899AABBCCDDEEFF") { ActiveTimestamp = timestamp }],
        };

        await harness.Plugin.IngestAdapterDataFrameAsync(MatterAdapterSessionFrames.DataKinds.ThreadStatus,
            JsonSerializer.Serialize(Report("0000000000000001"), MatterAdapterSessionFrames.PayloadOptions));
        await harness.Plugin.FlushSessionHealthAsync(CancellationToken.None);
        var writes = cache.Writes;

        harness.Time!.Advance(TimeSpan.FromSeconds(30));
        await harness.Plugin.IngestAdapterDataFrameAsync(MatterAdapterSessionFrames.DataKinds.ThreadStatus,
            JsonSerializer.Serialize(Report("0000000000000101"), MatterAdapterSessionFrames.PayloadOptions));
        await harness.Plugin.FlushSessionHealthAsync(CancellationToken.None);

        cache.Writes.Should().BeGreaterThan(writes, "a router that differs only in its Active Timestamp is a different Thread state");
    }

    [Fact]
    public async Task Steady_subscription_reports_do_not_publish_between_heartbeats()
    {
        var (harness, cache) = await SettledPluginAsync(WorkloadSessionOwnership.Local);
        await harness.DeliverSubscribeEventAsync(NodeId, 1, MatterClusterMapper.ClusterOnOff, 0, "true");
        await harness.Plugin.FlushSessionHealthAsync(CancellationToken.None);

        for (var i = 0; i < 10; i++)
        {
            harness.Time!.Advance(TimeSpan.FromSeconds(5));
            await harness.DeliverSubscribeEventAsync(NodeId, 1, MatterClusterMapper.ClusterOnOff, 0, "true");
            await harness.Plugin.FlushSessionHealthAsync(CancellationToken.None);
        }

        cache.Writes.Should().Be(1, "reports keep the node fresh but do not change its health edge");
    }

    [Fact]
    public async Task A_fresh_to_stale_edge_is_published_before_the_heartbeat()
    {
        var (harness, cache) = await SettledPluginAsync(WorkloadSessionOwnership.Local);
        await harness.Plugin.FlushSessionHealthAsync(CancellationToken.None);
        harness.Time!.Advance(TimeSpan.FromSeconds(30));
        await harness.DeliverSubscribeEventAsync(NodeId, 1, MatterClusterMapper.ClusterOnOff, 0, "true");
        await harness.Plugin.FlushSessionHealthAsync(CancellationToken.None);

        harness.Time.Advance(TimeSpan.FromMinutes(9) + TimeSpan.FromSeconds(30));
        await harness.Plugin.FlushSessionHealthAsync(CancellationToken.None);
        harness.Time.Advance(TimeSpan.FromSeconds(30));
        await harness.Plugin.FlushSessionHealthAsync(CancellationToken.None);

        cache.Writes.Should().Be(4, "the stale edge publishes between heartbeat writes");
    }

    [Fact]
    public async Task A_burst_of_stamps_inside_one_window_is_published_once()
    {
        var (harness, cache) = await SettledPluginAsync(WorkloadSessionOwnership.Local);

        for (var i = 0; i < 20; i++)
            await harness.DeliverSubscribeEventAsync(NodeId, 1, MatterClusterMapper.ClusterOnOff, 0, "true");

        await harness.Plugin.FlushSessionHealthAsync(CancellationToken.None);
        await harness.Plugin.FlushSessionHealthAsync(CancellationToken.None);

        cache.Writes.Should().Be(1, "the second flush had nothing new to say and no heartbeat was due");
    }

    [Fact]
    public async Task A_quiet_fabric_still_heartbeats_so_the_blobs_age_measures_the_OWNER()
    {
        var (harness, cache) = await SettledPluginAsync(WorkloadSessionOwnership.Local);
        await harness.DeliverSubscribeEventAsync(NodeId, 1, MatterClusterMapper.ClusterOnOff, 0, "true");
        await harness.Plugin.FlushSessionHealthAsync(CancellationToken.None);

        harness.Time!.Advance(TimeSpan.FromMinutes(2));
        await harness.Plugin.FlushSessionHealthAsync(CancellationToken.None);

        cache.Writes.Should().Be(2,
            "without a heartbeat the blob's age would measure how chatty the FABRIC is, and a reader could "
            + "never tell a quiet household from an owner that died");
    }

    [Fact]
    public async Task A_peer_replica_renders_the_owners_observation()
    {
        var (owner, peer, cache) = await HouseholdAsync();
        await owner.DeliverSubscribeEventAsync(NodeId, 1, MatterClusterMapper.ClusterOnOff, 0, "true");
        await owner.Plugin.FlushSessionHealthAsync(CancellationToken.None);
        cache.Writes.Should().Be(1);

        var markdown = await StatusMarkdownAsync(peer);

        markdown.Should().Contain("ok (", "the fabric is healthy and the owner said so");
        markdown.Should().NotContain("does not hold the adapter session",
            "there is no need for the fallback note when the owner's observation is in hand");
        markdown.Should().Contain("the replica holding the adapter session",
            "second-hand data must say so — 'whose observation is this, and how old' is the question nobody "
            + "could answer while the page was being misread");
    }

    [Fact]
    public async Task A_peer_replica_honours_the_publishers_granted_interval()
    {
        var (owner, peer, _) = await HouseholdAsync();
        await owner.Plugin.FabricStore.SaveNodeAsync(owner.MakeNode(SitNodeId), CancellationToken.None);
        await owner.Plugin.HandleAdapterDataFrameAsync(
            MatterAdapterSessionFrames.DataKinds.SubscriptionEstablished,
            TestWire.Serialize(new MatterSubscriptionEstablishedEvent(
                CorrelationId: Guid.NewGuid(), SubscriptionId: 1, NodeId: SitNodeId, EndpointId: 1,
                ClusterId: MatterClusterMapper.ClusterOnOff, GrantedMaxIntervalSeconds: 43200,
                Timestamp: DateTimeOffset.UtcNow)));

        Advance(TimeSpan.FromMinutes(30), owner, peer);
        await owner.Plugin.FlushSessionHealthAsync(CancellationToken.None);

        var markdown = await StatusMarkdownAsync(peer);

        markdown.Should().Contain("ok (",
            "pinned explicitly: without it this test would also pass when the reader renders NOTHING, which "
            + "is the failure mode of a shared session");
        markdown.Should().NotContain("STALE",
            "the grant must travel with the stamp; without it the reader falls back to the 600 s floor and "
            + "calls a node stale 23.5 hours before its publisher promised anything");
    }

    [Fact]
    public async Task A_peer_replica_draws_no_verdict_from_a_blob_whose_owner_went_silent()
    {
        var (owner, peer, _) = await HouseholdAsync();
        await owner.DeliverSubscribeEventAsync(NodeId, 1, MatterClusterMapper.ClusterOnOff, 0, "true");
        await owner.Plugin.FlushSessionHealthAsync(CancellationToken.None);

        Advance(TimeSpan.FromMinutes(10), peer);

        var markdown = await StatusMarkdownAsync(peer);

        markdown.Should().NotContain("STALE",
            "nobody has published for ten minutes, so this says nothing about the NODES — it says the owner "
            + "stopped reporting, which is the distinction the frozen map could not make");
        markdown.Should().Contain("does not hold the adapter session");

        markdown.Should().Contain("10 min old");
        markdown.Should().Contain("not in the devices");
    }

    [Fact]
    public async Task A_cache_that_throws_costs_the_owner_nothing()
    {
        var (harness, cache) = await SettledPluginAsync(WorkloadSessionOwnership.Local);
        cache.Throw = true;
        await harness.DeliverSubscribeEventAsync(NodeId, 1, MatterClusterMapper.ClusterOnOff, 0, "true");

        var flush = async () => await harness.Plugin.FlushSessionHealthAsync(CancellationToken.None);
        await flush.Should().NotThrowAsync("publishing diagnostics is not worth a single dropped frame");

        var markdown = await StatusMarkdownAsync(harness);
        markdown.Should().Contain("ok (", "the owner renders from its OWN maps and never needs the cache");
    }

    [Fact]
    public async Task A_peer_replica_falls_back_when_the_cache_throws()
    {
        var (owner, peer, cache) = await HouseholdAsync();
        await owner.DeliverSubscribeEventAsync(NodeId, 1, MatterClusterMapper.ClusterOnOff, 0, "true");
        await owner.Plugin.FlushSessionHealthAsync(CancellationToken.None);
        cache.Throw = true;

        var markdown = await StatusMarkdownAsync(peer);

        markdown.Should().Contain("does not hold the adapter session");
        markdown.Should().NotContain("STALE");
    }

    [Fact]
    public async Task Without_the_cache_capability_the_owner_publishes_nothing_and_says_nothing()
    {
        var messages = new List<string>();
        var harness = MatterStateHarness.CreateWithLogger(new CapturingLogger(messages));
        MatterPluginTestSeam.InjectCommandSender(harness.Plugin, new OwnershipStubSender());
        await harness.Plugin.FabricStore.SaveNodeAsync(harness.MakeNode(NodeId), CancellationToken.None);
        await harness.DeliverSubscribeEventAsync(NodeId, 1, MatterClusterMapper.ClusterOnOff, 0, "true");

        var flush = async () => await harness.Plugin.FlushSessionHealthAsync(CancellationToken.None);

        await flush.Should().NotThrowAsync();
        messages.Should().NotContain(m => m.Contains("Could not publish session health"),
            "'cache' is an OPTIONAL permission; an install that has not granted it keeps the Phase-1 "
            + "behaviour rather than logging on every tick about a capability the operator declined");
    }

    private static async Task<(MatterStateHarness Owner, MatterStateHarness Peer, FakeDistributedCache Cache)>
        HouseholdAsync()
    {
        var cache = new FakeDistributedCache();
        var storage = new FakeObjectStorage();
        var instanceId = Guid.NewGuid();

        var owner = Replica(WorkloadSessionOwnership.Local, cache, storage, instanceId);
        var peer = Replica(WorkloadSessionOwnership.Remote, cache, storage, instanceId);
        await owner.Plugin.FabricStore.SaveNodeAsync(owner.MakeNode(NodeId), CancellationToken.None);
        return (owner, peer, cache);
    }

    private static MatterStateHarness Replica(
        WorkloadSessionOwnership ownership, FakeDistributedCache cache,
        FakeObjectStorage storage, Guid instanceId)
    {
        var harness = MatterStateHarness.CreateWithManualTime(cache, storage, instanceId);
        MatterPluginTestSeam.InjectCommandSender(harness.Plugin, new OwnershipStubSender { Ownership = ownership });
        return harness;
    }

    private static void Advance(TimeSpan amount, params MatterStateHarness[] harnesses)
    {
        foreach (var harness in harnesses) harness.Time!.Advance(amount);
    }

    private static async Task<string> StatusMarkdownAsync(MatterStateHarness harness)
    {
        var content = await harness.Plugin.BuildViewAsync("status", CancellationToken.None);
        content.Should().NotBeNull();
        return content!.Payload;
    }

    private static async Task<(MatterStateHarness Harness, FakeDistributedCache Cache)> SettledPluginAsync(
        WorkloadSessionOwnership ownership, FakeDistributedCache? cache = null)
    {
        cache ??= new FakeDistributedCache();
        var harness = MatterStateHarness.CreateWithManualTime(distributedCache: cache);
        MatterPluginTestSeam.InjectCommandSender(harness.Plugin, new OwnershipStubSender { Ownership = ownership });
        await harness.Plugin.FabricStore.SaveNodeAsync(harness.MakeNode(NodeId), CancellationToken.None);
        return (harness, cache);
    }

    private static Task DeliverNoAddressAsync(MatterStateHarness harness, ulong nodeId)
    {
        var evt = new MatterNodeReachabilityEvent(
            [new MatterNodeReachability(nodeId, AddressCount: 0, IsReachable: false, IsResolving: true,
                TimeOfflineMs: 0)], Timestamp: harness.Time!.GetUtcNow());
        return harness.Plugin.IngestAdapterDataFrameAsync(MatterAdapterSessionFrames.DataKinds.NodeReachability,
            JsonSerializer.Serialize(evt, MatterAdapterSessionFrames.PayloadOptions));
    }

    private sealed class OwnershipStubSender : IWorkloadCommandSender
    {
        private int _ownershipChecks;

        public WorkloadSessionOwnership Ownership { get; set; } = WorkloadSessionOwnership.Local;
        public int OwnershipChecks => Volatile.Read(ref _ownershipChecks);

        public ValueTask<WorkloadSessionOwnership> GetSessionOwnershipAsync(string workloadId, CancellationToken ct = default)
        {
            Interlocked.Increment(ref _ownershipChecks);
            return ValueTask.FromResult(Ownership);
        }

        public ValueTask<WorkloadCommandDispatch> SendAdapterCommandAsync(string workloadId, AdapterCommand command, CancellationToken ct = default)
            => ValueTask.FromResult(new WorkloadCommandDispatch(WorkloadCommandDispatchOutcome.NoSession, 0, 0, 0));

        public Task<WorkloadCommandAwaitResult> SendAdapterCommandAndAwaitAsync(string workloadId, AdapterCommand command, TimeSpan timeout, CancellationToken ct = default)
            => Task.FromResult(new WorkloadCommandAwaitResult(WorkloadCommandAwaitOutcome.Timeout, null!));
    }

    private sealed class FakeDistributedCache : IPluginDistributedCache
    {
        private readonly ConcurrentDictionary<string, string> _entries = new(StringComparer.Ordinal);

        public int Writes { get; private set; }
        public string? LastValue { get; private set; }
        public bool Throw { get; set; }

        public Task<string?> GetAsync(string key, CancellationToken ct)
        {
            if (Throw) throw new InvalidOperationException("cache unreachable");
            return Task.FromResult(_entries.TryGetValue(key, out var v) ? v : null);
        }

        public Task SetAsync(string key, string value, TimeSpan? ttl, CancellationToken ct)
        {
            if (Throw) throw new InvalidOperationException("cache unreachable");
            Writes++;
            LastValue = value;
            _entries[key] = value;
            return Task.CompletedTask;
        }

        public Task<bool> TrySetAsync(string key, string value, TimeSpan? ttl, CancellationToken ct)
        {
            if (Throw) throw new InvalidOperationException("cache unreachable");
            if (!_entries.TryAdd(key, value))
            {
                return Task.FromResult(false);
            }

            Writes++;
            LastValue = value;
            return Task.FromResult(true);
        }

        public Task<string?> GetDeleteAsync(string key, CancellationToken ct) => GetAsync(key, ct);

        public Task RemoveAsync(string key, CancellationToken ct)
        {
            _entries.TryRemove(key, out _);
            return Task.CompletedTask;
        }
    }
}
