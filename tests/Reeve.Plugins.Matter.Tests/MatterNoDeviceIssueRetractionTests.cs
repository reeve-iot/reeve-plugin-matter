using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using AwesomeAssertions;
using NSubstitute;
using Reeve.PluginAbstractions.Repairs;
using Reeve.Matter.Protocol;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterNoDeviceIssueRetractionTests
{
    private const string NoDeviceIssueCode = "matter_node_exposes_no_device";
    private const string RootWithOneChild = """{"0":[{"0":22,"1":1}],"1":[29],"3":[1]}""";
    private const string EmptyAggregatorChild = """{"0":[{"0":14,"1":1}],"1":[3,29]}""";
    private const string OnOffChild = """{"0":[{"0":256,"1":2}],"1":[6,29]}""";
    private const string GenericSwitchChild = """{"0":[{"0":15,"1":1}],"1":[29,59]}""";

    private const string UnlistedIssueCode = "matter_node_unlisted_in_reeve";

    [Fact]
    public async Task An_unlisted_node_raises_one_issue_however_many_sweeps_and_reports_follow()
    {
        var harness = MatterStateHarness.CreateWithManualTime();
        const ulong nodeId = 0x1122334400000021UL;
        await harness.SaveSettledNodeAsync(nodeId + 1);

        for (var round = 0; round < 4; round++)
        {
            await DeliverReachabilityAsync(harness, nodeId);
            await harness.Plugin.PollOnceAsync(CancellationToken.None);
            harness.Time!.Advance(TimeSpan.FromSeconds(30));
        }

        await harness.IssueRegistry.Received(1).RaiseIssueAsync(
            Arg.Is<IssueReport>(report => report.Code == UnlistedIssueCode && report.Subject == Subject(nodeId)
                && report.Message.Contains(nodeId.ToString(CultureInfo.InvariantCulture))
                && report.FixHint!.Contains("Node ID not listed")),
            Arg.Any<CancellationToken>());
        harness.IssueRegistry.ReceivedCalls()
            .Count(call => call.GetMethodInfo().Name == nameof(IPluginIssueRegistry.RaiseIssueAsync))
            .Should().Be(1);
    }

    [Fact]
    public async Task Removing_an_unlisted_node_by_its_id_clears_its_issue()
    {
        var harness = MatterStateHarness.CreateWithManualTime();
        const ulong nodeId = 0x1122334400000022UL;
        await harness.SaveSettledNodeAsync(nodeId + 1);
        await MakeUnlistedAsync(harness, nodeId);
        harness.IssueRegistry.ClearReceivedCalls();

        await harness.DeliverDecommissionResponseAsync(nodeId, success: true);

        await harness.IssueRegistry.Received(1).ClearIssueAsync(
            UnlistedIssueCode, Subject(nodeId), Arg.Any<CancellationToken>());
        harness.Plugin.SnapshotSessionHealth().UnlistedNodes.Should().NotContain(nodeId.ToString(CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task Enrolling_an_unlisted_node_by_address_clears_its_issue_and_its_reports_count_again()
    {
        var harness = MatterStateHarness.CreateWithManualTime();
        const ulong nodeId = 0x1122334400000023UL;
        await harness.SaveSettledNodeAsync(nodeId + 1);
        await MakeUnlistedAsync(harness, nodeId);
        harness.IssueRegistry.ClearReceivedCalls();
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterBasicInformation,
            """{"2":4660,"4":22136,"18":"MATTER-UNIQUE-ONBOARD-2"}""");
        MatterPluginTestSeam.InjectAutoResponder(harness.Plugin, command =>
            command.CommandKind == MatterAdapterSessionFrames.CommandKinds.CommissionByAddress
                ? TestWire.Serialize(new MatterCommissionByAddressResponse(
                    command.CorrelationId, Success: true, NodeId: nodeId, VendorId: 0, ProductId: 0, DeviceTypeId: 0))
                : harness.Adapter.Handle(command));

        var result = await ((Reeve.PluginAbstractions.Onboarding.IDeviceOnboardingProvider)harness.Plugin).CompleteOnboardingAsync(
            new Reeve.PluginAbstractions.Onboarding.OnboardingResult(
                new Reeve.PluginAbstractions.Onboarding.NetworkLocation("192.0.2.10", 5540), "20202021",
                new Reeve.PluginAbstractions.Onboarding.DeviceDescriptor(VendorId: 0, ProductId: 0, DeviceType: 0)),
            new Reeve.PluginAbstractions.Onboarding.OnboardingContext(), CancellationToken.None);
        await DeliverReachabilityAsync(harness, nodeId);

        result.Status.Should().Be(Reeve.PluginAbstractions.Onboarding.CommissionStatus.Commissioned);
        await harness.IssueRegistry.Received(1).ClearIssueAsync(
            UnlistedIssueCode, Subject(nodeId), Arg.Any<CancellationToken>());
        harness.Plugin.SnapshotSessionHealth().UnlistedNodes.Should().BeEmpty();
        harness.Plugin.SnapshotSessionHealth().Nodes.Should().ContainKey(nodeId.ToString(CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task Removing_a_node_by_its_id_clears_an_unlisted_issue_this_replica_never_held()
    {
        var storage = new FakeObjectStorage();
        var harness = MatterStateHarness.CreateWithManualTime(storage: storage);
        const ulong nodeId = 0x1122334400000024UL;
        harness.Adapter.SetClusterForEndpoint(0, MatterClusterMapper.ClusterBasicInformation, """{"0":1}""");
        MatterPluginTestSeam.InjectAutoResponder(harness.Plugin, command =>
            command.CommandKind == MatterAdapterSessionFrames.CommandKinds.Decommission
                ? TestWire.Serialize(new MatterDecommissionResponse(
                    command.CorrelationId, Success: false, NodeId: nodeId, ErrorCode: "unknown_node"))
                : harness.Adapter.Handle(command));

        var outcome = await harness.Plugin.RemoveDeviceAsync(nodeId, CancellationToken.None);

        outcome.Refusal.Should().NotBeNull();
        await harness.IssueRegistry.Received(1).ClearIssueAsync(
            UnlistedIssueCode, Subject(nodeId), Arg.Any<CancellationToken>());
    }

    private static async Task MakeUnlistedAsync(MatterStateHarness harness, ulong nodeId)
    {
        for (var sweep = 0; sweep < 2; sweep++)
        {
            await DeliverReachabilityAsync(harness, nodeId);
            await harness.Plugin.PollOnceAsync(CancellationToken.None);
            harness.Time!.Advance(MatterPlugin.UnlistedCandidateAge);
        }
    }

    private static Task DeliverReachabilityAsync(MatterStateHarness harness, ulong nodeId) =>
        harness.Plugin.IngestAdapterDataFrameAsync(
            MatterAdapterSessionFrames.DataKinds.NodeReachability,
            JsonSerializer.Serialize(
                new MatterNodeReachabilityEvent(
                    [new MatterNodeReachability(nodeId, 1, true, false, 0)], harness.Time?.GetUtcNow() ?? DateTimeOffset.UtcNow),
                MatterAdapterSessionFrames.PayloadOptions));

    [Fact]
    public async Task Two_silent_nodes_raise_separate_issues_with_distinct_subjects()
    {
        var harness = MatterStateHarness.Create();
        var first = 0x1122334400000001UL;
        var second = 0x1122334400000002UL;
        SetEmptyBridge(harness);

        await harness.Plugin.EmitDiscoveryForNodeAsync(harness.MakeNode(first), "Bridge A", CancellationToken.None);
        await harness.Plugin.EmitDiscoveryForNodeAsync(harness.MakeNode(second), "Bridge B", CancellationToken.None);

        await AssertRaisedFor(harness, first);
        await AssertRaisedFor(harness, second);
        harness.IssueRegistry.ReceivedCalls()
            .Count(call => call.GetMethodInfo().Name == nameof(IPluginIssueRegistry.RaiseIssueAsync))
            .Should().Be(2);
    }

    [Fact]
    public async Task A_node_that_gains_a_device_clears_only_its_subject()
    {
        var harness = MatterStateHarness.Create();
        var recovered = 0x1122334400000003UL;
        var stillSilent = 0x1122334400000004UL;
        SetEmptyBridge(harness);
        await harness.Plugin.EmitDiscoveryForNodeAsync(harness.MakeNode(recovered), "Bridge A", CancellationToken.None);
        await harness.Plugin.EmitDiscoveryForNodeAsync(harness.MakeNode(stillSilent), "Bridge B", CancellationToken.None);
        harness.IssueRegistry.ClearReceivedCalls();

        harness.Adapter.ClearClusters();
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterDescriptor, OnOffChild);
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterOnOff, """{"0":true}""");
        await harness.Plugin.EmitDiscoveryForNodeAsync(harness.MakeNode(recovered), "Bridge A", CancellationToken.None);

        harness.Sink.Discovered.Should().ContainSingle()
            .Which.SourceId.Should().Be($"{recovered}:1");
        await harness.IssueRegistry.Received(1).ClearIssueAsync(NoDeviceIssueCode, Subject(recovered), Arg.Any<CancellationToken>());
        await harness.IssueRegistry.DidNotReceive().ClearIssueAsync(NoDeviceIssueCode, Subject(stillSilent), Arg.Any<CancellationToken>());
        await harness.IssueRegistry.DidNotReceive().RaiseIssueAsync(
            Arg.Is<IssueReport>(report => report.Subject == Subject(stillSilent)), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_node_that_folds_a_button_from_the_fallback_clears_its_subject()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 0x1122334400000008UL;
        var node = harness.MakeNode(nodeId);
        SetEmptyBridge(harness);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Remote", CancellationToken.None);
        await AssertRaisedFor(harness, nodeId);

        harness.Adapter.ClearClusters();
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterDescriptor, GenericSwitchChild);
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterSwitch, """{"0":2,"1":0,"65532":30}""");
        harness.Sink.Discovered.Clear();
        harness.IssueRegistry.ClearReceivedCalls();

        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Remote", CancellationToken.None);

        harness.Sink.Discovered.Should().ContainSingle()
            .Which.SourceId.Should().Be($"{nodeId}:0");
        await harness.IssueRegistry.Received(1).ClearIssueAsync(
            NoDeviceIssueCode, Subject(nodeId), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Startup_reemit_clears_a_stale_subject_after_restart()
    {
        var previous = MatterStateHarness.Create();
        var nodeId = 0x1122334400000005UL;
        var node = previous.MakeNode(nodeId);
        await previous.Plugin.FabricStore.SaveNodeAsync(node, CancellationToken.None);
        SetEmptyBridge(previous);
        await previous.Plugin.EmitDiscoveryForNodeAsync(node, "Bridge", CancellationToken.None);
        await AssertRaisedFor(previous, nodeId);

        var restarted = MatterStateHarness.RestartOverWithoutSession(previous, previous.Sink);
        restarted.Adapter.ClearClusters();
        restarted.Adapter.SetClusterForEndpoint(0, MatterClusterMapper.ClusterDescriptor, RootWithOneChild);
        restarted.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterDescriptor, OnOffChild);
        restarted.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterOnOff, """{"0":true}""");
        await restarted.Plugin.StartAsync(CancellationToken.None, new FakeAdapterCommandSender(restarted.Adapter));
        await restarted.Plugin.LastSessionEstablishedReEmit!;

        await restarted.IssueRegistry.Received(1).ClearIssueAsync(
            NoDeviceIssueCode, Subject(nodeId), Arg.Any<CancellationToken>());
        await restarted.Plugin.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Stored_interview_reemit_clears_the_node_subject()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 0x1122334400000009UL;
        var node = harness.MakeNode(nodeId);
        harness.Adapter.SetClusterForEndpoint(0, MatterClusterMapper.ClusterDescriptor, RootWithOneChild);
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterDescriptor, OnOffChild);
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterOnOff, """{"0":true}""");
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Lamp", CancellationToken.None);
        harness.Sink.Discovered.Should().NotBeEmpty();

        harness.Adapter.ClearClusters();
        harness.Adapter.SetClusterForEndpoint(0, MatterClusterMapper.ClusterDescriptor, RootWithOneChild);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Lamp", CancellationToken.None);
        await AssertRaisedFor(harness, nodeId);
        harness.Sink.Discovered.Clear();
        harness.IssueRegistry.ClearReceivedCalls();

        await harness.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);

        harness.Sink.Discovered.Should().ContainSingle()
            .Which.SourceId.Should().Be($"{nodeId}:1");
        await harness.IssueRegistry.Received(1).ClearIssueAsync(
            NoDeviceIssueCode, Subject(nodeId), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Subject_for_a_large_node_id_is_invariant_and_within_subject_limits()
    {
        var harness = MatterStateHarness.Create();
        var priorCulture = CultureInfo.CurrentCulture;
        string? firstSubject;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("ar-SA");
            SetEmptyBridge(harness);
            await harness.Plugin.EmitDiscoveryForNodeAsync(harness.MakeNode(ulong.MaxValue), "Bridge", CancellationToken.None);
            firstSubject = RaisedSubjects(harness).Single();

            harness.IssueRegistry.ClearReceivedCalls();
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
            await harness.Plugin.EmitDiscoveryForNodeAsync(harness.MakeNode(ulong.MaxValue), "Bridge", CancellationToken.None);
        }
        finally
        {
            CultureInfo.CurrentCulture = priorCulture;
        }

        var secondSubject = RaisedSubjects(harness).Single();
        secondSubject.Should().Be(firstSubject);
        secondSubject.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task Removing_a_silent_node_clears_its_issue_subject()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 0x1122334400000006UL;
        var node = harness.MakeNode(nodeId);
        await harness.Plugin.FabricStore.SaveNodeAsync(node, CancellationToken.None);
        SetEmptyBridge(harness);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Bridge", CancellationToken.None);
        await AssertRaisedFor(harness, nodeId);
        harness.IssueRegistry.ClearReceivedCalls();

        await harness.DeliverDecommissionResponseAsync(nodeId, success: true);

        harness.Sink.Removed.Should().Contain($"{nodeId}:1");
        await harness.IssueRegistry.Received(1).ClearIssueAsync(
            NoDeviceIssueCode, Subject(nodeId), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Startup_clears_a_removed_subject_after_removal_clear_failed()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 0x1122334400000011UL;
        var node = harness.MakeNode(nodeId);
        await harness.Plugin.FabricStore.SaveNodeAsync(node, CancellationToken.None);
        SetEmptyBridge(harness);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Bridge", CancellationToken.None);
        var failClear = true;
        harness.IssueRegistry.ClearIssueAsync(NoDeviceIssueCode, Subject(nodeId), Arg.Any<CancellationToken>())
            .Returns(_ => failClear ? Task.FromException(new InvalidOperationException()) : Task.CompletedTask);
        await harness.DeliverDecommissionResponseAsync(nodeId, success: true);

        var restarted = MatterStateHarness.RestartOverWithoutSession(harness, harness.Sink);
        failClear = false;
        await restarted.Plugin.StartAsync(CancellationToken.None, new FakeAdapterCommandSender(restarted.Adapter));

        await restarted.IssueRegistry.Received(1).ClearIssueAsync(
            NoDeviceIssueCode, Subject(nodeId), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Raise_that_finishes_after_removal_leaves_no_open_issue()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 0x1122334400000012UL;
        var node = harness.MakeNode(nodeId);
        await harness.Plugin.FabricStore.SaveNodeAsync(node, CancellationToken.None);
        SetEmptyBridge(harness);
        var raiseEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseRaise = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var open = new ConcurrentDictionary<string, byte>();
        harness.IssueRegistry.RaiseIssueAsync(Arg.Any<IssueReport>(), Arg.Any<CancellationToken>())
            .Returns(async call =>
            {
                if (((IssueReport)call[0]!).Subject == Subject(nodeId))
                {
                    raiseEntered.SetResult();
                    await releaseRaise.Task;
                    open[((IssueReport)call[0]!).Subject!] = 0;
                }
            });
        harness.IssueRegistry.ClearIssueAsync(NoDeviceIssueCode, Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call => { open.TryRemove((string)call[1]!, out _); return Task.CompletedTask; });

        var walk = harness.Plugin.EmitDiscoveryForNodeAsync(node, "Bridge", CancellationToken.None);
        await raiseEntered.Task;
        var removal = harness.DeliverDecommissionResponseAsync(nodeId, success: true);
        releaseRaise.SetResult();
        await Task.WhenAll(walk, removal);

        open.Keys.Should().NotContain(Subject(nodeId));
    }

    [Fact]
    public async Task Startup_sweep_keeps_a_live_nodes_issue_open()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 0x1122334400000013UL;
        var node = harness.MakeNode(nodeId);
        await harness.Plugin.FabricStore.SaveNodeAsync(node, CancellationToken.None);
        SetEmptyBridge(harness);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Bridge", CancellationToken.None);
        var restarted = MatterStateHarness.RestartOverWithoutSession(harness, harness.Sink);
        await restarted.Plugin.StartAsync(CancellationToken.None, new FakeAdapterCommandSender(restarted.Adapter));

        await restarted.IssueRegistry.DidNotReceive().ClearIssueAsync(
            NoDeviceIssueCode, Subject(nodeId), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Unreadable_node_index_at_start_keeps_live_issue()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 0x1122334400000021UL;
        var node = harness.MakeNode(nodeId);
        await harness.Plugin.FabricStore.SaveNodeAsync(node, CancellationToken.None);
        SetEmptyBridge(harness);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Bridge", CancellationToken.None);
        await harness.Storage.PutBytesAsync(MatterFabricStore.NodeIndexKeyFor(harness.InstanceId), Encoding.UTF8.GetBytes("{not json"));
        var restarted = MatterStateHarness.RestartOverWithoutSession(harness, harness.Sink);
        await restarted.Plugin.StartAsync(CancellationToken.None, new FakeAdapterCommandSender(restarted.Adapter));
        await restarted.IssueRegistry.DidNotReceive().ClearIssueAsync(NoDeviceIssueCode, Subject(nodeId), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Unreadable_node_record_at_start_keeps_live_issue()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 0x1122334400000022UL;
        var node = harness.MakeNode(nodeId);
        await harness.Plugin.FabricStore.SaveNodeAsync(node, CancellationToken.None);
        SetEmptyBridge(harness);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Bridge", CancellationToken.None);
        await harness.Storage.PutBytesAsync(MatterFabricStore.NodeKeyFor(harness.InstanceId, nodeId), Encoding.UTF8.GetBytes("{not json"));
        var restarted = MatterStateHarness.RestartOverWithoutSession(harness, harness.Sink);
        await restarted.Plugin.StartAsync(CancellationToken.None, new FakeAdapterCommandSender(restarted.Adapter));
        await restarted.IssueRegistry.DidNotReceive().ClearIssueAsync(NoDeviceIssueCode, Subject(nodeId), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Unreadable_issue_ledger_does_not_suppress_raise()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 0x1122334400000023UL;
        await harness.Plugin.FabricStore.SaveNodeAsync(harness.MakeNode(nodeId), CancellationToken.None);
        SetEmptyBridge(harness);
        await harness.Storage.PutBytesAsync($"reeve/matter-no-device-issues/{harness.InstanceId:D}", Encoding.UTF8.GetBytes("{not json"));
        await harness.Plugin.EmitDiscoveryForNodeAsync(harness.MakeNode(nodeId), "Bridge", CancellationToken.None);
        await harness.IssueRegistry.Received().RaiseIssueAsync(Arg.Is<IssueReport>(r => r.Subject == Subject(nodeId)), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Issue_ledger_is_written_before_raise()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 0x1122334400000024UL;
        await harness.Plugin.FabricStore.SaveNodeAsync(harness.MakeNode(nodeId), CancellationToken.None);
        SetEmptyBridge(harness);
        var raiseSawLedger = false;
        harness.IssueRegistry.RaiseIssueAsync(Arg.Any<IssueReport>(), Arg.Any<CancellationToken>())
            .Returns(async call =>
            {
                var bytes = await harness.Storage.GetBytesAsync($"reeve/matter-no-device-issues/{harness.InstanceId:D}");
                raiseSawLedger = bytes is not null && JsonSerializer.Deserialize<HashSet<ulong>>(bytes)!.Contains(nodeId);
            });
        await harness.Plugin.EmitDiscoveryForNodeAsync(harness.MakeNode(nodeId), "Bridge", CancellationToken.None);
        raiseSawLedger.Should().BeTrue();
    }

    [Fact]
    public async Task Fenced_node_is_cleared_without_a_new_raise()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 0x1122334400000026UL;
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        ((ConcurrentDictionary<ulong, byte>)typeof(MatterPlugin).GetField("_removedNodeIds", flags)!.GetValue(harness.Plugin)!).TryAdd(nodeId, 0);
        ((ConcurrentDictionary<ulong, string>)typeof(MatterPlugin).GetField("_nodesExposingNothing", flags)!.GetValue(harness.Plugin)!).TryAdd(nodeId, "Bridge");
        var write = (Task)typeof(MatterPlugin).GetMethod("WriteNoUsableEndpointsIssueAsync", flags)!
            .Invoke(harness.Plugin, new object[] { nodeId, CancellationToken.None })!;
        await write;
        await harness.IssueRegistry.Received().ClearIssueAsync(NoDeviceIssueCode, Subject(nodeId), Arg.Any<CancellationToken>());
        await harness.IssueRegistry.DidNotReceive().RaiseIssueAsync(Arg.Any<IssueReport>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Removing_one_of_two_silent_nodes_leaves_the_other_subject_open()
    {
        var harness = MatterStateHarness.Create();
        const ulong removed = 0x112233440000000BUL;
        const ulong kept = 0x112233440000000CUL;
        var removedNode = harness.MakeNode(removed);
        var keptNode = harness.MakeNode(kept);
        await harness.Plugin.FabricStore.SaveNodeAsync(removedNode, CancellationToken.None);
        await harness.Plugin.FabricStore.SaveNodeAsync(keptNode, CancellationToken.None);
        SetEmptyBridge(harness);
        await harness.Plugin.EmitDiscoveryForNodeAsync(removedNode, "Bridge A", CancellationToken.None);
        await harness.Plugin.EmitDiscoveryForNodeAsync(keptNode, "Bridge B", CancellationToken.None);
        harness.IssueRegistry.ClearReceivedCalls();

        await harness.DeliverDecommissionResponseAsync(removed, success: true);

        await harness.IssueRegistry.Received(1).ClearIssueAsync(
            NoDeviceIssueCode, Subject(removed), Arg.Any<CancellationToken>());
        await harness.IssueRegistry.DidNotReceive().ClearIssueAsync(
            NoDeviceIssueCode, Subject(kept), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Absent_node_sweep_clears_the_removed_nodes_subject()
    {
        var storage = new FakeObjectStorage();
        var instanceId = Guid.NewGuid();
        var holder = MatterStateHarness.CreateWithManualTime(storage: storage, instanceId: instanceId);
        var peer = MatterStateHarness.CreateWithManualTime(storage: storage, instanceId: instanceId);
        const ulong nodeId = 0x112233440000000AUL;
        var node = holder.MakeNode(nodeId);
        SetEmptyBridge(holder);
        await holder.Plugin.EmitDiscoveryForNodeAsync(node, "Bridge", CancellationToken.None);
        await AssertRaisedFor(holder, nodeId);
        holder.IssueRegistry.ClearReceivedCalls();

        await peer.Plugin.FabricStore.RemoveNodeAsync(nodeId, CancellationToken.None);
        await holder.Plugin.PollOnceAsync(CancellationToken.None);

        await holder.IssueRegistry.Received(1).ClearIssueAsync(
            NoDeviceIssueCode, Subject(nodeId), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Unreachable_node_keeps_its_issue_until_a_device_is_reemitted()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 0x1122334400000007UL;
        var node = harness.MakeNode(nodeId);
        harness.Adapter.SetClusterForEndpoint(0, MatterClusterMapper.ClusterDescriptor, RootWithOneChild);
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterDescriptor, OnOffChild);
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterOnOff, """{"0":true}""");
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Lamp", CancellationToken.None);

        harness.Adapter.ClearClusters();
        SetEmptyBridge(harness);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Lamp", CancellationToken.None);
        await AssertRaisedFor(harness, nodeId);
        harness.IssueRegistry.ClearReceivedCalls();
        await DeliverNoAddressAsync(harness, nodeId);
        harness.Sink.Discovered.Clear();

        await harness.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);

        harness.Sink.Discovered.Should().BeEmpty();
        await harness.IssueRegistry.DidNotReceive().ClearIssueAsync(
            NoDeviceIssueCode, Subject(nodeId), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Cancelled_write_does_not_throw_and_leaves_the_gate_usable()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 0x1122334400000027UL;
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var method = typeof(MatterPlugin).GetMethod("WriteNoUsableEndpointsIssueAsync", flags)!;
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await (Task)method.Invoke(harness.Plugin, new object[] { nodeId, cts.Token })!;
        var second = (Task)method.Invoke(harness.Plugin, new object[] { nodeId, CancellationToken.None })!;
        (await Task.WhenAny(second, Task.Delay(5000))).Should().BeSameAs(second);
        await second;
    }

    [Fact]
    public async Task Startup_sweep_keeps_a_node_added_by_a_peer_during_the_sweep()
    {
        const ulong nodeId = 0x1122334400000028UL;
        var storage = new HookedStorage(new FakeObjectStorage());
        var previous = MatterStateHarness.CreateWithManualTime(storage: storage, instanceId: Guid.NewGuid());
        storage.BeforeGet = async key =>
        {
            if (!key.StartsWith("reeve/matter-no-device-issues/", StringComparison.Ordinal)) return;
            storage.BeforeGet = null;
            await previous.Plugin.FabricStore.SaveNodeAsync(previous.MakeNode(nodeId), CancellationToken.None);
            await storage.Inner.PutBytesAsync(key, JsonSerializer.SerializeToUtf8Bytes(new HashSet<ulong> { nodeId }));
        };
        SetEmptyBridge(previous);
        var restarted = MatterStateHarness.RestartOverWithoutSession(previous, previous.Sink);

        await restarted.Plugin.StartAsync(CancellationToken.None, new FakeAdapterCommandSender(restarted.Adapter));
        await restarted.Plugin.LastSessionEstablishedReEmit!;

        await restarted.IssueRegistry.DidNotReceive().ClearIssueAsync(
            NoDeviceIssueCode, Subject(nodeId), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_second_walk_of_a_listed_node_does_not_rewrite_the_ledger()
    {
        const ulong nodeId = 0x1122334400000029UL;
        var storage = new HookedStorage(new FakeObjectStorage());
        var harness = MatterStateHarness.CreateWithManualTime(storage: storage, instanceId: Guid.NewGuid());
        SetEmptyBridge(harness);
        var node = harness.MakeNode(nodeId);

        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Bridge", CancellationToken.None);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Bridge", CancellationToken.None);

        storage.Puts.Count(key => key.StartsWith("reeve/matter-no-device-issues/", StringComparison.Ordinal)).Should().Be(1);
    }

    private sealed class HookedStorage(Reeve.PluginAbstractions.ObjectStorage.IObjectStorage inner)
        : Reeve.PluginAbstractions.ObjectStorage.IObjectStorage
    {
        public Reeve.PluginAbstractions.ObjectStorage.IObjectStorage Inner { get; } = inner;
        public Func<string, Task>? BeforeGet { get; set; }
        public ConcurrentQueue<string> Puts { get; } = new();

        public async Task<byte[]?> GetBytesAsync(string key, CancellationToken ct = default)
        {
            if (BeforeGet is { } hook) await hook(key);
            return await Inner.GetBytesAsync(key, ct);
        }

        public Task PutBytesAsync(string key, ReadOnlyMemory<byte> data, Reeve.PluginAbstractions.ObjectStorage.PutOptions? options = null, CancellationToken ct = default)
        {
            Puts.Enqueue(key);
            return Inner.PutBytesAsync(key, data, options, ct);
        }

        public Task<bool> ExistsAsync(string key, CancellationToken ct = default) => Inner.ExistsAsync(key, ct);
        public Task<Reeve.PluginAbstractions.ObjectStorage.ObjectMetadata?> GetMetadataAsync(string key, CancellationToken ct = default) => Inner.GetMetadataAsync(key, ct);
        public Task<Stream?> OpenReadAsync(string key, CancellationToken ct = default) => Inner.OpenReadAsync(key, ct);
        public Task PutStreamAsync(string key, Stream source, long? sizeHint = null, Reeve.PluginAbstractions.ObjectStorage.PutOptions? options = null, CancellationToken ct = default) => Inner.PutStreamAsync(key, source, sizeHint, options, ct);
        public Task<bool> DeleteAsync(string key, CancellationToken ct = default) => Inner.DeleteAsync(key, ct);
        public IAsyncEnumerable<string> ListKeysAsync(string? keyPrefix = null, CancellationToken ct = default) => Inner.ListKeysAsync(keyPrefix, ct);
        public Reeve.PluginAbstractions.ObjectStorage.ObjectStorageLimits Limits => Inner.Limits;
    }

    private static void SetEmptyBridge(MatterStateHarness harness)
    {
        harness.Adapter.SetClusterForEndpoint(0, MatterClusterMapper.ClusterDescriptor, RootWithOneChild);
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterDescriptor, EmptyAggregatorChild);
    }

    private static string Subject(ulong nodeId) => "matter-node:" + nodeId.ToString(CultureInfo.InvariantCulture);

    private static string?[] RaisedSubjects(MatterStateHarness harness) =>
        harness.IssueRegistry.ReceivedCalls()
            .Where(call => call.GetMethodInfo().Name == nameof(IPluginIssueRegistry.RaiseIssueAsync))
            .Select(call => call.GetArguments()[0])
            .OfType<IssueReport>()
            .Where(report => report.Code == NoDeviceIssueCode)
            .Select(report => report.Subject)
            .ToArray();

    private static Task DeliverNoAddressAsync(MatterStateHarness harness, ulong nodeId)
    {
        var evt = new MatterNodeReachabilityEvent(
            new[] { new MatterNodeReachability(nodeId, AddressCount: 0, IsReachable: false, IsResolving: true, TimeOfflineMs: 60_000) },
            Timestamp: DateTimeOffset.UtcNow);
        return harness.Plugin.IngestAdapterDataFrameAsync(
            MatterAdapterSessionFrames.DataKinds.NodeReachability,
            JsonSerializer.Serialize(evt, MatterAdapterSessionFrames.PayloadOptions));
    }

    private static async Task AssertRaisedFor(MatterStateHarness harness, ulong nodeId) =>
        await harness.IssueRegistry.Received(1).RaiseIssueAsync(
            Arg.Is<IssueReport>(report =>
                report.Code == NoDeviceIssueCode && report.Subject == Subject(nodeId) && report.Message.Contains(nodeId.ToString())),
            Arg.Any<CancellationToken>());
}
