using System.Text.Json;
using AwesomeAssertions;
using Reeve.Adapters.Protocol;
using Reeve.Contracts.Devices.Canonical;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterReconnectFreshReadTests
{
    private const string Process = "00000002-0000-4000-8000-000000000001";
    private const string OtherProcess = "00000002-0000-4000-8000-000000000003";

    private static string StartedFrame(string processId = Process) =>
        $$"""{"processId":"{{processId}}","version":"1.0.0","startedAtUtc":"2026-01-01T00:00:00Z"}""";

    private static StoredNode Lamp(MatterStateHarness harness, ulong nodeId, bool icd = false) =>
        harness.MakeNode(nodeId) with
        {
            Endpoints = new ushort[] { 1 },
            IsIcd = icd,
            UniqueId = $"lamp-{nodeId}",
            EndpointInterviews = new[]
            {
                new StoredEndpointInterview(
                    EndpointId: 1,
                    DeviceTypes: new uint[] { 0x0100 },
                    ServerList: new uint[] { MatterClusterMapper.ClusterOnOff, MatterClusterMapper.ClusterDescriptor }),
            },
        };

    private static async Task AwaitAsync(Task? pass)
    {
        pass.Should().NotBeNull();
        var done = await Task.WhenAny(pass!, Task.Delay(TimeSpan.FromSeconds(10)));
        done.Should().BeSameAs(pass, "the launched re-emit must complete promptly with the immediate test backoff");
        await pass!;
    }

    private static async Task<MatterStateHarness> RunningLampAsync(ulong nodeId, bool icd = false)
    {
        var harness = MatterStateHarness.CreateWithManualTime();
        harness.Adapter.Ownership = WorkloadSessionOwnership.Local;
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterOnOff, """{"0": true}""");
        MatterPluginTestSeam.SetSessionReEmitBackoff(harness.Plugin, (_, _) => Task.CompletedTask);
        await harness.Plugin.FabricStore.SaveNodeAsync(Lamp(harness, nodeId, icd), CancellationToken.None);
        await harness.DeliverSubscribeEventAsync(nodeId, 1, MatterClusterMapper.ClusterOnOff, 0, "true");
        MatterPluginTestSeam.SetStoredNodesInterviewed(harness.Plugin, true);
        return harness;
    }

    private static async Task ConnectAsync(MatterStateHarness harness, string processId = Process)
    {
        await harness.Plugin.IngestAdapterDataFrameAsync(
            MatterAdapterSessionFrames.DataKinds.AdapterStarted, StartedFrame(processId));
        await AwaitAsync(harness.Plugin.LastSessionEstablishedReEmit);
    }


    private static async Task CheckInAsync(MatterStateHarness harness, ulong nodeId)
    {
        var evt = new MatterIcdCheckinEvent(Guid.Empty, nodeId, 1u, DateTimeOffset.UtcNow);
        var payload = JsonSerializer.Serialize(evt, MatterAdapterSessionFrames.PayloadOptions);
        await harness.Plugin.IngestAdapterDataFrameAsync(MatterAdapterSessionFrames.DataKinds.IcdCheckin, payload);
    }

    private static ValueTask ObserveStartedAsync(MatterStateHarness harness, string processId) =>
        harness.Plugin.ObserveAsync(
            new AdapterObservation(
                new WorkloadInstanceRef(Guid.Parse("11111111-2222-3333-4444-555555555555"), MatterPlugin.AdapterWorkloadId),
                SessionId: Guid.Empty, Sequence: 1, FrameKind: MatterAdapterSessionFrames.DataKinds.AdapterStarted,
                PayloadJson: StartedFrame(processId), MessageId: "m1", ReceivedAtUtc: DateTimeOffset.UtcNow),
            CancellationToken.None);

    private static void Forget(MatterStateHarness harness)
    {
        harness.Sink.Discovered.Clear();
        harness.Sink.TypedStates.Clear();
        harness.Sink.RawStates.Clear();
        harness.Sink.AvailabilityChanges.Clear();
        harness.Adapter.ReadRequests.Clear();
        harness.Adapter.SubscribeRequests.Clear();
    }

    private static bool? LastSwitchIsOn(MatterStateHarness harness, string sourceId) =>
        harness.Sink.TypedStates.LastOrDefault(s => s.SourceId == sourceId).State switch
        {
            LightDevice light => light.IsOn,
            SwitchDevice sw => sw.Channels[0].IsOn,
            _ => null,
        };

    [Fact]
    public async Task TheFirstAdapterStarted_ReadsTheDevicesBeforeDescribingThem()
    {
        var harness = await RunningLampAsync(950UL);
        Forget(harness);

        await ConnectAsync(harness);

        harness.Adapter.ReadRequests.Should().Contain(r => r.NodeId == 950UL,
            "a plugin object that has seen no start owes every device a read, whatever it remembers");
        harness.Sink.Discovered.Should().Contain(d => d.SourceId == "950:1");
        harness.Sink.TypedStates.Last(s => s.SourceId == "950:1").State.Online.Should().BeTrue();
        harness.Adapter.SubscribeRequests.Count(r => r.NodeId == 950UL).Should().Be(1);
    }

    [Fact]
    public async Task TheFirstAdapterStarted_DoesNotDescribeADeviceThatAnswersNothing()
    {
        var harness = await RunningLampAsync(959UL);
        harness.Adapter.ClearClusters();
        Forget(harness);

        await ConnectAsync(harness);

        harness.Sink.Discovered.Should().NotContain(d => d.SourceId == "959:1",
            "a description is an Online claim for the host, and nothing in this session vouches for the lamp");
        harness.Sink.TypedStates.Should().NotContain(s => s.SourceId == "959:1" && s.State.Online);
        harness.Adapter.SubscribeRequests.Should().Contain(r => r.NodeId == 959UL);
    }

    [Fact]
    public async Task EveryLaterAdapterStarted_ReadsEveryDeviceAgainAndReportsWhatTheAdapterSays_OverThreeOutages()
    {
        var harness = await RunningLampAsync(951UL);
        await ConnectAsync(harness);

        for (var outage = 1; outage <= 3; outage++)
        {
            var onNow = outage % 2 == 1 ? "false" : "true";
            harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterOnOff, $$"""{"0": {{onNow}}}""");
            harness.Time!.Advance(TimeSpan.FromSeconds(20));
            Forget(harness);
            var before = harness.Plugin.LastSessionEstablishedReEmit;

            await ConnectAsync(harness);

            harness.Plugin.LastSessionEstablishedReEmit.Should().NotBeSameAs(before,
                $"outage {outage}: the same process announcing itself again is a reconnect, not a re-delivery");
            harness.Adapter.ReadRequests.Should().Contain(r => r.NodeId == 951UL,
                $"outage {outage}: the answer comes from the device, not from what the plugin remembers");
            LastSwitchIsOn(harness, "951:1").Should().Be(onNow == "true",
                $"outage {outage}: the report carries what the device says now, though its last report was unchanged");
            harness.Sink.TypedStates.Last(s => s.SourceId == "951:1").State.Online.Should().BeTrue();
            harness.Sink.Discovered.Should().Contain(d => d.SourceId == "951:1", $"outage {outage}");
            harness.Adapter.SubscribeRequests.Count(r => r.NodeId == 951UL).Should().Be(1,
                $"outage {outage}: the fresh read must not add a poll-style subscribe to the pass's own");
        }
    }

    [Fact]
    public async Task AReconnectToANewProcess_AlsoReadsEveryDeviceAgain()
    {
        var harness = await RunningLampAsync(952UL);
        await ConnectAsync(harness);
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterOnOff, """{"0": false}""");
        Forget(harness);

        await ConnectAsync(harness, OtherProcess);

        harness.Adapter.ReadRequests.Should().Contain(r => r.NodeId == 952UL);
        LastSwitchIsOn(harness, "952:1").Should().BeFalse();
    }

    [Fact]
    public async Task ADeviceThatAnswersNothingAfterAReconnect_IsReportedOffline_NeverOnline()
    {
        var harness = await RunningLampAsync(953UL);
        await ConnectAsync(harness);
        harness.Adapter.ClearClusters();
        Forget(harness);

        await ConnectAsync(harness);

        harness.Sink.TypedStates.Should().Contain(s => s.SourceId == "953:1" && !s.State.Online,
            "a mains device that cannot be read is something the plugin truly knows: it is not reachable");
        harness.Sink.TypedStates.Should().NotContain(s => s.SourceId == "953:1" && s.State.Online);
        harness.Sink.Discovered.Should().NotContain(d => d.SourceId == "953:1",
            "re-publishing a descriptor from memory would put back the Online the read just refuted");
        harness.Adapter.SubscribeRequests.Should().Contain(r => r.NodeId == 953UL,
            "the subscription is still re-issued, or the device is silent once it returns");
    }

    [Fact]
    public async Task ASleepyDeviceThatCannotBeReadAfterAReconnect_IsHeldBack_UntilItChecksIn()
    {
        var harness = await RunningLampAsync(954UL, icd: true);
        await ConnectAsync(harness);
        harness.Adapter.ClearClusters();
        Forget(harness);

        await ConnectAsync(harness);

        harness.Sink.Discovered.Should().NotContain(d => d.SourceId == "954:1",
            "a description is an Online claim for the host, and the sleeper has not spoken in this session");
        harness.Sink.TypedStates.Should().NotContain(s => s.SourceId == "954:1",
            "neither Online (nothing vouched for it) nor Offline (it is asleep) is a true claim");
        harness.Sink.AvailabilityChanges.Should().BeEmpty();
        harness.Adapter.SubscribeRequests.Should().Contain(r => r.NodeId == 954UL, "its report must reach us when it wakes");

        harness.Time!.Advance(TimeSpan.FromSeconds(45));
        await harness.Plugin.PollOnceAsync(CancellationToken.None);
        harness.Sink.TypedStates.Should().NotContain(s => s.SourceId == "954:1" && s.State.Online,
            "a poll tick must not turn the sleeper's silence into an Online report");

        await CheckInAsync(harness, 954UL);
        harness.Time!.Advance(TimeSpan.FromSeconds(45));
        await harness.Plugin.PollOnceAsync(CancellationToken.None);

        harness.Sink.TypedStates.Should().Contain(s => s.SourceId == "954:1" && s.State.Online,
            "the check-in is the evidence the sleeper was missing");
    }

    [Fact]
    public async Task ADeadDeviceFoundByTheReconnectPass_IsNotReportedOnlineByTheTicksThatFollow()
    {
        var harness = await RunningLampAsync(956UL);
        await ConnectAsync(harness);
        harness.Adapter.ClearClusters();
        Forget(harness);

        await ConnectAsync(harness);
        harness.Sink.TypedStates.Should().Contain(s => s.SourceId == "956:1" && !s.State.Online);

        for (var tick = 1; tick <= 6; tick++)
        {
            harness.Time!.Advance(TimeSpan.FromSeconds(45));
            await harness.Plugin.PollOnceAsync(CancellationToken.None);
        }

        harness.Sink.TypedStates.Should().NotContain(s => s.SourceId == "956:1" && s.State.Online,
            "evidence from before the outage must not outvote the read that found the lamp dead");
        harness.Sink.Discovered.Should().NotContain(d => d.SourceId == "956:1");
    }

    [Fact]
    public async Task ADeviceTheBackoffHoldsOffline_IsNotDescribedByALaterPassThatDidNotRead()
    {
        var harness = await RunningLampAsync(957UL);
        await ConnectAsync(harness);
        harness.Adapter.ClearClusters();
        Forget(harness);

        await ObserveStartedAsync(harness, OtherProcess);
        await harness.Plugin.PollOnceAsync(CancellationToken.None);
        harness.Sink.TypedStates.Should().Contain(s => s.SourceId == "957:1" && !s.State.Online);
        harness.Adapter.ReadRequests.Clear();

        await harness.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);

        harness.Sink.Discovered.Should().NotContain(d => d.SourceId == "957:1",
            "the pass is not the one that read the lamp, but the lamp is dead all the same");
        harness.Sink.TypedStates.Should().NotContain(s => s.SourceId == "957:1" && s.State.Online);
        harness.Adapter.SubscribeRequests.Should().Contain(r => r.NodeId == 957UL);
    }

    [Fact]
    public async Task ADeviceOfflineAfterAReconnect_ComesBackOnlineWhenItAnswersLater()
    {
        var harness = await RunningLampAsync(960UL);
        await ConnectAsync(harness);
        harness.Adapter.ClearClusters();
        Forget(harness);
        await ConnectAsync(harness);
        harness.Sink.TypedStates.Should().NotContain(s => s.SourceId == "960:1" && s.State.Online);

        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterOnOff, """{"0": true}""");
        harness.Time!.Advance(TimeSpan.FromMinutes(3));
        await harness.Plugin.PollOnceAsync(CancellationToken.None);

        harness.Sink.TypedStates.Should().Contain(s => s.SourceId == "960:1" && s.State.Online,
            "the backoff lapses and the next read finds the lamp");
    }

    [Fact]
    public async Task APollTickWhileTheOwnershipIsUnknown_DoesNotReportFromMemory()
    {
        var harness = await RunningLampAsync(961UL);
        await ConnectAsync(harness);
        harness.Adapter.ClearClusters();
        harness.Adapter.Ownership = WorkloadSessionOwnership.Unknown;
        harness.Time!.Advance(TimeSpan.FromSeconds(100));
        Forget(harness);

        await harness.Plugin.PollOnceAsync(CancellationToken.None);

        harness.Sink.TypedStates.Should().NotContain(s => s.SourceId == "961:1" && s.State.Online,
            "an ownership the host could not answer is not a session that vouches for what is remembered");
    }

    [Fact]
    public async Task APollReadWhileTheOwnershipIsUnknown_IsEvidenceAndReportsTheDevice()
    {
        var harness = await RunningLampAsync(962UL);
        await ConnectAsync(harness);
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterOnOff, """{"0": false}""");
        harness.Adapter.Ownership = WorkloadSessionOwnership.Unknown;
        harness.Time!.Advance(TimeSpan.FromSeconds(100));
        Forget(harness);

        await harness.Plugin.PollOnceAsync(CancellationToken.None);

        harness.Adapter.ReadRequests.Should().Contain(r => r.NodeId == 962UL);
        LastSwitchIsOn(harness, "962:1").Should().BeFalse();
        harness.Sink.TypedStates.Last(s => s.SourceId == "962:1").State.Online.Should().BeTrue();
    }

    [Fact]
    public async Task ADevicePaidForByTheReconnectPass_IsNotReadAgainByTheNextPoll()
    {
        var harness = await RunningLampAsync(955UL);
        await ConnectAsync(harness);
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterOnOff, """{"0": false}""");
        Forget(harness);

        await ConnectAsync(harness);
        var firstReads = harness.Adapter.ReadRequests.Count;
        firstReads.Should().BeGreaterThan(0);
        await harness.DeliverSubscribeEventAsync(955UL, 1, MatterClusterMapper.ClusterOnOff, 0, "false");
        harness.Time!.Advance(TimeSpan.FromSeconds(10));
        await harness.Plugin.PollOnceAsync(CancellationToken.None);

        harness.Adapter.ReadRequests.Count.Should().Be(firstReads,
            "the poll right after must not repeat the read the reconnect pass just made");
    }
}
