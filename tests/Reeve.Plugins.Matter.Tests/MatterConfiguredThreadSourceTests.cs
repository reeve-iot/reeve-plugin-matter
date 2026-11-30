using System.Text.Json;
using AwesomeAssertions;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions.Actions;
using Reeve.PluginAbstractions.Configuration;
using NSubstitute;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterConfiguredThreadSourceTests
{
    private const string Code = "123456789";
    private const string PanId = "0102030405060708";
    private const string ForgetId = "matter-forget-thread-network";

    public static TheoryData<string?> ConfiguredSources => new() { MatterThreadSources.Dataset, MatterThreadSources.BorderRouter };

    [Theory]
    [MemberData(nameof(ConfiguredSources))]
    public async Task Neither_action_is_listed_under_a_configured_source_even_with_an_import_stored_and_a_refused_run_just_ended(string? source)
    {
        var harness = await HarnessUnderNoneAsync();
        await RunToEndAsync(harness, whileHeld: () => ImportAsync(harness));

        await DeliverAsync(harness, Status(source));

        Listed(harness, ForgetId).Should().BeFalse();
        Listed(harness, MatterSharingCodeActionFlow.Id).Should().BeFalse();
    }

    [Theory]
    [MemberData(nameof(ConfiguredSources))]
    public async Task A_run_that_has_not_reported_does_not_keep_the_sharing_flow_on_the_menu_under_a_configured_source(string? source)
    {
        var harness = await HarnessUnderNoneAsync();
        await RunToEndAsync(harness);

        await DeliverAsync(harness, Status(source));

        Listed(harness, MatterSharingCodeActionFlow.Id).Should().BeFalse("a configured source outranks an unreported run");
    }

    [Fact]
    public async Task A_stored_import_stays_dormant_under_a_source_and_both_actions_return_when_it_is_none_again()
    {
        var harness = await HarnessUnderNoneAsync();
        await ImportAsync(harness);

        await DeliverAsync(harness, Status(MatterThreadSources.Dataset));
        Listed(harness, ForgetId).Should().BeFalse();
        (await StoreAsync(harness).ReadAsync(CancellationToken.None)).Network.Should().NotBeNull("the import is kept, only dormant");

        await DeliverAsync(harness, Status(MatterThreadSources.None));
        Listed(harness, ForgetId).Should().BeTrue();
        (await StoreAsync(harness).ReadAsync(CancellationToken.None)).Network.Should().NotBeNull();
        await ForgetAsync(harness);
        Listed(harness, MatterSharingCodeActionFlow.Id).Should().BeTrue("with no import and no source the import is offered again");
    }

    [Theory]
    [MemberData(nameof(ConfiguredSources))]
    public async Task A_forget_started_from_a_menu_older_than_the_source_change_is_refused_and_changes_nothing(string? source)
    {
        var harness = await HarnessUnderNoneAsync();
        await ImportAsync(harness);
        var staleMenu = harness.Plugin.InstanceActionFlows.Single(f => f.ActionId == ForgetId);
        harness.Adapter.ThreadNetworkRequests.Clear();
        await DeliverAsync(harness, Status(source));

        var result = await SubmitAsync(harness, staleMenu, "forget-thread-confirm", NewFlowId(), Prior());

        result.Should().BeOfType<ConfigFlowResult.Error>().Which.Message.Should().Contain("None / External hub");
        harness.Adapter.ThreadNetworkRequests.Should().BeEmpty("nothing is sent to the adapter");
        (await StoreAsync(harness).ReadAsync(CancellationToken.None)).Network.Should().NotBeNull();
    }

    [Fact]
    public async Task A_forget_is_refused_when_the_adapter_reports_a_source_the_heartbeat_has_not_shown_yet()
    {
        var harness = await HarnessUnderNoneAsync();
        await ImportAsync(harness);
        var staleMenu = harness.Plugin.InstanceActionFlows.Single(f => f.ActionId == ForgetId);
        harness.Adapter.ThreadNetworkSuccess = false;
        harness.Adapter.ThreadNetworkErrorCode = MatterThreadNetworkErrorCodes.SourceConfigured;

        var result = await SubmitAsync(harness, staleMenu, "forget-thread-confirm", NewFlowId(), Prior());

        result.Should().BeOfType<ConfigFlowResult.Error>().Which.Message.Should().Contain("None / External hub");
        (await StoreAsync(harness).ReadAsync(CancellationToken.None)).Network.Should().NotBeNull("the stored import is not deleted");
    }

    [Theory]
    [MemberData(nameof(ConfiguredSources))]
    public async Task A_sharing_code_start_from_a_menu_older_than_the_source_change_is_refused_before_a_code_is_asked(string? source)
    {
        var harness = await HarnessUnderNoneAsync();
        var staleMenu = harness.Plugin.InstanceActionFlows.Single(f => f.ActionId == MatterSharingCodeActionFlow.Id);
        await DeliverAsync(harness, Status(source));

        var intro = await SubmitAsync(harness, staleMenu, "sharing-code-intro", NewFlowId(), Prior());
        var run = await PollToEndAsync(harness, staleMenu, NewFlowId());

        intro.Should().BeOfType<ConfigFlowResult.Error>().Which.Message.Should().Contain("None / External hub");
        run.Should().BeOfType<ConfigFlowResult.Error>().Which.Message.Should().Contain("None / External hub");
        harness.Adapter.SharedDatasetRequests.Should().BeEmpty("no code was sent");
    }

    [Fact]
    public async Task An_unreadable_import_is_not_reported_under_a_configured_source_and_is_reported_again_under_none()
    {
        var harness = await HarnessUnderNoneAsync();
        await harness.Storage.PutBytesAsync(MatterFabricStore.PrefixFor(harness.InstanceId) + "thread-network",
            System.Text.Encoding.UTF8.GetBytes("{bad json"));
        harness.IssueRegistry.ClearReceivedCalls();

        await DeliverAsync(harness, Status(MatterThreadSources.Dataset));

        await harness.IssueRegistry.DidNotReceive().RaiseIssueAsync(MatterPlugin.ThreadNetworkUnreadableIssueId,
            Arg.Any<Reeve.PluginAbstractions.Repairs.IssueSeverity>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string?>(),
            Arg.Any<IReadOnlyDictionary<string, object?>?>(), Arg.Any<CancellationToken>());

        await DeliverAsync(harness, Status(MatterThreadSources.None));

        await harness.IssueRegistry.Received(1).RaiseIssueAsync(MatterPlugin.ThreadNetworkUnreadableIssueId,
            Arg.Any<Reeve.PluginAbstractions.Repairs.IssueSeverity>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string?>(),
            Arg.Any<IReadOnlyDictionary<string, object?>?>(), Arg.Any<CancellationToken>());

        await DeliverAsync(harness, Status(MatterThreadSources.Dataset));

        await harness.IssueRegistry.Received().ClearIssueAsync(MatterPlugin.ThreadNetworkUnreadableIssueId, Arg.Any<CancellationToken>());
    }

    private static async Task<MatterStateHarness> HarnessUnderNoneAsync()
    {
        var harness = MatterStateHarness.CreateWithManualTime();
        await DeliverAsync(harness, Status(MatterThreadSources.None));
        return harness;
    }

    private static async Task ImportAsync(MatterStateHarness harness) =>
        (await harness.Plugin.AcceptThreadNetworkAsync(FakeMatterAdapter.SharedDatasetTlv, "phone", null, false, CancellationToken.None))
            .Outcome.Should().Be("accepted");

    private static async Task ForgetAsync(MatterStateHarness harness) =>
        (await harness.Plugin.ForgetThreadNetworkAsync(null, CancellationToken.None)).Should().Be("forgotten");

    private static async Task RunToEndAsync(MatterStateHarness harness, Func<Task>? whileHeld = null)
    {
        var flowId = NewFlowId();
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Adapter.SharedDatasetHold = hold.Task;
        (await SubmitSharingAsync(harness, "sharing-code-run", flowId, Prior(Code))).Should().BeOfType<ConfigFlowResult.Poll>();
        if (whileHeld is not null) await whileHeld();
        harness.Adapter.SharedDatasetHold = null;
        hold.SetResult();
        var run = harness.Plugin.SharingCodeRuns.Find(flowId);
        run.Should().NotBeNull("the submit armed a run for this flow");
        await run!.WaitAsync(TimeSpan.FromSeconds(30));
        harness.Plugin.SharingCodeRuns.HasEnded(flowId).Should().BeTrue();
        harness.Plugin.SharingCodeFlowListed.Should().BeTrue("a late poll may still be waiting for the run's answer");
    }

    private static async Task<ConfigFlowResult> PollToEndAsync(MatterStateHarness harness, IInstanceActionFlow flow, string flowId)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        ConfigFlowResult result;
        do
        {
            result = await SubmitAsync(harness, flow, "sharing-code-run", flowId, Prior(Code));
            if (result is ConfigFlowResult.Poll) await Task.Delay(5);
        } while (result is ConfigFlowResult.Poll && DateTime.UtcNow < deadline);
        return result;
    }

    private static Task<ConfigFlowResult> SubmitSharingAsync(MatterStateHarness harness, string stepId, string flowId,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>> prior) =>
        SubmitAsync(harness, new MatterSharingCodeActionFlow(harness.Plugin), stepId, flowId, prior);

    private static Task<ConfigFlowResult> SubmitAsync(MatterStateHarness harness, IInstanceActionFlow flow, string stepId,
        string flowId, IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>> prior) =>
        flow.SubmitAsync(stepId, new Dictionary<string, object?>(), new InstanceActionContext
        {
            FlowId = flowId,
            UserId = Guid.NewGuid(),
            PluginInstanceId = harness.InstanceId,
            ActionId = flow.ActionId,
            PriorStepAnswers = prior,
            HostServices = harness.Host,
        }, CancellationToken.None);

    private static IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>> Prior(string? code = null) =>
        code is null
            ? new Dictionary<string, IReadOnlyDictionary<string, object?>>()
            : new Dictionary<string, IReadOnlyDictionary<string, object?>>
            {
                ["sharing-code-form"] = new Dictionary<string, object?> { ["SharingCode"] = code },
            };

    private static bool Listed(MatterStateHarness harness, string actionId) =>
        harness.Plugin.InstanceActionFlows.Any(f => f.ActionId == actionId);

    private static MatterImportedThreadNetworkStore StoreAsync(MatterStateHarness harness) =>
        new(harness.InstanceId, harness.Storage, harness.Host.DataProtector,
            NullLogger.Instance);

    private static string NewFlowId() => $"flow-{Guid.NewGuid():N}";

    private static MatterThreadStatusEvent Status(string? source) =>
        new(true, "Nest", null, DateTimeOffset.UtcNow)
        {
            Source = source,
            BorderRouters = [new("unrelated router instance", "AABBCCDDEEFF0011", PanId) { NetworkName = "Nest" }],
        };

    private static Task DeliverAsync(MatterStateHarness harness, MatterThreadStatusEvent status) =>
        harness.Plugin.IngestAdapterDataFrameAsync(MatterAdapterSessionFrames.DataKinds.ThreadStatus,
            JsonSerializer.Serialize(status, MatterAdapterSessionFrames.PayloadOptions));
}
