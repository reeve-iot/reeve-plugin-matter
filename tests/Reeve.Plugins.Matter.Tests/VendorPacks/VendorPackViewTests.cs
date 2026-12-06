using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AwesomeAssertions;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;
using Reeve.Plugins.Matter.VendorPacks;
using Xunit;

namespace Reeve.Plugins.Matter.Tests.VendorPacks;

public sealed class VendorPackViewTests
{
    private static async Task<string> ViewAsync(MatterStateHarness h) =>
        (await h.Plugin.BuildViewAsync("endpoints", CancellationToken.None))!.Payload;

    private static async Task<MatterStateHarness> TickAsync(StubHttpHandler http)
    {
        var h = MatterStateHarness.CreateWithVendorPacks(AcmePack.Url, http, new LeaseTable().For("a"));
        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);
        return h;
    }

    private static StubHttpHandler ServingManifest(string manifest) =>
        new StubHttpHandler().ServeAcme().Serve(AcmePack.Url, manifest, "\"edited\"");

    [Fact]
    public async Task A_matched_cluster_names_its_pack_profile_fields_and_adapter_status()
    {
        var h = await AcmeDevice.CommissionAsync();

        var view = await ViewAsync(h);

        view.Should().Contain("Pack: **acme 2026.09.11**")
            .And.Contain("profile: Acme Strip")
            .And.Contain("Planned: `light.effect`")
            .And.Contain("Adapter: loaded");
    }

    [Fact]
    public async Task Pack_sources_are_listed_with_their_state()
    {
        var h = await AcmeDevice.CommissionAsync();

        var view = await ViewAsync(h);

        view.Should().Contain("## Vendor pack sources").And.Contain("http://packs.test/acme/pack.json")
            .And.Contain("acme");
    }

    [Fact]
    public async Task With_no_source_configured_the_view_carries_no_pack_section()
    {
        var h = MatterStateHarness.Create();
        await AcmeDevice.CommissionNodeAsync(h, AcmeDevice.NodeId);

        (await ViewAsync(h)).Should().NotContain("Vendor pack sources");
    }

    [Fact]
    public async Task A_binding_that_did_not_apply_says_why()
    {
        var h = await AcmeDevice.CommissionAsync(accepted: [AcmePack.SetSpeed]);

        (await ViewAsync(h)).Should().Contain("the device does not accept StartEffect");
    }

    [Fact]
    public async Task A_planned_field_the_descriptor_refused_is_named_rather_than_silently_missing()
    {
        var h = await AcmeDevice.CommissionAsync(plugNotLight: true);

        (await ViewAsync(h)).Should().Contain("Planned fields the descriptor refused")
            .And.Contain("light.effect does not apply to");
    }

    [Fact]
    public async Task A_state_field_the_device_has_not_reported_reads_as_awaited()
    {
        var h = await AcmeDevice.CommissionAsync();

        var view = await ViewAsync(h);

        view.Should().Contain("`light.effect` on 42:1 — not reported yet");
        Occurrences(view, "`light.effect` on 42:1").Should().Be(1,
            "the field belongs to the one endpoint and cluster the pack bound it on");
    }

    [Fact]
    public async Task Once_the_device_reports_it_the_same_field_reads_as_reported()
    {
        var h = await AcmeDevice.CommissionAsync();

        await h.DeliverSubscribeEventAsync(AcmeDevice.NodeId, 2, AcmePack.EffectsCluster, AcmePack.ActiveEffect, "19");

        (await ViewAsync(h)).Should().Contain("`light.effect` on 42:1 — reported by the device")
            .And.NotContain("on 42:1 — not reported yet");
    }

    [Fact]
    public async Task A_value_that_did_not_map_back_is_counted_for_the_operator()
    {
        var h = await AcmeDevice.CommissionAsync();

        await h.DeliverSubscribeEventAsync(AcmeDevice.NodeId, 2, AcmePack.EffectsCluster, AcmePack.ActiveEffect, "77");

        (await ViewAsync(h)).Should().Contain("1 device value(s) did not map back through a pack table");
    }

    [Fact]
    public async Task A_broken_zap_file_is_shown_and_the_plugin_is_still_up()
    {
        var http = new StubHttpHandler()
            .Serve(AcmePack.Url, AcmePack.Manifest, "\"v1\"")
            .Serve("http://packs.test/acme/acme-info.xml", AcmePack.InfoXml)
            .Serve("http://packs.test/acme/acme-effects.xml", "<configurator>");
        var h = await TickAsync(http);

        (await ViewAsync(h)).Should().Contain("malformed XML");
        h.Plugin.VendorPacks.Accepted.Should().ContainSingle("the manifest and the other file still load");
    }

    [Fact]
    public async Task An_unmatched_manufacturer_cluster_is_named_in_one_line()
    {
        var h = await AcmeDevice.CommissionAsync(loadPacks: false);

        var view = await ViewAsync(h);

        view.Should().Contain("No vendor pack maps `0xFFF1FC00`, `0xFFF1FC10`")
            .And.Contain("none has been read yet");
        view.Should().NotContain("packFormat").And.NotContain("<cluster");
    }

    [Fact]
    public async Task A_cluster_the_pack_already_maps_is_not_named_unmapped()
    {
        var h = await AcmeDevice.CommissionAsync();

        (await ViewAsync(h)).Should().NotContain("No vendor pack maps");
    }

    [Fact]
    public async Task Pack_controlled_text_reaches_the_view_as_text_rather_than_markup()
    {
        const string version = "1.0 [CLICK](https://evil.test) <img src=x onerror=alert(1)>";
        const string profile = "**Bold** <b>html</b> | pipe";
        var info = AcmePack.InfoXml.Replace("</configurator>",
            "<cluster manufacturerCode=\"0xFFF1\">"
            + "<name>[LINK](https://evil.test) *md* &lt;b&gt;</name><code>0xFC20</code></cluster>"
            + "<cluster manufacturerCode=\"0xFFF1\"><name>AcmeSpare</name></cluster></configurator>",
            StringComparison.Ordinal);
        var h = await AcmeDevice.CommissionAsync(http: new StubHttpHandler()
            .Serve(AcmePack.Url, AcmePack.ManifestWith(m =>
            {
                m["version"] = version;
                m["profiles"]!["entries"]!["7"]!["name"] = profile;
            }), "\"hostile\"")
            .Serve("http://packs.test/acme/acme-info.xml", info)
            .Serve("http://packs.test/acme/acme-effects.xml", AcmePack.EffectsXml));

        var view = await ViewAsync(h);

        view.Should().NotContain("<img").And.NotContain("<script").And.NotContain("<b>").And.NotContain("</b>")
            .And.NotContain("[CLICK](").And.NotContain("[LINK](").And.NotContain("**Bold**");
        view.Should().Contain("&lt;img src=x onerror=alert(1)&gt;").And.Contain("\\[CLICK\\]")
            .And.Contain("\\*\\*Bold\\*\\* &lt;b&gt;html&lt;/b&gt;").And.Contain("\\[LINK\\]");
        view.Should().Contain(" · ", "the view joins a source's issues with a separator the renderer keeps")
            .And.NotContain("<br>", "raw HTML is dropped by the host's renderer, so a break tag would join two issues into one word")
            .And.Contain("| Source | Pack | Last fetch | Problems |");
    }

    [Fact]
    public void A_flood_of_legal_issues_renders_a_bounded_page_that_says_what_it_left_out()
    {
        var sources = Enumerable.Range(0, MatterPlugin.MaxVendorPackSources).Select(s =>
            new VendorPackSourceState($"http://packs.test/p{s}/pack.json", null, null,
                Enumerable.Range(0, 1040).Select(i => new VendorPackIssue(VendorPackIssueLevel.Cluster, $"p{s}",
                    $"f{i % 16}.xml › C{i}", "missing or invalid &lt;code&gt;")).ToArray())).ToArray();
        var packs = new VendorPackView(sources, new Dictionary<ulong, VendorNodePlan>(),
            new Dictionary<ulong, IReadOnlyList<VendorPackIssue>>(),
            new HashSet<(string, string)>(), true, null, 0);

        var view = MatterEndpointView.Render([], packs);

        view.Length.Should().BeLessThan(512 * 1024, "the whole page is bounded, not one source's share of it");
        view.Should().Contain("more issues are not listed");
    }

    [Fact]
    public async Task A_pack_authors_version_cannot_forge_a_line()
    {
        var h = await AcmeDevice.CommissionAsync(
            http: ServingManifest(AcmePack.ManifestWith(m => m["version"] = "2026\u202E09")));

        var view = await ViewAsync(h);

        view.Should().Contain("2026\\u202E09").And.NotContain("2026\u202E09");
    }

    [Fact]
    public async Task A_profile_name_cannot_forge_a_line()
    {
        var h = await AcmeDevice.CommissionAsync(http: ServingManifest(AcmePack.ManifestWith(m =>
            m["profiles"]!["entries"]!["7"]!["name"] = "Acme\u2028Strip")));

        var view = await ViewAsync(h);

        view.Should().Contain("Acme\\u2028Strip").And.NotContain("Acme\u2028Strip");
    }

    [Fact]
    public async Task An_issue_its_producer_escaped_is_not_escaped_again()
    {
        var h = await AcmeDevice.CommissionAsync(http: ServingManifest(AcmePack.ManifestWith(m =>
        {
            m["profiles"]!["entries"]!["7"]!["name"] = "Acme\\Strip";
            m["profiles"]!["entries"]!["7"]!["tables"] = new JsonObject();
        })));

        var view = await ViewAsync(h);

        view.Should().Contain("the Acme\\\\Strip profile has no effects entries")
            .And.NotContain("Acme\\\\\\\\Strip");
    }

    [Fact]
    public async Task A_manifest_fault_the_reader_escaped_is_not_escaped_again_on_the_stored_path()
    {
        var h = await TickAsync(ServingManifest(AcmePack.ManifestWith(m => m["name"] = @"bad\name")));

        var row = (await ViewAsync(h)).Split('\n')
            .Single(l => l.Contains("is not allowed here", StringComparison.Ordinal));

        row.Should().Contain(@"bad\\name").And.NotContain(@"bad\\\\name");
    }

    [Fact]
    public async Task A_pipe_in_an_issue_cannot_open_a_column_the_table_never_had()
    {
        var h = await TickAsync(ServingManifest(AcmePack.ManifestWith(m => m["name"] = "bad|name")));

        var row = (await ViewAsync(h)).Split('\n')
            .Single(l => l.Contains("is not allowed here", StringComparison.Ordinal));

        row.Should().Contain("bad\\|name");
        TablePatterns.UnescapedPipe().Count(row).Should().Be(5, "four cells sit between five unescaped pipes");
    }

    [Fact]
    public async Task The_adapters_words_about_a_refused_cluster_are_escaped()
    {
        var h = await AcmeDevice.CommissionAsync(before: p =>
        {
            p.Adapter.VendorSchemaRejects.Add(AcmePack.EffectsCluster);
            p.Adapter.VendorSchemaRejectMessage = "refused\u202Ehere";
        });

        var view = await ViewAsync(h);

        view.Should().Contain("refused\\u202Ehere").And.NotContain("refused\u202Ehere");
        view.Should().Contain("**error**", "the cluster the adapter dropped must not read as loaded");
    }

    [Fact]
    public async Task A_load_the_adapter_refused_whole_is_not_reported_as_a_loaded_cluster()
    {
        var h = await AcmeDevice.CommissionAsync(before: p =>
        {
            p.Adapter.VendorSchemaSuccess = false;
            p.Adapter.VendorSchemaErrorMessage = "the model would not build";
        });

        (await ViewAsync(h)).Should().Contain("the adapter refused the whole schema")
            .And.Contain("the model would not build").And.NotContain("Adapter: loaded");
    }

    [Fact]
    public async Task The_replica_that_never_pushed_says_so_rather_than_reporting_a_load()
    {
        var h = await AcmeDevice.CommissionAsync(before: p => p.Adapter.RespondToVendorSchema = false);

        h.Plugin.VendorSchemaStatus.Should().BeNull();
        (await ViewAsync(h)).Should().Contain("no load has been answered on this replica");
    }

    [Fact]
    public async Task The_status_the_session_owner_published_reaches_the_replica_that_holds_no_adapter()
    {
        var cache = new SharedCache();
        var owner = MatterStateHarness.CreateWithVendorPacks(
            AcmePack.Url, new StubHttpHandler().ServeAcme(), new LeaseTable().For("a"), cache: cache);
        await owner.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        var peer = await AcmeDevice.CommissionAsync(
            cache: cache, before: p => p.Adapter.Ownership = WorkloadSessionOwnership.Remote);

        peer.Plugin.VendorSchemaStatus.Should().BeNull("this replica never loaded the adapter itself");
        (await ViewAsync(peer)).Should().Contain("Adapter: loaded");
    }

    [Fact]
    public async Task A_binding_with_no_state_attribute_says_it_carries_commands_only()
    {
        var h = await AcmeDevice.CommissionAsync(http: ServingManifest(AcmePack.ManifestWith(m =>
            m["bindings"]![0]!.AsObject().Remove("state"))));

        (await ViewAsync(h)).Should().Contain("`light.effect` on 42:1 — no state attribute");
    }

    [Fact]
    public async Task A_schema_no_load_was_answered_for_does_not_read_as_loaded()
    {
        var http = new StubHttpHandler().ServeAcme(etag: null);
        var h = await AcmeDevice.CommissionAsync(http: http);
        (await ViewAsync(h)).Should().Contain("Adapter: loaded");

        http.Serve(AcmePack.Base + "acme-effects.xml", AcmePack.EffectsXmlWithOneMoreCommandField);
        h.Adapter.RespondToVendorSchema = false;
        h.Time!.Advance(TimeSpan.FromHours(25));
        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        (await ViewAsync(h)).Should().NotContain("Adapter: loaded")
            .And.Contain("no load has been answered on this replica");
    }

    [Fact]
    public async Task A_cluster_the_adapters_answer_never_named_does_not_read_as_loaded()
    {
        var cache = new SharedCache();
        var h = await AcmeDevice.CommissionAsync(
            cache: cache, before: p => p.Adapter.Ownership = WorkloadSessionOwnership.Remote);
        await cache.SetAsync(MatterPlugin.VendorSchemaStatusCacheKey, JsonSerializer.Serialize(
            new MatterVendorSchemaLoadResponse(Guid.NewGuid(), true, h.Plugin.VendorPacks.SchemaHash,
                [new VendorSchemaClusterStatus(AcmePack.InfoCluster, VendorSchemaStatuses.Loaded)]),
            MatterAdapterSessionFrames.PayloadOptions), null, CancellationToken.None);

        (await ViewAsync(h)).Should().Contain("the adapter's answer does not name this cluster");
    }

    [Fact]
    public async Task A_descriptor_refusal_stays_with_the_node_whose_descriptor_refused_it()
    {
        var h = await AcmeDevice.CommissionAsync(plugNotLight: true);
        await AcmeDevice.CommissionNodeAsync(h, 43);

        var view = await ViewAsync(h);

        Occurrences(view, "42:1 › light.effect:").Should().Be(1, "node 43 has a refusal of its own, not node 42's");
        Occurrences(view, "43:1 › light.effect:").Should().Be(1);
    }

    [Fact]
    public async Task Two_lamps_on_one_node_each_carry_their_own_copy_of_the_field()
    {
        var h = await AcmeDevice.CommissionAsync(twoLights: true);

        var view = await ViewAsync(h);

        Occurrences(view, "`light.effect` on 42:1").Should().Be(1);
        Occurrences(view, "`light.effect` on 42:2").Should().Be(1);
    }

    [Fact]
    public async Task Another_attribute_of_the_same_cluster_is_not_the_one_the_field_reads_back()
    {
        var h = await AcmeDevice.CommissionAsync();

        await h.DeliverSubscribeEventAsync(
            AcmeDevice.NodeId, 2, AcmePack.EffectsCluster, AcmePack.ActiveEffect + 1, "19");

        (await ViewAsync(h)).Should().Contain("`light.effect` on 42:1 — not reported yet");
    }

    [Fact]
    public async Task This_replicas_own_answer_outranks_whatever_the_cache_holds()
    {
        var cache = new SharedCache();
        var h = await AcmeDevice.CommissionAsync(cache: cache);
        h.Plugin.VendorSchemaStatus.Should().NotBeNull();

        await cache.SetAsync(MatterPlugin.VendorSchemaStatusCacheKey, JsonSerializer.Serialize(
            new MatterVendorSchemaLoadResponse(Guid.NewGuid(), false, "other", [], "another replica's model"),
            MatterAdapterSessionFrames.PayloadOptions), null, CancellationToken.None);

        (await ViewAsync(h)).Should().Contain("Adapter: loaded").And.NotContain("another replica's model");
    }

    [Fact]
    public async Task A_replica_that_receives_no_frames_says_so_rather_than_blaming_the_device()
    {
        var h = await AcmeDevice.CommissionAsync(
            before: p => p.Adapter.Ownership = WorkloadSessionOwnership.Remote);

        (await ViewAsync(h)).Should().Contain("not reported to this replica")
            .And.NotContain("— not reported yet");
    }

    private static int Occurrences(string text, string needle) =>
        text.Split(needle, StringSplitOptions.None).Length - 1;

    private sealed class SharedCache : IPluginDistributedCache
    {
        private readonly ConcurrentDictionary<string, string> _entries = new(StringComparer.Ordinal);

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

    [Fact]
    public async Task The_view_says_which_field_offers_a_clear()
    {
        var h = await AcmeDevice.CommissionAsync(
            accepted: [AcmePack.StartEffect, AcmePack.SetSpeed, AcmePack.StopEffect],
            http: new StubHttpHandler().ServeAcme(manifest: AcmePack.WithClear()));

        var view = await ViewAsync(h);

        view.Should().Contain("cleared with `StopEffect`");
    }

    [Fact]
    public async Task A_field_without_a_clear_says_nothing_about_one()
    {
        var h = await AcmeDevice.CommissionAsync();

        var view = await ViewAsync(h);

        view.Should().NotContain("cleared with");
    }
}
