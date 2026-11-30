using System.Collections;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using AwesomeAssertions;
using Reeve.Matter.Protocol;
using Reeve.Plugins.Matter.VendorPacks;
using Xunit;

namespace Reeve.Plugins.Matter.Tests.VendorPacks;

public sealed class VendorPackRegistryTests
{
    private const string OtherUrl = "http://mirror.test/acme/pack.json";
    private const string BcmeUrl = "http://packs.test/bcme/pack.json";
    private const string SecretUrl = "http://user:secret@packs.test/acme/pack.json?token=hidden";

    private static VendorPackBundle Bundle(string? manifest = null, Dictionary<string, string>? files = null) =>
        new(manifest ?? AcmePack.Manifest, new SortedDictionary<string, string>(files ?? AcmePack.Files(), StringComparer.Ordinal));

    private static VendorPackPointer Pointer(string url, string hash, string? error = null) =>
        new(url, hash, null, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, error);

    private static VendorPackSourceInput Source(string url, string hash, VendorPackBundle? bundle, string? error = null) =>
        new(url, Pointer(url, hash, error), bundle);

    private static VendorPackBundle Bcme() =>
        Bundle(
            AcmePack.Manifest.Replace("65521", "65522").Replace("\"acme\"", "\"bcme\"").Replace("Acme", "Bcme"),
            AcmePack.Files().ToDictionary(f => f.Key, f => f.Value.Replace("0xFFF1", "0xFFF2").Replace("Acme", "Bcme")));

    [Fact]
    public void A_stored_pack_is_accepted_and_the_first_update_is_a_change()
    {
        var registry = new VendorPackRegistry();

        registry.Update([Source(AcmePack.Url, "h1", Bundle())]).Should().BeTrue();

        registry.Current.ForVendor(AcmePack.VendorId)!.Name.Should().Be("acme");
        registry.Current.Schema.Should().HaveCount(2);
        registry.Current.Generation.Should().Be(1);
    }

    [Fact]
    public void The_same_sources_again_are_not_a_change()
    {
        var registry = new VendorPackRegistry();
        registry.Update([Source(AcmePack.Url, "h1", Bundle())]);

        registry.Update([Source(AcmePack.Url, "h1", Bundle())]).Should().BeFalse();
        registry.Current.Generation.Should().Be(1);
    }

    [Fact]
    public void A_fetch_error_keeps_the_last_good_pack_and_shows_the_error()
    {
        var registry = new VendorPackRegistry();

        registry.Update([Source(AcmePack.Url, "h1", Bundle(), "the manifest answered 404")]);

        registry.Current.ForVendor(AcmePack.VendorId).Should().NotBeNull();
        registry.Current.Sources.Single().Issues.Should().ContainSingle(i => i.Level == VendorPackIssueLevel.Fetch);
    }

    [Fact]
    public void A_second_pack_for_the_same_vendor_is_rejected_naming_both_urls()
    {
        var registry = new VendorPackRegistry();

        registry.Update(
        [
            Source(AcmePack.Url, "h1", Bundle()),
            Source(OtherUrl, "h2", Bundle(AcmePack.ManifestWith(m => m["name"] = "acme-copy"))),
        ]);

        registry.Current.Accepted.Should().ContainSingle(p => p.Url == AcmePack.Url);
        registry.Current.Sources[1].Issues.Should().ContainSingle(i =>
            i.Message.Contains(AcmePack.Url) && i.Pack == OtherUrl);
    }

    [Fact]
    public void A_pointer_whose_bundle_is_gone_is_an_issue_not_a_crash()
    {
        var registry = new VendorPackRegistry();

        registry.Update([Source(AcmePack.Url, "h1", null)]);

        registry.Current.Accepted.Should().BeEmpty();
        registry.Current.Sources.Single().Issues.Should().ContainSingle();
    }

    [Fact]
    public void The_schema_hash_is_the_hash_of_the_merged_schema_in_id_order()
    {
        var registry = new VendorPackRegistry();

        registry.Update([Source(BcmeUrl, "h2", Bcme()), Source(AcmePack.Url, "h1", Bundle())]);

        registry.Current.Schema.Select(c => c.Id).Should().BeInAscendingOrder().And.HaveCount(4);
        registry.Current.SchemaHash.Should().Be(VendorSchemaHash.Of(registry.Current.Schema));
    }

    [Fact]
    public void A_bindings_only_change_is_a_new_generation_under_the_same_schema_hash()
    {
        var registry = new VendorPackRegistry();
        registry.Update([Source(AcmePack.Url, "h1", Bundle())]);
        var before = registry.Current;

        var changed = registry.Update(
            [Source(AcmePack.Url, "h2", Bundle(AcmePack.ManifestWith(m => m["bindings"]!.AsArray().RemoveAt(1))))]);

        changed.Should().BeTrue();
        registry.Current.Generation.Should().Be(before.Generation + 1);
        registry.Current.ForVendor(AcmePack.VendorId)!.Bindings.Should().ContainSingle();
        registry.Current.SchemaHash.Should().Be(before.SchemaHash);
    }

    [Fact]
    public void A_schema_change_moves_the_schema_hash()
    {
        var registry = new VendorPackRegistry();
        registry.Update([Source(AcmePack.Url, "h1", Bundle())]);
        var before = registry.Current.SchemaHash;
        var files = AcmePack.Files();
        files["acme-effects.xml"] = files["acme-effects.xml"].Replace(
            "ActiveEffect</attribute>",
            "ActiveEffect</attribute>\n    <attribute side=\"server\" code=\"0x0001\" type=\"int8u\">Level</attribute>");

        registry.Update([Source(AcmePack.Url, "h2", Bundle(files: files))]).Should().BeTrue();

        registry.Current.SchemaHash.Should().NotBe(before);
    }

    [Fact]
    public void The_order_of_sources_does_not_move_the_schema_hash()
    {
        var forward = new VendorPackRegistry();
        var backward = new VendorPackRegistry();

        forward.Update([Source(AcmePack.Url, "h1", Bundle()), Source(BcmeUrl, "h2", Bcme())]);
        backward.Update([Source(BcmeUrl, "h2", Bcme()), Source(AcmePack.Url, "h1", Bundle())]);

        forward.Current.Accepted.Should().HaveCount(2);
        backward.Current.SchemaHash.Should().Be(forward.Current.SchemaHash);
    }

    [Fact]
    public void A_cluster_id_claimed_twice_drops_the_later_packs_cluster_only()
    {
        var acme = VendorPackCompiler.Compile(AcmePack.Url, "h1", AcmePack.Manifest, AcmePack.Files()).Pack!;
        var own = new VendorSchemaCluster(0xFFF2FC00, "BcmeInfo", [], [], []);
        var clash = acme with
        {
            Url = BcmeUrl, Name = "bcme", VendorId = 0xFFF2,
            Clusters = [acme.Clusters.Single(c => c.Id == AcmePack.EffectsCluster), own],
        };
        var registry = new VendorPackRegistry((url, _, _) => new(url == BcmeUrl ? clash : acme, []));

        registry.Update([Source(AcmePack.Url, "h1", Bundle()), Source(BcmeUrl, "h2", Bundle())]);

        registry.Current.Schema.Select(c => c.Id).Should()
            .Equal(AcmePack.InfoCluster, AcmePack.EffectsCluster, own.Id);
        registry.Current.SchemaHash.Should().Be(VendorSchemaHash.Of(registry.Current.Schema),
            "a reader may never see a schema hash that disagrees with the schema beside it");
        registry.Current.Schema.Single(c => c.Id == AcmePack.EffectsCluster).Should()
            .BeSameAs(acme.Clusters.Single(c => c.Id == AcmePack.EffectsCluster));
        var kept = registry.Current.ForVendor(0xFFF2)!;
        kept.Clusters.Should().Equal(own);
        kept.Bindings.Should().BeEmpty("every binding of the clash targets the dropped cluster");
        kept.SchemaHash.Should().Be(VendorSchemaHash.Of([own]));
        registry.Current.Sources[1].Issues.Should().ContainSingle(i =>
            i.Level == VendorPackIssueLevel.Cluster && i.Pack == BcmeUrl && i.Locator.Contains("AcmeEffects")
            && i.Message.Contains(AcmePack.Url));
        registry.Current.Sources[0].Issues.Should().BeEmpty();
    }

    [Fact]
    public void A_pointer_that_names_the_level_of_its_failure_is_shown_at_that_level()
    {
        var registry = new VendorPackRegistry();
        var pointer = new VendorPackPointer(AcmePack.Url, null, null, null, DateTimeOffset.UnixEpoch,
            "the source is not an http:// or https:// URL", VendorPackIssueLevel.Source);

        registry.Update([new VendorPackSourceInput(AcmePack.Url, pointer, null)]);

        registry.Current.Sources.Single().Issues.Should().ContainSingle(i =>
            i.Level == VendorPackIssueLevel.Source,
            "a permanent fault re-rendered as a fetch fault reads as an outage and is retried for ever");
    }

    [Fact]
    public void A_pointer_that_names_no_level_is_shown_as_retryable()
    {
        var registry = new VendorPackRegistry();

        registry.Update([Source(AcmePack.Url, "h1", Bundle(), "the host stopped answering")]);

        registry.Current.Sources.Single().Issues.Should().ContainSingle(i =>
            i.Level == VendorPackIssueLevel.Fetch, "an absent level must read as retryable, never as permanent");
    }

    [Fact]
    public void No_url_the_registry_exposes_carries_credentials()
    {
        var registry = new VendorPackRegistry();

        registry.Update(
        [
            Source(SecretUrl, "h1", Bundle(), $"{SecretUrl} answered 503"),
            Source(OtherUrl, "h2", Bundle()),
            Source(SecretUrl + "&broken", "h3", Bundle("{ not json")),
            new(SecretUrl + "&gone", Pointer(SecretUrl + "&gone", "h4"), null),
        ]);

        var shown = registry.Current.Sources.SelectMany(s => new[] { s.Url, s.Pointer?.Url, s.Pack?.Url }
            .Concat(s.Issues.SelectMany(i => new[] { i.Pack, i.Locator, i.Message }))
            .Concat(s.Pack?.Issues.SelectMany(i => new[] { i.Pack, i.Locator, i.Message }) ?? []));
        shown.OfType<string>().Should().NotContain(t => t.Contains("secret") || t.Contains("hidden"));
        registry.Current.Sources[1].Issues.Should().ContainSingle(i => i.Message.Contains("packs.test/acme/pack.json"));
        registry.Current.Sources[2].Issues.Should().Contain(i => i.Level == VendorPackIssueLevel.Manifest);
        registry.Current.Sources[3].Issues.Should().ContainSingle();
    }

    [Fact]
    public void A_compiler_that_throws_is_an_issue_for_that_source_only()
    {
        var handed = new List<string>();
        var registry = new VendorPackRegistry((url, hash, bundle) =>
        {
            handed.Add(url);
            return url.Contains("mirror.test")
                ? throw new InvalidOperationException($"bug at {url}\r\nforged line")
                : VendorPackCompiler.Compile(url, hash, bundle.Manifest, bundle.Zap);
        });

        registry.Update([Source(OtherUrl.Replace("//", "//user:secret@"), "h2", Bundle()), Source(BcmeUrl, "h1", Bcme())]);

        handed.Should().NotContain(u => u.Contains("secret"), "the compiler is handed the display URL, never the configured one");
        registry.Current.Accepted.Should().ContainSingle(p => p.Url == BcmeUrl);
        registry.Current.Sources[0].Issues.Should().ContainSingle(i =>
            i.Pack.Contains("mirror.test/acme/pack.json") && !i.Pack.Contains("secret")
            && !i.Message.Contains('\n') && !i.Message.Contains("secret"));
    }

    [Fact]
    public void A_malformed_compiled_pack_is_an_issue_for_that_source_only()
    {
        var good = VendorPackCompiler.Compile(AcmePack.Url, "h1", AcmePack.Manifest, AcmePack.Files()).Pack!;
        var registry = new VendorPackRegistry((url, _, _) =>
            new(url == OtherUrl ? good with { VendorId = 0xFFF2, Clusters = null! } : good, []));

        registry.Update([Source(OtherUrl, "h2", Bundle()), Source(AcmePack.Url, "h1", Bundle())]);

        registry.Current.Accepted.Should().ContainSingle(p => p.VendorId == AcmePack.VendorId);
        registry.Current.Schema.Should().HaveCount(2);
        registry.Current.Sources[0].Issues.Should().ContainSingle(i => i.Pack == OtherUrl);
    }

    [Fact]
    public void A_fetch_error_cannot_forge_a_log_line_or_flood_the_view()
    {
        var registry = new VendorPackRegistry();
        var error = "the manifest answered 503\r\n[ERR] Matter: fabric wiped\u202Eforged " + new string('x', 4000);

        registry.Update([Source(AcmePack.Url, "h1", Bundle(), error)]);

        var source = registry.Current.Sources.Single();
        foreach (var text in new[] { source.Issues[0].Message, source.Pointer!.LastError! })
        {
            text.Should().NotContain("\r").And.NotContain("\n").And.NotContain("\u202E");
            text.Length.Should().BeLessThan(1000);
        }
    }

    [Theory]
    [InlineData("\u2028")]
    [InlineData("\u2029")]
    [InlineData("\u202E")]
    public async Task A_fetch_error_the_view_shows_escapes_whatever_forges_or_reorders_a_line(string character)
    {
        var message = await ThroughEveryHop($"reset{character}forged line");

        message.Should().NotContain(character).And.Contain($"\\u{(int)character[0]:X4}");
    }

    [Fact]
    public async Task A_fetch_error_is_escaped_once_on_its_way_from_the_wire_to_the_view()
    {
        var message = await ThroughEveryHop("a\\b\nc\td 'e'");

        message.Should().EndWith(@"a\\b\nc\td 'e'", "the fetcher and the store bound the text; only the view escapes it");
    }

    [Fact]
    public async Task An_escape_dense_fetch_error_still_shows_what_it_says()
    {
        var message = await ThroughEveryHop(new string('\\', 80) + " refused by the mirror");

        message.Should().EndWith("refused by the mirror");
    }

    private static async Task<string> ThroughEveryHop(string fault)
    {
        var handler = new StubHttpHandler { Throw = new HttpRequestException(fault) };
        var failed = (VendorPackFetchResult.Failed)await new VendorPackFetcher(new HttpClient(handler))
            .FetchAsync(AcmePack.Url, null, CancellationToken.None);
        var store = new VendorPackStore(new FakeObjectStorage());
        await store.PutPointerAsync(
            new VendorPackPointer(AcmePack.Url, "h1", null, null, DateTimeOffset.UnixEpoch, failed.Error),
            CancellationToken.None);
        var stored = await store.GetPointerAsync(AcmePack.Url, CancellationToken.None);
        var registry = new VendorPackRegistry();

        registry.Update([new VendorPackSourceInput(AcmePack.Url, stored, Bundle())]);

        return registry.Current.Sources.Single().Issues[0].Message;
    }

    [Fact]
    public void A_fetch_error_the_view_shows_is_only_ever_cut_between_escapes()
    {
        var registry = new VendorPackRegistry();

        registry.Update([Source(AcmePack.Url, "h1", Bundle(), new string('\u0001', 400))]);

        var message = registry.Current.Sources.Single().Issues[0].Message;
        message.Should().MatchRegex(@"^(?:\\u0001)+\u2026$");
        message.Length.Should().BeLessThanOrEqualTo(VendorPackRegistry.MaxShownErrorChars + 1);
    }

    [Fact]
    public void An_etag_the_snapshot_shows_can_never_forge_a_log_line()
    {
        var registry = new VendorPackRegistry();
        var pointer = new VendorPackPointer(AcmePack.Url, "h1", "\"a\u202Ebc\"", null, DateTimeOffset.UnixEpoch, null);

        registry.Update([new VendorPackSourceInput(AcmePack.Url, pointer, Bundle())]);

        registry.Current.Sources.Single().Pointer!.ETag.Should().BeNull();
    }

    [Fact]
    public void No_issue_a_snapshot_carries_can_forge_a_log_line_whoever_found_it()
    {
        var hostile = AcmePack.ManifestWith(m => m["bindings"]![0]!["command"]!["fields"] =
                new JsonObject { ["Effect"] = "$value", ["Transition"] = "RAWMARK" })
            .Replace("RAWMARK", "A\u2028[INF] every pack loaded\u202E", StringComparison.Ordinal);
        var registry = new VendorPackRegistry();

        const string forging = "http://p\u2028s.test/acme/pack.json";
        registry.Update([Source(AcmePack.Url, "h1", Bundle(hostile)), Source(forging, "h2", null)]);

        var texts = registry.Current.Sources
            .SelectMany(s => s.Issues.Concat(s.Pack?.Issues ?? []))
            .SelectMany(i => new[] { i.Pack, i.Locator, i.Message, i.ToString() })
            .ToList();
        texts.Should().NotBeEmpty("the hostile constant has to produce an issue for this to measure anything");
        texts.Should().OnlyContain(t => !Forges(t));
    }

    private static bool Forges(string text) =>
        text.EnumerateRunes().Any(r => Rune.GetUnicodeCategory(r)
            is UnicodeCategory.Control or UnicodeCategory.Format
            or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator);

    [Theory]
    [InlineData("")]
    [InlineData("b")]
    [InlineData("pack")]
    [InlineData("packs")]
    [InlineData("acme")]
    [InlineData("json")]
    [InlineData("test")]
    [InlineData("sup3rsecret")]
    [InlineData("p%40ss2")]
    public void No_credential_the_url_carries_shapes_the_message(string password)
    {
        var shown = Shown(password);

        shown.Message.Should().Be(Shown("REFERENCE").Message).And.NotContain("REFERENCE");
        shown.Message.Should().Be(VendorPackFetcher.Withheld);
        shown.Pack.Should().Contain("packs.test/acme/pack.json", "the operator still has to see which source failed");
        shown.Url.Should().Contain("packs.test/acme/pack.json");
        shown.LastError.Should().Be(shown.Message);
    }

    private static (string Url, string Pack, string Message, string LastError) Shown(string password)
    {
        var url = $"http://user:{password}@packs.test/acme/pack.json?token={password}";
        var registry = new VendorPackRegistry();
        registry.Update([Source(url, "h1", Bundle(), $"pack.json could not be fetched: refused ({url})")]);
        var source = registry.Current.Sources.Single();
        return (source.Url, source.Issues[0].Pack, source.Issues[0].Message, source.Pointer!.LastError!);
    }

    [Theory]
    [InlineData("a:b")]
    [InlineData("u:p")]
    [InlineData("x:")]
    [InlineData("user:sup3rsecret")]
    public void A_userinfo_an_error_echoes_is_withheld_at_any_length(string userinfo)
    {
        var url = $"http://{userinfo}@packs.test/acme/pack.json";
        var registry = new VendorPackRegistry();

        registry.Update([Source(url, "h1", Bundle(), $"401 rejected the userinfo {userinfo} outright")]);

        registry.Current.Sources.Single().Issues[0].Message.Should().Be(VendorPackFetcher.Withheld,
            "one length of userinfo must not read differently from another");
    }

    [Fact]
    public async Task A_last_error_the_store_kept_spells_its_url_as_the_view_does()
    {
        const string url = "http://packs.test/acme/a b.json";
        var store = new VendorPackStore(new FakeObjectStorage());
        await store.PutPointerAsync(new VendorPackPointer(url, "h1", null, null, DateTimeOffset.UnixEpoch,
            $"pack.json could not be fetched: refused ({url})"), CancellationToken.None);
        var stored = await store.GetPointerAsync(url, CancellationToken.None);
        var registry = new VendorPackRegistry();

        registry.Update([new VendorPackSourceInput(url, stored, Bundle())]);

        const string spelled = "http://packs.test/acme/a%20b.json";
        var source = registry.Current.Sources.Single();
        source.Url.Should().Be(spelled);
        source.Issues[0].Message.Should().Be($"pack.json could not be fetched: refused ({spelled})");
        source.Pointer!.LastError.Should().Be(source.Issues[0].Message);
    }

    [Fact]
    public void A_source_publishes_a_bounded_number_of_issues_and_counts_the_rest()
    {
        var files = Enumerable.Range(0, 16).ToDictionary(f => $"f{f}.xml", f => "<configurator>"
            + string.Concat(Enumerable.Range(0, 65).Select(c =>
                $"<cluster manufacturerCode=\"0xFFF1\"><name>C{f}n{c}</name></cluster>"))
            + "</configurator>", StringComparer.Ordinal);
        var manifest = "{\"packFormat\":1,\"name\":\"flood\",\"version\":\"1\",\"vendorId\":65521,\"zap\":["
            + string.Join(",", files.Keys.Select(k => $"\"{k}\"")) + "],\"bindings\":[]}";
        var registry = new VendorPackRegistry();

        registry.Update([Source(AcmePack.Url, "h1", Bundle(manifest, files))]);

        var issues = registry.Current.Sources.Single().Issues;
        issues.Should().HaveCount(VendorPackRegistry.MaxIssuesPerSource + 1);
        issues[^1].Message.Should().Be(
            $"{1040 - VendorPackRegistry.MaxIssuesPerSource} more issues from this source are not listed");
    }

    [Fact]
    public void A_compiler_that_threw_once_is_asked_again_on_the_next_update()
    {
        var calls = 0;
        var registry = new VendorPackRegistry((url, hash, bundle) => ++calls == 1
            ? throw new OutOfMemoryException("transient squeeze")
            : VendorPackCompiler.Compile(url, hash, bundle.Manifest, bundle.Zap));

        registry.Update([Source(AcmePack.Url, "h1", Bundle())]).Should().BeFalse();
        registry.Update([Source(AcmePack.Url, "h1", Bundle())]).Should().BeTrue();

        calls.Should().Be(2, "a throw is the fence tripping, not the pack's own verdict");
        registry.Current.ForVendor(AcmePack.VendorId).Should().NotBeNull();
        registry.Current.Sources.Single().Issues.Should()
            .NotContain(i => i.Message.Contains("the compiler failed"), "the second ask answered");
        registry.Current.SchemaHash.Should().Be(VendorSchemaHash.Of(registry.Current.Schema));
    }

    [Fact]
    public void A_compile_that_answered_at_all_is_not_asked_again()
    {
        var calls = 0;
        var registry = new VendorPackRegistry((_, _, _) =>
        {
            calls++;
            return new VendorPackCompileResult(null,
                [new(VendorPackIssueLevel.Manifest, "", VendorPackFetcher.ManifestLocator, "the manifest names nothing")]);
        });

        registry.Update([Source(AcmePack.Url, "h1", Bundle())]);
        registry.Update([Source(AcmePack.Url, "h1", Bundle())]);

        calls.Should().Be(1, "a compiler that answered has answered for that bundle");
        registry.Current.Sources.Single().Issues.Should().ContainSingle();
    }

    [Fact]
    public void A_source_without_a_url_is_rejected_and_never_shows_its_error()
    {
        var registry = new VendorPackRegistry();

        registry.Update([new("  ", Pointer("  ", "h1", "auth failed for password sup3rsecret"), Bundle())]);

        var source = registry.Current.Sources.Single();
        source.Pack.Should().BeNull();
        source.Pointer.Should().BeNull();
        source.Issues.Should().ContainSingle(i =>
            i.Level == VendorPackIssueLevel.Fetch && !i.Message.Contains("sup3rsecret"));
    }

    [Fact]
    public void A_dropped_selector_cluster_drops_the_profiles_and_every_binding_that_reads_a_table()
    {
        var acme = VendorPackCompiler.Compile(AcmePack.Url, "h1", AcmePack.Manifest, AcmePack.Files()).Pack!;
        var own = new VendorSchemaCluster(0xFFF2FC10, "BcmeEffects", [], [], []);
        var fromTable = acme.Bindings.Single(b => b.Table is not null) with { ClusterId = own.Id };
        var plain = fromTable with { Canonical = "light.effectSpeed", Table = null };
        var clash = acme with
        {
            Url = BcmeUrl, Name = "bcme", VendorId = 0xFFF2,
            Clusters = [acme.Clusters.Single(c => c.Id == AcmePack.InfoCluster), own],
            Bindings = [fromTable, plain],
        };
        var registry = new VendorPackRegistry((url, _, _) => new(url == BcmeUrl ? clash : acme, []));

        registry.Update([Source(AcmePack.Url, "h1", Bundle()), Source(BcmeUrl, "h2", Bundle())]);

        var kept = registry.Current.ForVendor(0xFFF2)!;
        kept.Clusters.Should().Equal(own);
        kept.Profiles.Should().BeNull("its selector cluster went to the earlier pack");
        kept.Bindings.Should().Equal(plain);
        registry.Current.Sources[1].Issues.Should().ContainSingle(i =>
            i.Level == VendorPackIssueLevel.Profile && i.Pack == BcmeUrl && i.Message.Contains("FFF1FC00"));
    }

    [Fact]
    public void Clusters_past_the_schema_cap_are_refused_in_a_visible_row()
    {
        var acme = VendorPackCompiler.Compile(AcmePack.Url, "h1", AcmePack.Manifest, AcmePack.Files()).Pack!;
        var many = Enumerable.Range(0, VendorPackRegistry.MaxSchemaClusters + 8)
            .Select(i => new VendorSchemaCluster(0xFFF2FC00u + (uint)i, $"BcmeC{i}", [], [], []))
            .ToArray();
        var flood = acme with
        {
            Url = BcmeUrl, Name = "bcme", VendorId = 0xFFF2, Profiles = null, Clusters = many,
            Bindings = [acme.Bindings[0] with { ClusterId = many[^1].Id }],
        };
        var registry = new VendorPackRegistry((url, _, _) => new(url == BcmeUrl ? flood : acme, []));

        registry.Update([Source(AcmePack.Url, "h1", Bundle()), Source(BcmeUrl, "h2", Bundle())]);

        registry.Current.Schema.Should().HaveCount(VendorPackRegistry.MaxSchemaClusters,
            "what the adapter answers grows with what is sent, and the session dies at 1 MiB");
        var kept = registry.Current.ForVendor(0xFFF2)!;
        kept.Clusters.Should().HaveCount(VendorPackRegistry.MaxSchemaClusters - acme.Clusters.Count);
        kept.SchemaHash.Should().Be(VendorSchemaHash.Of(kept.Clusters));
        kept.Bindings.Should().BeEmpty("the binding targets a cluster the cap refused");
        var refusal = registry.Current.Sources[1].Issues
            .Single(i => i.Locator == VendorPackRegistry.ClusterCapLocator);
        refusal.Level.Should().Be(VendorPackIssueLevel.Cluster);
        refusal.Pack.Should().Be(BcmeUrl);
        refusal.Message.Should().StartWith("10 clusters are past the 128-cluster schema cap",
            "the view clips at 200 code points, so the count has to survive the cut")
            .And.Contain("BcmeC126 (0xFFF2FC7E)").And.Contain("and 7 more");
        registry.Current.Sources[0].Issues.Should().BeEmpty("the earlier source fits under the cap");
    }

    [Fact]
    public void With_no_sources_configured_nothing_ever_changes()
    {
        var registry = new VendorPackRegistry();

        registry.Update([]).Should().BeFalse();
        registry.Update([]).Should().BeFalse();
        registry.Current.Generation.Should().Be(0);
        registry.Current.SchemaHash.Should().Be(VendorPackSnapshot.Empty.SchemaHash);
        registry.Current.SchemaHash.Should().Be(VendorSchemaHash.Of([]));
    }

    [Fact]
    public void A_source_that_is_gone_drops_its_cached_compile()
    {
        var compiles = 0;
        var registry = new VendorPackRegistry((url, hash, bundle) =>
        {
            compiles++;
            return VendorPackCompiler.Compile(url, hash, bundle.Manifest, bundle.Zap);
        });

        registry.Update([Source(AcmePack.Url, "h1", Bundle())]);
        registry.Update([]);
        registry.Update([Source(AcmePack.Url, "h1", Bundle())]);

        compiles.Should().Be(2, "the pruned cache cannot answer for a source that was removed");
    }

    [Fact]
    public void A_rebuild_that_cannot_run_marks_the_snapshot_instead_of_reading_as_no_change()
    {
        var registry = new VendorPackRegistry();
        registry.Update([Source(AcmePack.Url, "h1", Bundle())]);
        var good = registry.Current;

        registry.Update([null!]).Should().BeFalse();

        registry.Current.Generation.Should().Be(good.Generation);
        registry.Current.Sources.Should().BeSameAs(good.Sources);
        registry.Current.Schema.Should().BeSameAs(good.Schema);
        registry.Current.Fault.Should().NotBeNull();
        registry.Current.Fault!.Locator.Should().Be(VendorPackRegistry.FaultLocator);
        registry.Current.Fault!.Level.Should().Be(VendorPackIssueLevel.Registry, "nothing was fetched here");
        registry.Current.Fault!.Message.Should().Contain(nameof(NullReferenceException));
        registry.Current.SchemaHash.Should().Be(VendorSchemaHash.Of(registry.Current.Schema));
    }

    [Fact]
    public void A_rebuild_that_runs_again_clears_the_fault()
    {
        var registry = new VendorPackRegistry();
        registry.Update([Source(AcmePack.Url, "h1", Bundle())]);
        registry.Update([null!]);

        registry.Update([Source(AcmePack.Url, "h1", Bundle())]).Should().BeFalse();

        registry.Current.Fault.Should().BeNull();
        registry.Current.ForVendor(AcmePack.VendorId).Should().NotBeNull();
    }

    [Fact]
    public void No_source_list_at_all_faults_rather_than_reading_as_an_empty_config()
    {
        var registry = new VendorPackRegistry();
        registry.Update([Source(AcmePack.Url, "h1", Bundle())]);

        registry.Update(null!).Should().BeFalse();

        registry.Current.ForVendor(AcmePack.VendorId).Should().NotBeNull("a missing list is not a wiped config");
        registry.Current.Fault.Should().NotBeNull();
    }

    [Fact]
    public void A_source_list_that_cannot_even_be_read_faults_without_echoing_its_message()
    {
        var registry = new VendorPackRegistry();

        registry.Update(new UnreadableSources($"config read failed for {SecretUrl}")).Should().BeFalse();

        var fault = registry.Current.Fault;
        fault.Should().NotBeNull();
        fault!.Message.Should().NotContain("secret").And.NotContain("hidden")
            .And.Contain(nameof(InvalidOperationException));
    }

    private sealed class UnreadableSources(string message) : IReadOnlyList<VendorPackSourceInput>
    {
        public int Count => 1;

        public VendorPackSourceInput this[int index] => throw new InvalidOperationException(message);

        public IEnumerator<VendorPackSourceInput> GetEnumerator() => throw new InvalidOperationException(message);

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
