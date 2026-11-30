using System.Collections.Concurrent;
using AwesomeAssertions;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;
using Xunit;

namespace Reeve.Plugins.Matter.Tests.VendorPacks;

public sealed class VendorSchemaPushTests
{
    private const string ProcessA = "00000002-0000-4000-8000-000000000002";

    private static string StartedFrame(string processId) =>
        $$"""{"processId":"{{processId}}","version":"1.0.0","startedAtUtc":"2026-01-01T00:00:00Z"}""";

    private static MatterStateHarness Owner(
        StubHttpHandler? http = null, IPluginDistributedCache? cache = null,
        WorkloadSessionOwnership ownership = WorkloadSessionOwnership.Local, string? sources = null)
    {
        var h = MatterStateHarness.CreateWithVendorPacks(
            sources ?? AcmePack.Url, http ?? new StubHttpHandler().ServeAcme(), new LeaseTable().For("a"), cache: cache);
        h.Adapter.Ownership = ownership;
        return h;
    }

    [Fact]
    public async Task The_session_owner_loads_the_pack_schema_into_the_adapter()
    {
        var h = Owner();

        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        var request = h.Adapter.VendorSchemaRequests.Should().ContainSingle().Subject;
        request.Clusters.Select(c => c.Id).Should().Equal(AcmePack.InfoCluster, AcmePack.EffectsCluster);
        request.SchemaHash.Should().Be(h.Plugin.VendorPacks.SchemaHash);
    }

    [Fact]
    public async Task A_replica_the_host_places_on_a_peer_loads_nothing()
    {
        var h = Owner(ownership: WorkloadSessionOwnership.Remote);

        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        h.Adapter.VendorSchemaRequests.Should().BeEmpty();
        h.Plugin.VendorPacks.ForVendor(AcmePack.VendorId).Should().NotBeNull(
            "the peer replica still compiles the pack; it is only the load it stands down from");
    }

    [Fact]
    public async Task A_replica_whose_owner_the_host_will_not_name_still_loads_the_adapter()
    {
        var h = Owner(ownership: WorkloadSessionOwnership.Unknown);

        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        h.Adapter.VendorSchemaRequests.Should().ContainSingle();
    }

    [Fact]
    public async Task A_rebuild_that_leaves_the_schema_unchanged_does_not_load_it_again()
    {
        var http = new StubHttpHandler().ServeAcme(etag: null);
        var h = Owner(http);
        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        http.Serve(AcmePack.Url, AcmePack.ManifestWith(m => m["version"] = "9.9.9"));
        h.Time!.Advance(TimeSpan.FromHours(25));
        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        h.Plugin.VendorPacks.ForVendor(AcmePack.VendorId)!.Version.Should().Be("9.9.9",
            "the second tick must really have rebuilt, or this measures nothing at all");
        h.Adapter.VendorSchemaRequests.Should().ContainSingle();
    }

    [Fact]
    public async Task A_new_adapter_process_is_loaded_again()
    {
        var h = Owner();
        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        await h.Plugin.IngestAdapterDataFrameAsync(
            MatterAdapterSessionFrames.DataKinds.AdapterStarted, StartedFrame(ProcessA));
        await AwaitAsync(h.Plugin.LastVendorSchemaPush);

        h.Adapter.VendorSchemaRequests.Should().HaveCount(2,
            "an adapter process keeps no schema across a restart, so the memo of what it holds is void");
    }

    [Fact]
    public async Task A_replica_that_regains_the_session_loads_the_adapter_again()
    {
        var h = Owner();
        await h.Plugin.IngestAdapterDataFrameAsync(
            MatterAdapterSessionFrames.DataKinds.AdapterStarted, StartedFrame(ProcessA));
        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);
        h.Adapter.VendorSchemaRequests.Should().ContainSingle("the arrangement starts from a loaded adapter");

        h.Adapter.Ownership = WorkloadSessionOwnership.Remote;
        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);
        h.Adapter.Ownership = WorkloadSessionOwnership.Local;
        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        h.Adapter.VendorSchemaRequests.Should().HaveCount(2,
            "the adapter may have restarted while the peer held it, and no frame saying so reaches this replica");
    }

    [Fact]
    public async Task A_rebound_session_loads_the_adapter_again()
    {
        var h = Owner();
        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);
        var sender = MatterPluginTestSeam.CommandSender(h.Plugin)!;

        await h.Plugin.StopAsync(CancellationToken.None);
        await h.Plugin.StartAsync(CancellationToken.None, sender);

        h.Plugin.LastVendorSchemaPush.Should().NotBeNull(
            "the bind launches the load itself; the tick that follows it is a different lane");
        await AwaitAsync(h.Plugin.LastVendorSchemaPush);
        h.Adapter.VendorSchemaRequests.Should().HaveCount(2,
            "a session bound again says nothing about the adapter process behind it");
        await h.Plugin.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task A_schema_frame_over_the_cap_is_never_sent_not_even_when_the_session_rebinds()
    {
        var h = Owner();
        h.Plugin.VendorSchemaFrameCap = 1024;
        var sender = MatterPluginTestSeam.CommandSender(h.Plugin)!;

        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);
        await h.Plugin.StopAsync(CancellationToken.None);
        await h.Plugin.StartAsync(CancellationToken.None, sender);
        await AwaitAsync(h.Plugin.LastVendorSchemaPush);

        h.Adapter.VendorSchemaRequests.Should().BeEmpty();
        h.Plugin.VendorSchemaStatus.Should().NotBeNull().And.Match<MatterVendorSchemaLoadResponse>(r => !r.Success);

        h.Plugin.VendorSchemaFrameCap = MatterAdapterSessionFrames.MaxCommandFrameBytes;
        await h.Plugin.StopAsync(CancellationToken.None);
        await h.Plugin.StartAsync(CancellationToken.None, sender);
        await AwaitAsync(h.Plugin.LastVendorSchemaPush);
        h.Adapter.VendorSchemaRequests.Should().ContainSingle("the same schema loads once it fits");
        await h.Plugin.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task A_cluster_the_adapter_rejects_is_recorded_and_the_rest_stays_loaded()
    {
        var h = Owner();
        h.Adapter.VendorSchemaRejects.Add(AcmePack.EffectsCluster);

        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        h.Plugin.VendorSchemaStatus!.Clusters.Should().Contain(c =>
            c.Id == AcmePack.EffectsCluster && c.Status == VendorSchemaStatuses.Error);
        h.Plugin.VendorSchemaStatus.Clusters.Should().Contain(c =>
            c.Id == AcmePack.InfoCluster && c.Status == VendorSchemaStatuses.Loaded);
    }

    [Fact]
    public async Task A_rejection_the_adapter_writes_at_any_length_is_kept_bounded()
    {
        var h = Owner();
        h.Adapter.VendorSchemaRejects.Add(AcmePack.EffectsCluster);
        h.Adapter.VendorSchemaRejectMessage = new string('m', 5000);

        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        var rejected = h.Plugin.VendorSchemaStatus!.Clusters.Single(c => c.Id == AcmePack.EffectsCluster);
        rejected.Message!.Length.Should().BeLessThan(400);
    }

    [Fact]
    public async Task The_replica_that_loaded_the_adapter_publishes_the_answer_for_the_others()
    {
        var cache = new RecordingCache();
        var h = Owner(cache: cache);

        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        var published = MatterAdapterSessionFrames.ReadPayload(
            await cache.GetAsync(MatterPlugin.VendorSchemaStatusCacheKey, CancellationToken.None), MatterProtocolJson.Default.MatterVendorSchemaLoadResponse);
        published!.SchemaHash.Should().Be(h.Plugin.VendorPacks.SchemaHash);
        published.Clusters.Select(c => c.Id).Should().Equal(AcmePack.InfoCluster, AcmePack.EffectsCluster);
    }

    [Fact]
    public async Task An_answer_the_adapter_never_gave_is_published_to_nobody()
    {
        var cache = new RecordingCache();
        var h = Owner(cache: cache);
        h.Adapter.RespondToVendorSchema = false;

        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        cache.Writes.Should().Be(0, "a replica that heard nothing must not overwrite what a peer published");
    }

    [Fact]
    public async Task A_replica_that_has_compiled_nothing_yet_loads_nothing()
    {
        var h = Owner();

        await h.Plugin.PushVendorSchemaAsync(CancellationToken.None);

        h.Adapter.VendorSchemaRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task A_replica_with_no_configured_sources_clears_nothing_before_its_first_rebuild()
    {
        var h = Owner(sources: "");

        await h.Plugin.PushVendorSchemaAsync(CancellationToken.None);

        h.Adapter.VendorSchemaRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task Deleting_every_configured_source_clears_the_adapter()
    {
        var h = Owner(sources: "");

        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        var request = h.Adapter.VendorSchemaRequests.Should().ContainSingle().Subject;
        request.Clusters.Should().BeEmpty();
        h.Plugin.VendorSchemaStatus!.Success.Should().BeTrue();
    }

    [Fact]
    public async Task A_load_that_finds_no_gateway_session_warns_of_nothing_and_loads_on_the_next_tick()
    {
        var entries = new List<(Microsoft.Extensions.Logging.LogLevel level, string message)>();
        var h = MatterStateHarness.CreateWithVendorPacks(
            AcmePack.Url, new StubHttpHandler().ServeAcme(), new LeaseTable().For("a"),
            logger: new LevelCapturingLogger(entries));
        h.Adapter.NoSessionForVendorSchema = true;
        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        entries.Should().NotContain(e => e.level >= Microsoft.Extensions.Logging.LogLevel.Warning
            && e.message.Contains("vendor schema"));
        h.Plugin.VendorSchemaStatus.Should().BeNull();

        h.Adapter.NoSessionForVendorSchema = false;
        h.Time!.Advance(TimeSpan.FromMinutes(5));
        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        h.Adapter.VendorSchemaRequests.Should().ContainSingle();
        h.Plugin.VendorSchemaStatus!.Success.Should().BeTrue();
    }

    [Fact]
    public async Task A_load_the_adapter_refused_is_retried_on_the_tick_with_the_same_packs()
    {
        var h = Owner();
        h.Adapter.VendorSchemaSuccess = false;
        h.Adapter.VendorSchemaErrorMessage = "the encoding model could not be built";
        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);
        h.Adapter.VendorSchemaRequests.Should().ContainSingle();

        h.Adapter.VendorSchemaSuccess = true;
        h.Time!.Advance(TimeSpan.FromMinutes(16));
        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        h.Adapter.VendorSchemaRequests.Should().HaveCount(2);
        h.Plugin.VendorSchemaStatus!.Success.Should().BeTrue();
    }

    [Fact]
    public async Task A_refused_load_is_not_retried_on_the_very_next_tick()
    {
        var h = Owner();
        h.Adapter.VendorSchemaSuccess = false;
        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        h.Time!.Advance(TimeSpan.FromMinutes(5));
        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        h.Adapter.VendorSchemaRequests.Should().ContainSingle();
    }

    [Fact]
    public async Task A_load_the_adapter_never_answered_is_retried_on_the_tick_with_the_same_packs()
    {
        var h = Owner();
        h.Adapter.RespondToVendorSchema = false;
        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);
        h.Plugin.VendorSchemaStatus.Should().BeNull("nothing was answered, so nothing is known to be loaded");

        h.Adapter.RespondToVendorSchema = true;
        h.Time!.Advance(TimeSpan.FromMinutes(16));
        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        h.Adapter.VendorSchemaRequests.Should().HaveCount(2);
        h.Plugin.VendorSchemaStatus.Should().NotBeNull();
    }

    [Fact]
    public async Task A_load_the_adapter_never_answered_leaves_no_status_for_the_schema_in_force()
    {
        var http = new StubHttpHandler().ServeAcme(etag: null);
        var h = Owner(http);
        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);
        var answered = h.Plugin.VendorSchemaStatus!.SchemaHash;

        http.Serve(AcmePack.Base + "acme-effects.xml", AcmePack.EffectsXmlWithOneMoreCommandField);
        h.Adapter.RespondToVendorSchema = false;
        h.Time!.Advance(TimeSpan.FromHours(25));
        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        h.Plugin.VendorPacks.SchemaHash.Should().NotBe(answered,
            "the pack edit must really have moved the schema, or this measures nothing");
        h.Plugin.VendorSchemaStatus.Should().BeNull("nothing has answered for the schema now in force");
    }

    [Fact]
    public async Task The_published_answer_is_not_read_as_the_status_of_a_later_schema()
    {
        var cache = new RecordingCache();
        var http = new StubHttpHandler().ServeAcme(etag: null);
        var h = Owner(http, cache);
        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        http.Serve(AcmePack.Base + "acme-effects.xml", AcmePack.EffectsXmlWithOneMoreCommandField);
        h.Adapter.RespondToVendorSchema = false;
        h.Time!.Advance(TimeSpan.FromHours(25));
        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        var forTheView = await h.Plugin.VendorSchemaStatusForViewAsync(CancellationToken.None);
        forTheView.Should().BeNull();
    }

    [Fact]
    public async Task An_adapter_that_announced_under_an_in_flight_load_is_loaded_again()
    {
        var h = Owner();
        var (reached, release) = ParkTheNextVendorSchemaLoad(h);

        var tick = Task.Run(() => h.Plugin.RunVendorPackTickAsync(CancellationToken.None));
        await reached.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await h.Plugin.IngestAdapterDataFrameAsync(
            MatterAdapterSessionFrames.DataKinds.AdapterStarted, StartedFrame(ProcessA));
        release.SetResult();
        await tick.WaitAsync(TimeSpan.FromSeconds(10));
        await AwaitAsync(h.Plugin.LastVendorSchemaPush);

        h.Adapter.VendorSchemaRequests.Should().HaveCount(2,
            "the process that answered is not the one that is live now, so its answer settles nothing");
    }

    [Fact]
    public async Task A_reachability_edge_the_load_fired_itself_does_not_send_the_schema_twice()
    {
        var h = Owner();
        MatterPluginTestSeam.SimulatePollCommandPlaneDown(h.Plugin);

        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);
        await AwaitAsync(h.Plugin.LastVendorSchemaPush);

        h.Adapter.VendorSchemaRequests.Should().ContainSingle(
            "the edge came from this very load, over the process it was sent to");
    }

    [Fact]
    public async Task A_load_that_outlives_teardown_neither_faults_nor_publishes()
    {
        var cache = new RecordingCache();
        var h = Owner(cache: cache, ownership: WorkloadSessionOwnership.Remote);
        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);
        h.Adapter.Ownership = WorkloadSessionOwnership.Local;

        var (reached, release) = ParkTheNextVendorSchemaLoad(h);
        MatterPluginTestSeam.SimulatePollCommandPlaneDown(h.Plugin);
        MatterPluginTestSeam.SimulatePollCommandPlaneReachable(h.Plugin);
        var push = h.Plugin.LastVendorSchemaPush!;
        await reached.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await h.Plugin.DisposeAsync();
        release.SetResult();
        await AwaitAsync(push);

        push.IsFaulted.Should().BeFalse("a load must never fault on the gate teardown disposed under it");
        cache.Writes.Should().Be(0, "a torn-down replica must not overwrite the household's status");
        h.Plugin.VendorSchemaStatus.Should().BeNull();
    }

    [Fact]
    public async Task Teardown_waits_out_a_load_that_can_still_finish()
    {
        var h = Owner(ownership: WorkloadSessionOwnership.Remote);
        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);
        h.Adapter.Ownership = WorkloadSessionOwnership.Local;

        var (reached, release) = ParkTheNextVendorSchemaLoad(h);
        MatterPluginTestSeam.SimulatePollCommandPlaneDown(h.Plugin);
        MatterPluginTestSeam.SimulatePollCommandPlaneReachable(h.Plugin);
        var push = h.Plugin.LastVendorSchemaPush!;
        await reached.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var dispose = Task.Run(async () => await h.Plugin.DisposeAsync());
        release.SetResult();
        await dispose.WaitAsync(TimeSpan.FromSeconds(10));

        push.IsCompleted.Should().BeTrue();
    }

    private static (TaskCompletionSource Reached, TaskCompletionSource Release) ParkTheNextVendorSchemaLoad(
        MatterStateHarness h)
    {
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        h.Adapter.OnCommand = command =>
        {
            if (command.CommandKind != MatterAdapterSessionFrames.CommandKinds.VendorSchemaLoad) return;
            h.Adapter.OnCommand = null;
            reached.SetResult();
            release.Task.GetAwaiter().GetResult();
        };
        return (reached, release);
    }

    private static async Task AwaitAsync(Task? t)
    {
        if (t is null) return;
        var done = await Task.WhenAny(t, Task.Delay(TimeSpan.FromSeconds(10)));
        done.Should().BeSameAs(t, "the launched load must complete promptly");
        await t;
    }

    private sealed class RecordingCache : IPluginDistributedCache
    {
        private readonly ConcurrentDictionary<string, string> _entries = new(StringComparer.Ordinal);

        public int Writes { get; private set; }

        public Task<string?> GetAsync(string key, CancellationToken ct) =>
            Task.FromResult(_entries.TryGetValue(key, out var v) ? v : null);

        public Task SetAsync(string key, string value, TimeSpan? ttl, CancellationToken ct)
        {
            Writes++;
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
