using System.Globalization;
using System.Text;
using AwesomeAssertions;
using Reeve.Plugins.Matter.Tests;
using Reeve.Plugins.Matter.VendorPacks;
using Xunit;

namespace Reeve.Plugins.Matter.Tests.VendorPacks;

public sealed class VendorPackStoreTests
{
    private static VendorPackBundle Bundle() =>
        new(AcmePack.Manifest, new SortedDictionary<string, string>(AcmePack.Files(), StringComparer.Ordinal));

    private static VendorPackBundle MixedCaseBundle() =>
        new("{}", new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["Zeta.xml"] = "<a/>",
            ["common.xml"] = "<b/>",
        });

    [Fact]
    public async Task A_bundle_is_content_addressed_and_round_trips()
    {
        var storage = new FakeObjectStorage();
        var store = new VendorPackStore(storage);

        var hash = await store.PutBundleAsync(Bundle(), CancellationToken.None);
        var again = await store.PutBundleAsync(Bundle(), CancellationToken.None);

        again.Should().Be(hash, "the same bytes address the same object");
        storage.Keys.Should().ContainSingle(k => k == $"vendor-packs/bundles/{hash}.json");
        (await store.GetBundleAsync(hash, CancellationToken.None)).Should().BeEquivalentTo(Bundle());
    }

    [Fact]
    public async Task A_bundle_no_stored_pointer_names_is_reclaimed()
    {
        var storage = new FakeObjectStorage();
        var store = new VendorPackStore(storage);
        var hash = await store.PutBundleAsync(Bundle(), CancellationToken.None);

        (await store.TryReclaimBundleAsync(hash, CancellationToken.None)).Should().BeTrue();

        (await store.GetBundleAsync(hash, CancellationToken.None)).Should().BeNull();
        storage.Keys.Should().NotContain(k => k.StartsWith("vendor-packs/bundles/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_bundle_a_pointer_of_an_unconfigured_source_still_names_is_kept()
    {
        var storage = new FakeObjectStorage();
        var store = new VendorPackStore(storage);
        var hash = await store.PutBundleAsync(Bundle(), CancellationToken.None);
        var now = DateTimeOffset.UnixEpoch;
        await store.PutPointerAsync(
            new VendorPackPointer("http://packs.test/mirror/pack.json", hash, null, now, now, null),
            CancellationToken.None);

        (await store.TryReclaimBundleAsync(hash, CancellationToken.None)).Should().BeFalse();

        (await store.GetBundleAsync(hash, CancellationToken.None)).Should().NotBeNull(
            "re-adding that source would 304 forever against a bundle nobody can read back");
    }

    [Fact]
    public async Task Mixed_case_zap_names_round_trip_under_a_linguistic_culture()
    {
        CultureInfo culture;
        try
        {
            culture = new CultureInfo("en-US");
        }
        catch (CultureNotFoundException)
        {
            return;
        }
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = culture;
        try
        {
            string.Compare("Zeta.xml", "common.xml", StringComparison.CurrentCulture).Should().BePositive(
                "the host must sort linguistically (ICU), or the ordering this test checks is not the one the product uses");
            var storage = new FakeObjectStorage();
            var store = new VendorPackStore(storage);

            var hash = await store.PutBundleAsync(MixedCaseBundle(), CancellationToken.None);
            var read = await store.GetBundleAsync(hash, CancellationToken.None);

            read.Should().NotBeNull();
            read!.Manifest.Should().Be("{}");
            read.Zap.Should().Equal(MixedCaseBundle().Zap);
            read.Zap.Keys.Should().Equal(["Zeta.xml", "common.xml"], "the order is ordinal whatever the culture");
            (await store.PutBundleAsync(read, CancellationToken.None)).Should().Be(hash);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Theory]
    [InlineData("\"manifest\":\"", "\"manifest\":\"x")]
    [InlineData("{\"", "{ \"")]
    public async Task A_bundle_whose_stored_bytes_were_altered_reads_as_absent(string from, string to)
    {
        var storage = new FakeObjectStorage();
        var store = new VendorPackStore(storage);
        var hash = await store.PutBundleAsync(Bundle(), CancellationToken.None);
        var key = VendorPackStore.BundleKey(hash);
        var stored = Encoding.UTF8.GetString((await storage.GetBytesAsync(key))!);
        stored.Should().Contain(from);
        await storage.PutBytesAsync(key, Encoding.UTF8.GetBytes(ReplaceFirst(stored, from, to)));

        (await store.GetBundleAsync(hash, CancellationToken.None)).Should().BeNull(
            "the stored bytes no longer hash to the key that addresses them");
    }

    [Fact]
    public async Task Putting_a_bundle_over_corrupt_bytes_repairs_it()
    {
        var storage = new FakeObjectStorage();
        var store = new VendorPackStore(storage);
        var hash = await store.PutBundleAsync(Bundle(), CancellationToken.None);
        await storage.PutBytesAsync(VendorPackStore.BundleKey(hash), "garbage"u8.ToArray());

        (await store.PutBundleAsync(Bundle(), CancellationToken.None)).Should().Be(hash);

        (await store.GetBundleAsync(hash, CancellationToken.None)).Should().BeEquivalentTo(Bundle());
    }

    [Fact]
    public async Task A_pointer_is_keyed_by_a_hash_of_the_url()
    {
        var storage = new FakeObjectStorage();
        var store = new VendorPackStore(storage);
        var pointer = new VendorPackPointer(AcmePack.Url, "abc", "\"e1\"", DateTimeOffset.UnixEpoch,
            DateTimeOffset.UnixEpoch, null);

        await store.PutPointerAsync(pointer, CancellationToken.None);

        storage.Keys.Should().ContainSingle(k => k.StartsWith("vendor-packs/sources/") && !k.Contains("packs.test"));
        (await store.GetPointerAsync(AcmePack.Url, CancellationToken.None)).Should().Be(pointer);
    }

    [Fact]
    public async Task Credentials_in_a_source_url_are_never_stored()
    {
        const string url = "https://user:s3cret-pw@packs.test/acme/pack.json?token=t0ken-value";
        var storage = new FakeObjectStorage();
        var store = new VendorPackStore(storage);
        var pointer = new VendorPackPointer(url, "abc", null, null, DateTimeOffset.UnixEpoch, null);

        await store.PutPointerAsync(pointer, CancellationToken.None);

        foreach (var key in storage.Keys)
        {
            var raw = key + Encoding.UTF8.GetString((await storage.GetBytesAsync(key))!);
            raw.Should().NotContainAny("s3cret-pw", "t0ken-value", "user:");
        }
        (await store.GetPointerAsync(url, CancellationToken.None)).Should().Be(pointer);
    }

    [Fact]
    public async Task Credentials_in_a_last_error_are_never_stored()
    {
        const string url = "https://user:s3cret-pw@packs.test/acme/pack.json?token=t0ken-value";
        var storage = new FakeObjectStorage();
        var store = new VendorPackStore(storage);
        var pointer = new VendorPackPointer(url, "abc", null, null, DateTimeOffset.UnixEpoch,
            $"fetch of {url} failed: 401");

        await store.PutPointerAsync(pointer, CancellationToken.None);

        var stored = Encoding.UTF8.GetString((await storage.GetBytesAsync(VendorPackStore.PointerKey(url)))!);
        stored.Should().NotContainAny("s3cret-pw", "t0ken-value", "user:");
        stored.Should().Contain(VendorPackFetcher.Withheld);
    }

    [Fact]
    public async Task A_last_error_for_a_source_without_a_credential_still_names_the_source()
    {
        var storage = new FakeObjectStorage();
        var store = new VendorPackStore(storage);
        await store.PutPointerAsync(new VendorPackPointer(AcmePack.Url, "abc", null, null, DateTimeOffset.UnixEpoch,
            $"fetch of {AcmePack.Url} failed: 401"), CancellationToken.None);

        var stored = Encoding.UTF8.GetString((await storage.GetBytesAsync(VendorPackStore.PointerKey(AcmePack.Url)))!);

        stored.Should().Contain("packs.test/acme/pack.json").And.NotContain(VendorPackFetcher.Withheld);
    }

    [Fact]
    public async Task A_last_error_that_carries_a_credential_stores_a_withheld_line_in_its_place()
    {
        const string url = "https://user:s3cret-pw@packs.test/acme/pack.json?token=t0ken-value";
        var storage = new FakeObjectStorage();
        var store = new VendorPackStore(storage);
        var pointer = new VendorPackPointer(url, "abc", null, null, DateTimeOffset.UnixEpoch,
            "401 for user:s3cret-pw at https://user:s3cret-pw@mirror.test/acme/pack.json?token=t0ken-value");

        await store.PutPointerAsync(pointer, CancellationToken.None);

        var stored = Encoding.UTF8.GetString((await storage.GetBytesAsync(VendorPackStore.PointerKey(url)))!);
        stored.Should().NotContainAny("s3cret-pw", "t0ken-value");
        stored.Should().Contain(VendorPackFetcher.Withheld,
            "a redaction a reader cannot see reads as a truncated message");
    }

    [Fact]
    public async Task A_last_error_an_older_replica_persisted_reads_back_without_its_credential()
    {
        const string url = "https://user:s3cret-pw@packs.test/acme/pack.json?token=t0ken-value";
        var storage = new FakeObjectStorage();
        var store = new VendorPackStore(storage);
        var key = VendorPackStore.PointerKey(url);
        await store.PutPointerAsync(
            new VendorPackPointer(url, "abc", null, null, DateTimeOffset.UnixEpoch, "placeholder"),
            CancellationToken.None);
        var stored = Encoding.UTF8.GetString((await storage.GetBytesAsync(key))!);
        await storage.PutBytesAsync(key, Encoding.UTF8.GetBytes(stored.Replace("placeholder",
            "401 at https://user:s3cret-pw@mirror.test/acme/pack.json?token=t0ken-value")));

        var read = await store.GetPointerAsync(url, CancellationToken.None);

        read!.LastError.Should().NotContainAny("s3cret-pw", "t0ken-value").And.Be(VendorPackFetcher.Withheld);
    }

    [Fact]
    public async Task A_last_error_too_long_for_the_pointer_is_bounded_and_left_unescaped()
    {
        var storage = new FakeObjectStorage();
        var store = new VendorPackStore(storage);
        var lastError = new string('a', VendorPackStore.MaxLastErrorChars - 1) + '\u0001' + new string('b', 100);

        await store.PutPointerAsync(
            new VendorPackPointer(AcmePack.Url, "abc", null, null, DateTimeOffset.UnixEpoch, lastError),
            CancellationToken.None);

        var read = await store.GetPointerAsync(AcmePack.Url, CancellationToken.None);
        read!.LastError.Should().Be(new string('a', VendorPackStore.MaxLastErrorChars - 1) + "\u0001…",
            "the store bounds the text; escaping it here and again at the view doubles every escape");
    }

    [Theory]
    [InlineData("\"a\u202Ebc\"")]
    [InlineData("\"a\u0001bc\"")]
    [InlineData("bare")]
    public async Task An_etag_that_is_not_an_entity_tag_is_not_kept_by_a_pointer(string etag)
    {
        var storage = new FakeObjectStorage();
        var store = new VendorPackStore(storage);

        await store.PutPointerAsync(
            new VendorPackPointer(AcmePack.Url, "abc", etag, null, DateTimeOffset.UnixEpoch, null),
            CancellationToken.None);

        (await store.GetPointerAsync(AcmePack.Url, CancellationToken.None))!.ETag.Should().BeNull();
    }

    [Fact]
    public async Task An_etag_an_older_replica_persisted_reads_back_dropped()
    {
        var storage = new FakeObjectStorage();
        var store = new VendorPackStore(storage);
        var key = VendorPackStore.PointerKey(AcmePack.Url);
        await store.PutPointerAsync(
            new VendorPackPointer(AcmePack.Url, "abc", "\"placeholder\"", null, DateTimeOffset.UnixEpoch, null),
            CancellationToken.None);
        var stored = Encoding.UTF8.GetString((await storage.GetBytesAsync(key))!);
        await storage.PutBytesAsync(key, Encoding.UTF8.GetBytes(stored.Replace("placeholder", "a\u202Ebc")));

        (await store.GetPointerAsync(AcmePack.Url, CancellationToken.None))!.ETag.Should().BeNull();
    }

    [Fact]
    public async Task A_bundle_can_be_removed()
    {
        var storage = new FakeObjectStorage();
        var store = new VendorPackStore(storage);
        var hash = await store.PutBundleAsync(Bundle(), CancellationToken.None);
        await store.PutPointerAsync(
            new VendorPackPointer(AcmePack.Url, hash, null, null, DateTimeOffset.UnixEpoch, null),
            CancellationToken.None);

        (await store.DeleteBundleAsync(hash, CancellationToken.None)).Should().BeTrue();

        (await store.GetBundleAsync(hash, CancellationToken.None)).Should().BeNull();
        storage.Keys.Should().ContainSingle().Which.Should().Be(VendorPackStore.PointerKey(AcmePack.Url),
            "only the bundle named for removal goes");
    }

    [Fact]
    public async Task Removing_a_bundle_that_is_already_gone_is_not_a_fault()
    {
        var storage = new FakeObjectStorage();
        var store = new VendorPackStore(storage);
        var hash = await store.PutBundleAsync(Bundle(), CancellationToken.None);
        await store.DeleteBundleAsync(hash, CancellationToken.None);

        (await store.DeleteBundleAsync(hash, CancellationToken.None)).Should().BeFalse(
            "two replicas may both decide one bundle is superseded");
    }

    [Fact]
    public async Task A_stored_bundle_does_not_multiply_the_size_of_the_pack_it_holds()
    {
        var xml = "<a>" + new string('<', 100_000) + "</a>";
        var storage = new FakeObjectStorage();
        var store = new VendorPackStore(storage);

        var hash = await store.PutBundleAsync(
            new VendorPackBundle("{}", new SortedDictionary<string, string>(StringComparer.Ordinal) { ["a.xml"] = xml }),
            CancellationToken.None);

        var stored = (await storage.GetBytesAsync(VendorPackStore.BundleKey(hash)))!.Length;
        stored.Should().BeLessThan(xml.Length * 2, "the stored encoding may not spell one character as six");
        (await store.GetBundleAsync(hash, CancellationToken.None))!.Zap["a.xml"].Should().Be(xml);
    }

    [Fact]
    public async Task The_pointer_cap_leaves_room_for_a_whole_fetch_message()
    {
        VendorPackFetcher.MaxMessageChars.Should().BeLessThan(VendorPackStore.MaxLastErrorChars,
            "a fetch failure is what a last error carries, and past this the store starts cutting one");
        var message = new string('e', VendorPackFetcher.MaxMessageChars) + '…';
        var storage = new FakeObjectStorage();
        var store = new VendorPackStore(storage);

        await store.PutPointerAsync(
            new VendorPackPointer(AcmePack.Url, "abc", null, null, DateTimeOffset.UnixEpoch, message),
            CancellationToken.None);

        (await store.GetPointerAsync(AcmePack.Url, CancellationToken.None))!.LastError.Should().Be(message,
            "a message already at the fetcher's bound reaches the pointer with its own cut marker intact");
    }

    [Fact]
    public async Task The_level_a_failure_was_found_at_survives_the_store()
    {
        var store = new VendorPackStore(new FakeObjectStorage());
        var pointer = new VendorPackPointer(AcmePack.Url, null, null, null, DateTimeOffset.UnixEpoch,
            "the source is not an http:// or https:// URL", VendorPackIssueLevel.Source);

        await store.PutPointerAsync(pointer, CancellationToken.None);

        (await store.GetPointerAsync(AcmePack.Url, CancellationToken.None))!.LastErrorLevel.Should()
            .Be(VendorPackIssueLevel.Source, "a level that does not survive is re-read as an outage and retried");
    }

    [Theory]
    [InlineData("\"Imaginary\"")]
    [InlineData("\"10\"")]
    [InlineData("null")]
    [InlineData("\"Source,Element\"")]
    [InlineData("\"ZapFile,RuntimeCommand\"")]
    [InlineData("\"-1\"")]
    public async Task A_level_this_version_does_not_know_reads_as_retryable(string stored)
    {
        var storage = new FakeObjectStorage();
        var store = new VendorPackStore(storage);
        var key = VendorPackStore.PointerKey(AcmePack.Url);
        await store.PutPointerAsync(new VendorPackPointer(AcmePack.Url, null, null, null, DateTimeOffset.UnixEpoch,
            "refused", VendorPackIssueLevel.Source), CancellationToken.None);
        var written = Encoding.UTF8.GetString((await storage.GetBytesAsync(key))!);
        await storage.PutBytesAsync(key, Encoding.UTF8.GetBytes(written.Replace("\"Source\"", stored)));

        var read = await store.GetPointerAsync(AcmePack.Url, CancellationToken.None);

        read!.LastErrorLevel.Should().BeNull("a level nothing here defines must not condemn a source for good");
    }

    [Fact]
    public async Task A_pointer_stored_for_another_source_reads_as_absent()
    {
        const string other = "http://packs.test/other/pack.json";
        var storage = new FakeObjectStorage();
        var store = new VendorPackStore(storage);
        await store.PutPointerAsync(new VendorPackPointer(other, "abc", null, null, DateTimeOffset.UnixEpoch, null),
            CancellationToken.None);
        var bytes = await storage.GetBytesAsync(VendorPackStore.PointerKey(other));
        await storage.PutBytesAsync(VendorPackStore.PointerKey(AcmePack.Url), bytes!);

        (await store.GetPointerAsync(AcmePack.Url, CancellationToken.None)).Should().BeNull();
    }

    [Theory]
    [InlineData("{ nope")]
    [InlineData("{}")]
    [InlineData("{\"url\":null}")]
    public async Task An_unreadable_pointer_reads_as_absent(string stored)
    {
        var storage = new FakeObjectStorage();
        await storage.PutBytesAsync(VendorPackStore.PointerKey(AcmePack.Url), Encoding.UTF8.GetBytes(stored));

        (await new VendorPackStore(storage).GetPointerAsync(AcmePack.Url, CancellationToken.None)).Should().BeNull();
    }

    [Fact]
    public async Task Whitespace_around_a_url_names_the_same_source()
    {
        var storage = new FakeObjectStorage();
        var store = new VendorPackStore(storage);
        var pointer = new VendorPackPointer($"  {AcmePack.Url}\n", "abc", null, null, DateTimeOffset.UnixEpoch, null);

        await store.PutPointerAsync(pointer, CancellationToken.None);

        VendorPackStore.PointerKey($" {AcmePack.Url} ").Should().Be(VendorPackStore.PointerKey(AcmePack.Url));
        (await store.GetPointerAsync(AcmePack.Url, CancellationToken.None))!.BundleHash.Should().Be("abc");
    }

    [Fact]
    public async Task A_pointer_another_writer_left_unscrubbed_is_scrubbed_on_the_way_in()
    {
        const string url = "http://user:n0trealpw@packs.test/acme/pack.json?token=n0tarealtoken";
        const string leaked = "connecting to http://user:n0trealpw@packs.test/acme/pack.json?token=n0tarealtoken failed";
        var storage = new FakeObjectStorage();
        var store = new VendorPackStore(storage);
        var key = VendorPackStore.PointerKey(url);
        await store.PutPointerAsync(
            new VendorPackPointer(url, "abc", null, null, DateTimeOffset.UnixEpoch, null), CancellationToken.None);
        var written = Encoding.UTF8.GetString((await storage.GetBytesAsync(key))!);
        await storage.PutBytesAsync(key,
            Encoding.UTF8.GetBytes(ReplaceFirst(written, "\"lastError\":null", $"\"lastError\":\"{leaked}\"")));

        var read = await store.GetPointerAsync(url, CancellationToken.None);

        read!.LastError.Should().Be(VendorPackFetcher.Withheld);
        read.LastError.Should().NotContain("n0trealpw").And.NotContain("n0tarealtoken");
    }

    [Fact]
    public async Task A_level_with_no_error_to_level_is_not_stored()
    {
        var storage = new FakeObjectStorage();
        var store = new VendorPackStore(storage);

        await store.PutPointerAsync(
            new VendorPackPointer(AcmePack.Url, "abc", null, null, DateTimeOffset.UnixEpoch, null,
                VendorPackIssueLevel.Source), CancellationToken.None);

        var read = await store.GetPointerAsync(AcmePack.Url, CancellationToken.None);
        read!.LastError.Should().BeNull();
        read.LastErrorLevel.Should().BeNull("a level outliving its error condemns a source that has nothing wrong");
    }

    private static string ReplaceFirst(string text, string from, string to)
    {
        var at = text.IndexOf(from, StringComparison.Ordinal);
        return text[..at] + to + text[(at + from.Length)..];
    }
}
