using AwesomeAssertions;
using Reeve.Matter.Protocol;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterAdapterRestartClearsPushFreshnessTests
{
    private const ulong Lamp = 0x1166UL;
    private const string ProcessA = "00000002-0000-4000-8000-000000000002";
    private const string ProcessB = "00000002-0000-4000-8000-000000000004";

    private static string StartedFrame(string processId) =>
        $$"""{"processId":"{{processId}}","version":"1.0.0","startedAtUtc":"2026-01-01T00:00:00Z"}""";

    private static async Task AwaitAsync(Task? t)
    {
        if (t is null) return;
        var done = await Task.WhenAny(t, Task.Delay(TimeSpan.FromSeconds(10)));
        done.Should().BeSameAs(t, "the launched re-emit must complete promptly with the immediate test backoff");
        await t;
    }

    private static async Task<MatterStateHarness> AfterAdapterAnnounced(string processId)
    {
        var harness = MatterStateHarness.CreateWithTime();
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": false}""");
        MatterPluginTestSeam.SetSessionReEmitBackoff(harness.Plugin, (_, _) => Task.CompletedTask);

        var node = harness.MakeNode(Lamp);
        await harness.Plugin.FabricStore.SaveNodeAsync(node, CancellationToken.None);
        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None);

        await harness.DeliverSubscribeEventAsync(Lamp, 1, MatterClusterMapper.ClusterOnOff, 0, "true");

        await harness.Plugin.IngestAdapterDataFrameAsync(
            MatterAdapterSessionFrames.DataKinds.AdapterStarted, StartedFrame(processId));
        await AwaitAsync(harness.Plugin.LastSessionEstablishedReEmit);

        harness.Adapter.SubscribeRequests.Clear();
        return harness;
    }

    [Fact]
    public async Task AfterAnAdapterRestart_ThePollLoopStillResubscribes()
    {
        var harness = await AfterAdapterAnnounced(ProcessA);
        var node = harness.MakeNode(Lamp);

        harness.Time!.Advance(TimeSpan.FromMinutes(1));
        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None, skipIfFresh: true);
        harness.Adapter.SubscribeRequests.Should().BeEmpty(
            "the sweep subscribed the node on the new process a minute ago; a second subscribe now would replace "
            + "that subscription and leave the replaced one on the device until its next report");

        harness.Time.Advance(TimeSpan.FromMinutes(5));
        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None, skipIfFresh: true);

        harness.Adapter.SubscribeRequests.Should().Contain(r => r.NodeId == Lamp,
            "a new adapter process holds no subscriptions — the plugin logs exactly that — so a stamp left "
            + "by the dead process is not evidence about this one, and deferring to it is what left the "
            + "fabric with no push and no backstop");
    }

    [Fact]
    public async Task ANodePushingAfterTheRestart_IsLeftAlone()
    {
        var harness = await AfterAdapterAnnounced(ProcessA);
        var node = harness.MakeNode(Lamp);

        await harness.DeliverSubscribeEventAsync(Lamp, 1, MatterClusterMapper.ClusterOnOff, 0, "false");
        harness.Adapter.SubscribeRequests.Clear();

        harness.Time!.Advance(TimeSpan.FromMinutes(1));
        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None, skipIfFresh: true);

        harness.Adapter.SubscribeRequests.Should().BeEmpty(
            "the clear means 'prove it again', not 'assume the worst forever' — and a successful sweep proves "
            + "it within seconds by delivering its priming report");
    }

    [Fact]
    public async Task ARepeatedAnnouncementOfTheSameProcess_DiscardsFreshness_UntilTheNodeReportsAgain()
    {
        var harness = await AfterAdapterAnnounced(ProcessA);
        var node = harness.MakeNode(Lamp);

        await harness.DeliverSubscribeEventAsync(Lamp, 1, MatterClusterMapper.ClusterOnOff, 0, "true");
        await harness.Plugin.IngestAdapterDataFrameAsync(
            MatterAdapterSessionFrames.DataKinds.AdapterStarted, StartedFrame(ProcessA));
        await AwaitAsync(harness.Plugin.LastSessionEstablishedReEmit);
        harness.Adapter.SubscribeRequests.Clear();

        harness.Time!.Advance(TimeSpan.FromMinutes(6));
        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None, skipIfFresh: true);
        harness.Adapter.SubscribeRequests.Should().NotBeEmpty(
            "nothing reported since the node connected again proves the subscription");

        harness.Adapter.SubscribeRequests.Clear();
        harness.Time.Advance(TimeSpan.FromMinutes(5));
        await harness.DeliverSubscribeEventAsync(Lamp, 1, MatterClusterMapper.ClusterOnOff, 0, "false");
        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None, skipIfFresh: true);
        harness.Adapter.SubscribeRequests.Should().BeEmpty("a report since the start proves the subscription again");
    }

    [Fact]
    public async Task ANodeThePollLoopJustResubscribed_WaitsOutItsThrottleAndThenSubscribes()
    {
        var harness = MatterStateHarness.CreateWithTime();
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": false}""");
        MatterPluginTestSeam.SetSessionReEmitBackoff(harness.Plugin, (_, _) => Task.CompletedTask);

        var node = harness.MakeNode(Lamp);
        await harness.Plugin.FabricStore.SaveNodeAsync(node, CancellationToken.None);
        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None);

        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None, skipIfFresh: true);
        harness.Adapter.SubscribeRequests.Should().Contain(r => r.NodeId == Lamp,
            "the arrangement depends on the poll loop actually having resubscribed");

        await harness.DeliverSubscribeEventAsync(Lamp, 1, MatterClusterMapper.ClusterOnOff, 0, "true");
        harness.Time!.Advance(TimeSpan.FromMinutes(1));
        await harness.Plugin.IngestAdapterDataFrameAsync(
            MatterAdapterSessionFrames.DataKinds.AdapterStarted, StartedFrame(ProcessB));
        await AwaitAsync(harness.Plugin.LastSessionEstablishedReEmit);
        harness.Adapter.SubscribeRequests.Clear();

        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None, skipIfFresh: true);
        harness.Adapter.SubscribeRequests.Should().BeEmpty(
            "one minute into a five-minute budget — clearing this too would let the poll fire a second "
            + "subscribe per node straight after the sweep's");

        harness.Time.Advance(TimeSpan.FromMinutes(5));
        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None, skipIfFresh: true);
        harness.Adapter.SubscribeRequests.Should().Contain(r => r.NodeId == Lamp,
            "a delay, not a block: once the budget is spent the backstop runs, which is the whole point of "
            + "not deferring to the dead process's freshness stamp");
    }

    [Fact]
    public async Task ASecondRestart_ClearsFreshnessAgain()
    {
        var harness = await AfterAdapterAnnounced(ProcessA);
        var node = harness.MakeNode(Lamp);

        await harness.DeliverSubscribeEventAsync(Lamp, 1, MatterClusterMapper.ClusterOnOff, 0, "true");
        await harness.Plugin.IngestAdapterDataFrameAsync(
            MatterAdapterSessionFrames.DataKinds.AdapterStarted, StartedFrame(ProcessB));
        await AwaitAsync(harness.Plugin.LastSessionEstablishedReEmit);
        harness.Adapter.SubscribeRequests.Clear();

        harness.Time!.Advance(TimeSpan.FromMinutes(6));
        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None, skipIfFresh: true);

        harness.Adapter.SubscribeRequests.Should().Contain(r => r.NodeId == Lamp);
    }
}
