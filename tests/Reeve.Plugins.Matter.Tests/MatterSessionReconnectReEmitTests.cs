using System.Diagnostics;
using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Reeve.Adapters.Protocol;
using Reeve.Contracts.Devices.Canonical;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;
using Reeve.PluginAbstractions.Repairs;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterSessionReconnectReEmitTests
{
    private static void ConfigureOnOffLight(MatterStateHarness harness)
    {
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterDescriptor, """{"0":[{"0":256,"1":2}],"1":[6,29]}""");
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");
    }

    [Fact]
    public async Task SessionEstablished_ReEmit_ReissuesSubscriptionForStoredNode()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 700UL;
        ConfigureOnOffLight(harness);

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Lamp", CancellationToken.None);

        harness.Adapter.SubscribeRequests.Clear();
        MatterPluginTestSeam.StoredNodesInterviewed(harness.Plugin)
            .Should().BeFalse("no session-established re-emit pass has run yet");

        var epoch = MatterPluginTestSeam.StartNewAdapterSession(harness.Plugin);
        await MatterPluginTestSeam.RunSessionEstablishedReEmit(harness.Plugin, epoch, CancellationToken.None);

        harness.Adapter.SubscribeRequests.Should().Contain(r => r.NodeId == nodeId,
            "the session-established re-emit must re-issue the wildcard cluster subscription for the stored node so "
            + "subscriptions are re-established after a reconnect instead of being lost into a dead session");
        MatterPluginTestSeam.StoredNodesInterviewed(harness.Plugin).Should().BeTrue(
            "a reachable re-emit pass durably settles every stored node");
    }

    [Fact]
    public async Task StartAsync_DoesNotBlockOnTheReEmit_EvenWhenTheAdapterIsSlow()
    {
        var gate = new TaskCompletionSource();
        var slow = new GatedCommandSender(gate.Task);
        var (plugin, storage) = CreateStandalonePlugin(slow);

        var stored = new StoredNode(Guid.NewGuid(), 800UL, 0x1234, 0x5678, 0x0100u,
            LogicalDeviceId: null, DateTimeOffset.UtcNow);
        await plugin.FabricStore.SaveNodeAsync(stored, CancellationToken.None);

        MatterPluginTestSeam.SetSessionReEmitBackoff(plugin, (_, _) => Task.CompletedTask);

        var sw = Stopwatch.StartNew();
        await plugin.StartAsync(CancellationToken.None);
        sw.Stop();

        sw.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(2),
            "StartAsync must return promptly — the discovery re-emit runs in the background and MUST NOT block on the "
            + "adapter connecting (blocking StartAsync was the rejected alternative)");

        gate.SetResult();
        await plugin.StopAsync(CancellationToken.None);
        var reEmit = plugin.LastSessionEstablishedReEmit;
        if (reEmit is not null)
            await Task.WhenAny(reEmit, Task.Delay(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task SessionEstablished_ReEmit_TransientNotConnected_IsRetried_ThenSucceeds()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 710UL;
        ConfigureOnOffLight(harness);

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Lamp", CancellationToken.None);

        MatterPluginTestSeam.ClearAccumulator(harness.Plugin, $"{nodeId}:1");

        var flaky = new FlakyReconnectingCommandSender(harness.Adapter) { Connected = false };
        MatterPluginTestSeam.InjectCommandSender(harness.Plugin, flaky);
        harness.Adapter.SubscribeRequests.Clear();

        MatterPluginTestSeam.SetSessionReEmitBackoff(harness.Plugin, (_, _) =>
        {
            flaky.Connected = true;
            return Task.CompletedTask;
        });

        var epoch = MatterPluginTestSeam.SessionEpoch(harness.Plugin);
        await MatterPluginTestSeam.RunSessionEstablishedReEmit(harness.Plugin, epoch, CancellationToken.None);

        flaky.AwaitedWhileDisconnected.Should().BeGreaterThan(0,
            "the first attempt genuinely hit a not-connected adapter (the transient the backoff exists for)");
        MatterPluginTestSeam.StoredNodesInterviewed(harness.Plugin).Should().BeTrue(
            "a transient not-connected must be RETRIED and succeed once the session becomes ready — not given up on");
        harness.Adapter.SubscribeRequests.Should().Contain(r => r.NodeId == nodeId,
            "the retried pass re-establishes the wildcard subscription once the adapter is reachable");
    }

    [Fact]
    public async Task SessionEstablished_ReEmit_PermanentNotConnected_StopsAfterBoundedAttempts()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 720UL;
        ConfigureOnOffLight(harness);

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Lamp", CancellationToken.None);
        MatterPluginTestSeam.ClearAccumulator(harness.Plugin, $"{nodeId}:1");

        var down = new FlakyReconnectingCommandSender(harness.Adapter) { Connected = false };
        MatterPluginTestSeam.InjectCommandSender(harness.Plugin, down);

        var backoffs = 0;
        MatterPluginTestSeam.SetSessionReEmitBackoff(harness.Plugin, (_, _) =>
        {
            backoffs++;
            return Task.CompletedTask;
        });

        var epoch = MatterPluginTestSeam.SessionEpoch(harness.Plugin);
        var loop = MatterPluginTestSeam.RunSessionEstablishedReEmit(harness.Plugin, epoch, CancellationToken.None);

        var finished = await Task.WhenAny(loop, Task.Delay(TimeSpan.FromSeconds(5)));
        finished.Should().BeSameAs(loop, "the bounded backoff must stop after a capped number of attempts, not loop forever");
        await loop;

        MatterPluginTestSeam.StoredNodesInterviewed(harness.Plugin).Should().BeFalse(
            "a permanently not-connected adapter never durably settles the stored nodes");
        backoffs.Should().Be(MatterSessionEstablishedReEmit.MaxAttempts - 1,
            "the retry budget is bounded to a fixed number of attempts");
        down.AwaitedWhileDisconnected.Should().BeGreaterThan(0, "every attempt hit the not-connected adapter");
    }

    private static (MatterPlugin plugin, FakeObjectStorage storage) CreateStandalonePlugin(IWorkloadCommandSender sender)
    {
        var storage = new FakeObjectStorage();
        var host = Substitute.For<IPluginHostServices>();
        host.Logger.Returns(NullLogger.Instance);
        host.AuditSink.Returns(Substitute.For<IPluginAuditSink>());
        host.WithObjectStorage(storage);
        host.WithWorkloadCommandSender(sender);
        host.DeviceEvents.Returns(new CapturingDeviceEventSink());

        var issueReg = Substitute.For<IPluginIssueRegistry>();
        issueReg.RaiseIssueAsync(Arg.Any<string>(), Arg.Any<IssueSeverity>(), Arg.Any<string>(),
            Arg.Any<string?>(), Arg.Any<string?>(),
            Arg.Any<IReadOnlyDictionary<string, object?>?>(), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        issueReg.ClearIssueAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        host.IssueRegistry.Returns(issueReg);

        var config = new Dictionary<string, string>();
        return (new MatterPlugin(Guid.NewGuid(), config, host), storage);
    }

    private sealed class GatedCommandSender : IWorkloadCommandSender
    {
        private readonly Task _gate;
        public GatedCommandSender(Task gate) => _gate = gate;

        public ValueTask<WorkloadCommandDispatch> SendAdapterCommandAsync(string workloadId, AdapterCommand command, CancellationToken ct)
            => ValueTask.FromResult(new WorkloadCommandDispatch(WorkloadCommandDispatchOutcome.Delivered, 1, 1, 0));

        public async Task<WorkloadCommandAwaitResult> SendAdapterCommandAndAwaitAsync(
            string workloadId, AdapterCommand command, TimeSpan timeout, CancellationToken ct)
        {
            await _gate.ConfigureAwait(false);
            return new WorkloadCommandAwaitResult(WorkloadCommandAwaitOutcome.NoSession, null!);
        }
    }

    private sealed class FlakyReconnectingCommandSender : IWorkloadCommandSender
    {
        private readonly FakeMatterAdapter _adapter;
        public bool Connected { get; set; }
        public int AwaitedWhileDisconnected { get; private set; }

        public FlakyReconnectingCommandSender(FakeMatterAdapter adapter) => _adapter = adapter;

        public ValueTask<WorkloadCommandDispatch> SendAdapterCommandAsync(string workloadId, AdapterCommand command, CancellationToken ct)
        {
            if (Connected) _adapter.Handle(command);
            return ValueTask.FromResult(new WorkloadCommandDispatch(
                WorkloadCommandDispatchOutcome.Delivered, Connected ? 1 : 0, Connected ? 1 : 0, 0));
        }

        public Task<WorkloadCommandAwaitResult> SendAdapterCommandAndAwaitAsync(
            string workloadId, AdapterCommand command, TimeSpan timeout, CancellationToken ct)
        {
            if (!Connected)
            {
                AwaitedWhileDisconnected++;
                return Task.FromResult(new WorkloadCommandAwaitResult(WorkloadCommandAwaitOutcome.NoSession, null!));
            }

            var responseJson = _adapter.Handle(command);
            if (responseJson is null)
                return Task.FromResult(new WorkloadCommandAwaitResult(WorkloadCommandAwaitOutcome.Timeout, null!));
            var response = new AdapterCommandResponse(command.CorrelationId, true, PayloadJson: responseJson);
            return Task.FromResult(new WorkloadCommandAwaitResult(WorkloadCommandAwaitOutcome.Completed, response));
        }
    }
}
