using System.Reflection;
using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;
using Reeve.PluginAbstractions.Actions;
using Reeve.PluginAbstractions.Configuration;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterDecommissionActionFlowTests
{
    private const string StepIntro = "decommission-intro";
    private const string StepForm = "decommission-form";
    private const string StepRun = "decommission-run";

    [Fact]
    public void Plugin_ExposesDecommissionActionFlow()
    {
        var plugin = BuildPlugin();
        var flow = plugin.InstanceActionFlows.Should().ContainSingle(f => f.ActionId == "decommission").Subject;
        flow.Label.Should().Be("Remove device");
    }

    [Fact]
    public async Task Intro_WhenNoNodes_ReturnsError()
    {
        var (flow, _, _) = BuildFlow();
        var result = await flow.SubmitAsync(StepIntro, Empty(), BuildContext(), CancellationToken.None);
        result.Should().BeOfType<ConfigFlowResult.Error>()
            .Which.Message.Should().Contain("no commissioned Matter devices");
    }

    [Fact]
    public async Task Intro_WithNodes_ReturnsForm_WithADevicePicker()
    {
        var (flow, plugin, _) = BuildFlow();
        await SeedNodeAsync(plugin, 111UL);
        await SeedNodeAsync(plugin, 222UL);

        var result = await flow.SubmitAsync(StepIntro, Empty(), BuildContext(), CancellationToken.None);

        var next = result.Should().BeOfType<ConfigFlowResult.NextStep>().Subject;
        next.Step.Id.Should().Be(StepForm);
        next.Step.Mode.Should().Be(ConfigFlowStepMode.Form);
        next.Step.Fields.Should().HaveCount(2);
        var field = next.Step.Fields!.Single(f => f.Name == "NodeId");
        field.Type.Should().Be(PluginConfigFieldType.Select);
        field.Required.Should().BeFalse("an id typed in the other field can stand alone");
        field.DefaultValue.Should().BeNull("two devices leave the operator to say which one");
        var unlisted = next.Step.Fields!.Single(f => f.Name == "UnlistedNodeId");
        unlisted.Type.Should().Be(PluginConfigFieldType.Text);
        unlisted.Required.Should().BeFalse();
    }

    [Fact]
    public async Task Form_WithNeitherASelectionNorATypedId_ReRendersTheForm()
    {
        var (flow, plugin, _) = BuildFlow();
        await SeedNodeAsync(plugin, 111UL);

        var result = await flow.SubmitAsync(StepForm, Empty(), BuildContext(), CancellationToken.None);

        result.Should().BeOfType<ConfigFlowResult.Retry>();
    }

    [Fact]
    public async Task Form_WithATypedIdTheStoreLacks_AdvancesToTheRunStep_BecauseTheAdapterIsTheCheck()
    {
        var (flow, plugin, _) = BuildFlow();
        await SeedNodeAsync(plugin, 111UL);

        var result = await flow.SubmitAsync(StepForm, TypedId("999"), BuildContext(), CancellationToken.None);

        result.Should().BeOfType<ConfigFlowResult.NextStep>().Which.Step.Id.Should().Be(StepRun);
    }

    [Fact]
    public async Task Form_WithATypedIdThatIsNotANumber_ReRendersTheForm()
    {
        var (flow, plugin, _) = BuildFlow();
        await SeedNodeAsync(plugin, 111UL);

        var result = await flow.SubmitAsync(StepForm, TypedId("abc"), BuildContext(), CancellationToken.None);

        result.Should().BeOfType<ConfigFlowResult.Retry>().Which.Message.Should().Contain("not a Node ID");
    }

    [Fact]
    public async Task Run_ATypedIdTheStoreLacksButTheAdapterHolds_IsDecommissioned()
    {
        var (flow, plugin, _) = BuildFlow();
        await SeedNodeAsync(plugin, 111UL);
        var asked = InjectDecommissionAnswer(plugin, success: true);

        var result = await flow.SubmitAsync(
            StepRun, Empty(), BuildContext(FormAnswers(selected: "111", typed: "999")), CancellationToken.None);

        var finish = result.Should().BeOfType<ConfigFlowResult.Finish>().Subject;
        finish.FinalConfig["RemovedNodeId"].Should().Be("999");
        asked.Should().Equal(999UL);
        (await plugin.FabricStore.GetNodeAsync(111UL)).Should().NotBeNull("the typed id replaces the selection");
    }

    [Theory]
    [InlineData("+5")]
    [InlineData("0")]
    [InlineData("5 5")]
    [InlineData("-5")]
    [InlineData("0x10")]
    public async Task Form_WithATypedIdThatIsNotPlainDecimal_ReRendersTheForm(string typed)
    {
        var (flow, plugin, _) = BuildFlow();
        await SeedNodeAsync(plugin, 111UL);

        var result = await flow.SubmitAsync(StepForm, TypedId(typed), BuildContext(), CancellationToken.None);

        result.Should().BeOfType<ConfigFlowResult.Retry>();
    }

    [Fact]
    public async Task Run_ATypedIdTheAdapterDroppedWithoutTheDeviceConfirming_IsClearedAndFinishes()
    {
        var (flow, plugin, _) = BuildFlow();
        await SeedNodeAsync(plugin, 111UL);
        var asked = InjectDecommissionAnswer(plugin, success: false, errorCode: "remove_pending");

        var result = await flow.SubmitAsync(StepRun, Empty(), BuildContext(FormAnswers(typed: "999")), CancellationToken.None);

        var finish = result.Should().BeOfType<ConfigFlowResult.Finish>().Subject;
        finish.FinalConfig["RemovedNodeId"].Should().Be("999");
        finish.FinalConfig["RemovedOnDevice"].Should().Be(false);
        asked.Should().Equal(999UL);
    }

    [Fact]
    public async Task Run_ATypedIdTheAdapterDoesNotHoldEither_IsRefusedAndChangesNothing()
    {
        var (flow, plugin, sink) = BuildFlow();
        await SeedNodeAsync(plugin, 111UL);
        var asked = InjectDecommissionAnswer(plugin, success: false, errorCode: "unknown_node");

        var result = await flow.SubmitAsync(StepRun, Empty(), BuildContext(FormAnswers(typed: "999")), CancellationToken.None);

        result.Should().BeOfType<ConfigFlowResult.Error>().Which.Message
            .Should().Contain("999").And.Contain("does not hold");
        asked.Should().Equal(999UL);
        sink.Removed.Should().BeEmpty("no device source is retired for an id nobody holds");
        (await plugin.FabricStore.GetNodeAsync(111UL)).Should().NotBeNull();
    }

    [Fact]
    public async Task Run_ATypedIdTheAdapterCannotBeAsked_IsRefusedRatherThanCleared()
    {
        var (flow, plugin, _) = BuildFlow();

        var result = await flow.SubmitAsync(StepRun, Empty(), BuildContext(FormAnswers(typed: "999")), CancellationToken.None);

        result.Should().BeOfType<ConfigFlowResult.Error>().Which.Message.Should().Contain("Nothing was changed");
    }

    [Fact]
    public async Task Form_WithAnUnparseableNodeId_ReRendersTheForm_InsteadOfDestroyingTheFlow()
    {
        var (flow, _, _) = BuildFlow();

        var result = await flow.SubmitAsync(
            StepForm,
            new Dictionary<string, object?> { ["NodeId"] = "not-a-number" },
            BuildContext(),
            CancellationToken.None);

        result.Should().BeOfType<ConfigFlowResult.Retry>(
            "a mistyped node id is correctable where the operator stands");
    }

    [Fact]
    public async Task Form_WithACommissionedNodeId_AdvancesToTheRunStep()
    {
        var (flow, plugin, _) = BuildFlow();
        await SeedNodeAsync(plugin, 111UL);

        var result = await flow.SubmitAsync(
            StepForm,
            new Dictionary<string, object?> { ["NodeId"] = "111" },
            BuildContext(),
            CancellationToken.None);

        var next = result.Should().BeOfType<ConfigFlowResult.NextStep>().Subject;
        next.Step.Id.Should().Be(StepRun);
        next.Step.Mode.Should().Be(ConfigFlowStepMode.Polling);
    }

    [Fact]
    public async Task Run_DecommissionSucceeds_RemovesNode()
    {
        var (flow, plugin, _) = BuildFlow();
        await SeedNodeAsync(plugin, 111UL);
        InjectDecommissionConnection(plugin, success: true);

        var result = await flow.SubmitAsync(StepRun, Empty(), BuildContext(FormAnswer("111")), CancellationToken.None);

        var finish = result.Should().BeOfType<ConfigFlowResult.Finish>().Subject;
        finish.FinalConfig["RemovedNodeId"].Should().Be("111");
        finish.FinalConfig["RemovedOnDevice"].Should().Be(true);
        (await plugin.FabricStore.GetNodeAsync(111UL)).Should().BeNull("the node must be removed from the store");
    }

    [Fact]
    public async Task Run_DecommissionFails_IsRefusedAndChangesNothing()
    {
        var (flow, plugin, sink) = BuildFlow();
        await SeedNodeAsync(plugin, 111UL);
        InjectDecommissionConnection(plugin, success: false);

        var result = await flow.SubmitAsync(StepRun, Empty(), BuildContext(FormAnswer("111")), CancellationToken.None);

        var message = result.Should().BeOfType<ConfigFlowResult.Error>().Which.Message;
        message.Should().Contain("did not confirm that it removed node 111").And.Contain("E_UNREACHABLE").And.Contain("Run Remove device again").And.Contain("may still drop");
        message.Should().NotContain("could not be reached", "the adapter answered");
        (await plugin.FabricStore.GetNodeAsync(111UL)).Should().NotBeNull("the device stays listed until the adapter confirms");
        sink.Removed.Should().BeEmpty();
    }

    [Fact]
    public async Task Run_WhenTheAdapterCannotBeReached_NamesTheAdapter_RefusesAndChangesNothing()
    {
        var (flow, plugin, sink) = BuildFlow();
        await SeedNodeAsync(plugin, 111UL);

        var result = await flow.SubmitAsync(StepRun, Empty(), BuildContext(FormAnswer("111")), CancellationToken.None);

        var message = result.Should().BeOfType<ConfigFlowResult.Error>().Which.Message;
        message.Should().Contain("did not confirm that it removed node 111").And.Contain("adapter could not be reached")
            .And.Contain("Run Remove device again");
        (await plugin.FabricStore.GetNodeAsync(111UL)).Should().NotBeNull();
        sink.Removed.Should().BeEmpty();
    }

    [Fact]
    public async Task Run_WhenTheAdapterDroppedTheNodeButTheDeviceDidNotConfirm_RemovesLocallyWithoutBlamingTheAdapter()
    {
        var (flow, plugin, _) = BuildFlow();
        await SeedNodeAsync(plugin, 111UL);
        InjectDecommissionAnswer(plugin, success: false, errorCode: "remove_pending");

        var result = await flow.SubmitAsync(StepRun, Empty(), BuildContext(FormAnswer("111")), CancellationToken.None);

        var finish = result.Should().BeOfType<ConfigFlowResult.Finish>().Subject;
        finish.FinalConfig["AdapterReachable"].Should().Be(true);
        finish.FinalConfig["Message"].Should().BeOfType<string>().Which
            .Should().NotContain("could not reach the Matter adapter");
        (await plugin.FabricStore.GetNodeAsync(111UL)).Should().BeNull();
    }

    [Fact]
    public async Task Run_InvalidNodeId_ReturnsError()
    {
        var (flow, _, _) = BuildFlow();
        var result = await flow.SubmitAsync(StepRun, Empty(), BuildContext(FormAnswer("not-a-number")), CancellationToken.None);
        result.Should().BeOfType<ConfigFlowResult.Error>().Which.Message.Should().Contain("No commissioned device");
    }

    [Fact]
    public async Task RemoveNode_ClearsNodePushFreshness_AndLastResubscribeAt()
    {
        var (flow, plugin, _) = BuildFlow();
        const ulong nodeId = 0xDEADul;
        await SeedNodeAsync(plugin, nodeId);
        InjectDecommissionConnection(plugin, success: true);

        SetDict(plugin, "_nodePushFreshness", nodeId, DateTimeOffset.UtcNow.AddMinutes(-5));
        SetDict(plugin, "_lastResubscribeAt", nodeId, DateTimeOffset.UtcNow.AddMinutes(-3));

        await flow.SubmitAsync(StepRun, Empty(), BuildContext(FormAnswer(nodeId.ToString())), CancellationToken.None);

        GetDict(plugin, "_nodePushFreshness").ContainsKey(nodeId).Should().BeFalse(
            "removing a node must evict its entry from _nodePushFreshness to avoid stale freshness state");
        GetDict(plugin, "_lastResubscribeAt").ContainsKey(nodeId).Should().BeFalse(
            "removing a node must evict its entry from _lastResubscribeAt to avoid stale throttle state");
    }

    private static System.Collections.Concurrent.ConcurrentDictionary<ulong, DateTimeOffset>
        GetDict(MatterPlugin plugin, string fieldName)
    {
        var field = typeof(MatterPlugin).GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Instance)!;
        return (System.Collections.Concurrent.ConcurrentDictionary<ulong, DateTimeOffset>)field.GetValue(plugin)!;
    }

    private static void SetDict(MatterPlugin plugin, string fieldName, ulong key, DateTimeOffset value)
    {
        var dict = GetDict(plugin, fieldName);
        dict.AddOrUpdate(key, value, (_, _) => value);
    }

    private static Dictionary<string, object?> Empty() => new();

    private static Dictionary<string, object?> TypedId(string nodeId) => new() { ["UnlistedNodeId"] = nodeId };

    private static IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>> FormAnswers(
        string? selected = null, string? typed = null) =>
        new Dictionary<string, IReadOnlyDictionary<string, object?>>
        {
            [StepForm] = new Dictionary<string, object?> { ["NodeId"] = selected, ["UnlistedNodeId"] = typed },
        };

    private static List<ulong> InjectDecommissionAnswer(MatterPlugin plugin, bool success, string? errorCode = null)
    {
        var asked = new List<ulong>();
        MatterPluginTestSeam.InjectAutoResponder(plugin, command =>
        {
            if (command.CommandKind != MatterAdapterSessionFrames.CommandKinds.Decommission) return null;
            var nodeId = MatterAdapterSessionFrames.ReadPayload(command.PayloadJson, MatterProtocolJson.Default.MatterDecommissionRequest)!.NodeId;
            asked.Add(nodeId);
            return TestWire.Serialize(new MatterDecommissionResponse(
                command.CorrelationId, success, nodeId, ErrorCode: errorCode, Confirmed: success));
        });
        return asked;
    }

    private static IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>> FormAnswer(string nodeId) =>
        new Dictionary<string, IReadOnlyDictionary<string, object?>>
        {
            [StepForm] = new Dictionary<string, object?> { ["NodeId"] = nodeId },
        };

    private static async Task SeedNodeAsync(MatterPlugin plugin, ulong nodeId) =>
        await plugin.FabricStore.SaveNodeAsync(new StoredNode(
            Guid.NewGuid(), nodeId, 0x1234, 0x5678, 0x0100u, null, DateTimeOffset.UtcNow));

    private static (IInstanceActionFlow flow, MatterPlugin plugin, CapturingDeviceEventSink sink) BuildFlow()
    {
        var plugin = BuildPlugin(out var sink);
        var flow = plugin.InstanceActionFlows.Single(f => f.ActionId == "decommission");
        return (flow, plugin, sink);
    }

    private static MatterPlugin BuildPlugin() => BuildPlugin(out _);

    private static MatterPlugin BuildPlugin(out CapturingDeviceEventSink sink)
    {
        sink = new CapturingDeviceEventSink();
        var auditSink = Substitute.For<IPluginAuditSink>();
        auditSink.WriteAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Guid?>(), Arg.Any<Guid?>(),
            Arg.Any<object?>(), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);

        var host = Substitute.For<IPluginHostServices>();
        host.Logger.Returns(NullLogger.Instance);
        host.AuditSink.Returns(auditSink);
        host.DeviceEvents.Returns(sink);
        host.WithObjectStorage(new FakeObjectStorage());

        return new MatterPlugin(
            Guid.NewGuid(),
            new Dictionary<string, string>(),
            host);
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
            ActionId = "decommission",
            PriorStepAnswers = priorAnswers ?? new Dictionary<string, IReadOnlyDictionary<string, object?>>(),
            HostServices = host,
        };
    }

    private static void InjectDecommissionConnection(MatterPlugin plugin, bool success)
    {
        MatterPluginTestSeam.InjectAutoResponder(plugin, command =>
            command.CommandKind == MatterAdapterSessionFrames.CommandKinds.Decommission
                ? TestWire.Serialize(new MatterDecommissionResponse(
                    command.CorrelationId, success, NodeId: 0UL,
                    ErrorCode: success ? null : "E_UNREACHABLE",
                    ErrorMessage: success ? null : "node unreachable"))
                : null);
    }
}
