using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Reeve.PluginAbstractions;
using Reeve.Plugins.Matter;
using Reeve.Plugins.Matter.VendorPacks;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterEndpointViewTests
{
    [Fact]
    public void ItIsASecondView_NotAnAdditionToTheStatusOne()
    {
        var plugin = BuildPlugin();

        plugin.Views.Select(v => v.ViewId).Should().Contain("endpoints").And.Contain("status");
    }

    [Fact]
    public async Task WithNoNodes_ItSaysSoRatherThanRenderingAnEmptyTable()
    {
        var plugin = BuildPlugin();

        var content = await plugin.BuildViewAsync("endpoints", CancellationToken.None);

        content.Should().NotBeNull();
        content!.ComponentKind.Should().Be("Markdown");
        content.Payload.ToLowerInvariant().Should().Contain("no commissioned");
    }

    [Fact]
    public async Task AnEndpointThatProducedNoDevice_IsStillListed()
    {
        var plugin = await BuildPluginWithTwoEndpointLightShapeAsync();

        var content = await plugin.BuildViewAsync("endpoints", CancellationToken.None);

        content!.Payload.Should().Contain("ep2", "an endpoint that yields no device is still declared by the node");
    }

    [Fact]
    public async Task EachEndpointCarriesItsOutcome_SoNothingToMapReadsDifferentlyFromCouldNotBeRead()
    {
        var plugin = await BuildPluginWithTwoEndpointLightShapeAsync();

        var payload = (await plugin.BuildViewAsync("endpoints", CancellationToken.None))!.Payload;

        payload.Should().Contain(MatterEndpointOutcomes.Device);
        payload.Should().Contain(MatterEndpointOutcomes.Utility);
    }

    [Fact]
    public void Text_a_pack_source_words_cannot_close_the_code_span_it_is_shown_in()
    {
        var source = new VendorPackSourceState("http://packs.test/a`b/TAILMARK.json", null, null, []);
        var packs = new VendorPackView(
            [source], new Dictionary<ulong, VendorNodePlan>(),
            new Dictionary<ulong, IReadOnlyList<VendorPackIssue>>(), new HashSet<(string, string)>(),
            ReceivesReports: true, AdapterStatus: null, RuntimeIssues: 0);

        var payload = MatterEndpointView.Render([], packs);

        payload.Should().Contain("TAILMARK");
        MarkdownProbe.OutsideCodeSpans(payload).Should().NotContain("TAILMARK");
    }

    [Fact]
    public async Task AManufacturerClusterIsNamedWithItsOwner_TakenFromTheClusterIdNotTheDeviceVendor()
    {
        var plugin = await BuildPluginWithTwoEndpointLightShapeAsync();

        var payload = (await plugin.BuildViewAsync("endpoints", CancellationToken.None))!.Payload;

        payload.ToLowerInvariant().Should().Contain("1312fc01");
        payload.ToLowerInvariant().Should().Contain("manufacturer");
    }

    [Fact]
    public async Task AStandardClusterReeveReads_AndOneItDoesNot_AreDistinguished()
    {
        var plugin = await BuildPluginWithTwoEndpointLightShapeAsync();

        var payload = (await plugin.BuildViewAsync("endpoints", CancellationToken.None))!.Payload;

        payload.Should().Contain("standard, mapped");
        payload.Should().Contain("standard, not mapped");
    }

    [Fact]
    public async Task TheDeepDiveListsTheManufacturerElementIds_SoAPackAuthorHasSomethingToEdit()
    {
        var plugin = await BuildPluginWithTwoEndpointLightShapeAsync();

        var payload = (await plugin.BuildViewAsync("endpoints", CancellationToken.None))!.Payload;

        payload.Should().Contain("0x13120001", "the attribute id is what a mapping addresses");
        payload.Should().Contain("0x13120000", "the accepted command id is what a write would invoke");
    }

    [Fact]
    public async Task AnUnmappedManufacturerCluster_IsNamedInOneLine_WithNoPackSkeleton()
    {
        var plugin = await BuildPluginWithTwoEndpointLightShapeAsync();

        var payload = (await plugin.BuildViewAsync("endpoints", CancellationToken.None))!.Payload;

        payload.Should().Contain("No vendor pack maps `0x1312FC01`");
        payload.Should().NotContain("packFormat", "how to write a pack belongs in the docs, not in every view");
        payload.Should().NotContain("<cluster");
    }

    [Fact]
    public async Task NodeCredentialsNeverReachThePayload()
    {
        var plugin = BuildPlugin();
        var creds = new byte[] { 0xDE, 0xAD, 0xBE, 0xEF, 0x01, 0x02, 0x03, 0x04 };
        await plugin.FabricStore.SaveNodeAsync(new StoredNode(
            Guid.NewGuid(), 7UL, 0x1312, 0x0001, 0x010DU, null, DateTimeOffset.UtcNow));

        var payload = (await plugin.BuildViewAsync("endpoints", CancellationToken.None))!.Payload;

        payload.Should().NotContain(Convert.ToBase64String(creds));
        payload.ToLowerInvariant().Should().NotContain("deadbeef");
    }

    [Fact]
    public void AVendorValueWithABacktickAndATagStaysInsideItsCodeSpan()
    {
        var node = new StoredNode(
            Guid.NewGuid(), 6UL, 0x1312, 0x0001, 0x010DU, null, DateTimeOffset.UtcNow,
            Label: "Acme Lamp",
            EndpointStructure:
            [
                new StoredEndpointStructure(
                    2, [], [0x1312FC01], DescriptorRead: true, MatterEndpointOutcomes.Utility,
                    ManufacturerClusters:
                    [
                        new StoredManufacturerCluster(
                            0x1312FC01, [0x13120001], [], [],
                            AttributeValuesJson: "{\"320012289\":\"a`b``c<script>alert(1)</script>\"}"),
                    ]),
            ]);

        var payload = MatterEndpointView.Render([node]);

        var line = payload.Split('\n').Single(l => l.StartsWith("- Values:", StringComparison.Ordinal));
        MarkdownProbe.OutsideCodeSpans(line).Should().Be("- Values: ");
        line.Should().Contain("<script>alert(1)</script>", "inside a code span it is text, not a tag");
    }

    private static async Task<MatterPlugin> BuildPluginWithTwoEndpointLightShapeAsync()
    {
        var plugin = BuildPlugin();

        var structure = new[]
        {
            new StoredEndpointStructure(
                EndpointId: 1,
                DeviceTypes: [0x010D],
                ServerList: [MatterClusterMapper.ClusterOnOff, 0x0004],
                DescriptorRead: true,
                Outcome: MatterEndpointOutcomes.Device),
            new StoredEndpointStructure(
                EndpointId: 2,
                DeviceTypes: [],
                ServerList: [0x1312FC00, 0x1312FC01],
                DescriptorRead: true,
                Outcome: MatterEndpointOutcomes.Utility,
                ManufacturerClusters:
                [
                    new StoredManufacturerCluster(
                        0x1312FC01,
                        AttributeIds: [0x13120001],
                        AcceptedCommandIds: [0x13120000],
                        GeneratedCommandIds: [],
                        AttributeValuesJson: """{"320012289":4}"""),
                ]),
        };

        await plugin.FabricStore.SaveNodeAsync(new StoredNode(
            Guid.NewGuid(), 6UL, 0x1312, 0x0001, 0x010DU, null, DateTimeOffset.UtcNow,
            Label: "Acme Lamp", EndpointStructure: structure));

        return plugin;
    }

    private static MatterPlugin BuildPlugin()
    {
        var auditSink = Substitute.For<IPluginAuditSink>();
        auditSink.WriteAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Guid?>(), Arg.Any<Guid?>(),
            Arg.Any<object?>(), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);

        var host = Substitute.For<IPluginHostServices>();
        host.Logger.Returns(NullLogger.Instance);
        host.AuditSink.Returns(auditSink);
        host.WithObjectStorage(new FakeObjectStorage());

        return new MatterPlugin(
            Guid.NewGuid(),
            new Dictionary<string, string>(),
            host);
    }
}
