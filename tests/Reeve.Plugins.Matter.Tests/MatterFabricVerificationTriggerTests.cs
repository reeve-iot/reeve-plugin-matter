using System.Text.Json;
using AwesomeAssertions;
using NSubstitute;
using Reeve.Adapters.Protocol;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;
using Reeve.PluginAbstractions.Repairs;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterFabricVerificationTriggerTests
{
    private const ulong StoredNode = 0x42;
    private const uint BasicInformation = 0x0028;

    private static async Task<(MatterStateHarness Harness, Recorder Recorder)> ArrangeAsync(
        Func<WorkloadSessionOwnership>? ownership = null, bool storeFabric = true)
    {
        var harness = MatterStateHarness.Create();
        if (storeFabric)
        {
            await harness.FabricStore().SaveFabricAsync(
                new StoredFabric(Guid.NewGuid(), "home", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));
        }
        await harness.Plugin.FabricStore.SaveNodeAsync(harness.MakeNode(StoredNode));
        harness.Adapter.SetCluster(BasicInformation, """{"2":4660}""");
        var recorder = new Recorder(harness.Adapter);
        MatterPluginTestSeam.InjectAutoResponder(harness.Plugin, recorder.Respond, ownership);
        MatterPluginTestSeam.AwaitSessionAnnouncement(harness.Plugin);
        return (harness, recorder);
    }

    private static Task FrameAsync(MatterStateHarness harness, string kind, object payload) =>
        harness.Plugin.IngestAdapterDataFrameAsync(kind, JsonSerializer.Serialize(payload, MatterAdapterSessionFrames.PayloadOptions));

    private static MatterThreadStatusEvent Thread(bool online) =>
        new(online, "Home", null, DateTimeOffset.UtcNow) { Source = MatterThreadSources.BorderRouter, Transport = "rest" };

    private static MatterAdapterStartedEvent Started(string process) => new(process, "1.0.0", DateTimeOffset.UtcNow);

    private static async Task SettledAsync(MatterPlugin plugin)
    {
        for (var i = 0; i < 200 && plugin.LastFabricVerification is { IsCompleted: false }; i++) await Task.Delay(10);
        if (plugin.LastFabricVerification is { } dispatch) await dispatch;
    }

    [Fact]
    public async Task Frames_before_the_adapter_announces_itself_verify_nothing_and_the_announcement_verifies_once()
    {
        var (harness, recorder) = await ArrangeAsync();

        await FrameAsync(harness, MatterAdapterSessionFrames.DataKinds.ThreadStatus, Thread(online: false));
        await FrameAsync(harness, MatterAdapterSessionFrames.DataKinds.ThreadStatus, Thread(online: false));
        await SettledAsync(harness.Plugin);
        recorder.Verifications.Should().Be(0);

        await FrameAsync(harness, MatterAdapterSessionFrames.DataKinds.AdapterStarted, Started("p-1"));
        await SettledAsync(harness.Plugin);

        recorder.Verifications.Should().Be(1);
    }

    [Fact]
    public async Task A_Thread_border_router_coming_online_is_not_a_reason_to_verify_again()
    {
        var (harness, recorder) = await ArrangeAsync();
        await FrameAsync(harness, MatterAdapterSessionFrames.DataKinds.AdapterStarted, Started("p-1"));
        await SettledAsync(harness.Plugin);

        await FrameAsync(harness, MatterAdapterSessionFrames.DataKinds.ThreadStatus, Thread(online: true));
        await SettledAsync(harness.Plugin);

        recorder.Verifications.Should().Be(1);
    }

    [Fact]
    public async Task Every_new_adapter_process_is_verified_and_a_redelivered_announcement_is_not()
    {
        var (harness, recorder) = await ArrangeAsync();
        await FrameAsync(harness, MatterAdapterSessionFrames.DataKinds.AdapterStarted, Started("p-1"));
        await SettledAsync(harness.Plugin);
        await FrameAsync(harness, MatterAdapterSessionFrames.DataKinds.AdapterStarted, Started("p-1"));
        await SettledAsync(harness.Plugin);
        await FrameAsync(harness, MatterAdapterSessionFrames.DataKinds.AdapterStarted, Started("p-2"));
        await SettledAsync(harness.Plugin);

        recorder.Verifications.Should().Be(2, "p-1 once, p-2 once");
    }

    [Fact]
    public async Task With_no_fabric_stored_nothing_is_verified()
    {
        var (harness, recorder) = await ArrangeAsync(storeFabric: false);

        await FrameAsync(harness, MatterAdapterSessionFrames.DataKinds.AdapterStarted, Started("p-1"));
        await SettledAsync(harness.Plugin);

        recorder.Verifications.Should().Be(0);
    }

    [Fact]
    public async Task A_new_adapter_process_repushes_the_stored_dataset_before_verifying()
    {
        var (harness, _) = await ArrangeAsync();
        const string dataset = "000300000F020801020304050607080510000102030405060708090A0B0C0D0E0F03044E657374";
        var store = new MatterImportedThreadNetworkStore(harness.InstanceId, harness.Storage,
            harness.Host.DataProtector, NullLogger.Instance);
        await store.WriteAsync(new MatterImportedThreadNetwork(dataset, DateTimeOffset.UtcNow, "phone", null,
            "Nest", "0102030405060708"), CancellationToken.None);
        var order = new List<string>();
        MatterPluginTestSeam.InjectAutoResponder(harness.Plugin, command =>
        {
            lock (order)
            {
                if (command.CommandKind == MatterAdapterSessionFrames.CommandKinds.SetThreadNetwork)
                {
                    order.Add(MatterAdapterSessionFrames.CommandKinds.SetThreadNetwork);
                    var request = MatterAdapterSessionFrames.ReadPayload(command.PayloadJson, MatterProtocolJson.Default.MatterSetThreadNetworkRequest)!;
                    request.OperationalDatasetTlv.Should().Be(dataset);
                    return TestWire.Serialize(new MatterSetThreadNetworkResponse(command.CorrelationId, true));
                }
                if (command.CommandKind == MatterAdapterSessionFrames.CommandKinds.ClusterRead)
                    order.Add(MatterAdapterSessionFrames.CommandKinds.ClusterRead);
            }
            return harness.Adapter.Handle(command);
        });
        MatterPluginTestSeam.AwaitSessionAnnouncement(harness.Plugin);

        await FrameAsync(harness, MatterAdapterSessionFrames.DataKinds.AdapterStarted, Started("new-process"));
        await SettledAsync(harness.Plugin);

        order.Should().ContainInOrder(MatterAdapterSessionFrames.CommandKinds.SetThreadNetwork,
            MatterAdapterSessionFrames.CommandKinds.ClusterRead);
    }

    [Fact]
    public async Task A_non_owner_does_not_repush_the_imported_dataset()
    {
        var (harness, _) = await ArrangeAsync();
        const string dataset = "000300000F020801020304050607080510000102030405060708090A0B0C0D0E0F03044E657374";
        var store = new MatterImportedThreadNetworkStore(harness.InstanceId, harness.Storage,
            harness.Host.DataProtector, NullLogger.Instance);
        await store.WriteAsync(new MatterImportedThreadNetwork(dataset, DateTimeOffset.UtcNow, "phone", null,
            "Nest", "0102030405060708"), CancellationToken.None);
        var setNetworkCalls = 0;
        MatterPluginTestSeam.InjectAutoResponder(harness.Plugin, command =>
        {
            if (command.CommandKind == MatterAdapterSessionFrames.CommandKinds.SetThreadNetwork) setNetworkCalls++;
            return null;
        }, () => WorkloadSessionOwnership.Remote);
        MatterPluginTestSeam.AwaitSessionAnnouncement(harness.Plugin);

        var restore = typeof(MatterPlugin).GetMethod("RestoreImportedThreadNetworkAsync",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        await (Task)restore.Invoke(harness.Plugin, [CancellationToken.None])!;

        setNetworkCalls.Should().Be(0);
    }

    [Fact]
    public async Task An_unreadable_import_does_not_skip_verification()
    {
        var (harness, recorder) = await ArrangeAsync();
        var key = MatterFabricStore.PrefixFor(harness.InstanceId) + "thread-network";
        await harness.Storage.PutBytesAsync(key, System.Text.Encoding.UTF8.GetBytes("{bad json"));

        await FrameAsync(harness, MatterAdapterSessionFrames.DataKinds.AdapterStarted, Started("unreadable-import"));
        await SettledAsync(harness.Plugin);

        recorder.Verifications.Should().Be(1);
    }

    [Fact]
    public async Task A_replica_that_does_not_hold_the_session_leaves_the_verification_to_the_one_that_does()
    {
        var ownership = WorkloadSessionOwnership.Remote;
        var (harness, recorder) = await ArrangeAsync(ownership: () => ownership);

        await FrameAsync(harness, MatterAdapterSessionFrames.DataKinds.AdapterStarted, Started("p-1"));
        await SettledAsync(harness.Plugin);
        recorder.Verifications.Should().Be(0);

        ownership = WorkloadSessionOwnership.Local;
        await FrameAsync(harness, MatterAdapterSessionFrames.DataKinds.AdapterStarted, Started("p-2"));
        await SettledAsync(harness.Plugin);
        recorder.Verifications.Should().Be(1);
    }

    [Fact]
    public async Task The_ingest_pump_is_never_held_by_a_verification_waiting_on_the_adapter()
    {
        var gate = new TaskCompletionSource();
        var (harness, _) = await ArrangeAsync();
        MatterPluginTestSeam.InjectAutoResponder(harness.Plugin, command =>
        {
            if (command.CommandKind == MatterAdapterSessionFrames.CommandKinds.ClusterRead) gate.Task.Wait();
            return null;
        });

        try
        {
            var ingest = FrameAsync(harness, MatterAdapterSessionFrames.DataKinds.AdapterStarted, Started("p-1"));

            (await Task.WhenAny(ingest, Task.Delay(TimeSpan.FromSeconds(5)))).Should().BeSameAs(ingest);
        }
        finally
        {
            gate.SetResult();
        }
    }

    private static string NotReady(AdapterCommand command)
    {
        var read = MatterAdapterSessionFrames.ReadPayload(command.PayloadJson, MatterProtocolJson.Default.MatterClusterReadRequest)!;
        return TestWire.Serialize(new MatterClusterReadResponse(
            command.CorrelationId, Success: false, read.NodeId, read.EndpointId, read.ClusterId,
            ErrorCode: WireFixtures.Load("cluster-read-error-codes")["notReady"]!.GetValue<string>(), ErrorMessage: "the Matter controller is not ready yet"));
    }

    [Fact]
    public void The_not_ready_code_the_plugin_reads_is_the_one_the_adapter_fixture_names()
    {
        MatterClusterReadErrorCodes.NotReady.Should().Be(WireFixtures.Load("cluster-read-error-codes")["notReady"]!.GetValue<string>());
    }

    [Fact]
    public void The_peer_unreachable_code_the_plugin_reads_is_the_one_the_adapter_fixture_names()
    {
        MatterClusterReadErrorCodes.PeerUnreachable.Should().Be(WireFixtures.Load("cluster-read-error-codes")["peerUnreachable"]!.GetValue<string>());
    }

    private static Task RaisedAsync(MatterStateHarness harness, int times) =>
        harness.IssueRegistry.Received(times).RaiseIssueAsync(
            "matter_fabric_unverified", Arg.Any<IssueSeverity>(), Arg.Any<string>(),
            Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<IReadOnlyDictionary<string, object?>?>(), Arg.Any<CancellationToken>());

    [Fact]
    public async Task Reads_answered_not_ready_raise_no_issue_and_a_later_real_failure_raises_it()
    {
        var (harness, _) = await ArrangeAsync();
        var ready = false;
        harness.Adapter.ClearClusters();
        MatterPluginTestSeam.InjectAutoResponder(harness.Plugin,
            command => command.CommandKind == MatterAdapterSessionFrames.CommandKinds.ClusterRead && !ready
                ? NotReady(command)
                : harness.Adapter.Handle(command));
        MatterPluginTestSeam.AwaitSessionAnnouncement(harness.Plugin);

        await FrameAsync(harness, MatterAdapterSessionFrames.DataKinds.ThreadStatus, Thread(online: false));
        await FrameAsync(harness, MatterAdapterSessionFrames.DataKinds.AdapterStarted, Started("p-1"));
        await SettledAsync(harness.Plugin);
        await RaisedAsync(harness, 0);
        await harness.IssueRegistry.DidNotReceive().ClearIssueAsync("matter_fabric_unverified", Arg.Any<CancellationToken>());

        ready = true;
        await FrameAsync(harness, MatterAdapterSessionFrames.DataKinds.AdapterStarted, Started("p-2"));
        await SettledAsync(harness.Plugin);
        await RaisedAsync(harness, 1);
    }

    [Fact]
    public async Task A_later_success_clears_the_issue_after_a_not_ready_pass()
    {
        var (harness, _) = await ArrangeAsync();
        var ready = false;
        MatterPluginTestSeam.InjectAutoResponder(harness.Plugin,
            command => command.CommandKind == MatterAdapterSessionFrames.CommandKinds.ClusterRead && !ready
                ? NotReady(command)
                : harness.Adapter.Handle(command));
        MatterPluginTestSeam.AwaitSessionAnnouncement(harness.Plugin);
        await FrameAsync(harness, MatterAdapterSessionFrames.DataKinds.AdapterStarted, Started("p-1"));
        await SettledAsync(harness.Plugin);

        ready = true;
        await FrameAsync(harness, MatterAdapterSessionFrames.DataKinds.AdapterStarted, Started("p-2"));
        await SettledAsync(harness.Plugin);

        await RaisedAsync(harness, 0);
        await harness.IssueRegistry.Received().ClearIssueAsync("matter_fabric_unverified", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Stopping_the_plugin_ends_a_verification_waiting_on_the_adapter()
    {
        var (harness, _) = await ArrangeAsync();
        MatterPluginTestSeam.InjectUnansweringAdapter(harness.Plugin);
        MatterPluginTestSeam.AwaitSessionAnnouncement(harness.Plugin);
        await FrameAsync(harness, MatterAdapterSessionFrames.DataKinds.AdapterStarted, Started("p-1"));
        var verification = harness.Plugin.LastFabricVerification!;

        var stop = harness.Plugin.StopAsync(CancellationToken.None);

        var finished = Task.WhenAll(stop, verification);
        (await Task.WhenAny(finished, Task.Delay(TimeSpan.FromSeconds(6)))).Should().BeSameAs(finished,
            "stopping must cancel the read, not wait out the 8 s probe deadline");
        await RaisedAsync(harness, 0);
    }

    private sealed class Recorder(FakeMatterAdapter adapter)
    {
        private int _verifications;
        public int Verifications => Volatile.Read(ref _verifications);

        public string? Respond(AdapterCommand command)
        {
            if (command.CommandKind == MatterAdapterSessionFrames.CommandKinds.ClusterRead
                && MatterAdapterSessionFrames.ReadPayload(command.PayloadJson, MatterProtocolJson.Default.MatterClusterReadRequest)
                    is { ClusterId: BasicInformation, NodeId: StoredNode })
                Interlocked.Increment(ref _verifications);
            return adapter.Handle(command);
        }
    }
}
