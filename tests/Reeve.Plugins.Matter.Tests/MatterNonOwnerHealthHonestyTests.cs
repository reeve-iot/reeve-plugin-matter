using System.Collections.Concurrent;
using System.Text.Json;
using AwesomeAssertions;
using Reeve.Adapters.Protocol;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterNonOwnerHealthHonestyTests
{
    private const ulong NodeId = 0x6;
    private const string AwaitingFirstHeartbeat = "Matter adapter session ready; awaiting first adapter heartbeat.";

    [Fact]
    public async Task ANonOwnerThatNeverHeardFromTheAdapter_StopsReportingTheBlindDegraded()
    {
        var peer = await ReplicaAsync(WorkloadSessionOwnership.Remote, new FakeDistributedCache());

        peer.Plugin.GetHealth().Message.Should().Be(AwaitingFirstHeartbeat,
            "binding the sender is what sets this, and a test that skipped it would be measuring nothing");

        await peer.Plugin.PollOnceAsync(CancellationToken.None);

        peer.Plugin.GetHealth().Message.Should().NotBe(AwaitingFirstHeartbeat,
            "this replica receives no adapter frames at all, so it is not waiting for a heartbeat — it is "
            + "waiting for one that is being delivered somewhere else, and will be for as long as it runs");
        peer.Plugin.GetHealth().Status.Should().Be(PluginHealthStatus.Unknown,
            "nothing has been published, so there is no verdict to render and no grounds for one of its own");
    }

    [Fact]
    public async Task ANonOwner_RendersTheOwnersVerdict_WhicheverItIs()
    {
        var cache = new FakeDistributedCache();
        var owner = await ReplicaAsync(WorkloadSessionOwnership.Local, cache);
        var peer = await ReplicaAsync(WorkloadSessionOwnership.Remote, cache);
        await owner.Plugin.FabricStore.SaveNodeAsync(owner.MakeNode(NodeId), CancellationToken.None);

        await ThreadStatusAsync(owner, isOnline: false);
        var down = owner.Plugin.GetHealth();
        down.Status.Should().Be(PluginHealthStatus.Degraded);
        down.Message.Should().NotBe(AwaitingFirstHeartbeat, "otherwise this proves nothing about adoption");

        await owner.Plugin.FlushSessionHealthAsync(CancellationToken.None);
        await peer.Plugin.PollOnceAsync(CancellationToken.None);

        peer.Plugin.GetHealth().Status.Should().Be(PluginHealthStatus.Degraded,
            "a non-owner that answered Healthy here would hide a real fault behind a routing coin flip — the "
            + "false-reassurance direction this area calls the more dangerous one");
        peer.Plugin.GetHealth().Message.Should().Contain(down.Message!,
            "the verdict has to be the OWNER'S, carried across, and not this replica's own starting state "
            + "which happens to share its status");

        await ThreadStatusAsync(owner, isOnline: true);
        var recovered = owner.Plugin.GetHealth();
        recovered.Status.Should().NotBe(down.Status,
            "the arrangement depends on the owner's verdict actually CHANGING");

        await owner.Plugin.FlushSessionHealthAsync(CancellationToken.None);
        await peer.Plugin.PollOnceAsync(CancellationToken.None);

        peer.Plugin.GetHealth().Status.Should().Be(recovered.Status);
    }

    [Fact]
    public async Task ANonOwner_StopsRenderingAVerdictOlderThanTheStalenessBound()
    {
        var cache = new FakeDistributedCache();
        var owner = await ReplicaAsync(WorkloadSessionOwnership.Local, cache);
        var peer = await ReplicaAsync(WorkloadSessionOwnership.Remote, cache);

        await owner.Plugin.FlushSessionHealthAsync(CancellationToken.None);
        await peer.Plugin.PollOnceAsync(CancellationToken.None);
        peer.Plugin.GetHealth().Status.Should().Be(PluginHealthStatus.Degraded,
            "the fresh snapshot must be rendered first, or the staleness assertion proves nothing");

        peer.Time!.Advance(TimeSpan.FromMinutes(4));
        await peer.Plugin.PollOnceAsync(CancellationToken.None);

        peer.Plugin.GetHealth().Status.Should().Be(PluginHealthStatus.Unknown,
            "four minutes with nothing published is evidence the owner stopped speaking, and a verdict it "
            + "wrote before it went quiet cannot answer for the adapter now");
    }

    [Fact]
    public async Task ANonOwner_WithAnUnreachableCache_SaysItCannotTell()
    {
        var cache = new FakeDistributedCache { Throw = true };
        var peer = await ReplicaAsync(WorkloadSessionOwnership.Remote, cache);

        await peer.Plugin.PollOnceAsync(CancellationToken.None);

        peer.Plugin.GetHealth().Status.Should().Be(PluginHealthStatus.Unknown);
    }

    [Theory]
    [InlineData(WorkloadSessionOwnership.Local)]
    [InlineData(WorkloadSessionOwnership.Unknown)]
    [InlineData(WorkloadSessionOwnership.NoSession)]
    [InlineData(WorkloadSessionOwnership.NoTarget)]
    public async Task AnythingOtherThanAConfirmedPeer_KeepsReportingItsOwnHealth(WorkloadSessionOwnership ownership)
    {
        var cache = new FakeDistributedCache();
        var replica = await ReplicaAsync(ownership, cache);

        await replica.Plugin.PollOnceAsync(CancellationToken.None);

        replica.Plugin.GetHealth().Message.Should().Be(AwaitingFirstHeartbeat,
            "only a CONFIRMED peer is evidence that somebody else can see what this replica cannot; on a "
            + "single-replica install this verdict is the only health the operator has");

        await replica.Plugin.FlushSessionHealthAsync(CancellationToken.None);

        cache.Writes.Should().Be(ownership == WorkloadSessionOwnership.Local ? 1 : 0,
            "rendering a verdict of your own is fail-OPEN because it costs no other replica anything, but the "
            + "shared blob is the OWNER'S and only a replica that confirmed it holds the session may write it; "
            + "the blob is only ever read by a replica that resolved a peer, so a blind publish can only ever "
            + "overwrite a real observation with an empty one");
    }

    [Fact]
    public async Task AnOwnerWhosePresenceLookupFaults_KeepsPublishingSoThePeersDoNotGoBlank()
    {
        var cache = new FakeDistributedCache();
        var owner = await ReplicaAsync(WorkloadSessionOwnership.Unknown, cache);

        await ThreadStatusAsync(owner, isOnline: true);
        await owner.Plugin.FlushSessionHealthAsync(CancellationToken.None);

        cache.Writes.Should().Be(1,
            "the contract says an unanswerable ownership probe is fail-OPEN; standing the publish down over one "
            + "leaves the peers rendering a snapshot that ages out, and their diagnostics go blank");
    }

    [Fact]
    public async Task AReplicaWhoseOwnSessionIsDown_KeepsItsOwnMessage()
    {
        var peer = await ReplicaAsync(WorkloadSessionOwnership.Remote, new FakeDistributedCache());
        await peer.Plugin.StopAsync(CancellationToken.None);
        var own = peer.Plugin.GetHealth().Message;
        own.Should().NotBeNullOrWhiteSpace("the arrangement needs a local message to be overwritten");

        await peer.Plugin.PollOnceAsync(CancellationToken.None);

        peer.Plugin.GetHealth().Message.Should().Be(own,
            "a confirmed peer is grounds for deferring about the ADAPTER, never for overwriting what this "
            + "replica knows about itself");
    }

    private static async Task<MatterStateHarness> ReplicaAsync(
        WorkloadSessionOwnership ownership, FakeDistributedCache cache)
    {
        var harness = MatterStateHarness.CreateWithManualTime(distributedCache: cache);
        await harness.Plugin.StopAsync(CancellationToken.None);
        await harness.Plugin.StartAsync(CancellationToken.None, new OwnershipStubSender { Ownership = ownership });
        return harness;
    }

    private static Task ThreadStatusAsync(MatterStateHarness harness, bool isOnline) =>
        harness.Plugin.IngestAdapterDataFrameAsync(
            MatterAdapterSessionFrames.DataKinds.ThreadStatus,
            JsonSerializer.Serialize(
                new MatterThreadStatusEvent(
                    IsOnline: isOnline,
                    NetworkName: "OpenThread-test",
                    OtbrVersion: "OPENTHREAD/test",
                    Timestamp: harness.Time!.GetUtcNow())
                { RouterCount = 1, ChildCount = 1, Role = "leader", Source = MatterThreadSources.BorderRouter },
                MatterAdapterSessionFrames.PayloadOptions));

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
        private readonly ConcurrentDictionary<string, string> _entries = new(StringComparer.Ordinal);

        public bool Throw { get; set; }

        public int Writes { get; private set; }

        public Task<string?> GetAsync(string key, CancellationToken ct)
        {
            if (Throw) throw new InvalidOperationException("cache unreachable");
            return Task.FromResult(_entries.TryGetValue(key, out var v) ? v : null);
        }

        public Task SetAsync(string key, string value, TimeSpan? ttl, CancellationToken ct)
        {
            if (Throw) throw new InvalidOperationException("cache unreachable");
            Writes++;
            _entries[key] = value;
            return Task.CompletedTask;
        }

        public Task<bool> TrySetAsync(string key, string value, TimeSpan? ttl, CancellationToken ct)
            => Task.FromResult(true);

        public Task<string?> GetDeleteAsync(string key, CancellationToken ct) => GetAsync(key, ct);

        public Task RemoveAsync(string key, CancellationToken ct)
        {
            _entries.TryRemove(key, out _);
            return Task.CompletedTask;
        }
    }
}
