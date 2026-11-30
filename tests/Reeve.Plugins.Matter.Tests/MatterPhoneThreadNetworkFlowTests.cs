using System.Text.Json;
using AwesomeAssertions;
using NSubstitute;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;
using Reeve.PluginAbstractions.Actions;
using Reeve.PluginAbstractions.Configuration;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterPhoneThreadNetworkFlowTests
{
    private const string PanId = "0102030405060708";
    private const string OtherPanId = "1112131415161718";
    private const string Dataset = FakeMatterAdapter.SharedDatasetTlv;
    private const string NetworkKey = "000102030405060708090A0B0C0D0E0F";

    [Fact]
    public async Task The_flow_is_listed_for_phones_only_and_asks_for_one_client_value_with_the_meshes_the_plugin_sees()
    {
        var harness = await HarnessAsync();

        var flow = harness.Plugin.InstanceActionFlows.Should().ContainSingle(f => f.ActionId == MatterPhoneThreadNetworkActionFlow.Id).Subject;

        flow.Label.Should().Be("Use this phone's Thread network");
        flow.RequiredClientCapability.Should().Be("thread.active-operational-dataset");
        flow.StartStep.Mode.Should().Be(ConfigFlowStepMode.ClientValue);
        flow.StartStep.ClientValueKind.Should().Be("thread.active-operational-dataset");
        flow.StartStep.ClientValueHints.Should().Contain("extendedPanIds", PanId + "," + OtherPanId)
            .And.Contain("networkNames", "Nest,Home");
    }

    [Fact]
    public async Task No_other_flow_is_gated_on_a_client_capability()
    {
        var harness = await HarnessAsync();

        harness.Plugin.InstanceActionFlows.Where(f => f.RequiredClientCapability is not null)
            .Should().ContainSingle().Which.ActionId.Should().Be(MatterPhoneThreadNetworkActionFlow.Id);
    }

    [Fact]
    public async Task The_hints_list_each_mesh_once_in_matching_order_and_never_break_the_comma_separation()
    {
        var harness = MatterStateHarness.CreateWithManualTime();
        await DeliverStatusAsync(harness, Status(MatterThreadSources.None,
            Router("One, Two", PanId), Router("Dup", PanId.ToLowerInvariant()), Router(null, OtherPanId),
            Router("Bad", "not-a-pan-id"), Router("Hex prefix", "0x" + "AABBCCDDEEFF0011")));

        var hints = harness.Plugin.PhoneThreadHints();

        hints["extendedPanIds"].Split(',').Should().Equal(PanId, OtherPanId, "AABBCCDDEEFF0011");
        hints["networkNames"].Split(',').Should().Equal("One  Two", "", "Hex prefix");
    }

    [Fact]
    public void The_hints_are_empty_lists_before_any_mesh_is_seen()
    {
        var harness = MatterStateHarness.CreateWithManualTime();

        harness.Plugin.PhoneThreadHints().Should().Contain("extendedPanIds", "").And.Contain("networkNames", "");
    }

    [Fact]
    public async Task A_replica_that_does_not_hold_the_adapter_session_offers_the_meshes_its_checkpoint_carries()
    {
        var harness = MatterStateHarness.CreateWithManualTime();
        harness.Adapter.Ownership = WorkloadSessionOwnership.Remote;
        await harness.Plugin.PreflightThreadNetworkAsync(replacing: false, CancellationToken.None);
        typeof(MatterPlugin).GetField("_lastThreadStatus",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .SetValue(harness.Plugin, Status(MatterThreadSources.None, Router("Nest", PanId), Router("Home", OtherPanId)));

        var flow = harness.Plugin.InstanceActionFlows.Should().ContainSingle(f => f.ActionId == MatterPhoneThreadNetworkActionFlow.Id).Subject;

        flow.StartStep.ClientValueHints.Should().Contain("extendedPanIds", PanId + "," + OtherPanId)
            .And.Contain("networkNames", "Nest,Home");
    }

    [Fact]
    public async Task The_phone_flow_is_listed_exactly_when_the_sharing_code_flow_is()
    {
        foreach (var (name, setUp) in new (string, Func<MatterStateHarness, Task>)[]
        {
            ("nothing in the way", _ => Task.CompletedTask),
            ("a dataset source", h => DeliverStatusAsync(h, Status(MatterThreadSources.Dataset, Router("Nest", PanId)))),
            ("a border router source", h => DeliverStatusAsync(h, Status(MatterThreadSources.BorderRouter, Router("Nest", PanId)))),
            ("an imported network", h => h.Plugin.AcceptThreadNetworkAsync(Dataset, "phone", null, false, CancellationToken.None)),
        })
        {
            var harness = await HarnessAsync();
            await setUp(harness);

            Listed(harness, MatterPhoneThreadNetworkActionFlow.Id).Should().Be(Listed(harness, MatterSharingCodeActionFlow.Id), name);
        }
    }

    [Fact]
    public async Task The_flow_accepts_the_answer_as_the_JsonElement_the_host_hands_over_HTTP()
    {
        var harness = await HarnessAsync();
        var flow = harness.Plugin.InstanceActionFlows.Single(f => f.ActionId == MatterPhoneThreadNetworkActionFlow.Id);
        var answer = JsonDocument.Parse(JsonSerializer.Serialize(Dataset)).RootElement;

        var result = await flow.SubmitAsync(MatterPhoneThreadNetworkActionFlow.StepValue,
            new Dictionary<string, object?> { ["value"] = answer }, Context(harness), CancellationToken.None);

        result.Should().BeOfType<ConfigFlowResult.Finish>();
        harness.Plugin.ImportedThreadNetwork.Should().NotBeNull();
    }

    [Fact]
    public async Task The_flow_leaves_the_menu_once_a_network_is_stored_and_forget_is_offered()
    {
        var harness = await HarnessAsync();
        Listed(harness, MatterPhoneThreadNetworkActionFlow.Id).Should().BeTrue();

        await SubmitAsync(harness, Dataset);

        Listed(harness, MatterPhoneThreadNetworkActionFlow.Id).Should().BeFalse();
        Listed(harness, "matter-forget-thread-network").Should().BeTrue();
    }

    [Fact]
    public async Task A_phone_that_drops_while_the_adapter_applies_the_network_still_has_it_stored_and_audited()
    {
        var harness = await HarnessAsync();
        using var request = new CancellationTokenSource();
        harness.Adapter.OnCommand = command =>
        {
            if (command.CommandKind == MatterAdapterSessionFrames.CommandKinds.SetThreadNetwork) request.Cancel();
        };

        var result = await SubmitAsync(harness, Dataset, token: request.Token);

        result.Should().BeOfType<ConfigFlowResult.Finish>();
        harness.Adapter.ThreadNetworkRequests.Should().ContainSingle();
        harness.Plugin.ImportedThreadNetwork.Should().NotBeNull();
        await harness.Host.AuditSink.Received(1).WriteAsync("matter.thread-network.accepted", "PluginInstance",
            Arg.Any<Guid?>(), Arg.Any<Guid?>(), Arg.Any<object?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_phone_that_drops_after_the_network_is_stored_still_has_the_import_audited()
    {
        var harness = await HarnessAsync();
        using var request = new CancellationTokenSource();
        harness.Host.AuditSink.WriteAsync("matter.thread-network.accepted", Arg.Any<string>(), Arg.Any<Guid?>(), Arg.Any<Guid?>(),
            Arg.Any<object?>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            request.Cancel();
            call.ArgAt<CancellationToken>(5).ThrowIfCancellationRequested();
            return Task.CompletedTask;
        });

        var result = await SubmitAsync(harness, Dataset, token: request.Token);

        result.Should().BeOfType<ConfigFlowResult.Finish>();
        harness.Plugin.ImportedThreadNetwork.Should().NotBeNull();
    }

    [Fact]
    public async Task A_phone_that_drops_after_the_network_is_stored_and_the_plugin_then_stops_still_has_the_import_audited()
    {
        var harness = await HarnessAsync();
        harness.Host.IssueRegistry.ClearIssueAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            CancelPluginLifetime(harness);
            return Task.CompletedTask;
        });
        var audited = 0;
        harness.Host.AuditSink.WriteAsync("matter.thread-network.accepted", Arg.Any<string>(), Arg.Any<Guid?>(), Arg.Any<Guid?>(),
            Arg.Any<object?>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            call.ArgAt<CancellationToken>(5).ThrowIfCancellationRequested();
            audited++;
            return Task.CompletedTask;
        });

        var result = await SubmitAsync(harness, Dataset);

        result.Should().BeOfType<ConfigFlowResult.Finish>();
        harness.Plugin.ImportedThreadNetwork.Should().NotBeNull();
        audited.Should().Be(1);
    }

    [Fact]
    public async Task A_phone_whose_import_audit_runs_past_its_bound_still_gets_the_network_stored_and_no_error()
    {
        var harness = await HarnessAsync();
        harness.Host.AuditSink.WriteAsync("matter.thread-network.accepted", Arg.Any<string>(), Arg.Any<Guid?>(), Arg.Any<Guid?>(),
            Arg.Any<object?>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            harness.Time!.Advance(MatterPlugin.ThreadNetworkTailBound);
            call.ArgAt<CancellationToken>(5).ThrowIfCancellationRequested();
            return Task.CompletedTask;
        });

        var result = await SubmitAsync(harness, Dataset);

        result.Should().BeOfType<ConfigFlowResult.Finish>();
        harness.Plugin.ImportedThreadNetwork.Should().NotBeNull();
    }

    [Fact]
    public async Task A_forget_whose_issue_clear_runs_past_its_bound_still_forgets_and_is_audited()
    {
        var harness = await HarnessAsync();
        await SubmitAsync(harness, Dataset);
        harness.Host.IssueRegistry.ClearIssueAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            harness.Time!.Advance(MatterPlugin.ThreadNetworkTailBound);
            call.ArgAt<CancellationToken>(1).ThrowIfCancellationRequested();
            return Task.CompletedTask;
        });

        var outcome = await harness.Plugin.ForgetThreadNetworkAsync(null, CancellationToken.None);

        outcome.Should().Be("forgotten");
        harness.Plugin.ImportedThreadNetwork.Should().BeNull();
        await harness.Host.AuditSink.Received(1).WriteAsync("matter.thread-network.forgotten", "PluginInstance",
            Arg.Any<Guid?>(), Arg.Any<Guid?>(), Arg.Any<object?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_plugin_that_stops_while_the_adapter_applies_a_network_puts_the_previous_one_back()
    {
        var harness = await HarnessAsync();
        CancelPluginLifetimeOnFirstSetNetwork(harness);

        var submit = () => SubmitAsync(harness, Dataset);

        await submit.Should().ThrowAsync<OperationCanceledException>();
        harness.Adapter.ThreadNetworkRequests.Select(r => r.OperationalDatasetTlv).Should().Equal(Dataset, null);
        harness.Plugin.ImportedThreadNetwork.Should().BeNull();
    }

    [Fact]
    public async Task A_plugin_that_stops_while_the_adapter_forgets_a_network_puts_it_back()
    {
        var harness = await HarnessAsync();
        await SubmitAsync(harness, Dataset);
        CancelPluginLifetimeOnFirstSetNetwork(harness);

        var forget = () => harness.Plugin.ForgetThreadNetworkAsync(null, CancellationToken.None);

        await forget.Should().ThrowAsync<OperationCanceledException>();
        harness.Adapter.ThreadNetworkRequests.Select(r => r.OperationalDatasetTlv).Should().Equal(Dataset, null, Dataset);
        harness.Plugin.ImportedThreadNetwork.Should().NotBeNull();
    }

    [Fact]
    public async Task A_phone_that_submits_again_after_a_slow_submit_stored_the_network_is_refused_and_nothing_is_sent_twice()
    {
        var harness = await HarnessAsync();
        var flow = new MatterPhoneThreadNetworkActionFlow(harness.Plugin);
        await SubmitToAsync(flow, harness, Dataset);

        var again = await SubmitToAsync(flow, harness, Dataset);

        again.Should().BeOfType<ConfigFlowResult.Error>().Which.Message.Should().Be(MatterThreadOutcomeText.For("network-present"));
        harness.Adapter.ThreadNetworkRequests.Should().ContainSingle();
    }

    [Fact]
    public async Task A_phone_that_is_gone_before_the_network_is_sent_changes_nothing()
    {
        var harness = await HarnessAsync();
        using var request = new CancellationTokenSource();
        await request.CancelAsync();

        var submit = () => SubmitAsync(harness, Dataset, token: request.Token);

        await submit.Should().ThrowAsync<OperationCanceledException>();
        harness.Adapter.ThreadNetworkRequests.Should().BeEmpty();
        harness.Plugin.ImportedThreadNetwork.Should().BeNull();
    }

    [Fact]
    public async Task A_stale_menu_with_an_invalid_value_is_told_a_network_is_already_set()
    {
        var harness = await HarnessAsync();
        await harness.Plugin.AcceptThreadNetworkAsync(Dataset, "sharing-code", null, false, CancellationToken.None);

        var result = await SubmitToAsync(new MatterPhoneThreadNetworkActionFlow(harness.Plugin), harness, "0102");

        result.Should().BeOfType<ConfigFlowResult.Error>().Which.Message.Should().Be(MatterThreadOutcomeText.For("network-present"));
    }

    [Fact]
    public async Task The_value_is_accepted_with_origin_phone_and_the_flow_finishes_with_name_pan_id_and_origin()
    {
        var harness = await HarnessAsync();
        var actor = Guid.NewGuid();

        var result = await SubmitAsync(harness, " " + Dataset + "\n", actor);

        var finish = result.Should().BeOfType<ConfigFlowResult.Finish>().Subject;
        finish.FinalConfig["networkName"].Should().Be("Nest");
        finish.FinalConfig["extendedPanId"]!.ToString().Should().BeEquivalentTo(PanId);
        finish.FinalConfig["origin"].Should().Be("phone");
        harness.Plugin.ImportedThreadNetwork.Should().NotBeNull();
        harness.Plugin.ImportedThreadNetwork!.Origin.Should().Be("phone");
        harness.Plugin.ImportedThreadNetwork.ActorUserId.Should().Be(actor);
        harness.Adapter.ThreadNetworkRequests.Should().ContainSingle().Which.OperationalDatasetTlv.Should().Be(Dataset);
        await harness.Host.AuditSink.Received(1).WriteAsync("matter.thread-network.accepted", "PluginInstance",
            Arg.Any<Guid?>(), Arg.Any<Guid?>(), Arg.Any<object?>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("invalid-dataset")]
    [InlineData("mesh-not-seen")]
    [InlineData("network-present")]
    [InlineData("source-configured")]
    [InlineData("cannot-verify")]
    public async Task A_refusal_reaches_the_phone_as_the_same_sentence_the_sharing_code_flow_gives(string outcome)
    {
        var harness = outcome == "cannot-verify" ? MatterStateHarness.CreateWithManualTime() : await HarnessAsync();
        var value = Dataset;
        switch (outcome)
        {
            case "invalid-dataset": value = "0102"; break;
            case "mesh-not-seen":
                await DeliverStatusAsync(harness, Status(MatterThreadSources.None, Router("Other", "AAAAAAAAAAAAAAAA")));
                break;
            case "network-present":
                await harness.Plugin.AcceptThreadNetworkAsync(Dataset, "sharing-code", null, false, CancellationToken.None);
                break;
            case "source-configured":
                await DeliverStatusAsync(harness, Status(MatterThreadSources.Dataset, Router("Nest", PanId)));
                break;
        }

        var result = await SubmitToAsync(new MatterPhoneThreadNetworkActionFlow(harness.Plugin), harness, value);

        var error = result.Should().BeOfType<ConfigFlowResult.Error>().Subject;
        error.Message.Should().StartWith(MatterThreadOutcomeText.For(outcome, outcome == "mesh-not-seen" ? ["Other (AAAAAAAAAAAAAAAA)"] : null));
        harness.Adapter.ThreadNetworkRequests.Count.Should().Be(outcome == "network-present" ? 1 : 0, "a refusal sends nothing to the adapter");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task A_submit_with_no_value_ends_with_an_error_and_stores_nothing(string? value)
    {
        var harness = await HarnessAsync();

        var result = await SubmitToAsync(new MatterPhoneThreadNetworkActionFlow(harness.Plugin), harness, value);

        result.Should().BeOfType<ConfigFlowResult.Error>();
        harness.Plugin.ImportedThreadNetwork.Should().BeNull();
    }

    [Fact]
    public async Task An_unknown_step_ends_with_an_error()
    {
        var harness = await HarnessAsync();
        var flow = new MatterPhoneThreadNetworkActionFlow(harness.Plugin);

        var result = await flow.SubmitAsync("other", new Dictionary<string, object?> { ["value"] = Dataset }, Context(harness), CancellationToken.None);

        result.Should().BeOfType<ConfigFlowResult.Error>();
        harness.Plugin.ImportedThreadNetwork.Should().BeNull();
    }

    [Fact]
    public async Task The_dataset_and_its_key_reach_no_log_audit_entry_start_step_or_result_across_success_and_refusals()
    {
        var secrets = new[] { Dataset, NetworkKey };
        foreach (var scenario in new[] { "success", "invalid", "network-present", "source-configured" })
        {
            var logs = new List<string>();
            var harness = MatterStateHarness.CreateWithManualTime(logger: new CapturingLogger(logs));
            await DeliverStatusAsync(harness, Status(scenario == "source-configured" ? MatterThreadSources.Dataset : MatterThreadSources.None,
                Router("Nest", PanId)));
            if (scenario == "network-present")
                await harness.Plugin.AcceptThreadNetworkAsync(Dataset, "sharing-code", null, false, CancellationToken.None);
            var texts = new List<string>();

            var flow = new MatterPhoneThreadNetworkActionFlow(harness.Plugin);
            texts.Add(JsonSerializer.Serialize(flow.StartStep, flow.StartStep.GetType()));
            var result = await SubmitToAsync(flow, harness, scenario == "invalid" ? "0102" + NetworkKey : Dataset);
            texts.Add(JsonSerializer.Serialize(result, result.GetType()));
            texts.Add(result.ToString()!);
            var audit = harness.Host.AuditSink.ReceivedCalls().Select(c => string.Join("|", c.GetArguments()
                .Where(a => a is not CancellationToken).Select(a => a is null ? "" : JsonSerializer.Serialize(a, a.GetType())))).ToList();

            foreach (var text in logs.Concat(audit).Concat(texts))
                foreach (var secret in secrets)
                    text.Should().NotContainEquivalentOf(secret, $"scenario {scenario} must not leak it");
        }
    }

    private static void CancelPluginLifetime(MatterStateHarness harness) =>
        typeof(MatterPlugin).GetMethod("CancelLifetime", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .Invoke(harness.Plugin, null);

    private static void CancelPluginLifetimeOnFirstSetNetwork(MatterStateHarness harness)
    {
        var fired = false;
        harness.Adapter.OnCommand = command =>
        {
            if (command.CommandKind != MatterAdapterSessionFrames.CommandKinds.SetThreadNetwork || fired) return;
            fired = true;
            CancelPluginLifetime(harness);
        };
    }

    private static async Task<MatterStateHarness> HarnessAsync()
    {
        var harness = MatterStateHarness.CreateWithManualTime();
        await DeliverStatusAsync(harness, Status(MatterThreadSources.None, Router("Nest", PanId), Router("Home", OtherPanId)));
        return harness;
    }

    private static bool Listed(MatterStateHarness harness, string actionId) =>
        harness.Plugin.InstanceActionFlows.Any(f => f.ActionId == actionId);

    private static Task<ConfigFlowResult> SubmitAsync(MatterStateHarness harness, string? value, Guid? user = null,
        CancellationToken token = default) =>
        SubmitToAsync(harness.Plugin.InstanceActionFlows.Single(f => f.ActionId == MatterPhoneThreadNetworkActionFlow.Id),
            harness, value, user, token);

    private static Task<ConfigFlowResult> SubmitToAsync(IInstanceActionFlow flow, MatterStateHarness harness, string? value,
        Guid? user = null, CancellationToken token = default) =>
        flow.SubmitAsync(MatterPhoneThreadNetworkActionFlow.StepValue,
            new Dictionary<string, object?> { ["value"] = value }, Context(harness, user), token);

    private static InstanceActionContext Context(MatterStateHarness harness, Guid? user = null) => new()
    {
        FlowId = Guid.NewGuid().ToString("N"),
        UserId = user ?? Guid.NewGuid(),
        PluginInstanceId = harness.InstanceId,
        ActionId = MatterPhoneThreadNetworkActionFlow.Id,
        PriorStepAnswers = new Dictionary<string, IReadOnlyDictionary<string, object?>>(),
        HostServices = harness.Host,
    };

    private static MatterThreadStatusEvent Status(string? source, params MatterBorderRouter[] routers) =>
        new(true, "Nest", null, DateTimeOffset.UtcNow) { Source = source, BorderRouters = routers };

    private static MatterBorderRouter Router(string? name, string pan) =>
        new("unrelated router instance", "AABBCCDDEEFF0011", pan) { NetworkName = name };

    private static Task DeliverStatusAsync(MatterStateHarness harness, MatterThreadStatusEvent status) =>
        harness.Plugin.IngestAdapterDataFrameAsync(MatterAdapterSessionFrames.DataKinds.ThreadStatus,
            JsonSerializer.Serialize(status, MatterAdapterSessionFrames.PayloadOptions));
}
