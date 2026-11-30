using System.Collections.Concurrent;
using System.Text.Json.Serialization.Metadata;
using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Reeve.Adapters.Protocol;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;
using Reeve.PluginAbstractions.Actions;
using Reeve.PluginAbstractions.Configuration;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterCommissionAbortTests
{
    private const string StepRun = "commission-run";

    [Fact]
    public async Task Starting_a_second_pairing_asks_the_adapter_to_stop_the_first_and_reports_why()
    {
        var (plugin, adapter) = Build();
        var first = Context("flow-1");
        await PollAsync(plugin, first);
        var firstPairing = await adapter.NextCommissionAsync();

        await PollAsync(plugin, Context("flow-2"));

        (await adapter.CancelRequestedForAsync(firstPairing)).Should().BeTrue("the adapter holds the pairing until told");
        var outcome = await PollToCompletionAsync(plugin, first);
        outcome.Should().BeOfType<ConfigFlowResult.Error>().Which.Message.Should().Contain("newer one");
    }

    [Fact]
    public async Task A_pairing_the_adapter_finished_anyway_is_still_recorded()
    {
        var (plugin, adapter) = Build();
        adapter.PairsAnywayOnCancel = true;
        var first = Context("flow-1");
        await PollAsync(plugin, first);
        await adapter.NextCommissionAsync();

        await PollAsync(plugin, Context("flow-2"));

        (await PollToCompletionAsync(plugin, first)).Should().BeOfType<ConfigFlowResult.Finish>();
    }

    [Fact]
    public async Task A_flow_nobody_polls_any_more_has_its_pairing_stopped()
    {
        var time = new ManualTimeProvider();
        var (plugin, adapter) = Build(time);
        var flow = Context("flow-1");
        await PollAsync(plugin, flow);
        var pairing = await adapter.NextCommissionAsync();

        time.Advance(TimeSpan.FromSeconds(170));

        (await adapter.CancelRequestedForAsync(pairing)).Should().BeTrue();
        (await PollToCompletionAsync(plugin, flow)).Should().BeOfType<ConfigFlowResult.Error>()
            .Which.Message.Should().Contain("nothing was checking");
    }

    [Fact]
    public async Task A_flow_that_keeps_being_polled_is_left_running()
    {
        var time = new ManualTimeProvider();
        var (plugin, adapter) = Build(time);
        var flow = Context("flow-1");
        await PollAsync(plugin, flow);
        var pairing = await adapter.NextCommissionAsync();

        for (var i = 0; i < 100; i++)
        {
            time.Advance(TimeSpan.FromSeconds(3));
            await PollAsync(plugin, flow);
        }

        (await adapter.CancelRequestedForAsync(pairing, TimeSpan.FromMilliseconds(200))).Should().BeFalse();
    }

    [Fact]
    public async Task A_caller_that_leaves_an_op_is_not_the_command_plane_going_down()
    {
        var (plugin, _) = Build();
        using var cts = new CancellationTokenSource();

        var pending = plugin.OtaAvailableAsync(null, cts.Token);
        cts.Cancel();

        await pending.Invoking(task => task).Should().ThrowAsync<OperationCanceledException>();
        MatterPluginTestSeam.CommandPlaneDown(plugin).Should().BeFalse();
    }

    [Fact]
    public async Task The_status_page_answers_inside_the_hosts_budget_while_the_adapter_is_busy_pairing()
    {
        var time = new ManualTimeProvider();
        var (plugin, adapter) = Build(time);
        await PollAsync(plugin, Context("flow-1"));
        await adapter.NextCommissionAsync();
        var hostBudget = TimeSpan.FromSeconds(3);
        using var hostCancel = new CancellationTokenSource(hostBudget, time);

        var parkedAt = time.TimerCount;
        var view = plugin.BuildViewAsync("status", hostCancel.Token);
        var waited = TimeSpan.Zero;
        while (!view.IsCompleted)
        {
            await UntilAsync(() => view.IsCompleted || time.TimerCount > parkedAt);
            if (view.IsCompleted) break;
            var step = MatterPlugin.FirmwareWaitBudget(waited);
            time.Advance(step);
            waited += step;
            await UntilAsync(() => view.IsCompleted || time.TimerCount <= parkedAt);
            waited.Should().BeLessThan(hostBudget, "the view must not need the whole of the host's budget");
        }

        view.IsCompletedSuccessfully.Should().BeTrue("the view must finish, not be cancelled by the host");
        waited.Should().BeLessThan(hostBudget);
        (await view)!.Payload.Should().Contain("Firmware information unavailable");
        MatterPluginTestSeam.CommandPlaneDown(plugin).Should().BeFalse();
    }

    [Fact]
    public async Task A_pairing_started_by_someone_else_is_not_stopped_by_a_newer_one()
    {
        var (plugin, adapter) = Build();
        var theirs = Context("flow-theirs", user: Guid.NewGuid());
        await PollAsync(plugin, theirs);
        var theirPairing = await adapter.NextCommissionAsync();

        await PollAsync(plugin, Context("flow-mine"));

        (await adapter.CancelRequestedForAsync(theirPairing, TimeSpan.FromMilliseconds(200))).Should().BeFalse();
    }

    [Fact]
    public async Task A_stop_that_lands_before_the_command_leaves_sends_neither_the_command_nor_a_cancel()
    {
        var (plugin, adapter) = Build();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var audit = Substitute.For<IPluginAuditSink>();
        audit.WriteAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Guid?>(), Arg.Any<Guid?>(),
            Arg.Any<object?>(), Arg.Any<CancellationToken>()).Returns(_ => gate.Task);
        var flow = Context("flow-1", auditSink: audit);

        await PollAsync(plugin, flow);
        plugin.CommissioningRuns.RequestStop("flow-1", MatterCommissionActionFlow.StopSuperseded);
        gate.SetResult();

        (await PollToCompletionAsync(plugin, flow)).Should().BeOfType<ConfigFlowResult.Error>()
            .Which.Message.Should().Contain("newer one");
        adapter.CommissionsSent.Should().Be(0);
        adapter.CancelsSent.Should().Be(0);
    }

    [Fact]
    public async Task A_pairing_the_adapter_refused_as_busy_tells_the_operator_to_wait_not_to_reset_the_device()
    {
        var (plugin, adapter) = Build();
        adapter.AnswerBusy = true;
        var flow = Context("flow-1");

        var outcome = await PollToCompletionAsync(plugin, flow);

        outcome.Should().BeOfType<ConfigFlowResult.Error>().Which.Message.Should().Contain("Another pairing")
            .And.NotContain("pairing mode");
    }

    [Fact]
    public async Task A_pairing_dropped_with_its_session_tells_the_operator_to_start_again_not_to_reset_the_device()
    {
        var (plugin, adapter) = Build();
        adapter.AnswerSessionLost = true;

        var outcome = await PollToCompletionAsync(plugin, Context("flow-1"));

        outcome.Should().BeOfType<ConfigFlowResult.Error>().Which.Message.Should().Contain("dropped")
            .And.NotContain("pairing mode");
    }

    [Fact]
    public async Task A_flow_whose_browser_went_quiet_for_a_while_is_left_running()
    {
        var time = new ManualTimeProvider();
        var (plugin, adapter) = Build(time);
        var flow = Context("flow-1");
        await PollAsync(plugin, flow);
        var pairing = await adapter.NextCommissionAsync();

        time.Advance(TimeSpan.FromMinutes(2));

        (await adapter.CancelRequestedForAsync(pairing, TimeSpan.FromMilliseconds(200))).Should().BeFalse();
    }

    [Fact]
    public async Task A_pairing_that_finished_before_a_stop_took_hold_is_reported_as_paired_when_the_bookkeeping_is_cut_short()
    {
        var (plugin, adapter) = Build();
        adapter.PairsAnywayOnCancel = true;
        var audit = Substitute.For<IPluginAuditSink>();
        audit.WriteAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Guid?>(), Arg.Any<Guid?>(),
            Arg.Any<object?>(), Arg.Any<CancellationToken>()).Returns(call =>
            call.ArgAt<string>(0) == "matter.commissioning.succeeded"
                ? Task.FromException(new OperationCanceledException())
                : Task.CompletedTask);
        var first = Context("flow-1", auditSink: audit);
        await PollAsync(plugin, first);
        await adapter.NextCommissionAsync();

        await PollAsync(plugin, Context("flow-2"));

        var outcome = await PollToCompletionAsync(plugin, first);
        outcome.Should().BeOfType<ConfigFlowResult.Error>().Which.Message.Should().Contain("Do not reset the device")
            .And.NotContain("newer one");
    }

    [Fact]
    public void The_firmware_section_waits_at_most_a_second_and_a_half_and_never_past_what_is_left_of_the_hosts_budget()
    {
        MatterPlugin.FirmwareWaitBudget(TimeSpan.Zero).Should().Be(TimeSpan.FromMilliseconds(1500));

        for (var elapsedMs = 0; elapsedMs <= 6000; elapsedMs += 100)
        {
            var elapsed = TimeSpan.FromMilliseconds(elapsedMs);
            var wait = MatterPlugin.FirmwareWaitBudget(elapsed);

            wait.Should().BeGreaterThanOrEqualTo(TimeSpan.Zero);
            (wait == TimeSpan.Zero || elapsed + wait < MatterPlugin.HostViewBudget).Should().BeTrue(
                $"after {elapsedMs} ms of other sections the wait must end before the host cancels the view");
        }

        MatterPlugin.FirmwareWaitBudget(TimeSpan.FromSeconds(2)).Should().BeLessThan(TimeSpan.FromMilliseconds(1500));
    }

    [Fact]
    public async Task A_flow_the_host_ended_has_its_pairing_stopped_once_and_the_operator_is_told_why()
    {
        var (plugin, adapter) = Build();
        var flow = Context("flow-1");
        await PollAsync(plugin, flow);
        var pairing = await adapter.NextCommissionAsync();

        await EndFlowAsync(plugin, "flow-1");
        await EndFlowAsync(plugin, "flow-1");

        (await adapter.CancelRequestedForAsync(pairing)).Should().BeTrue();
        (await PollToCompletionAsync(plugin, flow)).Should().BeOfType<ConfigFlowResult.Error>()
            .Which.Message.Should().Contain("action was ended");
        adapter.CancelsSent.Should().Be(1);
    }

    [Theory]
    [InlineData(ConfigFlowEndReason.Aborted)]
    [InlineData(ConfigFlowEndReason.TimedOut)]
    [InlineData(ConfigFlowEndReason.Expired)]
    [InlineData(ConfigFlowEndReason.Failed)]
    public async Task Every_reason_the_host_ends_a_flow_for_stops_its_pairing(ConfigFlowEndReason reason)
    {
        var (plugin, adapter) = Build();
        await PollAsync(plugin, Context("flow-1"));
        var pairing = await adapter.NextCommissionAsync();

        await EndFlowAsync(plugin, "flow-1", reason);

        (await adapter.CancelRequestedForAsync(pairing)).Should().BeTrue();
    }

    [Fact]
    public async Task A_notice_for_a_flow_whose_pairing_already_ended_sends_nothing()
    {
        var (plugin, adapter) = Build();
        adapter.PairsAnywayOnCancel = true;
        var first = Context("flow-1");
        await PollAsync(plugin, first);
        await adapter.NextCommissionAsync();
        await PollAsync(plugin, Context("flow-2"));
        (await PollToCompletionAsync(plugin, first)).Should().BeOfType<ConfigFlowResult.Finish>();
        var cancelsBefore = adapter.CancelsSent;

        await EndFlowAsync(plugin, "flow-1");

        adapter.CancelsSent.Should().Be(cancelsBefore);
    }

    [Fact]
    public async Task A_notice_for_a_flow_nobody_started_sends_nothing()
    {
        var (plugin, adapter) = Build();

        await EndFlowAsync(plugin, "never-started");

        adapter.CancelsSent.Should().Be(0);
    }

    [Fact]
    public async Task A_replica_that_ran_none_of_the_flow_stops_the_pairing_through_the_shared_record()
    {
        var shared = new FakeObjectStorage();
        var instanceId = Guid.NewGuid();
        var (owner, adapter) = Build(storage: shared, instanceId: instanceId);
        var (other, _) = Build(storage: shared, instanceId: instanceId, adapter: adapter);
        await PollAsync(owner, Context("flow-1"));
        var pairing = await adapter.NextCommissionAsync();

        await EndFlowAsync(other, "flow-1");

        (await adapter.CancelRequestedForAsync(pairing)).Should().BeTrue();
        adapter.CancelsSent.Should().Be(1);
    }

    [Fact]
    public async Task A_replica_that_ran_none_of_the_flow_stops_only_the_pairing_of_the_flow_it_was_told_about()
    {
        var shared = new FakeObjectStorage();
        var instanceId = Guid.NewGuid();
        var (owner, adapter) = Build(storage: shared, instanceId: instanceId);
        var (other, _) = Build(storage: shared, instanceId: instanceId, adapter: adapter);
        await PollAsync(owner, Context("flow-1"));
        var pairing = await adapter.NextCommissionAsync();

        await EndFlowAsync(other, "flow-2");

        (await adapter.CancelRequestedForAsync(pairing, TimeSpan.FromMilliseconds(200))).Should().BeFalse();
        adapter.CancelsSent.Should().Be(0);
    }

    [Fact]
    public async Task A_replica_that_ran_none_of_the_flow_sends_nothing_once_the_pairing_has_ended()
    {
        var shared = new FakeObjectStorage();
        var instanceId = Guid.NewGuid();
        var (owner, adapter) = Build(storage: shared, instanceId: instanceId);
        var (other, _) = Build(storage: shared, instanceId: instanceId, adapter: adapter);
        adapter.PairsAnywayOnCancel = true;
        var first = Context("flow-1");
        await PollAsync(owner, first);
        await adapter.NextCommissionAsync();
        await PollAsync(owner, Context("flow-2"));
        (await PollToCompletionAsync(owner, first)).Should().BeOfType<ConfigFlowResult.Finish>();
        var cancelsBefore = adapter.CancelsSent;

        await EndFlowAsync(other, "flow-1");

        adapter.CancelsSent.Should().Be(cancelsBefore);
    }

    [Fact]
    public async Task A_poll_for_a_flow_the_host_already_ended_never_starts_a_pairing()
    {
        var (plugin, adapter) = Build();
        await EndFlowAsync(plugin, "flow-1");

        var outcome = await PollToCompletionAsync(plugin, Context("flow-1"));

        outcome.Should().BeOfType<ConfigFlowResult.Error>().Which.Message.Should().Contain("action was ended");
        adapter.CommissionsSent.Should().Be(0);
    }

    [Fact]
    public async Task A_run_another_replica_armed_after_the_host_ended_the_flow_stops_before_it_sends()
    {
        var shared = new FakeObjectStorage();
        var instanceId = Guid.NewGuid();
        var (owner, adapter) = Build(storage: shared, instanceId: instanceId);
        var (other, _) = Build(storage: shared, instanceId: instanceId, adapter: adapter);
        await EndFlowAsync(other, "flow-1");

        var outcome = await PollToCompletionAsync(owner, Context("flow-1"));

        outcome.Should().BeOfType<ConfigFlowResult.Error>().Which.Message.Should().Contain("action was ended");
        adapter.CommissionsSent.Should().Be(0);
        adapter.CancelsSent.Should().Be(0);
    }

    [Fact]
    public async Task A_run_arming_after_the_local_end_note_stops_before_it_sends_when_no_shared_note_exists()
    {
        var (plugin, adapter) = Build();
        plugin.CommissioningRuns.MarkFlowEnded("flow-1");

        var run = () => plugin.CommissionAsync("MT:SETUP", null, CancellationToken.None, flowId: "flow-1");

        await run.Should().ThrowAsync<OperationCanceledException>();
        adapter.CommissionsSent.Should().Be(0);
    }

    [Fact]
    public async Task A_replica_that_ran_none_of_the_flow_stops_the_pairing_through_a_distributed_cache_too()
    {
        var cache = new FakeCommissionCache();
        var instanceId = Guid.NewGuid();
        var (owner, adapter) = Build(instanceId: instanceId, cache: cache);
        var (other, _) = Build(instanceId: instanceId, adapter: adapter, cache: cache);
        await PollAsync(owner, Context("flow-1"));
        var pairing = await adapter.NextCommissionAsync();

        await EndFlowAsync(other, "flow-1");

        (await adapter.CancelRequestedForAsync(pairing)).Should().BeTrue();
        adapter.CancelsSent.Should().Be(1);
    }

    private static async Task UntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!condition() && DateTime.UtcNow < deadline) await Task.Delay(1);
        condition().Should().BeTrue("the view should reach the state this test waits for");
    }

    private static ValueTask EndFlowAsync(MatterPlugin plugin, string flowId, ConfigFlowEndReason reason = ConfigFlowEndReason.Aborted) =>
        plugin.InstanceActionFlows.Single(f => f.ActionId == "commission")
            .OnFlowEndedAsync(flowId, reason, CancellationToken.None);

    private static (MatterPlugin Plugin, SimulatedAdapter Adapter) Build(TimeProvider? time = null,
        FakeObjectStorage? storage = null, Guid? instanceId = null, SimulatedAdapter? adapter = null,
        IPluginDistributedCache? cache = null)
    {
        var audit = Substitute.For<IPluginAuditSink>();
        audit.WriteAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Guid?>(), Arg.Any<Guid?>(),
            Arg.Any<object?>(), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        var host = Substitute.For<IPluginHostServices>();
        host.Logger.Returns(NullLogger.Instance);
        host.AuditSink.Returns(audit);
        host.WithObjectStorage(storage ?? new FakeObjectStorage());
        if (cache is null) host.WithoutDistributedCache();
        else host.WithDistributedCache(cache);

        var plugin = new MatterPlugin(
            instanceId ?? Guid.NewGuid(),
            new Dictionary<string, string>(),
            host,
            time);
        adapter ??= new SimulatedAdapter();
        MatterPluginTestSeam.InjectCommandSender(plugin, adapter);
        return (plugin, adapter);
    }

    private static readonly Guid Operator = Guid.NewGuid();

    private static InstanceActionContext Context(string flowId, Guid? user = null, IPluginAuditSink? auditSink = null)
    {
        var audit = auditSink ?? Substitute.For<IPluginAuditSink>();
        if (auditSink is null)
            audit.WriteAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Guid?>(), Arg.Any<Guid?>(),
                Arg.Any<object?>(), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        var host = Substitute.For<IPluginHostServices>();
        host.AuditSink.Returns(audit);
        host.Logger.Returns(NullLogger.Instance);
        host.WithObjectStorage(new FakeObjectStorage());

        return new InstanceActionContext
        {
            FlowId = flowId,
            UserId = user ?? Operator,
            PluginInstanceId = Guid.NewGuid(),
            ActionId = "commission",
            PriorStepAnswers = new Dictionary<string, IReadOnlyDictionary<string, object?>>
            {
                ["commission-form"] = new Dictionary<string, object?> { ["SetupPayload"] = "34970112332" },
            },
            HostServices = host,
        };
    }

    private static Task<ConfigFlowResult> PollAsync(MatterPlugin plugin, InstanceActionContext context) =>
        plugin.InstanceActionFlows.Single(f => f.ActionId == "commission")
            .SubmitAsync(StepRun, new Dictionary<string, object?>(), context, CancellationToken.None);

    private static async Task<ConfigFlowResult> PollToCompletionAsync(MatterPlugin plugin, InstanceActionContext context)
    {
        var result = await PollAsync(plugin, context);
        if (result is not ConfigFlowResult.Poll) return result;

        var run = plugin.CommissioningRuns.Find(context.FlowId);
        run.Should().NotBeNull("a poll that answers Poll has a run behind it");
        (await Task.WhenAny(run!, Task.Delay(TimeSpan.FromSeconds(30))) == run).Should().BeTrue("the run step should end");

        result = await PollAsync(plugin, context);
        result.Should().NotBeOfType<ConfigFlowResult.Poll>("a poll after the run ended reports its outcome");
        return result;
    }

    private sealed class SimulatedAdapter : IWorkloadCommandSender
    {
        private readonly ConcurrentDictionary<Guid, TaskCompletionSource<WorkloadCommandAwaitResult>> _held = new();
        private readonly ConcurrentDictionary<Guid, TaskCompletionSource> _cancelRequested = new();
        private readonly ConcurrentQueue<Guid> _commissions = new();
        private readonly SemaphoreSlim _commissionSeen = new(0);

        public bool PairsAnywayOnCancel { get; set; }

        public bool AnswerBusy { get; set; }

        public bool AnswerSessionLost { get; set; }

        private int _commissionsSent;
        private int _cancelsSent;

        public int CommissionsSent => Volatile.Read(ref _commissionsSent);

        public int CancelsSent => Volatile.Read(ref _cancelsSent);

        public async Task<Guid> NextCommissionAsync()
        {
            await _commissionSeen.WaitAsync(TimeSpan.FromSeconds(30));
            _commissions.TryDequeue(out var id).Should().BeTrue();
            return id;
        }

        public async Task<bool> CancelRequestedForAsync(Guid commissionCorrelation, TimeSpan? within = null)
        {
            var seen = _cancelRequested.GetOrAdd(commissionCorrelation, _ => new(TaskCreationOptions.RunContinuationsAsynchronously));
            return await Task.WhenAny(seen.Task, Task.Delay(within ?? TimeSpan.FromSeconds(30))) == seen.Task;
        }

        public ValueTask<WorkloadCommandDispatch> SendAdapterCommandAsync(
            string workloadId, AdapterCommand command, CancellationToken ct)
        {
            if (command.CommandKind == MatterAdapterSessionFrames.ControlCommandKinds.CancelCommand)
            {
                Interlocked.Increment(ref _cancelsSent);
                var request = MatterAdapterSessionFrames.ReadPayload(command.PayloadJson, MatterProtocolJson.Default.MatterCancelCommandRequest)!;
                _cancelRequested.GetOrAdd(request.TargetCorrelationId, _ => new(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();
                if (_held.TryGetValue(request.TargetCorrelationId, out var held))
                    held.TrySetResult(Completed(request.TargetCorrelationId, PairsAnywayOnCancel));
            }

            return ValueTask.FromResult(new WorkloadCommandDispatch(WorkloadCommandDispatchOutcome.Delivered, 1, 1, 0));
        }

        public Task<WorkloadCommandAwaitResult> SendAdapterCommandAndAwaitAsync(
            string workloadId, AdapterCommand command, TimeSpan timeout, CancellationToken ct)
        {
            switch (command.CommandKind)
            {
                case MatterAdapterSessionFrames.CommandKinds.Commission when AnswerBusy:
                    Interlocked.Increment(ref _commissionsSent);
                    return Task.FromResult(Answer(command.CorrelationId, new MatterCommissionResponse(
                        command.CorrelationId, false, 0UL, 0, 0, 0U,
                        ErrorCode: MatterCommissionErrorCodes.Busy, ErrorMessage: "another pairing was still running on this controller")));
                case MatterAdapterSessionFrames.CommandKinds.Commission when AnswerSessionLost:
                    Interlocked.Increment(ref _commissionsSent);
                    return Task.FromResult(Answer(command.CorrelationId, new MatterCommissionResponse(
                        command.CorrelationId, false, 0UL, 0, 0, 0U,
                        ErrorCode: MatterCommissionErrorCodes.SessionLost, ErrorMessage: "the session ended before this command started")));
                case MatterAdapterSessionFrames.CommandKinds.Commission:
                    Interlocked.Increment(ref _commissionsSent);
                    var pairing = Hold(command.CorrelationId, ct);
                    _commissions.Enqueue(command.CorrelationId);
                    _commissionSeen.Release();
                    return pairing;
                case MatterAdapterSessionFrames.CommandKinds.OtaAvailable:
                    return Hold(command.CorrelationId, ct);
                case MatterAdapterSessionFrames.CommandKinds.ClusterRead:
                    var read = MatterAdapterSessionFrames.ReadPayload(command.PayloadJson, MatterProtocolJson.Default.MatterClusterReadRequest)!;
                    return Task.FromResult(Answer(command.CorrelationId, read.ClusterId == MatterClusterMapper.ClusterBasicInformation
                        ? new MatterClusterReadResponse(command.CorrelationId, Success: true, read.NodeId, read.EndpointId, read.ClusterId,
                            AttributeValuesJson: $$"""{"2":65521,"4":32768,"18":"unique-{{read.NodeId}}"}""")
                        : new MatterClusterReadResponse(command.CorrelationId, Success: false, read.NodeId, read.EndpointId, read.ClusterId,
                            AttributeValuesJson: null, ErrorCode: "CLUSTER_NOT_FOUND")));
                default:
                    return Task.FromResult(new WorkloadCommandAwaitResult(WorkloadCommandAwaitOutcome.Timeout, null!));
            }
        }

        private Task<WorkloadCommandAwaitResult> Hold(Guid correlationId, CancellationToken ct)
        {
            var source = new TaskCompletionSource<WorkloadCommandAwaitResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            _held[correlationId] = source;
            if (_cancelRequested.TryGetValue(correlationId, out var cancel) && cancel.Task.IsCompleted)
                source.TrySetResult(Completed(correlationId, PairsAnywayOnCancel));
            ct.Register(() => source.TrySetResult(new WorkloadCommandAwaitResult(WorkloadCommandAwaitOutcome.NoSession, null!)));
            return source.Task;
        }

        private static WorkloadCommandAwaitResult Completed(Guid correlationId, bool paired) =>
            Answer(correlationId, paired
                ? new MatterCommissionResponse(correlationId, true, 77UL, 0xFFF1, 0x8000, 0x0100U)
                : new MatterCommissionResponse(correlationId, false, 0UL, 0, 0, 0U,
                    ErrorCode: MatterCommissionErrorCodes.Canceled, ErrorMessage: "commissioning was canceled"));

        private static WorkloadCommandAwaitResult Answer<T>(Guid correlationId, T response)
        {
            var success = response is not MatterCommissionResponse { Success: false } and not MatterClusterReadResponse { Success: false };
            return new WorkloadCommandAwaitResult(
                WorkloadCommandAwaitOutcome.Completed,
                MatterAdapterSessionFrames.ToResponse(response, (JsonTypeInfo<T>)MatterAdapterSessionFrames.PayloadOptions.GetTypeInfo(typeof(T)), correlationId, success));
        }
    }
}
