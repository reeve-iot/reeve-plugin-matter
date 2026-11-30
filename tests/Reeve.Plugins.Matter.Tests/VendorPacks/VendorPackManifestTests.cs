using System.Diagnostics;
using System.Text.Json.Nodes;
using AwesomeAssertions;
using Reeve.Plugins.Matter.VendorPacks;
using Xunit;

namespace Reeve.Plugins.Matter.Tests.VendorPacks;

public sealed class VendorPackManifestTests
{
    private readonly List<VendorPackIssue> _issues = [];

    [Fact]
    public void The_acme_manifest_reads_in_full()
    {
        var manifest = VendorPackManifestReader.Read("acme", AcmePack.Manifest, _issues)!;

        manifest.Name.Should().Be("acme");
        manifest.VendorId.Should().Be(AcmePack.VendorId);
        manifest.Zap.Should().Equal("acme-info.xml", "acme-effects.xml");
        manifest.Profiles!.Selector.Should().Be(new VendorPackSelector("AcmeInfo", "ModelCode"));
        var strip = manifest.Profiles.Entries["7"];
        strip.Tables["effects"].Select(e => e.Key).Should().Equal("rainbow", "fire", "twinkle");
        strip.Tables["effects"].Single(e => e.Key == "twinkle").Value.Should().Equal(30, 31);
        manifest.Bindings.Should().HaveCount(2);
        manifest.Bindings[0].Command.Fields["Effect"].GetString().Should().Be("$value");
        manifest.Bindings[1].Scale.Should().Be(new VendorPackScale(0, 100, 1, 255));
        _issues.Should().BeEmpty();
    }

    [Fact]
    public void Invalid_json_is_one_manifest_issue()
    {
        VendorPackManifestReader.Read("acme", "{ not json", _issues).Should().BeNull();

        _issues.Should().ContainSingle(i => i.Level == VendorPackIssueLevel.Manifest);
    }

    [Theory]
    [InlineData("""{ "packFormat": 1, "name": "mini", "name": "maxi", "version": "1", "vendorId": 65521, "zap": ["a.xml"], "bindings": [] }""", "name", "manifest")]
    [InlineData("""{ "packFormat": 1, "name": "mini", "n\u0061me": "maxi", "version": "1", "vendorId": 65521, "zap": ["a.xml"], "bindings": [] }""", "name", "manifest")]
    [InlineData("""
        { "packFormat": 1, "name": "mini", "version": "1", "vendorId": 65521, "zap": ["a.xml"],
          "bindings": [ { "canonical": "light.effect", "cluster": "C",
            "command": { "name": "Go", "fields": { "Effect": 1, "Effect": 2 } } } ] }
        """, "Effect", "bindings[0].command.fields")]
    public void A_duplicate_key_at_any_depth_rejects_the_pack_with_its_location(string json, string key, string where)
    {
        VendorPackManifestReader.Read("acme", json, _issues).Should().BeNull();

        _issues.Should().ContainSingle().Which.Message.Should().Be($"{where}: duplicate key '{key}'");
    }

    [Theory]
    [InlineData("""{ "packFormat": 1, "name": "mini\ud800", "version": "1", "vendorId": 65521, "zap": ["a.xml"], "bindings": [] }""", "name")]
    [InlineData("""{ "packFormat": 1, "name": "mini", "version": "1", "vendorId": 65521, "zap": ["a.xml"], "bindings": [], "\udc00": 1 }""", "manifest")]
    [InlineData("""
        { "packFormat": 1, "name": "mini", "version": "1", "vendorId": 65521, "zap": ["a.xml"],
          "bindings": [ { "canonical": "light.effect", "cluster": "C",
            "command": { "name": "Go", "fields": { "E\ud800": 1 } } } ] }
        """, "bindings[0].command.fields")]
    [InlineData("""
        { "packFormat": 1, "name": "mini", "version": "1", "vendorId": 65521, "zap": ["a.xml"],
          "bindings": [ { "canonical": "light.effect", "cluster": "C",
            "command": { "name": "Go", "fields": { "Effect": "\ud800" } } } ] }
        """, "bindings[0].command.fields.Effect")]
    public void A_lone_surrogate_in_a_value_or_key_rejects_the_pack_with_its_location(string json, string where)
    {
        VendorPackManifestReader.Read("acme", json, _issues).Should().BeNull();

        _issues.Should().ContainSingle().Which.Message.Should().Be($"{where}: invalid UTF-16 text");
    }

    [Fact]
    public void A_lone_surrogate_in_the_text_itself_rejects_the_pack()
    {
        var json = """{ "packFormat": 1, "name": "mini", "version": "1", "vendorId": 65521, "zap": ["a.xml"], "bindings": [] }"""
            .Replace("mini", "mini\ud800", StringComparison.Ordinal);

        VendorPackManifestReader.Read("acme", json, _issues).Should().BeNull();

        _issues.Should().ContainSingle().Which.Message.Should().Be("manifest: invalid UTF-16 text");
    }

    public static TheoryData<string, string> HostileManifests() => new()
    {
        { "{ \"packFormat\": 1, \"deep\": " + new string('[', 80) + new string(']', 80) + " }", "depth" },
        { AcmePack.ManifestWith(m => m["vendorId"] = System.Text.Json.Nodes.JsonNode.Parse(new string('9', 100_000))), "vendorId" },
        { AcmePack.ManifestWith(m => m["name"] = new string('a', 1_000_000)), "name" },
        { AcmePack.Manifest.Replace("[0, 100]", "[0, " + new string('9', 100_000) + "]", StringComparison.Ordinal), "bindings[1].scale.canonical[1]" },
    };

    [Theory]
    [MemberData(nameof(HostileManifests))]
    public void Hostile_but_well_formed_input_is_one_issue_never_an_exception(string json, string mentioned)
    {
        VendorPackManifestReader.Read("acme", json, _issues).Should().BeNull();

        _issues.Should().ContainSingle().Which.Message.Should().Contain(mentioned);
    }

    [Fact]
    public void An_unknown_pack_format_rejects_the_pack()
    {
        var json = AcmePack.ManifestWith(m => m["packFormat"] = 2);

        VendorPackManifestReader.Read("acme", json, _issues).Should().BeNull();
        _issues.Single().Message.Should().Contain("packFormat");
    }

    private const string Minimal =
        """{ "packFormat": 1, "name": "mini", "version": "1", "vendorId": 65521, "zap": ["a.xml"], "bindings": [] }""";

    private static string WithProfile(string profile) => Minimal.Replace(
        "\"bindings\": []",
        "\"bindings\": [], \"profiles\": { \"selector\": { \"cluster\": \"C\", \"attribute\": \"A\" }, \"entries\": { \"1\": " + profile + " } }",
        StringComparison.Ordinal);

    private static string Zeros(int count) => "[" + string.Join(",", Enumerable.Repeat("0", count)) + "]";

    public static TheoryData<string, string> AmplifyingManifests() => new()
    {
        {
            Minimal.Replace("\"bindings\": []", "\"bindings\": [], \"" + new string('k', 100_000) + "\": " + Zeros(100_000), StringComparison.Ordinal),
            "manifest: unknown key 'kkkk"
        },
        {
            WithProfile("{ \"name\": \"p\", \"tables\": { \"effects\": { \"" + new string('a', 100_000) + "\": " + Zeros(100_000) + " } } }"),
            "profiles.entries.1.tables.effects: invalid key 'aaaa"
        },
    };

    [Theory]
    [MemberData(nameof(AmplifyingManifests))]
    public void A_long_key_over_a_long_array_is_read_in_linear_time(string json, string expected)
    {
        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        var clock = Stopwatch.StartNew();
        var manifest = VendorPackManifestReader.Read("acme", json, _issues);
        clock.Stop();
        var allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;

        manifest.Should().BeNull();
        _issues.Should().ContainSingle().Which.Message.Should().StartWith(expected);
        allocated.Should().BeLessThan(512L * 1024 * 1024);
        clock.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(30));
    }

    [Fact]
    public void A_ten_megabyte_value_is_echoed_cut_to_64_code_points()
    {
        var json = Minimal.Replace("\"mini\"", "\"" + new string('a', 10_000_000) + "\"", StringComparison.Ordinal);

        VendorPackManifestReader.Read("acme", json, _issues).Should().BeNull();

        _issues.Should().ContainSingle().Which.Message.Should().Be($"name: '{new string('a', 64)}…' is not allowed here");
    }

    [Fact]
    public void A_ten_megabyte_key_is_cut_in_the_location_and_in_the_message()
    {
        var key = new string('k', 10_000_000);
        var json = Minimal.Replace("\"bindings\": []", $$"""
            "bindings": [], "{{key}}": { "{{key}}": 1, "{{key}}": 2 }
            """, StringComparison.Ordinal);

        VendorPackManifestReader.Read("acme", json, _issues).Should().BeNull();

        var shown = new string('k', 64) + "…";
        _issues.Should().ContainSingle().Which.Message.Should().Be($"{shown}: duplicate key '{shown}'");
    }

    [Fact]
    public void An_echoed_value_cannot_break_a_line_or_hide_behind_control_characters()
    {
        var json = Minimal.Replace("\"mini\"", """ "mi\nni\r\t\u0007\u2028\u202e\\" """.Trim(), StringComparison.Ordinal);

        VendorPackManifestReader.Read("acme", json, _issues).Should().BeNull();

        _issues.Should().ContainSingle().Which.Message.Should().Be(@"name: 'mi\nni\r\t\u0007\u2028\u202E\\' is not allowed here");
    }

    [Fact]
    public void A_faults_two_halves_carry_exactly_one_escape_between_them()
    {
        var json = Minimal.Replace("\"bindings\": []",
            @"""bindings"": [], ""we\\ird"": { ""d\\up"": 1, ""d\\up"": 2 }", StringComparison.Ordinal);

        VendorPackManifestReader.Read("acme", json, _issues, out var fault).Should().BeNull();

        _issues.Should().ContainSingle().Which.Message.Should().Be(@"we\\ird: duplicate key 'd\\up'");
        fault.Should().Be(@"we\ird: duplicate key 'd\up'");
    }

    [Fact]
    public void An_echoed_single_quote_cannot_close_the_message_quote()
    {
        var json = Minimal.Replace("\"mini\"", "\"mi'ni\"", StringComparison.Ordinal);

        VendorPackManifestReader.Read("acme", json, _issues).Should().BeNull();

        _issues.Should().ContainSingle().Which.Message.Should().Be(@"name: 'mi\'ni' is not allowed here");
    }

    [Fact]
    public void A_leading_combining_mark_is_escaped_so_it_cannot_ride_on_the_quote()
    {
        var json = Minimal.Replace("\"mini\"", "\"\\u0301mini\"", StringComparison.Ordinal);

        VendorPackManifestReader.Read("acme", json, _issues).Should().BeNull();

        _issues.Should().ContainSingle().Which.Message.Should().Be(@"name: '\u0301mini' is not allowed here");
    }

    [Fact]
    public void Truncation_never_splits_a_surrogate_pair()
    {
        var json = Minimal.Replace("\"mini\"", "\"" + string.Concat(Enumerable.Repeat("😀", 100)) + "\"", StringComparison.Ordinal);

        VendorPackManifestReader.Read("acme", json, _issues).Should().BeNull();

        _issues.Should().ContainSingle().Which.Message.Should()
            .Be($"name: '{string.Concat(Enumerable.Repeat("😀", 64))}…' is not allowed here");
    }

    [Fact]
    public void A_key_over_the_token_length_is_refused()
    {
        var json = WithProfile("{ \"name\": \"p\", \"labels\": { \"" + new string('a', 65) + "\": \"x\" } }");

        VendorPackManifestReader.Read("acme", json, _issues).Should().BeNull();

        _issues.Should().ContainSingle().Which.Message.Should().StartWith("profiles.entries.1.labels: invalid key");
        VendorPackManifestReader.Read("acme", json.Replace(new string('a', 65), new string('a', 64), StringComparison.Ordinal), [])
            .Should().NotBeNull();
    }

    [Theory]
    [InlineData("2")]
    [InlineData("0")]
    [InlineData("\"1\"")]
    [InlineData("1.5")]
    [InlineData("1.00000000000000000001")]
    [InlineData("1.0000000000000000000000000000001")]
    [InlineData("0.99999999999999999999999999999")]
    public void Any_pack_format_but_1_is_refused_by_name(string literal)
    {
        var json = Minimal.Replace("\"packFormat\": 1", $"\"packFormat\": {literal}", StringComparison.Ordinal);

        VendorPackManifestReader.Read("acme", json, _issues).Should().BeNull();

        _issues.Should().ContainSingle().Which.Message.Should().Be("packFormat: expected packFormat 1");
    }

    [Theory]
    [InlineData("1.0")]
    [InlineData("1e0")]
    [InlineData("0.1e1")]
    public void An_integral_pack_format_1_is_accepted(string literal) =>
        VendorPackManifestReader.Read("acme", Minimal.Replace("\"packFormat\": 1", $"\"packFormat\": {literal}", StringComparison.Ordinal), _issues)
            .Should().NotBeNull();

    private static string Table(int entries, int valuesPerEntry) => WithProfile(
        "{ \"name\": \"p\", \"tables\": { \"effects\": { "
        + string.Join(", ", Enumerable.Range(0, entries).Select(i => $"\"e{i}\": {Zeros(valuesPerEntry)}"))
        + " } } }");

    [Fact]
    public void A_table_past_its_entry_cap_is_refused_and_one_at_the_cap_reads()
    {
        VendorPackManifestReader.Read("acme", Table(VendorPackManifestReader.MaxTableEntries + 1, 1), _issues)
            .Should().BeNull();

        _issues.Should().ContainSingle().Which.Message.Should().Be(
            $"profiles.entries.1.tables.effects: expected at most {VendorPackManifestReader.MaxTableEntries} entries");
        VendorPackManifestReader.Read("acme", Table(VendorPackManifestReader.MaxTableEntries, 1), [])
            .Should().NotBeNull();
    }

    [Fact]
    public void A_table_row_past_its_value_cap_is_refused_and_one_at_the_cap_reads()
    {
        VendorPackManifestReader.Read("acme", Table(1, VendorPackManifestReader.MaxTableRowValues + 1), _issues)
            .Should().BeNull();

        _issues.Should().ContainSingle().Which.Message.Should().Be(
            $"profiles.entries.1.tables.effects.e0: expected 1..{VendorPackManifestReader.MaxTableRowValues} items");
        VendorPackManifestReader.Read("acme", Table(1, VendorPackManifestReader.MaxTableRowValues), [])
            .Should().NotBeNull();
    }

    [Fact]
    public void A_table_of_the_longest_tokens_it_may_list_bounds_the_descriptor()
    {
        var widest = WithProfile("{ \"name\": \"p\", \"tables\": { \"effects\": { "
            + string.Join(", ", Enumerable.Range(0, VendorPackManifestReader.MaxTableEntries)
                .Select(i => $"\"{new string('a', 61)}{i:D3}\": 0"))
            + " } } }");

        var manifest = VendorPackManifestReader.Read("acme", widest, _issues)!;

        _issues.Should().BeEmpty();
        var table = new CompiledTable(manifest.Profiles!.Entries["1"].Tables["effects"]);
        string.Join(',', table.Tokens).Length.Should().BeLessThan(10_000);
    }

    [Fact]
    public void A_leading_byte_order_mark_is_ignored()
    {
        VendorPackManifestReader.Read("acme", "\uFEFF" + Minimal, _issues).Should().NotBeNull();

        _issues.Should().BeEmpty();
    }

    [Fact]
    public void A_binding_may_declare_a_clear_command()
    {
        var manifest = VendorPackManifestReader.Read("acme", AcmePack.WithClear(), _issues);

        _issues.Should().BeEmpty();
        var clear = manifest!.Bindings[0].Clear!;
        clear.Command.Should().Be("StopEffect");
        clear.Fields.Should().BeEmpty();
        clear.States.Should().BeEmpty();
    }

    [Fact]
    public void A_clear_carries_constants_and_the_device_values_that_read_back_as_cleared()
    {
        var manifest = VendorPackManifestReader.Read("acme", AcmePack.WithClear(
            JsonNode.Parse("""{"command":"StartEffect","fields":{"Effect":0},"state":[0,65535]}""")), _issues);

        _issues.Should().BeEmpty();
        var clear = manifest!.Bindings[0].Clear!;
        clear.Fields.Keys.Should().Equal("Effect");
        clear.States.Should().Equal(0, 65535);
    }

    [Fact]
    public void A_table_row_named_none_is_rejected_because_a_clear_owns_that_token()
    {
        var json = AcmePack.ManifestWith(m =>
            m["profiles"]!["entries"]!["7"]!["tables"]!["effects"]!["none"] = 9);

        VendorPackManifestReader.Read("acme", json, _issues).Should().BeNull();

        _issues.Should().ContainSingle(i =>
            i.Level == VendorPackIssueLevel.Manifest && i.Message.Contains("reserved"));
    }
}
