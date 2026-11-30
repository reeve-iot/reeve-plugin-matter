using AwesomeAssertions;
using Reeve.Plugins.Matter.Tests.VendorPacks;
using Reeve.PluginAbstractions;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterPluginFactoryTests
{
    [Fact]
    public void Vendor_pack_sources_is_sensitive()
    {
        var field = new MatterPluginFactory().ConfigurationSchema
            .Single(field => field.Name == "VendorPackSources");

        field.Sensitive.Should().BeTrue();
    }

    [Fact]
    public async Task With_no_pack_sources_the_plugin_fetches_nothing_and_runs_without_packs()
    {
        var http = new StubHttpHandler();
        var h = MatterStateHarness.CreateWithVendorPacks("", http, new LeaseTable().For("a"));
        var sender = MatterPluginTestSeam.CommandSender(h.Plugin)!;

        await h.Plugin.StopAsync(CancellationToken.None);
        await h.Plugin.StartAsync(CancellationToken.None, sender);
        for (var i = 0; i < 20; i++)
        {
            h.Time!.Advance(TimeSpan.FromHours(25));
            await Task.Yield();
        }
        await h.Plugin.StopAsync(CancellationToken.None);

        http.Requests.Should().BeEmpty();
        h.Plugin.VendorPacks.Sources.Should().BeEmpty();
    }
}
