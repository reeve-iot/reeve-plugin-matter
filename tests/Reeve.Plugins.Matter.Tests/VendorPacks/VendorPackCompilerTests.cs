using AwesomeAssertions;
using System.Text;
using System.Text.Json.Nodes;
using Reeve.PluginAbstractions;
using Reeve.Plugins.Matter.VendorPacks;
using Xunit;

namespace Reeve.Plugins.Matter.Tests.VendorPacks;

public sealed class VendorPackCompilerTests
{
    private static VendorPackCompileResult Compile(string? manifest = null, Dictionary<string, string>? files = null,
        string hash = "hash", Func<string, CanonicalSlot?>? resolveSlot = null) =>
        VendorPackCompiler.Compile(AcmePack.Url, hash, manifest ?? AcmePack.Manifest, files ?? AcmePack.Files(),
            resolveSlot ?? CanonicalSlots.Resolve);

    private sealed record FakeMusicDescriptor(string Id)
    {
        public DiscoveredToggleFeature? MusicMode { get; init; }
        public DiscoveredEnumFeature? MusicEffect { get; init; }
    }

    private sealed record FakeMusicState(string Id)
    {
        public bool? MusicMode { get; init; }
        public string? MusicEffect { get; init; }
    }

    private static CanonicalSlot? WithMusicSlots(string key) => key switch
    {
        "light.musicMode" => CanonicalSlots.Resolve(key, [new(key, CanonicalSlotKind.Toggle,
            typeof(FakeMusicDescriptor), typeof(FakeMusicState), "MusicMode", "Music mode", null)]),
        "light.musicEffect" => CanonicalSlots.Resolve(key, [new(key, CanonicalSlotKind.OpenEnum,
            typeof(FakeMusicDescriptor), typeof(FakeMusicState), "MusicEffect", "Music effect", null)]),
        _ => CanonicalSlots.Resolve(key),
    };

    private static VendorPackCompileResult CompileMusic(Action<JsonObject>? edit = null)
    {
        var manifest = JsonNode.Parse(AcmePack.WithMusic())!.AsObject();
        edit?.Invoke(manifest);
        return Compile(manifest.ToJsonString(), resolveSlot: WithMusicSlots);
    }

    [Fact]
    public void The_acme_pack_compiles()
    {
        var pack = Compile().Pack!;

        pack.Name.Should().Be("acme");
        pack.VendorId.Should().Be(AcmePack.VendorId);
        pack.Clusters.Select(c => c.Id).Should().Equal(AcmePack.InfoCluster, AcmePack.EffectsCluster);
        pack.Profiles!.SelectorClusterId.Should().Be(AcmePack.InfoCluster);
        pack.Profiles.SelectorAttributeId.Should().Be(AcmePack.ModelCode);
        pack.Profiles.Entries["7"].Tables["effects"].Tokens.Should().Equal("rainbow", "fire", "twinkle");

        var effect = pack.Bindings.Single(b => b.Canonical == "light.effect");
        effect.ClusterId.Should().Be(AcmePack.EffectsCluster);
        effect.CommandId.Should().Be(AcmePack.StartEffect);
        effect.Fields.Should().ContainSingle(f => f.Id == 0 && f.Constant == null);
        effect.StateAttributeId.Should().Be(AcmePack.ActiveEffect);

        pack.Bindings.Should().ContainSingle(b => b.Canonical == "light.effectSpeed");
    }

    [Fact]
    public void A_binding_the_running_sdk_cannot_hold_is_a_binding_issue_and_nothing_else_drops()
    {
        var result = VendorPackCompiler.Compile(AcmePack.Url, "hash", AcmePack.Manifest, AcmePack.Files(),
            key => key == "light.effectSpeed" ? null : CanonicalSlots.Resolve(key));

        SpeedIssues(result).Should().ContainSingle().Which.Level.Should().Be(VendorPackIssueLevel.Binding);
        result.Issues.Should().HaveCount(1, "the refused binding is the only thing that drops");
        result.Pack!.Clusters.Should().HaveCount(2);
        result.Pack.Bindings.Should().ContainSingle(b => b.Canonical == "light.effect");
    }

    [Fact]
    public void A_table_sends_its_first_value_and_reads_back_any()
    {
        var table = Compile().Pack!.Profiles!.Entries["7"].Tables["effects"];

        table.Send("twinkle").Should().Be(30);
        table.TokenFor(31).Should().Be("twinkle");
        table.TokenFor(99).Should().BeNull();
        table.Send("nope").Should().BeNull();
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(50, 128)]
    [InlineData(100, 255)]
    [InlineData(150, 255)]
    [InlineData(-5, 1)]
    [InlineData(double.PositiveInfinity, 255)]
    [InlineData(double.NegativeInfinity, 1)]
    [InlineData(double.NaN, 1)]
    public void A_scale_maps_linearly_rounds_and_clamps(double canonical, long device)
    {
        var scale = CompiledScale.TryCreate(0, 100, 1, 255)!;

        scale.ToDevice(canonical).Should().Be(device);
    }

    [Theory]
    [InlineData(128, 50)]
    [InlineData(1000, 100)]
    [InlineData(double.NegativeInfinity, 0)]
    [InlineData(double.NaN, 0)]
    public void A_scale_reads_back_clamped_and_never_as_nan(double device, double canonical) =>
        CompiledScale.TryCreate(0, 100, 1, 255)!.ToCanonical(device).Should().Be(canonical);

    [Fact]
    public void A_reversed_device_range_is_an_inverted_mapping()
    {
        var scale = CompiledScale.TryCreate(0, 100, 255, 1)!;

        scale.ToDevice(0).Should().Be(255);
        scale.ToDevice(100).Should().Be(1);
        scale.ToCanonical(1).Should().Be(100);
        scale.ToCanonical(300).Should().Be(0);
    }

    [Theory]
    [InlineData(5, 5, 1, 255)]
    [InlineData(100, 0, 1, 255)]
    [InlineData(0, 100, 3, 3)]
    [InlineData(double.NaN, 100, 1, 255)]
    [InlineData(0, double.NaN, 1, 255)]
    [InlineData(0, 100, double.NaN, 255)]
    [InlineData(0, 100, 1, double.NaN)]
    [InlineData(0, double.PositiveInfinity, 1, 255)]
    [InlineData(-1e308, 1e308, 1, 255)]
    [InlineData(0, 100, 0, 1e300)]
    [InlineData(0, 100, 1e300, 0)]
    public void A_degenerate_scale_cannot_be_created(double canonicalMin, double canonicalMax, double deviceMin, double deviceMax) =>
        CompiledScale.TryCreate(canonicalMin, canonicalMax, deviceMin, deviceMax).Should().BeNull();

    [Fact]
    public void A_tiny_canonical_span_still_maps_without_nan()
    {
        var scale = CompiledScale.TryCreate(0, 1e-300, 0, 255)!;

        scale.ToDevice(1e-300).Should().Be(255);
        scale.ToDevice(5e-301).Should().Be(128);
        double.IsNaN(scale.ToCanonical(128)).Should().BeFalse();
    }

    [Fact]
    public void An_invalid_manifest_is_no_pack()
    {
        var result = Compile("{");

        result.Pack.Should().BeNull();
        result.Issues.Should().ContainSingle(i => i.Level == VendorPackIssueLevel.Manifest);
    }

    [Fact]
    public void A_malformed_zap_file_drops_its_clusters_and_the_bindings_on_them()
    {
        var files = AcmePack.Files();
        files["acme-effects.xml"] = "<configurator>";

        var result = Compile(files: files);

        result.Pack!.Clusters.Select(c => c.Id).Should().Equal(AcmePack.InfoCluster);
        result.Pack.Bindings.Should().BeEmpty();
        result.Issues.Should().Contain(i => i.Level == VendorPackIssueLevel.ZapFile);
        result.Issues.Should().Contain(i => i.Level == VendorPackIssueLevel.Binding && i.Locator.Contains("light.effect"));
    }

    [Fact]
    public void A_zap_file_missing_from_the_bundle_drops_like_a_malformed_one()
    {
        var files = AcmePack.Files();
        files.Remove("acme-info.xml");

        var result = Compile(files: files);

        result.Pack!.Clusters.Select(c => c.Id).Should().Equal(AcmePack.EffectsCluster);
        result.Issues.Should().Contain(i => i.Level == VendorPackIssueLevel.ZapFile && i.Locator == "acme-info.xml");
        result.Issues.Should().Contain(i => i.Level == VendorPackIssueLevel.Profile, "the selector lived in that file");
    }

    [Fact]
    public void A_cluster_id_defined_again_in_another_file_drops_that_copy_naming_both_files()
    {
        var manifest = AcmePack.ManifestWith(m => m["zap"]!.AsArray().Add("acme-copy.xml"));
        var files = AcmePack.Files();
        files["acme-copy.xml"] = AcmePack.EffectsXml.Replace("<name>AcmeEffects</name>", "<name>AcmeEffectsCopy</name>");

        var result = Compile(manifest, files);

        result.Pack!.Clusters.Select(c => c.Name).Should().Equal("AcmeInfo", "AcmeEffects");
        result.Pack.Bindings.Should().Contain(b => b.Canonical == "light.effect");
        result.Issues.Should().ContainSingle(i => i.Level == VendorPackIssueLevel.Cluster).Which.Should().Match<VendorPackIssue>(i =>
            i.Locator == "acme-copy.xml › AcmeEffectsCopy" && i.Message.Contains("acme-effects.xml"));
    }

    [Fact]
    public void An_unknown_command_name_drops_that_field_only()
    {
        var manifest = AcmePack.ManifestWith(m => m["bindings"]![0]!["command"]!["name"] = "NoSuchCommand");

        var result = Compile(manifest);

        result.Pack!.Bindings.Should().NotContain(b => b.Canonical == "light.effect");
        result.Pack.Clusters.Should().HaveCount(2);
        result.Issues.Should().ContainSingle(i => i.Level == VendorPackIssueLevel.Binding && i.Locator.Contains("(light.effect)"));
    }

    [Fact]
    public void A_mandatory_field_left_out_of_the_template_fails_the_binding()
    {
        var manifest = AcmePack.ManifestWith(m =>
            m["bindings"]![0]!["command"]!["fields"] = new JsonObject { ["Transition"] = "$value" });

        var result = Compile(manifest);

        result.Pack!.Bindings.Should().NotContain(b => b.Canonical == "light.effect");
        result.Issues.Should().Contain(i => i.Message.Contains("Effect is mandatory"));
    }

    [Fact]
    public void A_table_no_profile_carries_fails_the_binding()
    {
        var manifest = AcmePack.ManifestWith(m => m["bindings"]![0]!["table"] = "moods");

        Compile(manifest).Issues.Should().Contain(i => i.Message.Contains("moods"));
    }

    [Fact]
    public void A_canonical_key_the_running_sdk_does_not_know_drops_that_binding_only()
    {
        var manifest = AcmePack.ManifestWith(m => m["bindings"]![0]!["canonical"] = "light.sparkle");

        var result = Compile(manifest);

        result.Pack!.Bindings.Should().NotContain(b => b.Canonical == "light.sparkle");
        result.Issues.Should().ContainSingle(i => i.Locator.Contains("light.sparkle"));
    }

    [Fact]
    public void A_cluster_of_another_vendor_is_left_out()
    {
        var files = AcmePack.Files();
        files["acme-info.xml"] = AcmePack.InfoXml.Replace("0xFFF1", "0xFFF2");

        var result = Compile(files: files);

        result.Pack!.Clusters.Should().NotContain(c => c.Id == 0xFFF2FC00);
        result.Issues.Should().Contain(i => i.Level == VendorPackIssueLevel.Cluster && i.Message.Contains("0xFFF2"));
    }

    [Fact]
    public void A_value_placed_in_a_non_integer_field_fails_the_binding()
    {
        var files = AcmePack.Files();
        files["acme-effects.xml"] = AcmePack.EffectsXml.Replace("<arg name=\"Effect\" type=\"int32u\"/>",
            "<arg name=\"Effect\" type=\"char_string\"/>");

        Compile(files: files).Issues.Should().Contain(i => i.Message.Contains("integer field"));
    }

    [Fact]
    public void The_schema_hash_follows_the_schema_content_and_nothing_else()
    {
        var baseline = Compile().Pack!.SchemaHash;

        baseline.Should().MatchRegex("^[0-9a-f]{64}$");
        Compile().Pack!.SchemaHash.Should().Be(baseline, "the same content compiles to the same hash");
        Compile(hash: "another-bundle").Pack!.SchemaHash.Should().Be(baseline, "the bundle address is not schema");
        Compile(AcmePack.ManifestWith(m => m["bindings"] = new JsonArray())).Pack!.SchemaHash
            .Should().Be(baseline, "bindings are not pushed to the adapter");
        Compile(AcmePack.ManifestWith(m => m["zap"] = new JsonArray("acme-effects.xml", "acme-info.xml"))).Pack!.SchemaHash
            .Should().Be(baseline, "clusters are pushed in id order whatever the file order");

        var files = AcmePack.Files();
        files["acme-effects.xml"] = AcmePack.EffectsXml.Replace("<arg name=\"Speed\" type=\"int8u\"/>",
            "<arg name=\"Speed\" type=\"int16u\"/>");
        Compile(files: files).Pack!.SchemaHash.Should().NotBe(baseline, "a field type is part of the pushed schema");
    }

    [Fact]
    public void The_schema_hash_is_the_hash_of_the_clusters_the_pack_pushes()
    {
        var pack = Compile().Pack!;

        VendorSchemaHash.Of(pack.Clusters).Should().Be(pack.SchemaHash);
        VendorSchemaHash.Of([]).Should().NotBe(pack.SchemaHash);
    }

    private const string TransitionArg = "<arg name=\"Transition\" type=\"int16u\" optional=\"true\"/>";

    private const string ConstantArgs = """
        <arg name="Small" type="int8u" optional="true"/>
        <arg name="Flag" type="boolean" optional="true"/>
        <arg name="Label" type="char_string" optional="true"/>
        <arg name="Blob" type="octet_string" optional="true"/>
        <arg name="Level" type="single" optional="true"/>
        <arg name="Mask" type="bitmap8" optional="true"/>
        <arg name="Mask16" type="bitmap16" optional="true"/>
        <arg name="Mask32" type="bitmap32" optional="true"/>
        <arg name="Colors" type="int8u" array="true" optional="true"/>
        <arg name="Config" type="AcmeEffectConfig" optional="true"/>
        """;

    private static Dictionary<string, string> FilesWithEffects(
        string startEffectArgs = "", string clusterElements = "", string structs = "", string infoAttributes = "")
    {
        var files = AcmePack.Files();
        files["acme-effects.xml"] = AcmePack.EffectsXml
            .Replace(TransitionArg, TransitionArg + startEffectArgs)
            .Replace("</cluster>", clusterElements + "</cluster>")
            .Replace("<configurator>", "<configurator>" + structs);
        files["acme-info.xml"] = AcmePack.InfoXml.Replace("</cluster>", infoAttributes + "</cluster>");
        return files;
    }

    private static string WithEffectFields(string field, string constant) => AcmePack.ManifestWith(m =>
        m["bindings"]![0]!["command"]!["fields"] = new JsonObject { ["Effect"] = "$value", [field] = JsonNode.Parse(constant) });

    private static string WithRawConstant(string raw) =>
        WithEffectFields("Small", "\"RAWMARK\"").Replace("RAWMARK", raw, StringComparison.Ordinal);

    private static IEnumerable<VendorPackIssue> EffectIssues(VendorPackCompileResult result) =>
        result.Issues.Where(i => i.Locator.Contains("(light.effect)"));

    [Theory]
    [InlineData("intConfig")]
    [InlineData("uint8Pair")]
    [InlineData("enumSettings")]
    public void A_value_placed_in_a_struct_named_like_an_integer_fails_the_binding(string structName)
    {
        var files = FilesWithEffects(
            clusterElements: $"""<command source="client" code="0x05" name="Configure"><arg name="Cfg" type="{structName}"/></command>""",
            structs: $"""<struct name="{structName}"><cluster code="0xFC10"/><item fieldId="0" name="Mode" type="int8u"/></struct>""");
        var manifest = AcmePack.ManifestWith(m => m["bindings"]![0]!["command"] =
            new JsonObject { ["name"] = "Configure", ["fields"] = new JsonObject { ["Cfg"] = "$value" } });

        var result = Compile(manifest, files);

        result.Pack!.Clusters.Single(c => c.Id == AcmePack.EffectsCluster).Structs.Should().Contain(s => s.Name == structName);
        result.Pack.Bindings.Should().NotContain(b => b.Canonical == "light.effect");
        EffectIssues(result).Should().ContainSingle().Which.Message.Should().Contain("integer field");
    }

    [Theory]
    [InlineData("Transition", "\"abc\"")]
    [InlineData("Transition", "true")]
    [InlineData("Small", "256")]
    [InlineData("Small", "-1")]
    [InlineData("Small", "1.5")]
    [InlineData("Flag", "7")]
    [InlineData("Flag", "\"true\"")]
    [InlineData("Label", "7")]
    [InlineData("Blob", "7")]
    [InlineData("Blob", "\"abc\"")]
    [InlineData("Blob", "\"zz\"")]
    [InlineData("Blob", "\"0a\\n\"")]
    [InlineData("Level", "\"1\"")]
    [InlineData("Mask", "256")]
    [InlineData("Mask", "255")]
    [InlineData("Mask", "1")]
    [InlineData("Mask16", "1")]
    [InlineData("Mask32", "4294967295")]
    [InlineData("Colors", "1")]
    [InlineData("Config", "1")]
    public void A_constant_its_field_cannot_hold_fails_the_binding(string field, string constant)
    {
        var result = Compile(WithEffectFields(field, constant), FilesWithEffects(ConstantArgs));

        result.Pack!.Bindings.Should().NotContain(b => b.Canonical == "light.effect");
        EffectIssues(result).Should().ContainSingle().Which.Should().Match<VendorPackIssue>(i =>
            i.Level == VendorPackIssueLevel.Binding && i.Message.Contains($"StartEffect.{field}"));
    }

    [Theory]
    [InlineData("Small", "255")]
    [InlineData("Small", "2.0")]
    [InlineData("Transition", "1e2")]
    [InlineData("Flag", "false")]
    [InlineData("Label", "\"hi\"")]
    [InlineData("Blob", "\"0aff\"")]
    [InlineData("Blob", "\"\"")]
    [InlineData("Level", "1.5")]
    [InlineData("Mask", "0")]
    [InlineData("Mask16", "0")]
    [InlineData("Mask32", "0")]
    public void A_constant_its_field_holds_is_kept(string field, string constant)
    {
        var result = Compile(WithEffectFields(field, constant), FilesWithEffects(ConstantArgs));

        EffectIssues(result).Should().BeEmpty();
        result.Pack!.Bindings.Single(b => b.Canonical == "light.effect").Fields
            .Should().Contain(f => f.Constant != null && f.Constant.Value.GetRawText() == constant);
    }

    [Fact]
    public void A_pack_with_more_faults_than_the_cap_lists_the_cap_and_counts_the_rest()
    {
        const string binding = """
            { "canonical": "light.nope", "cluster": "AcmeEffects",
              "command": { "name": "StartEffect", "fields": { "Effect": "$value" } } }
            """;
        var manifest = AcmePack.ManifestWith(m => m["bindings"] =
            new JsonArray(Enumerable.Range(0, 5000).Select(_ => JsonNode.Parse(binding)).ToArray()));

        var result = Compile(manifest);

        result.Issues.Should().HaveCount(VendorPackCompiler.MaxIssuesPerPack + 1);
        result.Issues[^1].Message.Should().Contain("not listed");
        result.Pack!.Bindings.Should().BeEmpty();
    }

    [Fact]
    public void A_file_the_bundle_never_carried_is_named_however_many_issues_came_before_it()
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["foreign-a.xml"] = Foreign("A"),
            ["foreign-b.xml"] = Foreign("B"),
        };
        var manifest = AcmePack.ManifestWith(m =>
        {
            m["zap"] = new JsonArray("foreign-a.xml", "foreign-b.xml", "absent.xml");
            m["bindings"] = new JsonArray();
            m.Remove("profiles");
        });

        var result = Compile(manifest, files);

        result.Issues.Count(i => i.Level == VendorPackIssueLevel.Cluster)
            .Should().Be(VendorPackCompiler.MaxIssuesPerPack, "the cap has to bite before the missing file is reached");
        result.Issues.Should().ContainSingle(i => i.Level == VendorPackIssueLevel.ZapFile && i.Locator == "absent.xml")
            .Which.Message.Should().Be("the file is not in the bundle");
        result.Issues[^1].Message.Should().Contain("not listed");
    }

    private static string Foreign(string tag) =>
        "<configurator>" + string.Concat(Enumerable.Range(0, 64).Select(i =>
            $"<cluster manufacturerCode=\"0xFFF2\"><name>Foreign{tag}{i}</name><code>0x{0xFC00 + i:X4}</code></cluster>"))
        + "</configurator>";

    [Fact]
    public void A_bitmap_constant_other_than_zero_is_refused_because_the_schema_names_no_bits()
    {
        var result = Compile(WithEffectFields("Mask", "1"), FilesWithEffects(ConstantArgs));

        EffectIssues(result).Should().ContainSingle().Which.Message.Should().Contain("needs 0; this pack's schema names no bits");
    }

    [Fact]
    public void A_constant_the_issue_echoes_cannot_forge_a_log_line_or_reorder_one()
    {
        var result = Compile(WithRawConstant("A\u2028[INF] every pack loaded\u202E"), FilesWithEffects(ConstantArgs));

        var message = EffectIssues(result).Should().ContainSingle().Subject.Message;
        message.Should().NotContainAny("\u2028", "\u202E").And.Contain("\\u2028").And.Contain("\\u202E");
    }

    [Fact]
    public void A_constant_the_issue_echoes_is_bounded()
    {
        var result = Compile(WithRawConstant(new string('x', 5000)), FilesWithEffects(ConstantArgs));

        var message = EffectIssues(result).Should().ContainSingle().Subject.Message;
        message.Should().EndWith("…");
        message.Count(c => c == 'x').Should().BeLessThan(VendorPackCompiler.MaxExcerptChars);
    }

    [Fact]
    public void A_constant_the_issue_echoes_is_cut_between_whole_characters()
    {
        var result = Compile(WithRawConstant(string.Concat(Enumerable.Repeat("\U0001F600", 200))),
            FilesWithEffects(ConstantArgs));

        var message = EffectIssues(result).Should().ContainSingle().Subject.Message;
        Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(message)).Should().Be(message,
            "a cut through a surrogate pair leaves a code point no encoder can carry");
    }

    [Fact]
    public void A_table_value_the_value_field_cannot_hold_drops_that_token_only()
    {
        var manifest = AcmePack.ManifestWith(m => m["profiles"]!["entries"]!["7"]!["tables"]!["effects"] =
            JsonNode.Parse("""{ "rainbow": -5, "fire": 19, "twinkle": [30, 4294967296] }"""));

        var result = Compile(manifest);

        var table = result.Pack!.Profiles!.Entries["7"].Tables["effects"];
        table.Tokens.Should().Equal("fire");
        table.TokenFor(30).Should().BeNull();
        result.Pack.Bindings.Should().Contain(b => b.Canonical == "light.effect");
        result.Issues.Where(i => i.Level == VendorPackIssueLevel.Profile).Select(i => i.Locator).Should().BeEquivalentTo(
            "pack.json › profiles.entries.7.tables.effects.rainbow", "pack.json › profiles.entries.7.tables.effects.twinkle");
    }

    [Fact]
    public void A_table_value_is_checked_against_the_width_of_the_field_it_is_sent_in()
    {
        var files = AcmePack.Files();
        files["acme-effects.xml"] = AcmePack.EffectsXml.Replace("<arg name=\"Effect\" type=\"int32u\"/>",
            "<arg name=\"Effect\" type=\"int8u\"/>");
        var manifest = AcmePack.ManifestWith(m => m["profiles"]!["entries"]!["7"]!["tables"]!["effects"] =
            JsonNode.Parse("""{ "rainbow": 4, "fire": 256 }"""));

        var result = Compile(manifest, files);

        result.Pack!.Profiles!.Entries["7"].Tables["effects"].Tokens.Should().Equal("rainbow");
        result.Issues.Should().ContainSingle(i => i.Level == VendorPackIssueLevel.Profile).Which.Locator
            .Should().Be("pack.json › profiles.entries.7.tables.effects.fire");
    }

    [Fact]
    public void A_device_value_two_tokens_share_keeps_the_first_and_names_both()
    {
        var manifest = AcmePack.ManifestWith(m => m["profiles"]!["entries"]!["7"]!["tables"]!["effects"] =
            JsonNode.Parse("""{ "rainbow": 4, "fire": 4, "twinkle": [30, 31] }"""));

        var result = Compile(manifest);

        var table = result.Pack!.Profiles!.Entries["7"].Tables["effects"];
        table.Tokens.Should().Equal("rainbow", "twinkle");
        table.TokenFor(4).Should().Be("rainbow");
        table.Send("fire").Should().BeNull();
        result.Issues.Should().ContainSingle(i => i.Level == VendorPackIssueLevel.Profile).Which.Should().Match<VendorPackIssue>(i =>
            i.Locator == "pack.json › profiles.entries.7.tables.effects.fire" && i.Message.Contains("rainbow") && i.Message.Contains("fire"));
    }

    [Theory]
    [InlineData("ModelText")]
    [InlineData("ModelList")]
    public void A_selector_that_is_not_an_integer_attribute_is_a_profile_issue(string attribute)
    {
        var files = FilesWithEffects(infoAttributes: """
            <attribute side="server" code="0x0001" type="char_string">ModelText</attribute>
            <attribute side="server" code="0x0002" type="array" entryType="int8u">ModelList</attribute>
            """);
        var manifest = AcmePack.ManifestWith(m => m["profiles"]!["selector"]!["attribute"] = attribute);

        var result = Compile(manifest, files);

        result.Pack!.Profiles.Should().BeNull();
        result.Issues.Should().ContainSingle(i => i.Level == VendorPackIssueLevel.Profile).Which.Locator
            .Should().Be("pack.json › profiles.selector");
    }

    [Theory]
    [InlineData("99999999999999999999")]
    [InlineData("4294967296")]
    [InlineData("007")]
    public void A_profile_key_the_selector_can_never_read_drops_that_profile_only(string key)
    {
        var manifest = AcmePack.ManifestWith(m => m["profiles"]!["entries"]![key] =
            JsonNode.Parse("""{ "name": "Ghost", "tables": { "effects": { "fire": 2 } } }"""));

        var result = Compile(manifest);

        result.Pack!.Profiles!.Entries.Keys.Should().BeEquivalentTo("7", "8");
        result.Issues.Should().ContainSingle(i => i.Level == VendorPackIssueLevel.Profile).Which.Locator
            .Should().Be($"pack.json › profiles.entries.{key}");
        result.Pack.Bindings.Should().Contain(b => b.Canonical == "light.effect");
    }

    [Fact]
    public void A_state_attribute_that_is_not_an_integer_fails_the_binding()
    {
        var files = FilesWithEffects(clusterElements: """<attribute side="server" code="0x0001" type="char_string">ActiveName</attribute>""");
        var manifest = AcmePack.ManifestWith(m => m["bindings"]![0]!["state"]!["attribute"] = "ActiveName");

        var result = Compile(manifest, files);

        result.Pack!.Bindings.Should().NotContain(b => b.Canonical == "light.effect");
        EffectIssues(result).Should().ContainSingle().Which.Message.Should().Contain("ActiveName");
    }

    [Fact]
    public void A_cluster_name_taken_in_another_file_drops_that_copy_naming_the_first_file()
    {
        var manifest = AcmePack.ManifestWith(m => m["zap"]!.AsArray().Add("acme-copy.xml"));
        var files = AcmePack.Files();
        files["acme-copy.xml"] = AcmePack.EffectsXml.Replace("<code>0xFC10</code>", "<code>0xFC11</code>");

        var result = Compile(manifest, files);

        result.Pack!.Clusters.Select(c => c.Id).Should().Equal(AcmePack.InfoCluster, AcmePack.EffectsCluster);
        result.Issues.Should().ContainSingle(i => i.Level == VendorPackIssueLevel.Cluster).Which.Should().Match<VendorPackIssue>(i =>
            i.Locator == "acme-copy.xml › AcmeEffects" && i.Message == "the name AcmeEffects is already taken in acme-effects.xml");
        result.Pack.Bindings.Single(b => b.Canonical == "light.effect").ClusterId.Should().Be(AcmePack.EffectsCluster);
    }

    [Fact]
    public void A_second_binding_for_the_same_canonical_field_is_dropped()
    {
        var manifest = AcmePack.ManifestWith(m => m["bindings"]!.AsArray().Add(m["bindings"]![0]!.DeepClone()));

        var result = Compile(manifest);

        result.Pack!.Bindings.Where(b => b.Canonical == "light.effect").Should().ContainSingle();
        EffectIssues(result).Should().ContainSingle().Which.Should().Match<VendorPackIssue>(i =>
            i.Locator == "pack.json › bindings[2] (light.effect)" && i.Message.Contains("already maps"));
    }

    [Fact]
    public void A_response_command_cannot_be_bound()
    {
        var files = FilesWithEffects(clusterElements:
            """<command source="server" code="0x10" name="EffectStatus"><arg name="Effect" type="int32u"/></command>""");
        var manifest = AcmePack.ManifestWith(m => m["bindings"]![0]!["command"]!["name"] = "EffectStatus");

        var result = Compile(manifest, files);

        result.Pack!.Clusters.Single(c => c.Id == AcmePack.EffectsCluster).Commands.Should().Contain(c => c.Name == "EffectStatus");
        result.Pack.Bindings.Should().NotContain(b => b.Canonical == "light.effect");
        EffectIssues(result).Should().ContainSingle().Which.Message.Should().Contain("no request command named EffectStatus");
    }

    [Theory]
    [InlineData("""{ "Effect": 4 }""")]
    [InlineData("""{ "Effect": "$value", "Transition": "$value" }""")]
    public void A_template_must_place_the_value_exactly_once(string fields)
    {
        var manifest = AcmePack.ManifestWith(m => m["bindings"]![0]!["command"]!["fields"] = JsonNode.Parse(fields));

        var result = Compile(manifest);

        result.Pack!.Bindings.Should().NotContain(b => b.Canonical == "light.effect");
        EffectIssues(result).Should().ContainSingle().Which.Message.Should().Contain("exactly once");
    }

    [Fact]
    public void A_state_attribute_the_cluster_lacks_fails_the_binding()
    {
        var manifest = AcmePack.ManifestWith(m => m["bindings"]![0]!["state"]!["attribute"] = "Nope");

        var result = Compile(manifest);

        result.Pack!.Bindings.Should().NotContain(b => b.Canonical == "light.effect");
        EffectIssues(result).Should().ContainSingle().Which.Message.Should().Contain("no attribute named Nope");
    }

    private static string WithSpeedScale(string canonical, string device) => AcmePack.ManifestWith(m =>
        m["bindings"]![1]!["scale"] = JsonNode.Parse($$"""{ "canonical": {{canonical}}, "device": {{device}} }"""));

    private static IEnumerable<VendorPackIssue> SpeedIssues(VendorPackCompileResult result) =>
        result.Issues.Where(i => i.Locator.Contains("(light.effectSpeed)"));

    [Fact]
    public void A_speed_binding_compiles_once_its_slot_resolves()
    {
        var result = Compile();

        result.Issues.Should().BeEmpty();
        var speed = result.Pack!.Bindings.Single(b => b.Canonical == "light.effectSpeed");
        speed.Scale.Should().Be(CompiledScale.TryCreate(0, 100, 1, 255));
        speed.CommandId.Should().Be(AcmePack.SetSpeed);
    }

    [Theory]
    [InlineData("[5, 5]", "[1, 255]")]
    [InlineData("[100, 0]", "[1, 255]")]
    [InlineData("[0, 100]", "[3, 3]")]
    public void A_degenerate_scale_fails_the_binding(string canonical, string device)
    {
        var result = Compile(WithSpeedScale(canonical, device));

        result.Pack!.Bindings.Should().NotContain(b => b.Canonical == "light.effectSpeed");
        SpeedIssues(result).Should().ContainSingle().Which.Message.Should().Contain("empty or reversed");
    }

    [Theory]
    [InlineData("[0, 256]")]
    [InlineData("[-1, 255]")]
    [InlineData("[0, 255.5]")]
    [InlineData("[256, 0]")]
    public void A_scale_reaching_past_the_value_field_fails_the_binding(string device)
    {
        var result = Compile(WithSpeedScale("[0, 100]", device));

        result.Pack!.Bindings.Should().NotContain(b => b.Canonical == "light.effectSpeed");
        SpeedIssues(result).Should().ContainSingle().Which.Message.Should().Contain("uint8");
    }

    [Theory]
    [InlineData("[0, 255.4]")]
    [InlineData("[255, 0]")]
    public void A_scale_the_value_field_holds_once_rounded_compiles(string device) =>
        SpeedIssues(Compile(WithSpeedScale("[0, 100]", device))).Should().BeEmpty();

    [Theory]
    [InlineData("[-1000, 1000]")]
    [InlineData("[0, 101]")]
    [InlineData("[-1, 100]")]
    public void A_scale_reaching_past_the_slot_range_fails_the_binding(string canonical)
    {
        var result = Compile(WithSpeedScale(canonical, "[1, 255]"));

        result.Pack!.Bindings.Should().NotContain(b => b.Canonical == "light.effectSpeed");
        SpeedIssues(result).Should().ContainSingle().Which.Message.Should().Contain("0 to 100");
    }

    [Fact]
    public void A_scale_inside_the_slot_range_compiles() =>
        SpeedIssues(Compile(WithSpeedScale("[10, 50]", "[1, 255]"))).Should().BeEmpty();

    [Fact]
    public void An_unexpected_failure_is_a_manifest_issue_and_no_pack()
    {
        var result = VendorPackCompiler.Compile(AcmePack.Url, "hash", AcmePack.Manifest, AcmePack.Files(),
            _ => throw new InvalidOperationException("resolver exploded"));

        result.Pack.Should().BeNull();
        result.Issues.Should().ContainSingle().Which.Should().Match<VendorPackIssue>(i =>
            i.Level == VendorPackIssueLevel.Manifest && i.Pack == "acme" && i.Message.Contains("resolver exploded"));
    }

    [Fact]
    public void Running_out_of_memory_is_not_swallowed_as_a_pack_issue()
    {
        var compile = () => VendorPackCompiler.Compile(AcmePack.Url, "hash", AcmePack.Manifest, AcmePack.Files(),
            _ => throw new OutOfMemoryException());

        compile.Should().Throw<OutOfMemoryException>();
    }

    [Fact]
    public void The_issue_lists_handed_out_are_read_only()
    {
        var bad = Compile(AcmePack.ManifestWith(m => m["bindings"]![0]!["canonical"] = "light.sparkle"));
        var none = Compile("{");

        foreach (var issues in new[] { bad.Issues, bad.Pack!.Issues, none.Issues })
        {
            var list = (IList<VendorPackIssue>)issues;
            list.Invoking(l => l.Add(issues[0])).Should().Throw<NotSupportedException>();
            list.Invoking(l => l[0] = issues[0]).Should().Throw<NotSupportedException>();
        }
    }

    [Fact]
    public void A_clear_resolves_to_the_command_it_names()
    {
        var pack = Compile(AcmePack.WithClear()).Pack!;

        var clear = pack.Bindings.Single(b => b.Canonical == "light.effect").Clear!;
        clear.CommandId.Should().Be(AcmePack.StopEffect);
        clear.CommandName.Should().Be("StopEffect");
        clear.Fields.Should().BeEmpty();
        clear.States.Should().BeEmpty();
    }

    [Fact]
    public void A_clear_naming_no_command_of_the_cluster_drops_that_field_alone()
    {
        var result = Compile(AcmePack.WithClear(JsonNode.Parse("""{"command":"Nope"}""")));

        result.Pack!.Bindings.Select(b => b.Canonical).Should().Equal("light.effectSpeed");
        result.Issues.Should().ContainSingle(i => i.Level == VendorPackIssueLevel.Binding
            && i.Message.Contains("no request command named Nope"));
    }

    [Fact]
    public void A_clear_may_not_place_a_value()
    {
        var result = Compile(AcmePack.WithClear(
            JsonNode.Parse("""{"command":"StartEffect","fields":{"Effect":"$value"}}""")));

        result.Issues.Should().ContainSingle(i => i.Level == VendorPackIssueLevel.Binding
            && i.Message.Contains("a clear carries no $value"));
    }

    [Fact]
    public void A_clear_must_place_every_mandatory_field_of_its_command()
    {
        var result = Compile(AcmePack.WithClear(JsonNode.Parse("""{"command":"StartEffect"}""")));

        result.Issues.Should().ContainSingle(i => i.Level == VendorPackIssueLevel.Binding
            && i.Message.Contains("mandatory and the clear leaves it out"));
    }

    [Fact]
    public void A_clear_belongs_to_a_field_chosen_from_a_list()
    {
        var result = Compile(AcmePack.ManifestWith(m =>
            m["bindings"]!.AsArray()[1]!["clear"] = JsonNode.Parse("""{"command":"StopEffect"}""")));

        result.Pack!.Bindings.Select(b => b.Canonical).Should().Equal("light.effect");
        result.Issues.Should().ContainSingle(i => i.Level == VendorPackIssueLevel.Binding
            && i.Message.Contains("nothing to clear"));
    }

    [Fact]
    public void A_clear_read_back_value_must_fit_the_state_attribute()
    {
        var result = Compile(AcmePack.WithClear(
            JsonNode.Parse("""{"command":"StopEffect","state":4294967296}""")));

        result.Issues.Should().ContainSingle(i => i.Level == VendorPackIssueLevel.Binding
            && i.Message.Contains("outside uint32's"));
    }

    [Fact]
    public void A_clear_read_back_value_needs_a_state_attribute_to_read_it_from()
    {
        var result = Compile(AcmePack.ManifestWith(m =>
        {
            var binding = m["bindings"]!.AsArray()[0]!.AsObject();
            binding.Remove("state");
            binding["clear"] = JsonNode.Parse("""{"command":"StopEffect","state":0}""");
        }));

        result.Issues.Should().ContainSingle(i => i.Level == VendorPackIssueLevel.Binding
            && i.Message.Contains("reads no state attribute"));
    }

    [Fact]
    public void A_toggle_binding_compiles_with_neither_a_table_nor_a_scale()
    {
        var pack = CompileMusic().Pack!;

        var mode = pack.Bindings.Single(b => b.Canonical == "light.musicMode");
        mode.Slot.Kind.Should().Be(CanonicalSlotKind.Toggle);
        mode.Table.Should().BeNull();
        mode.Scale.Should().BeNull();
        mode.CommandId.Should().Be(AcmePack.SetMusic);
        mode.StateAttributeId.Should().Be(AcmePack.MusicOn);
    }

    [Fact]
    public void Two_bindings_may_drive_the_same_command_with_different_canonical_fields()
    {
        var pack = CompileMusic().Pack!;

        pack.Bindings.Where(b => b.CommandId == AcmePack.SetMusic)
            .Select(b => b.Canonical).Should().Equal("light.musicMode", "light.musicEffect");
    }

    [Fact]
    public void A_toggle_binding_carrying_a_scale_is_refused()
    {
        var result = CompileMusic(m =>
            m["bindings"]!.AsArray()[2]!["scale"] = JsonNode.Parse("""{"canonical":[0,1],"device":[0,1]}"""));

        result.Pack!.Bindings.Should().NotContain(b => b.Canonical == "light.musicMode");
        result.Issues.Should().ContainSingle(i => i.Level == VendorPackIssueLevel.Binding
            && i.Message.Contains("neither a table nor a scale"));
    }

    [Fact]
    public void A_toggle_binding_must_fill_a_boolean_field()
    {
        var result = CompileMusic(m =>
            m["bindings"]!.AsArray()[2]!["command"]!["fields"] = JsonNode.Parse("""{"EffectId":"$value"}"""));

        result.Issues.Should().ContainSingle(i => i.Level == VendorPackIssueLevel.Binding
            && i.Message.Contains("fills a boolean field"));
    }

    [Fact]
    public void A_toggle_binding_must_read_a_boolean_attribute()
    {
        var result = CompileMusic(m => m["bindings"]!.AsArray()[2]!["state"]!["attribute"] = "ActiveEffect");

        result.Issues.Should().ContainSingle(i => i.Level == VendorPackIssueLevel.Binding
            && i.Message.Contains("on/off state attribute must be a boolean"));
    }

    [Fact]
    public void A_list_binding_may_not_read_a_boolean_attribute()
    {
        var result = CompileMusic(m => m["bindings"]!.AsArray()[3]!["state"]!["attribute"] = "MusicOn");

        result.Issues.Should().ContainSingle(i => i.Level == VendorPackIssueLevel.Binding
            && i.Message.Contains("a state attribute must be an integer"));
    }

    [Fact]
    public void A_list_binding_may_not_fill_a_boolean_field()
    {
        var result = CompileMusic(m =>
            m["bindings"]!.AsArray()[3]!["command"]!["fields"] = JsonNode.Parse("""{"On":"$value"}"""));

        result.Issues.Should().ContainSingle(i => i.Level == VendorPackIssueLevel.Binding
            && i.Message.Contains("$value can only fill an integer field"));
    }
}
