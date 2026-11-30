using System.Reflection;
using AwesomeAssertions;
using Microsoft.Extensions.Logging;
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

public sealed class MatterCommissionActionFlowTests
{
    private const string SecretSetupPayload = "SECRET-12345678901";

    private const string StepIntro = "commission-intro";
    private const string StepForm = "commission-form";
    private const string StepRun = "commission-run";

    [Fact]
    public void Plugin_ExposesCommissionActionFlow_WithExpectedIdAndLabel()
    {
        var plugin = BuildPlugin();

        var flow = plugin.InstanceActionFlows.Should().ContainSingle(f => f.ActionId == "commission").Subject;
        flow.ActionId.Should().Be("commission");
        flow.Label.Should().Be("Pair device");
    }

    [Fact]
    public void StartStep_IsInfoMessage_WithExpectedId()
    {
        var flow = BuildFlow();
        var step = flow.StartStep;

        step.Should().NotBeNull();
        step.Mode.Should().Be(ConfigFlowStepMode.InfoMessage);
        step.Id.Should().Be(StepIntro);
    }

    [Fact]
    public async Task IntroStep_Submit_AdvancesToCommissionForm()
    {
        var (flow, _) = BuildFlowWithPlugin();
        var result = await flow.SubmitAsync(
            StepIntro,
            new Dictionary<string, object?>(),
            BuildContext(),
            CancellationToken.None);

        var next = result.Should().BeOfType<ConfigFlowResult.NextStep>().Subject;
        next.Step.Mode.Should().Be(ConfigFlowStepMode.Form);
        next.Step.Id.Should().Be(StepForm);
    }

    [Fact]
    public async Task CommissionForm_DeclaresNodeLabelOptional_AndSetupPayloadRequiredSensitive()
    {
        var (flow, _) = BuildFlowWithPlugin();
        var result = await flow.SubmitAsync(
            StepIntro, new Dictionary<string, object?>(), BuildContext(), CancellationToken.None);

        var formStep = result.Should().BeOfType<ConfigFlowResult.NextStep>().Subject.Step;
        formStep.Fields.Should().NotBeNull();

        var nodeLabel = formStep.Fields!.Single(f => f.Name == "NodeLabel");
        nodeLabel.Required.Should().BeFalse("device name is optional");
        nodeLabel.Sensitive.Should().BeFalse();

        var payload = formStep.Fields!.Single(f => f.Name == "SetupPayload");
        payload.Required.Should().BeTrue("the Matter setup code is required");
        payload.Sensitive.Should().BeTrue("the setup code is sensitive and must never be logged/stored in clear");
    }

    [Fact]
    public async Task CommissionForm_Submit_AdvancesToPollingRun()
    {
        var (flow, _) = BuildFlowWithPlugin();
        var result = await flow.SubmitAsync(
            StepForm, ValidCodeAnswers(), BuildContext(), CancellationToken.None);

        var next = result.Should().BeOfType<ConfigFlowResult.NextStep>().Subject;
        next.Step.Mode.Should().Be(ConfigFlowStepMode.Polling);
        next.Step.Id.Should().Be(StepRun);
    }

    [Fact]
    public async Task CommissionForm_MistypedManualCode_ReRendersTheForm_InsteadOfDestroyingTheFlow()
    {
        var (flow, _) = BuildFlowWithPlugin();

        var result = await flow.SubmitAsync(
            StepForm,
            new Dictionary<string, object?> { ["SetupPayload"] = "34970112333", ["NodeLabel"] = "Bulb" },
            BuildContext(),
            CancellationToken.None);

        result.Should().BeOfType<ConfigFlowResult.Retry>(
            "a mistyped setup code is correctable where the operator stands");
        result.As<ConfigFlowResult.Retry>().Message.Should().Contain("printed on the");
    }

    [Fact]
    public async Task CommissionForm_MissingSetupCode_ReRendersTheForm_InsteadOfDestroyingTheFlow()
    {
        var (flow, _) = BuildFlowWithPlugin();

        var result = await flow.SubmitAsync(
            StepForm,
            new Dictionary<string, object?> { ["SetupPayload"] = string.Empty },
            BuildContext(),
            CancellationToken.None);

        result.Should().BeOfType<ConfigFlowResult.Retry>("an empty code is correctable where the operator stands");
    }

    [Fact]
    public async Task Steps_DispatchInOrder_InfoMessage_Form_Polling()
    {
        var (flow, _) = BuildFlowWithPlugin();

        flow.StartStep.Mode.Should().Be(ConfigFlowStepMode.InfoMessage);

        var r1 = await flow.SubmitAsync(StepIntro, new Dictionary<string, object?>(), BuildContext(), CancellationToken.None);
        var s2 = r1.Should().BeOfType<ConfigFlowResult.NextStep>().Subject.Step;
        s2.Mode.Should().Be(ConfigFlowStepMode.Form);
        s2.Id.Should().Be(StepForm);

        var r2 = await flow.SubmitAsync(StepForm, ValidCodeAnswers(), BuildContext(), CancellationToken.None);
        var s3 = r2.Should().BeOfType<ConfigFlowResult.NextStep>().Subject.Step;
        s3.Mode.Should().Be(ConfigFlowStepMode.Polling);
        s3.Id.Should().Be(StepRun);
    }

    [Fact]
    public async Task CommissionRun_MissingPriorAnswer_ReturnsError()
    {
        var (flow, _) = BuildFlowWithPlugin();
        var result = await flow.SubmitAsync(
            StepRun, new Dictionary<string, object?>(), BuildContext(), CancellationToken.None);

        result.Should().BeOfType<ConfigFlowResult.Error>("missing commissioning code must return Error");
    }

    [Fact]
    public async Task CommissionRun_EmptySetupPayload_ReturnsError()
    {
        var (flow, _) = BuildFlowWithPlugin();
        var priorAnswers = new Dictionary<string, IReadOnlyDictionary<string, object?>>
        {
            [StepForm] = new Dictionary<string, object?> { ["SetupPayload"] = string.Empty }
        };

        var result = await flow.SubmitAsync(
            StepRun, new Dictionary<string, object?>(), BuildContext(priorAnswers), CancellationToken.None);

        result.Should().BeOfType<ConfigFlowResult.Error>("empty commissioning code must return Error");
    }

    [Fact]
    public async Task CommissionRun_MistypedManualCode_ReturnsGuidanceError_BeforeDispatch()
    {
        var (flow, plugin) = BuildFlowWithPlugin();
        var dispatched = 0;
        MatterPluginTestSeam.InjectAutoResponder(plugin, command =>
        {
            Interlocked.Increment(ref dispatched);
            return command.CommandKind == MatterAdapterSessionFrames.CommandKinds.Commission
                ? TestWire.Serialize(new MatterCommissionResponse(
                    command.CorrelationId, Success: true, NodeId: 1UL, VendorId: 0, ProductId: 0, DeviceTypeId: 0))
                : null;
        });

        var priorAnswers = new Dictionary<string, IReadOnlyDictionary<string, object?>>
        {
            [StepForm] = new Dictionary<string, object?>
            {
                ["SetupPayload"] = "34970112333",
                ["NodeLabel"] = "Bulb"
            }
        };

        var result = await flow.SubmitAsync(
            StepRun, new Dictionary<string, object?>(), BuildContext(priorAnswers), CancellationToken.None);

        var error = result.Should().BeOfType<ConfigFlowResult.Error>(
            "a mistyped manual code must be rejected by pre-validation before any adapter dispatch").Subject;
        error.Message.Should().Contain("printed on the device");

        SpinWait.SpinUntil(() => Volatile.Read(ref dispatched) > 0, TimeSpan.FromMilliseconds(250));
        Volatile.Read(ref dispatched).Should().Be(0, "no code this bad may reach the device");
    }

    [Fact]
    public async Task CommissionRun_ValidManualCode_PassesPreValidation_AndDispatches()
    {
        var (flow, plugin) = BuildFlowWithPlugin();
        var commissions = 0;
        InjectAutoResolvingConnection(
            plugin,
            new MatterCommissionResponse(
                CorrelationId: Guid.NewGuid(), Success: true, NodeId: 1UL, VendorId: 0, ProductId: 0, DeviceTypeId: 0),
            onCommission: () => Interlocked.Increment(ref commissions));

        var priorAnswers = new Dictionary<string, IReadOnlyDictionary<string, object?>>
        {
            [StepForm] = new Dictionary<string, object?>
            {
                ["SetupPayload"] = "34970112332",
                ["NodeLabel"] = "Bulb"
            }
        };

        var result = await RunToCompletionAsync(flow, BuildContext(priorAnswers));

        result.Should().NotBeOfType<ConfigFlowResult.Error>(
            "a valid manual pairing code must pass pre-validation and proceed to dispatch");

        Volatile.Read(ref commissions).Should().Be(1, "a valid code must reach the device exactly once");
    }

    [Fact]
    public async Task CommissionRun_WhenAdapterReportsFailure_ReturnsError_WithAdapterMessage()
    {
        var (flow, plugin) = BuildFlowWithPlugin();
        var response = new MatterCommissionResponse(
            CorrelationId: Guid.NewGuid(),
            Success: false,
            NodeId: 0UL,
            VendorId: 0,
            ProductId: 0,
            DeviceTypeId: 0,
            ErrorCode: "E_PAIR",
            ErrorMessage: "device exited pairing mode");

        InjectAutoResolvingConnection(plugin, response);

        var priorAnswers = new Dictionary<string, IReadOnlyDictionary<string, object?>>
        {
            [StepForm] = new Dictionary<string, object?>
            {
                ["SetupPayload"] = "MT:AAABBBCCCDDDEEE",
                ["NodeLabel"] = "Failing Bulb"
            }
        };

        var result = await RunToCompletionAsync(flow, BuildContext(priorAnswers));

        var error = result.Should().BeOfType<ConfigFlowResult.Error>().Subject;
        error.Message.Should().Contain("device exited pairing mode");
    }

    [Fact]
    public async Task A_Thread_device_without_a_dataset_is_told_how_to_fix_it_not_to_retry_pairing()
    {
        var (flow, plugin) = BuildFlowWithPlugin();
        const string remedy = "This is a Thread device and the adapter has no Thread dataset to give it. "
            + "Choose a threadSource on the Matter adapter and fill in threadBorderRouterUrl or threadDataset, or "
            + "commission the device in your hub's own app and share it to Reeve.";
        InjectAutoResolvingConnection(plugin, new MatterCommissionResponse(
            CorrelationId: Guid.NewGuid(), Success: false, NodeId: 0UL, VendorId: 0, ProductId: 0, DeviceTypeId: 0,
            ErrorCode: MatterCommissionErrorCodes.ThreadDatasetUnavailable, ErrorMessage: remedy));

        var result = await RunToCompletionAsync(flow, BuildContext(new Dictionary<string, IReadOnlyDictionary<string, object?>>
        {
            [StepForm] = new Dictionary<string, object?> { ["SetupPayload"] = "MT:AAABBBCCCDDDEEE", ["NodeLabel"] = "Thread Lock" },
        }));

        var error = result.Should().BeOfType<ConfigFlowResult.Error>().Subject;
        error.Message.Should().Be(remedy);
    }

    [Fact]
    public async Task A_wrong_setup_code_is_named_as_such_not_as_a_generic_failure()
    {
        var (flow, plugin) = BuildFlowWithPlugin();
        InjectAutoResolvingConnection(plugin, new MatterCommissionResponse(
            CorrelationId: Guid.NewGuid(), Success: false, NodeId: 0UL, VendorId: 0, ProductId: 0, DeviceTypeId: 0,
            ErrorCode: MatterCommissionErrorCodes.WrongPasscode, ErrorMessage: "the passcode is wrong for this device"));

        var result = await RunToCompletionAsync(flow, BuildContext(new Dictionary<string, IReadOnlyDictionary<string, object?>>
        {
            [StepForm] = new Dictionary<string, object?> { ["SetupPayload"] = "MT:AAABBBCCCDDDEEE", ["NodeLabel"] = "Lamp" },
        }));

        var error = result.Should().BeOfType<ConfigFlowResult.Error>().Subject;
        error.Message.Should().StartWith("The setup code does not match this device.");
    }

    [Fact]
    public async Task A_Bluetooth_device_with_a_radio_that_is_not_powered_is_not_told_to_retry_pairing()
    {
        var (flow, plugin) = BuildFlowWithPlugin();
        const string remedy = "This device can only be commissioned over Bluetooth, but the BLE radio is unknown, not powered on.";
        InjectAutoResolvingConnection(plugin, new MatterCommissionResponse(
            CorrelationId: Guid.NewGuid(), Success: false, NodeId: 0UL, VendorId: 0, ProductId: 0, DeviceTypeId: 0,
            ErrorCode: MatterCommissionErrorCodes.BleRadioNotPowered, ErrorMessage: remedy));

        var result = await RunToCompletionAsync(flow, BuildContext(new Dictionary<string, IReadOnlyDictionary<string, object?>>
        {
            [StepForm] = new Dictionary<string, object?> { ["SetupPayload"] = "MT:AAABBBCCCDDDEEE", ["NodeLabel"] = "Thermostat" },
        }));

        var error = result.Should().BeOfType<ConfigFlowResult.Error>().Subject;
        error.Message.Should().Be(remedy);
    }

    [Fact]
    public async Task CommissionRun_SetupPayload_NeverAppearsInAnyLog()
    {
        var capturedLogs = new List<string>();
        var plugin = BuildPlugin(logger: new CapturingLogger(capturedLogs));
        var flow = new HostResolvedActionFlow(plugin, "commission");

        var priorAnswers = new Dictionary<string, IReadOnlyDictionary<string, object?>>
        {
            [StepForm] = new Dictionary<string, object?>
            {
                ["SetupPayload"] = SecretSetupPayload,
                ["NodeLabel"] = "Test Bulb"
            }
        };

        await RunToCompletionAsync(flow, BuildContext(priorAnswers));

        capturedLogs.Should().NotContain(log => log.Contains(SecretSetupPayload),
            "SetupPayload is Sensitive=true and must NEVER be written to any log at any level");
    }

    [Fact]
    public async Task CommissionRun_NodeLabel_MayBeLogged_ButSetupPayload_IsNot()
    {
        var capturedLogs = new List<string>();
        var plugin = BuildPlugin(logger: new CapturingLogger(capturedLogs));
        var flow = new HostResolvedActionFlow(plugin, "commission");

        var priorAnswers = new Dictionary<string, IReadOnlyDictionary<string, object?>>
        {
            [StepForm] = new Dictionary<string, object?>
            {
                ["SetupPayload"] = SecretSetupPayload,
                ["NodeLabel"] = "MySafeLabelValue"
            }
        };

        await RunToCompletionAsync(flow, BuildContext(priorAnswers));

        capturedLogs.Should().NotContain(log => log.Contains(SecretSetupPayload),
            "SetupPayload must not appear in logs even when NodeLabel is allowed to appear");
    }

    [Fact]
    public async Task CommissionRun_DoesNotClaimTheFabricIsAtRisk()
    {
        var capturedLogs = new List<string>();
        var plugin = BuildPlugin(logger: new CapturingLogger(capturedLogs));
        var flow = new HostResolvedActionFlow(plugin, "commission");

        var commissionResponse = new MatterCommissionResponse(
            CorrelationId: Guid.NewGuid(),
            Success: true,
            NodeId: 1012UL,
            VendorId: 0x1234,
            ProductId: 0x5678,
            DeviceTypeId: 0xABCDU);

        InjectAutoResolvingConnection(plugin, commissionResponse);

        var priorAnswers = new Dictionary<string, IReadOnlyDictionary<string, object?>>
        {
            [StepForm] = new Dictionary<string, object?>
            {
                ["SetupPayload"] = "MT:AAABBBCCCDDDEEE",
                ["NodeLabel"] = "Bulb"
            }
        };

        var result = await RunToCompletionAsync(flow, BuildContext(priorAnswers));

        result.Should().BeOfType<ConfigFlowResult.Finish>();

        capturedLogs.Should().NotContain(
            log => log.Contains("will require re-commissioning", StringComparison.OrdinalIgnoreCase),
            "telling an operator their fabric is at risk when it is not is how a log stops being read");

        var storedFabric = await plugin.FabricStore.GetFabricAsync();
        storedFabric.Should().NotBeNull("a commissioned fabric is recorded");
    }

    [Fact]
    public async Task UnknownStepId_ReturnsError()
    {
        var (flow, _) = BuildFlowWithPlugin();
        var result = await flow.SubmitAsync(
            "totally-unknown-step", new Dictionary<string, object?>(), BuildContext(), CancellationToken.None);

        result.Should().BeOfType<ConfigFlowResult.Error>();
    }

    [Fact]
    public async Task SecondCommission_KeepsTheExistingFabricRecord()
    {
        var (flow, plugin) = BuildFlowWithPlugin();
        InjectAutoResolvingConnection(plugin, new MatterCommissionResponse(Guid.NewGuid(), true, 100UL, 0xFFF1, 0x8000, 0x0100U));
        await RunToCompletionAsync(flow, BuildContext(FormAnswers("MT:abc123", null)));
        var first = await plugin.FabricStore.GetFabricAsync();

        InjectAutoResolvingConnection(plugin, new MatterCommissionResponse(Guid.NewGuid(), true, 200UL, 0xFFF1, 0x8001, 0x0100U));
        await RunToCompletionAsync(flow, BuildContext(FormAnswers("MT:abc123", null)));

        (await plugin.FabricStore.GetFabricAsync())!.Id.Should().Be(first!.Id);
    }

    [Fact]
    public async Task CommissionAfterReset_CreatesNewFabricRecord()
    {
        var (flow, plugin) = BuildFlowWithPlugin();
        var resp = new MatterCommissionResponse(Guid.NewGuid(), true, 300UL,
            0xFFF1, 0x8000, 0x0100U);
        InjectAutoResolvingConnection(plugin, resp);

        var context = BuildContext(FormAnswers("MT:abc123", null));
        await RunToCompletionAsync(flow, context);
        var firstFabric = await plugin.FabricStore.GetFabricAsync();
        firstFabric.Should().NotBeNull();

        await plugin.FabricStore.DeleteFabricAsync(firstFabric!.Id);
        (await plugin.FabricStore.GetFabricAsync()).Should().BeNull("fabric deleted by reset");

        InjectAutoResolvingConnection(plugin, resp with { NodeId = 301UL, CorrelationId = Guid.NewGuid() });
        await RunToCompletionAsync(flow, BuildContext(FormAnswers("MT:abc123", null)));

        var newFabric = await plugin.FabricStore.GetFabricAsync();
        newFabric.Should().NotBeNull("commission after reset must create a fresh fabric record");
        newFabric!.Id.Should().NotBe(firstFabric.Id, "fresh record should have a new Guid");
    }

    [Fact]
    public async Task The_first_device_name_is_not_taken_as_the_fabric_label_and_the_status_shows_the_real_one()
    {
        var (flow, plugin) = BuildFlowWithPlugin();
        var resp = new MatterCommissionResponse(Guid.NewGuid(), true, 400UL, 0xFFF1, 0x8000, 0x0100U);
        InjectAutoResolvingConnection(plugin, resp);

        await RunToCompletionAsync(flow, BuildContext(FormAnswers("MT:abc123", "thermostat label")));

        var status = (await plugin.BuildViewAsync("status", CancellationToken.None))!.Payload;
        status.Should().Contain("- **Label:** Reeve").And.NotContain("- **Label:** thermostat label");
        (await plugin.FabricStore.GetFabricAsync())!.FabricLabel.Should().Be("Reeve");
    }

    [Fact]
    public async Task A_record_made_with_a_device_name_as_its_label_shows_the_real_label_and_is_corrected_by_the_next_commission()
    {
        var (flow, plugin) = BuildFlowWithPlugin();
        var mislabelled = new StoredFabric(Guid.NewGuid(), "thermostat label", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        await plugin.FabricStore.SaveFabricAsync(mislabelled);

        var before = (await plugin.BuildViewAsync("status", CancellationToken.None))!.Payload;
        before.Should().Contain("- **Label:** Reeve").And.NotContain("thermostat label");

        InjectAutoResolvingConnection(plugin, new MatterCommissionResponse(Guid.NewGuid(), true, 401UL, 0xFFF1, 0x8000,
            0x0100U));
        await RunToCompletionAsync(flow, BuildContext(FormAnswers("MT:abc123", null)));

        var corrected = await plugin.FabricStore.GetFabricAsync();
        corrected!.Id.Should().Be(mislabelled.Id, "the record is kept, only its label is corrected");
        corrected.FabricLabel.Should().Be("Reeve");
    }

    private static IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>> FormAnswers(
        string setupPayload, string? nodeLabel)
        => new Dictionary<string, IReadOnlyDictionary<string, object?>>
        {
            [StepForm] = new Dictionary<string, object?>
            {
                ["SetupPayload"] = setupPayload,
                ["NodeLabel"] = nodeLabel,
            }
        };

    private static async Task<ConfigFlowResult> RunToCompletionAsync(
        IInstanceActionFlow flow, InstanceActionContext context)
    {
        for (var i = 0; i < 200; i++)
        {
            var result = await flow.SubmitAsync(
                StepRun, new Dictionary<string, object?>(), context, CancellationToken.None);
            if (result is not ConfigFlowResult.Poll) return result;
            await Task.Delay(20);
        }

        throw new InvalidOperationException("the run step never left the Poll state");
    }

    private static Dictionary<string, IReadOnlyDictionary<string, object?>> RunnablePriors() => new()
    {
        [StepForm] = new Dictionary<string, object?> { ["SetupPayload"] = "MT:Y.K9042C00KA0648G00" },
    };

    [Fact]
    public async Task A_commissioning_run_answers_the_host_instead_of_holding_the_step()
    {
        var (flow, plugin) = BuildFlowWithPlugin();
        var adapter = new HeldPairingSender();
        MatterPluginTestSeam.InjectCommandSender(plugin, adapter);
        var context = BuildContext(RunnablePriors());

        var first = await flow.SubmitAsync(
            StepRun, new Dictionary<string, object?>(), context, CancellationToken.None);

        first.Should().BeOfType<ConfigFlowResult.Poll>("a run held at the adapter cannot have settled");
        adapter.Release();
        (await RunToCompletionAsync(flow, context)).Should().BeOfType<ConfigFlowResult.Error>(
            "the released pairing times out, and that outcome still has to arrive on a later poll");
    }

    [Fact]
    public async Task A_finished_run_is_still_reported_after_the_plugin_stops()
    {
        var (flow, plugin) = BuildFlowWithPlugin();
        var context = BuildContext(RunnablePriors());

        var settled = await RunToCompletionAsync(flow, context);
        settled.Should().BeOfType<ConfigFlowResult.Error>();

        await plugin.StopAsync(CancellationToken.None);
        var afterStop = await flow.SubmitAsync(
            StepRun, new Dictionary<string, object?>(), context, CancellationToken.None);

        afterStop.Should().BeSameAs(settled, "a run already made is reported, not re-judged against the lifetime");
    }

    [Fact]
    public async Task Polling_the_run_step_does_not_start_a_second_commissioning()
    {
        var (flow, plugin) = BuildFlowWithPlugin();
        var adapter = new HeldPairingSender();
        MatterPluginTestSeam.InjectCommandSender(plugin, adapter);
        var context = BuildContext(RunnablePriors());

        (await flow.SubmitAsync(StepRun, new Dictionary<string, object?>(), context, CancellationToken.None))
            .Should().BeOfType<ConfigFlowResult.Poll>("a run still held at the adapter cannot have settled");
        await adapter.PairingStarted.WaitAsync(TimeSpan.FromSeconds(30));

        for (var i = 0; i < 20; i++)
        {
            (await flow.SubmitAsync(StepRun, new Dictionary<string, object?>(), context, CancellationToken.None))
                .Should().BeOfType<ConfigFlowResult.Poll>("the pairing the first submit armed is still running");
        }

        adapter.Release();
        var settled = await RunToCompletionAsync(flow, context);
        settled.Should().BeOfType<ConfigFlowResult.Error>(
            "with no adapter behind it the run fails, and that outcome still has to reach the operator");

        for (var i = 0; i < 5; i++)
        {
            (await flow.SubmitAsync(StepRun, new Dictionary<string, object?>(), context, CancellationToken.None))
                .Should().BeSameAs(settled, "every later poll must be answered from that same run");
        }

        adapter.Pairings.Should().Be(1, "the device must be paired once no matter how often the step is polled");
    }

    private sealed class HeldPairingSender : IWorkloadCommandSender
    {
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _pairings;

        public Task PairingStarted => _started.Task;

        public int Pairings => Volatile.Read(ref _pairings);

        public void Release() => _release.TrySetResult();

        public ValueTask<WorkloadCommandDispatch> SendAdapterCommandAsync(
            string workloadId, AdapterCommand command, CancellationToken ct)
            => ValueTask.FromResult(new WorkloadCommandDispatch(WorkloadCommandDispatchOutcome.Delivered, 1, 1, 0));

        public async Task<WorkloadCommandAwaitResult> SendAdapterCommandAndAwaitAsync(
            string workloadId, AdapterCommand command, TimeSpan timeout, CancellationToken ct)
        {
            if (command.CommandKind == MatterAdapterSessionFrames.CommandKinds.Commission)
            {
                Interlocked.Increment(ref _pairings);
                _started.TrySetResult();
                await _release.Task.ConfigureAwait(false);
            }

            return new WorkloadCommandAwaitResult(WorkloadCommandAwaitOutcome.Timeout, null!);
        }
    }

    private static MatterPlugin BuildPlugin(ILogger? logger = null)
    {
        var auditSink = Substitute.For<IPluginAuditSink>();
        auditSink.WriteAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Guid?>(), Arg.Any<Guid?>(),
            Arg.Any<object?>(), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);

        var host = Substitute.For<IPluginHostServices>();
        host.Logger.Returns(logger ?? NullLogger.Instance);
        host.AuditSink.Returns(auditSink);
        host.WithObjectStorage(new FakeObjectStorage());

        return new MatterPlugin(
            Guid.NewGuid(),
            new Dictionary<string, string>(),
            host);
    }

    private static IInstanceActionFlow BuildFlow(ILogger? logger = null)
        => new HostResolvedActionFlow(BuildPlugin(logger), "commission");

    private static Dictionary<string, object?> ValidCodeAnswers() =>
        new() { ["SetupPayload"] = "34970112332", ["NodeLabel"] = "Bulb" };

    private static (IInstanceActionFlow flow, MatterPlugin plugin) BuildFlowWithPlugin(ILogger? logger = null)
    {
        var plugin = BuildPlugin(logger);
        return (new HostResolvedActionFlow(plugin, "commission"), plugin);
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
            FlowId = $"test-flow-{Guid.NewGuid():N}",
            UserId = Guid.NewGuid(),
            PluginInstanceId = Guid.NewGuid(),
            ActionId = "commission",
            PriorStepAnswers = priorAnswers ?? new Dictionary<string, IReadOnlyDictionary<string, object?>>(),
            HostServices = host
        };
    }

    private static void InjectAutoResolvingConnection(
        MatterPlugin plugin, MatterCommissionResponse response, Action? onCommission = null)
    {
        MatterPluginTestSeam.InjectAutoResponder(plugin, command =>
        {
            var cid = command.CorrelationId;
            return command.CommandKind switch
            {
                MatterAdapterSessionFrames.CommandKinds.Commission =>
                    Counted(onCommission, TestWire.Serialize(response with { CorrelationId = cid })),
                MatterAdapterSessionFrames.CommandKinds.ClusterRead =>
                    TestWire.Serialize(new MatterClusterReadResponse(cid, Success: false, 0UL, 0, 0u, AttributeValuesJson: null, ErrorCode: "CLUSTER_NOT_FOUND")),
                MatterAdapterSessionFrames.CommandKinds.ClusterWrite =>
                    TestWire.Serialize(new MatterClusterWriteResponse(cid, Success: true, 0UL, 0, 0x0028u, 0x0005u)),
                MatterAdapterSessionFrames.CommandKinds.ClusterInvoke =>
                    TestWire.Serialize(new MatterClusterInvokeResponse(cid, Success: true, 0UL, 0, 0x003Eu, 0x09u)),
                _ => null
            };
        });
    }

    private static string Counted(Action? hook, string payload)
    {
        hook?.Invoke();
        return payload;
    }

    [Fact]
    public async Task CommissionAudit_CarriesResolvedVendorId_NotResponseZero()
    {
        const ushort resolvedVendorId = 0xFFF1;
        const ushort resolvedProductId = 0x8000;
        const ulong nodeId = 77UL;

        var plugin = BuildPlugin();
        var flow = new HostResolvedActionFlow(plugin, "commission");

        var commissionResponse = new MatterCommissionResponse(
            Guid.NewGuid(), true, nodeId, 0, 0, 0u);

        var basicInfoJson = $"{{\"2\":{resolvedVendorId},\"4\":{resolvedProductId}}}";
        var basicInfoResponse = new MatterClusterReadResponse(
            Guid.NewGuid(), true, nodeId, 0, 0x0028u, AttributeValuesJson: basicInfoJson);

        var capturedMetadataList = new List<object?>();
        var auditSink = Substitute.For<IPluginAuditSink>();
        auditSink.WriteAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Guid?>(), Arg.Any<Guid?>(),
            Arg.Any<object?>(), Arg.Any<CancellationToken>())
            .Returns(ci =>
            {
                var action = ci.ArgAt<string>(0);
                if (action == "matter.commissioning.succeeded")
                    capturedMetadataList.Add(ci.ArgAt<object?>(4));
                return Task.CompletedTask;
            });

        var contextHost = Substitute.For<IPluginHostServices>();
        contextHost.AuditSink.Returns(auditSink);
        contextHost.Logger.Returns(NullLogger.Instance);
        contextHost.WithObjectStorage(new FakeObjectStorage());
        var context = new InstanceActionContext
        {
            FlowId = $"test-flow-{Guid.NewGuid():N}",
            UserId = Guid.NewGuid(),
            PluginInstanceId = Guid.NewGuid(),
            ActionId = "commission",
            PriorStepAnswers = FormAnswers("MT:abc123", "Smart Bulb"),
            HostServices = contextHost,
        };

        InjectAutoResolvingWithBasicInfo(plugin, commissionResponse, basicInfoResponse);

        await RunToCompletionAsync(flow, context);

        capturedMetadataList.Should().ContainSingle(
            because: "exactly one matter.commissioning.succeeded audit must be emitted");
        var metadata = capturedMetadataList[0];
        metadata.Should().NotBeNull("audit metadata must not be null");

        var metaType = metadata!.GetType();
        var auditVendorId = (ushort?)metaType.GetProperty("vendorId")?.GetValue(metadata);
        var auditProductId = (ushort?)metaType.GetProperty("productId")?.GetValue(metadata);

        auditVendorId.Should().Be(resolvedVendorId,
            "audit must carry the RESOLVED VendorId from BasicInformation, not the zero from commission response");
        auditProductId.Should().Be(resolvedProductId,
            "audit must carry the RESOLVED ProductId from BasicInformation, not the zero from commission response");
    }

    private static void InjectAutoResolvingWithBasicInfo(
        MatterPlugin plugin,
        MatterCommissionResponse commissionResponse,
        MatterClusterReadResponse basicInfoResponse)
    {
        MatterPluginTestSeam.InjectAutoResponder(plugin, command =>
        {
            var cid = command.CorrelationId;
            return command.CommandKind switch
            {
                var k when k == MatterAdapterSessionFrames.CommandKinds.Commission => TestWire.Serialize(commissionResponse with { CorrelationId = cid }),
                var k when k == MatterAdapterSessionFrames.CommandKinds.ClusterRead => TestWire.Serialize(basicInfoResponse with { CorrelationId = cid }),
                var k when k == MatterAdapterSessionFrames.CommandKinds.ClusterWrite => TestWire.Serialize(new MatterClusterWriteResponse(cid, Success: true, 0UL, 0, 0u, 0u)),
                var k when k == MatterAdapterSessionFrames.CommandKinds.ClusterInvoke => TestWire.Serialize(new MatterClusterInvokeResponse(cid, Success: true, 0UL, 0, 0u, 0u)),
                _ => null
            };
        });
    }

    [Fact]
    public async Task NodeLabel_NonEmpty_PublishesWriteAndInvoke_OnSuccess()
    {
        var (flow, plugin) = BuildFlowWithPlugin();
        var resp = new MatterCommissionResponse(Guid.NewGuid(), true, 42UL,
            0xFFF1, 0x8000, 0x0100U);

        var capturer = InjectCapturingConnection(plugin, resp);

        var result = await RunToCompletionAsync(flow, BuildContext(FormAnswers("MT:AAABBBCCC", "Living Room Bulb")));

        result.Should().BeOfType<ConfigFlowResult.Finish>(
            "commission must succeed even after node-label write+invoke");

        capturer.Writes.Should().Contain(w =>
            w.ClusterId == 0x0028u && w.AttributeId == 0x0005u,
            "ApplyNodeLabelAsync must write BasicInformation NodeLabel attribute (0x0028/0x0005)");

        capturer.Invokes.Should().Contain(i =>
            i.ClusterId == 0x003Eu && i.CommandId == 0x09u,
            "ApplyNodeLabelAsync must invoke OperationalCredentials.UpdateFabricLabel (0x003E/0x09)");
    }

    [Fact]
    public async Task NodeLabel_Write_UsesCorrectTlvJsonWithLabel()
    {
        var (flow, plugin) = BuildFlowWithPlugin();
        var resp = new MatterCommissionResponse(Guid.NewGuid(), true, 42UL,
            0xFFF1, 0x8000, 0x0100U);

        var capturer = InjectCapturingConnection(plugin, resp);

        await RunToCompletionAsync(flow, BuildContext(FormAnswers("MT:AAABBBCCC", "Kitchen")));

        var labelWrite = capturer.Writes.FirstOrDefault(w => w.ClusterId == 0x0028u && w.AttributeId == 0x0005u);
        labelWrite.Should().NotBeNull("a write to BasicInformation NodeLabel must have been published");
        labelWrite!.ValueJson.Should().StartWith("\"",
            "BasicInformation NodeLabel write must use TLV-JSON STRING type");
        labelWrite.ValueJson.Should().Contain("Kitchen",
            "the label value must appear in the write payload");
    }

    [Fact]
    public async Task NodeLabel_Invoke_UsesFixedFabricLabel_Reeve()
    {
        var (flow, plugin) = BuildFlowWithPlugin();
        var resp = new MatterCommissionResponse(Guid.NewGuid(), true, 42UL,
            0xFFF1, 0x8000, 0x0100U);

        var capturer = InjectCapturingConnection(plugin, resp);

        await RunToCompletionAsync(flow, BuildContext(FormAnswers("MT:AAABBBCCC", "Garage Door")));

        var fabricLabelInvoke = capturer.Invokes.FirstOrDefault(i => i.ClusterId == 0x003Eu && i.CommandId == 0x09u);
        fabricLabelInvoke.Should().NotBeNull("UpdateFabricLabel invoke must have been published");
        fabricLabelInvoke!.CommandJson.Should().Contain("Reeve",
            "UpdateFabricLabel payload must set the fabric label to 'Reeve'");
    }

    [Fact]
    public async Task NodeLabel_LongerThan32Chars_TruncatedToExactly32()
    {
        var (flow, plugin) = BuildFlowWithPlugin();
        var resp = new MatterCommissionResponse(Guid.NewGuid(), true, 42UL,
            0xFFF1, 0x8000, 0x0100U);

        var capturer = InjectCapturingConnection(plugin, resp);
        var longLabel = new string('A', 33);

        await RunToCompletionAsync(flow, BuildContext(FormAnswers("MT:AAABBBCCC", longLabel)));

        var labelWrite = capturer.Writes.FirstOrDefault(w => w.ClusterId == 0x0028u && w.AttributeId == 0x0005u);
        labelWrite.Should().NotBeNull("a write to BasicInformation NodeLabel must have been published even for long labels");
        labelWrite!.ValueJson.Should().Contain(new string('A', 32),
            "label must be truncated to 32 characters");
        labelWrite.ValueJson.Should().NotContain(new string('A', 33),
            "label must NOT exceed 32 characters in the write payload");
    }

    [Fact]
    public async Task NodeLabel_MultibyteLabel_TruncatedTo32Utf8Bytes_NotMangled()
    {
        var (flow, plugin) = BuildFlowWithPlugin();
        var resp = new MatterCommissionResponse(Guid.NewGuid(), true, 42UL,
            0xFFF1, 0x8000, 0x0100U);

        var capturer = InjectCapturingConnection(plugin, resp);

        const string emoji = "\U0001F680";
        var longLabel = string.Concat(Enumerable.Repeat(emoji, 10));

        await RunToCompletionAsync(flow, BuildContext(FormAnswers("MT:AAABBBCCC", longLabel)));

        var labelWrite = capturer.Writes.FirstOrDefault(w => w.ClusterId == 0x0028u && w.AttributeId == 0x0005u);
        labelWrite.Should().NotBeNull("a write to BasicInformation NodeLabel must have been published");

        using var doc = System.Text.Json.JsonDocument.Parse(labelWrite!.ValueJson);
        var written = doc.RootElement.GetString();
        written.Should().NotBeNull();

        var byteCount = System.Text.Encoding.UTF8.GetByteCount(written!);
        byteCount.Should().BeLessThanOrEqualTo(32,
            "Matter NodeLabel max is 32 UTF-8 BYTES (Matter Core Specification 11.1.5.2), not 32 UTF-16 chars");

        var reDecoded = System.Text.Encoding.UTF8.GetString(System.Text.Encoding.UTF8.GetBytes(written!));
        reDecoded.Should().Be(written, "truncation must not split a multibyte UTF-8 sequence");
        written.Should().NotContain("�", "no replacement character — the label must not be mangled");

        written.Should().Be(string.Concat(Enumerable.Repeat(emoji, 8)),
            "byte-correct truncation keeps 8 whole emoji (32 bytes), dropping the last two entirely");
    }

    [Fact]
    public async Task NodeLabel_Empty_PublishesNeitherWriteNorInvoke()
    {
        var (flow, plugin) = BuildFlowWithPlugin();
        var resp = new MatterCommissionResponse(Guid.NewGuid(), true, 42UL,
            0xFFF1, 0x8000, 0x0100U);

        var capturer = InjectCapturingConnection(plugin, resp);

        var result = await RunToCompletionAsync(flow, BuildContext(FormAnswers("MT:AAABBBCCC", "")));

        result.Should().BeOfType<ConfigFlowResult.Finish>(
            "commission with empty label must still succeed");
        capturer.Writes.Should().NotContain(w => w.ClusterId == 0x0028u,
            "empty label → no BasicInformation NodeLabel write");
        capturer.Invokes.Should().NotContain(i => i.ClusterId == 0x003Eu && i.CommandId == 0x09u,
            "empty label → no UpdateFabricLabel invoke");
    }

    [Fact]
    public async Task NodeLabel_Null_PublishesNeitherWriteNorInvoke()
    {
        var (flow, plugin) = BuildFlowWithPlugin();
        var resp = new MatterCommissionResponse(Guid.NewGuid(), true, 42UL,
            0xFFF1, 0x8000, 0x0100U);

        var capturer = InjectCapturingConnection(plugin, resp);

        var result = await RunToCompletionAsync(flow, BuildContext(FormAnswers("MT:AAABBBCCC", null)));

        result.Should().BeOfType<ConfigFlowResult.Finish>(
            "commission with null label must still succeed");
        capturer.Writes.Should().NotContain(w => w.ClusterId == 0x0028u,
            "null label → no BasicInformation NodeLabel write");
        capturer.Invokes.Should().NotContain(i => i.ClusterId == 0x003Eu && i.CommandId == 0x09u,
            "null label → no UpdateFabricLabel invoke");
    }

    [Fact]
    public async Task NodeLabel_WriteFailure_DoesNotFailCommission()
    {
        var (flow, plugin) = BuildFlowWithPlugin();
        var resp = new MatterCommissionResponse(Guid.NewGuid(), true, 42UL,
            0xFFF1, 0x8000, 0x0100U);

        var capturer = InjectCapturingConnection(plugin, resp, failWrites: true);

        var result = await RunToCompletionAsync(flow, BuildContext(FormAnswers("MT:AAABBBCCC", "Study Light")));

        result.Should().BeOfType<ConfigFlowResult.Finish>(
            "write failure in ApplyNodeLabelAsync must NOT fail the commission");
    }

    [Fact]
    public async Task NodeLabel_LabelWithSpecialChars_IsJsonEscapedInPayload()
    {
        var (flow, plugin) = BuildFlowWithPlugin();
        var resp = new MatterCommissionResponse(Guid.NewGuid(), true, 42UL,
            0xFFF1, 0x8000, 0x0100U);

        var capturer = InjectCapturingConnection(plugin, resp);
        var labelWithQuote = "Room \"A\"";

        await RunToCompletionAsync(flow, BuildContext(FormAnswers("MT:AAABBBCCC", labelWithQuote)));

        var labelWrite = capturer.Writes.FirstOrDefault(w => w.ClusterId == 0x0028u && w.AttributeId == 0x0005u);
        labelWrite.Should().NotBeNull("write must be published for label with special chars");
        var act = () => System.Text.Json.JsonDocument.Parse(labelWrite!.ValueJson);
        act.Should().NotThrow("the write ValueJson must be valid JSON (special chars escaped)");
    }

    private static NodeLabelCapturer InjectCapturingConnection(
        MatterPlugin plugin,
        MatterCommissionResponse response,
        bool failWrites = false)
    {
        var capturer = new NodeLabelCapturer();
        MatterPluginTestSeam.InjectAutoResponder(plugin, command =>
        {
            var cid = command.CorrelationId;
            switch (command.CommandKind)
            {
                case var k when k == MatterAdapterSessionFrames.CommandKinds.Commission:
                    return TestWire.Serialize(response with { CorrelationId = cid });
                case var k when k == MatterAdapterSessionFrames.CommandKinds.ClusterRead:
                    return TestWire.Serialize(new MatterClusterReadResponse(cid, Success: false, 0UL, 0, 0u, AttributeValuesJson: null, ErrorCode: "CLUSTER_NOT_FOUND"));
                case var k when k == MatterAdapterSessionFrames.CommandKinds.ClusterWrite:
                    if (MatterAdapterSessionFrames.ReadPayload(command.PayloadJson, MatterProtocolJson.Default.MatterClusterWriteRequest) is { } wr) capturer.Writes.Add(wr);
                    return failWrites
                        ? TestWire.Serialize(new MatterClusterWriteResponse(cid, Success: false, 0UL, 0, 0u, 0u, ErrorCode: "UNSUPPORTED_ATTRIBUTE"))
                        : TestWire.Serialize(new MatterClusterWriteResponse(cid, Success: true, 0UL, 0, 0u, 0u));
                case var k when k == MatterAdapterSessionFrames.CommandKinds.ClusterInvoke:
                    if (MatterAdapterSessionFrames.ReadPayload(command.PayloadJson, MatterProtocolJson.Default.MatterClusterInvokeRequest) is { } ir) capturer.Invokes.Add(ir);
                    return TestWire.Serialize(new MatterClusterInvokeResponse(cid, Success: true, 0UL, 0, 0u, 0u));
                default:
                    return null;
            }
        });
        return capturer;
    }

    private sealed class NodeLabelCapturer
    {
        public readonly List<MatterClusterWriteRequest> Writes = new();
        public readonly List<MatterClusterInvokeRequest> Invokes = new();
    }
}

internal sealed class CapturingLogger : ILogger
{
    private readonly List<string> _messages;

    public CapturingLogger(List<string> messages) => _messages = messages;

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        LoggedSecrets.Check(state);
        var msg = formatter(state, exception);
        _messages.Add(msg);
        if (state is not null)
            _messages.Add(state.ToString() ?? string.Empty);
        if (exception is not null)
            _messages.Add(exception.ToString());
    }
}
