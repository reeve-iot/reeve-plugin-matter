using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Reeve.Adapters.Protocol;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;
using Reeve.PluginAbstractions.Actions;
using Reeve.PluginAbstractions.Configuration;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterOtaActionFlowTests
{
    private const string ActionId = "ota-update";
    private const string StepIntro = "ota-intro";
    private const string StepForm = "ota-form";
    private const string StepConfirm = "ota-confirm";
    private const string StepRun = "ota-run";
    private const string FieldNodeId = "NodeId";
    private const string FieldAction = "Action";
    private const string FieldTargetVersion = "TargetSoftwareVersion";
    private const string FieldFromVersion = "CurrentSoftwareVersion";

    private const ulong Node = 7UL;

    [Fact]
    public void Plugin_exposes_the_firmware_update_flow()
    {
        var flow = BuildPlugin().InstanceActionFlows.Should().Contain(f => f.ActionId == ActionId).Which;

        flow.Label.ToLowerInvariant().Should().ContainAny("firmware", "update");
    }

    [Fact]
    public async Task Intro_without_any_commissioned_device_says_so_instead_of_offering_an_empty_picker()
    {
        var (flow, _, _) = await BuildRigAsync(seedNode: false);

        var result = await flow.SubmitAsync(StepIntro, Empty(), Context(), CancellationToken.None);

        result.Should().BeOfType<ConfigFlowResult.Error>();
    }

    [Fact]
    public async Task The_picker_asks_for_one_node_id_rather_than_reciting_the_whole_fabric()
    {
        var (flow, plugin, _) = await BuildRigAsync(seedNode: false);
        await SeedNodeAsync(plugin, 424242UL);
        await SeedNodeAsync(plugin, 515151UL);

        var step = await FormAsync(flow);

        Rendered(step).Should().NotContain("424242").And.NotContain("515151");
    }

    [Fact]
    public async Task A_node_the_ledger_knows_nothing_about_is_never_called_up_to_date()
    {
        var (flow, _, _) = await BuildRigAsync();

        var result = await flow.SubmitAsync(StepForm, Answers(Node), Context(), CancellationToken.None);

        var rendered = Rendered(result.Should().BeOfType<ConfigFlowResult.NextStep>().Subject.Step).ToLowerInvariant();
        rendered.Should().NotContain("up to date");
        rendered.Should().Contain("current").And.Contain("published").And.Contain("asked")
            .And.Contain("could not be read").And.Contain("no longer newer");
    }

    [Fact]
    public async Task The_check_action_asks_the_ledger_and_renders_the_picker_again()
    {
        var (flow, _, script) = await BuildRigAsync();

        var result = await flow.SubmitAsync(StepForm, Answers(Node, "check"), Context(), CancellationToken.None);

        script.Checked.Should().Equal(Node);
        result.Should().BeOfType<ConfigFlowResult.NextStep>().Which.Step.Id.Should().Be(StepForm);
    }

    [Fact]
    public async Task An_unreachable_ledger_is_named_rather_than_reported_as_no_update()
    {
        var (flow, _, script) = await BuildRigAsync();
        script.CheckErrorCode = MatterOtaErrorCodes.DclUnreachable;

        var failed = await RenderedAfterCheckAsync(flow);
        script.CheckErrorCode = null;
        var succeeded = await RenderedAfterCheckAsync(flow);

        failed.Should().NotBe(succeeded);
        failed.ToLowerInvariant().Should().Contain("could not be reached");
        succeeded.ToLowerInvariant().Should().NotContain("could not be reached");
    }

    [Fact]
    public async Task A_full_image_volume_is_named_too_and_not_confused_with_an_unreachable_ledger()
    {
        var (flow, _, script) = await BuildRigAsync();
        script.CheckErrorCode = MatterOtaErrorCodes.StorageFull;

        var rendered = (await RenderedAfterCheckAsync(flow)).ToLowerInvariant();

        rendered.Should().Contain("room");
        rendered.Should().NotContain("could not be reached");
    }

    [Fact]
    public async Task Continuing_on_a_node_with_an_update_reaches_the_confirmation_carrying_the_offered_version()
    {
        var (flow, _, script) = await BuildRigAsync();
        script.Available.Add(UpdateFor(Node, current: 1, available: 2, availableText: "1.0.2.0", sizeBytes: 640_000));

        var step = await ConfirmAsync(flow, script);

        step.Fields!.Should().Contain(f => f.Name == FieldTargetVersion)
            .Which.DefaultValue.Should().Be("2");
        step.Description.Should().Contain("640");
    }

    [Fact]
    public async Task An_unknown_image_size_is_said_to_be_unknown_rather_than_shown_as_zero()
    {
        var (flow, _, script) = await BuildRigAsync();
        script.Available.Add(UpdateFor(Node, current: 1, available: 2, availableText: "1.0.2.0"));

        var step = await ConfirmAsync(flow, script);

        step.Description.Should().ContainEquivalentOf("unknown");
    }

    [Fact]
    public async Task Continuing_on_a_node_already_updating_skips_the_confirmation_and_watches_it()
    {
        var (flow, _, script) = await BuildRigAsync();
        script.Nodes.Add(new MatterOtaNodeStatus(Node, "in-progress", Phase: "Downloading"));

        var result = await flow.SubmitAsync(StepForm, Answers(Node), Context(), CancellationToken.None);

        result.Should().BeOfType<ConfigFlowResult.NextStep>().Which.Step.Id.Should().Be(StepRun);
    }

    [Fact]
    public async Task Continuing_on_a_node_with_nothing_known_re_renders_the_picker_instead_of_starting_anything()
    {
        var (flow, _, script) = await BuildRigAsync();

        var result = await flow.SubmitAsync(StepForm, Answers(Node), Context(), CancellationToken.None);

        script.Started.Should().BeEmpty();
        result.Should().BeOfType<ConfigFlowResult.NextStep>().Which.Step.Id.Should().Be(StepForm);
    }

    [Fact]
    public async Task An_ota_op_the_adapter_refused_is_named_rather_than_read_as_a_node_with_no_update()
    {
        var (flow, _, script) = await BuildRigAsync();
        script.OpErrorCode = "not_ready";
        script.OpErrorMessage = "the OTA provider is not installed";

        var result = await flow.SubmitAsync(StepForm, Answers(Node), Context(), CancellationToken.None);

        script.Started.Should().BeEmpty();
        var rendered = Rendered(result.Should().BeOfType<ConfigFlowResult.NextStep>().Subject.Step);
        rendered.Should().Contain("the OTA provider is not installed",
            "the adapter said why it could not answer, and that is what the operator needs");
        rendered.ToLowerInvariant().Should().NotContain("no update is known");
    }

    [Fact]
    public async Task A_poll_tick_the_adapter_could_not_answer_says_so_instead_of_blaming_a_restart()
    {
        var (flow, _, script) = await BuildRigAsync();
        script.OpErrorCode = "not_ready";
        script.OpErrorMessage = "the OTA provider is not installed";

        var result = await flow.SubmitAsync(StepRun, Empty(), Context(FormAnswers(Node)), CancellationToken.None);

        result.Should().BeOfType<ConfigFlowResult.Error>().Which.Message
            .Should().Contain("the OTA provider is not installed");
    }

    [Fact]
    public async Task A_version_above_the_one_on_offer_is_refused_before_it_becomes_a_standing_consent()
    {
        var (flow, _, script) = await BuildRigAsync();
        script.Available.Add(UpdateFor(Node, current: 1, available: 2, availableText: "1.0.2.0"));

        var result = await flow.SubmitAsync(
            StepConfirm, Empty(), Context(ConfirmAnswers(Node, "4294967295")), CancellationToken.None);

        script.Started.Should().BeEmpty("only the version actually on offer may reach the adapter");
        result.Should().BeOfType<ConfigFlowResult.Retry>().Which.Message.Should().Contain("2");
    }

    [Fact]
    public async Task A_confirmation_for_a_node_with_no_offer_starts_nothing()
    {
        var (flow, _, script) = await BuildRigAsync();

        var result = await flow.SubmitAsync(
            StepConfirm, Empty(), Context(ConfirmAnswers(Node, "2")), CancellationToken.None);

        script.Started.Should().BeEmpty("a version no update offers is not consent to anything the adapter can serve");
        result.Should().BeOfType<ConfigFlowResult.Error>();
    }

    [Fact]
    public async Task A_target_version_that_is_not_a_number_re_renders_the_confirmation()
    {
        var (flow, _, script) = await BuildRigAsync();
        script.Available.Add(UpdateFor(Node, current: 1, available: 2, availableText: "1.0.2.0"));

        var result = await flow.SubmitAsync(
            StepConfirm, Empty(), Context(ConfirmAnswers(Node, "1.0.2.0")), CancellationToken.None);

        script.Started.Should().BeEmpty();
        result.Should().BeOfType<ConfigFlowResult.Retry>(
            "a mistyped version is correctable on the confirmation the operator is standing on");
    }

    [Fact]
    public async Task Confirming_starts_the_update_once_and_audits_it()
    {
        var (flow, _, script) = await BuildRigAsync();
        script.Available.Add(UpdateFor(Node, current: 1, available: 2, availableText: "1.0.2.0"));
        var audit = new RecordingAuditSink();

        var result = await flow.SubmitAsync(
            StepConfirm, Empty(), Context(ConfirmAnswers(Node, "2"), audit), CancellationToken.None);

        script.Started.Should().Equal((Node, 2u));
        audit.Events.Should().Contain("matter.ota.started");
        result.Should().BeOfType<ConfigFlowResult.NextStep>().Which.Step.Id.Should().Be(StepRun);
    }

    [Fact]
    public async Task The_audit_records_the_versions_the_operator_saw_and_what_the_adapter_answered()
    {
        var (flow, _, script) = await BuildRigAsync();
        script.Available.Add(UpdateFor(Node, current: 1, available: 2, availableText: "1.0.2.0"));
        var audit = new RecordingAuditSink();

        await flow.SubmitAsync(
            StepConfirm, Empty(), Context(ConfirmAnswers(Node, "2", from: "1"), audit), CancellationToken.None);

        var entry = audit.Entries.Should().ContainSingle().Subject;
        entry.EventType.Should().Be("matter.ota.started");
        Field(entry.Metadata, "fromVersion").Should().Be(1u);
        Field(entry.Metadata, "toVersion").Should().Be(2u);
        Field(entry.Metadata, "result").Should().Be("accepted");
    }

    [Fact]
    public async Task A_start_the_adapter_refused_is_audited_as_refused_and_not_as_a_start()
    {
        var (flow, _, script) = await BuildRigAsync();
        script.Available.Add(UpdateFor(Node, current: 1, available: 2, availableText: "1.0.2.0"));
        script.StartErrorCode = MatterOtaErrorCodes.NotApplicable;
        var audit = new RecordingAuditSink();

        await flow.SubmitAsync(
            StepConfirm, Empty(), Context(ConfirmAnswers(Node, "2"), audit), CancellationToken.None);

        Field(audit.Entries.Single().Metadata, "result").Should().Be(MatterOtaErrorCodes.NotApplicable);
    }

    [Fact]
    public async Task A_running_transfer_outranks_a_verdict_from_a_previous_attempt()
    {
        var (flow, _, script) = await BuildRigAsync();
        script.Outcomes.Add(new MatterOtaLastOutcome(Node, "failed", CompletedUtc: DateTimeOffset.UtcNow));
        script.Nodes.Add(new MatterOtaNodeStatus(Node, "in-progress", Phase: "Downloading"));

        var result = await flow.SubmitAsync(StepRun, Empty(), Context(FormAnswers(Node)), CancellationToken.None);

        result.Should().BeOfType<ConfigFlowResult.NextStep>().Which.Step.Id.Should().Be(StepRun);
    }

    [Fact]
    public async Task Polling_never_starts_an_update_of_its_own()
    {
        var (flow, _, script) = await BuildRigAsync();
        script.Nodes.Add(new MatterOtaNodeStatus(Node, "in-progress", Phase: "Downloading"));

        await flow.SubmitAsync(StepRun, Empty(), Context(FormAnswers(Node)), CancellationToken.None);
        await flow.SubmitAsync(StepRun, Empty(), Context(FormAnswers(Node)), CancellationToken.None);

        script.Started.Should().BeEmpty();
    }

    [Fact]
    public async Task A_start_the_adapter_calls_already_in_progress_lands_on_the_progress_screen()
    {
        var (flow, _, script) = await BuildRigAsync();
        script.Available.Add(UpdateFor(Node, current: 1, available: 2, availableText: "1.0.2.0"));
        script.StartErrorCode = MatterOtaErrorCodes.AlreadyInProgress;

        var result = await flow.SubmitAsync(
            StepConfirm, Empty(), Context(ConfirmAnswers(Node, "2")), CancellationToken.None);

        result.Should().BeOfType<ConfigFlowResult.NextStep>().Which.Step.Id.Should().Be(StepRun);
    }

    [Fact]
    public async Task A_start_the_device_cannot_take_reports_that_rather_than_polling_nothing()
    {
        var (flow, _, script) = await BuildRigAsync();
        script.Available.Add(UpdateFor(Node, current: 1, available: 2, availableText: "1.0.2.0"));
        script.StartErrorCode = MatterOtaErrorCodes.NotApplicable;

        var result = await flow.SubmitAsync(
            StepConfirm, Empty(), Context(ConfirmAnswers(Node, "2")), CancellationToken.None);

        result.Should().BeOfType<ConfigFlowResult.Error>();
    }

    [Fact]
    public async Task A_running_transfer_is_reported_with_its_phase_and_byte_counts()
    {
        var (flow, _, script) = await BuildRigAsync();
        script.Nodes.Add(new MatterOtaNodeStatus(
            Node, "in-progress", Phase: "Downloading", TransferredBytes: 1024, TotalBytes: 4096));

        var step = await RunAsync(flow);

        step.Mode.Should().Be(ConfigFlowStepMode.Polling);
        step.Description.Should().Contain("Downloading");
        step.PollIntervalMs.Should().NotBeNull();
    }

    [Fact]
    public async Task A_stalled_transfer_is_said_to_be_stalled_rather_than_shown_as_progress()
    {
        var (flow, _, script) = await BuildRigAsync();
        script.Nodes.Add(new MatterOtaNodeStatus(
            Node, "stalled", Phase: "Downloading", LastProgressUtc: DateTimeOffset.UtcNow.AddMinutes(-3)));

        (await RunAsync(flow)).Description.Should().ContainEquivalentOf("stall");
    }

    [Fact]
    public async Task A_finished_update_finishes_the_flow()
    {
        var (flow, _, script) = await BuildRigAsync();
        script.Outcomes.Add(new MatterOtaLastOutcome(Node, "done", CompletedUtc: DateTimeOffset.UtcNow));

        var result = await flow.SubmitAsync(StepRun, Empty(), Context(FormAnswers(Node)), CancellationToken.None);

        result.Should().BeOfType<ConfigFlowResult.Finish>();
    }

    [Fact]
    public async Task A_failed_update_reports_the_phase_and_the_bytes_it_reached()
    {
        var (flow, _, script) = await BuildRigAsync();
        script.Outcomes.Add(new MatterOtaLastOutcome(
            Node, "failed", LastPhase: "Downloading", LastTransferredBytes: 1024, LastTotalBytes: 4096,
            CompletedUtc: DateTimeOffset.UtcNow));

        var result = await flow.SubmitAsync(StepRun, Empty(), Context(FormAnswers(Node)), CancellationToken.None);

        result.Should().BeOfType<ConfigFlowResult.Error>().Which.Message.Should().Contain("Downloading");
    }

    [Fact]
    public async Task An_update_the_operator_cancelled_finishes_as_cancelled_and_not_as_a_failure()
    {
        var (flow, _, script) = await BuildRigAsync();
        script.Outcomes.Add(new MatterOtaLastOutcome(Node, "cancelled", CompletedUtc: DateTimeOffset.UtcNow));

        var result = await flow.SubmitAsync(StepRun, Empty(), Context(FormAnswers(Node)), CancellationToken.None);

        result.Should().BeOfType<ConfigFlowResult.Finish>()
            .Which.FinalConfig["Outcome"].Should().Be("cancelled");
    }

    [Fact]
    public async Task A_node_in_neither_list_says_the_adapter_restarted_instead_of_claiming_success()
    {
        var (flow, _, _) = await BuildRigAsync();

        var result = await flow.SubmitAsync(StepRun, Empty(), Context(FormAnswers(Node)), CancellationToken.None);

        result.Should().BeOfType<ConfigFlowResult.Error>().Which.Message.ToLowerInvariant()
            .Should().Contain("restart");
    }

    [Theory]
    [InlineData("cancelled")]
    [InlineData("too_late")]
    [InlineData("nothing_to_cancel")]
    public async Task Every_cancel_result_finishes_the_flow_carrying_that_result(string cancelResult)
    {
        var (flow, _, script) = await BuildRigAsync();
        script.CancelResult = cancelResult;

        var result = await flow.SubmitAsync(StepForm, Answers(Node, "cancel"), Context(), CancellationToken.None);

        script.Cancelled.Should().Equal(Node);
        result.Should().BeOfType<ConfigFlowResult.Finish>()
            .Which.FinalConfig["Result"].Should().Be(cancelResult);
    }

    [Fact]
    public async Task A_cancel_that_came_too_late_says_the_device_will_flash_anyway()
    {
        var (flow, _, script) = await BuildRigAsync();
        script.CancelResult = MatterOtaCancelResults.TooLate;

        var result = await flow.SubmitAsync(StepForm, Answers(Node, "cancel"), Context(), CancellationToken.None);

        result.Should().BeOfType<ConfigFlowResult.Finish>()
            .Which.FinalConfig["Description"]!.ToString()!.ToLowerInvariant().Should().ContainAny("anyway", "will still");
    }

    [Fact]
    public async Task A_cancel_is_audited_as_a_cancel()
    {
        var (flow, _, _) = await BuildRigAsync();
        var audit = new RecordingAuditSink();

        await flow.SubmitAsync(StepForm, Answers(Node, "cancel"), Context(audit: audit), CancellationToken.None);

        audit.Events.Should().Contain("matter.ota.cancelled");
    }

    [Fact]
    public async Task An_action_the_flow_does_not_know_re_renders_the_picker_rather_than_guessing()
    {
        var (flow, _, script) = await BuildRigAsync();

        var result = await flow.SubmitAsync(StepForm, Answers(Node, "delete"), Context(), CancellationToken.None);

        script.Started.Should().BeEmpty();
        script.Cancelled.Should().BeEmpty();
        result.Should().BeOfType<ConfigFlowResult.NextStep>().Which.Step.Id.Should().Be(StepForm);
    }

    [Fact]
    public async Task A_node_id_that_is_not_a_number_is_refused_before_any_op_is_sent()
    {
        var (flow, _, script) = await BuildRigAsync();

        var answers = new Dictionary<string, object?> { [FieldNodeId] = "not-a-node", [FieldAction] = "continue" };
        var result = await flow.SubmitAsync(StepForm, answers, Context(), CancellationToken.None);

        script.Started.Should().BeEmpty();
        result.Should().BeOfType<ConfigFlowResult.NextStep>().Which.Step.Id.Should().Be(StepForm);
    }

    [Fact]
    public async Task An_unreachable_adapter_is_reported_as_such_and_not_as_a_node_with_no_update()
    {
        var plugin = BuildPlugin();
        await SeedNodeAsync(plugin, Node);
        var flow = plugin.InstanceActionFlows.Single(f => f.ActionId == ActionId);

        var result = await flow.SubmitAsync(StepForm, Answers(Node), Context(), CancellationToken.None);

        result.Should().BeOfType<ConfigFlowResult.Error>().Which.Message.ToLowerInvariant()
            .Should().ContainAny("adapter", "reach");
    }

    [Fact]
    public async Task An_unknown_step_id_is_an_error()
    {
        var (flow, _, _) = await BuildRigAsync();

        var result = await flow.SubmitAsync("ota-nowhere", Empty(), Context(), CancellationToken.None);

        result.Should().BeOfType<ConfigFlowResult.Error>();
    }

    private static async Task<ConfigFlowStep> FormAsync(IInstanceActionFlow flow)
    {
        var result = await flow.SubmitAsync(StepIntro, Empty(), Context(), CancellationToken.None);
        return result.Should().BeOfType<ConfigFlowResult.NextStep>().Subject.Step;
    }

    private static async Task<ConfigFlowStep> ConfirmAsync(IInstanceActionFlow flow, OtaScript script)
    {
        var result = await flow.SubmitAsync(StepForm, Answers(Node), Context(), CancellationToken.None);
        var step = result.Should().BeOfType<ConfigFlowResult.NextStep>().Subject.Step;
        step.Id.Should().Be(StepConfirm);
        script.Started.Should().BeEmpty("the confirmation is what consents, not reaching it");
        return step;
    }

    private static async Task<ConfigFlowStep> RunAsync(IInstanceActionFlow flow)
    {
        var result = await flow.SubmitAsync(StepRun, Empty(), Context(FormAnswers(Node)), CancellationToken.None);
        return result.Should().BeOfType<ConfigFlowResult.NextStep>().Subject.Step;
    }

    private static async Task<string> RenderedAfterCheckAsync(IInstanceActionFlow flow)
    {
        var result = await flow.SubmitAsync(StepForm, Answers(Node, "check"), Context(), CancellationToken.None);
        return Rendered(result.Should().BeOfType<ConfigFlowResult.NextStep>().Subject.Step);
    }

    private static string Rendered(ConfigFlowStep step) =>
        step.Description + "\n" + string.Join("\n", step.Fields!.Select(field => field.Description));

    private static object? Field(object? metadata, string name) =>
        metadata?.GetType().GetProperty(name)?.GetValue(metadata);

    private static MatterOtaAvailableUpdate UpdateFor(
        ulong nodeId, uint current, uint available, string availableText, long? sizeBytes = null) =>
        new(nodeId, current, $"1.0.{current}.0", available, availableText, null, "dcl-prod", sizeBytes);

    private static Dictionary<string, object?> Empty() => new();

    private static Dictionary<string, object?> Answers(ulong nodeId, string action = "continue") =>
        new() { [FieldNodeId] = nodeId.ToString(), [FieldAction] = action };

    private static IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>> FormAnswers(ulong nodeId) =>
        new Dictionary<string, IReadOnlyDictionary<string, object?>>
        {
            [StepForm] = new Dictionary<string, object?> { [FieldNodeId] = nodeId.ToString() },
        };

    private static IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>> ConfirmAnswers(
        ulong nodeId, string targetVersion, string? from = null)
    {
        return new Dictionary<string, IReadOnlyDictionary<string, object?>>
        {
            [StepForm] = new Dictionary<string, object?> { [FieldNodeId] = nodeId.ToString() },
            [StepConfirm] = new Dictionary<string, object?>
            {
                [FieldTargetVersion] = targetVersion,
                [FieldFromVersion] = from,
            },
        };
    }

    private static async Task<(IInstanceActionFlow flow, MatterPlugin plugin, OtaScript script)> BuildRigAsync(
        bool seedNode = true)
    {
        var plugin = BuildPlugin();
        if (seedNode)
        {
            await SeedNodeAsync(plugin, Node);
        }

        var script = new OtaScript();
        MatterPluginTestSeam.InjectAutoResponder(plugin, script.Answer);
        return (plugin.InstanceActionFlows.Single(f => f.ActionId == ActionId), plugin, script);
    }

    private static async Task SeedNodeAsync(MatterPlugin plugin, ulong nodeId) =>
        await plugin.FabricStore.SaveNodeAsync(new StoredNode(
            Guid.NewGuid(), nodeId, 0xFFF1, 0x8000, 0x0100u, null, DateTimeOffset.UtcNow));

    private static MatterPlugin BuildPlugin()
    {
        var host = Substitute.For<IPluginHostServices>();
        host.Logger.Returns(NullLogger.Instance);
        host.AuditSink.Returns(new RecordingAuditSink());
        host.DeviceEvents.Returns(new CapturingDeviceEventSink());
        host.WithObjectStorage(new FakeObjectStorage());

        return new MatterPlugin(
            Guid.NewGuid(),
            new Dictionary<string, string>(),
            host);
    }

    private static InstanceActionContext Context(
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>>? priorAnswers = null,
        RecordingAuditSink? audit = null)
    {
        var host = Substitute.For<IPluginHostServices>();
        host.Logger.Returns(NullLogger.Instance);
        host.AuditSink.Returns(audit ?? new RecordingAuditSink());
        host.WithObjectStorage(new FakeObjectStorage());
        return new InstanceActionContext
        {
            FlowId = "ota-flow",
            UserId = Guid.NewGuid(),
            PluginInstanceId = Guid.NewGuid(),
            ActionId = ActionId,
            PriorStepAnswers = priorAnswers ?? new Dictionary<string, IReadOnlyDictionary<string, object?>>(),
            HostServices = host,
        };
    }

    private static InstanceActionContext Context(RecordingAuditSink audit) => Context(null, audit);

    private sealed class OtaScript
    {
        public List<MatterOtaAvailableUpdate> Available { get; } = [];
        public List<MatterOtaNodeStatus> Nodes { get; } = [];
        public List<MatterOtaLastOutcome> Outcomes { get; } = [];
        public List<(ulong NodeId, uint Version)> Started { get; } = [];
        public List<ulong> Cancelled { get; } = [];
        public List<ulong> Checked { get; } = [];
        public string? StartErrorCode { get; set; }
        public string? CheckErrorCode { get; set; }

        public string? OpErrorCode { get; set; }
        public string? OpErrorMessage { get; set; }
        public string CancelResult { get; set; } = MatterOtaCancelResults.Cancelled;

        public string? Answer(AdapterCommand command)
        {
            var id = command.CorrelationId;
            switch (command.CommandKind)
            {
                case MatterAdapterSessionFrames.CommandKinds.OtaAvailable:
                    return OpErrorCode is null
                        ? TestWire.Serialize(new MatterOtaAvailableResponse(id, true, [.. Available]))
                        : TestWire.Serialize(new MatterOtaAvailableResponse(id, false, [], OpErrorCode, OpErrorMessage));

                case MatterAdapterSessionFrames.CommandKinds.OtaStatus:
                    return OpErrorCode is null
                        ? TestWire.Serialize(new MatterOtaStatusResponse(id, true, [.. Nodes], [.. Outcomes]))
                        : TestWire.Serialize(new MatterOtaStatusResponse(id, false, [], [], OpErrorCode, OpErrorMessage));

                case MatterAdapterSessionFrames.CommandKinds.OtaCheck:
                    Checked.Add(NodeIdOf<MatterOtaCheckRequest>(command)!.NodeId);
                    return CheckErrorCode is null
                        ? TestWire.Serialize(new MatterOtaCheckResponse(id, true, Available.Count > 0, Available.FirstOrDefault()))
                        : TestWire.Serialize(new MatterOtaCheckResponse(id, false, false, null, CheckErrorCode, "the check failed"));

                case MatterAdapterSessionFrames.CommandKinds.OtaStart:
                    var start = NodeIdOf<MatterOtaStartRequest>(command)!;
                    if (StartErrorCode is not null)
                        return TestWire.Serialize(new MatterOtaStartResponse(id, false, StartErrorCode, "the start failed"));
                    Started.Add((start.NodeId, start.TargetSoftwareVersion));
                    return TestWire.Serialize(new MatterOtaStartResponse(id, true));

                case MatterAdapterSessionFrames.CommandKinds.OtaCancel:
                    Cancelled.Add(NodeIdOf<MatterOtaCancelRequest>(command)!.NodeId);
                    return TestWire.Serialize(new MatterOtaCancelResponse(id, true, CancelResult));

                default:
                    return null;
            }
        }

        private static T? NodeIdOf<T>(AdapterCommand command) => TestWire.Deserialize<T>(command.PayloadJson ?? "{}");
    }

    private sealed class RecordingAuditSink : IPluginAuditSink
    {
        public List<(string EventType, object? Metadata)> Entries { get; } = [];

        public List<string> Events => Entries.ConvertAll(entry => entry.EventType);

        public Task WriteAsync(
            string eventType,
            string targetType,
            Guid? actorUserId = null,
            Guid? targetId = null,
            object? metadata = null,
            CancellationToken cancellationToken = default)
        {
            Entries.Add((eventType, metadata));
            return Task.CompletedTask;
        }
    }
}
