using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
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

public sealed class MatterNodePickerTests
{
    public static TheoryData<string, string> Pickers => new()
    {
        { "identify", "identify-intro" },
        { "decommission", "decommission-intro" },
        { "manage-admins", "manage-admins-intro" },
    };

    [Theory]
    [MemberData(nameof(Pickers))]
    public async Task PickerDescription_DoesNotGrowWithTheFabric(string actionId, string introStepId)
    {
        var small = await IntroDescriptionAsync(actionId, introStepId, nodeCount: 2);
        var large = await IntroDescriptionAsync(actionId, introStepId, nodeCount: 12);

        large.Should().Be(small,
            "the operator reads the same instruction whether the fabric holds two devices or twelve");
    }

    [Theory]
    [MemberData(nameof(Pickers))]
    public async Task PickerDescription_DoesNotReciteTheNodeIds(string actionId, string introStepId)
    {
        var plugin = BuildPlugin();
        await SeedNodeAsync(plugin, 4242424242424242UL, label: "Hall Lamp");
        var flow = plugin.InstanceActionFlows.Single(f => f.ActionId == actionId);

        var result = await flow.SubmitAsync(introStepId, Empty(), BuildContext(), CancellationToken.None);
        var step = result.Should().BeOfType<ConfigFlowResult.NextStep>().Subject.Step;

        var rendered = (step.Description ?? string.Empty) + " " +
            string.Join(" ", step.Fields?.Select(f => f.Description ?? string.Empty) ?? Array.Empty<string>());
        rendered.Should().NotContain("4242424242424242",
            "the fabric belongs in the status view's table, which has a column for it");
    }

    [Fact]
    public async Task Identify_AcceptsTheDeviceNameInPlaceOfTheNodeId()
    {
        var plugin = BuildPlugin();
        await SeedNodeAsync(plugin, 9999UL, label: "Hall Lamp");
        var invokes = CaptureInvokes(plugin);
        var flow = plugin.InstanceActionFlows.Single(f => f.ActionId == "identify");

        await flow.SubmitAsync(
            "identify-run", Empty(), BuildContext(Answer("identify-form", "hall lamp")), CancellationToken.None);

        invokes.Should().ContainSingle().Which.Should().Be(9999UL,
            "a name must resolve to that device, case-insensitively");
    }

    [Fact]
    public async Task Decommission_AcceptsTheDeviceNameInPlaceOfTheNodeId()
    {
        var plugin = BuildPlugin();
        await SeedNodeAsync(plugin, 9999UL, label: "Hall Lamp");
        MatterPluginTestSeam.InjectAutoResponder(plugin, command =>
            command.CommandKind == MatterAdapterSessionFrames.CommandKinds.Decommission
                ? TestWire.Serialize(new MatterDecommissionResponse(
                    command.CorrelationId, Success: true, NodeId: 9999UL, Confirmed: true))
                : null);
        var flow = plugin.InstanceActionFlows.Single(f => f.ActionId == "decommission");

        await flow.SubmitAsync(
            "decommission-run", Empty(), BuildContext(Answer("decommission-form", "Hall Lamp")), CancellationToken.None);

        (await plugin.FabricStore.GetNodeAsync(9999UL)).Should().BeNull(
            "a name must resolve to that device and remove it");
    }

    [Fact]
    public async Task Decommission_FormGate_AcceptsTheDeviceName()
    {
        var plugin = BuildPlugin();
        await SeedNodeAsync(plugin, 9999UL, label: "Hall Lamp");
        var flow = plugin.InstanceActionFlows.Single(f => f.ActionId == "decommission");

        var result = await flow.SubmitAsync(
            "decommission-form",
            new Dictionary<string, object?> { ["NodeId"] = "Hall Lamp" },
            BuildContext(),
            CancellationToken.None);

        result.Should().BeOfType<ConfigFlowResult.NextStep>(
            "a name the picker offers must not be refused by the gate behind it");
    }

    [Fact]
    public async Task ManageAdmins_AcceptsTheDeviceNameInPlaceOfTheNodeId()
    {
        var plugin = BuildPlugin();
        await SeedNodeAsync(plugin, 9999UL, label: "Hall Lamp");
        var reads = CaptureFabricReads(plugin);
        var flow = plugin.InstanceActionFlows.Single(f => f.ActionId == "manage-admins");

        await flow.SubmitAsync(
            "manage-admins-node-form",
            new Dictionary<string, object?> { ["NodeId"] = "hall lamp" },
            BuildContext(),
            CancellationToken.None);

        reads.Should().NotBeEmpty("a name must resolve and the fabric read must reach that device")
            .And.OnlyContain(nodeId => nodeId == 9999UL);
    }

    [Fact]
    public async Task AnUnknownName_IsRefused_WithoutReachingTheFabric()
    {
        var plugin = BuildPlugin();
        await SeedNodeAsync(plugin, 9999UL, label: "Hall Lamp");
        var invokes = CaptureInvokes(plugin);
        var flow = plugin.InstanceActionFlows.Single(f => f.ActionId == "identify");

        var result = await flow.SubmitAsync(
            "identify-run", Empty(), BuildContext(Answer("identify-form", "Kitchen Lamp")), CancellationToken.None);

        result.Should().BeOfType<ConfigFlowResult.Error>();
        invokes.Should().BeEmpty("an unresolved name must never reach the fabric");
    }

    [Fact]
    public void ThePicker_ListsEveryCommissionedNodeByNameAndId_AndSubmitsTheNodeId()
    {
        var named = StoredNodeOf(111UL, "Hall Lamp");
        var unnamed = StoredNodeOf(222UL, null);

        var field = MatterNodePicker.Field("NodeId", "Device", new[] { named, unnamed });

        field.Type.Should().Be(PluginConfigFieldType.Select);
        field.Options.Should().Equal(new PluginConfigFieldOption("111", "Hall Lamp (111)"), new PluginConfigFieldOption("222", "222"));
        field.DefaultValue.Should().BeNull("two devices leave the operator to say which one");
        MatterNodePicker.Field("NodeId", "Device", new[] { named }).DefaultValue.Should().Be("111",
            "a lone device is the only choice");
    }

    [Theory]
    [MemberData(nameof(PickerIntros))]
    public async Task EveryFlowThatAsksWhichDevice_OffersTheSelect(string actionId, string introStepId)
    {
        var plugin = BuildPlugin();
        await SeedNodeAsync(plugin, 111UL, label: "Hall Lamp");
        await SeedNodeAsync(plugin, 222UL, label: "Kitchen");
        var flow = plugin.InstanceActionFlows.Single(f => f.ActionId == actionId);

        var result = await flow.SubmitAsync(introStepId, Empty(), BuildContext(), CancellationToken.None);

        var field = result.Should().BeOfType<ConfigFlowResult.NextStep>().Subject.Step.Fields!.First();
        field.Type.Should().Be(PluginConfigFieldType.Select);
        field.Options!.Select(o => o.Value).Should().BeEquivalentTo("111", "222");
    }

    public static TheoryData<string, string> PickerIntros => new()
    {
        { "identify", "identify-intro" },
        { "decommission", "decommission-intro" },
        { "manage-admins", "manage-admins-intro" },
        { "share-device", "share-device-intro" },
    };

    [Fact]
    public async Task ResolveAsync_AcceptsACommissionedId_AndRejectsOneThatIsNotListed()
    {
        var plugin = BuildPlugin();
        await SeedNodeAsync(plugin, 111UL, label: "Hall Lamp");

        var known = await MatterNodePicker.ResolveAsync(plugin.FabricStore, "111", CancellationToken.None);
        var stale = await MatterNodePicker.ResolveAsync(plugin.FabricStore, "999", CancellationToken.None);

        known.Should().Be((111UL, (string?)null));
        stale.Error.Should().Contain("No commissioned device matches");
    }

    private static StoredNode StoredNodeOf(ulong nodeId, string? label) =>
        new(Guid.NewGuid(), nodeId, 0x1234, 0x5678, 0x0100u, null, DateTimeOffset.UtcNow,
            Label: label);

    private static async Task<string> IntroDescriptionAsync(string actionId, string introStepId, int nodeCount)
    {
        var plugin = BuildPlugin();
        for (var i = 0; i < nodeCount; i++)
        {
            await SeedNodeAsync(plugin, 1000UL + (ulong)i, label: $"Device {i}");
        }

        var flow = plugin.InstanceActionFlows.Single(f => f.ActionId == actionId);
        var result = await flow.SubmitAsync(introStepId, Empty(), BuildContext(), CancellationToken.None);
        var step = result.Should().BeOfType<ConfigFlowResult.NextStep>().Subject.Step;

        return (step.Description ?? string.Empty) + "" +
            string.Join("", step.Fields?.Select(f => f.Description ?? string.Empty) ?? Array.Empty<string>());
    }

    private static List<ulong> CaptureInvokes(MatterPlugin plugin)
    {
        var seen = new List<ulong>();
        MatterPluginTestSeam.InjectAutoResponder(plugin, command =>
        {
            if (command.CommandKind != MatterAdapterSessionFrames.CommandKinds.ClusterInvoke)
                return null;
            var ir = MatterAdapterSessionFrames.ReadPayload(command.PayloadJson, MatterProtocolJson.Default.MatterClusterInvokeRequest)!;
            seen.Add(ir.NodeId);
            return TestWire.Serialize(new MatterClusterInvokeResponse(
                ir.CorrelationId, Success: true, ir.NodeId, ir.EndpointId, ir.ClusterId, ir.CommandId));
        });
        return seen;
    }

    private static List<ulong> CaptureFabricReads(MatterPlugin plugin)
    {
        var seen = new List<ulong>();
        MatterPluginTestSeam.InjectAutoResponder(plugin, command =>
        {
            if (command.CommandKind != MatterAdapterSessionFrames.CommandKinds.ClusterRead)
                return null;
            var rr = MatterAdapterSessionFrames.ReadPayload(command.PayloadJson, MatterProtocolJson.Default.MatterClusterReadRequest)!;
            seen.Add(rr.NodeId);
            return TestWire.Serialize(new MatterClusterReadResponse(
                rr.CorrelationId, Success: true, rr.NodeId, rr.EndpointId, rr.ClusterId,
                AttributeValuesJson: """{"1":[{"2":4681,"3":111,"4":112233,"5":"Reeve","254":2}],"5":2}"""));
        });
        return seen;
    }

    private static Dictionary<string, object?> Empty() => new();

    private static IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>> Answer(
        string stepId, string nodeId) =>
        new Dictionary<string, IReadOnlyDictionary<string, object?>>
        {
            [stepId] = new Dictionary<string, object?> { ["NodeId"] = nodeId },
        };

    private static async Task SeedNodeAsync(MatterPlugin plugin, ulong nodeId, string? label = null) =>
        await plugin.FabricStore.SaveNodeAsync(new StoredNode(
            Guid.NewGuid(), nodeId, 0x1234, 0x5678, 0x0100u, null, DateTimeOffset.UtcNow,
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
            ActionId = "node-picker-test",
            PriorStepAnswers = priorAnswers ?? new Dictionary<string, IReadOnlyDictionary<string, object?>>(),
            HostServices = host,
        };
    }
}
