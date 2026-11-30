using System.Reflection;
using System.Text.Json;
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

public sealed class MatterShareDeviceActionFlowTests
{
    private const string StepIntro = "share-device-intro";
    private const string StepForm = "share-device-form";
    private const string StepRun = "share-device-run";
    private const string StepConfirmClose = "share-device-confirm-close";
    private const string FieldNodeId = "NodeId";
    private const string FieldConfirmClose = "ConfirmClose";

    private const string OpenKind = MatterAdapterSessionFrames.CommandKinds.OpenCommissioningWindow;
    private const string RevokeKind = MatterAdapterSessionFrames.CommandKinds.RevokeCommissioningWindow;

    private const string ClosureNotice = "has been closed";

    [Fact]
    public void Plugin_ExposesShareDeviceActionFlow()
    {
        var plugin = BuildPlugin();
        var flow = plugin.InstanceActionFlows.Should()
            .Contain(f => f.ActionId == "share-device")
            .Which;
        flow.Label.Should().NotBeNullOrWhiteSpace();
        flow.Label.ToLowerInvariant().Should().Contain("share");
    }

    [Fact]
    public void ShareDeviceFlow_StartStep_IsInfoMessage()
    {
        var flow = BuildFlow();
        flow.StartStep.Mode.Should().Be(ConfigFlowStepMode.InfoMessage);
        flow.StartStep.Id.Should().Be(StepIntro);
    }

    [Fact]
    public async Task IntroStep_WhenNoNodes_ReturnsError()
    {
        var flow = BuildFlow();
        var result = await flow.SubmitAsync(StepIntro, Empty(), BuildContext(), CancellationToken.None);
        result.Should().BeOfType<ConfigFlowResult.Error>()
            .Which.Message.ToLowerInvariant().Should().ContainAny("no commissioned", "no devices", "nothing");
    }

    [Fact]
    public async Task IntroStep_WithNodes_AdvancesToForm_WithNodeIdField()
    {
        var (flow, plugin) = BuildFlowWithPlugin();
        await SeedNodeAsync(plugin, 555UL);
        await SeedNodeAsync(plugin, 666UL);

        var result = await flow.SubmitAsync(StepIntro, Empty(), BuildContext(), CancellationToken.None);

        var next = result.Should().BeOfType<ConfigFlowResult.NextStep>().Subject;
        next.Step.Id.Should().Be(StepForm);
        next.Step.Mode.Should().Be(ConfigFlowStepMode.Form);
        var field = next.Step.Fields!.Should().Contain(f => f.Name == FieldNodeId).Which;
        field.Required.Should().BeTrue();
        field.Type.Should().Be(PluginConfigFieldType.Select);
        field.Options!.Select(o => o.Value).Should().BeEquivalentTo("555", "666");
    }

    [Fact]
    public async Task Run_AcceptsTheDeviceNameInPlaceOfTheNodeId()
    {
        var plugin = BuildPlugin();
        await SeedNodeAsync(plugin, 12345678901234567890UL, label: "Device One");
        var device = Install(plugin, new ScriptedDevice());

        await RunAsync(plugin, BuildContext(FormAnswer("device ONE")));

        var command = device.Issued.Should().ContainSingle(c => c.CommandKind == OpenKind).Subject;
        MatterAdapterSessionFrames.ReadPayload(command.PayloadJson, MatterProtocolJson.Default.MatterOpenCommissioningWindowRequest)!
            .NodeId.Should().Be(12345678901234567890UL, "a name must resolve to that device, case-insensitively");
    }

    [Fact]
    public async Task Run_NameThatMatchesNothing_ReturnsError_ListingTheDevicesThatDoExist()
    {
        var plugin = BuildPlugin();
        await SeedNodeAsync(plugin, 555UL, label: "Device One");
        var device = Install(plugin, new ScriptedDevice());

        var result = await RunAsync(plugin, BuildContext(FormAnswer("Device Nine")));

        result.Should().BeOfType<ConfigFlowResult.Error>()
            .Which.Message.Should().Contain("Device One", "a refusal has to show what the operator could have picked");
        device.Issued.Should().NotContain(c => c.CommandKind == OpenKind, "an unresolved name must never reach the fabric");
    }

    [Fact]
    public async Task Run_NameSharedByTwoDevices_RefusesRatherThanGuessing()
    {
        var plugin = BuildPlugin();
        await SeedNodeAsync(plugin, 111UL, label: "Twin");
        await SeedNodeAsync(plugin, 222UL, label: "Twin");
        var device = Install(plugin, new ScriptedDevice());

        var result = await RunAsync(plugin, BuildContext(FormAnswer("Twin")));

        result.Should().BeOfType<ConfigFlowResult.Error>()
            .Which.Message.Should().Contain("111").And.Contain("222");
        device.Issued.Should().NotContain(c => c.CommandKind == OpenKind, "an ambiguous name must never reach the fabric");
    }

    [Fact]
    public async Task FormStep_Submit_AdvancesToPollingRun()
    {
        var flow = BuildFlow();
        var result = await flow.SubmitAsync(StepForm, Empty(), BuildContext(), CancellationToken.None);

        var next = result.Should().BeOfType<ConfigFlowResult.NextStep>().Subject;
        next.Step.Id.Should().Be(StepRun);
        next.Step.Mode.Should().Be(ConfigFlowStepMode.Polling);
    }

    [Fact]
    public async Task Run_IssuesTheOpenWindowCommand()
    {
        var plugin = BuildPlugin();
        await SeedNodeAsync(plugin, 100UL);
        var device = Install(plugin, new ScriptedDevice());

        await RunAsync(plugin, BuildContext(FormAnswer("100")));

        device.Issued.Should().Contain(c => c.CommandKind == OpenKind,
            "the request must be issued as a matter.commissioning.open-window COMMAND over the session plane");
    }

    [Fact]
    public async Task Run_PublishesWellFormedCorrelatedRequest_WithNodeId()
    {
        var plugin = BuildPlugin();
        await SeedNodeAsync(plugin, 12345UL);
        var device = Install(plugin, new ScriptedDevice());

        await RunAsync(plugin, BuildContext(FormAnswer("12345")));

        var command = device.Issued.Should().ContainSingle(c => c.CommandKind == OpenKind).Subject;
        var request = MatterAdapterSessionFrames.ReadPayload(command.PayloadJson, MatterProtocolJson.Default.MatterOpenCommissioningWindowRequest);
        request.Should().NotBeNull("the payload must deserialise as MatterOpenCommissioningWindowRequest");
        request!.CorrelationId.Should().NotBe(Guid.Empty, "each request must carry a fresh CorrelationId");
        request.NodeId.Should().Be(12345UL, "the request must carry the operator-selected NodeId");
        request.TimeoutSeconds.Should().Be(
            300,
            "every second a window is open is a second in which the next share meets it and has to decide "
                + "whether to destroy it — see docs/architecture/share-device-window.md");
    }

    [Fact]
    public async Task Run_SuccessResponse_ReturnsFinish_WithCodes()
    {
        var plugin = BuildPlugin();
        await SeedNodeAsync(plugin, 100UL);
        Install(plugin, new ScriptedDevice { Open = (_, id) => Opened(id, "12345678901", "MT:Y.K90SO527JA0648G00") });

        var result = await RunAsync(plugin, BuildContext(FormAnswer("100")));

        var finish = result.Should().BeOfType<ConfigFlowResult.Finish>().Subject;
        finish.FinalConfig["Success"].Should().Be(true);
        finish.FinalConfig["ManualCode"].Should().Be("12345678901");
        finish.FinalConfig["QrCode"].Should().Be("MT:Y.K90SO527JA0648G00");
    }

    [Fact]
    public async Task Run_SuccessResponse_DescriptionContainsCodes_AndSaysNothingAboutClosing()
    {
        var plugin = BuildPlugin();
        await SeedNodeAsync(plugin, 100UL);
        Install(plugin, new ScriptedDevice { Open = (_, id) => Opened(id, "12345678901", "MT:ABCDEF") });

        var result = await RunAsync(plugin, BuildContext(FormAnswer("100")));

        var description = result.Should().BeOfType<ConfigFlowResult.Finish>().Subject.FinalConfig["Description"]?.ToString();
        description.Should().Contain("12345678901").And.Contain("MT:ABCDEF");
        description.Should().NotContain(ClosureNotice, "nothing was closed, so no one's codes stopped working");
    }

    [Fact]
    public async Task Run_FailureResponse_ReturnsError_WithAdapterErrorMessage()
    {
        var plugin = BuildPlugin();
        await SeedNodeAsync(plugin, 100UL);
        Install(plugin, new ScriptedDevice { Open = (_, id) => new(id, false, ErrorMessage: "device offline") });

        var result = await RunAsync(plugin, BuildContext(FormAnswer("100")));

        var message = result.Should().BeOfType<ConfigFlowResult.Error>().Which.Message;
        message.Should().Contain("device offline");
        message.Should().NotContain(ClosureNotice);
    }

    [Fact]
    public async Task Run_FinishesInsideTheSubmit_SoNoTickReachesAnotherReplica()
    {
        var device = new ScriptedDevice { BusyUntilRevoked = false };
        var replicaA = BuildPlugin();
        var replicaB = BuildPlugin();
        await SeedNodeAsync(replicaA, 100UL);
        Install(replicaA, device);
        Install(replicaB, device);

        var result = await new HostResolvedActionFlow(replicaA, "share-device")
            .SubmitAsync(StepRun, Empty(), BuildContext(FormAnswer("100")), CancellationToken.None);

        result.Should().BeOfType<ConfigFlowResult.Finish>("the codes are handed over by the submit that opened them");
        device.Count(OpenKind).Should().Be(1);
        device.Issued.Should().NotContain(c => c.CommandKind == RevokeKind);
    }

    [Fact]
    public async Task Run_WhenBusyWithOurOwnWindow_ClosesItAndOpensAFreshOne()
    {
        var plugin = BuildPlugin();
        await SeedNodeAsync(plugin, 100UL);
        var device = Install(plugin, new ScriptedDevice { Open = BusyThenOpened, WindowJson = Window(1, OurFabric, 0x1234) });

        var result = await RunAsync(plugin, BuildContext(FormAnswer("100")));

        var finish = result.Should().BeOfType<ConfigFlowResult.Finish>().Subject;
        finish.FinalConfig["ManualCode"].Should().Be("12345678901");
        finish.FinalConfig["Description"]?.ToString().Should().Contain(
            ClosureNotice, "an operator whose earlier codes just stopped working has to be told why");
        device.Issued.Select(c => c.CommandKind).Should().ContainInOrder(OpenKind, RevokeKind, OpenKind);
    }

    [Fact]
    public async Task Run_WhenOurWindowIsClosed_TheAuditRecordsIt()
    {
        var plugin = BuildPlugin();
        await SeedNodeAsync(plugin, 100UL);
        Install(plugin, new ScriptedDevice { Open = BusyThenOpened, WindowJson = Window(1, OurFabric, 0x1234) });
        var (context, audit) = BuildContextWithAudit(FormAnswer("100"));

        await RunAsync(plugin, context);

        await audit.Received(1).WriteAsync(
            "matter.share.stale-window-closed", Arg.Any<string>(), Arg.Any<Guid?>(), Arg.Any<Guid?>(),
            Arg.Any<object?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Run_WhenBusyWithAnotherAdminsWindow_AsksBeforeClosingAnything()
    {
        var plugin = BuildPlugin();
        await SeedNodeAsync(plugin, 100UL);
        var device = Install(plugin, new ScriptedDevice { Open = BusyThenOpened, WindowJson = Window(1, OurFabric + 1, 0xFFF1) });

        var result = await RunAsync(plugin, BuildContext(FormAnswer("100")));

        var step = result.Should().BeOfType<ConfigFlowResult.NextStep>().Subject.Step;
        step.Id.Should().Be(StepConfirmClose);
        step.Description.Should().Contain("0xFFF1", "the operator is asked about a specific admin, not an abstraction");
        device.Issued.Should().NotContain(c => c.CommandKind == RevokeKind);
    }

    [Fact]
    public async Task Run_WhenBusyWithAWindowOpenedAtTheDevice_Asks()
    {
        var plugin = BuildPlugin();
        await SeedNodeAsync(plugin, 100UL);
        var device = Install(plugin, new ScriptedDevice { Open = BusyThenOpened, WindowJson = Window(2, null, null) });

        var result = await RunAsync(plugin, BuildContext(FormAnswer("100")));

        result.Should().BeOfType<ConfigFlowResult.NextStep>().Which.Step.Id.Should().Be(StepConfirmClose);
        device.Issued.Should().NotContain(c => c.CommandKind == RevokeKind);
    }

    [Fact]
    public async Task Run_WhenTheWindowHolderCannotBeRead_AsksRatherThanAssumingItIsOurs()
    {
        var plugin = BuildPlugin();
        await SeedNodeAsync(plugin, 100UL);
        var device = Install(plugin, new ScriptedDevice { Open = BusyThenOpened, WindowJson = null });

        var result = await RunAsync(plugin, BuildContext(FormAnswer("100")));

        result.Should().BeOfType<ConfigFlowResult.NextStep>().Which.Step.Id.Should().Be(StepConfirmClose);
        device.Issued.Should().NotContain(c => c.CommandKind == RevokeKind);
    }

    [Fact]
    public async Task Run_WhenOurFabricIndexCannotBeRead_AsksRatherThanAssumingItIsOurs()
    {
        var plugin = BuildPlugin();
        await SeedNodeAsync(plugin, 100UL);
        var device = Install(plugin, new ScriptedDevice
        {
            Open = BusyThenOpened, WindowJson = Window(1, 0, 0x1234), OurFabricIndex = null,
        });

        var result = await RunAsync(plugin, BuildContext(FormAnswer("100")));

        result.Should().BeOfType<ConfigFlowResult.NextStep>().Which.Step.Id.Should().Be(StepConfirmClose);
        device.Issued.Should().NotContain(c => c.CommandKind == RevokeKind);
    }

    [Fact]
    public async Task Run_WhenBusyWithNoWindowOpen_ReportsTheArmedFailSafe_AndClosesNothing()
    {
        var plugin = BuildPlugin();
        await SeedNodeAsync(plugin, 100UL);
        var device = Install(plugin, new ScriptedDevice { Open = BusyThenOpened, WindowJson = Window(0, null, null) });

        var result = await RunAsync(plugin, BuildContext(FormAnswer("100")));

        result.Should().BeOfType<ConfigFlowResult.Error>()
            .Which.Message.Should().Contain("another commissioning");
        device.Issued.Should().NotContain(c => c.CommandKind == RevokeKind);
        device.Count(OpenKind).Should().Be(1);
    }

    [Fact]
    public async Task ConfirmClose_Declined_LeavesTheWindowAlone()
    {
        var plugin = BuildPlugin();
        await SeedNodeAsync(plugin, 100UL);
        var device = Install(plugin, new ScriptedDevice { Open = BusyThenOpened, WindowJson = Window(1, OurFabric + 1, 0xFFF1) });
        var flow = new HostResolvedActionFlow(plugin, "share-device");

        var result = await flow.SubmitAsync(
            StepConfirmClose, new Dictionary<string, object?> { [FieldConfirmClose] = false },
            BuildContext(FormAnswer("100")), CancellationToken.None);

        result.Should().BeOfType<ConfigFlowResult.Retry>("declining is not a fault, and an Error deletes the flow");
        device.Issued.Should().BeEmpty();
    }

    [Fact]
    public async Task ConfirmClose_Accepted_ReturnsToThePollingRun_WhichClosesTheWindowAndReopens()
    {
        var plugin = BuildPlugin();
        await SeedNodeAsync(plugin, 100UL);
        var device = Install(plugin, new ScriptedDevice { BusyUntilRevoked = true, WindowJson = Window(1, OurFabric + 1, 0xFFF1) });
        var flow = new HostResolvedActionFlow(plugin, "share-device");
        var confirm = new Dictionary<string, object?> { [FieldConfirmClose] = true };

        var asked = await RunAsync(plugin, BuildContext(FormAnswer("100")));
        asked.Should().BeOfType<ConfigFlowResult.NextStep>().Which.Step.Id.Should().Be(StepConfirmClose);

        var accepted = await flow.SubmitAsync(StepConfirmClose, confirm, BuildContext(FormAnswer("100")), CancellationToken.None);

        accepted.Should().BeOfType<ConfigFlowResult.NextStep>().Which.Step.Mode.Should().Be(ConfigFlowStepMode.Polling);

        var result = await RunAsync(plugin, BuildContext(FormAnswer("100"), (StepConfirmClose, confirm)));

        result.Should().BeOfType<ConfigFlowResult.Finish>()
            .Which.FinalConfig["Description"]?.ToString().Should().Contain(ClosureNotice);
        device.Issued.Select(c => c.CommandKind).Should().ContainInOrder(OpenKind, OpenKind, RevokeKind, OpenKind);
    }

    [Fact]
    public async Task ConfirmClose_WhenTheWindowHasClosedMeanwhile_RevokesNothing()
    {
        var plugin = BuildPlugin();
        await SeedNodeAsync(plugin, 100UL);
        var device = Install(plugin, new ScriptedDevice { Open = (_, id) => Busy(id), WindowJson = Window(0, null, null) });
        var confirm = new Dictionary<string, object?> { [FieldConfirmClose] = true };

        var result = await RunAsync(plugin, BuildContext(FormAnswer("100"), (StepConfirmClose, confirm)));

        result.Should().BeOfType<ConfigFlowResult.Error>()
            .Which.Message.Should().Contain("another commissioning").And.NotContain(ClosureNotice);
        device.Issued.Should().NotContain(c => c.CommandKind == RevokeKind);
    }

    [Fact]
    public async Task Run_WhenOurFabricHoldsAWindowOfAnUnknownKind_Asks()
    {
        var plugin = BuildPlugin();
        await SeedNodeAsync(plugin, 100UL);
        var device = Install(plugin, new ScriptedDevice { Open = BusyThenOpened, WindowJson = Window(7, OurFabric, 0x1234) });

        var result = await RunAsync(plugin, BuildContext(FormAnswer("100")));

        result.Should().BeOfType<ConfigFlowResult.NextStep>().Which.Step.Id.Should().Be(StepConfirmClose);
        device.Issued.Should().NotContain(c => c.CommandKind == RevokeKind);
    }

    [Fact]
    public async Task Run_WhenTheRevokeGoesUnanswered_AuditsIt_AndDisclosesOnceTheReopenSucceeds()
    {
        var plugin = BuildPlugin();
        await SeedNodeAsync(plugin, 100UL);
        Install(plugin, new ScriptedDevice
        {
            Open = BusyThenOpened, WindowJson = Window(1, OurFabric, 0x1234), RevokeTimesOut = true,
        });
        var (context, audit) = BuildContextWithAudit(FormAnswer("100"));

        var result = await RunAsync(plugin, context);

        result.Should().BeOfType<ConfigFlowResult.Finish>()
            .Which.FinalConfig["Description"]?.ToString().Should().Contain(
                ClosureNotice, "a window opening where one refused a moment ago proves the old one is gone");
        await audit.Received(1).WriteAsync(
            "matter.share.stale-window-close-unknown", Arg.Any<string>(), Arg.Any<Guid?>(), Arg.Any<Guid?>(),
            Arg.Any<object?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Run_WhenTheRevokeGoesUnanswered_AndTheReopenIsRefused_SaysItMayHaveBeenClosed()
    {
        var plugin = BuildPlugin();
        await SeedNodeAsync(plugin, 100UL);
        Install(plugin, new ScriptedDevice
        {
            Open = (_, id) => Busy(id), WindowJson = Window(1, OurFabric, 0x1234), RevokeTimesOut = true,
        });

        var result = await RunAsync(plugin, BuildContext(FormAnswer("100")));

        result.Should().BeOfType<ConfigFlowResult.Error>()
            .Which.Message.Should().Contain("may have been closed").And.NotContain(ClosureNotice);
    }

    [Fact]
    public async Task Run_BusyTokenWithoutTheWordInTheMessage_IsStillRecognised()
    {
        var plugin = BuildPlugin();
        await SeedNodeAsync(plugin, 100UL);
        var device = Install(plugin, new ScriptedDevice
        {
            Open = (n, id) => n == 1 ? Busy(id, message: "the device refused the request") : Opened(id),
            WindowJson = Window(1, OurFabric, 0x1234),
        });

        var result = await RunAsync(plugin, BuildContext(FormAnswer("100")));

        result.Should().BeOfType<ConfigFlowResult.Finish>();
        device.Issued.Should().Contain(c => c.CommandKind == RevokeKind, "the decision rides the token, not the prose");
    }

    [Fact]
    public async Task Run_TheWordBusyWithoutTheToken_IsNotTreatedAsBusy()
    {
        var plugin = BuildPlugin();
        await SeedNodeAsync(plugin, 100UL);
        var device = Install(plugin, new ScriptedDevice
        {
            Open = (n, id) => n == 1 ? Busy(id, refusal: null) : Opened(id),
            WindowJson = Window(1, OurFabric, 0x1234),
        });

        var result = await RunAsync(plugin, BuildContext(FormAnswer("100")));

        result.Should().BeOfType<ConfigFlowResult.Error>();
        device.Issued.Should().NotContain(c => c.CommandKind == RevokeKind);
        device.ReadCluster(MatterClusterMapper.ClusterAdministratorCommissioning).Should().BeFalse();
    }

    [Fact]
    public async Task Run_WhenRefusalIsNotBusy_DoesNotTouchTheWindow()
    {
        var plugin = BuildPlugin();
        await SeedNodeAsync(plugin, 100UL);
        var device = Install(plugin, new ScriptedDevice
        {
            Open = (_, id) => Busy(id, refusal: "PAKE_PARAMETER_ERROR", message: "the device refused: PAKE_PARAMETER_ERROR"),
            WindowJson = Window(1, OurFabric, 0x1234),
        });

        var result = await RunAsync(plugin, BuildContext(FormAnswer("100")));

        result.Should().BeOfType<ConfigFlowResult.Error>();
        device.Issued.Should().NotContain(c => c.CommandKind == RevokeKind);
    }

    [Fact]
    public async Task Run_WhenTheReopenIsStillRefused_StillSaysTheOldWindowWasClosed()
    {
        var plugin = BuildPlugin();
        await SeedNodeAsync(plugin, 100UL);
        Install(plugin, new ScriptedDevice { Open = (_, id) => Busy(id), WindowJson = Window(1, OurFabric, 0x1234) });

        var result = await RunAsync(plugin, BuildContext(FormAnswer("100")));

        result.Should().BeOfType<ConfigFlowResult.Error>()
            .Which.Message.Should().Contain(ClosureNotice, "the closure is disclosed on failure too, not only on success");
    }

    [Fact]
    public async Task Run_WhenTheRevokeAnswersWindowNotOpen_CountsTheWindowAsGone()
    {
        var plugin = BuildPlugin();
        await SeedNodeAsync(plugin, 100UL);
        var device = Install(plugin, new ScriptedDevice
        {
            Open = BusyThenOpened,
            WindowJson = Window(1, OurFabric, 0x1234),
            Revoke = id => new(id, false, ErrorMessage: "WINDOW_NOT_OPEN", Refusal: "WINDOW_NOT_OPEN", ClusterStatus: 4),
        });

        var result = await RunAsync(plugin, BuildContext(FormAnswer("100")));

        result.Should().BeOfType<ConfigFlowResult.Finish>()
            .Which.FinalConfig["Description"]?.ToString().Should().Contain(ClosureNotice);
        device.Count(OpenKind).Should().Be(2);
    }

    [Fact]
    public async Task Run_WhenTheRevokeFails_DoesNotClaimItClosedAnything()
    {
        var plugin = BuildPlugin();
        await SeedNodeAsync(plugin, 100UL);
        Install(plugin, new ScriptedDevice
        {
            Open = (_, id) => Busy(id),
            WindowJson = Window(1, OurFabric, 0x1234),
            Revoke = id => new(id, false, ErrorMessage: "the device did not answer"),
        });

        var result = await RunAsync(plugin, BuildContext(FormAnswer("100")));

        result.Should().BeOfType<ConfigFlowResult.Error>()
            .Which.Message.Should().NotContain(ClosureNotice);
    }

    [Fact]
    public async Task Run_MissingNodeId_ReturnsError()
    {
        var plugin = BuildPlugin();
        var result = await RunAsync(plugin, BuildContext());
        result.Should().BeOfType<ConfigFlowResult.Error>()
            .Which.Message.ToLowerInvariant().Should().Contain("device is required");
    }

    [Fact]
    public async Task Run_UnknownDeviceName_ReturnsError()
    {
        var plugin = BuildPlugin();
        var result = await RunAsync(plugin, BuildContext(FormAnswer("not-a-number")));
        result.Should().BeOfType<ConfigFlowResult.Error>()
            .Which.Message.ToLowerInvariant().Should().Contain("no commissioned device");
    }

    [Fact]
    public async Task Run_WhenAdapterNotConnected_ReturnsError()
    {
        var plugin = BuildPlugin();
        await SeedNodeAsync(plugin, 100UL);
        var result = await RunAsync(plugin, BuildContext(FormAnswer("100")));
        result.Should().BeOfType<ConfigFlowResult.Error>()
            .Which.Message.ToLowerInvariant().Should().ContainAny("adapter", "connect", "reach");
    }

    [Fact]
    public async Task Run_WhenTheAdapterNeverAnswers_ReturnsAnHonestTimeout()
    {
        var plugin = BuildPlugin();
        await SeedNodeAsync(plugin, 100UL);
        Install(plugin, new ScriptedDevice { OpenTimesOut = true });

        var result = await RunAsync(plugin, BuildContext(FormAnswer("100")));

        result.Should().BeOfType<ConfigFlowResult.Error>()
            .Which.Message.ToLowerInvariant().Should()
            .ContainAny("timeout", "timed out", "did not respond", "offline");
    }

    [Fact]
    public async Task UnknownStepId_ReturnsError()
    {
        var flow = BuildFlow();
        var result = await flow.SubmitAsync("unknown-step", Empty(), BuildContext(), CancellationToken.None);
        result.Should().BeOfType<ConfigFlowResult.Error>();
    }

    private const uint OurFabric = 1;

    private static async Task<ConfigFlowResult> RunAsync(MatterPlugin plugin, InstanceActionContext context)
    {
        var result = await new HostResolvedActionFlow(plugin, "share-device")
            .SubmitAsync(StepRun, Empty(), context, CancellationToken.None);
        result.Should().NotBeOfType<ConfigFlowResult.Poll>();
        return result;
    }

    private static Dictionary<string, object?> Empty() => new();

    private static IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>> FormAnswer(string nodeId) =>
        new Dictionary<string, IReadOnlyDictionary<string, object?>>
        {
            [StepForm] = new Dictionary<string, object?> { [FieldNodeId] = nodeId },
        };

    private static async Task SeedNodeAsync(
        MatterPlugin plugin, ulong nodeId, string? label = null, ushort vendorId = 0x1234, ushort productId = 0x5678) =>
        await plugin.FabricStore.SaveNodeAsync(new StoredNode(
            Guid.NewGuid(), nodeId, vendorId, productId, 0x0100u, null, DateTimeOffset.UtcNow,
            UniqueId: null, Label: label));

    private static MatterPlugin BuildPlugin()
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
            host);
    }

    private static IInstanceActionFlow BuildFlow() =>
        BuildPlugin().InstanceActionFlows.Single(f => f.ActionId == "share-device");

    private static (IInstanceActionFlow flow, MatterPlugin plugin) BuildFlowWithPlugin()
    {
        var plugin = BuildPlugin();
        return (plugin.InstanceActionFlows.Single(f => f.ActionId == "share-device"), plugin);
    }

    private static InstanceActionContext BuildContext(
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>>? priorAnswers = null,
        (string Step, IReadOnlyDictionary<string, object?> Answers)? extra = null) =>
        BuildContextWithAudit(priorAnswers, extra).Context;

    private static (InstanceActionContext Context, IPluginAuditSink Audit) BuildContextWithAudit(
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>>? priorAnswers = null,
        (string Step, IReadOnlyDictionary<string, object?> Answers)? extra = null)
    {
        var auditSink = Substitute.For<IPluginAuditSink>();
        auditSink.WriteAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Guid?>(), Arg.Any<Guid?>(),
            Arg.Any<object?>(), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        var host = Substitute.For<IPluginHostServices>();
        host.AuditSink.Returns(auditSink);
        host.Logger.Returns(NullLogger.Instance);
        host.WithObjectStorage(new FakeObjectStorage());

        var answers = new Dictionary<string, IReadOnlyDictionary<string, object?>>(
            priorAnswers ?? new Dictionary<string, IReadOnlyDictionary<string, object?>>());
        if (extra is { } e) answers[e.Step] = e.Answers;

        var context = new InstanceActionContext
        {
            FlowId = "test-flow-id",
            UserId = Guid.NewGuid(),
            PluginInstanceId = Guid.NewGuid(),
            ActionId = "share-device",
            PriorStepAnswers = answers,
            HostServices = host,
        };
        return (context, auditSink);
    }

    private static ScriptedDevice Install(MatterPlugin plugin, ScriptedDevice device)
    {
        MatterPluginTestSeam.InjectAutoResponder(plugin, device.Respond);
        return device;
    }

    private static MatterOpenCommissioningWindowResponse Opened(
        Guid id, string manualCode = "12345678901", string qrCode = "MT:ABCDEF") =>
        new(id, true, ManualCode: manualCode, QrCode: qrCode, Discriminator: 1234);

    private static MatterOpenCommissioningWindowResponse Busy(
        Guid id, string? refusal = "BUSY", string message = "the device refused to open a commissioning window: BUSY") =>
        new(id, false, ErrorMessage: message, Refusal: refusal, ClusterStatus: refusal is null ? null : 2);

    private static MatterOpenCommissioningWindowResponse BusyThenOpened(int attempt, Guid id) =>
        attempt == 1 ? Busy(id) : Opened(id);

    private static string Window(int status, uint? adminFabricIndex, ushort? adminVendorId) =>
        JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["0"] = status,
            ["1"] = adminFabricIndex,
            ["2"] = adminVendorId,
        });

    private sealed class ScriptedDevice
    {
        private readonly List<AdapterCommand> _issued = new();
        private int _opens;

        public Func<int, Guid, MatterOpenCommissioningWindowResponse> Open { get; init; } = (_, id) => Opened(id);

        public bool OpenTimesOut { get; init; }

        public bool RevokeTimesOut { get; init; }

        public bool BusyUntilRevoked { get; init; }

        private volatile bool _revoked;

        public string? WindowJson { get; init; } = Window(0, null, null);

        public uint? OurFabricIndex { get; init; } = OurFabric;

        public Func<Guid, MatterRevokeCommissioningWindowResponse> Revoke { get; init; } = id => new(id, true);

        public IReadOnlyList<AdapterCommand> Issued
        {
            get { lock (_issued) return _issued.ToList(); }
        }

        public int Count(string kind) => Issued.Count(c => c.CommandKind == kind);

        public bool ReadCluster(uint clusterId) => Issued.Any(c =>
            c.CommandKind == MatterAdapterSessionFrames.CommandKinds.ClusterRead &&
            MatterAdapterSessionFrames.ReadPayload(c.PayloadJson, MatterProtocolJson.Default.MatterClusterReadRequest)!.ClusterId == clusterId);

        public string? Respond(AdapterCommand command)
        {
            lock (_issued) _issued.Add(command);

            switch (command.CommandKind)
            {
                case OpenKind:
                    if (OpenTimesOut) return null;
                    var attempt = Interlocked.Increment(ref _opens);
                    return TestWire.Serialize(BusyUntilRevoked
                        ? (_revoked ? Opened(command.CorrelationId) : Busy(command.CorrelationId))
                        : Open(attempt, command.CorrelationId));

                case RevokeKind:
                    if (RevokeTimesOut) return null;
                    var revoke = Revoke(command.CorrelationId);
                    if (revoke.Success) _revoked = true;
                    return TestWire.Serialize(revoke);

                case MatterAdapterSessionFrames.CommandKinds.ClusterRead:
                    var read = MatterAdapterSessionFrames.ReadPayload(command.PayloadJson, MatterProtocolJson.Default.MatterClusterReadRequest)!;
                    var json = read.ClusterId switch
                    {
                        MatterClusterMapper.ClusterAdministratorCommissioning => WindowJson,
                        MatterClusterMapper.ClusterOperationalCredentials =>
                            OurFabricIndex is { } index ? $"{{\"5\":{index}}}" : "{}",
                        _ => null,
                    };
                    return TestWire.Serialize(new MatterClusterReadResponse(
                        command.CorrelationId, json is not null, read.NodeId, read.EndpointId, read.ClusterId,
                        AttributeValuesJson: json, ErrorMessage: json is null ? "read failed" : null));

                default:
                    return null;
            }
        }
    }
}
