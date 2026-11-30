using AwesomeAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Reeve.Adapters.Protocol;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;
using Reeve.PluginAbstractions.Configuration;
using Reeve.PluginAbstractions.Repairs;
using Reeve.Plugins.Matter;
using System.Reflection;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterRepairFlowsTests
{
    [Fact]
    public void RepairFlows_OfferOnlyTheRepairsAnIssueStarts()
    {
        var (flows, _) = BuildRepairFlows();
        flows.RepairFlows.Select(flow => flow.RepairFlowId).Should().BeEquivalentTo(
            ["matter_restart_adapter", "matter_import_thread_network"]);
    }

    [Fact]
    public void RepairFlows_ContainsMatterRestartAdapter()
    {
        var (flows, _) = BuildRepairFlows();
        flows.RepairFlows.Should().Contain(f => f.RepairFlowId == "matter_restart_adapter");
    }

    [Fact]
    public void RestartAdapter_StartStep_IsInfoMessage()
    {
        var restartFlow = GetFlow("matter_restart_adapter");
        restartFlow.StartStep.Mode.Should().Be(ConfigFlowStepMode.InfoMessage);
    }

    [Fact]
    public void RestartAdapter_StartStep_TextReflectsTransparentFabricRestore()
    {
        var restartFlow = GetFlow("matter_restart_adapter");
        var description = restartFlow.StartStep.Description ?? string.Empty;

        var isTransparent = description.Contains("transparent", StringComparison.OrdinalIgnoreCase)
            || description.Contains("preserved", StringComparison.OrdinalIgnoreCase)
            || description.Contains("automatically", StringComparison.OrdinalIgnoreCase)
            || description.Contains("restores", StringComparison.OrdinalIgnoreCase);
        isTransparent.Should().BeTrue(
            "the restart flow text must say fabric state is preserved automatically " +
            $"(found text: '{description}')");

        var requiresRecommission = description.Contains("must re-commission", StringComparison.OrdinalIgnoreCase)
            || description.Contains("need to re-commission", StringComparison.OrdinalIgnoreCase)
            || description.Contains("require re-commissioning", StringComparison.OrdinalIgnoreCase)
            || description.Contains("requires re-commissioning", StringComparison.OrdinalIgnoreCase)
            || description.Contains("re-establish the fabric", StringComparison.OrdinalIgnoreCase);
        requiresRecommission.Should().BeFalse(
            "the restart flow text must not instruct the user to re-commission " +
            $"(found text: '{description}')");

    }

    [Fact]
    public async Task RestartAdapter_Confirm_FinishesAtOnceWithoutWaitingForAnything()
    {
        var (_, plugin) = BuildRepairFlows();
        var restartFlow = GetFlow("matter_restart_adapter", plugin);

        var result = await restartFlow.SubmitAsync(
            "confirm-restart",
            new Dictionary<string, object?>(),
            BuildRepairContext(plugin),
            CancellationToken.None);

        result.Should().BeOfType<ConfigFlowResult.Finish>();
    }

    [Fact]
    public async Task RestartAdapter_Confirm_TouchesNeitherTheOfflineIssueNorAnyOtherIssue()
    {
        var (_, plugin) = BuildRepairFlows();
        var issues = Substitute.For<IPluginIssueRegistry>();
        var context = BuildRepairContext(plugin, issueRegistry: issues);

        await GetFlow("matter_restart_adapter", plugin).SubmitAsync(
            "confirm-restart", new Dictionary<string, object?>(), context, CancellationToken.None);

        issues.ReceivedCalls().Should().BeEmpty();
    }

    [Fact]
    public async Task RestartAdapter_Step1_EmitsAuditEvent()
    {
        var (_, plugin) = BuildRepairFlows();
        var restartFlow = GetFlow("matter_restart_adapter", plugin);
        var auditSink = Substitute.For<IPluginAuditSink>();
        auditSink.WriteAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Guid?>(), Arg.Any<Guid?>(),
            Arg.Any<object?>(), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);

        var context = BuildRepairContext(plugin, auditSink: auditSink);

        await restartFlow.SubmitAsync("confirm-restart",
            new Dictionary<string, object?>(), context, CancellationToken.None);

        await auditSink.Received(1).WriteAsync(
            Arg.Is<string>(a => a.Contains("matter.adapter.restart_requested")),
            Arg.Any<string>(),
            Arg.Any<Guid?>(),
            Arg.Any<Guid?>(),
            Arg.Any<object?>(),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RestartAdapter_UnknownStep_ReturnsError()
    {
        var (_, plugin) = BuildRepairFlows();
        var flow = GetFlow("matter_restart_adapter", plugin);

        var result = await flow.SubmitAsync("no-such-step",
            new Dictionary<string, object?>(), BuildRepairContext(plugin), CancellationToken.None);

        result.Should().BeOfType<ConfigFlowResult.Error>();
    }

    private static (MatterRepairFlows flows, MatterPlugin plugin) BuildRepairFlows(ILogger? logger = null)
    {
        var plugin = BuildPluginWithLogger(logger ?? NullLogger.Instance);
        return (new MatterRepairFlows(plugin), plugin);
    }

    private static MatterPlugin BuildPluginWithLogger(ILogger logger)
    {
        var innerStore = new InMemorySettingsStore();
        var auditSink = Substitute.For<IPluginAuditSink>();
        auditSink.WriteAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Guid?>(), Arg.Any<Guid?>(),
            Arg.Any<object?>(), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);

        var host = Substitute.For<IPluginHostServices>();
        host.Logger.Returns(logger);
        host.AuditSink.Returns(auditSink);
        host.WithObjectStorage(new FakeObjectStorage());

        return new MatterPlugin(Guid.NewGuid(),
            new Dictionary<string, string>(),
            host);
    }

    private static IRepairFlow GetFlow(string flowId, MatterPlugin? plugin = null)
    {
        var p = plugin ?? BuildPluginWithLogger(NullLogger.Instance);
        return new MatterRepairFlows(p).RepairFlows.First(f => f.RepairFlowId == flowId);
    }

    private static RepairFlowContext BuildRepairContext(
        MatterPlugin plugin,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>>? priorAnswers = null,
        IPluginAuditSink? auditSink = null,
        IPluginIssueRegistry? issueRegistry = null)
    {
        var sink = auditSink ?? Substitute.For<IPluginAuditSink>();
        if (auditSink is null)
        {
            ((IPluginAuditSink)sink).WriteAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Guid?>(), Arg.Any<Guid?>(),
                Arg.Any<object?>(), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        }

        issueRegistry ??= Substitute.For<IPluginIssueRegistry>();

        var host = Substitute.For<IPluginHostServices>();
        host.AuditSink.Returns(sink);
        host.IssueRegistry.Returns(issueRegistry);
        host.Logger.Returns(NullLogger.Instance);
        host.WithObjectStorage(new FakeObjectStorage());

        return new RepairFlowContext
        {
            FlowId = "test-repair-flow",
            UserId = Guid.NewGuid(),
            PluginInstanceId = Guid.NewGuid(),
            RepairFlowId = "test",
            IssueId = Guid.NewGuid(),
            PriorStepAnswers = priorAnswers ?? new Dictionary<string, IReadOnlyDictionary<string, object?>>(),
            HostServices = host
        };
    }
}
