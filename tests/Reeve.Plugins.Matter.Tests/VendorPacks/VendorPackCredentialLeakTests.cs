using System.Text;
using System.Text.RegularExpressions;
using FluentAssertions;
using Reeve.Plugins.Matter.VendorPacks;
using Xunit;
using Xunit.Abstractions;

namespace Reeve.Plugins.Matter.Tests.VendorPacks;

public sealed partial class VendorPackCredentialLeakTests(ITestOutputHelper output)
{
    private const string Secret = "n0tarealtoken";
    private const string Password = "n0trealpw";
    private const string CredentialUrl = $"http://user:{Password}@packs.test/acme/pack.json?token={Secret}";
    private const string PlainUrl = "http://packs.test/acme/pack.json";

    private static IEnumerable<(string Name, string Text)> Shapes()
    {
        yield return ("whole url", $"connecting to {CredentialUrl} failed");
        yield return ("query with a leading question mark", $"the request for ?token={Secret} was rejected");
        yield return ("query without a leading question mark", $"the server rejected token={Secret}");
        yield return ("secret value alone", $"the credential {Secret} is not valid");
        yield return ("percent-encoded url", $"cannot reach {Uri.EscapeDataString(CredentialUrl)}");
        yield return ("whole userinfo", $"401 for user:{Password}");
        yield return ("userinfo password alone", $"the password {Password} was refused");
        yield return ("upper-case url, secret intact", $"GET HTTP://PACKS.TEST/ACME/PACK.JSON?token={Secret} failed");
        yield return ("secret split over a line break", $"token={Secret[..5]}\n{Secret[5..]} was rejected");
        yield return ("secret named twice", $"{Secret} rejected; retry with {Secret}");
        yield return ("url with a fragment", $"redirected to {CredentialUrl}#retry");
        yield return ("url inside a sentence", $"GET {CredentialUrl}: connection reset by peer.");
        yield return ("host and query, no scheme", $"packs.test/acme/pack.json?token={Secret} refused");
        yield return ("query value quoted", $"the parameter token had value \"{Secret}\"");
        yield return ("secret with trailing punctuation", $"token={Secret}, realm=packs");
        yield return ("userinfo without the scheme", $"user:{Password}@packs.test/acme/pack.json?token={Secret}");
    }

    [Fact]
    public async Task No_shape_of_a_credential_reaches_the_log_the_store_or_the_view()
    {
        var table = new StringBuilder("shape | log | stored | view\n");
        var leaks = new List<string>();
        foreach (var (name, text) in Shapes())
        {
            text.Length.Should().BeLessThan(200,
                "a shape the fetcher's bound would cut measures truncation rather than redaction");
            var measured = await ThroughEverySink(CredentialUrl, text);
            var marks = new[] { ("log", measured.Log), ("stored", measured.Stored), ("view", measured.View) }
                .Select(sink => (Sink: sink.Item1, Leaked: Leaks(sink.Item2))).ToArray();
            leaks.AddRange(marks.Where(m => m.Leaked).Select(m => $"{name} -> {m.Sink}"));
            table.Append(name).Append(" | ")
                .AppendJoin(" | ", marks.Select(m => m.Leaked ? "LEAK" : "clean")).Append('\n');
        }

        output.WriteLine(table.ToString());
        leaks.Should().BeEmpty("no shape may publish the credential. Measured table:\n" + table);
    }

    [Theory]
    [InlineData("a")]
    [InlineData("s")]
    [InlineData("sup3rsecretvalue")]
    public async Task A_short_credential_neither_shapes_the_message_nor_garbles_it(string credential)
    {
        const string reference = "http://REFERENCE@packs.test/acme/pack.json?token=REFERENCE";
        const string fault = "the handshake failed and the answer was malformed";
        var url = $"http://{credential}@packs.test/acme/pack.json?token={credential}";

        var measured = await ThroughEverySink(url, fault);
        var control = await ThroughEverySink(reference, fault);

        measured.View.Should().Be(control.View, "text that differs by the credential hands it to whoever diffs it");
        measured.Log.Should().Be(control.Log);
        measured.LastError.Should().Be(control.LastError);
        foreach (var sink in new[] { measured.Log, measured.Stored, measured.View })
            sink.Should().NotContain("***ck.json", "substituting a one-character value garbles every message");
    }

    [Fact]
    public async Task A_source_without_a_credential_still_publishes_what_the_server_said()
    {
        var measured = await ThroughEverySink(PlainUrl, "the host stopped answering");

        measured.Log.Should().Contain("the host stopped answering");
        measured.Stored.Should().Contain("the host stopped answering");
        measured.View.Should().Contain("the host stopped answering");
    }

    private sealed record Sinks(string Log, string Stored, string? LastError, string View);

    private static async Task<Sinks> ThroughEverySink(string url, string fault)
    {
        var log = new LoopLogger();
        var storage = new FakeObjectStorage();
        var http = new StubHttpHandler { Throw = new HttpRequestException(fault) };
        var h = MatterStateHarness.CreateWithVendorPacks(url, http, new LeaseTable().For("a"), storage, logger: log);

        await h.Plugin.RunVendorPackTickAsync(CancellationToken.None);

        var bytes = await storage.GetBytesAsync(VendorPackStore.PointerKey(url));
        var pointer = await new VendorPackStore(storage).GetPointerAsync(url, CancellationToken.None);
        var source = h.Plugin.VendorPacks.Sources.Single();
        var view = string.Join("\n", new[] { source.Url, source.Pointer?.LastError }
            .Concat(source.Issues.Select(i => i.Message))
            .Concat(source.Issues.Select(i => i.Locator)).OfType<string>());
        var lines = InstanceId().Replace(string.Join("\n", log.Messages), "");
        return new Sinks(lines, bytes is null ? "" : Encoding.UTF8.GetString(bytes), pointer?.LastError, view);
    }

    [GeneratedRegex("[0-9a-f]{8}-[0-9a-f-]{27}")] private static partial Regex InstanceId();

    private static bool Leaks(string text) =>
        Spellings(text).Contains(Squeeze(Secret), StringComparison.OrdinalIgnoreCase)
        || Spellings(text).Contains(Squeeze(Password), StringComparison.OrdinalIgnoreCase);

    private static string Spellings(string text)
    {
        var decoded = text;
        try { decoded = Uri.UnescapeDataString(text); }
        catch (UriFormatException) { }
        return Squeeze(decoded);
    }

    private static string Squeeze(string text)
    {
        var flattened = text.Replace("\\n", "", StringComparison.Ordinal)
            .Replace("\\r", "", StringComparison.Ordinal).Replace("\\t", "", StringComparison.Ordinal);
        return new string(flattened.Where(c => !char.IsWhiteSpace(c)).ToArray());
    }
}
