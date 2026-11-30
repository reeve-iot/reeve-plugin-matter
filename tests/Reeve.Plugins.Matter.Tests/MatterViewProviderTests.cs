using System.Collections.Concurrent;
using System.Reflection;
using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Reeve.Adapters.Protocol;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;
using Reeve.PluginAbstractions.Navigation;
using Reeve.PluginAbstractions.Diagnostics;
using Reeve.PluginAbstractions.Views;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterViewProviderTests
{
    [Fact]
    public void Views_DeclareStatusView_WithLabel()
    {
        var plugin = BuildPlugin();

        var view = plugin.Views.Should().ContainSingle(v => v.ViewId == "status").Subject;
        view.Label.Should().Be("Matter");
    }

    [Fact]
    public async Task DiagnosticsView_ContributesMarkdown_SoThePanelStopsSayingItDoesNot()
    {
        var plugin = BuildPlugin();

        plugin.Should().BeAssignableTo<IPluginDiagnosticsView>();
        var view = await ((IPluginDiagnosticsView)plugin).BuildViewAsync(CancellationToken.None);

        view.Should().NotBeNull();
        view!.ComponentKind.Should().Be("Markdown");
        view.Payload.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task DiagnosticsView_RendersTheSameReportAsTheNavView()
    {
        var plugin = BuildPlugin();

        var nav = await plugin.BuildViewAsync("status", CancellationToken.None);
        var diagnostics = await ((IPluginDiagnosticsView)plugin).BuildViewAsync(CancellationToken.None);

        diagnostics!.Payload.Should().Be(nav!.Payload);
        diagnostics.ComponentKind.Should().Be(nav.ComponentKind);
    }

    [Fact]
    public async Task BuildViewAsync_Status_ReturnsMarkdownContent()
    {
        var plugin = BuildPlugin();

        var content = await plugin.BuildViewAsync("status", CancellationToken.None);

        content.Should().NotBeNull();
        content!.ComponentKind.Should().Be("Markdown");
        content.Payload.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task BuildViewAsync_Status_WithNoFabric_SaysNoFabricYet()
    {
        var plugin = BuildPlugin();

        var content = await plugin.BuildViewAsync("status", CancellationToken.None);

        content!.Payload.Should().ContainEquivalentOf("no fabric", "with no fabric persisted the view must say so");
    }

    [Fact]
    public async Task After_a_fabric_reset_that_keeps_the_device_entries_no_view_claims_a_fabric()
    {
        var plugin = BuildPlugin();
        var fabric = new StoredFabric(Guid.NewGuid(), "home", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        await plugin.FabricStore.SaveFabricAsync(fabric);
        await plugin.FabricStore.SaveNodeAsync(new StoredNode(
            Guid.NewGuid(), NodeId: 0xDEADBEEFUL, VendorId: 0x1234, ProductId: 0x5678, DeviceTypeId: 0x0301U,
            LogicalDeviceId: null, CommissionedAtUtc: DateTimeOffset.UtcNow));
        await plugin.FabricStore.DeleteFabricAsync(fabric.Id);

        var content = await plugin.BuildViewAsync("status", CancellationToken.None);
        var data = await plugin.CollectAsync(CancellationToken.None);

        content!.Payload.Should().Contain("No fabric yet").And.NotContain("- **Label:** Reeve");
        data["fabricId"].Should().BeNull();
    }

    [Fact]
    public async Task BuildViewAsync_Status_ListsCommissionedNodes()
    {
        var plugin = BuildPlugin();

        await plugin.FabricStore.SaveFabricAsync(new StoredFabric(
            Guid.NewGuid(), "home", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));

        await plugin.FabricStore.SaveNodeAsync(new StoredNode(
            Guid.NewGuid(),
            NodeId: 0xDEADBEEFUL,
            VendorId: 0x1234,
            ProductId: 0x5678,
            DeviceTypeId: 0x0301U,
            LogicalDeviceId: null,
            CommissionedAtUtc: DateTimeOffset.UtcNow));

        var content = await plugin.BuildViewAsync("status", CancellationToken.None);

        content!.Payload.Should().Contain("- **Label:** Reeve", "the status shows the fabric's real label, not the one the record was seeded with")
            .And.NotContain("home");
        content.Payload.Should().Contain(
            0xDEADBEEFUL.ToString(),
            "the node id must appear in DECIMAL — that is the form the action-flow inputs parse");
        content.Payload.ToLowerInvariant().Should().Contain("deadbeef", "hex must remain alongside it for device labels");
    }

    [Fact]
    public async Task BuildViewAsync_UnknownViewId_ReturnsNull()
    {
        var plugin = BuildPlugin();

        var content = await plugin.BuildViewAsync("does-not-exist", CancellationToken.None);

        content.Should().BeNull("unknown view ids map to a 404 (null content)");
    }

    [Fact]
    public async Task BuildViewAsync_Status_SurfacesControllerAdminEntryPresent_WhenAclHasOurEntry()
    {
        var plugin = BuildPlugin();
        await plugin.FabricStore.SaveFabricAsync(new StoredFabric(
            Guid.NewGuid(), "home", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));
        await plugin.FabricStore.SaveNodeAsync(new StoredNode(
            Guid.NewGuid(), 0xABCUL, 0x1234, 0x5678, 0x0301U, null, DateTimeOffset.UtcNow));

        var aclJson = """{"0":[{"1":5,"2":2,"3":[112233],"254":1}]}""";
        MatterPluginTestSeam.InjectAutoResponder(plugin, command =>
            command.CommandKind == MatterAdapterSessionFrames.CommandKinds.ClusterRead
                ? TestWire.Serialize(new MatterClusterReadResponse(command.CorrelationId, Success: true,
                    MatterAdapterSessionFrames.ReadPayload(command.PayloadJson, MatterProtocolJson.Default.MatterClusterReadRequest)!.NodeId,
                    MatterAdapterSessionFrames.ReadPayload(command.PayloadJson, MatterProtocolJson.Default.MatterClusterReadRequest)!.EndpointId,
                    MatterAdapterSessionFrames.ReadPayload(command.PayloadJson, MatterProtocolJson.Default.MatterClusterReadRequest)!.ClusterId,
                    AttributeValuesJson: aclJson))
                : null);

        var content = await plugin.BuildViewAsync("status", CancellationToken.None);

        content!.Payload.Should().Contain("controller admin entry present: yes",
            "the ACL read consumer must surface that our 112233 admin entry is present");
        content.Payload.Should().Contain("ACL entries: 1", "the ACL entry count must be surfaced");
    }

    [Fact]
    public async Task BuildViewAsync_Status_WarnsControllerAdminEntryMissing_WhenAclLacksOurEntry()
    {
        var plugin = BuildPlugin();
        await plugin.FabricStore.SaveFabricAsync(new StoredFabric(
            Guid.NewGuid(), "home", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));
        await plugin.FabricStore.SaveNodeAsync(new StoredNode(
            Guid.NewGuid(), 0xABCUL, 0x1234, 0x5678, 0x0301U, null, DateTimeOffset.UtcNow));

        var aclJson = """{"0":[{"1":3,"2":2,"3":[999999],"254":2}]}""";
        MatterPluginTestSeam.InjectAutoResponder(plugin, command =>
            command.CommandKind == MatterAdapterSessionFrames.CommandKinds.ClusterRead
                ? TestWire.Serialize(new MatterClusterReadResponse(command.CorrelationId, Success: true,
                    MatterAdapterSessionFrames.ReadPayload(command.PayloadJson, MatterProtocolJson.Default.MatterClusterReadRequest)!.NodeId,
                    MatterAdapterSessionFrames.ReadPayload(command.PayloadJson, MatterProtocolJson.Default.MatterClusterReadRequest)!.EndpointId,
                    MatterAdapterSessionFrames.ReadPayload(command.PayloadJson, MatterProtocolJson.Default.MatterClusterReadRequest)!.ClusterId,
                    AttributeValuesJson: aclJson))
                : null);

        var content = await plugin.BuildViewAsync("status", CancellationToken.None);

        content!.Payload.Should().Contain("controller admin entry present: **no**",
            "a missing controller-admin entry must be flagged as a potential lockout");
    }

    [Fact]
    public void NavigationEntries_ContainStatusEntry_BackedByDeclaredView()
    {
        var plugin = BuildPlugin();

        plugin.NavigationEntries.Should().ContainSingle();
        var entry = plugin.NavigationEntries.Single();
        entry.Label.Should().Be("Matter");
        entry.ViewId.Should().Be("status");

        plugin.Views.Select(v => v.ViewId).Should().Contain(entry.ViewId,
            "every nav entry must target a declared view (no dead links)");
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
