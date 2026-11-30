using AwesomeAssertions;
using NSubstitute;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;
using Reeve.PluginAbstractions.Devices;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterSourceRemovalTests
{
    private const ulong NodeId = 111UL;

    [Fact]
    public async Task A_single_endpoint_node_is_decommissioned_when_its_source_is_removed()
    {
        var (harness, decommissions, _) = await HarnessWithNodeAsync([1]);

        await harness.Plugin.OnSourcesRemovedAsync(Notice(["111:1"], []), CancellationToken.None);

        decommissions.Should().ContainSingle().Which.Should().Be(NodeId);
        (await harness.Plugin.FabricStore.GetNodeAsync(NodeId)).Should().BeNull();
        Audited(harness, "matter.node.removed").Should().ContainSingle().Which.Should().Contain("source_removed");
    }

    [Fact]
    public async Task Removing_one_endpoint_of_several_leaves_the_node_and_removing_the_last_one_decommissions_it()
    {
        var (harness, decommissions, _) = await HarnessWithNodeAsync([1, 2]);

        await harness.Plugin.OnSourcesRemovedAsync(Notice(["111:1"], ["111:2"]), CancellationToken.None);

        decommissions.Should().BeEmpty("the node still has a source in Reeve");
        (await harness.Plugin.FabricStore.GetNodeAsync(NodeId)).Should().NotBeNull();

        await harness.Plugin.OnSourcesRemovedAsync(Notice(["111:2"], []), CancellationToken.None);

        decommissions.Should().ContainSingle();
        (await harness.Plugin.FabricStore.GetNodeAsync(NodeId)).Should().BeNull();
    }

    [Fact]
    public async Task Removing_all_endpoints_of_a_node_in_one_notice_decommissions_it_once()
    {
        var (harness, decommissions, _) = await HarnessWithNodeAsync([1, 2]);

        await harness.Plugin.OnSourcesRemovedAsync(Notice(["111:1", "111:2"], ["222:1"]), CancellationToken.None);

        decommissions.Should().ContainSingle();
    }

    [Fact]
    public async Task Running_the_same_notice_twice_is_safe()
    {
        var (harness, decommissions, _) = await HarnessWithNodeAsync([1]);
        var notice = Notice(["111:1"], []);

        await harness.Plugin.OnSourcesRemovedAsync(notice, CancellationToken.None);
        var again = async () => await harness.Plugin.OnSourcesRemovedAsync(notice, CancellationToken.None);

        await again.Should().NotThrowAsync();
        decommissions.Should().ContainSingle("a node that is already gone is not asked of the adapter again");
        Audited(harness, "matter.node.stays_on_fabric").Should().BeEmpty();
    }

    [Fact]
    public async Task An_unreachable_adapter_is_logged_and_audited_and_nothing_is_persisted()
    {
        var (harness, decommissions, log) = await HarnessWithNodeAsync([1]);
        MatterPluginTestSeam.EndSession(harness.Plugin);
        var keysBefore = ((FakeObjectStorage)harness.Storage).Keys.OrderBy(k => k).ToArray();

        var run = async () => await harness.Plugin.OnSourcesRemovedAsync(Notice(["111:1"], []), CancellationToken.None);

        await run.Should().NotThrowAsync("the host only logs a failed notice");
        decommissions.Should().BeEmpty();
        (await harness.Plugin.FabricStore.GetNodeAsync(NodeId)).Should().NotBeNull("the node is still on the fabric");
        log.Should().Contain(m => m.Contains("stays on the fabric"));
        Audited(harness, "matter.node.stays_on_fabric").Should().ContainSingle().Which.Should().Contain("source_removed");
        ((FakeObjectStorage)harness.Storage).Keys.OrderBy(k => k).Should().Equal(keysBefore,
            "no pending-decommission record is kept");
    }

    [Fact]
    public async Task A_decommission_the_adapter_refuses_leaves_the_node_and_says_so()
    {
        var (harness, _, log) = await HarnessWithNodeAsync([1], decommissionSucceeds: false, errorCode: "decommission_failed");

        await harness.Plugin.OnSourcesRemovedAsync(Notice(["111:1"], []), CancellationToken.None);

        (await harness.Plugin.FabricStore.GetNodeAsync(NodeId)).Should().NotBeNull();
        log.Should().Contain(m => m.Contains("stays on the fabric"));
        Audited(harness, "matter.node.stays_on_fabric").Should().ContainSingle();
    }

    [Fact]
    public async Task A_device_that_does_not_confirm_is_still_dropped_from_the_adapter_and_from_Reeve()
    {
        var (harness, _, _) = await HarnessWithNodeAsync([1], decommissionSucceeds: false, errorCode: "remove_pending");

        await harness.Plugin.OnSourcesRemovedAsync(Notice(["111:1"], []), CancellationToken.None);

        (await harness.Plugin.FabricStore.GetNodeAsync(NodeId)).Should().BeNull(
            "the adapter has already dropped the peer, so keeping a record of it would leave an orphan");
    }

    [Fact]
    public async Task A_node_the_adapter_no_longer_holds_is_cleared_from_Reeve_instead_of_looping()
    {
        var (harness, _, log) = await HarnessWithNodeAsync([1], decommissionSucceeds: false, errorCode: "unknown_node");

        await harness.Plugin.OnSourcesRemovedAsync(Notice(["111:1"], []), CancellationToken.None);

        (await harness.Plugin.FabricStore.GetNodeAsync(NodeId)).Should().BeNull("there is nothing left on the adapter to wait for");
        Audited(harness, "matter.node.removed").Should().ContainSingle();
        Audited(harness, "matter.node.stays_on_fabric").Should().BeEmpty();
        log.Should().NotContain(m => m.Contains("stays on the fabric"));
    }

    [Fact]
    public async Task A_decommission_that_got_no_answer_keeps_the_node_and_the_next_removal_clears_it_once_the_adapter_dropped_it()
    {
        var (harness, _, _) = await HarnessWithNodeAsync([1]);
        MatterPluginTestSeam.InjectAutoResponder(harness.Plugin, _ => null);

        await harness.Plugin.OnSourcesRemovedAsync(Notice(["111:1"], []), CancellationToken.None);

        (await harness.Plugin.FabricStore.GetNodeAsync(NodeId)).Should().NotBeNull("the outcome on the adapter is unknown");
        Audited(harness, "matter.node.stays_on_fabric").Should().ContainSingle();

        MatterPluginTestSeam.InjectAutoResponder(harness.Plugin, command =>
            TestWire.Serialize(new MatterDecommissionResponse(command.CorrelationId, false, NodeId, ErrorCode: "unknown_node")));
        await harness.Plugin.OnSourcesRemovedAsync(Notice(["111:1"], []), CancellationToken.None);

        (await harness.Plugin.FabricStore.GetNodeAsync(NodeId)).Should().BeNull();
        Audited(harness, "matter.node.removed").Should().ContainSingle();
        Audited(harness, "matter.node.stays_on_fabric").Should().ContainSingle("only the first attempt stayed");
    }

    [Fact]
    public async Task A_removed_audit_that_fails_does_not_report_the_node_as_staying_on_the_fabric()
    {
        var (harness, _, log) = await HarnessWithNodeAsync([1]);
        harness.Host.AuditSink.WriteAsync("matter.node.removed", Arg.Any<string>(), Arg.Any<Guid?>(), Arg.Any<Guid?>(),
            Arg.Any<object?>(), Arg.Any<CancellationToken>()).Returns<Task>(_ => throw new InvalidOperationException("audit store down"));

        var run = async () => await harness.Plugin.OnSourcesRemovedAsync(Notice(["111:1"], []), CancellationToken.None);

        await run.Should().NotThrowAsync();
        (await harness.Plugin.FabricStore.GetNodeAsync(NodeId)).Should().BeNull("the node is gone from the adapter and Reeve");
        Audited(harness, "matter.node.stays_on_fabric").Should().BeEmpty();
        log.Should().NotContain(m => m.Contains("stays on the fabric"));
    }

    [Fact]
    public async Task A_local_clean_up_that_fails_after_the_adapter_dropped_the_node_does_not_report_it_as_staying_on_the_fabric()
    {
        var (harness, _, log) = await HarnessWithNodeAsync([1]);
        var failing = Substitute.For<IDeviceEventSink>();
        failing.DeviceRemovedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns<Task>(_ => throw new InvalidOperationException("host down"));
        harness.Host.DeviceEvents.Returns(failing);

        var run = async () => await harness.Plugin.OnSourcesRemovedAsync(Notice(["111:1"], []), CancellationToken.None);

        await run.Should().NotThrowAsync();
        Audited(harness, "matter.node.stays_on_fabric").Should().BeEmpty();
        log.Should().NotContain(m => m.Contains("stays on the fabric"));
    }

    [Fact]
    public async Task Both_audits_name_the_operator_who_removed_the_device()
    {
        var actor = Guid.NewGuid();
        var (harness, _, _) = await HarnessWithNodeAsync([1, 2]);
        await harness.Plugin.FabricStore.SaveNodeAsync(harness.MakeNode(222UL));
        MatterPluginTestSeam.InjectAutoResponder(harness.Plugin, command => TestWire.Serialize(
            new MatterDecommissionResponse(command.CorrelationId,
                MatterAdapterSessionFrames.ReadPayload(command.PayloadJson, MatterProtocolJson.Default.MatterDecommissionRequest)!.NodeId == 222UL,
                0UL, ErrorCode: "decommission_failed")));

        await harness.Plugin.OnSourcesRemovedAsync(
            new DeviceSourcesRemovedNotice(["111:1", "111:2", "222:1"], [], ActorUserId: actor), CancellationToken.None);

        AuditActors(harness, "matter.node.removed").Should().Equal(actor);
        AuditActors(harness, "matter.node.stays_on_fabric").Should().Equal(actor);
    }

    [Fact]
    public async Task A_store_re_emit_after_a_decommission_does_not_recreate_the_source()
    {
        var (harness, _, _) = await HarnessWithNodeAsync([1]);
        await harness.Plugin.OnSourcesRemovedAsync(Notice(["111:1"], []), CancellationToken.None);
        harness.Sink.Discovered.Clear();

        await harness.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);

        harness.Sink.Discovered.Should().NotContain(d => d.SourceId.StartsWith("111:"));
    }

    [Fact]
    public async Task Sources_of_another_plugins_format_are_ignored()
    {
        var (harness, decommissions, _) = await HarnessWithNodeAsync([1]);

        await harness.Plugin.OnSourcesRemovedAsync(Notice(["not-a-matter-source"], []), CancellationToken.None);

        decommissions.Should().BeEmpty();
        (await harness.Plugin.FabricStore.GetNodeAsync(NodeId)).Should().NotBeNull();
    }

    [Fact]
    public void The_dialog_notice_names_the_fabric_for_a_matter_source_and_is_empty_for_anything_else()
    {
        var plugin = MatterStateHarness.Create().Plugin;

        plugin.DescribeSourceRemoval("111:1").Should().Contain("paired again");
        plugin.DescribeSourceRemoval("not-a-matter-source").Should().BeNull();
    }

    private static DeviceSourcesRemovedNotice Notice(string[] removed, string[] remaining) =>
        new(removed, remaining, ActorUserId: Guid.NewGuid());

    private static async Task<(MatterStateHarness Harness, List<ulong> Decommissions, List<string> Log)> HarnessWithNodeAsync(
        ushort[] endpoints, bool decommissionSucceeds = true, string? errorCode = null)
    {
        var log = new List<string>();
        var harness = MatterStateHarness.CreateWithLogger(new CapturingLogger(log));
        await harness.Plugin.FabricStore.SaveNodeAsync(harness.MakeNode(NodeId) with { Endpoints = endpoints });
        var decommissions = new List<ulong>();
        MatterPluginTestSeam.InjectAutoResponder(harness.Plugin, command =>
        {
            if (command.CommandKind != MatterAdapterSessionFrames.CommandKinds.Decommission) return null;
            decommissions.Add(NodeId);
            return TestWire.Serialize(new MatterDecommissionResponse(
                command.CorrelationId, decommissionSucceeds, NodeId, ErrorCode: errorCode, Confirmed: decommissionSucceeds));
        });
        return (harness, decommissions, log);
    }

    private static List<Guid?> AuditActors(MatterStateHarness harness, string action) =>
        harness.Host.AuditSink.ReceivedCalls()
            .Where(c => c.GetMethodInfo().Name == nameof(IPluginAuditSink.WriteAsync) && (string)c.GetArguments()[0]! == action)
            .Select(c => (Guid?)c.GetArguments()[c.GetMethodInfo().GetParameters().Single(p => p.Name == "actorUserId").Position])
            .ToList();

    private static List<string> Audited(MatterStateHarness harness, string action) =>
        harness.Host.AuditSink.ReceivedCalls()
            .Where(c => c.GetMethodInfo().Name == nameof(IPluginAuditSink.WriteAsync) && (string)c.GetArguments()[0]! == action)
            .Select(c => System.Text.Json.JsonSerializer.Serialize(c.GetArguments()[4]))
            .ToList();
}
