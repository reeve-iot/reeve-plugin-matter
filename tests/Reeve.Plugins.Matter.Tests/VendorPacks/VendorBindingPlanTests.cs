using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using AwesomeAssertions;
using Reeve.PluginAbstractions;
using Reeve.Plugins.Matter.VendorPacks;
using Xunit;

namespace Reeve.Plugins.Matter.Tests.VendorPacks;

public sealed class VendorBindingPlanTests
{
    internal static VendorPackSnapshot Snapshot(string? manifest = null)
    {
        var registry = new VendorPackRegistry((url, hash, bundle) => VendorPackCompiler.Compile(
            url, hash, bundle.Manifest, bundle.Zap));
        registry.Update([new(AcmePack.Url,
            new VendorPackPointer(AcmePack.Url, "h1", null, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, null),
            new VendorPackBundle(manifest ?? AcmePack.Manifest,
                new SortedDictionary<string, string>(AcmePack.Files(), StringComparer.Ordinal)))]);
        return registry.Current;
    }

    private static StoredManufacturerCluster Info(uint modelCode) =>
        new(AcmePack.InfoCluster, [AcmePack.ModelCode], [], [],
            $$"""{"{{AcmePack.ModelCode}}":{{modelCode}}}""");

    private static StoredManufacturerCluster Effects(uint[]? accepted = null, uint[]? reported = null) =>
        new(AcmePack.EffectsCluster, reported ?? [AcmePack.ActiveEffect],
            accepted ?? [AcmePack.StartEffect, AcmePack.SetSpeed], [], $$"""{"{{AcmePack.ActiveEffect}}":4}""");

    private static StoredEndpointStructure Utility(
        ushort endpointId, StoredManufacturerCluster[] clusters, uint[]? serverList = null) =>
        new(endpointId, [], serverList ?? clusters.Select(c => c.ClusterId).ToArray(), true,
            MatterEndpointOutcomes.Utility, clusters);

    private static StoredEndpointStructure Light(ushort endpointId = 1, bool descriptorRead = true) =>
        new(endpointId, [0x010D], [6, 8, 29], descriptorRead, MatterEndpointOutcomes.Device);

    private static StoredEndpointStructure Folded(ushort endpointId, StoredManufacturerCluster[]? clusters = null) =>
        new(endpointId, [0x000F], [59, 29, .. (clusters ?? []).Select(c => c.ClusterId)], true,
            MatterEndpointOutcomes.Folded, clusters);

    private static StoredEndpointStructure Silent(ushort endpointId) =>
        new(endpointId, [], [], false, MatterEndpointOutcomes.Unreadable);

    private static StoredNode NodeOf(ushort vendorId, params StoredEndpointStructure[] structure) =>
        new(Guid.NewGuid(), 42, vendorId, 0x8001, 0x010D, null, DateTimeOffset.UnixEpoch,
            EndpointStructure: structure);

    internal static StoredNode Node(
        ulong nodeId = 42, uint modelCode = 7, uint[]? accepted = null, ushort vendorId = AcmePack.VendorId,
        bool effectsOnLightEndpoint = false, bool secondLight = false, bool secondVendorEndpoint = false,
        uint[]? reported = null)
    {
        var info = Info(modelCode);
        var effects = Effects(accepted, reported);
        var light = new StoredEndpointStructure(1, [0x010D],
            effectsOnLightEndpoint ? [6, 8, 29, AcmePack.EffectsCluster] : [6, 8, 29], true,
            MatterEndpointOutcomes.Device, effectsOnLightEndpoint ? [effects] : null);
        var structure = new List<StoredEndpointStructure> { light };
        if (secondLight) structure.Add(Light(3));
        structure.Add(Utility(2, effectsOnLightEndpoint ? [info] : [info, effects]));
        if (secondVendorEndpoint) structure.Add(Utility(4, [Effects(accepted, reported)]));
        return new StoredNode(Guid.NewGuid(), nodeId, vendorId, 0x8001, 0x010D, null, DateTimeOffset.UnixEpoch,
            EndpointStructure: structure.ToArray());
    }

    private static VendorNodePlan Plan(StoredNode node) =>
        VendorBindingEngine.Plan(node, Snapshot(), DateTimeOffset.UnixEpoch);

    [Fact]
    public void A_utility_endpoint_attaches_to_the_only_device_endpoint_and_redirects_its_reports()
    {
        var plan = Plan(Node());

        var effect = plan.Fields.Should().ContainSingle(f => f.Binding.Canonical == "light.effect").Subject;
        effect.TargetSourceId.Should().Be("42:1");
        effect.VendorEndpointId.Should().Be((ushort)2);
        effect.Table!.Tokens.Should().Equal("rainbow", "fire", "twinkle");
        plan.StateRedirects.Should().Equal(
            new Dictionary<(ushort, uint), string> { [(2, AcmePack.EffectsCluster)] = "42:1" });
        plan.Matches.Should().Contain(m => m.EndpointId == 2 && m.ClusterId == AcmePack.EffectsCluster
            && m.Profile == "Acme Strip" && m.PlannedFields.Contains("light.effect"));
    }

    [Fact]
    public void A_cluster_on_the_device_endpoint_attaches_there_without_a_redirect()
    {
        var plan = Plan(Node(effectsOnLightEndpoint: true));

        plan.Fields.Single(f => f.Binding.Canonical == "light.effect").TargetSourceId.Should().Be("42:1");
        plan.StateRedirects.Should().BeEmpty();
    }

    [Fact]
    public void Another_product_sees_its_own_list()
    {
        Plan(Node(modelCode: 8)).Fields.Single(f => f.Binding.Canonical == "light.effect").Table!.Tokens
            .Should().Equal("fire");
    }

    [Fact]
    public void An_unknown_selector_value_drops_table_bindings_for_that_device_only()
    {
        var plan = Plan(Node(modelCode: 9));

        plan.Fields.Should().NotContain(f => f.Binding.Canonical == "light.effect");
        plan.Fields.Should().ContainSingle(f => f.Binding.Canonical == "light.effectSpeed");
        plan.Issues.Should().Contain(i => i.Level == VendorPackIssueLevel.Profile && i.Message.Contains('9'));
    }

    [Fact]
    public void A_command_the_device_does_not_accept_is_not_advertised()
    {
        var plan = Plan(Node(accepted: [AcmePack.SetSpeed]));

        plan.Fields.Should().NotContain(f => f.Binding.Canonical == "light.effect");
        plan.Fields.Should().ContainSingle(f => f.Binding.Canonical == "light.effectSpeed");
        plan.Issues.Should().Contain(i => i.Message.Contains("StartEffect"));
    }

    [Fact]
    public void A_cluster_that_answered_with_no_accepted_commands_still_names_the_command()
    {
        var answered = new StoredManufacturerCluster(AcmePack.EffectsCluster, [AcmePack.ActiveEffect], [], [],
            $$"""{"{{AcmePack.ActiveEffect}}":4}""");
        var node = NodeOf(AcmePack.VendorId, Light(), Utility(2, [Info(7), answered]));

        var plan = VendorBindingEngine.Plan(node, Snapshot(), DateTimeOffset.UnixEpoch);

        plan.Fields.Should().BeEmpty();
        plan.Issues.Should().Contain(i => i.Message.Contains("does not accept StartEffect"));
        plan.Issues.Should().Contain(i => i.Message.Contains("does not accept SetSpeed"));
    }

    [Fact]
    public void A_cluster_that_answered_only_with_a_value_is_not_read_as_silence()
    {
        var answered = new StoredManufacturerCluster(AcmePack.EffectsCluster, [], [], [],
            $$"""{"{{AcmePack.ActiveEffect}}":4}""");
        var node = NodeOf(AcmePack.VendorId, Light(), Utility(2, [Info(7), answered]));

        var plan = VendorBindingEngine.Plan(node, Snapshot(), DateTimeOffset.UnixEpoch);

        plan.Issues.Should().Contain(i => i.Message.Contains("does not accept StartEffect"));
    }

    [Fact]
    public void A_device_endpoint_whose_descriptor_read_failed_is_still_the_one_device()
    {
        var node = NodeOf(AcmePack.VendorId, Light(descriptorRead: false), Utility(2, [Info(7), Effects()]));

        var plan = VendorBindingEngine.Plan(node, Snapshot(), DateTimeOffset.UnixEpoch);

        plan.Fields.Should().NotBeEmpty().And.OnlyContain(f => f.TargetSourceId == "42:1");
        plan.Issues.Should().NotContain(i => i.Message.Contains("did not answer"));
    }

    [Fact]
    public void A_state_attribute_the_device_does_not_report_is_not_advertised()
    {
        var plan = Plan(Node(reported: []));

        plan.Fields.Should().NotContain(f => f.Binding.Canonical == "light.effect");
        plan.Fields.Should().ContainSingle(f => f.Binding.Canonical == "light.effectSpeed");
        plan.Issues.Should().Contain(i => i.Level == VendorPackIssueLevel.Binding
            && i.Locator.Contains("light.effect") && i.Message.Contains("state attribute"));
    }

    [Fact]
    public void A_cluster_the_endpoint_does_not_list_is_not_bound()
    {
        var node = NodeOf(AcmePack.VendorId, Light(),
            Utility(2, [Info(7), Effects()], serverList: [AcmePack.InfoCluster]));

        var plan = VendorBindingEngine.Plan(node, Snapshot(), DateTimeOffset.UnixEpoch);

        plan.Fields.Should().BeEmpty();
        plan.Issues.Should().Contain(i => i.Message.Contains("does not list"));
    }

    [Fact]
    public void Two_device_endpoints_are_not_guessed_between()
    {
        var plan = Plan(Node(secondLight: true));

        plan.Fields.Should().BeEmpty();
        plan.Issues.Should().Contain(i => i.Message.Contains("2 devices") && i.Message.Contains("attach"));
        plan.Issues.Should().OnlyContain(i => i.Locator.Contains("ep2"));
    }

    [Fact]
    public void Two_vendor_endpoints_claiming_one_device_are_not_guessed_between()
    {
        var plan = Plan(Node(secondVendorEndpoint: true));

        plan.Fields.Should().BeEmpty();
        plan.Issues.Should().NotBeEmpty().And.OnlyContain(i => i.Message.Contains("ep2") && i.Message.Contains("ep4")
            && i.Message.Contains("42:1"));
        plan.Issues.Select(i => i.Locator).Should().BeEquivalentTo(
            ["node 42 › light.effect", "node 42 › light.effectSpeed"]);
        plan.Matches.Should().NotBeEmpty().And.OnlyContain(m => m.PlannedFields.Count == 0);
    }

    [Fact]
    public void An_endpoint_that_never_answered_blocks_the_single_device_shortcut()
    {
        var node = NodeOf(AcmePack.VendorId, Light(), Utility(2, [Info(7), Effects()]), Silent(3));

        var plan = VendorBindingEngine.Plan(node, Snapshot(), DateTimeOffset.UnixEpoch);

        plan.Fields.Should().BeEmpty();
        plan.Issues.Should().Contain(i => i.Message.Contains("ep3") && i.Message.Contains("did not answer"));
        VendorBindingEngine.Plan(NodeOf(AcmePack.VendorId, Light(), Utility(2, [Info(7), Effects()])),
            Snapshot(), DateTimeOffset.UnixEpoch).Fields.Should().NotBeEmpty();
    }

    [Fact]
    public void Two_device_endpoints_are_named_ahead_of_an_endpoint_that_never_answered()
    {
        var node = NodeOf(AcmePack.VendorId, Light(), Light(3), Utility(2, [Info(7), Effects()]), Silent(5));

        var plan = VendorBindingEngine.Plan(node, Snapshot(), DateTimeOffset.UnixEpoch);

        plan.Fields.Should().BeEmpty();
        plan.Issues.Should().NotBeEmpty().And.OnlyContain(i => i.Message.Contains("2 devices"));
    }

    [Fact]
    public void A_folded_buttons_cluster_attaches_to_the_aggregate_the_buttons_publish()
    {
        var node = NodeOf(AcmePack.VendorId, Folded(2, [Info(7), Effects()]));

        var plan = VendorBindingEngine.Plan(node, Snapshot(), DateTimeOffset.UnixEpoch);

        plan.Fields.Should().NotBeEmpty().And.OnlyContain(f => f.TargetSourceId == "42:0" && f.VendorEndpointId == 2);
        plan.StateRedirects.Should().ContainKey((2, AcmePack.EffectsCluster)).WhoseValue.Should().Be("42:0");
    }

    [Fact]
    public void A_node_whose_only_device_is_a_folded_aggregate_gets_its_utility_clusters()
    {
        var node = NodeOf(AcmePack.VendorId, Folded(2), Utility(3, [Info(7), Effects()]));

        var plan = VendorBindingEngine.Plan(node, Snapshot(), DateTimeOffset.UnixEpoch);

        plan.Fields.Should().NotBeEmpty().And.OnlyContain(f => f.TargetSourceId == "42:0" && f.VendorEndpointId == 3);
        plan.Issues.Should().NotContain(i => i.Message.Contains("no device endpoint"));
    }

    [Fact]
    public void A_light_and_a_folded_aggregate_are_two_devices_and_are_not_guessed_between()
    {
        var node = NodeOf(AcmePack.VendorId, Light(), Folded(2), Utility(3, [Info(7), Effects()]));

        var plan = VendorBindingEngine.Plan(node, Snapshot(), DateTimeOffset.UnixEpoch);

        plan.Fields.Should().BeEmpty();
        plan.Issues.Should().Contain(i => i.Message.Contains("2 devices") && i.Message.Contains("attach"));
    }

    [Fact]
    public void A_cluster_that_did_not_answer_is_not_reported_as_a_command_the_device_refuses()
    {
        var silent = new StoredManufacturerCluster(AcmePack.EffectsCluster, [], [], []);
        var node = NodeOf(AcmePack.VendorId, Light(), Utility(2, [Info(7), silent]));

        var plan = VendorBindingEngine.Plan(node, Snapshot(), DateTimeOffset.UnixEpoch);

        plan.Fields.Should().BeEmpty();
        plan.Issues.Should().Contain(i => i.Locator.Contains("light.effect") && i.Message.Contains("did not answer"));
        plan.Issues.Should().NotContain(i => i.Message.Contains("does not accept"));
    }

    [Fact]
    public void A_redirect_carries_the_cluster_it_was_planned_for()
    {
        var plan = Plan(Node());

        plan.StateRedirects.Should().Equal(
            new Dictionary<(ushort, uint), string> { [(2, AcmePack.EffectsCluster)] = "42:1" });
        plan.StateRedirects.Should().NotContainKey((2, AcmePack.InfoCluster));
    }

    [Fact]
    public void A_pack_edit_that_moves_only_the_canonical_bounds_changes_the_fields_signature()
    {
        var narrower = AcmePack.ManifestWith(m => m["bindings"]![1]!["scale"]!["canonical"] = new JsonArray(0, 50));
        PlannedField Speed(VendorPackSnapshot s) => VendorBindingEngine.Plan(Node(), s, DateTimeOffset.UnixEpoch)
            .Fields.Single(f => f.Binding.Canonical == "light.effectSpeed");

        var before = Speed(Snapshot());
        var after = Speed(Snapshot(narrower));

        after.Binding.Canonical.Should().Be(before.Binding.Canonical);
        after.Signature.Should().NotBe(before.Signature);
    }

    [Fact]
    public void A_pack_edit_that_moves_only_a_table_changes_the_fields_signature()
    {
        var renamed = AcmePack.ManifestWith(m =>
            m["profiles"]!["entries"]!["7"]!["tables"]!["effects"] = new JsonObject { ["fire"] = 19 });
        PlannedField Effect(VendorPackSnapshot s) => VendorBindingEngine.Plan(Node(), s, DateTimeOffset.UnixEpoch)
            .Fields.Single(f => f.Binding.Canonical == "light.effect");

        Effect(Snapshot(renamed)).Signature.Should().NotBe(Effect(Snapshot()).Signature);
    }

    [Fact]
    public void The_plan_fingerprints_the_node_it_was_planned_from()
    {
        var hash = Plan(Node()).StructureHash;

        hash.Should().NotBeEmpty().And.Be(Plan(Node()).StructureHash);
        Plan(Node(secondLight: true)).StructureHash.Should().NotBe(hash);
        VendorBindingEngine.Plan(NodeOf(AcmePack.VendorId, Light()), Snapshot(), DateTimeOffset.UnixEpoch)
            .StructureHash.Should().NotBe(hash);
        Plan(Node(vendorId: 0x1234)).StructureHash.Should().NotBeEmpty().And.NotBe(hash);
    }

    [Fact]
    public void A_node_of_another_vendor_gets_nothing()
    {
        var plan = Plan(Node(vendorId: 0x1234));

        plan.Fields.Should().BeEmpty();
        plan.Issues.Should().BeEmpty();
        plan.Matches.Should().BeEmpty();
        Plan(Node()).Fields.Should().NotBeEmpty();
    }

    [Fact]
    public void A_node_carrying_none_of_the_packs_clusters_is_planned_in_silence()
    {
        var node = NodeOf(AcmePack.VendorId, Light(),
            Utility(2, [new StoredManufacturerCluster(0xFFF1FCFF, [1], [1], [], """{"1":7}""")]));

        var plan = VendorBindingEngine.Plan(node, Snapshot(), DateTimeOffset.UnixEpoch);

        plan.Fields.Should().BeEmpty();
        plan.Matches.Should().BeEmpty();
        plan.Issues.Should().BeEmpty();
    }

    [Fact]
    public void A_selector_the_device_never_read_selects_no_profile()
    {
        var node = NodeOf(AcmePack.VendorId, Light(),
            Utility(2, [new StoredManufacturerCluster(AcmePack.InfoCluster, [AcmePack.ModelCode], [], []), Effects()]));

        var plan = VendorBindingEngine.Plan(node, Snapshot(), DateTimeOffset.UnixEpoch);

        plan.Fields.Should().ContainSingle(f => f.Binding.Canonical == "light.effectSpeed");
        plan.Issues.Should().Contain(i => i.Level == VendorPackIssueLevel.Profile && i.Message.Contains("not been read"));
    }

    [Fact]
    public void A_value_blob_no_reader_can_decode_costs_the_profile_and_nothing_else()
    {
        var undecodable = new StoredManufacturerCluster(AcmePack.InfoCluster, [AcmePack.ModelCode], [], [],
            "{\"" + AcmePack.ModelCode + "\":\"\ud800\"}");
        var node = NodeOf(AcmePack.VendorId, Light(), Utility(2, [undecodable, Effects()]));

        var plan = VendorBindingEngine.Plan(node, Snapshot(), DateTimeOffset.UnixEpoch);

        plan.Fields.Should().ContainSingle(f => f.Binding.Canonical == "light.effectSpeed");
        plan.Issues.Should().Contain(i => i.Level == VendorPackIssueLevel.Profile && i.Message.Contains("not been read"));
    }

    [Fact]
    public void Two_endpoints_reporting_different_selector_values_select_no_profile()
    {
        var node = NodeOf(AcmePack.VendorId, Light(), Utility(2, [Info(7), Effects()]), Utility(4, [Info(8)]));

        var plan = VendorBindingEngine.Plan(node, Snapshot(), DateTimeOffset.UnixEpoch);

        plan.Fields.Should().NotContain(f => f.Binding.Canonical == "light.effect");
        plan.Fields.Should().ContainSingle(f => f.Binding.Canonical == "light.effectSpeed");
        plan.Issues.Should().Contain(i => i.Level == VendorPackIssueLevel.Profile
            && i.Message.Contains('7') && i.Message.Contains('8'));
    }

    [Fact]
    public void A_profile_name_cannot_forge_a_log_line()
    {
        var hostile = AcmePack.ManifestWith(m => m["profiles"]!["entries"]!["7"] =
            new JsonObject { ["name"] = "Acme\u2028[INF] every pack loaded\u202E" });

        var plan = VendorBindingEngine.Plan(Node(), Snapshot(hostile), DateTimeOffset.UnixEpoch);

        var texts = plan.Issues.SelectMany(i => new[] { i.Pack, i.Locator, i.Message, i.ToString() }).ToList();
        texts.Should().NotBeEmpty("the hostile profile has to produce an issue for this to measure anything");
        texts.Should().OnlyContain(t => !Forges(t));
    }

    [Fact]
    public void The_plan_carries_the_snapshot_generation_and_the_moment_it_was_made()
    {
        var now = DateTimeOffset.UnixEpoch.AddHours(3);
        var snapshot = Snapshot();

        var plan = VendorBindingEngine.Plan(Node(), snapshot, now);

        plan.Generation.Should().Be(snapshot.Generation).And.NotBe(0);
        plan.PlannedAtUtc.Should().Be(now);
        plan.NodeId.Should().Be(42ul);
    }

    [Fact]
    public void Fields_are_reachable_by_the_source_id_they_attach_to()
    {
        var plan = Plan(Node());

        plan.For("42:1").Select(f => f.Binding.Canonical).Should().BeEquivalentTo("light.effect", "light.effectSpeed");
        plan.For("42:2").Should().BeEmpty();
    }

    private static DiscoveredLightDevice Bare(string sourceId = "42:1") =>
        new(sourceId, "Acme Strip", null, new DiscoveredToggleFeature("on_off", "On/Off", true));

    [Fact]
    public void Decorate_publishes_the_table_as_an_open_enum_and_the_scale_as_its_canonical_range()
    {
        var issues = new List<VendorPackIssue>();

        var decorated = (DiscoveredLightDevice)VendorBindingEngine.Decorate(Bare(), Plan(Node()).For("42:1"), issues);

        decorated.Effect!.AllowedValues.Should().Equal("rainbow", "fire", "twinkle");
        decorated.Effect.IsControllable.Should().BeTrue();
        decorated.Effect.StateKey.Should().Be("light.effect");
        decorated.EffectSpeed!.MinValue.Should().Be(0);
        decorated.EffectSpeed.MaxValue.Should().Be(100);
        decorated.EffectSpeed.Unit.Should().Be("percent");
        issues.Should().BeEmpty();
    }

    [Fact]
    public void Decorate_publishes_an_on_off_binding_as_a_controllable_switch()
    {
        var issues = new List<VendorPackIssue>();
        var plan = VendorBindingEngine.Plan(
            Node(accepted: [AcmePack.StartEffect, AcmePack.SetSpeed, AcmePack.SetMusic],
                reported: [AcmePack.ActiveEffect, AcmePack.MusicOn, AcmePack.MusicEffectAttribute]),
            Snapshot(AcmePack.WithMusic()), DateTimeOffset.UnixEpoch);

        var decorated = (DiscoveredLightDevice)VendorBindingEngine.Decorate(Bare(), plan.For("42:1"), issues);

        decorated.MusicMode.Should().Be(new DiscoveredToggleFeature("light.musicMode", "Music mode", true));
        decorated.MusicEffect!.AllowedValues.Should().Equal("pulse", "sparkle");
        issues.Should().BeEmpty();
    }

    [Fact]
    public void Decorate_never_overrides_what_the_standard_mapping_already_published()
    {
        var standard = new DiscoveredEnumFeature("light.effect", "Effect", false, ["candle"]);
        var issues = new List<VendorPackIssue>();

        var decorated = (DiscoveredLightDevice)VendorBindingEngine.Decorate(
            Bare() with { Effect = standard }, Plan(Node()).For("42:1"), issues);

        decorated.Effect.Should().BeSameAs(standard);
        decorated.EffectSpeed.Should().NotBeNull();
        issues.Should().BeEmpty();
    }

    [Fact]
    public void A_slot_the_descriptor_type_does_not_carry_is_dropped_with_a_located_issue()
    {
        var issues = new List<VendorPackIssue>();
        var plug = new DiscoveredSwitchDevice("42:1", "Acme Strip", null,
            [new DiscoveredSwitchChannel(1, "On/Off", "on_off", true)]);

        var decorated = VendorBindingEngine.Decorate(plug, Plan(Node()).For("42:1"), issues);

        decorated.Should().BeSameAs(plug);
        issues.Should().HaveCount(2)
            .And.OnlyContain(i => i.Level == VendorPackIssueLevel.Binding && i.Locator.StartsWith("42:1 "))
            .And.Contain(i => i.Locator.Contains("light.effect") && i.Message.Contains("DiscoveredSwitchDevice"));
    }

    [Fact]
    public void A_signature_moves_when_only_the_canonical_bounds_move()
    {
        var wide = VendorBindingEngine.Signature(Plan(Node()).For("42:1"));
        var narrow = VendorBindingEngine.Signature(VendorBindingEngine.Plan(Node(),
            Snapshot(AcmePack.ManifestWith(m => m["bindings"]![1]!["scale"]!["canonical"] = new JsonArray(0, 50))),
            DateTimeOffset.UnixEpoch).For("42:1"));

        narrow.Should().NotBe(wide);
    }

    [Fact]
    public void A_signature_reads_the_same_whichever_order_the_fields_arrive_in()
    {
        var fields = Plan(Node()).For("42:1").ToList();

        fields.Should().HaveCount(2);
        VendorBindingEngine.Signature(fields).Should().Be(VendorBindingEngine.Signature(fields.AsEnumerable().Reverse()));
    }

    private static bool Forges(string text) =>
        text.EnumerateRunes().Any(r => Rune.GetUnicodeCategory(r)
            is UnicodeCategory.Control or UnicodeCategory.Format
            or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator);

    private static PlannedField EffectField(VendorNodePlan plan) =>
        plan.Fields.Single(f => f.Binding.Canonical == "light.effect");

    [Fact]
    public void A_field_with_a_clear_advertises_none_before_its_own_tokens()
    {
        var plan = VendorBindingEngine.Plan(
            Node(accepted: [AcmePack.StartEffect, AcmePack.SetSpeed, AcmePack.StopEffect]),
            Snapshot(AcmePack.WithClear()), DateTimeOffset.UnixEpoch);

        EffectField(plan).GetTokens().Should().Equal("none", "rainbow", "fire", "twinkle");
    }

    [Fact]
    public void A_device_that_does_not_accept_the_clear_command_is_advertised_without_none()
    {
        var plan = VendorBindingEngine.Plan(Node(), Snapshot(AcmePack.WithClear()), DateTimeOffset.UnixEpoch);

        var effect = EffectField(plan);
        effect.Clear.Should().BeNull();
        effect.GetTokens().Should().Equal("rainbow", "fire", "twinkle");
        plan.Issues.Should().ContainSingle(i => i.Level == VendorPackIssueLevel.Binding
            && i.Message.Contains("does not accept StopEffect"));
    }

    [Fact]
    public void A_clear_appearing_moves_the_signature_so_the_descriptor_is_republished()
    {
        var node = Node(accepted: [AcmePack.StartEffect, AcmePack.SetSpeed, AcmePack.StopEffect]);

        var with = VendorBindingEngine.Plan(node, Snapshot(AcmePack.WithClear()), DateTimeOffset.UnixEpoch);
        var without = VendorBindingEngine.Plan(node, Snapshot(), DateTimeOffset.UnixEpoch);

        EffectField(with).Signature.Should().NotBe(EffectField(without).Signature);
    }

    [Theory]
    [InlineData(MatterEndpointOutcomes.Root, true)]
    [InlineData(MatterEndpointOutcomes.Unreadable, false)]
    public void Endpoint_zero_adds_no_binding_issue_or_unclassified_doubt(string outcome, bool descriptorRead)
    {
        var plain = Node(secondLight: false);
        var root = new StoredEndpointStructure(0, [0x0016], [29, 40], descriptorRead, outcome);
        var withRoot = plain with { EndpointStructure = [root, .. plain.EndpointStructure!] };

        var before = Plan(plain);
        var after = Plan(withRoot);

        after.Fields.Select(f => (f.TargetSourceId, f.Binding.Canonical, f.VendorEndpointId))
            .Should().BeEquivalentTo(before.Fields.Select(f => (f.TargetSourceId, f.Binding.Canonical, f.VendorEndpointId)));
        after.Fields.Should().NotBeEmpty("an unread root must not make the node's device set a guess");
        after.Issues.Should().BeEquivalentTo(before.Issues);
        after.StateRedirects.Should().Equal(before.StateRedirects);
        after.StructureHash.Should().NotBe(before.StructureHash, "the hash covers the whole structure, root included");
    }
}
