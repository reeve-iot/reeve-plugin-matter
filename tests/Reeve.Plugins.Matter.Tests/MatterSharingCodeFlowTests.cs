using System.Text;
using System.Text.Json;
using AwesomeAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;
using Reeve.PluginAbstractions.Actions;
using Reeve.PluginAbstractions.Configuration;
using Reeve.PluginAbstractions.Repairs;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterSharingCodeFlowTests
{
    private const string Code = "123456789";
    private const string PanId = "0102030405060708";
    private const string OtherDataset = "000300000F020811121314151617180510000102030405060708090A0B0C0D0E0F03044E657374";
    private const string NetworkKey = "000102030405060708090A0B0C0D0E0F";

    [Fact]
    public async Task The_action_menu_lists_the_flow_under_the_spec_label_and_explains_it_before_anything_is_entered()
    {
        var harness = await HarnessAsync();

        var flow = harness.Plugin.InstanceActionFlows.Should().ContainSingle(f => f.Label.StartsWith("Use a hub's Thread network")).Subject;

        flow.Label.Should().Be("Use a hub's Thread network (sharing code from the hub)");
        flow.StartStep.Mode.Should().Be(ConfigFlowStepMode.InfoMessage);
        flow.StartStep.Description.Should().Contain("Share Thread network credentials").And.Contain("one of the code's attempts");
    }

    [Fact]
    public async Task The_form_asks_for_a_sensitive_code_and_names_no_hub_when_one_or_none_offers_a_code()
    {
        foreach (var offered in new[] { 0, 1 })
        {
            var harness = await HarnessAsync();
            for (var i = 0; i < offered; i++) harness.Adapter.SharingCodeOffers.Add(new MatterSharingCodeOffer("Hall"));

            var form = await FormAsync(harness);

            var code = form.Fields!.Should().ContainSingle().Subject;
            code.Name.Should().Be("SharingCode");
            code.Sensitive.Should().BeTrue();
            code.Required.Should().BeTrue();
        }
    }

    [Fact]
    public async Task The_form_adds_a_defaulted_hub_field_listing_the_hubs_only_when_several_offer_a_code()
    {
        var harness = await HarnessAsync();
        harness.Adapter.SharingCodeOffers.AddRange([new("Hall", "Nest", PanId), new("Kitchen")]);

        var form = await FormAsync(harness);

        var hub = form.Fields!.Single(f => f.Name == "Hub");
        hub.Sensitive.Should().BeFalse();
        hub.DefaultValue.Should().Be("Hall");
        hub.Description.Should().Contain("Hall (Nest, " + PanId + ")").And.Contain("Kitchen");
        form.Fields!.Single(f => f.Name == "SharingCode").Sensitive.Should().BeTrue();
    }

    [Fact]
    public async Task The_form_lists_nobody_when_the_adapter_cannot_list_hubs()
    {
        var harness = await HarnessAsync();
        harness.Adapter.SharingCodeCommandsFail = true;

        (await FormAsync(harness)).Fields.Should().ContainSingle(f => f.Name == "SharingCode");
    }

    [Theory]
    [InlineData("")]
    [InlineData("12345678")]
    [InlineData("1234567890")]
    [InlineData("abcdefghi")]
    [InlineData("1234 5678 x")]
    public async Task A_malformed_code_re_renders_the_form_and_uses_no_attempt(string typed)
    {
        var harness = await HarnessAsync();

        var result = await SubmitAsync(harness, "sharing-code-form", new() { ["SharingCode"] = typed });

        result.Should().BeOfType<ConfigFlowResult.Retry>().Which.Message.Should().Contain("9 digits").And.NotContain(typed.Length > 0 ? typed : "\0");
        harness.Adapter.SharedDatasetRequests.Should().BeEmpty();
    }

    [Theory]
    [InlineData("123456789")]
    [InlineData("123 456 789")]
    [InlineData("123-456-789")]
    public async Task A_code_with_spaces_or_dashes_goes_to_polling_and_reaches_the_adapter_as_nine_digits(string typed)
    {
        var harness = await HarnessAsync();
        var flowId = NewFlowId();

        var form = await SubmitAsync(harness, "sharing-code-form", new() { ["SharingCode"] = typed }, flowId);
        form.Should().BeOfType<ConfigFlowResult.NextStep>().Which.Step.Mode.Should().Be(ConfigFlowStepMode.Polling);
        await PollToEndAsync(harness, flowId, Prior(typed));

        harness.Adapter.SharedDatasetRequests.Should().ContainSingle().Which.SharingCode.Should().Be(Code);
    }

    [Fact]
    public async Task An_unknown_hub_is_refused_on_the_form_and_a_known_one_is_matched_by_name_ignoring_case()
    {
        var harness = await HarnessAsync();
        harness.Adapter.SharingCodeOffers.AddRange([new("Hall"), new("Kitchen")]);

        var unknown = await SubmitAsync(harness, "sharing-code-form", new() { ["SharingCode"] = Code, ["Hub"] = "Garage" });
        unknown.Should().BeOfType<ConfigFlowResult.Retry>().Which.Message.Should().Contain("Garage").And.Contain("Hall");

        var flowId = NewFlowId();
        var known = await SubmitAsync(harness, "sharing-code-form", new() { ["SharingCode"] = Code, ["Hub"] = " kitchen " }, flowId);
        known.Should().BeOfType<ConfigFlowResult.NextStep>();
        await PollToEndAsync(harness, flowId, Prior(Code, "kitchen"));
        harness.Adapter.SharedDatasetRequests.Should().ContainSingle().Which.InstanceName.Should().Be("kitchen");
    }

    [Fact]
    public async Task A_successful_read_is_accepted_through_the_shared_path_and_the_poll_after_it_still_finishes()
    {
        var harness = await HarnessAsync();
        var flowId = NewFlowId();

        var first = await PollToEndAsync(harness, flowId, Prior(Code));

        var finish = first.Should().BeOfType<ConfigFlowResult.Finish>().Subject;
        finish.FinalConfig["networkName"].Should().Be("Nest");
        finish.FinalConfig["extendedPanId"]!.ToString().Should().BeEquivalentTo(PanId);
        finish.FinalConfig["origin"].Should().Be("sharing-code");
        harness.Plugin.ImportedThreadNetwork.Should().NotBeNull();
        harness.Plugin.ImportedThreadNetwork!.Origin.Should().Be("sharing-code");
        harness.Adapter.ThreadNetworkRequests.Should().ContainSingle();
        Listed(harness).Should().BeFalse();
    }

    [Theory]
    [InlineData(MatterSharedDatasetErrorCodes.Rejected, "an attempt")]
    [InlineData(MatterSharedDatasetErrorCodes.Consumed, "used up")]
    [InlineData(MatterSharedDatasetErrorCodes.Timeout, "may be used up")]
    [InlineData(MatterSharedDatasetErrorCodes.NoAnswer, "the hub did not answer, or the code was already used")]
    public async Task A_read_a_new_code_can_fix_returns_to_the_code_entry_step_with_the_outcomes_wording(string errorCode, string wording)
    {
        var harness = await HarnessAsync();
        harness.Adapter.SharedDatasetAnswer = request => new(request.CorrelationId, false, null, errorCode);

        var result = await PollToEndAsync(harness, NewFlowId(), Prior(Code));

        var step = result.Should().BeOfType<ConfigFlowResult.NextStep>().Subject.Step;
        step.Id.Should().Be("sharing-code-form-2");
        step.Mode.Should().Be(ConfigFlowStepMode.Form);
        step.Description.Should().Contain(wording);
        harness.Plugin.ImportedThreadNetwork.Should().BeNull();
        harness.Adapter.ThreadNetworkRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task A_hub_that_answers_nothing_is_told_apart_from_a_wrong_code_the_hub_rejected()
    {
        var silent = await HarnessAsync();
        silent.Adapter.SharedDatasetAnswer = request => new(request.CorrelationId, false, null, MatterSharedDatasetErrorCodes.NoAnswer);
        var rejected = await HarnessAsync();
        rejected.Adapter.SharedDatasetAnswer = request => new(request.CorrelationId, false, null, MatterSharedDatasetErrorCodes.Rejected);

        var silentText = (await PollToEndAsync(silent, NewFlowId(), Prior(Code))).Should().BeOfType<ConfigFlowResult.NextStep>().Subject.Step.Description;
        var rejectedText = (await PollToEndAsync(rejected, NewFlowId(), Prior(Code))).Should().BeOfType<ConfigFlowResult.NextStep>().Subject.Step.Description;

        silentText.Should().Contain("the hub did not answer, or the code was already used").And.Contain("3 minutes").And.Contain("new one on the hub");
        rejectedText.Should().NotContain("did not answer").And.Contain("an attempt was used");
    }

    [Fact]
    public async Task After_a_wrong_code_the_next_code_is_read_in_the_same_flow_without_starting_over()
    {
        var harness = await HarnessAsync();
        harness.Adapter.SharedDatasetAnswer = request => new(request.CorrelationId, false, null, MatterSharedDatasetErrorCodes.NoAnswer);
        var flowId = NewFlowId();
        (await PollToEndAsync(harness, flowId, Prior(Code))).Should().BeOfType<ConfigFlowResult.NextStep>();
        harness.Adapter.SharedDatasetAnswer = null;

        var form = await SubmitAsync(harness, "sharing-code-form-2", new() { ["SharingCode"] = "987654321" }, flowId);
        var run = form.Should().BeOfType<ConfigFlowResult.NextStep>().Subject.Step;
        run.Id.Should().Be("sharing-code-run-2");
        var finish = await PollToEndAsync(harness, flowId, Prior("987654321", attempt: 2), attempt: 2);

        finish.Should().BeOfType<ConfigFlowResult.Finish>();
        harness.Adapter.SharedDatasetRequests.Should().HaveCount(2, "each entry is one read, and the first attempt's outcome is not replayed for the second");
        harness.Plugin.ImportedThreadNetwork.Should().NotBeNull();
    }

    [Fact]
    public async Task The_second_entry_sends_the_code_typed_on_its_own_form_when_the_host_hands_over_every_form()
    {
        var harness = await HarnessAsync();
        harness.Adapter.SharedDatasetAnswer = request => new(request.CorrelationId, false, null, MatterSharedDatasetErrorCodes.NoAnswer);
        var flowId = NewFlowId();
        (await PollToEndAsync(harness, flowId, Prior(Code))).Should().BeOfType<ConfigFlowResult.NextStep>();
        harness.Adapter.SharedDatasetAnswer = null;
        var both = new Dictionary<string, IReadOnlyDictionary<string, object?>>
        {
            ["sharing-code-form"] = new Dictionary<string, object?> { ["SharingCode"] = Code },
            ["sharing-code-form-2"] = new Dictionary<string, object?> { ["SharingCode"] = "987654321" },
        };

        (await PollToEndAsync(harness, flowId, both, attempt: 2)).Should().BeOfType<ConfigFlowResult.Finish>();

        harness.Adapter.SharedDatasetRequests.Select(r => r.SharingCode).Should().Equal(Code, "987654321");
        Listed(harness).Should().BeFalse("a success at a later entry leaves the menu like a success at the first");
    }

    [Fact]
    public async Task A_network_stored_while_the_first_entry_was_reading_ends_the_flow_before_the_next_code_is_typed_and_keeps_the_outcome()
    {
        var harness = await HarnessAsync();
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Adapter.SharedDatasetHold = hold.Task;
        harness.Adapter.SharedDatasetAnswer = request => new(request.CorrelationId, false, null, MatterSharedDatasetErrorCodes.NoAnswer);
        var flowId = NewFlowId();
        (await SubmitAsync(harness, "sharing-code-run", new(), flowId, Prior(Code))).Should().BeOfType<ConfigFlowResult.Poll>();
        await WaitUntilAsync(() => harness.Adapter.SharedDatasetArrivals == 1);
        (await harness.Plugin.AcceptThreadNetworkAsync(FakeMatterAdapter.SharedDatasetTlv, "manual", null, false, default))
            .Outcome.Should().Be("accepted");
        hold.SetResult();

        var result = await PollToEndAsync(harness, flowId, Prior(Code), stale: true);

        var message = result.Should().BeOfType<ConfigFlowResult.Error>().Subject.Message;
        message.Should().Contain("already set", "the precedence check runs before the next code is typed")
            .And.Contain("the hub did not answer", "the previous outcome is not lost");
        harness.Adapter.SharedDatasetRequests.Should().ContainSingle();
    }

    [Fact]
    public async Task The_flow_takes_a_bounded_number_of_entries_then_ends_with_the_last_outcome_and_asks_for_a_new_start()
    {
        var harness = await HarnessAsync();
        harness.Adapter.SharedDatasetAnswer = request => new(request.CorrelationId, false, null, MatterSharedDatasetErrorCodes.Rejected);
        var flowId = NewFlowId();

        for (var attempt = 1; attempt < MatterSharingCodeFlowSteps.MaxAttempts; attempt++)
            (await PollToEndAsync(harness, flowId, Prior(Code, attempt: attempt), attempt: attempt))
                .Should().BeOfType<ConfigFlowResult.NextStep>().Which.Step.Id.Should().Be(MatterSharingCodeFlowSteps.FormId(attempt + 1));
        var last = await PollToEndAsync(harness, flowId, Prior(Code, attempt: MatterSharingCodeFlowSteps.MaxAttempts),
            attempt: MatterSharingCodeFlowSteps.MaxAttempts);

        last.Should().BeOfType<ConfigFlowResult.Error>().Which.Message.Should().Contain("an attempt was used").And.Contain("start the action again");
        harness.Adapter.SharedDatasetRequests.Should().HaveCount(MatterSharingCodeFlowSteps.MaxAttempts);
    }

    [Fact]
    public async Task While_the_read_runs_the_step_says_how_long_it_can_take()
    {
        var harness = await HarnessAsync();

        var run = (await SubmitAsync(harness, "sharing-code-form", new() { ["SharingCode"] = Code }))
            .Should().BeOfType<ConfigFlowResult.NextStep>().Subject.Step;

        run.Mode.Should().Be(ConfigFlowStepMode.Polling);
        run.Description.Should().Contain("30 seconds").And.Contain("wrong code");
    }

    [Theory]
    [InlineData(MatterSharedDatasetErrorCodes.NotOffered, "No hub is offering")]
    [InlineData(MatterSharedDatasetErrorCodes.Malformed, "could not start the read")]
    public async Task A_refusal_a_new_code_cannot_fix_ends_the_flow_with_the_outcomes_wording(string errorCode, string wording)
    {
        var harness = await HarnessAsync();
        harness.Adapter.SharedDatasetAnswer = request => new(request.CorrelationId, false, null, errorCode);
        var flowId = NewFlowId();

        var result = await PollToEndAsync(harness, flowId, Prior(Code));

        result.Should().BeOfType<ConfigFlowResult.Error>().Which.Message.Should().Contain(wording);
        harness.Plugin.ImportedThreadNetwork.Should().BeNull();
        harness.Adapter.ThreadNetworkRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task A_dataset_of_a_mesh_nobody_sees_is_refused_after_the_read_and_says_the_code_is_spent()
    {
        var harness = await HarnessAsync();
        harness.Adapter.SharedDatasetAnswer = request => new(request.CorrelationId, true, OtherDataset);
        await DeliverStatusAsync(harness, Status(MatterThreadSources.None, [Router("Elsewhere", "9999999999999999")]));

        var result = await PollToEndAsync(harness, NewFlowId(), Prior(Code));

        result.Should().BeOfType<ConfigFlowResult.Error>().Which.Message.Should().Contain("Elsewhere").And.Contain("used up");
        harness.Plugin.ImportedThreadNetwork.Should().BeNull();
    }

    [Fact]
    public async Task An_audit_that_runs_past_its_bound_after_the_network_is_stored_still_ends_in_success()
    {
        var logs = new List<string>();
        var harness = await HarnessAsync(new CapturingLogger(logs));
        harness.Host.AuditSink.WriteAsync("matter.thread-network.accepted", Arg.Any<string>(), Arg.Any<Guid?>(), Arg.Any<Guid?>(),
            Arg.Any<object?>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            harness.Time!.Advance(MatterPlugin.ThreadNetworkTailBound);
            call.ArgAt<CancellationToken>(5).ThrowIfCancellationRequested();
            return Task.CompletedTask;
        });

        var result = await PollToEndAsync(harness, NewFlowId(), Prior(Code));

        result.Should().BeOfType<ConfigFlowResult.Finish>();
        harness.Plugin.ImportedThreadNetwork.Should().NotBeNull();
        logs.Should().Contain(line => line.Contains("audit") && line.Contains(nameof(OperationCanceledException)));
    }

    [Fact]
    public async Task An_issue_clear_that_runs_past_its_bound_after_the_network_is_stored_still_ends_in_success_and_is_audited()
    {
        var harness = await HarnessAsync();
        harness.Host.IssueRegistry.ClearIssueAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            harness.Time!.Advance(MatterPlugin.ThreadNetworkTailBound);
            call.ArgAt<CancellationToken>(1).ThrowIfCancellationRequested();
            return Task.CompletedTask;
        });

        var result = await PollToEndAsync(harness, NewFlowId(), Prior(Code));

        result.Should().BeOfType<ConfigFlowResult.Finish>();
        await harness.Host.AuditSink.Received(1).WriteAsync("matter.thread-network.accepted", "PluginInstance",
            Arg.Any<Guid?>(), Arg.Any<Guid?>(), Arg.Any<object?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public void A_stop_after_the_code_was_read_says_the_code_is_used_up_and_one_before_it_does_not()
    {
        MatterThreadOutcomeText.For(MatterThreadOutcomeText.Stopping, null, codeSpent: true)
            .Should().Contain("nothing was changed").And.Contain("generate a new one");
        MatterThreadOutcomeText.For(MatterThreadOutcomeText.Stopping).Should().NotContain("used up");
    }

    [Fact]
    public async Task Every_poll_of_a_flow_gets_the_same_outcome_from_one_adapter_read()
    {
        var harness = await HarnessAsync();
        var flowId = NewFlowId();

        var first = await PollToEndAsync(harness, flowId, Prior(Code));
        var later = new List<ConfigFlowResult>();
        for (var i = 0; i < 5; i++)
            later.Add(await new MatterSharingCodeActionFlow(harness.Plugin).SubmitAsync("sharing-code-run", new Dictionary<string, object?>(),
                new InstanceActionContext
                {
                    FlowId = flowId, UserId = Guid.NewGuid(), PluginInstanceId = harness.InstanceId,
                    ActionId = MatterSharingCodeActionFlow.Id, PriorStepAnswers = Prior(Code), HostServices = harness.Host,
                }, CancellationToken.None));

        later.Should().NotBeEmpty().And.OnlyContain(r => ReferenceEquals(r, first));
        harness.Adapter.SharedDatasetRequests.Should().ContainSingle();
    }

    [Fact]
    public async Task Concurrent_polls_start_a_single_read_and_all_report_the_outcome()
    {
        var harness = await HarnessAsync();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Adapter.SharedDatasetHold = release.Task;
        var flowId = NewFlowId();

        var polls = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ =>
            Task.Run(() => SubmitAsync(harness, "sharing-code-run", new(), flowId, Prior(Code)))));
        polls.Should().NotBeEmpty().And.OnlyContain(r => r is ConfigFlowResult.Poll);
        release.SetResult();
        var done = await PollToEndAsync(harness, flowId, Prior(Code));

        done.Should().BeOfType<ConfigFlowResult.Finish>();
        harness.Adapter.SharedDatasetRequests.Should().ContainSingle();
    }

    [Theory]
    [InlineData(MatterSharedDatasetErrorCodes.Rejected)]
    [InlineData(MatterSharedDatasetErrorCodes.Consumed)]
    [InlineData(MatterSharedDatasetErrorCodes.Timeout)]
    [InlineData("a code nobody knows")]
    public async Task A_failed_read_is_never_retried_by_polling_or_by_the_plugin(string errorCode)
    {
        var harness = await HarnessAsync();
        harness.Adapter.SharedDatasetAnswer = request => new(request.CorrelationId, false, null, errorCode);
        var flowId = NewFlowId();

        await PollToEndAsync(harness, flowId, Prior(Code));
        for (var i = 0; i < 4; i++) await SubmitAsync(harness, "sharing-code-run", new(), flowId, Prior(Code));

        harness.Adapter.SharedDatasetRequests.Should().ContainSingle();
    }

    [Fact]
    public async Task An_adapter_that_never_answers_is_one_request_and_a_timeout_outcome()
    {
        var harness = await HarnessAsync();
        harness.Adapter.SharedDatasetAnswer = _ => null;
        var flowId = NewFlowId();

        var result = await PollToEndAsync(harness, flowId, Prior(Code));
        await SubmitAsync(harness, "sharing-code-run", new(), flowId, Prior(Code));

        result.Should().BeOfType<ConfigFlowResult.NextStep>().Which.Step.Description.Should().Contain("may be used up");
        harness.Adapter.SharedDatasetRequests.Should().ContainSingle();
    }

    [Fact]
    public async Task A_new_start_of_the_flow_is_a_new_attempt()
    {
        var harness = await HarnessAsync();
        harness.Adapter.SharedDatasetAnswer = request => new(request.CorrelationId, false, null, MatterSharedDatasetErrorCodes.Rejected);

        await PollToEndAsync(harness, NewFlowId(), Prior(Code));
        await PollToEndAsync(harness, NewFlowId(), Prior(Code));

        harness.Adapter.SharedDatasetRequests.Should().HaveCount(2);
    }

    [Fact]
    public void Availability_follows_the_dataset_and_a_run_that_has_not_reported()
    {
        var none = Status(MatterThreadSources.None, []);
        MatterSharingCodeAvailability.IsListed(false, none, false).Should().BeTrue();
        MatterSharingCodeAvailability.IsListed(null, null, false).Should().BeTrue("nothing is known to be in the way");
        MatterSharingCodeAvailability.IsListed(true, none, false).Should().BeFalse("a network is imported");
        MatterSharingCodeAvailability.IsListed(false, Status(MatterThreadSources.Dataset, []), false).Should().BeFalse();
        MatterSharingCodeAvailability.IsListed(false, Status(MatterThreadSources.BorderRouter, []), false).Should().BeFalse();
        MatterSharingCodeAvailability.IsListed(false, Status(MatterThreadSources.Imported, []), false).Should().BeTrue();
        MatterSharingCodeAvailability.IsListed(true, none, true).Should().BeTrue("a run is in flight");
        MatterSharingCodeAvailability.IsListed(false, Status(MatterThreadSources.Dataset, []), true)
            .Should().BeFalse("a configured source outranks a run that has not reported");
    }

    [Fact]
    public async Task The_flow_stays_listed_for_the_whole_report_window_when_its_success_was_never_polled_then_leaves_the_menu()
    {
        var harness = await HarnessAsync();
        await FinishWithoutPollingAsync(harness, NewFlowId());

        harness.Time!.Advance(TimeSpan.FromMinutes(1));
        Listed(harness).Should().BeTrue("a tab backgrounded for a minute may still be waiting for its answer");
        harness.Time.Advance(TimeSpan.FromMinutes(8));
        Listed(harness).Should().BeTrue("the report window is as long as the run is remembered");

        harness.Time!.Advance(MatterSharingCodeAvailability.ReportGrace);

        Listed(harness).Should().BeFalse();
        harness.Plugin.InstanceActionFlows.Should().Contain(f => f.ActionId == "matter-forget-thread-network");
    }

    [Fact]
    public async Task The_flow_leaves_the_menu_as_soon_as_its_success_has_been_delivered_and_forget_brings_it_back()
    {
        var harness = await HarnessAsync();

        (await PollToEndAsync(harness, NewFlowId(), Prior(Code))).Should().BeOfType<ConfigFlowResult.Finish>();

        Listed(harness).Should().BeFalse("the operator already has the answer, so the menu no longer offers a second read");
        harness.Plugin.InstanceActionFlows.Should().Contain(f => f.ActionId == "matter-forget-thread-network");
    }

    [Fact]
    public async Task A_success_not_yet_polled_is_still_delivered_while_the_flow_is_listed_and_the_menu_clears_after_it()
    {
        var harness = await HarnessAsync();
        var flowId = NewFlowId();
        await FinishWithoutPollingAsync(harness, flowId);
        Listed(harness).Should().BeTrue();

        (await SubmitAsync(harness, "sharing-code-run", new(), flowId, Prior(Code))).Should().BeOfType<ConfigFlowResult.Finish>();

        Listed(harness).Should().BeFalse();
    }

    [Fact]
    public async Task A_replica_that_did_not_run_the_read_stops_listing_the_flow_once_it_delivers_the_success()
    {
        var (a, b, _) = await TwoReplicasAsync();
        var flowId = NewFlowId();
        await FinishWithoutPollingAsync(a, flowId);
        await DeliverStatusAsync(b, Status(MatterThreadSources.Imported, [Router("Nest", PanId)]));
        Listed(b).Should().BeTrue();

        (await SubmitAsync(b, "sharing-code-run", new(), flowId, Prior(Code))).Should().BeOfType<ConfigFlowResult.Finish>();

        Listed(b).Should().BeFalse();
    }

    [Fact]
    public async Task A_start_the_host_resolves_inside_the_window_over_a_stored_network_ends_network_present_before_a_code_is_typed()
    {
        var harness = await HarnessAsync();
        await FinishWithoutPollingAsync(harness, NewFlowId());
        Listed(harness).Should().BeTrue();
        harness.Adapter.SharingCodeListRequests.Should().Be(0);

        var result = await SubmitAsync(harness, "sharing-code-intro", new());

        result.Should().BeOfType<ConfigFlowResult.Error>().Which.Message.Should().Be("A Thread network is already set; forget it first.");
        harness.Adapter.SharingCodeListRequests.Should().Be(0);
    }

    [Fact]
    public async Task A_poll_that_only_reports_progress_does_not_end_the_runs_stay_on_the_menu()
    {
        var harness = await HarnessAsync();
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Adapter.SharedDatasetHold = hold.Task;
        var flowId = NewFlowId();
        (await SubmitAsync(harness, "sharing-code-run", new(), flowId, Prior(Code))).Should().BeOfType<ConfigFlowResult.Poll>();
        (await SubmitAsync(harness, "sharing-code-run", new(), flowId, Prior(Code))).Should().BeOfType<ConfigFlowResult.Poll>();

        hold.SetResult();
        await WaitUntilEndedAsync(harness, flowId);

        Listed(harness).Should().BeTrue("no poll has carried the result yet");
        (await SubmitAsync(harness, "sharing-code-run", new(), flowId, Prior(Code))).Should().BeOfType<ConfigFlowResult.Finish>();
        Listed(harness).Should().BeFalse();
    }

    [Fact]
    public async Task A_re_import_after_forget_is_not_taken_for_a_success_already_delivered_even_when_the_clocks_disagree()
    {
        var (a, b, _) = await TwoReplicasAsync();
        b.Time!.Advance(TimeSpan.FromMinutes(5));
        await DeliverStatusAsync(b, Status(MatterThreadSources.None, [Router("Nest", PanId)]));
        var flowId = NewFlowId();
        await FinishWithoutPollingAsync(b, flowId);
        (await SubmitAsync(a, "sharing-code-run", new(), flowId, Prior(Code))).Should().BeOfType<ConfigFlowResult.Finish>();
        Listed(a).Should().BeFalse();
        await a.Plugin.ForgetThreadNetworkAsync(null, CancellationToken.None);
        Listed(a).Should().BeTrue("forget brings the flow back");

        await a.Plugin.AcceptThreadNetworkAsync(MatterFakeDataset, MatterPlugin.SharingCodeOrigin, null, false, CancellationToken.None);

        Listed(a).Should().BeTrue("this success has not been delivered to anyone");
    }

    [Fact]
    public async Task The_repair_flows_intro_goes_on_to_the_form_over_a_stored_network_because_replacing_it_is_the_point()
    {
        var harness = await HarnessAsync();
        await harness.Plugin.AcceptThreadNetworkAsync(MatterFakeDataset, "phone", null, false, CancellationToken.None);
        var repair = new MatterRepairFlows(harness.Plugin).RepairFlows.Single(f => f.RepairFlowId == MatterPlugin.ThreadRepairFlowId);

        var result = await repair.SubmitAsync("sharing-code-intro", new Dictionary<string, object?>(),
            RepairContext(harness, NewFlowId(), Prior(Code)), CancellationToken.None);

        result.Should().BeOfType<ConfigFlowResult.NextStep>().Which.Step.Mode.Should().Be(ConfigFlowStepMode.Form);
    }

    [Fact]
    public async Task A_start_from_a_menu_older_than_a_source_change_ends_source_configured_before_a_code_is_typed()
    {
        var harness = await HarnessAsync();
        await FinishWithoutPollingAsync(harness, NewFlowId());
        await DeliverStatusAsync(harness, Status(MatterThreadSources.Dataset, [Router("Nest", PanId)]));

        var result = await SubmitStaleAsync(harness, "sharing-code-intro", new());

        result.Should().BeOfType<ConfigFlowResult.Error>().Which.Message.Should().Contain("None / External hub");
    }

    [Fact]
    public async Task A_replica_that_did_not_run_the_read_keeps_the_flow_listed_while_its_success_may_still_be_polled()
    {
        var (a, b, _) = await TwoReplicasAsync();
        await FinishWithoutPollingAsync(a, NewFlowId());
        await DeliverStatusAsync(b, Status(MatterThreadSources.Imported, [Router("Nest", PanId)]));

        Listed(b).Should().BeTrue("the network was stored by the flow itself, on another replica");
        b.Time!.Advance(MatterSharingCodeAvailability.ReportGrace + TimeSpan.FromSeconds(1));
        Listed(b).Should().BeFalse();
    }

    [Fact]
    public async Task A_repair_run_does_not_keep_the_action_flow_on_the_menu_over_a_stored_network()
    {
        var harness = await HarnessAsync();
        await harness.Plugin.AcceptThreadNetworkAsync(MatterFakeDataset, "phone", null, false, CancellationToken.None);
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Adapter.SharedDatasetHold = hold.Task;
        var repair = new MatterRepairFlows(harness.Plugin).RepairFlows.Single(f => f.RepairFlowId == MatterPlugin.ThreadRepairFlowId);

        (await repair.SubmitAsync("sharing-code-run", new Dictionary<string, object?>(),
            RepairContext(harness, NewFlowId(), Prior(Code)), CancellationToken.None)).Should().BeOfType<ConfigFlowResult.Poll>();

        Listed(harness).Should().BeFalse("only a run of this flow's own kind keeps it listed");
        hold.SetResult();
    }

    [Fact]
    public async Task A_start_from_a_menu_that_went_stale_over_a_stored_network_is_refused_by_the_host_before_anything_is_entered()
    {
        var harness = await HarnessAsync();
        await harness.Plugin.AcceptThreadNetworkAsync(MatterFakeDataset, "phone", null, false, CancellationToken.None);

        Listed(harness).Should().BeFalse("the host resolves a start only through the listing and answers that the action is no longer available");
        harness.Adapter.SharedDatasetRequests.Should().BeEmpty();
        harness.Adapter.SharingCodeListRequests.Should().Be(0);
    }

    [Fact]
    public async Task A_start_from_a_menu_that_went_stale_over_a_configured_source_is_refused_by_the_host()
    {
        var harness = await HarnessAsync();
        await DeliverStatusAsync(harness, Status(MatterThreadSources.Dataset, [Router("Nest", PanId)]));

        Listed(harness).Should().BeFalse();
        harness.Adapter.SharedDatasetRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task A_start_the_host_still_resolves_while_a_network_the_flow_stored_is_young_ends_network_present_without_reading()
    {
        var harness = await HarnessAsync();
        await FinishWithoutPollingAsync(harness, NewFlowId());
        harness.Adapter.SharedDatasetRequests.Clear();

        var result = await PollToEndAsync(harness, NewFlowId(), Prior(Code));

        result.Should().BeOfType<ConfigFlowResult.Error>().Which.Message.Should().Be("A Thread network is already set; forget it first.");
        harness.Adapter.SharedDatasetRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task A_poll_of_a_run_that_outlived_a_source_change_ends_source_configured_without_reading()
    {
        var harness = await HarnessAsync();
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Adapter.SharedDatasetHold = hold.Task;
        var running = NewFlowId();
        await SubmitAsync(harness, "sharing-code-run", new(), running, Prior(Code));
        await DeliverStatusAsync(harness, Status(MatterThreadSources.Dataset, [Router("Nest", PanId)]));
        harness.Adapter.SharedDatasetRequests.Clear();

        var result = await PollToEndAsync(harness, NewFlowId(), Prior(Code), stale: true);

        result.Should().BeOfType<ConfigFlowResult.Error>().Which.Message.Should().Contain("None / External hub");
        harness.Adapter.SharedDatasetRequests.Should().BeEmpty();
        hold.SetResult();
    }

    [Fact]
    public async Task Without_a_recent_thread_status_the_run_ends_cannot_verify_before_the_code_is_spent()
    {
        var harness = MatterStateHarness.CreateWithManualTime();

        var result = await PollToEndAsync(harness, NewFlowId(), Prior(Code));

        result.Should().BeOfType<ConfigFlowResult.Error>().Which.Message.Should().Contain("cannot check");
        harness.Adapter.SharedDatasetRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task The_repair_flow_runs_the_same_steps_and_replaces_the_stored_network_only_when_the_new_one_is_accepted()
    {
        var harness = await HarnessAsync();
        await harness.Plugin.AcceptThreadNetworkAsync(MatterFakeDataset, "phone", null, false, CancellationToken.None);
        await DeliverStatusAsync(harness, Status(MatterThreadSources.Imported, [Router("Nest", "1112131415161718")]));
        harness.Adapter.SharedDatasetAnswer = request => new(request.CorrelationId, true, OtherDataset);
        var repair = new MatterRepairFlows(harness.Plugin).RepairFlows.Single(f => f.RepairFlowId == MatterPlugin.ThreadRepairFlowId);
        var flowId = NewFlowId();
        repair.StartStep.Mode.Should().Be(ConfigFlowStepMode.InfoMessage);

        ConfigFlowResult result;
        do
        {
            result = await repair.SubmitAsync("sharing-code-run", new Dictionary<string, object?>(), RepairContext(harness, flowId, Prior(Code)), CancellationToken.None);
            if (result is ConfigFlowResult.Poll) await Task.Delay(10);
        } while (result is ConfigFlowResult.Poll);

        result.Should().BeOfType<ConfigFlowResult.Finish>();
        harness.Plugin.ImportedThreadNetwork!.ExtendedPanId.Should().BeEquivalentTo("1112131415161718");
        await harness.Host.AuditSink.Received(1).WriteAsync("matter.thread-network.replaced", "PluginInstance",
            entityId: harness.InstanceId, actorUserId: Arg.Any<Guid?>(), metadata: Arg.Any<object>(),
            cancellationToken: Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_flow_that_moves_to_another_plugin_instance_is_not_read_a_second_time(bool withCache)
    {
        var (a, b, _) = await TwoReplicasAsync(withCache ? new SharedCache() : null);
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        a.Adapter.SharedDatasetHold = hold.Task;
        var flowId = NewFlowId();
        (await SubmitAsync(a, "sharing-code-run", new(), flowId, Prior(Code))).Should().BeOfType<ConfigFlowResult.Poll>();
        await WaitUntilAsync(() => a.Adapter.SharedDatasetArrivals == 1);

        var adopted = await SubmitAsync(b, "sharing-code-run", new(), flowId, Prior(Code));

        adopted.Should().BeOfType<ConfigFlowResult.Poll>("the first instance's read is still running");
        hold.SetResult();
        await PollToEndAsync(a, flowId, Prior(Code));
        var reported = await PollToEndAsync(b, flowId, Prior(Code));
        reported.Should().BeOfType<ConfigFlowResult.Finish>().Which.FinalConfig["networkName"].Should().Be("Nest");
        a.Adapter.SharedDatasetRequests.Should().ContainSingle();
        b.Adapter.SharedDatasetRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task A_later_entry_that_moves_to_another_replica_is_not_read_a_second_time()
    {
        var (a, b, _) = await TwoReplicasAsync(new SharedCache());
        a.Adapter.SharedDatasetAnswer = request => new(request.CorrelationId, false, null, MatterSharedDatasetErrorCodes.NoAnswer);
        var flowId = NewFlowId();
        (await PollToEndAsync(a, flowId, Prior(Code))).Should().BeOfType<ConfigFlowResult.NextStep>();
        a.Adapter.SharedDatasetAnswer = null;
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        a.Adapter.SharedDatasetHold = hold.Task;
        var second = Prior("987654321", attempt: 2);
        (await SubmitAsync(a, "sharing-code-run-2", new(), flowId, second)).Should().BeOfType<ConfigFlowResult.Poll>();
        await WaitUntilAsync(() => a.Adapter.SharedDatasetArrivals == 2);

        var adopted = await SubmitAsync(b, "sharing-code-run-2", new(), flowId, second);

        adopted.Should().BeOfType<ConfigFlowResult.Poll>("the first replica's read of this entry is still running");
        b.Adapter.SharedDatasetRequests.Should().BeEmpty();
        hold.SetResult();
        (await PollToEndAsync(b, flowId, second, attempt: 2)).Should().BeOfType<ConfigFlowResult.Finish>();
        b.Adapter.SharedDatasetRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task A_read_whose_instance_vanished_ends_interrupted_instead_of_being_started_again()
    {
        var (a, b, _) = await TwoReplicasAsync(new SharedCache());
        a.Adapter.SharedDatasetHold = new TaskCompletionSource().Task;
        var flowId = NewFlowId();
        await SubmitAsync(a, "sharing-code-run", new(), flowId, Prior(Code));
        await WaitUntilAsync(() => a.Adapter.SharedDatasetArrivals == 1);
        b.Time!.Advance(TimeSpan.FromMinutes(3));

        var result = await SubmitAsync(b, "sharing-code-run", new(), flowId, Prior(Code));

        result.Should().BeOfType<ConfigFlowResult.Error>().Which.Message.Should().Contain("interrupted").And.Contain("Generate a new one");
        b.Adapter.SharedDatasetRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task A_read_that_stored_the_network_and_vanished_before_recording_its_end_finishes_instead_of_interrupting()
    {
        var cache = new SharedCache();
        var (a, b, _) = await TwoReplicasAsync(cache);
        var flowId = NewFlowId();
        (await PollToEndAsync(a, flowId, Prior(Code))).Should().BeOfType<ConfigFlowResult.Finish>();
        cache.Rewrite(json => JsonSerializer.Serialize(JsonSerializer.Deserialize<MatterSharingCodeReadState>(json)! with { Outcome = null }));
        b.Time!.Advance(TimeSpan.FromMinutes(3));

        var result = await SubmitAsync(b, "sharing-code-run", new(), flowId, Prior(Code));

        result.Should().BeOfType<ConfigFlowResult.Finish>().Which.FinalConfig["networkName"].Should().Be("Nest");
        b.Adapter.SharedDatasetRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task A_refusal_that_ended_on_one_instance_is_reported_by_another_without_reading()
    {
        var (a, b, _) = await TwoReplicasAsync(new SharedCache());
        a.Adapter.SharedDatasetAnswer = request => new(request.CorrelationId, false, null, MatterSharedDatasetErrorCodes.Rejected);
        var flowId = NewFlowId();
        await PollToEndAsync(a, flowId, Prior(Code));

        var result = await PollToEndAsync(b, flowId, Prior(Code));

        result.Should().BeOfType<ConfigFlowResult.NextStep>().Which.Step.Description.Should().Contain("an attempt was used");
        b.Adapter.SharedDatasetRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task A_flow_polled_after_its_run_was_forgotten_still_gets_its_outcome_and_no_second_read()
    {
        var harness = await HarnessAsync(cache: new SharedCache());
        harness.Adapter.SharedDatasetAnswer = request => new(request.CorrelationId, false, null, MatterSharedDatasetErrorCodes.Consumed);
        var flowId = NewFlowId();
        await PollToEndAsync(harness, flowId, Prior(Code));
        harness.Time!.Advance(MatterCommissioningRuns.Retention + TimeSpan.FromMinutes(1));

        var late = await SubmitAsync(harness, "sharing-code-run", new(), flowId, Prior(Code));

        late.Should().BeOfType<ConfigFlowResult.NextStep>().Which.Step.Description.Should().Contain("used up");
        harness.Adapter.SharedDatasetRequests.Should().ContainSingle();
    }

    [Fact]
    public async Task A_run_that_loses_the_race_to_record_its_start_does_not_send_a_read()
    {
        var (a, b, _) = await TwoReplicasAsync(new SharedCache());
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        a.Adapter.SharedDatasetHold = hold.Task;
        var flowId = NewFlowId();
        await SubmitAsync(a, "sharing-code-run", new(), flowId, Prior(Code));
        await WaitUntilAsync(() => a.Adapter.SharedDatasetArrivals == 1);

        var result = await b.Plugin.RunSharingCodeAsync(flowId, new MatterSharingCodeRunInputs(Code, null), null, false, CancellationToken.None);

        result.Should().BeOfType<ConfigFlowResult.Poll>("the loser follows the marker while the winner reads");
        b.Adapter.SharedDatasetRequests.Should().BeEmpty();
        hold.SetResult();
    }

    [Fact]
    public async Task A_start_that_cannot_be_recorded_sends_no_read()
    {
        var harness = await HarnessAsync(cache: new SharedCache { FailTrySet = true });

        var result = await PollToEndAsync(harness, NewFlowId(), Prior(Code));

        result.Should().BeOfType<ConfigFlowResult.Error>();
        harness.Adapter.SharedDatasetRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task A_poll_that_cannot_tell_whether_a_read_started_does_not_start_one()
    {
        var cache = new SharedCache();
        var harness = await HarnessAsync(cache: cache);
        cache.FailGet = true;

        var result = await SubmitAsync(harness, "sharing-code-run", new(), NewFlowId(), Prior(Code));

        result.Should().BeOfType<ConfigFlowResult.Error>();
        harness.Adapter.SharedDatasetRequests.Should().BeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_shared_marker_holds_neither_the_code_nor_the_dataset(bool withCache)
    {
        var cache = withCache ? new SharedCache() : null;
        var storage = new FakeObjectStorage();
        var harness = MatterStateHarness.CreateWithManualTime(distributedCache: cache, storage: storage);
        await DeliverStatusAsync(harness, Status(MatterThreadSources.None, [Router("Nest", PanId)]));

        await PollToEndAsync(harness, NewFlowId(), Prior(Code));

        var stored = new List<string>(cache?.Values ?? []);
        await foreach (var key in storage.ListKeysAsync("matter-flow-state/"))
            stored.Add(Encoding.UTF8.GetString((await storage.GetBytesAsync(key))!));
        stored.Should().NotBeEmpty("the start was recorded");
        stored.Should().OnlyContain(v => !v.Contains(Code) && !v.Contains(FakeMatterAdapter.SharedDatasetTlv) && !v.Contains(NetworkKey));
    }

    [Fact]
    public async Task Markers_of_flows_the_host_has_long_forgotten_are_swept_from_object_storage()
    {
        var storage = new FakeObjectStorage();
        var harness = MatterStateHarness.CreateWithManualTime(storage: storage);
        await DeliverStatusAsync(harness, Status(MatterThreadSources.None, [Router("Nest", PanId)]));
        harness.Adapter.SharedDatasetAnswer = request => new(request.CorrelationId, false, null, MatterSharedDatasetErrorCodes.Rejected);
        await PollToEndAsync(harness, NewFlowId(), Prior(Code));
        harness.Time!.Advance(TimeSpan.FromHours(1));
        await DeliverStatusAsync(harness, Status(MatterThreadSources.None, [Router("Nest", PanId)]));

        await PollToEndAsync(harness, NewFlowId(), Prior(Code));

        var keys = new List<string>();
        await foreach (var key in storage.ListKeysAsync("matter-flow-state/")) keys.Add(key);
        keys.Should().ContainSingle();
    }

    [Theory]
    [InlineData("١٢٣٤٥٦٧٨٩")]
    [InlineData("１２３４５６７８９")]
    public async Task Digits_of_other_scripts_are_not_a_code_and_re_render_the_form(string typed)
    {
        var harness = await HarnessAsync();

        var result = await SubmitAsync(harness, "sharing-code-form", new() { ["SharingCode"] = typed });

        result.Should().BeOfType<ConfigFlowResult.Retry>();
        harness.Adapter.SharedDatasetRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task A_code_whose_check_digit_does_not_match_goes_on_with_a_warning_and_a_matching_one_has_none()
    {
        var harness = await HarnessAsync();
        var good = Enumerable.Range(0, 10).Select(d => "12345678" + d).Single(MatterSetupCodeHelpers.ValidateVerhoeff);
        var bad = "12345678" + (good[^1] == '0' ? '1' : '0');

        var withBad = (await SubmitAsync(harness, "sharing-code-form", new() { ["SharingCode"] = bad }))
            .Should().BeOfType<ConfigFlowResult.NextStep>().Subject.Step;
        var withGood = (await SubmitAsync(harness, "sharing-code-form", new() { ["SharingCode"] = good }))
            .Should().BeOfType<ConfigFlowResult.NextStep>().Subject.Step;

        withBad.Mode.Should().Be(ConfigFlowStepMode.Polling);
        withBad.Description.Should().Contain("check digit").And.NotContain(bad);
        withGood.Description.Should().NotContain("check digit");
    }

    [Fact]
    public async Task Several_hubs_at_run_time_with_none_chosen_says_so_instead_of_claiming_no_hub_offers_a_code()
    {
        var harness = await HarnessAsync();
        harness.Adapter.SharedDatasetAnswer = request => new(request.CorrelationId, false, null,
            MatterSharedDatasetErrorCodes.NotOffered, [new("Hall"), new("Kitchen")]);

        var result = await PollToEndAsync(harness, NewFlowId(), Prior(Code));

        result.Should().BeOfType<ConfigFlowResult.Error>().Which.Message.Should().Contain("pick the hub").And.NotContain("No hub is offering");
    }

    [Fact]
    public async Task A_network_that_appears_during_the_read_ends_network_present_and_says_the_code_is_used_up()
    {
        var harness = await HarnessAsync();
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Adapter.SharedDatasetHold = hold.Task;
        var flowId = NewFlowId();
        await SubmitAsync(harness, "sharing-code-run", new(), flowId, Prior(Code));
        await WaitUntilAsync(() => harness.Adapter.SharedDatasetArrivals == 1);
        await harness.Plugin.AcceptThreadNetworkAsync(MatterFakeDataset, "phone", null, false, CancellationToken.None);
        hold.SetResult();

        var result = await PollToEndAsync(harness, flowId, Prior(Code));

        result.Should().BeOfType<ConfigFlowResult.Error>().Which.Message.Should().Contain("already set").And.Contain("used up");
    }

    [Fact]
    public async Task A_run_cancelled_before_anything_was_sent_does_not_claim_the_code_may_be_used_up()
    {
        var harness = await HarnessAsync();
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        var result = await harness.Plugin.RunSharingCodeAsync(NewFlowId(), new MatterSharingCodeRunInputs(Code, null), null, false, cancelled.Token);

        result.Should().BeOfType<ConfigFlowResult.Error>().Which.Message.Should().Contain("stopping").And.NotContain("used up");
        harness.Adapter.SharedDatasetRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task The_code_and_the_dataset_reach_no_log_audit_entry_or_text_form_across_success_and_every_refusal()
    {
        var secrets = new[] { Code, FakeMatterAdapter.SharedDatasetTlv, NetworkKey };
        var outcomes = new string?[] { null, "sharing-code-rejected", "sharing-code-consumed", "sharing-code-timeout", "sharing-code-no-answer", "sharing-code-not-offered" };
        foreach (var outcome in outcomes)
        {
            var logs = new List<string>();
            var harness = await HarnessAsync(new CapturingLogger(logs));
            if (outcome is not null)
                harness.Adapter.SharedDatasetAnswer = request => new(request.CorrelationId, false, null, outcome);
            var results = new List<string>();

            var flowId = NewFlowId();
            var done = await PollToEndAsync(harness, flowId, Prior(Code));
            results.Add(JsonSerializer.Serialize(done, done.GetType()));
            results.Add(done.ToString()!);
            results.Add(new MatterSharingCodeRunInputs(Code, "Hall").ToString());
            results.Add(new MatterSharedDatasetRead("accepted", FakeMatterAdapter.SharedDatasetTlv).ToString());
            var audit = harness.Host.AuditSink.ReceivedCalls().Select(c => string.Join("|", c.GetArguments().Where(a => a is not CancellationToken).Select(a =>
                a is null ? "" : JsonSerializer.Serialize(a, a.GetType())))).ToList();

            foreach (var text in logs.Concat(audit).Concat(results))
                foreach (var secret in secrets)
                    text.Should().NotContainEquivalentOf(secret, $"outcome {outcome ?? "success"} must not leak it");
            logs.Should().NotBeEmpty("the run logs its outcome name, so the capture is live");
        }
    }

    [Fact]
    public async Task A_fault_inside_the_run_is_reported_without_the_exception_text()
    {
        var logs = new List<string>();
        var harness = await HarnessAsync(new CapturingLogger(logs));
        harness.Adapter.SharedDatasetAnswer = request => throw new InvalidOperationException("boom " + request.SharingCode);

        var result = await PollToEndAsync(harness, NewFlowId(), Prior(Code));

        result.Should().BeOfType<ConfigFlowResult.Error>().Which.Message.Should().NotContain(Code);
        logs.Should().NotContain(line => line.Contains(Code));
    }

    private const string MatterFakeDataset = FakeMatterAdapter.SharedDatasetTlv;

    private static async Task<MatterStateHarness> HarnessAsync(ILogger? logger = null, SharedCache? cache = null)
    {
        var harness = MatterStateHarness.CreateWithManualTime(distributedCache: cache, logger: logger);
        await DeliverStatusAsync(harness, Status(MatterThreadSources.None, [Router("Nest", PanId), Router("Nest", "1112131415161718")]));
        return harness;
    }

    private static async Task<(MatterStateHarness A, MatterStateHarness B, SharedCache? Cache)> TwoReplicasAsync(SharedCache? cache = null)
    {
        var storage = new FakeObjectStorage();
        var id = Guid.NewGuid();
        var a = MatterStateHarness.CreateWithManualTime(distributedCache: cache, storage: storage, instanceId: id);
        var b = MatterStateHarness.CreateWithManualTime(distributedCache: cache, storage: storage, instanceId: id);
        foreach (var harness in new[] { a, b })
            await DeliverStatusAsync(harness, Status(MatterThreadSources.None, [Router("Nest", PanId), Router("Nest", "1112131415161718")]));
        return (a, b, cache);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition() && DateTime.UtcNow < deadline) await Task.Delay(10);
        condition().Should().BeTrue("the run should have reached the adapter");
    }

    private sealed class SharedCache : IPluginDistributedCache
    {
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _entries = new(StringComparer.Ordinal);
        public bool FailTrySet { get; set; }
        public bool FailGet { get; set; }
        public IEnumerable<string> Values => _entries.Values;

        public void Rewrite(Func<string, string> change)
        {
            foreach (var key in _entries.Keys) _entries[key] = change(_entries[key]);
        }

        public Task<string?> GetAsync(string key, CancellationToken ct) =>
            FailGet ? throw new InvalidOperationException("cache down") : Task.FromResult(_entries.TryGetValue(key, out var v) ? v : null);

        public Task SetAsync(string key, string value, TimeSpan? ttl, CancellationToken ct)
        {
            _entries[key] = value;
            return Task.CompletedTask;
        }

        public Task<bool> TrySetAsync(string key, string value, TimeSpan? ttl, CancellationToken ct) =>
            FailTrySet ? throw new InvalidOperationException("cache down") : Task.FromResult(_entries.TryAdd(key, value));

        public Task<string?> GetDeleteAsync(string key, CancellationToken ct) => GetAsync(key, ct);

        public Task RemoveAsync(string key, CancellationToken ct)
        {
            _entries.TryRemove(key, out _);
            return Task.CompletedTask;
        }
    }

    private static bool Listed(MatterStateHarness harness) =>
        harness.Plugin.InstanceActionFlows.Any(f => f.ActionId == MatterSharingCodeActionFlow.Id);

    private static string NewFlowId() => $"flow-{Guid.NewGuid():N}";

    private static string RunStep(int attempt) => attempt == 1 ? "sharing-code-run" : $"sharing-code-run-{attempt}";

    private static IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>> Prior(string code, string? hub = null, int attempt = 1)
    {
        var answers = new Dictionary<string, object?> { ["SharingCode"] = code };
        if (hub is not null) answers["Hub"] = hub;
        return new Dictionary<string, IReadOnlyDictionary<string, object?>>
        {
            [attempt == 1 ? "sharing-code-form" : $"sharing-code-form-{attempt}"] = answers,
        };
    }

    private static Task<ConfigFlowResult> SubmitAsync(MatterStateHarness harness, string stepId,
        Dictionary<string, object?> answers, string? flowId = null,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>>? prior = null) =>
        SubmitToAsync(harness.Plugin.InstanceActionFlows.Single(f => f.ActionId == MatterSharingCodeActionFlow.Id),
            harness, stepId, answers, flowId, prior);

    private static Task<ConfigFlowResult> SubmitStaleAsync(MatterStateHarness harness, string stepId,
        Dictionary<string, object?> answers, string? flowId = null,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>>? prior = null) =>
        SubmitToAsync(new MatterSharingCodeActionFlow(harness.Plugin), harness, stepId, answers, flowId, prior);

    private static Task<ConfigFlowResult> SubmitToAsync(IInstanceActionFlow flow, MatterStateHarness harness, string stepId,
        Dictionary<string, object?> answers, string? flowId,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>>? prior)
    {
        return flow.SubmitAsync(stepId, answers, new InstanceActionContext
        {
            FlowId = flowId ?? NewFlowId(),
            UserId = Guid.NewGuid(),
            PluginInstanceId = harness.InstanceId,
            ActionId = flow.ActionId,
            PriorStepAnswers = prior ?? new Dictionary<string, IReadOnlyDictionary<string, object?>>(),
            HostServices = harness.Host,
        }, CancellationToken.None);
    }

    private static async Task<ConfigFlowStep> FormAsync(MatterStateHarness harness) =>
        (await SubmitAsync(harness, "sharing-code-intro", new())).Should().BeOfType<ConfigFlowResult.NextStep>().Subject.Step;

    private static async Task FinishWithoutPollingAsync(MatterStateHarness harness, string flowId)
    {
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Adapter.SharedDatasetHold = hold.Task;
        (await SubmitAsync(harness, "sharing-code-run", new(), flowId, Prior(Code))).Should().BeOfType<ConfigFlowResult.Poll>();
        harness.Adapter.SharedDatasetHold = null;
        hold.SetResult();
        await WaitUntilEndedAsync(harness, flowId);
    }

    private static async Task WaitUntilEndedAsync(MatterStateHarness harness, string flowId)
    {
        var run = harness.Plugin.SharingCodeRuns.Find(flowId);
        run.Should().NotBeNull("the submit armed a run for this flow");
        await run!.WaitAsync(TimeSpan.FromSeconds(30));
        harness.Plugin.SharingCodeRuns.HasEnded(flowId).Should().BeTrue();
    }

    private static async Task<ConfigFlowResult> PollToEndAsync(MatterStateHarness harness, string flowId,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>> prior, bool stale = false, int attempt = 1)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        ConfigFlowResult result;
        do
        {
            result = await (stale
                ? SubmitStaleAsync(harness, RunStep(attempt), new(), flowId, prior)
                : SubmitAsync(harness, RunStep(attempt), new(), flowId, prior));
            if (result is ConfigFlowResult.Poll) await Task.Delay(10);
        } while (result is ConfigFlowResult.Poll && DateTime.UtcNow < deadline);
        return result;
    }

    private static RepairFlowContext RepairContext(MatterStateHarness harness, string flowId,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>> prior) => new()
        {
            FlowId = flowId,
            UserId = Guid.NewGuid(),
            PluginInstanceId = harness.InstanceId,
            RepairFlowId = MatterPlugin.ThreadRepairFlowId,
            IssueId = Guid.NewGuid(),
            PriorStepAnswers = prior,
            HostServices = harness.Host,
        };

    private static MatterThreadStatusEvent Status(string source, IReadOnlyList<MatterBorderRouter> routers) =>
        new(true, "Nest", null, DateTimeOffset.UtcNow) { Source = source, BorderRouters = routers };

    private static MatterBorderRouter Router(string name, string pan) =>
        new("unrelated router instance", "AABBCCDDEEFF0011", pan) { NetworkName = name };

    private static Task DeliverStatusAsync(MatterStateHarness harness, MatterThreadStatusEvent status) =>
        harness.Plugin.IngestAdapterDataFrameAsync(MatterAdapterSessionFrames.DataKinds.ThreadStatus,
            JsonSerializer.Serialize(status, MatterAdapterSessionFrames.PayloadOptions));
}
