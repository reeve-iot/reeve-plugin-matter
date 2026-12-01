using System.Net;
using System.Runtime.CompilerServices;
using System.Security.Authentication;
using System.Text.Json.Nodes;
using AwesomeAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Reeve.PluginAbstractions;
using Reeve.PluginAbstractions.Actions;
using Reeve.PluginAbstractions.Configuration;
using Reeve.PluginAbstractions.ObjectStorage;
using Reeve.Plugins.Matter.VendorPacks;
using Xunit;

namespace Reeve.Plugins.Matter.Tests.VendorPacks;

public sealed class VendorPackFetchLoopTests
{
    private const string Resource = "vendor-pack-fetch";

    private const string Secret = "sup3rsecretvalue";

    private static string PackWithABindingFault() =>
        AcmePack.ManifestWith(m => m["bindings"]!.AsArray()[1]!["cluster"] = "AcmeMissing");

    [Fact]
    public async Task Starting_the_plugin_runs_the_fetch_loop_and_ticks_again()
    {
        var inForce = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var requests = 0;
        var http = new StubHttpHandler().ServeAcme();
        http.OnRequest = _ =>
        {
            if (Interlocked.Increment(ref requests) == 4) asked.TrySetResult();
        };
        var log = new LoopLogger(m => { if (m.Contains("now in force")) inForce.TrySetResult(); });
        var h = MatterStateHarness.CreateWithVendorPacks(AcmePack.Url, http, new LeaseTable().For("a"), logger: log);
        var sender = MatterPluginTestSeam.CommandSender(h.Plugin)!;

        await h.Plugin.StopAsync(CancellationToken.None);
        await h.Plugin.StartAsync(CancellationToken.None, sender);

        await inForce.Task.WaitAsync(TimeSpan.FromSeconds(30));
        h.Plugin.VendorPacks.ForVendor(AcmePack.VendorId).Should().NotBeNull(
            "the loop the plugin starts is what fetches; a tick a test calls itself proves only the tick");

        for (var i = 0; i < 100 && !asked.Task.IsCompleted; i++)
        {
            h.Time!.Advance(TimeSpan.FromHours(25));
            await Task.Yield();
        }
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await h.Plugin.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Only_the_lease_holder_fetches_and_the_other_replica_reads_the_pointer()
    {
        var httpA = new StubHttpHandler().ServeAcme();
        var httpB = new StubHttpHandler().ServeAcme();
        var storage = new FakeObjectStorage();
        var leases = new LeaseTable();
        var a = MatterStateHarness.CreateWithVendorPacks(AcmePack.Url, httpA, leases.For("a"), storage);
        var b = MatterStateHarness.CreateWithVendorPacks(AcmePack.Url, httpB, leases.For("b"), storage);

        await a.Plugin.RunVendorPackTickAsync(CancellationToken.None);
        b.Time!.Advance(TimeSpan.FromHours(25));
        await b.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        httpA.Requests.Should().HaveCount(3, "one manifest and two ZAP files, fetched once for the household");
        httpB.Requests.Should().BeEmpty("b is due on its own clock, so only the lease can be standing it down");
        a.Plugin.VendorPacks.ForVendor(AcmePack.VendorId).Should().NotBeNull();
        b.Plugin.VendorPacks.ForVendor(AcmePack.VendorId).Should().NotBeNull();
        leases.Holder(Resource).Should().Be("a");
    }

    [Fact]
    public async Task A_lease_handover_moves_the_fetch()
    {
        var http = new StubHttpHandler().ServeAcme(etag: null);
        var storage = new FakeObjectStorage();
        var leases = new LeaseTable();
        var a = MatterStateHarness.CreateWithVendorPacks(AcmePack.Url, http, leases.For("a"), storage);
        var b = MatterStateHarness.CreateWithVendorPacks(AcmePack.Url, http, leases.For("b"), storage);
        await a.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        leases.Revoke(Resource);
        await b.Plugin.RunVendorPackTickAsync(CancellationToken.None);
        b.Time!.Advance(TimeSpan.FromHours(25));
        await b.Plugin.RunVendorPackTickAsync(CancellationToken.None);
        a.Time!.Advance(TimeSpan.FromHours(50));
        await a.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        leases.Holder(Resource).Should().Be("b");
        http.Requests.Should().HaveCount(6,
            "a fetched once before the handover, b once after, and a — due again on its own clock — never again");
    }

    [Fact]
    public async Task A_failed_fetch_by_a_replica_that_lost_the_lease_retracts_nothing()
    {
        var storage = new FakeObjectStorage();
        var leases = new LeaseTable();
        var b = MatterStateHarness.CreateWithVendorPacks(
            AcmePack.Url, new StubHttpHandler().ServeAcme(), leases.For("b"), storage);
        var slow = new StubHttpHandler();
        var a = MatterStateHarness.CreateWithVendorPacks(AcmePack.Url, slow, leases.For("a"), storage);
        slow.Route(AcmePack.Url, async (_, _) =>
        {
            leases.Revoke(Resource);
            await b.Plugin.RunVendorPackTickAsync(CancellationToken.None);
            throw new HttpRequestException("the host stopped answering");
        });

        await a.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        a.Plugin.VendorPacks.ForVendor(AcmePack.VendorId).Should().NotBeNull(
            "a lost the lease mid-fetch, and storage is last-write-wins: its failure must not land on b's success");
        (await new VendorPackStore(storage).GetPointerAsync(AcmePack.Url, CancellationToken.None))!.BundleHash
            .Should().NotBeNull();
    }

    [Fact]
    public async Task A_fetch_that_finished_after_the_lease_moved_is_not_written()
    {
        const string newer = "2026.09.12";
        var storage = new FakeObjectStorage();
        var leases = new LeaseTable();
        var httpB = new StubHttpHandler()
            .Serve(AcmePack.Base + "pack.json", AcmePack.ManifestWith(m => m["version"] = newer))
            .Serve(AcmePack.Base + "acme-info.xml", AcmePack.InfoXml)
            .Serve(AcmePack.Base + "acme-effects.xml", AcmePack.EffectsXml);
        var b = MatterStateHarness.CreateWithVendorPacks(AcmePack.Url, httpB, leases.For("b"), storage);
        var httpA = new StubHttpHandler().ServeAcme();
        var a = MatterStateHarness.CreateWithVendorPacks(AcmePack.Url, httpA, leases.For("a"), storage);
        var handedOver = false;
        httpA.Route(AcmePack.Base + "acme-effects.xml", async (_, _) =>
        {
            if (!handedOver)
            {
                handedOver = true;
                leases.Revoke(Resource);
                await b.Plugin.RunVendorPackTickAsync(CancellationToken.None);
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(AcmePack.EffectsXml) };
        });

        await a.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        a.Plugin.VendorPacks.Accepted.Single().Version.Should().Be(newer,
            "a's fetch finished after the lease moved; writing it would put the household back on the older pack");
    }

    [Fact]
    public async Task A_superseded_bundle_is_reclaimed()
    {
        var http = new StubHttpHandler().ServeAcme(etag: null);
        var storage = new FakeObjectStorage();
        var h = MatterStateHarness.CreateWithVendorPacks(AcmePack.Url, http, new LeaseTable().For("a"), storage);
        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        foreach (var version in new[] { "2026.09.12", "2026.09.13", "2026.09.14" })
        {
            http.Serve(AcmePack.Url, AcmePack.ManifestWith(m => m["version"] = version));
            h.Time!.Advance(TimeSpan.FromHours(25));
            await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);
        }

        h.Plugin.VendorPacks.Accepted.Single().Version.Should().Be("2026.09.14",
            "the last fetch must really be the one in force, or this measures nothing");
        storage.Keys.Should().ContainSingle(k => k.StartsWith("vendor-packs/bundles/", StringComparison.Ordinal),
            "only the bundle the pointer names is reachable; the rest are dead weight in the object store");
    }

    [Fact]
    public async Task A_bundle_a_second_source_still_names_is_not_reclaimed()
    {
        const string mirror = "http://mirror.packs.test/acme/";
        var http = new StubHttpHandler().ServeAcme(etag: null).ServeAcme(mirror);
        var storage = new FakeObjectStorage();
        var h = MatterStateHarness.CreateWithVendorPacks(
            $"{AcmePack.Url}\n{mirror}pack.json", http, new LeaseTable().For("a"), storage);
        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);
        var store = new VendorPackStore(storage);
        var shared = (await store.GetPointerAsync(AcmePack.Url, CancellationToken.None))!.BundleHash!;
        (await store.GetPointerAsync(mirror + "pack.json", CancellationToken.None))!.BundleHash.Should().Be(shared,
            "the arrangement needs the two sources to share one content-addressed object");

        http.Serve(AcmePack.Url, AcmePack.ManifestWith(m => m["version"] = "2026.09.12"));
        h.Time!.Advance(TimeSpan.FromHours(25));
        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        (await store.GetBundleAsync(shared, CancellationToken.None)).Should().NotBeNull(
            "the mirror still points at it, and a deleted bundle is a pack that stops working");
    }

    [Fact]
    public async Task A_pointer_is_not_written_by_a_replica_that_lost_the_lease_over_the_bundle()
    {
        const string newer = "2026.09.12";
        var leases = new LeaseTable();
        var storage = new InstrumentedObjectStorage(new FakeObjectStorage());
        var httpB = new StubHttpHandler()
            .Serve(AcmePack.Base + "pack.json", AcmePack.ManifestWith(m => m["version"] = newer))
            .Serve(AcmePack.Base + "acme-info.xml", AcmePack.InfoXml)
            .Serve(AcmePack.Base + "acme-effects.xml", AcmePack.EffectsXml);
        var b = MatterStateHarness.CreateWithVendorPacks(AcmePack.Url, httpB, leases.For("b"), storage);
        var a = MatterStateHarness.CreateWithVendorPacks(
            AcmePack.Url, new StubHttpHandler().ServeAcme(), leases.For("a"), storage);
        var handedOver = false;
        storage.BeforePut = async key =>
        {
            if (handedOver || !key.StartsWith("vendor-packs/bundles/", StringComparison.Ordinal)) return;
            handedOver = true;
            leases.Revoke(Resource);
            await b.Plugin.RunVendorPackTickAsync(CancellationToken.None);
        };

        await a.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        var store = new VendorPackStore(storage);
        var pointer = (await store.GetPointerAsync(AcmePack.Url, CancellationToken.None))!;
        var bundle = await store.GetBundleAsync(pointer.BundleHash!, CancellationToken.None);
        bundle!.Manifest.Should().Contain(newer,
            "a's bundle landed while the lease was moving; the pointer to it is the new holder's to write");
    }

    [Fact]
    public async Task A_failed_fetch_keeps_the_pack_published_while_it_ran()
    {
        var storage = new FakeObjectStorage();
        var store = new VendorPackStore(storage);
        var http = new StubHttpHandler();
        var h = MatterStateHarness.CreateWithVendorPacks(AcmePack.Url, http, ownership: null, storage);
        http.Route(AcmePack.Url, async (_, _) =>
        {
            var zap = new SortedDictionary<string, string>(AcmePack.Files(), StringComparer.Ordinal);
            var hash = await store.PutBundleAsync(new VendorPackBundle(AcmePack.Manifest, zap), CancellationToken.None);
            var now = h.Time!.GetUtcNow();
            await store.PutPointerAsync(new VendorPackPointer(AcmePack.Url, hash, null, now, now, null),
                CancellationToken.None);
            throw new HttpRequestException("the host stopped answering");
        });

        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        h.Plugin.VendorPacks.ForVendor(AcmePack.VendorId).Should().NotBeNull(
            "the pointer read before the fetch is older than the one the failure has to be stamped onto");
    }

    [Fact]
    public async Task A_credential_in_the_source_query_never_reaches_the_log()
    {
        var url = $"http://user:{Secret}@packs.test/acme/pack.json?token={Secret}";
        var log = new LoopLogger();
        var http = new StubHttpHandler { Throw = new HttpRequestException($"connecting to {url} failed") };
        var h = MatterStateHarness.CreateWithVendorPacks(url, http, new LeaseTable().For("a"), logger: log);

        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        log.Messages.Should().Contain(m => m.Contains("could not be fetched"), "the failure is logged at all");
        log.Messages.Should().NotContain(m => m.Contains(Secret),
            "a token an operator put in the query is as much a credential as the userinfo the fetcher scrubs");
        h.Plugin.VendorPacks.Sources.Single().Issues.Single().Message.Should().NotContain(Secret);
    }

    [Fact]
    public async Task A_certificate_failure_keeps_the_last_good_pack()
    {
        var http = new StubHttpHandler().ServeAcme("https://packs.test/acme/");
        var h = MatterStateHarness.CreateWithVendorPacks(
            "https://packs.test/acme/pack.json", http, new LeaseTable().For("a"));
        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        http.Throw = new HttpRequestException("ssl", new AuthenticationException("remote certificate is invalid"));
        h.Time!.Advance(TimeSpan.FromHours(25));
        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        h.Plugin.VendorPacks.ForVendor(AcmePack.VendorId).Should().NotBeNull();
        h.Plugin.VendorPacks.Sources.Single().Issues.Should().ContainSingle(i =>
            i.Level == VendorPackIssueLevel.Fetch && i.Message.Contains("certificate"));
    }

    [Fact]
    public async Task A_redirect_down_to_plain_http_refuses_the_pack_and_reaches_the_log()
    {
        var log = new LoopLogger();
        var http = new StubHttpHandler().ServeAcme("https://packs.test/acme/")
            .Route("https://packs.test/acme/pack.json", _ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(AcmePack.Manifest),
                RequestMessage = new HttpRequestMessage(HttpMethod.Get, "http://mirror.packs.test/acme/pack.json"),
            });
        var h = MatterStateHarness.CreateWithVendorPacks("https://packs.test/acme/pack.json", http,
            new LeaseTable().For("a"), logger: log);

        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        h.Plugin.VendorPacks.ForVendor(AcmePack.VendorId).Should().BeNull(
            "a pack that crossed plain http could have been rewritten on the way, so it is not compiled");
        h.Plugin.VendorPacks.Sources.Single().Issues.Should().ContainSingle(i =>
            i.Level == VendorPackIssueLevel.Fetch && i.Message.Contains("https to plain http"));
        log.Messages.Should().Contain(m => m.Contains("https to plain http"),
            "only the plugin sees the hop that answered, so an unlogged refusal is one nobody can act on");
    }

    [Fact]
    public async Task A_redirect_down_to_plain_http_keeps_the_last_good_pack()
    {
        var http = new StubHttpHandler().ServeAcme("https://packs.test/acme/");
        var h = MatterStateHarness.CreateWithVendorPacks(
            "https://packs.test/acme/pack.json", http, new LeaseTable().For("a"));
        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);
        h.Plugin.VendorPacks.ForVendor(AcmePack.VendorId).Should().NotBeNull();

        http.Route("https://packs.test/acme/pack.json", _ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(AcmePack.Manifest),
            RequestMessage = new HttpRequestMessage(HttpMethod.Get, "http://mirror.packs.test/acme/pack.json"),
        });
        h.Time!.Advance(TimeSpan.FromHours(25));
        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        h.Plugin.VendorPacks.ForVendor(AcmePack.VendorId).Should().NotBeNull();
        h.Plugin.VendorPacks.Sources.Single().Issues.Should().ContainSingle(i =>
            i.Level == VendorPackIssueLevel.Fetch && i.Message.Contains("https to plain http"));
    }

    [Fact]
    public async Task A_redirect_down_to_plain_http_from_a_source_that_carries_a_credential_is_refused_without_quoting_it()
    {
        var log = new LoopLogger();
        var url = $"https://packs.test/acme/pack.json?token={Secret}";
        var http = new StubHttpHandler().ServeAcme("https://packs.test/acme/")
            .Route(url, _ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(AcmePack.Manifest),
                RequestMessage = new HttpRequestMessage(HttpMethod.Get, "http://mirror.packs.test/acme/pack.json"),
            });
        var h = MatterStateHarness.CreateWithVendorPacks(url, http, new LeaseTable().For("a"), logger: log);

        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        h.Plugin.VendorPacks.ForVendor(AcmePack.VendorId).Should().BeNull();
        log.Messages.Should().Contain(m => m.Contains("could not be fetched"),
            "the refusal still reaches the log, with its reason withheld as for every failure of such a source");
        log.Messages.Should().NotContain(m => m.Contains(Secret));
    }

    [Fact]
    public async Task A_304_rewrites_nothing_but_the_time_the_source_answered()
    {
        var http = new StubHttpHandler().ServeAcme();
        var storage = new FakeObjectStorage();
        var h = MatterStateHarness.CreateWithVendorPacks(AcmePack.Url, http, new LeaseTable().For("a"), storage);
        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);
        var store = new VendorPackStore(storage);
        var before = (await store.GetPointerAsync(AcmePack.Url, CancellationToken.None))!;
        var bundles = Bundles(storage);

        h.Time!.Advance(TimeSpan.FromHours(25));
        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        http.Requests.Last().Headers.IfNoneMatch.Should().ContainSingle(t => t.Tag == "\"v1\"");
        Bundles(storage).Should().BeEquivalentTo(bundles,
            "a 304 says the bundle in hand still stands, which is the whole point of sending the ETag");
        var now = h.Time.GetUtcNow();
        (await store.GetPointerAsync(AcmePack.Url, CancellationToken.None)).Should()
            .BeEquivalentTo(before with { FetchedAtUtc = now, LastAttemptUtc = now });
    }

    [Fact]
    public async Task A_source_that_keeps_answering_304_is_shown_as_fetched_the_day_it_answered()
    {
        var http = new StubHttpHandler().ServeAcme();
        var h = MatterStateHarness.CreateWithVendorPacks(AcmePack.Url, http, new LeaseTable().For("a"));
        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);
        var first = h.Time!.GetUtcNow();

        for (var day = 0; day < 30; day++)
        {
            h.Time.Advance(TimeSpan.FromHours(25));
            await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);
        }

        http.Requests.Should().HaveCountGreaterThan(20, "the source has to have been asked, and to have 304'd");
        var pointer = h.Plugin.VendorPacks.Sources.Single().Pointer!;
        pointer.FetchedAtUtc.Should().Be(h.Time.GetUtcNow()).And.NotBe(first,
            "the source answered this morning; the view has nothing but this to show");
    }

    private static Dictionary<string, byte[]?> Bundles(FakeObjectStorage storage) =>
        storage.Keys.Where(k => k.StartsWith(VendorPackStore.BundlePrefix, StringComparison.Ordinal))
            .ToDictionary(k => k, k => storage.GetBytesAsync(k).Result, StringComparer.Ordinal);

    [Fact]
    public async Task A_304_is_not_asked_again_until_the_next_day()
    {
        var http = new StubHttpHandler().ServeAcme();
        var h = MatterStateHarness.CreateWithVendorPacks(AcmePack.Url, http, new LeaseTable().For("a"));
        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);
        h.Time!.Advance(TimeSpan.FromHours(25));
        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        h.Time.Advance(TimeSpan.FromHours(1));
        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        http.Requests.Should().HaveCount(4, "a 304 writes no pointer, so only the in-memory mark stops the next ask");
    }

    [Fact]
    public async Task A_304_clears_the_error_a_failure_left()
    {
        var http = new StubHttpHandler().ServeAcme();
        var h = MatterStateHarness.CreateWithVendorPacks(AcmePack.Url, http, new LeaseTable().For("a"));
        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        http.Throw = new HttpRequestException("the host stopped answering");
        h.Time!.Advance(TimeSpan.FromHours(25));
        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);
        h.Plugin.VendorPacks.Sources.Single().Issues.Should().Contain(i => i.Level == VendorPackIssueLevel.Fetch,
            "the arrangement needs a source flagged as unfetchable");

        http.Throw = null;
        h.Time.Advance(TimeSpan.FromMinutes(16));
        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        h.Plugin.VendorPacks.Sources.Single().Issues.Should().NotContain(i => i.Level == VendorPackIssueLevel.Fetch,
            "a source that answered 304 is healthy; leaving the error flags it forever and asks every retry");
        var asked = http.Requests.Count;
        h.Time.Advance(TimeSpan.FromHours(1));
        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);
        http.Requests.Should().HaveCount(asked, "a cleared source waits a day, not the failure's fifteen minutes");
    }

    [Fact]
    public async Task A_304_stamps_over_nothing_another_replica_has_published()
    {
        var storage = new CountingObjectStorage();
        var store = new VendorPackStore(storage);
        var http = new StubHttpHandler().ServeAcme();
        var h = MatterStateHarness.CreateWithVendorPacks(AcmePack.Url, http, new LeaseTable().For("a"), storage);
        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);
        http.Throw = new HttpRequestException("the host stopped answering");
        h.Time!.Advance(TimeSpan.FromHours(25));
        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        http.Throw = null;
        var cleared = false;
        http.Route(AcmePack.Url, async (_, _) =>
        {
            if (!cleared)
            {
                cleared = true;
                var current = (await store.GetPointerAsync(AcmePack.Url, CancellationToken.None))!;
                await store.PutPointerAsync(current with { LastError = null, LastErrorLevel = null },
                    CancellationToken.None);
            }
            return new HttpResponseMessage(HttpStatusCode.NotModified);
        });
        h.Time.Advance(TimeSpan.FromMinutes(16));
        storage.Reset();

        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        storage.Writes.Should().Be(2, "the other replica's clear and this pass's stamp — a 304 writes no bundle");
        var stored = (await store.GetPointerAsync(AcmePack.Url, CancellationToken.None))!;
        stored.LastError.Should().BeNull("the clear this pass read back is what the stamp was applied to");
        stored.FetchedAtUtc.Should().Be(h.Time.GetUtcNow());
    }

    [Fact]
    public async Task A_304_clears_the_error_without_restoring_the_bundle_its_pass_began_with()
    {
        var storage = new FakeObjectStorage();
        var store = new VendorPackStore(storage);
        var http = new StubHttpHandler().ServeAcme();
        var h = MatterStateHarness.CreateWithVendorPacks(AcmePack.Url, http, new LeaseTable().For("a"), storage);
        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);
        http.Throw = new HttpRequestException("the host stopped answering");
        h.Time!.Advance(TimeSpan.FromHours(25));
        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        http.Throw = null;
        var newer = await store.PutBundleAsync(
            new VendorPackBundle(AcmePack.ManifestWith(m => m["version"] = "2026.09.12"),
                new SortedDictionary<string, string>(AcmePack.Files(), StringComparer.Ordinal)),
            CancellationToken.None);
        var published = false;
        http.Route(AcmePack.Url, async (_, _) =>
        {
            if (!published)
            {
                published = true;
                var current = (await store.GetPointerAsync(AcmePack.Url, CancellationToken.None))!;
                await store.PutPointerAsync(current with { BundleHash = newer }, CancellationToken.None);
            }
            return new HttpResponseMessage(HttpStatusCode.NotModified);
        });
        h.Time.Advance(TimeSpan.FromMinutes(16));

        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        var stored = (await store.GetPointerAsync(AcmePack.Url, CancellationToken.None))!;
        stored.BundleHash.Should().Be(newer,
            "the pointer the pass began with is older than the success another replica published during it");
        stored.LastError.Should().BeNull();
    }

    [Theory]
    [InlineData(14, 1)]
    [InlineData(16, 2)]
    public async Task A_failed_source_is_retried_sooner_than_a_good_one(int minutes, int requests)
    {
        var http = new StubHttpHandler();
        var h = MatterStateHarness.CreateWithVendorPacks(AcmePack.Url, http, new LeaseTable().For("a"));
        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        h.Time!.Advance(TimeSpan.FromMinutes(minutes));
        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        http.Requests.Should().HaveCount(requests, "a source nobody could fetch waits 15 minutes, not a day");
    }

    [Fact]
    public async Task Stopping_hands_the_fetch_lease_back()
    {
        var leases = new LeaseTable();
        var h = MatterStateHarness.CreateWithVendorPacks(AcmePack.Url, new StubHttpHandler().ServeAcme(), leases.For("a"));
        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);
        leases.Holder(Resource).Should().Be("a");

        await h.Plugin.StopAsync(CancellationToken.None);

        leases.Holder(Resource).Should().BeNull("a stopped replica that keeps the lease stops the household fetching");
    }

    [Fact]
    public async Task Disposing_without_a_stop_hands_the_fetch_lease_back()
    {
        var leases = new LeaseTable();
        var h = MatterStateHarness.CreateWithVendorPacks(AcmePack.Url, new StubHttpHandler().ServeAcme(), leases.For("a"));
        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);
        leases.Holder(Resource).Should().Be("a");

        await h.Plugin.DisposeAsync();

        leases.Holder(Resource).Should().BeNull(
            "the host disposes an instance it could not start without ever stopping it");
    }

    [Fact]
    public async Task Commented_blank_and_repeated_lines_are_not_sources()
    {
        var http = new StubHttpHandler().ServeAcme();
        var h = MatterStateHarness.CreateWithVendorPacks(
            $"# {AcmePack.Url}\n{AcmePack.Url}\n  {AcmePack.Url}  \n\n", http, new LeaseTable().For("a"));

        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        h.Plugin.VendorPacks.Sources.Should().ContainSingle();
        http.Requests.Should().HaveCount(3);
    }

    [Fact]
    public async Task Sources_past_the_cap_are_refused_in_a_visible_row()
    {
        var http = new StubHttpHandler();
        var lines = string.Join('\n', Enumerable.Range(0, 40).Select(i => $"http://packs.test/{i}/pack.json"));
        var h = MatterStateHarness.CreateWithVendorPacks(lines, http, new LeaseTable().For("a"));

        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        http.Requests.Should().HaveCount(31, "a pass that fetched every configured line would outrun every tick");
        h.Plugin.VendorPacks.Sources.Should().HaveCount(MatterPlugin.MaxVendorPackSources,
            "past the cap the rows are what is unbounded, and the refusal is a row like any other");
        var refusal = h.Plugin.VendorPacks.Sources.Last().Issues
            .Single(i => i.Level == VendorPackIssueLevel.Source).Message;
        refusal.Should().StartWith("9 sources are past the 32-source cap",
            "a cut message must still say how many sources stopped loading");
        refusal.Should().Contain("packs.test/31/pack.json").And.Contain("packs.test/32/pack.json")
            .And.Contain("packs.test/33/pack.json").And.Contain("and 6 more",
                "a source that had a working pack and now silently stops loading has to be named, not counted away");
    }

    [Fact]
    public async Task An_over_long_source_line_is_refused_rather_than_fetched()
    {
        var http = new StubHttpHandler();
        var storage = new FakeObjectStorage();
        var leases = new LeaseTable();
        var h = MatterStateHarness.CreateWithVendorPacks(
            "http://packs.test/" + new string('a', 4096) + "/pack.json", http, leases.For("a"), storage);

        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        http.Requests.Should().BeEmpty();
        storage.Keys.Should().BeEmpty();
        leases.Holder(Resource).Should().BeNull("nothing is fetchable, so the household's lease is not taken");
        h.Plugin.VendorPacks.Sources.Single().Issues.Should().ContainSingle(i =>
            i.Level == VendorPackIssueLevel.Source && i.Message.Contains("characters"));
    }

    [Fact]
    public async Task A_refusal_is_shown_even_when_the_source_it_refuses_carries_a_credential()
    {
        var url = "http://packs.test/" + new string('a', 4096) + $"/pack.json?token={Secret}";
        var h = MatterStateHarness.CreateWithVendorPacks(url, new StubHttpHandler(), new LeaseTable().For("a"));

        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        var issue = h.Plugin.VendorPacks.Sources.Single().Issues.Single();
        issue.Message.Should().Contain("characters",
            "the plugin composed this refusal out of its own words, so it carries no credential to withhold");
        issue.Message.Should().NotContain(Secret);
    }

    [Fact]
    public async Task A_pass_stops_when_it_has_used_its_budget()
    {
        var http = new StubHttpHandler();
        var lines = string.Join('\n', Enumerable.Range(0, 8).Select(i => $"http://packs.test/{i}/pack.json"));
        var h = MatterStateHarness.CreateWithVendorPacks(lines, http, new LeaseTable().For("a"));
        http.OnRequest = _ => h.Time!.Advance(TimeSpan.FromMinutes(2));

        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        http.Requests.Should().HaveCount(2,
            "a pass that outran its tick would hold the lease for hours and refresh nothing in the household");
    }

    [Fact]
    public async Task A_source_that_is_not_a_url_is_a_configuration_fault_and_is_never_retried()
    {
        var storage = new CountingObjectStorage();
        var h = MatterStateHarness.CreateWithVendorPacks(
            "ftp://packs.test/acme/pack.json", new StubHttpHandler(), new LeaseTable().For("a"), storage);
        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);
        storage.Reset();

        h.Time!.Advance(TimeSpan.FromHours(25));
        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        h.Plugin.VendorPacks.Sources.Single().Issues.Should().ContainSingle(i =>
            i.Level == VendorPackIssueLevel.Source,
            "no retry can turn this URL into a fetchable one, so the view must not read it as an outage");
        storage.Writes.Should().Be(0, "a source only an edit can fix is not put on a timer");
    }

    [Fact]
    public async Task A_missing_egress_grant_is_a_visible_fetch_error()
    {
        var h = MatterStateHarness.CreateWithVendorPacks(AcmePack.Url, http: null, new LeaseTable().For("a"));

        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        h.Plugin.VendorPacks.Sources.Single().Issues.Should().ContainSingle(i => i.Message.Contains("http.outbound"));
    }

    [Fact]
    public async Task No_sources_means_no_lease_and_no_storage_traffic_at_all()
    {
        var storage = new CountingObjectStorage();
        var leases = new LeaseTable();
        var h = MatterStateHarness.CreateWithVendorPacks("", new StubHttpHandler(), leases.For("a"), storage);
        storage.Reset();

        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        storage.Reads.Should().Be(0);
        storage.Writes.Should().Be(0);
        leases.Holder(Resource).Should().BeNull("an instance with nothing to fetch must not hold the lease");
    }

    [Fact]
    public async Task Without_object_storage_the_tick_does_nothing()
    {
        var host = Substitute.For<IPluginHostServices>();
        host.Logger.Returns(NullLogger.Instance);
        host.TryGet<IObjectStorageAccess>().Returns((IObjectStorageAccess?)null);
        var config = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["VendorPackSources"] = AcmePack.Url,
        };
        var plugin = new MatterPlugin(Guid.NewGuid(), config, host, new ManualTimeProvider());

        await plugin.RunVendorPackTickAsync(CancellationToken.None);

        plugin.VendorPacks.Sources.Should().BeEmpty("with no storage there is nowhere to read a pack from");
    }

    [Fact]
    public async Task A_host_with_no_ownership_service_fetches_on_its_own()
    {
        var http = new StubHttpHandler().ServeAcme();
        var h = MatterStateHarness.CreateWithVendorPacks(AcmePack.Url, http, ownership: null);

        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        h.Plugin.VendorPacks.ForVendor(AcmePack.VendorId).Should().NotBeNull(
            "a host that cannot lease has one replica, and a lease it cannot grant must not stop the fetch");
        http.Requests.Should().HaveCount(3);
    }

    [Fact]
    public async Task A_lease_that_cannot_answer_is_treated_as_lost()
    {
        var ownership = new CountingOwnership();
        var http = new StubHttpHandler().ServeAcme();
        var h = MatterStateHarness.CreateWithVendorPacks(AcmePack.Url, http, ownership);
        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        ownership.ThrowOnCheck = true;
        h.Time!.Advance(TimeSpan.FromHours(25));
        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        ownership.Acquisitions.Should().Be(2, "a lock that will not answer is not a lock this replica can claim");
        http.Requests.Should().HaveCount(4, "the tick carries on rather than throwing out of the loop");
    }

    [Fact]
    public async Task A_lease_this_replica_lost_is_handed_back()
    {
        var ownership = new CountingOwnership();
        var h = MatterStateHarness.CreateWithVendorPacks(AcmePack.Url, new StubHttpHandler().ServeAcme(), ownership);
        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        ownership.Owned = false;
        h.Time!.Advance(TimeSpan.FromHours(25));
        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        ownership.Disposals.Should().Be(1, "a lease dropped without a dispose holds its connection until the pod dies");
        ownership.Acquisitions.Should().Be(2);
    }

    [Fact]
    public async Task An_unchanged_pack_is_announced_once()
    {
        var log = new LoopLogger();
        var h = MatterStateHarness.CreateWithVendorPacks(
            AcmePack.Url, new StubHttpHandler().ServeAcme(), new LeaseTable().For("a"), logger: log);
        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        h.Time!.Advance(TimeSpan.FromHours(25));
        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        log.Messages.Count(m => m.Contains("now in force")).Should().Be(1,
            "every tick reloads from storage; announcing an unchanged view is a line every five minutes forever");
    }

    [Fact]
    public async Task A_fetch_failure_is_not_also_logged_as_a_pack_issue()
    {
        var log = new LoopLogger();
        var http = new StubHttpHandler().ServeAcme().Serve(AcmePack.Url, PackWithABindingFault(), "\"v1\"");
        var h = MatterStateHarness.CreateWithVendorPacks(
            $"{AcmePack.Url}\nhttp://packs.test/missing/pack.json", http, new LeaseTable().For("a"), logger: log);

        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        log.Messages.Should().Contain(m => m.Contains("could not be fetched"));
        log.Messages.Should().Contain(m => m.Contains("issue: [Binding]"), "a pack fault still reaches the log");
        log.Messages.Should().NotContain(m => m.Contains("issue: [Fetch]"),
            "the fetch fault is logged where it happened, with the credentials of its own source marked");
    }

    [Fact]
    public async Task Sources_past_the_cap_are_named_without_their_credentials()
    {
        var log = new LoopLogger();
        var http = new StubHttpHandler();
        var lines = string.Join('\n',
            Enumerable.Range(0, 40).Select(i => $"http://packs.test/{i}/pack.json?token={Secret}"));
        var h = MatterStateHarness.CreateWithVendorPacks(lines, http, new LeaseTable().For("a"), logger: log);

        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        var refusal = h.Plugin.VendorPacks.Sources.Last().Issues
            .Single(i => i.Level == VendorPackIssueLevel.Source).Message;
        refusal.Should().Contain("packs.test/31/pack.json",
            "a source that stopped loading is named, or the operator cannot tell which one it was");
        refusal.Should().NotContain(Secret, "the row refusing a source may not publish the credential in it");
        string.Join("\n", log.Messages).Should().NotContain(Secret,
            "the refusal reaches the log as an issue of its own, which no renderer withholds");
    }

    [Fact]
    public async Task A_permanent_source_fault_is_not_logged_again_as_a_pack_issue()
    {
        var log = new LoopLogger();
        var h = MatterStateHarness.CreateWithVendorPacks(
            $"{AcmePack.Url}\nftp://packs.test/other/pack.json",
            new StubHttpHandler().ServeAcme().Serve(AcmePack.Url, PackWithABindingFault(), "\"v1\""),
            new LeaseTable().For("a"), logger: log);

        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        h.Plugin.VendorPacks.Sources.Last().Issues.Should().ContainSingle(i =>
            i.Level == VendorPackIssueLevel.Source, "the arrangement needs a fault the fetch already logged");
        log.Messages.Should().Contain(m => m.Contains("issue: [Binding]"),
            "the positive control: the issue log ran, so a line missing below is a line it skipped");
        log.Messages.Should().Contain(m => m.Contains("could not be fetched") && m.Contains("not an http"));
        log.Messages.Should().NotContain(m => m.Contains("issue: [Source]"),
            "a fault the fetch logged is logged twice for as long as the source stays configured");
    }

    [Fact]
    public async Task A_304_that_clears_an_error_clears_its_level_with_it()
    {
        var storage = new FakeObjectStorage();
        var store = new VendorPackStore(storage);
        var http = new StubHttpHandler().ServeAcme();
        var h = MatterStateHarness.CreateWithVendorPacks(AcmePack.Url, http, new LeaseTable().For("a"), storage);
        await store.PutPointerAsync(
            new VendorPackPointer(AcmePack.Url, null, "\"v1\"", null, h.Time!.GetUtcNow(),
                "pack.json is not a valid manifest", VendorPackIssueLevel.Manifest), CancellationToken.None);

        h.Time.Advance(TimeSpan.FromMinutes(16));
        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        var read = await store.GetPointerAsync(AcmePack.Url, CancellationToken.None);
        read!.LastError.Should().BeNull("the source answered 304, so the error it was flagged with is over");
        read.LastErrorLevel.Should().BeNull("a level with no error left to it is read back as the fault itself");
    }

    [Fact]
    public async Task A_forced_tick_refetches_a_source_that_is_not_due_yet()
    {
        var http = new StubHttpHandler().ServeAcme();
        var h = MatterStateHarness.CreateWithVendorPacks(AcmePack.Url, http, new LeaseTable().For("a"));

        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);
        var after = http.Requests.Count;
        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);
        http.Requests.Count.Should().Be(after, "24 h have not passed, so an ordinary tick asks nothing");

        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None, force: true);

        http.Requests.Count.Should().BeGreaterThan(after, "a forced tick asks the source again");
    }

    [Fact]
    public void The_plugin_offers_a_refresh_action()
    {
        var h = MatterStateHarness.CreateWithVendorPacks(
            AcmePack.Url, new StubHttpHandler().ServeAcme(), new LeaseTable().For("a"));

        h.Plugin.InstanceActionFlows.Should().ContainSingle(f => f.ActionId == "vendor-packs-refresh");
    }

    [Fact]
    public async Task The_refresh_action_on_a_replica_without_the_lease_says_it_fetched_nothing()
    {
        var storage = new FakeObjectStorage();
        var leases = new LeaseTable();
        var httpB = new StubHttpHandler().ServeAcme();
        var a = MatterStateHarness.CreateWithVendorPacks(
            AcmePack.Url, new StubHttpHandler().ServeAcme(), leases.For("a"), storage);
        var b = MatterStateHarness.CreateWithVendorPacks(AcmePack.Url, httpB, leases.For("b"), storage);
        await a.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        var result = await RefreshAsync(b.Plugin);

        httpB.Requests.Should().BeEmpty();
        result.Should().BeOfType<ConfigFlowResult.Error>().Subject.Message
            .Should().Contain("does not hold the vendor pack fetch lease").And.Contain("fetched nothing");
    }

    [Fact]
    public async Task The_refresh_action_reports_a_source_that_failed_instead_of_success()
    {
        var http = new StubHttpHandler()
            .Route(AcmePack.Url, _ => new HttpResponseMessage(HttpStatusCode.InternalServerError));
        var h = MatterStateHarness.CreateWithVendorPacks(AcmePack.Url, http, new LeaseTable().For("a"));

        var finish = (await RefreshAsync(h.Plugin)).Should().BeOfType<ConfigFlowResult.Finish>().Subject;

        finish.FinalConfig["Success"].Should().Be(false);
        finish.FinalConfig["Description"]!.ToString().Should().StartWith("Not every source answered.")
            .And.Contain("failed");
    }

    [Fact]
    public async Task The_refresh_action_on_the_lease_holder_names_what_each_source_answered()
    {
        var h = MatterStateHarness.CreateWithVendorPacks(
            AcmePack.Url, new StubHttpHandler().ServeAcme(), new LeaseTable().For("a"));
        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        var finish = (await RefreshAsync(h.Plugin)).Should().BeOfType<ConfigFlowResult.Finish>().Subject;

        finish.FinalConfig["Success"].Should().Be(true);
        finish.FinalConfig["Sources"]!.ToString().Should().EndWith(": unchanged");
        finish.FinalConfig["Description"]!.ToString().Should().StartWith("Every source answered and nothing changed.");
    }

    [Fact]
    public async Task The_refresh_action_with_no_source_configured_does_not_claim_every_source_answered()
    {
        var h = MatterStateHarness.CreateWithVendorPacks(
            "", new StubHttpHandler(), new LeaseTable().For("a"));

        var finish = (await RefreshAsync(h.Plugin)).Should().BeOfType<ConfigFlowResult.Finish>().Subject;

        finish.FinalConfig["Description"]!.ToString().Should().StartWith("No vendor pack source is configured");
    }

    private static Task<ConfigFlowResult> RefreshAsync(MatterPlugin plugin)
    {
        var context = new InstanceActionContext
        {
            FlowId = "test-flow-id",
            UserId = Guid.NewGuid(),
            PluginInstanceId = Guid.NewGuid(),
            ActionId = "vendor-packs-refresh",
            PriorStepAnswers = new Dictionary<string, IReadOnlyDictionary<string, object?>>(),
            HostServices = Substitute.For<IPluginHostServices>(),
        };
        return plugin.InstanceActionFlows.Single(f => f.ActionId == "vendor-packs-refresh").SubmitAsync(
            MatterVendorPackRefreshActionFlow.StepRun, new Dictionary<string, object?>(), context,
            CancellationToken.None);
    }
}

internal sealed class LoopLogger(Action<string>? onMessage = null) : ILogger
{
    public List<string> Messages { get; } = [];

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        LoggedSecrets.Check(state);
        var message = formatter(state, exception);
        lock (Messages) Messages.Add(message);
        onMessage?.Invoke(message);
    }
}

internal sealed class CountingObjectStorage : IObjectStorage
{
    private readonly FakeObjectStorage _inner = new();

    public int Reads { get; private set; }

    public int Writes { get; private set; }

    public void Reset() => (Reads, Writes) = (0, 0);

    public ObjectStorageLimits Limits => _inner.Limits;

    public Task<bool> ExistsAsync(string key, CancellationToken ct = default)
    {
        Reads++;
        return _inner.ExistsAsync(key, ct);
    }

    public Task<ObjectMetadata?> GetMetadataAsync(string key, CancellationToken ct = default)
    {
        Reads++;
        return _inner.GetMetadataAsync(key, ct);
    }

    public Task<byte[]?> GetBytesAsync(string key, CancellationToken ct = default)
    {
        Reads++;
        return _inner.GetBytesAsync(key, ct);
    }

    public Task<Stream?> OpenReadAsync(string key, CancellationToken ct = default)
    {
        Reads++;
        return _inner.OpenReadAsync(key, ct);
    }

    public Task PutBytesAsync(string key, ReadOnlyMemory<byte> data, PutOptions? options = null,
        CancellationToken ct = default)
    {
        Writes++;
        return _inner.PutBytesAsync(key, data, options, ct);
    }

    public Task PutStreamAsync(string key, Stream source, long? sizeHint = null, PutOptions? options = null,
        CancellationToken ct = default)
    {
        Writes++;
        return _inner.PutStreamAsync(key, source, sizeHint, options, ct);
    }

    public Task<bool> DeleteAsync(string key, CancellationToken ct = default)
    {
        Writes++;
        return _inner.DeleteAsync(key, ct);
    }

    public async IAsyncEnumerable<string> ListKeysAsync(
        string? keyPrefix = null, [EnumeratorCancellation] CancellationToken ct = default)
    {
        Reads++;
        await foreach (var key in _inner.ListKeysAsync(keyPrefix, ct)) yield return key;
    }
}
