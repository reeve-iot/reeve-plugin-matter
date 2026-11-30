using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Reeve.Adapters.Protocol;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;
using Reeve.PluginAbstractions.Repairs;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterOwnerGatedSweepTests
{
    private static void ConfigureOnOffLight(FakeMatterAdapter adapter)
    {
        adapter.SetCluster(MatterClusterMapper.ClusterDescriptor, """{"0":[{"0":256,"1":2}],"1":[6,29]}""");
        adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");
    }

    private static async Task<(MatterStateHarness Harness, OwnershipAwareCommandSender Sender)> SettledPluginAsync(
        WorkloadSessionOwnership ownership)
    {
        var harness = MatterStateHarness.Create();
        ConfigureOnOffLight(harness.Adapter);
        var sender = new OwnershipAwareCommandSender(harness.Adapter) { Ownership = ownership };
        MatterPluginTestSeam.InjectCommandSender(harness.Plugin, sender);

        var node = harness.MakeNode(760UL);
        await harness.Plugin.FabricStore.SaveNodeAsync(node, CancellationToken.None);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Lamp", CancellationToken.None);
        MatterPluginTestSeam.SetStoredNodesInterviewed(harness.Plugin, true);

        harness.Adapter.ReadRequests.Clear();
        return (harness, sender);
    }

    [Fact]
    public async Task A_peer_owned_session_makes_the_poll_issue_no_adapter_reads_at_all()
    {
        var (harness, _) = await SettledPluginAsync(WorkloadSessionOwnership.Remote);

        await harness.Plugin.PollOnceAsync(CancellationToken.None);

        harness.Adapter.ReadRequests.Should().BeEmpty(
            "the peer replica owns the socket and sweeps; duplicating its per-node refresh is exactly the queue "
            + "pressure that pushed honest reads past the 15 s await");
    }

    [Fact]
    public async Task Owning_the_session_sweeps_normally()
    {
        var (harness, _) = await SettledPluginAsync(WorkloadSessionOwnership.Local);

        await harness.Plugin.PollOnceAsync(CancellationToken.None);

        harness.Adapter.ReadRequests.Should().NotBeEmpty("the owner is the replica that must keep the fabric settled");
    }

    [Fact]
    public async Task Without_a_session_the_poll_issues_no_adapter_reads_at_all()
    {
        var (harness, _) = await SettledPluginAsync(WorkloadSessionOwnership.NoSession);

        await harness.Plugin.PollOnceAsync(CancellationToken.None);

        harness.Adapter.ReadRequests.Should().BeEmpty(
            "a device read through no session is a report nobody vouches for; the host marks the devices Offline "
            + "and only a live report may lift that");
    }

    [Theory]
    [InlineData(WorkloadSessionOwnership.Unknown)]
    [InlineData(WorkloadSessionOwnership.NoTarget)]
    public async Task Anything_other_than_a_confirmed_peer_or_a_missing_session_still_sweeps(WorkloadSessionOwnership ownership)
    {
        var (harness, _) = await SettledPluginAsync(ownership);

        await harness.Plugin.PollOnceAsync(CancellationToken.None);

        harness.Adapter.ReadRequests.Should().NotBeEmpty(
            "fail-OPEN: 'nobody sweeps' leaves every device unsettled forever, which is strictly worse than "
            + "sweeping twice");
    }

    [Fact]
    public async Task An_ownership_probe_that_throws_does_not_stop_the_sweep()
    {
        var (harness, sender) = await SettledPluginAsync(WorkloadSessionOwnership.Local);
        sender.ThrowOnOwnership = true;

        await harness.Plugin.PollOnceAsync(CancellationToken.None);

        harness.Adapter.ReadRequests.Should().NotBeEmpty(
            "an ownership probe must never be the thing that stops a fleet from settling");
    }

    [Fact]
    public async Task A_host_without_the_seam_sweeps_via_the_default_Unknown()
    {
        var harness = MatterStateHarness.Create();
        ConfigureOnOffLight(harness.Adapter);
        MatterPluginTestSeam.InjectCommandSender(harness.Plugin, new SeamlessCommandSender(harness.Adapter));

        var node = harness.MakeNode(760UL);
        await harness.Plugin.FabricStore.SaveNodeAsync(node, CancellationToken.None);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Lamp", CancellationToken.None);
        MatterPluginTestSeam.SetStoredNodesInterviewed(harness.Plugin, true);
        harness.Adapter.ReadRequests.Clear();

        await harness.Plugin.PollOnceAsync(CancellationToken.None);

        harness.Adapter.ReadRequests.Should().NotBeEmpty();
    }

    [Fact]
    public async Task Standing_down_is_re_evaluated_every_tick_so_an_inherited_socket_starts_sweeping()
    {
        var (harness, sender) = await SettledPluginAsync(WorkloadSessionOwnership.Remote);

        await harness.Plugin.PollOnceAsync(CancellationToken.None);
        harness.Adapter.ReadRequests.Should().BeEmpty();

        sender.Ownership = WorkloadSessionOwnership.Local;
        await harness.Plugin.PollOnceAsync(CancellationToken.None);

        harness.Adapter.ReadRequests.Should().NotBeEmpty("the inheriting replica must pick the sweep up promptly");
    }

    [Theory]
    [InlineData(WorkloadSessionOwnership.Remote, false)]
    [InlineData(WorkloadSessionOwnership.Local, true)]
    public async Task The_session_established_re_emit_loop_obeys_the_same_gate(
        WorkloadSessionOwnership ownership, bool expectWork)
    {
        var adapter = new FakeMatterAdapter();
        ConfigureOnOffLight(adapter);
        var sender = new OwnershipAwareCommandSender(adapter) { Ownership = ownership };
        var plugin = CreateStandalonePlugin(sender);
        MatterPluginTestSeam.SetSessionReEmitBackoff(plugin, (_, _) => Task.CompletedTask);

        await plugin.FabricStore.SaveNodeAsync(
            new StoredNode(Guid.NewGuid(), 791UL, 0x1234, 0x5678, 0x0100u, LogicalDeviceId: null, DateTimeOffset.UtcNow),
            CancellationToken.None);

        await plugin.StartAsync(CancellationToken.None);

        var reEmit = plugin.LastSessionEstablishedReEmit;
        reEmit.Should().NotBeNull("StartAsync launches the re-emit loop — the gate lives INSIDE it");
        var done = await Task.WhenAny(reEmit!, Task.Delay(TimeSpan.FromSeconds(10)));
        done.Should().BeSameAs(reEmit, "the loop must finish promptly either way");
        await reEmit!;

        if (expectWork)
            adapter.ReadRequests.Should().NotBeEmpty("the owner performs the burst walk");
        else
            adapter.ReadRequests.Should().BeEmpty("the burst walk belongs to the replica holding the socket");

        await plugin.DisposeAsync();
    }

    private static MatterPlugin CreateStandalonePlugin(IWorkloadCommandSender sender)
    {
        var host = Substitute.For<IPluginHostServices>();
        host.Logger.Returns(NullLogger.Instance);
        host.AuditSink.Returns(Substitute.For<IPluginAuditSink>());
        host.WithObjectStorage(new FakeObjectStorage());
        host.WithWorkloadCommandSender(sender);
        host.DeviceEvents.Returns(new CapturingDeviceEventSink());

        var issues = Substitute.For<IPluginIssueRegistry>();
        issues.RaiseIssueAsync(Arg.Any<string>(), Arg.Any<IssueSeverity>(), Arg.Any<string>(), Arg.Any<string?>(),
            Arg.Any<string?>(), Arg.Any<IReadOnlyDictionary<string, object?>?>(), Arg.Any<CancellationToken>())
            .Returns(Task.CompletedTask);
        issues.ClearIssueAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        host.IssueRegistry.Returns(issues);

        return new MatterPlugin(Guid.NewGuid(), new Dictionary<string, string>(), host);
    }

    private sealed class OwnershipAwareCommandSender(FakeMatterAdapter adapter) : IWorkloadCommandSender
    {
        public WorkloadSessionOwnership Ownership { get; set; } = WorkloadSessionOwnership.Local;
        public bool ThrowOnOwnership { get; set; }

        public ValueTask<WorkloadSessionOwnership> GetSessionOwnershipAsync(string workloadId, CancellationToken ct = default)
            => ThrowOnOwnership
                ? throw new InvalidOperationException("presence unreachable")
                : ValueTask.FromResult(Ownership);

        public ValueTask<WorkloadCommandDispatch> SendAdapterCommandAsync(string workloadId, AdapterCommand command, CancellationToken ct = default)
        {
            adapter.Handle(command);
            return ValueTask.FromResult(new WorkloadCommandDispatch(WorkloadCommandDispatchOutcome.Delivered, 1, 1, 0));
        }

        public Task<WorkloadCommandAwaitResult> SendAdapterCommandAndAwaitAsync(string workloadId, AdapterCommand command, TimeSpan timeout, CancellationToken ct = default)
        {
            var responseJson = adapter.Handle(command);
            if (responseJson is null)
                return Task.FromResult(new WorkloadCommandAwaitResult(WorkloadCommandAwaitOutcome.Timeout, null!));
            return Task.FromResult(new WorkloadCommandAwaitResult(
                WorkloadCommandAwaitOutcome.Completed,
                new AdapterCommandResponse(command.CorrelationId, true, PayloadJson: responseJson)));
        }
    }

    private sealed class SeamlessCommandSender(FakeMatterAdapter adapter) : IWorkloadCommandSender
    {
        public ValueTask<WorkloadCommandDispatch> SendAdapterCommandAsync(string workloadId, AdapterCommand command, CancellationToken ct = default)
        {
            adapter.Handle(command);
            return ValueTask.FromResult(new WorkloadCommandDispatch(WorkloadCommandDispatchOutcome.Delivered, 1, 1, 0));
        }

        public Task<WorkloadCommandAwaitResult> SendAdapterCommandAndAwaitAsync(string workloadId, AdapterCommand command, TimeSpan timeout, CancellationToken ct = default)
        {
            var responseJson = adapter.Handle(command);
            if (responseJson is null)
                return Task.FromResult(new WorkloadCommandAwaitResult(WorkloadCommandAwaitOutcome.Timeout, null!));
            return Task.FromResult(new WorkloadCommandAwaitResult(
                WorkloadCommandAwaitOutcome.Completed,
                new AdapterCommandResponse(command.CorrelationId, true, PayloadJson: responseJson)));
        }
    }
}
