using System.Text.Json;
using AwesomeAssertions;
using Reeve.Adapters.Protocol;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterUnresolvedAcrossRestartsTests
{
    private const ulong NodeId = 0x9AC1;

    [Fact]
    public async Task TheUnresolvedClock_SurvivesARestart_AndIsNotTheAdaptersOwnMeasure()
    {
        var storage = new FakeObjectStorage();
        var instanceId = Guid.NewGuid();

        var first = MatterStateHarness.CreateWithManualTime(storage: storage, instanceId: instanceId);
        await first.Plugin.FabricStore.SaveNodeAsync(first.MakeNode(NodeId), CancellationToken.None);
        await DeliverNoAddressAsync(first, NodeId, offlineMs: 60_000);

        first.Time!.Advance(TimeSpan.FromHours(50));
        var restartedAt = first.Time.GetUtcNow();

        var restarted = MatterStateHarness.CreateWithManualTime(storage: storage, instanceId: instanceId);
        restarted.Time!.SetUtcNow(restartedAt);

        (await StatusMarkdownAsync(restarted)).Should().NotContain("### No operational address",
            "the fresh plugin holds no reachability report, so it must not be drawing this table from anything");

        await DeliverNoAddressAsync(restarted, NodeId, offlineMs: 60_000);
        var markdown = await StatusMarkdownAsync(restarted);

        markdown.Should().Contain("### No operational address");
        markdown.Should().Contain("Unresolved for");
        markdown.Should().Contain("| 1 min | 2 d 2 h |",
            "ONE row, both clocks, and the disagreement IS the measurement: the adapter's own number says this node "
            + "went quiet a minute ago, while the durable stamp says it first "
            + "lost its address two days and two hours ago and has outlived the process that recorded it");
    }

    [Fact]
    public async Task ANodeThatRegainsAnAddress_ClearsTheStamp_SoALaterLossStartsAFreshClock()
    {
        var harness = MatterStateHarness.CreateWithManualTime();
        await harness.Plugin.FabricStore.SaveNodeAsync(harness.MakeNode(NodeId), CancellationToken.None);

        await DeliverNoAddressAsync(harness, NodeId, offlineMs: 60_000);
        harness.Time!.Advance(TimeSpan.FromHours(30));

        await DeliverAddressAsync(harness, NodeId);
        (await harness.Plugin.FabricStore.GetNodeAsync(NodeId, CancellationToken.None))!
            .FirstUnresolvedAtUtc.Should().BeNull(
                "a node that answered is not unresolved, and keeping the stamp would make its NEXT outage read as "
                + "having started thirty hours ago");

        harness.Time.Advance(TimeSpan.FromHours(1));
        await DeliverNoAddressAsync(harness, NodeId, offlineMs: 60_000);
        harness.Time.Advance(TimeSpan.FromMinutes(20));
        await DeliverNoAddressAsync(harness, NodeId, offlineMs: 60_000);

        var markdown = await StatusMarkdownAsync(harness);
        markdown.Should().Contain("### No operational address", "precondition: the node is addressless again");
        markdown.Should().Contain("| 1 min | 20 min |",
            "the second outage is twenty minutes old — a resumed clock would read thirty-one hours and argue for "
            + "decommissioning a device that was merely unplugged");
    }

    [Fact]
    public async Task RepeatedAddresslessReports_DoNotMoveTheStampForward()
    {
        var harness = MatterStateHarness.CreateWithManualTime();
        await harness.Plugin.FabricStore.SaveNodeAsync(harness.MakeNode(NodeId), CancellationToken.None);

        await DeliverNoAddressAsync(harness, NodeId, offlineMs: 60_000);
        var stamped = (await harness.Plugin.FabricStore.GetNodeAsync(NodeId, CancellationToken.None))!.FirstUnresolvedAtUtc;
        stamped.Should().NotBeNull("precondition: the first report must have stamped it");

        for (var i = 0; i < 5; i++)
        {
            harness.Time!.Advance(TimeSpan.FromSeconds(30));
            await DeliverNoAddressAsync(harness, NodeId, offlineMs: 60_000 + i * 30_000);
        }

        (await harness.Plugin.FabricStore.GetNodeAsync(NodeId, CancellationToken.None))!
            .FirstUnresolvedAtUtc.Should().Be(stamped,
                "a stamp that advanced with each report would measure how often the adapter speaks, not how long "
                + "the node has been gone — and it would never grow past one report interval");
    }

    [Fact]
    public async Task ANonOwnerRendersTheOwnersRowsWithTheDurableClock()
    {
        var cache = new FakeDistributedCache();
        var storage = new FakeObjectStorage();
        var instanceId = Guid.NewGuid();

        var owner = Replica(WorkloadSessionOwnership.Local, cache, storage, instanceId);
        var peer = Replica(WorkloadSessionOwnership.Remote, cache, storage, instanceId);
        await owner.Plugin.FabricStore.SaveNodeAsync(owner.MakeNode(NodeId), CancellationToken.None);

        await DeliverNoAddressAsync(owner, NodeId, offlineMs: 60_000);
        owner.Time!.Advance(TimeSpan.FromHours(50));
        peer.Time!.SetUtcNow(owner.Time.GetUtcNow());
        await DeliverNoAddressAsync(owner, NodeId, offlineMs: 60_000);
        await owner.Plugin.FlushSessionHealthAsync(CancellationToken.None);

        var markdown = await StatusMarkdownAsync(peer);

        markdown.Should().Contain("### No operational address",
            "precondition: the peer must be rendering the owner's published rows — it receives no frames of its own");
        markdown.Should().Contain("| 1 min | 2 d 2 h |",
            "the durable clock is on the shared node record, so the replica that cannot see the adapter still shows "
            + "the operator the same answer");
    }

    [Fact]
    public async Task ANodeWithNoStamp_RendersAnEmDashRatherThanAZero()
    {
        var harness = MatterStateHarness.CreateWithManualTime();
        await harness.Plugin.FabricStore.SaveNodeAsync(harness.MakeNode(NodeId), CancellationToken.None);

        await DeliverNoAddressAsync(harness, NodeId, offlineMs: 3_600_000);
        var node = (await harness.Plugin.FabricStore.GetNodeAsync(NodeId, CancellationToken.None))!;
        await harness.Plugin.FabricStore.SaveNodeAsync(node with { FirstUnresolvedAtUtc = null }, CancellationToken.None);

        var markdown = await StatusMarkdownAsync(harness);

        markdown.Should().Contain("### No operational address", "precondition: the row is still rendered");
        markdown.Should().Contain("| 60 min | — |",
            "the adapter's own measure is still shown, and with no stamp beside it the honest answer is that this "
            + "plugin has not measured the span — not that it started this instant");
    }

    [Fact]
    public async Task ANodeThatRecoveredWhileTheBackendWasDown_DoesNotCarryItsOldStampIntoTheNextOutage()
    {
        var storage = new FakeObjectStorage();
        var instanceId = Guid.NewGuid();

        var first = MatterStateHarness.CreateWithManualTime(storage: storage, instanceId: instanceId);
        await first.Plugin.FabricStore.SaveNodeAsync(first.MakeNode(NodeId), CancellationToken.None);
        await DeliverNoAddressAsync(first, NodeId, offlineMs: 60_000);
        first.Time!.Advance(TimeSpan.FromHours(50));

        var restarted = MatterStateHarness.CreateWithManualTime(storage: storage, instanceId: instanceId);
        restarted.Time!.SetUtcNow(first.Time.GetUtcNow());
        await restarted.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);
        (await restarted.Plugin.FabricStore.GetNodeAsync(NodeId, CancellationToken.None))!
            .FirstUnresolvedAtUtc.Should().NotBeNull("precondition: the pre-restart stamp is still on the record");

        await DeliverAddressAsync(restarted, NodeId);
        (await restarted.Plugin.FabricStore.GetNodeAsync(NodeId, CancellationToken.None))!
            .FirstUnresolvedAtUtc.Should().BeNull("a node that answered is not unresolved, whoever recorded the stamp");

        restarted.Time.Advance(TimeSpan.FromHours(1));
        await DeliverNoAddressAsync(restarted, NodeId, offlineMs: 60_000);
        restarted.Time.Advance(TimeSpan.FromMinutes(20));
        await DeliverNoAddressAsync(restarted, NodeId, offlineMs: 60_000);

        (await StatusMarkdownAsync(restarted)).Should().Contain("| 1 min | 20 min |",
            "the new outage is twenty minutes old — carrying the old stamp would read fifty-one hours and point the "
            + "operator at the one action that cannot be undone");
    }

    private static MatterStateHarness Replica(
        WorkloadSessionOwnership ownership, FakeDistributedCache cache, FakeObjectStorage storage, Guid instanceId)
    {
        var harness = MatterStateHarness.CreateWithManualTime(cache, storage, instanceId);
        MatterPluginTestSeam.InjectCommandSender(harness.Plugin, new OwnershipStubSender { Ownership = ownership });
        return harness;
    }

    private static async Task<string> StatusMarkdownAsync(MatterStateHarness harness)
    {
        var content = await harness.Plugin.BuildViewAsync("status", CancellationToken.None);
        content.Should().NotBeNull();
        return content!.Payload;
    }

    private static Task DeliverNoAddressAsync(MatterStateHarness harness, ulong nodeId, long offlineMs) =>
        DeliverReachabilityAsync(harness, new MatterNodeReachability(
            nodeId, AddressCount: 0, IsReachable: false, IsResolving: true, TimeOfflineMs: offlineMs));

    private static Task DeliverAddressAsync(MatterStateHarness harness, ulong nodeId) =>
        DeliverReachabilityAsync(harness, new MatterNodeReachability(
            nodeId, AddressCount: 1, IsReachable: true, IsResolving: false, TimeOfflineMs: 0));

    private static Task DeliverReachabilityAsync(MatterStateHarness harness, params MatterNodeReachability[] nodes)
    {
        var evt = new MatterNodeReachabilityEvent(nodes, Timestamp: harness.Time!.GetUtcNow());
        return harness.Plugin.IngestAdapterDataFrameAsync(
            MatterAdapterSessionFrames.DataKinds.NodeReachability,
            JsonSerializer.Serialize(evt, MatterAdapterSessionFrames.PayloadOptions));
    }

    private sealed class OwnershipStubSender : IWorkloadCommandSender
    {
        public WorkloadSessionOwnership Ownership { get; init; } = WorkloadSessionOwnership.Local;

        public ValueTask<WorkloadSessionOwnership> GetSessionOwnershipAsync(string workloadId, CancellationToken ct = default)
            => ValueTask.FromResult(Ownership);

        public ValueTask<WorkloadCommandDispatch> SendAdapterCommandAsync(string workloadId, AdapterCommand command, CancellationToken ct = default)
            => ValueTask.FromResult(new WorkloadCommandDispatch(WorkloadCommandDispatchOutcome.NoSession, 0, 0, 0));

        public Task<WorkloadCommandAwaitResult> SendAdapterCommandAndAwaitAsync(string workloadId, AdapterCommand command, TimeSpan timeout, CancellationToken ct = default)
            => Task.FromResult(new WorkloadCommandAwaitResult(WorkloadCommandAwaitOutcome.Timeout, null!));
    }

    private sealed class FakeDistributedCache : IPluginDistributedCache
    {
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _entries =
            new(StringComparer.Ordinal);

        public Task<string?> GetAsync(string key, CancellationToken ct) =>
            Task.FromResult(_entries.TryGetValue(key, out var v) ? v : null);

        public Task SetAsync(string key, string value, TimeSpan? ttl, CancellationToken ct)
        {
            _entries[key] = value;
            return Task.CompletedTask;
        }

        public Task<bool> TrySetAsync(string key, string value, TimeSpan? ttl, CancellationToken ct) =>
            Task.FromResult(_entries.TryAdd(key, value));

        public Task<string?> GetDeleteAsync(string key, CancellationToken ct) => GetAsync(key, ct);

        public Task RemoveAsync(string key, CancellationToken ct)
        {
            _entries.TryRemove(key, out _);
            return Task.CompletedTask;
        }
    }
}
