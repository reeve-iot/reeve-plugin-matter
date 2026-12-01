using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Authentication;
using System.Text;
using System.Text.Json.Nodes;
using AwesomeAssertions;
using Reeve.PluginAbstractions;
using Reeve.Plugins.Matter.VendorPacks;
using Xunit;

namespace Reeve.Plugins.Matter.Tests.VendorPacks;

public sealed class VendorPackFetcherTests
{
    private static VendorPackFetcher Fetcher(StubHttpHandler handler, TimeSpan? request = null, TimeSpan? fetch = null) =>
        new(new HttpClient(handler), request, fetch);

    private static VendorPackFetchResult.Failed Failure(VendorPackFetchResult result) =>
        result.Should().BeOfType<VendorPackFetchResult.Failed>().Subject;

    [Fact]
    public async Task A_manifest_and_its_relative_zap_files_are_fetched()
    {
        var handler = new StubHttpHandler().ServeAcme();

        var result = await Fetcher(handler).FetchAsync(AcmePack.Url, etag: null, CancellationToken.None);

        var fetched = result.Should().BeOfType<VendorPackFetchResult.Fetched>().Subject;
        fetched.ETag.Should().Be("\"v1\"");
        fetched.Warnings.Should().BeEmpty();
        fetched.Bundle.Zap.Keys.Should().Equal("acme-effects.xml", "acme-info.xml");
        fetched.Bundle.Manifest.Should().Be(AcmePack.Manifest);
        handler.Requests.Select(r => r.RequestUri!.ToString()).Should().BeEquivalentTo(
            "http://packs.test/acme/pack.json", "http://packs.test/acme/acme-info.xml",
            "http://packs.test/acme/acme-effects.xml");
    }

    [Fact]
    public async Task A_matching_etag_is_not_modified()
    {
        var handler = new StubHttpHandler().ServeAcme();

        var result = await Fetcher(handler).FetchAsync(AcmePack.Url, "\"v1\"", CancellationToken.None);

        result.Should().BeOfType<VendorPackFetchResult.NotModified>();
        handler.Requests.Should().ContainSingle("the ZAP files are not fetched when the manifest did not change");
    }

    [Fact]
    public async Task A_404_is_a_failure_naming_the_status()
    {
        var result = await Fetcher(new StubHttpHandler()).FetchAsync(AcmePack.Url, null, CancellationToken.None);

        var failed = Failure(result);
        failed.Error.Should().Contain("404");
        failed.Locator.Should().Be("pack.json");
        failed.ToIssue("acme").Level.Should().Be(VendorPackIssueLevel.Fetch);
    }

    [Theory]
    [InlineData(HttpStatusCode.Found)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.NotModified)]
    public async Task Any_other_non_success_status_is_a_failure_naming_it(HttpStatusCode status)
    {
        var handler = new StubHttpHandler().Route(AcmePack.Url, _ => new HttpResponseMessage(status));

        var result = await Fetcher(handler).FetchAsync(AcmePack.Url, null, CancellationToken.None);

        Failure(result).Error.Should().Contain(((int)status).ToString());
    }

    [Fact]
    public async Task A_missing_zap_file_is_located_at_that_file()
    {
        var handler = new StubHttpHandler().ServeAcme()
            .Route("http://packs.test/acme/acme-effects.xml", _ => new HttpResponseMessage(HttpStatusCode.NotFound));

        var failed = Failure(await Fetcher(handler).FetchAsync(AcmePack.Url, null, CancellationToken.None));

        failed.Locator.Should().Be("acme-effects.xml");
        failed.Error.Should().Contain("acme-effects.xml").And.Contain("404");
        failed.ToIssue("acme").Should().Be(
            new VendorPackIssue(VendorPackIssueLevel.Fetch, "acme", "acme-effects.xml", failed.Error));
    }

    [Fact]
    public async Task An_invalid_https_certificate_is_a_failure_that_says_so()
    {
        var handler = new StubHttpHandler
        {
            Throw = new HttpRequestException("ssl", new AuthenticationException("remote certificate is invalid")),
        };

        var result = await Fetcher(handler).FetchAsync("https://packs.test/acme/pack.json", null, CancellationToken.None);

        result.Should().BeOfType<VendorPackFetchResult.Failed>().Which.Error.Should().Contain("certificate");
    }

    [Theory]
    [InlineData("egress")]
    [InlineData("io")]
    [InlineData("unexpected")]
    public async Task Any_other_transport_fault_is_a_failure_not_an_exception(string kind)
    {
        var handler = new StubHttpHandler
        {
            Throw = kind switch
            {
                "egress" => new PluginEgressNotAllowedException("packs.test"),
                "io" => new IOException("connection reset"),
                _ => new InvalidOperationException("boom"),
            },
        };

        var result = await Fetcher(handler).FetchAsync(AcmePack.Url, null, CancellationToken.None);

        Failure(result).Locator.Should().Be("pack.json");
    }

    [Theory]
    [InlineData("../evil.xml")]
    [InlineData("a/../../evil.xml")]
    [InlineData("/evil.xml")]
    [InlineData("//evil.test/evil.xml")]
    [InlineData("http://evil.test/evil.xml")]
    [InlineData("a\\..\\..\\evil.xml")]
    [InlineData("%2e%2e/evil.xml")]
    [InlineData(".")]
    [InlineData("./")]
    [InlineData("a/")]
    [InlineData("a/.")]
    public async Task A_zap_path_that_leaves_the_manifest_directory_is_refused(string path)
    {
        var manifest = AcmePack.ManifestWith(m => m["zap"] = new JsonArray(path));
        var handler = new StubHttpHandler().Serve(AcmePack.Url, manifest);

        var result = await Fetcher(handler).FetchAsync(AcmePack.Url, null, CancellationToken.None);

        Failure(result).ToIssue("acme").Level.Should().Be(VendorPackIssueLevel.Manifest);
        handler.Requests.Should().ContainSingle();
    }

    [Fact]
    public async Task Two_zap_entries_naming_one_file_are_a_located_manifest_fault()
    {
        var manifest = AcmePack.ManifestWith(m => m["zap"] = new JsonArray("acme-info.xml", "./acme-info.xml", "acme-effects.xml"));
        var handler = new StubHttpHandler().ServeAcme().Serve(AcmePack.Url, manifest);

        var failed = Failure(await Fetcher(handler).FetchAsync(AcmePack.Url, null, CancellationToken.None));

        failed.Locator.Should().Be("./acme-info.xml");
        failed.Error.Should().Contain("acme-info.xml");
        failed.ToIssue("acme").Level.Should().Be(VendorPackIssueLevel.Manifest);
        handler.Requests.Should().ContainSingle();
    }

    [Theory]
    [InlineData("../evil.xml")]
    [InlineData("a/../../evil.xml")]
    [InlineData("/evil.xml")]
    [InlineData("//evil.test/evil.xml")]
    [InlineData("http://evil.test/evil.xml")]
    [InlineData("a\\..\\..\\evil.xml")]
    [InlineData("%2e%2e/evil.xml")]
    [InlineData("x.xml?token=1")]
    [InlineData("x.xml#top")]
    [InlineData("x .xml")]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("./")]
    [InlineData("a/..")]
    [InlineData("a/")]
    [InlineData("a/.")]
    [InlineData("x.xml;type=a")]
    [InlineData("a;b/x.xml")]
    [InlineData("x.xml?")]
    [InlineData("x.xml#")]
    [InlineData("//user@packs.test/acme/x.xml")]
    public void The_resolver_alone_refuses_whatever_escapes_the_pack_base(string path)
    {
        VendorPackFetcher.Resolve(new Uri("http://packs.test/acme/pack.json?v=2"), path).Should().BeNull();
    }

    [Theory]
    [InlineData("acme-info.xml", "http://packs.test/acme/acme-info.xml")]
    [InlineData("zap/acme-info.xml", "http://packs.test/acme/zap/acme-info.xml")]
    [InlineData("./acme-info.xml", "http://packs.test/acme/acme-info.xml")]
    [InlineData("zap/../acme-info.xml", "http://packs.test/acme/acme-info.xml")]
    public void The_resolver_places_a_relative_path_under_the_pack_base(string path, string expected)
    {
        VendorPackFetcher.Resolve(new Uri("http://packs.test/acme/pack.json?v=2"), path)!.ToString().Should().Be(expected);
    }

    [Fact]
    public async Task An_invalid_manifest_is_a_failure_and_fetches_nothing_else()
    {
        var handler = new StubHttpHandler().Serve(AcmePack.Url, AcmePack.ManifestWith(m => m["packFormat"] = 2));

        var failed = Failure(await Fetcher(handler).FetchAsync(AcmePack.Url, null, CancellationToken.None));

        failed.Locator.Should().Be("pack.json");
        failed.Error.Should().Contain("packFormat");
        failed.ToIssue("acme").Should().Be(new VendorPackIssue(VendorPackIssueLevel.Manifest, "acme", "pack.json", failed.Error));
        handler.Requests.Should().ContainSingle();
    }

    [Fact]
    public async Task A_manifest_that_is_not_json_is_a_manifest_fault()
    {
        var handler = new StubHttpHandler().Serve(AcmePack.Url, "{ not json");

        var failed = Failure(await Fetcher(handler).FetchAsync(AcmePack.Url, null, CancellationToken.None));

        failed.ToIssue("acme").Level.Should().Be(VendorPackIssueLevel.Manifest);
    }

    [Fact]
    public async Task An_oversized_file_is_refused()
    {
        var handler = new StubHttpHandler().Serve(AcmePack.Url, new string(' ', VendorPackFetcher.MaxFileBytes + 1));

        var result = await Fetcher(handler).FetchAsync(AcmePack.Url, null, CancellationToken.None);

        result.Should().BeOfType<VendorPackFetchResult.Failed>().Which.Error.Should().Contain("larger");
    }

    [Fact]
    public async Task An_oversized_body_is_cut_off_while_streaming_whatever_its_length()
    {
        var body = new EndlessStream();
        var handler = new StubHttpHandler().Route(AcmePack.Url, _ =>
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(body) });

        var result = await Fetcher(handler).FetchAsync(AcmePack.Url, null, CancellationToken.None);

        Failure(result).Error.Should().Contain("larger");
        body.BytesRead.Should().BeLessThanOrEqualTo(VendorPackFetcher.MaxFileBytes + 1, "reading stops at the cap");
    }

    [Fact]
    public async Task A_declared_length_over_the_cap_is_refused_before_reading()
    {
        var body = new EndlessStream();
        var content = new StreamContent(body);
        content.Headers.ContentLength = VendorPackFetcher.MaxFileBytes + 1;
        var handler = new StubHttpHandler().Route(AcmePack.Url, _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = content });

        var result = await Fetcher(handler).FetchAsync(AcmePack.Url, null, CancellationToken.None);

        Failure(result).Error.Should().Contain("larger");
        body.BytesRead.Should().Be(0);
    }

    [Fact]
    public async Task A_pack_over_the_pack_cap_is_refused_although_every_file_fits()
    {
        string[] names = ["a.xml", "b.xml", "c.xml", "d.xml", "e.xml"];
        var handler = new StubHttpHandler()
            .Serve(AcmePack.Url, AcmePack.ManifestWith(m => m["zap"] = new JsonArray(names.Select(n => (JsonNode)n!).ToArray())));
        foreach (var name in names) handler.Serve("http://packs.test/acme/" + name, new string('a', 900_000));

        var failed = Failure(await Fetcher(handler).FetchAsync(AcmePack.Url, null, CancellationToken.None));

        failed.Locator.Should().Be("e.xml");
        failed.Error.Should().Contain("larger").And.Contain("pack");
    }

    [Theory]
    [InlineData("pack.json", VendorPackIssueLevel.Manifest)]
    [InlineData("acme-info.xml", VendorPackIssueLevel.Fetch)]
    public async Task Invalid_utf8_is_a_failure_not_replacement_characters(string file, VendorPackIssueLevel level)
    {
        var handler = new StubHttpHandler().ServeAcme().Serve("http://packs.test/acme/" + file, [0x3C, 0xC3, 0x28, 0x3E]);

        var failed = Failure(await Fetcher(handler).FetchAsync(AcmePack.Url, null, CancellationToken.None));

        failed.Locator.Should().Be(file);
        failed.Error.Should().Contain("UTF-8");
        failed.ToIssue("acme").Level.Should().Be(level);
    }

    [Fact]
    public async Task A_leading_byte_order_mark_is_accepted_and_dropped()
    {
        static byte[] WithBom(string text) => [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(text)];
        var handler = new StubHttpHandler().ServeAcme()
            .Serve(AcmePack.Url, WithBom(AcmePack.Manifest))
            .Serve("http://packs.test/acme/acme-info.xml", WithBom(AcmePack.InfoXml));

        var result = await Fetcher(handler).FetchAsync(AcmePack.Url, null, CancellationToken.None);

        var bundle = result.Should().BeOfType<VendorPackFetchResult.Fetched>().Subject.Bundle;
        bundle.Manifest.Should().Be(AcmePack.Manifest);
        bundle.Zap["acme-info.xml"].Should().Be(AcmePack.InfoXml);
    }

    [Fact]
    public async Task A_request_that_never_answers_times_out()
    {
        var handler = new StubHttpHandler().Hang(AcmePack.Url);

        var result = await Fetcher(handler, request: TimeSpan.FromMilliseconds(100)).FetchAsync(AcmePack.Url, null, CancellationToken.None);

        var failed = Failure(result);
        failed.Locator.Should().Be("pack.json");
        failed.Error.Should().Contain("did not answer");
    }

    [Fact]
    public async Task A_body_that_stalls_times_out()
    {
        var handler = new StubHttpHandler().Route(AcmePack.Url, _ =>
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new EndlessStream(stall: true)) });

        var result = await Fetcher(handler, request: TimeSpan.FromMilliseconds(100)).FetchAsync(AcmePack.Url, null, CancellationToken.None);

        Failure(result).Error.Should().Contain("did not answer");
    }

    [Fact]
    public async Task The_whole_fetch_has_its_own_budget()
    {
        var handler = new StubHttpHandler().ServeAcme().Hang("http://packs.test/acme/acme-effects.xml");

        var result = await Fetcher(handler, request: TimeSpan.FromSeconds(60), fetch: TimeSpan.FromSeconds(2))
            .FetchAsync(AcmePack.Url, null, CancellationToken.None);

        var failed = Failure(result);
        failed.Locator.Should().Be("acme-effects.xml");
        failed.Error.Should().Contain("took longer");
    }

    [Fact]
    public async Task The_callers_cancellation_is_not_a_fault()
    {
        var handler = new StubHttpHandler().Hang(AcmePack.Url);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        var fetch = () => Fetcher(handler).FetchAsync(AcmePack.Url, null, cts.Token);

        await fetch.Should().ThrowAsync<OperationCanceledException>();
    }

    [Theory]
    [InlineData("headers")]
    [InlineData("body")]
    public async Task The_callers_cancellation_wins_over_a_fault_in_flight(string stage)
    {
        using var cts = new CancellationTokenSource();
        var fault = () => { cts.Cancel(); return new HttpRequestException("connection reset"); };
        var handler = new StubHttpHandler().Route(AcmePack.Url, _ => stage == "headers"
            ? throw fault()
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new FaultingStream(fault)) });

        var fetch = () => Fetcher(handler).FetchAsync(AcmePack.Url, null, cts.Token);

        await fetch.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task Userinfo_in_the_source_is_never_sent()
    {
        var handler = new StubHttpHandler().ServeAcme()
            .Serve("http://packs.test/acme/pack.json?token=query-secret", AcmePack.Manifest, "\"v1\"");

        var result = await Fetcher(handler).FetchAsync(
            "http://user:secret@packs.test/acme/pack.json?token=query-secret", null, CancellationToken.None);

        result.Should().BeOfType<VendorPackFetchResult.Fetched>();
        handler.Requests.Should().HaveCount(3).And.OnlyContain(r =>
            r.RequestUri!.UserInfo.Length == 0 && r.Headers.Authorization == null);
        handler.Requests[0].RequestUri!.Query.Should().Be("?token=query-secret");
    }

    [Fact]
    public async Task A_redirect_from_https_to_http_is_refused()
    {
        var handler = new StubHttpHandler().ServeAcme("https://packs.test/acme/")
            .Route("https://packs.test/acme/pack.json", _ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(AcmePack.Manifest),
                RequestMessage = new HttpRequestMessage(HttpMethod.Get, "http://mirror.packs.test/acme/pack.json"),
            });

        var result = await Fetcher(handler).FetchAsync("https://packs.test/acme/pack.json", null, CancellationToken.None);

        var failed = result.Should().BeOfType<VendorPackFetchResult.Failed>().Which;
        failed.Level.Should().Be(VendorPackIssueLevel.Fetch);
        failed.Error.Should().Contain("pack.json").And.Contain("http://mirror.packs.test/acme/pack.json")
            .And.Contain("refused");
    }

    [Theory]
    [InlineData("http://mirror.packs.test/acme/pack.json")]
    [InlineData("http://packs.test:8080/acme/pack.json")]
    [InlineData("https://packs.test/acme/pack.json")]
    [InlineData("http://user:secret@mirror.packs.test/acme/pack.json?token=secret")]
    public async Task A_manifest_served_from_another_origin_is_noted_without_credentials(string landed)
    {
        var handler = new StubHttpHandler().ServeAcme().Route(AcmePack.Url, _ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(AcmePack.Manifest),
            RequestMessage = new HttpRequestMessage(HttpMethod.Get, landed),
        });

        var result = await Fetcher(handler).FetchAsync(AcmePack.Url, null, CancellationToken.None);

        var warning = result.Should().BeOfType<VendorPackFetchResult.Fetched>().Which.Warnings.Should().ContainSingle().Subject;
        warning.Should().Contain("pack.json").And.Contain("another origin").And.Contain(VendorPackFetcher.SafeUrl(landed))
            .And.NotContain("secret").And.NotContain("token");
    }

    [Theory]
    [InlineData("http://mirror.packs.test/acme/a%20b.json")]
    [InlineData("http://mirror.packs.test/acme/%C3%A9.json")]
    [InlineData("http://mirror.packs.test/acme/pack.json%3Fv=2")]
    public async Task An_escape_in_the_landed_url_keeps_the_url_in_the_warning(string landed)
    {
        var handler = new StubHttpHandler().ServeAcme().Route(AcmePack.Url, _ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(AcmePack.Manifest),
            RequestMessage = new HttpRequestMessage(HttpMethod.Get, landed),
        });

        var result = await Fetcher(handler).FetchAsync(AcmePack.Url, null, CancellationToken.None);

        result.Should().BeOfType<VendorPackFetchResult.Fetched>().Which.Warnings.Should().ContainSingle()
            .Which.Should().Contain(landed).And.NotContain(VendorPackFetcher.UnknownUrl);
    }

    [Theory]
    [InlineData("http://p\u2028s.test/acme/pack.json")]
    [InlineData("http://p\u2066s.test/acme/pack.json")]
    [InlineData("http://p\u200Bs.test/acme/pack.json")]
    public async Task A_redirect_target_the_server_chose_cannot_forge_the_warning(string landed)
    {
        var handler = new StubHttpHandler().ServeAcme().Route(AcmePack.Url, _ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(AcmePack.Manifest),
            RequestMessage = new HttpRequestMessage(HttpMethod.Get, landed),
        });

        var result = await Fetcher(handler).FetchAsync(AcmePack.Url, null, CancellationToken.None);

        var warning = result.Should().BeOfType<VendorPackFetchResult.Fetched>().Which.Warnings.Should().ContainSingle().Subject;
        Forges(warning).Should().BeFalse();
    }

    [Fact]
    public async Task A_redirect_within_the_origin_is_not_noted()
    {
        var handler = new StubHttpHandler().ServeAcme().Route(AcmePack.Url, _ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(AcmePack.Manifest),
            RequestMessage = new HttpRequestMessage(HttpMethod.Get, "http://PACKS.test:80/acme/v2/pack.json"),
        });

        var result = await Fetcher(handler).FetchAsync(AcmePack.Url, null, CancellationToken.None);

        result.Should().BeOfType<VendorPackFetchResult.Fetched>().Which.Warnings.Should().BeEmpty();
        handler.Requests.Select(r => r.RequestUri!.ToString()).Should().Contain("http://packs.test/acme/acme-info.xml",
            "ZAP paths resolve against the configured URL, not the redirected one");
    }

    [Theory]
    [InlineData("\"a\u202Ebc\"")]
    [InlineData("\"a\u0001bc\"")]
    [InlineData("\"a bc\"")]
    [InlineData("\"a\u00E9bc\"")]
    [InlineData("\"a\u2028bc\"")]
    public async Task An_etag_that_is_not_an_entity_tag_is_not_kept(string etag)
    {
        var handler = new StubHttpHandler().ServeAcme().Route(AcmePack.Url, _ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(AcmePack.Manifest) };
            response.Headers.TryAddWithoutValidation("ETag", etag);
            return response;
        });

        var result = await Fetcher(handler).FetchAsync(AcmePack.Url, null, CancellationToken.None);

        result.Should().BeOfType<VendorPackFetchResult.Fetched>().Which.ETag.Should().BeNull();
    }

    [Theory]
    [InlineData("\"v1\"")]
    [InlineData("W/\"v1\"")]
    [InlineData("\"\"")]
    public async Task An_entity_tag_the_protocol_allows_is_kept(string etag)
    {
        var handler = new StubHttpHandler().ServeAcme().Route(AcmePack.Url, _ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(AcmePack.Manifest) };
            response.Headers.TryAddWithoutValidation("ETag", etag);
            return response;
        });

        var result = await Fetcher(handler).FetchAsync(AcmePack.Url, null, CancellationToken.None);

        result.Should().BeOfType<VendorPackFetchResult.Fetched>().Which.ETag.Should().Be(etag);
    }

    [Theory]
    [InlineData("\"a\rb\"")]
    [InlineData("\"a\u202Eb\"")]
    [InlineData("no-quotes")]
    public async Task An_etag_that_is_not_an_entity_tag_is_never_sent_back_as_a_condition(string etag)
    {
        var handler = new StubHttpHandler().ServeAcme(etag: null);

        var result = await Fetcher(handler).FetchAsync(AcmePack.Url, etag, CancellationToken.None);

        result.Should().BeOfType<VendorPackFetchResult.Fetched>();
        handler.Requests[0].Headers.Contains("If-None-Match").Should().BeFalse();
    }

    [Fact]
    public async Task An_oversized_etag_is_not_kept()
    {
        var handler = new StubHttpHandler().ServeAcme().Route(AcmePack.Url, _ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(AcmePack.Manifest) };
            response.Headers.ETag = new EntityTagHeaderValue("\"" + new string('e', 300) + "\"");
            return response;
        });

        var result = await Fetcher(handler).FetchAsync(AcmePack.Url, null, CancellationToken.None);

        result.Should().BeOfType<VendorPackFetchResult.Fetched>().Which.ETag.Should().BeNull();
    }

    [Fact]
    public async Task A_message_is_bounded_and_hides_userinfo()
    {
        const string echoed = "http://user:secret@mirror.packs.test/acme/pack.json";
        var handler = new StubHttpHandler { Throw = new HttpRequestException($"refused {echoed}\r\n{new string('x', 5000)}") };

        var failed = Failure(await Fetcher(handler).FetchAsync(AcmePack.Url, null, CancellationToken.None));

        failed.Error.Should().NotContain("secret").And.Contain("\r\n", "the one renderer escapes it, not this hop");
        failed.Error.Count(c => c == 'x').Should().BeLessThan(VendorPackFetcher.MaxMessageChars);
        failed.Error.Should().EndWith("…");
    }

    [Fact]
    public async Task A_withheld_message_is_bounded_whatever_the_server_sent()
    {
        const string url = "http://packs.test/acme/pack.json?token=n0tarealtoken";
        var handler = new StubHttpHandler { Throw = new HttpRequestException(new string('x', 5000)) };

        var failed = Failure(await Fetcher(handler).FetchAsync(url, null, CancellationToken.None));

        failed.Error.Should().Be(VendorPackFetcher.Withheld);
        failed.Error.Length.Should().BeLessThan(VendorPackFetcher.MaxMessageChars);
    }

    [Theory]
    [InlineData("x")]
    [InlineData("\u202E")]
    [InlineData("\U0001D173")]
    public async Task A_message_is_bounded_in_the_characters_it_ends_up_with(string character)
    {
        var handler = new StubHttpHandler { Throw = new IOException(string.Concat(Enumerable.Repeat(character, 400))) };

        var failed = Failure(await Fetcher(handler).FetchAsync(AcmePack.Url, null, CancellationToken.None));

        failed.Error.Length.Should().BeLessThanOrEqualTo(VendorPackFetcher.MaxMessageChars + 1);
        failed.Error.Should().EndWith("\u2026");
    }

    [Fact]
    public async Task A_cancellation_that_is_neither_timeout_is_not_reported_as_one()
    {
        var handler = new StubHttpHandler { Throw = new OperationCanceledException("internal") };

        var failed = Failure(await Fetcher(handler).FetchAsync(AcmePack.Url, null, CancellationToken.None));

        failed.Locator.Should().Be("pack.json");
        failed.Error.Should().NotContain("did not answer").And.NotContain("took longer").And.Contain("internal");
    }

    [Theory]
    [InlineData("\u2028")]
    [InlineData("\u2029")]
    [InlineData("\u202E")]
    public async Task A_message_hands_a_separator_or_a_bidi_control_on_for_the_view_to_escape(string character)
    {
        var handler = new StubHttpHandler { Throw = new IOException($"reset{character}forged line") };

        var failed = Failure(await Fetcher(handler).FetchAsync(AcmePack.Url, null, CancellationToken.None));

        failed.Error.Should().Contain(character).And.NotContain("\\u",
            "the registry escapes this once; a second escape here doubles it and eats the budget");
    }

    [Theory]
    [InlineData("")]
    [InlineData("a")]
    [InlineData("s")]
    [InlineData("pack")]
    [InlineData("hunter2")]
    [InlineData("p%40ss2")]
    public async Task The_configured_password_never_shapes_the_message(string password)
    {
        var url = $"http://user:{password}@packs.test/acme/pack.json";
        var handler = new StubHttpHandler { Throw = new HttpRequestException("cannot reach packs.test: name not resolved") };

        var failed = Failure(await Fetcher(handler).FetchAsync(url, null, CancellationToken.None));

        failed.Error.Should().Be(VendorPackFetcher.Withheld,
            "a source that carries a credential publishes none of the words a failure brings back");
    }

    [Theory]
    [InlineData("http://user:secret@mirror.packs.test/x/pack.json")]
    [InlineData("https://u:p%40ss2@mirror.packs.test/x/pack.json")]
    public async Task A_credential_a_message_brings_along_is_redacted_whoever_it_belongs_to(string echoed)
    {
        var handler = new StubHttpHandler { Throw = new HttpRequestException($"refused by {echoed}") };

        var failed = Failure(await Fetcher(handler).FetchAsync(AcmePack.Url, null, CancellationToken.None));

        failed.Error.Should().Contain("//***@").And.NotContain("secret").And.NotContain("p%40ss2");
    }

    [Theory]
    [InlineData("http://user:secret@packs.test/acme/pack.json", "http://packs.test/acme/pack.json")]
    [InlineData("https://packs.test:8443/acme/pack.json?token=secret#frag", "https://packs.test:8443/acme/pack.json")]
    [InlineData("http://packs.test/acme/pack.json", "http://packs.test/acme/pack.json")]
    public void A_url_in_a_message_is_its_origin_and_path(string url, string expected)
    {
        VendorPackFetcher.SafeUrl(url).Should().Be(expected);
    }

    [Theory]
    [InlineData("http://packs.test/acme/a b.json", "http://packs.test/acme/a%20b.json")]
    [InlineData("http://packs.test/acme/%zz.json", "http://packs.test/acme/%25zz.json")]
    public async Task A_url_the_fetch_accepts_is_one_a_message_can_name(string url, string expected)
    {
        var handler = new StubHttpHandler { Throw = new HttpRequestException("refused") };

        var failed = Failure(await Fetcher(handler).FetchAsync(url, null, CancellationToken.None));

        failed.Locator.Should().Be(VendorPackFetcher.ManifestLocator, "this URL is fetched, not refused");
        VendorPackFetcher.SafeUrl(url).Should().Be(expected);
    }

    [Fact]
    public async Task A_url_the_name_can_now_spell_still_withholds_the_credential_it_carries()
    {
        var handler = new StubHttpHandler { Throw = new HttpRequestException("refused") };

        var failed = Failure(await Fetcher(handler)
            .FetchAsync("http://packs.test/acme/a b.json?token=n0tarealtoken", null, CancellationToken.None));

        failed.Error.Should().Be(VendorPackFetcher.Withheld);
    }

    [Theory]
    [InlineData("http://user:p@ss@packs.test/x")]
    [InlineData("http:\\\\user:secret@packs.test\\x")]
    [InlineData("user:secret@packs.test/x")]
    [InlineData("ftp://packs.test/x?token=secret")]
    [InlineData("ftp://user:secret@packs.test/x")]
    [InlineData("not a url //user:secret@packs.test/\a")]
    [InlineData("http://packs.test/x?token=secret")]
    [InlineData("https://packs.test/x#token=secret")]
    [InlineData("//user:secret@packs.test/x")]
    [InlineData("")]
    public void A_hostile_url_leaves_no_credential_fragment(string url)
    {
        var safe = VendorPackFetcher.SafeUrl(url);

        safe.Should().NotContain("secret").And.NotContain("ss@").And.NotContain("token").And.NotContain("user")
            .And.NotContain("\a");
    }

    [Fact]
    public void No_code_point_a_url_can_carry_shapes_the_line_that_shows_it()
    {
        var positions = new (string Where, Func<string, string> Url)[]
        {
            ("host", c => $"http://p{c}s.test/acme/pack.json"),
            ("path", c => $"http://packs.test/acme/p{c}k.json"),
            ("query", c => $"http://packs.test/acme/pack.json?a=b{c}c"),
            ("fragment", c => $"http://packs.test/acme/pack.json#f{c}g"),
        };
        var forged = new List<string>();
        foreach (var (where, url) in positions)
        {
            for (var point = 0; point <= 0xFFFF; point++)
            {
                if (point is >= 0xD800 and <= 0xDFFF) continue;
                var safe = VendorPackFetcher.SafeUrl(url(char.ConvertFromUtf32(point)));
                if (Forges(safe)) forged.Add($"{where} U+{point:X4}");
            }
        }

        forged.Should().BeEmpty();
    }

    private static bool Forges(string text) =>
        text.EnumerateRunes().Any(r => Rune.GetUnicodeCategory(r)
            is UnicodeCategory.Control or UnicodeCategory.Format
            or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator);

    [Theory]
    [InlineData("ftp://packs.test/pack.json")]
    [InlineData("not a url")]
    [InlineData("")]
    public async Task Only_http_and_https_are_fetched_and_anything_else_is_a_permanent_source_fault(string url)
    {
        var handler = new StubHttpHandler();

        var failed = Failure(await Fetcher(handler).FetchAsync(url, null, CancellationToken.None));

        failed.Locator.Should().Be(VendorPackFetcher.SourceLocator);
        failed.ToIssue("acme").Level.Should().Be(VendorPackIssueLevel.Source,
            "no retry can turn this URL into a fetchable one; only an edit to the configured source can");
        handler.Requests.Should().BeEmpty();
    }

    [Fact]
    public void An_unset_level_reads_as_retryable_rather_than_permanent()
    {
        default(VendorPackIssueLevel).Should().Be(VendorPackIssueLevel.Fetch);
    }

    [Theory]
    [InlineData("ftp://user:n0trealpw@packs.test/acme/pack.json", "userinfo on a URL that does not parse as http(s)")]
    [InlineData("ftp://packs.test/acme/pack.json?token=n0tarealtoken", "a query on a URL that does not parse as http(s)")]
    public async Task The_not_an_http_url_exit_withholds_a_credentialed_source(string url, string shape)
    {
        var handler = new StubHttpHandler();

        var failed = Failure(await Fetcher(handler).FetchAsync(url, null, CancellationToken.None));

        failed.Error.Should().Be(VendorPackFetcher.Withheld,
            $"{shape} is a credential the parsed check never sees, so only the fallback can withhold for it");
        failed.Locator.Should().Be(VendorPackFetcher.SourceLocator);
        handler.Requests.Should().BeEmpty();
    }

    [Theory]
    [InlineData("http://packs.test/acme/pack.json?token=n0tarealtoken")]
    [InlineData("http://user:n0trealpw@packs.test/acme/pack.json")]
    public async Task The_fetch_fault_exit_withholds_a_credentialed_source(string url)
    {
        var failed = Failure(await Fetcher(new StubHttpHandler()).FetchAsync(url, null, CancellationToken.None));

        failed.Error.Should().Be(VendorPackFetcher.Withheld);
        failed.Error.Should().NotContain("404", "the status answers a request that carried the credential");
    }

    [Fact]
    public async Task A_zap_path_the_manifest_chose_reaches_the_fault_message()
    {
        const string chosen = "n0tarealtoken.xml";
        var manifest = AcmePack.ManifestWith(o => o["zap"] = new JsonArray(chosen));
        var handler = new StubHttpHandler().Serve(AcmePack.Url, manifest)
            .Serve($"{AcmePack.Url}?token=n0tarealtoken", manifest);

        var plain = Failure(await Fetcher(handler).FetchAsync(AcmePack.Url, null, CancellationToken.None));
        var credentialed = Failure(await Fetcher(handler)
            .FetchAsync($"{AcmePack.Url}?token=n0tarealtoken", null, CancellationToken.None));

        plain.Error.Should().Contain(chosen, "the locator a fault names is a path the served manifest chose");
        credentialed.Error.Should().Be(VendorPackFetcher.Withheld);
    }

    [Fact]
    public async Task A_manifest_key_the_server_chose_reaches_the_fault_message()
    {
        const string chosen = "n0tarealtoken";
        var manifest = AcmePack.ManifestWith(o => o[chosen] = "x");
        var handler = new StubHttpHandler().Serve(AcmePack.Url, manifest)
            .Serve($"{AcmePack.Url}?token=n0tarealtoken", manifest);

        var plain = Failure(await Fetcher(handler).FetchAsync(AcmePack.Url, null, CancellationToken.None));
        var credentialed = Failure(await Fetcher(handler)
            .FetchAsync($"{AcmePack.Url}?token=n0tarealtoken", null, CancellationToken.None));

        plain.Error.Should().Contain($"unknown key '{chosen}'");
        credentialed.Error.Should().Be(VendorPackFetcher.Withheld);
    }

    [Theory]
    [InlineData("http://packs.test/acme/pack.json?v=2")]
    [InlineData("http://packs.test/acme/pack.json?channel=stable")]
    public async Task An_innocent_query_costs_the_source_its_diagnostics(string url)
    {
        var failed = Failure(await Fetcher(new StubHttpHandler()).FetchAsync(url, null, CancellationToken.None));

        failed.Error.Should().Be(VendorPackFetcher.Withheld,
            "no rule reading the URL alone can tell a cache-buster from a presigned signature");
    }

    [Theory]
    [InlineData("packs.test/acme/pack.json?token=n0tarealtoken", true)]
    [InlineData("user:n0trealpw@packs.test/acme/pack.json", true)]
    [InlineData("ftp://packs.test/acme/pack.json?token=n0tarealtoken", true)]
    [InlineData("ftp://user:n0trealpw@packs.test/acme/pack.json", true)]
    [InlineData("not a url", false)]
    [InlineData("packs.test/acme/pack.json", false)]
    public void A_url_the_parsed_check_cannot_read_falls_back_to_the_marks_a_credential_leaves(string url, bool carries)
    {
        VendorPackFetcher.CarriesCredential(url).Should().Be(carries);
    }
}
