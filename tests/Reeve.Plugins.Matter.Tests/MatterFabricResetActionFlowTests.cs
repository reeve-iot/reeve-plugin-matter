using System.Reflection;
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

public sealed class MatterFabricResetActionFlowTests
{
    private const string StepIntro = "fabric-reset-intro";
    private const string StepConfirm = "fabric-reset-confirm";
    private const string StepRun = "fabric-reset-run";
    private const string FieldConfirm = "Confirmed";

    [Fact]
    public void Plugin_ExposesFabricResetActionFlow()
    {
        var plugin = BuildPlugin();
        var flow = plugin.InstanceActionFlows.Should()
            .Contain(f => f.ActionId == "fabric-reset")
            .Which;
        flow.Label.Should().NotBeNullOrWhiteSpace();
        flow.Label.ToLowerInvariant().Should().Contain("reset");
    }

    [Fact]
    public void FabricResetFlow_StartStep_IsInfoMessage()
    {
        var flow = BuildFlow();
        flow.StartStep.Mode.Should().Be(ConfigFlowStepMode.InfoMessage);
        flow.StartStep.Id.Should().Be(StepIntro);
    }

    [Fact]
    public async Task IntroStep_Submit_AdvancesToConfirmForm()
    {
        var flow = BuildFlow();
        var result = await flow.SubmitAsync(StepIntro, Empty(), BuildContext(), CancellationToken.None);

        var next = result.Should().BeOfType<ConfigFlowResult.NextStep>().Subject;
        next.Step.Id.Should().Be(StepConfirm);
        next.Step.Mode.Should().Be(ConfigFlowStepMode.Form);
    }

    [Fact]
    public async Task ConfirmForm_HasRequiredCheckboxField()
    {
        var flow = BuildFlow();
        var r1 = await flow.SubmitAsync(StepIntro, Empty(), BuildContext(), CancellationToken.None);
        var formStep = r1.Should().BeOfType<ConfigFlowResult.NextStep>().Subject.Step;

        formStep.Fields.Should().NotBeNullOrEmpty("the confirm step must have at least one field");
        var confirmField = formStep.Fields!.Should()
            .Contain(f => f.Name == FieldConfirm, "must have a 'Confirmed' field for explicit operator confirmation")
            .Which;
        confirmField.Required.Should().BeTrue("confirmation must be required before the action can run");
    }

    [Fact]
    public async Task ConfirmStep_Submit_AdvancesToPollingRun()
    {
        var flow = BuildFlow();
        var result = await flow.SubmitAsync(StepConfirm, Empty(), BuildContext(), CancellationToken.None);

        var next = result.Should().BeOfType<ConfigFlowResult.NextStep>().Subject;
        next.Step.Id.Should().Be(StepRun);
        next.Step.Mode.Should().Be(ConfigFlowStepMode.Polling);
    }

    [Fact]
    public async Task Run_WhenConfirmationMissing_ReturnsError()
    {
        var flow = BuildFlow();
        var result = await flow.SubmitAsync(StepRun, Empty(), BuildContext(), CancellationToken.None);
        result.Should().BeOfType<ConfigFlowResult.Error>()
            .Which.Message.ToLowerInvariant().Should().Contain("confirm");
    }

    [Fact]
    public async Task Run_WhenConfirmationFalse_ReturnsError()
    {
        var flow = BuildFlow();
        var result = await flow.SubmitAsync(StepRun, Empty(),
            BuildContext(ConfirmAnswer(false)), CancellationToken.None);
        result.Should().BeOfType<ConfigFlowResult.Error>()
            .Which.Message.ToLowerInvariant().Should().Contain("confirm");
    }

    [Fact]
    public async Task Run_WhenConfirmed_PublishesRequestOnFabricResetAddress()
    {
        var (flow, plugin) = BuildFlowWithPlugin();
        var conn = InjectFabricResetConnection(plugin, success: true);

        await flow.SubmitAsync(StepRun, Empty(), BuildContext(ConfirmAnswer(true)), CancellationToken.None);

        conn.Published.Should().ContainSingle(m => m.Address.Contains("/commands/fabric/reset"),
            "the reset request must be published on the fabric/reset address");
    }

    [Fact]
    public async Task Run_WhenConfirmed_PublishesWellFormedCorrelatedRequest()
    {
        var (flow, plugin) = BuildFlowWithPlugin();
        var conn = InjectFabricResetConnection(plugin, success: true);

        await flow.SubmitAsync(StepRun, Empty(), BuildContext(ConfirmAnswer(true)), CancellationToken.None);

        var publish = conn.Published.Should()
            .ContainSingle(m => m.Address.Contains("/commands/fabric/reset"))
            .Subject;

        var request = TestWire.Deserialize<MatterFabricResetRequest>(publish.Payload);
        request.Should().NotBeNull("the payload must deserialise as MatterFabricResetRequest");
        request!.CorrelationId.Should().NotBe(Guid.Empty, "each request must carry a fresh CorrelationId");
    }

    [Fact]
    public async Task Run_SuccessResponse_ReturnsFinish_WithSuccessKey()
    {
        var (flow, plugin) = BuildFlowWithPlugin();
        InjectFabricResetConnection(plugin, success: true);

        var result = await flow.SubmitAsync(StepRun, Empty(), BuildContext(ConfirmAnswer(true)), CancellationToken.None);

        var finish = result.Should().BeOfType<ConfigFlowResult.Finish>().Subject;
        finish.FinalConfig.Should().ContainKey("Success");
        finish.FinalConfig["Success"].Should().Be(true);
    }

    [Fact]
    public async Task Run_SuccessResponse_FinalConfig_ContainsResetAcceptedKey()
    {
        var (flow, plugin) = BuildFlowWithPlugin();
        InjectFabricResetConnection(plugin, success: true);

        var result = await flow.SubmitAsync(StepRun, Empty(), BuildContext(ConfirmAnswer(true)), CancellationToken.None);

        result.Should().BeOfType<ConfigFlowResult.Finish>()
            .Which.FinalConfig.Should().ContainKey("ResetAccepted");
    }

    [Fact]
    public async Task Run_FailureResponse_ReturnsError_WithAdapterErrorMessage()
    {
        var (flow, plugin) = BuildFlowWithPlugin();
        InjectFabricResetConnection(plugin, success: false, errorMessage: "adapter internal error");

        var result = await flow.SubmitAsync(StepRun, Empty(), BuildContext(ConfirmAnswer(true)), CancellationToken.None);

        result.Should().BeOfType<ConfigFlowResult.Error>()
            .Which.Message.Should().Contain("adapter internal error");
    }

    [Fact]
    public async Task Run_WhenAdapterNotConnected_ReturnsError_WithAdapterOfflineMessage()
    {
        var flow = BuildFlow();
        var result = await flow.SubmitAsync(StepRun, Empty(), BuildContext(ConfirmAnswer(true)), CancellationToken.None);

        result.Should().BeOfType<ConfigFlowResult.Error>()
            .Which.Message.ToLowerInvariant().Should().ContainAny("adapter", "connect", "offline", "reach");
    }

    [Fact]
    public async Task Run_OnTimeout_ReturnsError_WithHonestTimeoutMessage()
    {
        var timeProvider = new ManualTimeProvider();
        var (flow, plugin) = BuildFlowWithPlugin(timeProvider);
        InjectNonRespondingConnection(plugin);

        var submit = flow.SubmitAsync(StepRun, Empty(), BuildContext(ConfirmAnswer(true)), CancellationToken.None);

        while (!submit.IsCompleted)
        {
            timeProvider.Advance(TimeSpan.FromSeconds(31));
            await Task.Yield();
            if (submit.IsCompleted) break;
            await Task.Delay(1);
        }

        var result = await submit;

        result.Should().BeOfType<ConfigFlowResult.Error>()
            .Which.Message.ToLowerInvariant().Should()
            .ContainAny("timeout", "did not respond", "timed out", "offline", "retry");
    }

    [Fact]
    public async Task Run_WaitsLongerThanAPairingCanTake_AndWhenItStillTimesOutSaysSo_AndKeepsTheRecord()
    {
        var plugin = BuildPlugin();
        await plugin.FabricStore.SaveFabricAsync(new StoredFabric(Guid.NewGuid(), "home", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));
        var sender = new TimeoutRecordingSender();
        MatterPluginTestSeam.InjectCommandSender(plugin, sender);
        var flow = plugin.InstanceActionFlows.Single(f => f.ActionId == "fabric-reset");

        var result = await flow.SubmitAsync(StepRun, Empty(), BuildContext(ConfirmAnswer(true)), CancellationToken.None);

        sender.Awaited.Should().BeGreaterThan(MatterPlugin.CommissionAwaitTimeout,
            "the reset waits for a pairing the adapter cannot stop, which can take as long as its own await");
        result.Should().BeOfType<ConfigFlowResult.Error>()
            .Which.Message.Should().Contain("pairing").And.Contain("left as it was");
        (await plugin.FabricStore.GetFabricAsync()).Should().NotBeNull("the reset is not confirmed, so the record is not touched");
    }

    private sealed class TimeoutRecordingSender : IWorkloadCommandSender
    {
        public TimeSpan Awaited { get; private set; }

        public ValueTask<WorkloadSessionOwnership> GetSessionOwnershipAsync(string workloadId, CancellationToken ct = default)
            => ValueTask.FromResult(WorkloadSessionOwnership.Unknown);

        public ValueTask<WorkloadCommandDispatch> SendAdapterCommandAsync(string workloadId, AdapterCommand command, CancellationToken ct)
            => ValueTask.FromResult(new WorkloadCommandDispatch(WorkloadCommandDispatchOutcome.Delivered, 1, 1, 0));

        public Task<WorkloadCommandAwaitResult> SendAdapterCommandAndAwaitAsync(
            string workloadId, AdapterCommand command, TimeSpan timeout, CancellationToken ct)
        {
            Awaited = timeout;
            return Task.FromResult(new WorkloadCommandAwaitResult(WorkloadCommandAwaitOutcome.Timeout, null!));
        }
    }

    [Fact]
    public async Task Run_SuccessResponse_DeletesStoredFabricRecord()
    {
        var (plugin, store) = BuildPluginWithFakeStore();
        var fabric = new StoredFabric(Guid.NewGuid(), "home", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        await store.SaveFabricAsync(fabric);

        var flow = plugin.InstanceActionFlows.Single(f => f.ActionId == "fabric-reset");
        InjectFabricResetConnection(plugin, success: true);

        await flow.SubmitAsync(StepRun, Empty(), BuildContext(ConfirmAnswer(true)), CancellationToken.None);

        var remaining = await store.GetFabricAsync();
        remaining.Should().BeNull("fabric record must be cleared after a successful fabric reset");
    }

    [Fact]
    public async Task Run_SuccessResponse_EmitsFabricRecordClearedAudit()
    {
        var capturedAuditActions = new List<string>();
        var auditSink = Substitute.For<IPluginAuditSink>();
        auditSink.WriteAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Guid?>(), Arg.Any<Guid?>(),
            Arg.Any<object?>(), Arg.Any<CancellationToken>())
            .Returns(ci =>
            {
                capturedAuditActions.Add(ci.ArgAt<string>(0));
                return Task.CompletedTask;
            });

        var (plugin, store) = BuildPluginWithFakeStore();
        var fabric = new StoredFabric(Guid.NewGuid(), "home", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        await store.SaveFabricAsync(fabric);

        var flow = plugin.InstanceActionFlows.Single(f => f.ActionId == "fabric-reset");
        InjectFabricResetConnection(plugin, success: true);

        var contextHost = Substitute.For<IPluginHostServices>();
        contextHost.AuditSink.Returns(auditSink);
        contextHost.Logger.Returns(NullLogger.Instance);
        contextHost.WithObjectStorage(new FakeObjectStorage());
        var context = new InstanceActionContext
        {
            FlowId = "test-flow-id",
            UserId = Guid.NewGuid(),
            PluginInstanceId = Guid.NewGuid(),
            ActionId = "fabric-reset",
            PriorStepAnswers = ConfirmAnswer(true),
            HostServices = contextHost,
        };

        await flow.SubmitAsync(StepRun, Empty(), context, CancellationToken.None);

        capturedAuditActions.Should().Contain("matter.fabric.record.cleared",
            "a successful fabric reset must emit the matter.fabric.record.cleared audit event");
    }

    [Fact]
    public async Task Run_FailureResponse_KeepsFabricRecord()
    {
        var (plugin, store) = BuildPluginWithFakeStore();
        var fabric = new StoredFabric(Guid.NewGuid(), "home", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        await store.SaveFabricAsync(fabric);

        var flow = plugin.InstanceActionFlows.Single(f => f.ActionId == "fabric-reset");
        InjectFabricResetConnection(plugin, success: false, errorMessage: "reset failed");

        await flow.SubmitAsync(StepRun, Empty(), BuildContext(ConfirmAnswer(true)), CancellationToken.None);

        var remaining = await store.GetFabricAsync();
        remaining.Should().NotBeNull("fabric record must be KEPT when the fabric reset fails");
    }

    [Fact]
    public async Task Run_SuccessResponse_KeepsNodeRecords()
    {
        var (plugin, store) = BuildPluginWithFakeStore();
        var fabric = new StoredFabric(Guid.NewGuid(), "home", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        await store.SaveFabricAsync(fabric);
        var node = new StoredNode(Guid.NewGuid(), 123UL, 1, 2, 3U, null, DateTimeOffset.UtcNow);
        await store.SaveNodeAsync(node);

        var flow = plugin.InstanceActionFlows.Single(f => f.ActionId == "fabric-reset");
        InjectFabricResetConnection(plugin, success: true);

        await flow.SubmitAsync(StepRun, Empty(), BuildContext(ConfirmAnswer(true)), CancellationToken.None);

        var remainingNode = await store.GetNodeAsync(123UL);
        remainingNode.Should().NotBeNull("node records must be KEPT after fabric reset — only the fabric record is cleared");
    }

    [Fact]
    public async Task UnknownStepId_ReturnsError()
    {
        var flow = BuildFlow();
        var result = await flow.SubmitAsync("totally-unknown", Empty(), BuildContext(), CancellationToken.None);
        result.Should().BeOfType<ConfigFlowResult.Error>();
    }

    private static Dictionary<string, object?> Empty() => new();

    private static IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>> ConfirmAnswer(bool confirmed) =>
        new Dictionary<string, IReadOnlyDictionary<string, object?>>
        {
            [StepConfirm] = new Dictionary<string, object?> { [FieldConfirm] = confirmed ? "true" : "false" },
        };

    private static MatterPlugin BuildPlugin(TimeProvider? timeProvider = null)
    {
        var auditSink = Substitute.For<IPluginAuditSink>();
        auditSink.WriteAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Guid?>(), Arg.Any<Guid?>(),
            Arg.Any<object?>(), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);

        var host = Substitute.For<IPluginHostServices>();
        host.Logger.Returns(NullLogger.Instance);
        host.AuditSink.Returns(auditSink);
        host.DeviceEvents.Returns(new CapturingDeviceEventSink());
        host.WithObjectStorage(new FakeObjectStorage());

        return new MatterPlugin(
            Guid.NewGuid(),
            new Dictionary<string, string>(),
            host,
            timeProvider);
    }

    private static IInstanceActionFlow BuildFlow() =>
        BuildPlugin().InstanceActionFlows.Single(f => f.ActionId == "fabric-reset");

    private static (IInstanceActionFlow flow, MatterPlugin plugin) BuildFlowWithPlugin(TimeProvider? timeProvider = null)
    {
        var plugin = BuildPlugin(timeProvider);
        return (plugin.InstanceActionFlows.Single(f => f.ActionId == "fabric-reset"), plugin);
    }

    private static (MatterPlugin plugin, MatterFabricStore store) BuildPluginWithFakeStore()
    {
        var plugin = BuildPlugin();
        return (plugin, plugin.FabricStore);
    }

    private static InstanceActionContext BuildContext(
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>>? priorAnswers = null)
    {
        var auditSink = Substitute.For<IPluginAuditSink>();
        auditSink.WriteAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Guid?>(), Arg.Any<Guid?>(),
            Arg.Any<object?>(), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        var host = Substitute.For<IPluginHostServices>();
        host.AuditSink.Returns(auditSink);
        host.Logger.Returns(NullLogger.Instance);
        host.WithObjectStorage(new FakeObjectStorage());
        return new InstanceActionContext
        {
            FlowId = "test-flow-id",
            UserId = Guid.NewGuid(),
            PluginInstanceId = Guid.NewGuid(),
            ActionId = "fabric-reset",
            PriorStepAnswers = priorAnswers ?? new Dictionary<string, IReadOnlyDictionary<string, object?>>(),
            HostServices = host,
        };
    }

    private static FabricResetAutoResolveConnection InjectFabricResetConnection(
        MatterPlugin plugin, bool success, string? errorMessage = null)
    {
        var conn = new FabricResetAutoResolveConnection();
        MatterPluginTestSeam.InjectAutoResponder(plugin, command =>
        {
            conn.Record(command);
            if (command.CommandKind != MatterAdapterSessionFrames.CommandKinds.FabricReset) return null;
            return TestWire.Serialize(new MatterFabricResetResponse(
                command.CorrelationId, success, success ? null : (errorMessage ?? "reset failed")));
        });
        return conn;
    }

    private static void InjectNonRespondingConnection(MatterPlugin plugin) =>
        MatterPluginTestSeam.InjectAutoResponder(plugin, _ => null);

    private sealed class FabricResetAutoResolveConnection
    {
        public List<AdapterLinkMessage> Published { get; } = new();

        public void Record(AdapterCommand command)
        {
            var sub = ConnectionBackedCommandSender.SubPath(command.CommandKind);
            var address = $"{AdapterLinkAddresses.Root}/matter/test/commands/{sub}";
            Published.Add(new AdapterLinkMessage(address, command.PayloadJson ?? string.Empty));
        }
    }
}
