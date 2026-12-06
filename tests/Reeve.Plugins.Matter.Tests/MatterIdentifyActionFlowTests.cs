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

public sealed class MatterIdentifyActionFlowTests
{
    private const string StepIntro = "identify-intro";
    private const string StepForm = "identify-form";
    private const string StepRun = "identify-run";
    private const string FieldNodeId = "NodeId";

    private const uint ClusterIdentify = 0x0003;
    private const uint CommandIdentify = 0x00;
    private const string ExpectedPayload = "{\"0\":15}";

    [Fact]
    public void Plugin_ExposesIdentifyActionFlow()
    {
        var plugin = BuildPlugin();
        var flow = plugin.InstanceActionFlows.Should()
            .Contain(f => f.ActionId == "identify")
            .Which;
        flow.Label.Should().NotBeNullOrWhiteSpace();
        flow.Label.ToLowerInvariant().Should().Contain("identify");
    }

    [Fact]
    public void IdentifyFlow_StartStep_IsInfoMessage()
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
        await SeedNodeAsync(plugin, 42UL);

        var result = await flow.SubmitAsync(StepIntro, Empty(), BuildContext(), CancellationToken.None);

        var next = result.Should().BeOfType<ConfigFlowResult.NextStep>().Subject;
        next.Step.Id.Should().Be(StepForm);
        next.Step.Mode.Should().Be(ConfigFlowStepMode.Form);
        next.Step.Fields!.Should().Contain(f => f.Name == FieldNodeId)
            .Which.Required.Should().BeTrue();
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
    public async Task Run_InvokesIdentifyCluster_WithCluster0x0003_Command0x00()
    {
        var (flow, plugin) = BuildFlowWithPlugin();
        await SeedNodeAsync(plugin, 100UL);
        var (adapter, _) = InjectInvokeCapturingConnection(plugin, success: true);

        await flow.SubmitAsync(StepRun, Empty(), BuildContext(FormAnswer("100")), CancellationToken.None);

        var invoke = adapter.InvokeRequests.Should().ContainSingle("one Identify invoke must be sent").Subject;
        invoke.ClusterId.Should().Be(ClusterIdentify, "must target the Identify cluster (0x0003)");
        invoke.CommandId.Should().Be(CommandIdentify, "must use the Identify command (0x00)");
    }

    [Fact]
    public async Task Run_InvokesIdentifyCommand_WithCorrectNodeId()
    {
        var (flow, plugin) = BuildFlowWithPlugin();
        await SeedNodeAsync(plugin, 9999UL);
        var (adapter, _) = InjectInvokeCapturingConnection(plugin, success: true);

        await flow.SubmitAsync(StepRun, Empty(), BuildContext(FormAnswer("9999")), CancellationToken.None);

        adapter.InvokeRequests.Should().ContainSingle()
            .Which.NodeId.Should().Be(9999UL, "the invoke must target the operator-selected node");
    }

    [Fact]
    public async Task Run_InvokesIdentifyCommand_WithIdentifyTimePayload()
    {
        var (flow, plugin) = BuildFlowWithPlugin();
        await SeedNodeAsync(plugin, 100UL);
        var (adapter, _) = InjectInvokeCapturingConnection(plugin, success: true);

        await flow.SubmitAsync(StepRun, Empty(), BuildContext(FormAnswer("100")), CancellationToken.None);

        adapter.InvokeRequests.Should().ContainSingle()
            .Which.CommandJson.Should().Be(ExpectedPayload,
                "IdentifyTime must be 15 seconds, normalized as {{\"0\":15}}");
    }

    [Fact]
    public async Task Run_InvokesIdentifyCommand_OnDefaultApplicationEndpoint()
    {
        var (flow, plugin) = BuildFlowWithPlugin();
        await SeedNodeAsync(plugin, 100UL);
        var (adapter, _) = InjectInvokeCapturingConnection(plugin, success: true);

        await flow.SubmitAsync(StepRun, Empty(), BuildContext(FormAnswer("100")), CancellationToken.None);

        adapter.InvokeRequests.Should().ContainSingle()
            .Which.EndpointId.Should().Be(MatterPlugin.DefaultApplicationEndpointId,
                "Identify must use the default application endpoint (1)");
    }

    [Fact]
    public async Task Run_OnSuccess_ReturnsFinish_WithSuccessTrue()
    {
        var (flow, plugin) = BuildFlowWithPlugin();
        await SeedNodeAsync(plugin, 100UL);
        InjectInvokeCapturingConnection(plugin, success: true);

        var result = await flow.SubmitAsync(StepRun, Empty(), BuildContext(FormAnswer("100")), CancellationToken.None);

        result.Should().BeOfType<ConfigFlowResult.Finish>()
            .Which.FinalConfig["Success"].Should().Be(true);
    }

    [Fact]
    public async Task Run_OnSuccess_DescriptionMentionsBlink()
    {
        var (flow, plugin) = BuildFlowWithPlugin();
        await SeedNodeAsync(plugin, 100UL);
        InjectInvokeCapturingConnection(plugin, success: true);

        var result = await flow.SubmitAsync(StepRun, Empty(), BuildContext(FormAnswer("100")), CancellationToken.None);

        var finish = result.Should().BeOfType<ConfigFlowResult.Finish>().Subject;
        var description = finish.FinalConfig["Description"]?.ToString();
        description.Should().NotBeNullOrWhiteSpace();
        description.Should().Contain("15", "the description should mention the identify duration");
    }

    [Fact]
    public async Task Run_WhenAdapterNotConnected_ReturnsError()
    {
        var (flow, plugin) = BuildFlowWithPlugin();
        await SeedNodeAsync(plugin, 100UL);
        var result = await flow.SubmitAsync(StepRun, Empty(), BuildContext(FormAnswer("100")), CancellationToken.None);
        result.Should().BeOfType<ConfigFlowResult.Error>()
            .Which.Message.ToLowerInvariant().Should().ContainAny("adapter", "connect", "reach");
    }

    [Fact]
    public async Task Run_WhenInvokeFails_ReturnsError()
    {
        var (flow, plugin) = BuildFlowWithPlugin();
        await SeedNodeAsync(plugin, 100UL);
        InjectInvokeCapturingConnection(plugin, success: false);

        var result = await flow.SubmitAsync(StepRun, Empty(), BuildContext(FormAnswer("100")), CancellationToken.None);

        result.Should().BeOfType<ConfigFlowResult.Error>()
            .Which.Message.ToLowerInvariant().Should().ContainAny("identify", "rejected", "failed");
    }

    [Fact]
    public async Task Run_MissingNodeId_ReturnsError()
    {
        var flow = BuildFlow();
        var result = await flow.SubmitAsync(StepRun, Empty(), BuildContext(), CancellationToken.None);
        result.Should().BeOfType<ConfigFlowResult.Error>()
            .Which.Message.ToLowerInvariant().Should().Contain("device is required");
    }

    [Fact]
    public async Task Run_InvalidNodeId_ReturnsError()
    {
        var flow = BuildFlow();
        var result = await flow.SubmitAsync(StepRun, Empty(), BuildContext(FormAnswer("bad")), CancellationToken.None);
        result.Should().BeOfType<ConfigFlowResult.Error>()
            .Which.Message.ToLowerInvariant().Should().Contain("no commissioned device");
    }

    [Fact]
    public async Task Run_OnTimeout_ReturnsError()
    {
        var (flow, plugin) = BuildFlowWithPlugin();
        await SeedNodeAsync(plugin, 100UL);
        InjectInvokeCapturingConnection(plugin, success: false, respondToInvoke: false);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        var result = await flow.SubmitAsync(StepRun, Empty(), BuildContext(FormAnswer("100")), cts.Token);

        result.Should().BeOfType<ConfigFlowResult.Error>()
            .Which.Message.ToLowerInvariant().Should()
            .ContainAny("timeout", "cancelled", "cancel", "timed out", "offline", "did not respond");
    }

    [Fact]
    public async Task UnknownStepId_ReturnsError()
    {
        var flow = BuildFlow();
        var result = await flow.SubmitAsync("unknown-step", Empty(), BuildContext(), CancellationToken.None);
        result.Should().BeOfType<ConfigFlowResult.Error>();
    }

    private static Dictionary<string, object?> Empty() => new();

    private static IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>> FormAnswer(string nodeId) =>
        new Dictionary<string, IReadOnlyDictionary<string, object?>>
        {
            [StepForm] = new Dictionary<string, object?> { [FieldNodeId] = nodeId },
        };

    private static async Task SeedNodeAsync(MatterPlugin plugin, ulong nodeId) =>
        await plugin.FabricStore.SaveNodeAsync(new StoredNode(
            Guid.NewGuid(), nodeId, 0x1234, 0x5678, 0x0100u, null, DateTimeOffset.UtcNow));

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
        BuildPlugin().InstanceActionFlows.Single(f => f.ActionId == "identify");

    private static (IInstanceActionFlow flow, MatterPlugin plugin) BuildFlowWithPlugin()
    {
        var plugin = BuildPlugin();
        return (plugin.InstanceActionFlows.Single(f => f.ActionId == "identify"), plugin);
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
            ActionId = "identify",
            PriorStepAnswers = priorAnswers ?? new Dictionary<string, IReadOnlyDictionary<string, object?>>(),
            HostServices = host,
        };
    }

    private static (FakeMatterAdapter adapter, FakeAdapterConnection conn) InjectInvokeCapturingConnection(
        MatterPlugin plugin, bool success, bool respondToInvoke = true)
    {
        var adapter = new FakeMatterAdapter
        {
            RespondToInvoke = respondToInvoke,
            InvokeSuccess = success,
        };

        Task Dispatch(string address, AdapterLinkMessage msg) =>
            MatterPluginTestSeam.DispatchAsync(plugin, address, msg.Payload);

        var conn = new FakeAdapterConnection(adapter, Dispatch);
        MatterPluginTestSeam.InjectConnection(plugin, conn);
        return (adapter, conn);
    }

    private sealed class FakeAdapterConnection(
        FakeMatterAdapter adapter,
        Func<string, AdapterLinkMessage, Task> dispatch)
        : IAdapterLink
    {
        public bool IsConnected => true;

        public Task PublishAsync(AdapterLinkMessage message, CancellationToken cancellationToken)
        {
            return adapter.HandleOutgoing(message, dispatch);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
