using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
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

public sealed class MatterManageAdminsFlowLockoutTests
{
    private const string LinkInstance = "test";
    private const uint OperationalCredentials = 0x003Eu;
    private const uint RemoveFabricCommand = 0x0Au;

    [Fact]
    public async Task RemoveRun_WhenCurrentFabricIndexUnknown_Refuses_AndPublishesNoRemoveFabric()
    {
        var (flow, conn) = BuildFlowWithConnection(currentFabricIndex: 0, fabrics: DefaultFabrics());

        var result = await flow.SubmitAsync(
            MatterManageAdminsActionFlow.StepRemoveRun,
            Empty(),
            BuildContext(NodeAndFabricAnswers(nodeId: "100", fabricIndex: "3")),
            CancellationToken.None);

        result.Should().BeOfType<ConfigFlowResult.Error>(
            "an unknown CurrentFabricIndex must fail-closed — no removal may proceed");
        result.As<ConfigFlowResult.Error>().Message.ToLowerInvariant()
            .Should().ContainAny("could not read", "currentfabricindex", "safety");

        RemoveFabricInvokes(conn).Should().BeEmpty(
            "no RemoveFabric command may be published when CurrentFabricIndex is unknown");
    }

    [Fact]
    public async Task RemoveRun_WhenTargetIsOwnFabric_Refuses_AndPublishesNoRemoveFabric()
    {
        var (flow, conn) = BuildFlowWithConnection(currentFabricIndex: 2, fabrics: DefaultFabrics());

        var result = await flow.SubmitAsync(
            MatterManageAdminsActionFlow.StepRemoveRun,
            Empty(),
            BuildContext(NodeAndFabricAnswers(nodeId: "100", fabricIndex: "2")),
            CancellationToken.None);

        result.Should().BeOfType<ConfigFlowResult.Error>(
            "removing the hub's own fabric must be refused");
        result.As<ConfigFlowResult.Error>().Message.ToLowerInvariant()
            .Should().ContainAny("own fabric", "forbidden", "lock this hub out", "lock");

        RemoveFabricInvokes(conn).Should().BeEmpty(
            "no RemoveFabric command may be published for the hub's own fabric");
    }

    [Fact]
    public async Task RemoveRun_WhenTargetIsForeignAndCurrentKnown_Allows_AndPublishesRemoveFabric()
    {
        var (flow, conn) = BuildFlowWithConnection(currentFabricIndex: 2, fabrics: DefaultFabrics());

        var result = await flow.SubmitAsync(
            MatterManageAdminsActionFlow.StepRemoveRun,
            Empty(),
            BuildContext(NodeAndFabricAnswers(nodeId: "100", fabricIndex: "3")),
            CancellationToken.None);

        result.Should().BeOfType<ConfigFlowResult.Finish>(
            "removing a foreign fabric with a known CurrentFabricIndex must succeed");

        var invokes = RemoveFabricInvokes(conn);
        invokes.Should().ContainSingle(
            "exactly one RemoveFabric command must be published for the foreign fabric");

        var request = TestWire.Deserialize<MatterClusterInvokeRequest>(invokes[0].Payload)!;
        request.ClusterId.Should().Be(OperationalCredentials);
        request.CommandId.Should().Be(RemoveFabricCommand);
        request.NodeId.Should().Be(100UL);
        request.CommandJson.Should().Contain("3", "the RemoveFabric payload must carry FabricIndex 3");
    }

    [Theory]
    [InlineData(11, true, "InvalidFabricIndex")]
    [InlineData(0, false, "still lists")]
    [InlineData(null, false, "still lists")]
    public async Task RemoveRun_WhenTheDeviceDidNotRemoveTheFabric_SaysSo_AndAuditsNoRemoval(
        int? nocStatus, bool removes, string expected)
    {
        var (flow, _) = BuildFlowWithConnection(
            currentFabricIndex: 2, fabrics: DefaultFabrics(), nocStatus: nocStatus, removes: removes);
        var context = BuildContext(NodeAndFabricAnswers(nodeId: "100", fabricIndex: "3"));

        var result = await flow.SubmitAsync(MatterManageAdminsActionFlow.StepRemoveRun, Empty(), context, CancellationToken.None);

        result.Should().BeOfType<ConfigFlowResult.Error>()
            .Which.Message.Should().Contain(expected).And.Contain("not confirmed removed");
        await context.HostServices.AuditSink.DidNotReceive().WriteAsync(
            "matter.manage-admins.remove-fabric.completed", Arg.Any<string>(), Arg.Any<Guid?>(), Arg.Any<Guid?>(),
            Arg.Any<object?>(), Arg.Any<CancellationToken>());
        await context.HostServices.AuditSink.Received(1).WriteAsync(
            "matter.manage-admins.remove-fabric.failed", Arg.Any<string>(), Arg.Any<Guid?>(), Arg.Any<Guid?>(),
            Arg.Any<object?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RemoveRun_WhenTheDeviceAnsweredOk_ButTheListCannotBeReadAgain_TakesTheDevicesWord()
    {
        var reads = 0;
        var (flow, _) = BuildFlowWithConnection(
            currentFabricIndex: 2, fabrics: DefaultFabrics(), readSucceeds: () => ++reads == 1);

        var result = await flow.SubmitAsync(
            MatterManageAdminsActionFlow.StepRemoveRun, Empty(),
            BuildContext(NodeAndFabricAnswers(nodeId: "100", fabricIndex: "3")), CancellationToken.None);

        result.Should().BeOfType<ConfigFlowResult.Finish>()
            .Which.FinalConfig["Message"].Should().Be("Fabric index 3 was removed. Remaining fabrics: (could not re-read fabric list).");
    }

    [Theory]
    [InlineData("7")]
    [InlineData("2")]
    public async Task RemoveForm_WithAnIndexTheDeviceCannotRemoveForThisHub_ReRendersTheFormWithTheChoices(string fabricIndex)
    {
        var (flow, conn) = BuildFlowWithConnection(currentFabricIndex: 2, fabrics: DefaultFabrics());

        var result = await flow.SubmitAsync(
            MatterManageAdminsActionFlow.StepRemoveForm,
            new Dictionary<string, object?> { [MatterManageAdminsActionFlow.FieldFabricIndex] = fabricIndex },
            BuildContext(NodeAndFabricAnswers(nodeId: "100", fabricIndex: fabricIndex)),
            CancellationToken.None);

        result.Should().BeOfType<ConfigFlowResult.Retry>().Which.Message.Should().EndWith("Enter one of: 3.");
        RemoveFabricInvokes(conn).Should().BeEmpty();
    }

    [Fact]
    public async Task RemoveForm_WithAListedForeignIndex_MovesOnToTheRemoval()
    {
        var (flow, _) = BuildFlowWithConnection(currentFabricIndex: 2, fabrics: DefaultFabrics());

        var result = await flow.SubmitAsync(
            MatterManageAdminsActionFlow.StepRemoveForm,
            new Dictionary<string, object?> { [MatterManageAdminsActionFlow.FieldFabricIndex] = "3" },
            BuildContext(NodeAndFabricAnswers(nodeId: "100", fabricIndex: "3")),
            CancellationToken.None);

        result.Should().BeOfType<ConfigFlowResult.NextStep>()
            .Which.Step.Id.Should().Be(MatterManageAdminsActionFlow.StepRemoveRun);
    }

    [Fact]
    public async Task List_WhenTheFabricReadFails_RefusesInsteadOfReportingOnlyThisHubsFabric()
    {
        var (flow, _) = BuildFlowWithConnection(currentFabricIndex: 2, fabrics: DefaultFabrics(), readSucceeds: () => false);

        var result = await flow.SubmitAsync(
            MatterManageAdminsActionFlow.StepList,
            Empty(),
            BuildContext(NodeAndFabricAnswers(nodeId: "100", fabricIndex: "3")),
            CancellationToken.None);

        result.Should().BeOfType<ConfigFlowResult.Retry>(
            "a fabric list the flow could not read says nothing about who administers the device");
        result.As<ConfigFlowResult.Retry>().Message.ToLowerInvariant()
            .Should().Contain("could not read").And.NotContain("only this hub");
    }

    [Fact]
    public async Task List_WhenTheFabricReadFails_KeepsTheFlowSoTheReadCanBeRetried()
    {
        var readSucceeds = false;
        var (flow, _) = BuildFlowWithConnection(
            currentFabricIndex: 2, fabrics: DefaultFabrics(), readSucceeds: () => readSucceeds);
        var context = BuildContext(NodeAndFabricAnswers(nodeId: "100", fabricIndex: "3"));

        var refused = await flow.SubmitAsync(
            MatterManageAdminsActionFlow.StepList, Empty(), context, CancellationToken.None);
        readSucceeds = true;
        var retried = await flow.SubmitAsync(
            MatterManageAdminsActionFlow.StepList, Empty(), context, CancellationToken.None);

        refused.Should().BeOfType<ConfigFlowResult.Retry>("a Retry re-renders the card the operator is standing on");
        retried.Should().BeOfType<ConfigFlowResult.NextStep>("the same step read again once the device answered")
            .Which.Step.Id.Should().Be(MatterManageAdminsActionFlow.StepRemoveForm);
    }

    [Fact]
    public async Task List_WhenCurrentFabricIndexIsUnknown_OffersNothingForRemoval()
    {
        var (flow, _) = BuildFlowWithConnection(currentFabricIndex: 0, fabrics: DefaultFabrics());

        var result = await flow.SubmitAsync(
            MatterManageAdminsActionFlow.StepList,
            Empty(),
            BuildContext(NodeAndFabricAnswers(nodeId: "100", fabricIndex: "3")),
            CancellationToken.None);

        result.Should().BeOfType<ConfigFlowResult.Retry>(
            "no fabric may be offered for removal while this hub's own fabric cannot be told apart from a foreign one");
        result.As<ConfigFlowResult.Retry>().Message.ToLowerInvariant()
            .Should().ContainAny("currentfabricindex", "own fabric");
    }

    [Fact]
    public async Task NodeForm_WhenCurrentFabricIndexIsUnknown_DoesNotClaimThisHubsFabricIsMarked()
    {
        var (flow, _) = BuildFlowWithConnection(currentFabricIndex: 0, fabrics: DefaultFabrics());

        var result = await flow.SubmitAsync(
            MatterManageAdminsActionFlow.StepNodeForm,
            new Dictionary<string, object?> { [MatterManageAdminsActionFlow.FieldNodeId] = "100" },
            BuildContext(new Dictionary<string, IReadOnlyDictionary<string, object?>>()),
            CancellationToken.None);

        var rendered = result.Should().BeOfType<ConfigFlowResult.NextStep>().Subject.Step.Description!.ToLowerInvariant();
        rendered.Should().NotContain("marked above",
            "nothing is marked when the hub's own fabric index could not be read");
        rendered.Should().Contain("could not");
    }

    [Fact]
    public async Task NodeForm_WithAnUnparseableNodeId_ReRendersTheForm_InsteadOfDestroyingTheFlow()
    {
        var (flow, _) = BuildFlowWithConnection(currentFabricIndex: 2, fabrics: DefaultFabrics());

        var result = await flow.SubmitAsync(
            MatterManageAdminsActionFlow.StepNodeForm,
            new Dictionary<string, object?> { [MatterManageAdminsActionFlow.FieldNodeId] = "not-a-number" },
            BuildContext(new Dictionary<string, IReadOnlyDictionary<string, object?>>()),
            CancellationToken.None);

        result.Should().BeOfType<ConfigFlowResult.Retry>("a mistyped node id is correctable where the operator stands");
    }

    [Fact]
    public async Task RemoveForm_WithAnUnparseableFabricIndex_ReRendersTheForm_InsteadOfDestroyingTheFlow()
    {
        var (flow, conn) = BuildFlowWithConnection(currentFabricIndex: 2, fabrics: DefaultFabrics());

        var result = await flow.SubmitAsync(
            MatterManageAdminsActionFlow.StepRemoveForm,
            new Dictionary<string, object?> { [MatterManageAdminsActionFlow.FieldFabricIndex] = "three" },
            BuildContext(NodeAndFabricAnswers(nodeId: "100", fabricIndex: "three")),
            CancellationToken.None);

        result.Should().BeOfType<ConfigFlowResult.Retry>("a mistyped fabric index is correctable where the operator stands");
        RemoveFabricInvokes(conn).Should().BeEmpty();
    }

    private static Dictionary<string, object?> Empty() => new();

    private static IReadOnlyList<MatterFabricEntry> DefaultFabrics() => new List<MatterFabricEntry>
    {
        new(FabricIndex: 2, VendorId: 0x1349, FabricId: 111, NodeId: 112233, Label: "Reeve"),
        new(FabricIndex: 3, VendorId: 0x6006, FabricId: 222, NodeId: 999999, Label: "Google"),
    };

    private static IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>> NodeAndFabricAnswers(
        string nodeId, string fabricIndex) =>
        new Dictionary<string, IReadOnlyDictionary<string, object?>>
        {
            [MatterManageAdminsActionFlow.StepNodeForm] =
                new Dictionary<string, object?> { [MatterManageAdminsActionFlow.FieldNodeId] = nodeId },
            [MatterManageAdminsActionFlow.StepRemoveForm] =
                new Dictionary<string, object?> { [MatterManageAdminsActionFlow.FieldFabricIndex] = fabricIndex },
        };

    private static List<AdapterLinkMessage> RemoveFabricInvokes(FabricReadInvokeConnection conn) =>
        conn.Published.Where(m => m.Address.EndsWith("/commands/cluster/invoke", StringComparison.Ordinal)).ToList();

    private static (IInstanceActionFlow flow, FabricReadInvokeConnection conn) BuildFlowWithConnection(
        uint currentFabricIndex, IReadOnlyList<MatterFabricEntry> fabrics, Func<bool>? readSucceeds = null,
        int? nocStatus = 0, bool removes = true)
    {
        var plugin = BuildPlugin();
        plugin.FabricStore.SaveNodeAsync(new StoredNode(
            Guid.NewGuid(), 100UL, 0x1234, 0x5678, 0x0100u, null, DateTimeOffset.UtcNow)).GetAwaiter().GetResult();
        var conn = new FabricReadInvokeConnection(currentFabricIndex, fabrics, nocStatus, removes);
        MatterPluginTestSeam.InjectAutoResponder(plugin, command =>
        {
            conn.Record(command);
            switch (command.CommandKind)
            {
                case var k when k == MatterAdapterSessionFrames.CommandKinds.ClusterRead:
                    var rr = MatterAdapterSessionFrames.ReadPayload(command.PayloadJson, MatterProtocolJson.Default.MatterClusterReadRequest)!;
                    var answered = readSucceeds?.Invoke() ?? true;
                    return TestWire.Serialize(new MatterClusterReadResponse(rr.CorrelationId, answered, rr.NodeId, rr.EndpointId, rr.ClusterId, AttributeValuesJson: answered ? conn.OpCredsJson : null));
                case var k when k == MatterAdapterSessionFrames.CommandKinds.ClusterInvoke:
                    var ir = MatterAdapterSessionFrames.ReadPayload(command.PayloadJson, MatterProtocolJson.Default.MatterClusterInvokeRequest)!;
                    return TestWire.Serialize(new MatterClusterInvokeResponse(ir.CorrelationId, Success: true, ir.NodeId, ir.EndpointId, ir.ClusterId, ir.CommandId, ResponseJson: conn.RemoveFabric(ir.CommandJson)));
                default:
                    return null;
            }
        });
        var flow = plugin.InstanceActionFlows.Single(f => f.ActionId == "manage-admins");
        return (flow, conn);
    }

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

    private static InstanceActionContext BuildContext(
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>> priorAnswers)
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
            ActionId = "manage-admins",
            PriorStepAnswers = priorAnswers,
            HostServices = host,
        };
    }

    private sealed class FabricReadInvokeConnection
    {
        private readonly uint _currentFabricIndex;
        private readonly int? _nocStatus;
        private readonly bool _removes;
        private List<MatterFabricEntry> _fabrics;

        public string OpCredsJson => BuildOpCredsJson(_currentFabricIndex, _fabrics);
        public List<AdapterLinkMessage> Published { get; } = new();

        public FabricReadInvokeConnection(
            uint currentFabricIndex, IReadOnlyList<MatterFabricEntry> fabrics, int? nocStatus, bool removes)
        {
            _currentFabricIndex = currentFabricIndex;
            _fabrics = fabrics.ToList();
            _nocStatus = nocStatus;
            _removes = removes;
        }

        public string? RemoveFabric(string commandJson)
        {
            using var payload = System.Text.Json.JsonDocument.Parse(commandJson);
            var index = payload.RootElement.GetProperty("0").GetUInt32();
            if (_removes && _nocStatus is null or 0) _fabrics = _fabrics.Where(f => f.FabricIndex != index).ToList();
            return _nocStatus is null ? null : $$"""{"0":{{_nocStatus}},"1":{{index}}}""";
        }

        public void Record(AdapterCommand command)
        {
            var sub = ConnectionBackedCommandSender.SubPath(command.CommandKind);
            Published.Add(new AdapterLinkMessage($"{AdapterLinkAddresses.Root}/matter/{LinkInstance}/commands/{sub}", command.PayloadJson ?? string.Empty));
        }

        private static string BuildOpCredsJson(uint currentFabricIndex, IReadOnlyList<MatterFabricEntry> fabrics)
        {
            var fabricStructs = string.Join(",", fabrics.Select(f =>
                $$"""{"2":{{f.VendorId}},"3":{{f.FabricId}},"4":{{f.NodeId}},"5":"{{f.Label}}","254":{{f.FabricIndex}}}"""));
            var current = currentFabricIndex == 0 ? string.Empty : $$""","5":{{currentFabricIndex}}""";
            return $$"""{"1":[{{fabricStructs}}]{{current}}}""";
        }
    }
}
