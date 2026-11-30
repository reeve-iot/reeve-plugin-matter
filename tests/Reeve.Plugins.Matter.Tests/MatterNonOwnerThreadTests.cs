using System.Collections.Concurrent;
using System.Reflection;
using AwesomeAssertions;
using Reeve.Adapters.Protocol;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterNonOwnerThreadTests
{
    private const string NamedTlv =
        "0e080000000000010000000300001935060004001fffe0020811111111222222220708fd00000000000000051000112233445566778899aabbccddeeff030f4f70656e5468726561642d31323334010212340c0402a0f7f8";

    private static MatterSessionHealthSnapshot Snapshot(MatterStateHarness harness, MatterThreadStatusEvent? thread) =>
        new(MatterSessionHealth.CurrentSchemaVersion, "owner-pod", harness.Time!.GetUtcNow(),
            nameof(PluginHealthStatus.Healthy), "Matter adapter reachable.", thread,
            new Dictionary<string, MatterNodeHealth>()) { AdapterHeardAtUtc = harness.Time.GetUtcNow() };

    private static MatterThreadStatusEvent Heartbeat(string source, bool isOnline, string? networkName, string? error = null) =>
        new(isOnline, networkName, null, DateTimeOffset.UtcNow)
        { Source = source, Transport = source == MatterThreadSources.BorderRouter ? "rest" : null, Error = error };

    private static async Task<(MatterStateHarness Harness, PeerSender Sender, RecordingCache Cache)> ReplicaAsync()
    {
        var cache = new RecordingCache();
        var harness = MatterStateHarness.CreateWithManualTime(distributedCache: cache);
        var sender = new PeerSender();
        MatterPluginTestSeam.InjectCommandSender(harness.Plugin, sender);
        typeof(MatterPlugin).GetField("_sessionReady", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(harness.Plugin, true);
        return (harness, sender, cache);
    }

    private static void Publish(MatterStateHarness harness, RecordingCache cache, MatterThreadStatusEvent? thread) =>
        cache.Put(MatterSessionHealth.CacheKey, MatterSessionHealth.Serialize(Snapshot(harness, thread)));

    private static void PublishFrom(MatterStateHarness harness, RecordingCache cache, MatterThreadStatusEvent thread,
        string adapterProcessId) =>
        cache.Put(MatterSessionHealth.CacheKey, MatterSessionHealth.Serialize(
            Snapshot(harness, thread) with { AdapterProcessId = adapterProcessId }));

    [Theory]
    [InlineData(MatterThreadSources.None, null, 2)]
    [InlineData(MatterThreadSources.BorderRouter, "Neighbours", 2)]
    [InlineData(MatterThreadSources.BorderRouter, "OpenThread-1234", 1)]
    public async Task A_replica_that_holds_no_session_drops_a_cached_dataset_the_owners_heartbeat_outdates(
        string source, string? networkName, int expectedReads)
    {
        var (harness, sender, cache) = await ReplicaAsync();
        await harness.Plugin.GetContextAsync(CancellationToken.None);

        Publish(harness, cache, Heartbeat(source, source != MatterThreadSources.None, networkName));
        await harness.Plugin.PollOnceAsync(CancellationToken.None);
        await harness.Plugin.GetContextAsync(CancellationToken.None);

        sender.DatasetReads.Should().Be(expectedReads);
    }

    [Fact]
    public async Task A_replica_that_holds_no_session_drops_a_cached_dataset_when_the_owner_reports_a_new_adapter_process()
    {
        var (harness, sender, cache) = await ReplicaAsync();
        var sameNetwork = Heartbeat(MatterThreadSources.BorderRouter, true, "OpenThread-1234");
        PublishFrom(harness, cache, sameNetwork, "process-1");
        await harness.Plugin.PollOnceAsync(CancellationToken.None);
        await harness.Plugin.GetContextAsync(CancellationToken.None);
        await harness.Plugin.PollOnceAsync(CancellationToken.None);
        await harness.Plugin.GetContextAsync(CancellationToken.None);

        PublishFrom(harness, cache, sameNetwork, "process-2");
        await harness.Plugin.PollOnceAsync(CancellationToken.None);
        await harness.Plugin.GetContextAsync(CancellationToken.None);

        sender.DatasetReads.Should().Be(2, "process-1's cache outlives its own snapshots; the restart's does not");
    }

    [Fact]
    public async Task A_snapshot_nobody_has_refreshed_is_no_grounds_to_drop_the_cached_dataset()
    {
        var (harness, sender, cache) = await ReplicaAsync();
        await harness.Plugin.GetContextAsync(CancellationToken.None);

        Publish(harness, cache, Heartbeat(MatterThreadSources.None, false, null));
        harness.Time!.Advance(TimeSpan.FromHours(1));
        await harness.Plugin.PollOnceAsync(CancellationToken.None);
        await harness.Plugin.GetContextAsync(CancellationToken.None);

        sender.DatasetReads.Should().Be(1);
    }

    [Fact]
    public async Task Diagnostics_on_a_replica_that_holds_no_session_report_the_owners_Thread_state()
    {
        var (harness, _, cache) = await ReplicaAsync();
        Publish(harness, cache, Heartbeat(MatterThreadSources.BorderRouter, false, "Home", "border router unreachable"));

        var data = await harness.Plugin.CollectAsync(CancellationToken.None);

        data["threadSource"].Should().Be("border-router");
        data["threadBorderRouterStatus"].Should().Be("offline");
        data["threadError"].Should().Be("border router unreachable");
        data["networkName"].Should().Be("Home");
    }

    [Fact]
    public async Task Diagnostics_on_a_replica_that_can_read_no_owner_snapshot_say_unknown_not_a_frozen_state()
    {
        var (harness, _, _) = await ReplicaAsync();
        await harness.Plugin.IngestAdapterDataFrameAsync(
            MatterAdapterSessionFrames.DataKinds.ThreadStatus,
            System.Text.Json.JsonSerializer.Serialize(
                Heartbeat(MatterThreadSources.BorderRouter, true, "Home"), MatterAdapterSessionFrames.PayloadOptions));

        var data = await harness.Plugin.CollectAsync(CancellationToken.None);

        data["threadBorderRouterStatus"].Should().Be("unknown");
        data["threadSource"].Should().BeNull();
    }

    [Fact]
    public async Task A_non_owner_accepts_when_the_fresh_published_status_sees_the_mesh()
    {
        const string dataset = "000300000F020801020304050607080510000102030405060708090A0B0C0D0E0F03044E657374";
        var (harness, _, cache) = await ReplicaAsync();
        Publish(harness, cache, Heartbeat(MatterThreadSources.None, true, "Nest") with
        {
            BorderRouters = [new MatterBorderRouter("router", "AABBCCDDEEFF0011", "0102030405060708") { NetworkName = "Nest" }],
        });

        var result = await harness.Plugin.AcceptThreadNetworkAsync(dataset, "phone", null, false,
            CancellationToken.None);

        result.Outcome.Should().Be("accepted");
    }

    private sealed class PeerSender : IWorkloadCommandSender
    {
        public int DatasetReads;

        public ValueTask<WorkloadSessionOwnership> GetSessionOwnershipAsync(string workloadId, CancellationToken ct = default)
            => ValueTask.FromResult(WorkloadSessionOwnership.Remote);

        public ValueTask<WorkloadCommandDispatch> SendAdapterCommandAsync(string workloadId, AdapterCommand command, CancellationToken ct = default)
            => ValueTask.FromResult(new WorkloadCommandDispatch(WorkloadCommandDispatchOutcome.Delivered, 1, 1, 0));

        public Task<WorkloadCommandAwaitResult> SendAdapterCommandAndAwaitAsync(
            string workloadId, AdapterCommand command, TimeSpan timeout, CancellationToken ct = default)
        {
            if (command.CommandKind == MatterAdapterSessionFrames.CommandKinds.SetThreadNetwork)
            {
                var payload = System.Text.Json.JsonSerializer.Serialize(
                    new MatterSetThreadNetworkResponse(command.CorrelationId, true), MatterAdapterSessionFrames.PayloadOptions);
                return Task.FromResult(WorkloadCommandAwaitResult.Completed(
                    new AdapterCommandResponse(command.CorrelationId, true, PayloadJson: payload)));
            }
            if (command.CommandKind != MatterAdapterSessionFrames.CommandKinds.GetThreadDataset)
                return Task.FromResult(WorkloadCommandAwaitResult.NoSession);

            Interlocked.Increment(ref DatasetReads);
            var json = $$"""
                {"correlationId":"{{command.CorrelationId}}","success":true,
                 "operationalDatasetTlv":"{{NamedTlv}}","borderAgentId":"AABBCCDDEEFF00112233445566778899"}
                """;
            return Task.FromResult(WorkloadCommandAwaitResult.Completed(
                new AdapterCommandResponse(command.CorrelationId, true, PayloadJson: json)));
        }
    }

    private sealed class RecordingCache : IPluginDistributedCache
    {
        private readonly ConcurrentDictionary<string, string> _entries = new(StringComparer.Ordinal);

        public void Put(string key, string value) => _entries[key] = value;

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
