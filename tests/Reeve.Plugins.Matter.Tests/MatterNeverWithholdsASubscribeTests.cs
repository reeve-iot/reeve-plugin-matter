using System.Linq;
using AwesomeAssertions;
using Reeve.Matter.Protocol;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterNeverWithholdsASubscribeTests
{
    private const string ProcessA = "00000002-0000-4000-8000-000000000002";
    private const string StartedAt = "2026-01-01T00:00:00Z";

    private static void ConfigureOnOffLight(FakeMatterAdapter adapter)
    {
        adapter.SetCluster(MatterClusterMapper.ClusterDescriptor, """{"0":[{"0":256,"1":2}],"1":[6,29]}""");
        adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");
    }

    private static string StartedFrame(string processId) =>
        $$"""{"processId":"{{processId}}","version":"1.0.0","startedAtUtc":"{{StartedAt}}"}""";

    private static async Task AwaitAsync(Task? t)
    {
        t.Should().NotBeNull();
        var done = await Task.WhenAny(t!, Task.Delay(TimeSpan.FromSeconds(10)));
        done.Should().BeSameAs(t, "the launched re-emit must complete promptly with the immediate test backoff");
        await t!;
    }

    private static async Task<MatterStateHarness> AfterOnePassAsync(ulong nodeId, string processId)
    {
        var harness = MatterStateHarness.CreateWithSink(new CapturingDeviceEventSink());
        ConfigureOnOffLight(harness.Adapter);
        MatterPluginTestSeam.SetSessionReEmitBackoff(harness.Plugin, (_, _) => Task.CompletedTask);

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.FabricStore.SaveNodeAsync(node, CancellationToken.None);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Lamp", CancellationToken.None);

        MatterPluginTestSeam.SimulatePollCommandPlaneDown(harness.Plugin);
        await harness.Plugin.IngestAdapterDataFrameAsync(
            MatterAdapterSessionFrames.DataKinds.AdapterStarted, StartedFrame(processId));
        await AwaitAsync(harness.Plugin.LastSessionEstablishedReEmit);

        harness.Adapter.SubscribeRequests.Should().Contain(r => r.NodeId == nodeId,
            "the first pass must have subscribed, or this test is measuring the wrong thing");
        harness.Adapter.SubscribeRequests.Clear();
        return harness;
    }

    [Fact]
    public async Task ASecondReconnectSignalForTheSameAdapterProcess_StillSubscribes()
    {
        var harness = await AfterOnePassAsync(940UL, ProcessA);
        var covered = harness.Plugin.LastSessionEstablishedReEmit;

        MatterPluginTestSeam.SimulatePollCommandPlaneDown(harness.Plugin);
        MatterPluginTestSeam.SimulatePollCommandPlaneReachable(harness.Plugin);

        harness.Plugin.LastSessionEstablishedReEmit.Should().NotBeSameAs(covered,
            "a past pass is not evidence about the present. The adapter may have refused every one of its "
            + "subscribes, or the device may have dropped the subscription since — and the plugin cannot tell "
            + "from a record it wrote itself");
        await AwaitAsync(harness.Plugin.LastSessionEstablishedReEmit);
        harness.Adapter.SubscribeRequests.Should().Contain(r => r.NodeId == 940UL,
            "a reconnect starts a new session, and a subscribe from the old one proves nothing about it; "
            + "withholding it costs the node its push");
    }

    [Fact]
    public async Task AFreshInstance_OverTheSameAdapterProcess_StillSubscribes()
    {
        var first = await AfterOnePassAsync(941UL, ProcessA);

        var restarted = MatterStateHarness.RestartOver(first, new CapturingDeviceEventSink());
        MatterPluginTestSeam.SetSessionReEmitBackoff(restarted.Plugin, (_, _) => Task.CompletedTask);
        await restarted.Plugin.IngestAdapterDataFrameAsync(
            MatterAdapterSessionFrames.DataKinds.AdapterStarted, StartedFrame(ProcessA));
        await AwaitAsync(restarted.Plugin.LastSessionEstablishedReEmit);

        restarted.Adapter.SubscribeRequests.Should().Contain(r => r.NodeId == 941UL,
            "nothing a previous instance recorded can prove this node is subscribed now, and the cost of being "
            + "wrong is asymmetric: a spare subscribe leaves one replaced subscription on the device until its next "
            + "report, a withheld one is a silent node");
    }

    [Fact]
    public async Task TheDrainedReconnectLatch_StillSubscribes()
    {
        var harness = await AfterOnePassAsync(942UL, ProcessA);

        MatterPluginTestSeam.StartNewAdapterSession(harness.Plugin);
        MatterPluginTestSeam.SetPendingReconnectReEmit(harness.Plugin, true);
        var epoch = MatterPluginTestSeam.SessionEpoch(harness.Plugin);
        await MatterPluginTestSeam.RunSessionEstablishedReEmit(harness.Plugin, epoch, CancellationToken.None);
        await AwaitAsync(harness.Plugin.LastSessionEstablishedReEmit);

        MatterPluginTestSeam.PendingReconnectReEmit(harness.Plugin).Should().BeFalse(
            "the latch must still be consumed either way — leaving it set would replay it against an unrelated pass");
        harness.Adapter.SubscribeRequests.Should().Contain(r => r.NodeId == 942UL,
            "the latch stands for a reconnect seen during a pass, and a reconnect starts a new session that holds none "
            + "of the earlier subscriptions");
    }

    [Fact]
    public async Task AnIcdCheckin_StillResubscribes()
    {
        var harness = MatterStateHarness.CreateWithSink(new CapturingDeviceEventSink());
        const ulong nodeId = 943UL;
        ConfigureOnOffLight(harness.Adapter);
        MatterPluginTestSeam.SetSessionReEmitBackoff(harness.Plugin, (_, _) => Task.CompletedTask);

        var node = harness.MakeNode(nodeId) with { IsIcd = true };
        await harness.Plugin.FabricStore.SaveNodeAsync(node, CancellationToken.None);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Button", CancellationToken.None);
        await harness.Plugin.IngestAdapterDataFrameAsync(
            MatterAdapterSessionFrames.DataKinds.AdapterStarted, StartedFrame(ProcessA));
        await AwaitAsync(harness.Plugin.LastSessionEstablishedReEmit);
        harness.Adapter.SubscribeRequests.Clear();

        await harness.Plugin.IngestAdapterDataFrameAsync(
            MatterAdapterSessionFrames.DataKinds.IcdCheckin,
            $$"""{"correlationId":"00000000-0000-0000-0000-000000000000","nodeId":{{nodeId}},"icdCounter":1,"timestamp":"2026-08-23T08:50:00Z"}""");

        harness.Adapter.SubscribeRequests.Should().Contain(r => r.NodeId == nodeId);
    }

    [Fact]
    public async Task ASecondPassOnOneEpoch_IsStillDropped_BecauseTheFirstIsCoveringTheSameNodes()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 944UL;
        ConfigureOnOffLight(harness.Adapter);

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.FabricStore.SaveNodeAsync(node, CancellationToken.None);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Lamp", CancellationToken.None);
        harness.Adapter.SubscribeRequests.Clear();

        var epoch = MatterPluginTestSeam.StartNewAdapterSession(harness.Plugin);
        Task? second = null;
        var launched = false;
        harness.Adapter.OnCommand = _ =>
        {
            if (launched) return;
            launched = true;
            second = harness.Plugin.ReEmitDiscoveryForStoredNodesAsync(epoch, CancellationToken.None);
        };
        await harness.Plugin.ReEmitDiscoveryForStoredNodesAsync(epoch, CancellationToken.None);
        harness.Adapter.OnCommand = null;
        second.Should().NotBeNull("the arrangement depends on the first pass issuing an adapter op");
        await second!;

        harness.Adapter.SubscribeRequests.Count(r => r.NodeId == nodeId).Should().Be(1,
            "dropping a pass while another walks the same list withholds nothing");
    }
}
