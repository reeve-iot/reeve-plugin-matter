using System.Text.Json.Nodes;
using AwesomeAssertions;
using Reeve.PluginAbstractions;
using Reeve.Plugins.Matter.VendorPacks;
using Xunit;

namespace Reeve.Plugins.Matter.Tests.VendorPacks;

public sealed class VendorPackDiscoveryTests
{
    private static IEnumerable<DiscoveredLightDevice> Lights(MatterStateHarness h) =>
        h.Sink.Discovered.OfType<DiscoveredLightDevice>().Where(d => d.SourceId == AcmeDevice.LightSource);

    private static int PublishesFor(MatterStateHarness h, string sourceId) =>
        h.Sink.Discovered.Count(d => d.SourceId == sourceId);

    private static PlannedField Effect(VendorNodePlan plan) =>
        plan.Fields.Single(f => f.Binding.Canonical == "light.effect");

    [Fact]
    public async Task The_structure_the_engine_reads_is_what_discovery_stored()
    {
        var h = await AcmeDevice.CommissionAsync();

        var node = await h.FabricStore().GetNodeAsync(AcmeDevice.NodeId);
        node!.EndpointStructure!.Single(e => e.EndpointId == 2).ManufacturerClusters!
            .Select(c => c.ClusterId).Should().BeEquivalentTo([AcmePack.InfoCluster, AcmePack.EffectsCluster]);
    }

    [Fact]
    public async Task A_matched_and_mapped_cluster_puts_the_effect_list_on_the_light()
    {
        var h = await AcmeDevice.CommissionAsync();

        Lights(h).Should().Contain(d => d.Effect != null
            && d.Effect.AllowedValues.SequenceEqual(new[] { "rainbow", "fire", "twinkle" })
            && d.Effect.IsControllable);
    }

    [Fact]
    public async Task Without_the_command_in_the_accepted_list_there_is_no_effect_field()
    {
        var without = await AcmeDevice.CommissionAsync(accepted: [AcmePack.SetSpeed]);
        var with = await AcmeDevice.CommissionAsync(accepted: [AcmePack.StartEffect]);

        Lights(without).Should().NotBeEmpty().And.OnlyContain(d => d.Effect == null);
        Lights(with).Should().Contain(d => d.Effect != null);
    }

    [Fact]
    public async Task Without_a_pack_the_descriptor_is_exactly_the_standard_one()
    {
        var without = await AcmeDevice.CommissionAsync(loadPacks: false);
        var with = await AcmeDevice.CommissionAsync();

        var standard = Lights(without).Should().ContainSingle().Subject;
        var decorated = Lights(with).Should().Contain(d => d.Effect != null).Subject;
        (decorated with { Effect = null, EffectSpeed = null }).Should().Be(standard);
    }

    [Fact]
    public async Task A_pack_arriving_later_republishes_the_descriptor()
    {
        var h = await AcmeDevice.CommissionAsync(loadPacks: false);

        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        Lights(h).Should().Contain(d => d.Effect != null);
    }

    [Fact]
    public async Task A_pack_arriving_while_the_session_is_away_publishes_nothing_for_the_reconnect_to_carry()
    {
        var h = await AcmeDevice.CommissionAsync(loadPacks: false);
        var before = h.Sink.Discovered.Count;
        h.Adapter.Ownership = WorkloadSessionOwnership.NoSession;

        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        h.Sink.Discovered.Count.Should().Be(before, "a descriptor sent without a session would lift the host's Offline mark");
    }

    [Fact]
    public async Task A_pack_arriving_before_the_device_answered_in_the_new_session_republishes_nothing_for_it()
    {
        var h = await AcmeDevice.CommissionAsync(loadPacks: false);
        await h.Plugin.ObserveAsync(
            new AdapterObservation(
                new WorkloadInstanceRef(Guid.NewGuid(), MatterPlugin.AdapterWorkloadId),
                SessionId: Guid.Empty, Sequence: 1, FrameKind: Reeve.Matter.Protocol.MatterAdapterSessionFrames.DataKinds.AdapterStarted,
                PayloadJson: """{"processId":"00000002-0000-4000-8000-000000000003","version":"1.0.0","startedAtUtc":"2026-01-01T00:00:00Z"}""",
                MessageId: "m1", ReceivedAtUtc: DateTimeOffset.UtcNow),
            CancellationToken.None);
        var before = h.Sink.Discovered.Count;

        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        h.Sink.Discovered.Count.Should().Be(before, "a descriptor is an Online claim, and the device has not answered");
    }

    [Fact]
    public async Task A_pack_change_this_device_does_not_feel_republishes_nothing()
    {
        var http = new StubHttpHandler().ServeAcme();
        var h = await AcmeDevice.CommissionAsync(http: http);
        var published = PublishesFor(h, AcmeDevice.LightSource);
        published.Should().BeGreaterThan(0);

        http.Serve(AcmePack.Url, AcmePack.ManifestWith(m => m["version"] = "2026.09.12"), "\"v2\"");
        h.Time!.Advance(TimeSpan.FromHours(25));
        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        h.Plugin.VendorPacks.Accepted.Single().Version.Should().Be("2026.09.12");
        PublishesFor(h, AcmeDevice.LightSource).Should().Be(published);
    }

    [Fact]
    public async Task A_pack_edit_that_moves_the_effect_list_republishes_the_descriptor()
    {
        var http = new StubHttpHandler().ServeAcme();
        var h = await AcmeDevice.CommissionAsync(http: http);
        var published = PublishesFor(h, AcmeDevice.LightSource);

        http.Serve(AcmePack.Url, AcmePack.ManifestWith(m =>
            m["profiles"]!["entries"]!["7"]!["tables"]!["effects"] = new JsonObject { ["rainbow"] = 4 }), "\"v2\"");
        h.Time!.Advance(TimeSpan.FromHours(25));
        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        PublishesFor(h, AcmeDevice.LightSource).Should().Be(published + 1);
        Lights(h).Should().Contain(d => d.Effect != null && d.Effect.AllowedValues.SequenceEqual(new[] { "rainbow" }));
    }

    [Fact]
    public async Task A_descriptor_the_sink_refused_is_published_again_on_the_next_pack_change()
    {
        var http = new StubHttpHandler().ServeAcme();
        var h = await AcmeDevice.CommissionAsync(loadPacks: false, http: http);
        h.Sink.RefuseDiscovery = d => d.SourceId == AcmeDevice.LightSource
            ? new InvalidOperationException("the backend refused the descriptor")
            : null;

        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);
        Lights(h).Should().NotBeEmpty().And.OnlyContain(d => d.Effect == null,
            "the publish that would have carried the pack's field was refused");

        h.Sink.RefuseDiscovery = null;
        http.Serve(AcmePack.Url, AcmePack.ManifestWith(m => m["version"] = "2026.09.12"), "\"v2\"");
        h.Time!.Advance(TimeSpan.FromHours(25));
        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        Lights(h).Should().Contain(d => d.Effect != null);
    }

    [Fact]
    public async Task A_slot_the_device_type_does_not_carry_is_dropped_and_said_so()
    {
        var h = await AcmeDevice.CommissionAsync(plugNotLight: true);

        h.Sink.Discovered.Should().Contain(d => d.SourceId == AcmeDevice.LightSource)
            .And.NotContain(d => d is DiscoveredLightDevice && d.SourceId == AcmeDevice.LightSource);
        h.Plugin.VendorDecorationIssues(AcmeDevice.LightSource).Should().Contain(i =>
            i.Level == Reeve.Plugins.Matter.VendorPacks.VendorPackIssueLevel.Binding
            && i.Locator.Contains("light.effect"));
    }

    [Fact]
    public async Task A_removed_node_leaves_nothing_behind_to_republish()
    {
        var http = new StubHttpHandler().ServeAcme();
        var h = await AcmeDevice.CommissionAsync(http: http);

        await h.DeliverDecommissionResponseAsync(AcmeDevice.NodeId, success: true);
        var published = PublishesFor(h, AcmeDevice.LightSource);

        http.Serve(AcmePack.Url, AcmePack.ManifestWith(m =>
            m["profiles"]!["entries"]!["7"]!["tables"]!["effects"] = new JsonObject { ["rainbow"] = 4 }), "\"v2\"");
        h.Time!.Advance(TimeSpan.FromHours(25));
        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        PublishesFor(h, AcmeDevice.LightSource).Should().Be(published);
    }

    [Fact]
    public async Task A_node_the_store_cannot_read_plans_nothing_rather_than_throwing()
    {
        var storage = new InstrumentedObjectStorage(new FakeObjectStorage());
        var h = await AcmeDevice.CommissionAsync(storage: storage);
        storage.ReadFault = () => new IOException("object storage is unreachable");

        var plan = await h.Plugin.PlanForNodeAsync(AcmeDevice.NodeId, CancellationToken.None, refresh: true);

        plan.Should().BeNull();
    }

    [Fact]
    public async Task A_replica_that_published_nothing_still_re_plans_when_the_packs_move()
    {
        var http = new StubHttpHandler().ServeAcme();
        var h = MatterStateHarness.CreateWithVendorPacks(AcmePack.Url, http, new LeaseTable().For("a"));
        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);
        await h.FabricStore().SaveNodeAsync(VendorBindingPlanTests.Node(), CancellationToken.None);
        h.Time!.Advance(TimeSpan.FromHours(25));
        var first = await h.Plugin.PlanForNodeAsync(AcmeDevice.NodeId, CancellationToken.None);
        Effect(first!).Table!.Tokens.Should().Equal("rainbow", "fire", "twinkle");

        http.Serve(AcmePack.Url, AcmePack.ManifestWith(m =>
            m["profiles"]!["entries"]!["7"]!["tables"]!["effects"] = new JsonObject { ["rainbow"] = 4 }), "\"v2\"");
        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        var second = await h.Plugin.PlanForNodeAsync(AcmeDevice.NodeId, CancellationToken.None);
        second!.Generation.Should().NotBe(first!.Generation);
        Effect(second).Table!.Tokens.Should().Equal("rainbow");
    }

    [Fact]
    public async Task A_plan_follows_the_node_again_once_it_is_no_longer_fresh()
    {
        var h = MatterStateHarness.CreateWithVendorPacks(
            AcmePack.Url, new StubHttpHandler().ServeAcme(), new LeaseTable().For("a"));
        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);
        await h.FabricStore().SaveNodeAsync(VendorBindingPlanTests.Node(), CancellationToken.None);
        await h.Plugin.PlanForNodeAsync(AcmeDevice.NodeId, CancellationToken.None);

        await h.FabricStore().SaveNodeAsync(VendorBindingPlanTests.Node(modelCode: 8), CancellationToken.None);
        var stale = await h.Plugin.PlanForNodeAsync(AcmeDevice.NodeId, CancellationToken.None);
        h.Time!.Advance(TimeSpan.FromMinutes(6));
        var fresh = await h.Plugin.PlanForNodeAsync(AcmeDevice.NodeId, CancellationToken.None);

        Effect(stale!).Table!.Tokens.Should().Equal("rainbow", "fire", "twinkle");
        Effect(fresh!).Table!.Tokens.Should().Equal("fire");
    }

    [Fact]
    public async Task A_redirect_the_new_plan_no_longer_makes_is_dropped()
    {
        var http = new StubHttpHandler().ServeAcme();
        var h = await AcmeDevice.CommissionAsync(http: http);
        h.Plugin.VendorStateTarget(AcmeDevice.NodeId, 2, AcmePack.EffectsCluster).Should().Be(AcmeDevice.LightSource);

        http.Serve(AcmePack.Url, AcmePack.ManifestWith(m =>
        {
            m["profiles"]!["entries"]!["7"]!["tables"] = new JsonObject();
            m["bindings"]!.AsArray().RemoveAt(1);
        }), "\"v2\"");
        h.Time!.Advance(TimeSpan.FromHours(25));
        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        h.Plugin.VendorStateTarget(AcmeDevice.NodeId, 2, AcmePack.EffectsCluster).Should().BeNull();
    }

    [Fact]
    public async Task A_drop_a_later_pack_edit_undoes_stops_being_reported()
    {
        var http = new StubHttpHandler().ServeAcme();
        var h = await AcmeDevice.CommissionAsync(plugNotLight: true, http: http);
        h.Plugin.VendorDecorationIssues(AcmeDevice.LightSource).Should().NotBeEmpty();

        http.Serve(AcmePack.Url, AcmePack.ManifestWith(m =>
        {
            m["profiles"]!["entries"]!["7"]!["tables"] = new JsonObject();
            m["bindings"]!.AsArray().RemoveAt(1);
        }), "\"v2\"");
        h.Time!.Advance(TimeSpan.FromHours(25));
        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        h.Plugin.VendorDecorationIssues(AcmeDevice.LightSource).Should().BeEmpty();
    }

    [Fact]
    public async Task A_pack_change_republishes_each_node_from_its_own_plan()
    {
        var http = new StubHttpHandler().ServeAcme();
        var h = await AcmeDevice.CommissionAsync(http: http);
        await AcmeDevice.CommissionNodeAsync(h, 43);
        var (bare, published42, published43) = (Bare(h), PublishesFor(h, "42:1"), PublishesFor(h, "43:1"));

        http.Serve(AcmePack.Url, AcmePack.ManifestWith(m =>
            m["profiles"]!["entries"]!["7"]!["tables"]!["effects"] = new JsonObject { ["rainbow"] = 4 }), "\"v2\"");
        h.Time!.Advance(TimeSpan.FromHours(25));
        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        Bare(h).Should().Be(bare);
        PublishesFor(h, "42:1").Should().Be(published42 + 1);
        PublishesFor(h, "43:1").Should().Be(published43 + 1);
    }

    private static int Bare(MatterStateHarness h) => h.Sink.Discovered.OfType<DiscoveredLightDevice>()
        .Count(d => d.SourceId is "42:1" or "43:1" && d.Effect is null);

    [Fact]
    public async Task A_single_endpoint_node_carries_its_pack_fields_too()
    {
        var h = await AcmeDevice.CommissionAsync(oneEndpoint: true);

        Lights(h).Should().Contain(d => d.Effect != null
            && d.Effect.AllowedValues.SequenceEqual(new[] { "rainbow", "fire", "twinkle" }));
    }

    [Fact]
    public async Task With_no_pack_in_force_a_publish_costs_no_stored_node_read()
    {
        var bare = new InstrumentedObjectStorage(new FakeObjectStorage());
        var loaded = new InstrumentedObjectStorage(new FakeObjectStorage());

        var without = await AcmeDevice.CommissionAsync(loadPacks: false, storage: bare);
        var with = await AcmeDevice.CommissionAsync(storage: loaded);

        var withoutReads = bare.ReadsOf(MatterFabricStore.NodeKeyFor(without.InstanceId, AcmeDevice.NodeId));
        var withReads = loaded.ReadsOf(MatterFabricStore.NodeKeyFor(with.InstanceId, AcmeDevice.NodeId));
        withReads.Should().BeGreaterThan(withoutReads);
    }

    [Fact]
    public async Task Effect_speed_is_advertised_as_a_percentage()
    {
        var h = await AcmeDevice.CommissionAsync();

        Lights(h).Should().Contain(d => d.EffectSpeed != null
            && d.EffectSpeed.MinValue == 0 && d.EffectSpeed.MaxValue == 100);
    }

    [Fact]
    public async Task A_pack_with_a_clear_publishes_none_as_the_first_effect_option()
    {
        var h = await AcmeDevice.CommissionAsync(
            accepted: [AcmePack.StartEffect, AcmePack.SetSpeed, AcmePack.StopEffect],
            http: new StubHttpHandler().ServeAcme(manifest: AcmePack.WithClear()));

        Lights(h).Should().Contain(d => d.Effect != null
            && d.Effect.AllowedValues.SequenceEqual(new[] { "none", "rainbow", "fire", "twinkle" }));
    }
}
