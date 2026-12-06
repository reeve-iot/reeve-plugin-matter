using System.Text.RegularExpressions;
using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Reeve.PluginAbstractions;
using Reeve.PluginAbstractions.Actions;
using Reeve.PluginAbstractions.Configuration;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterViewDeviceNameTests
{
    private const string StepIntro = "share-device-intro";
    private const string FieldNodeId = "NodeId";

    [Fact]
    public async Task TheStatusTableNamesEveryCommissionedDevice()
    {
        var plugin = BuildPlugin();
        await SeedNodeAsync(plugin, 555UL, "Device One");
        await SeedNodeAsync(plugin, 666UL, "Device Two");

        var payload = (await plugin.BuildViewAsync("status", CancellationToken.None))!.Payload;

        payload.Should().Contain("Device One").And.Contain("Device Two");
        payload.Should().Contain("| Device |", "the name needs a column of its own, not a footnote");
    }

    [Fact]
    public async Task AnUnnamedDeviceStillGetsARowRatherThanABlank()
    {
        var plugin = BuildPlugin();
        await SeedNodeAsync(plugin, 777UL, label: null);

        var payload = (await plugin.BuildViewAsync("status", CancellationToken.None))!.Payload;

        payload.Should().Contain("777");
        payload.Should().Contain("Matter Device 777", "an unnamed node is still identifiable at a glance");
        payload.Should().Contain("0x1234").And.Contain("0x5678",
            "the vendor and product stay on the row; the name is added beside them, not instead of them");
    }

    [Fact]
    public async Task TwoDevicesOfOneVendorAreToldApartByNameNotByAProductDigit()
    {
        var plugin = BuildPlugin();
        await SeedNodeAsync(plugin, 12345678901234567890UL, "Device One", productId: 0x3003);
        await SeedNodeAsync(plugin, 12345678909876543210UL, "Device Two", productId: 0x3013);

        var payload = (await plugin.BuildViewAsync("status", CancellationToken.None))!.Payload;

        payload.Should().MatchRegex(@"Device One[^\n]*12345678901234567890");
        payload.Should().MatchRegex(@"Device Two[^\n]*12345678909876543210");
    }

    [Fact]
    public async Task ANameCarryingAPipeDoesNotShiftTheColumns()
    {
        var plugin = BuildPlugin();
        await SeedNodeAsync(plugin, 888UL, "Device | One");

        var lines = (await plugin.BuildViewAsync("status", CancellationToken.None))!.Payload.Split('\n');

        var header = lines.Single(l => l.StartsWith("| Device |", StringComparison.Ordinal));
        var row = lines.Single(l => l.Contains("`888`", StringComparison.Ordinal));
        Separators(row).Should().Be(Separators(header),
            "the row has to hold as many cells as the header names");
    }

    private static int Separators(string row) => TablePatterns.UnescapedPipe().Count(row);

    [Fact]
    public async Task TheEscapeIsWhatKeepsThePipeOutOfTheColumnCount()
    {
        var plugin = BuildPlugin();
        await SeedNodeAsync(plugin, 888UL, "Device | One");

        var payload = (await plugin.BuildViewAsync("status", CancellationToken.None))!.Payload;

        payload.Should().Contain(@"Device \| One", "the operator's name survives, escaped rather than cut");
    }

    [Fact]
    public async Task TheSharePickerIsASelectAndDoesNotReciteTheFabric()
    {
        var plugin = BuildPlugin();
        await SeedNodeAsync(plugin, 11111111111111111111UL, "Device One");
        await SeedNodeAsync(plugin, 12222222222222222222UL, "Device Two");
        var flow = new MatterShareDeviceActionFlow(plugin);

        var result = await flow.SubmitAsync(StepIntro, new Dictionary<string, object?>(), BuildContext(), CancellationToken.None);

        var field = result.Should().BeOfType<ConfigFlowResult.NextStep>().Subject
            .Step.Fields!.Single(f => f.Name == FieldNodeId);
        field.Description.Should().NotBeNull();
        field.Description.Should().NotContain("11111111111111111111",
            "a wall of node ids in a form field is what made this unreadable");
        field.Description.Should().NotContain("vendor 0x");
        field.Type.Should().Be(PluginConfigFieldType.Select);
        field.Options!.Select(o => o.Label).Should().Contain("Device One (11111111111111111111)");
    }

    private static async Task SeedNodeAsync(
        MatterPlugin plugin, ulong nodeId, string? label, ushort productId = 0x5678) =>
        await plugin.FabricStore.SaveNodeAsync(new StoredNode(
            Guid.NewGuid(), nodeId, 0x1234, productId, 0x0100u, null, DateTimeOffset.UtcNow,
            UniqueId: null, Label: label));

    private static InstanceActionContext BuildContext()
    {
        var host = Substitute.For<IPluginHostServices>();
        host.Logger.Returns(NullLogger.Instance);
        host.AuditSink.Returns(Substitute.For<IPluginAuditSink>());
        host.WithObjectStorage(new FakeObjectStorage());
        return new InstanceActionContext
        {
            FlowId = "test-flow-id",
            UserId = Guid.NewGuid(),
            PluginInstanceId = Guid.NewGuid(),
            ActionId = "share-device",
            PriorStepAnswers = new Dictionary<string, IReadOnlyDictionary<string, object?>>(),
            HostServices = host,
        };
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
