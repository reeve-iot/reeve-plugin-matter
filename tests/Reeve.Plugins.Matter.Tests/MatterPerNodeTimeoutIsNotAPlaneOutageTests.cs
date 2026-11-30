using System.Text.Json;

using AwesomeAssertions;
using Reeve.Adapters.Protocol;
using Reeve.PluginAbstractions;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterPerNodeTimeoutIsNotAPlaneOutageTests
{
    private const ulong LiveNode = 771UL;
    private const ulong DeadNode = 1311768467294899323UL;

    private static void ConfigureOnOffLight(FakeMatterAdapter adapter)
    {
        adapter.SetCluster(MatterClusterMapper.ClusterDescriptor, """{"0":[{"0":256,"1":2}],"1":[6,29]}""");
        adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");
    }

    [Fact]
    public async Task ATimedOutNode_WhileTheAdapterAnswersAnother_DoesNotArmTheReconnectEdge()
    {
        var harness = MatterStateHarness.Create();
        ConfigureOnOffLight(harness.Adapter);
        var sender = new PerNodeTimeoutCommandSender(harness.Adapter);
        sender.DeadNodes.Add(DeadNode);
        MatterPluginTestSeam.InjectCommandSender(harness.Plugin, sender);

        var live = await harness.Plugin.ReadClusterAsync(
            LiveNode, 1, MatterClusterMapper.ClusterOnOff, CancellationToken.None);
        live.Should().NotBeNull("the adapter answered for a reachable node");
        MatterPluginTestSeam.CommandPlaneDown(harness.Plugin).Should().BeFalse();

        var dead = await harness.Plugin.ReadClusterAsync(
            DeadNode, 1, MatterClusterMapper.ClusterOnOff, CancellationToken.None);
        dead.Should().BeNull("a node the adapter cannot reach answers nothing");

        MatterPluginTestSeam.CommandPlaneDown(harness.Plugin).Should().BeFalse(
            "one unreachable NODE is not the command PLANE going down — the adapter answered for another node on the "
            + "same socket. Arming here would trigger a full discovery re-emit every poll interval, each pass "
            + "re-probing the very node that armed it.");
    }

    [Fact]
    public async Task ATimedOutNode_WhenNothingElseCameBack_StillArmsTheReconnectEdge()
    {
        var harness = MatterStateHarness.Create();
        ConfigureOnOffLight(harness.Adapter);
        var sender = new PerNodeTimeoutCommandSender(harness.Adapter) { AllNodesDead = true };
        MatterPluginTestSeam.InjectCommandSender(harness.Plugin, sender);

        var result = await harness.Plugin.ReadClusterAsync(
            LiveNode, 1, MatterClusterMapper.ClusterOnOff, CancellationToken.None);
        result.Should().BeNull();

        MatterPluginTestSeam.CommandPlaneDown(harness.Plugin).Should().BeTrue(
            "nothing came back from the adapter while the op was outstanding — that IS the plane, and the next "
            + "Completed op must be recognised as a mid-life reconnect");
    }

    private sealed class PerNodeTimeoutCommandSender : IWorkloadCommandSender
    {
        private readonly FakeMatterAdapter _adapter;

        public PerNodeTimeoutCommandSender(FakeMatterAdapter adapter) => _adapter = adapter;

        public HashSet<ulong> DeadNodes { get; } = [];

        public bool AllNodesDead { get; init; }

        public ValueTask<WorkloadCommandDispatch> SendAdapterCommandAsync(
            string workloadId, AdapterCommand command, CancellationToken ct)
        {
            _adapter.Handle(command);
            return ValueTask.FromResult(new WorkloadCommandDispatch(WorkloadCommandDispatchOutcome.Delivered, 1, 1, 0));
        }

        public Task<WorkloadCommandAwaitResult> SendAdapterCommandAndAwaitAsync(
            string workloadId, AdapterCommand command, TimeSpan timeout, CancellationToken ct)
        {
            if (AllNodesDead || IsDead(command.PayloadJson))
            {
                return Task.FromResult(new WorkloadCommandAwaitResult(WorkloadCommandAwaitOutcome.Timeout, null!));
            }

            var responseJson = _adapter.Handle(command);
            if (responseJson is null)
            {
                return Task.FromResult(new WorkloadCommandAwaitResult(WorkloadCommandAwaitOutcome.Timeout, null!));
            }

            var response = new AdapterCommandResponse(command.CorrelationId, true, PayloadJson: responseJson);
            return Task.FromResult(new WorkloadCommandAwaitResult(WorkloadCommandAwaitOutcome.Completed, response));
        }

        private bool IsDead(string? payloadJson)
        {
            if (string.IsNullOrEmpty(payloadJson))
            {
                return false;
            }

            using var document = JsonDocument.Parse(payloadJson);
            return document.RootElement.TryGetProperty("nodeId", out var nodeId)
                && nodeId.TryGetUInt64(out var value)
                && DeadNodes.Contains(value);
        }
    }
}
