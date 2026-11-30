using AwesomeAssertions;
using Reeve.Matter.Protocol;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterAdapterStartedReSubscribeTests
{
    private const string ProcessA = "00000002-0000-4000-8000-000000000001";
    private const string ProcessB = "00000002-0000-4000-8000-000000000003";

    private static void ConfigureOnOffLight(FakeMatterAdapter adapter)
    {
        adapter.SetCluster(MatterClusterMapper.ClusterDescriptor, """{"0":[{"0":256,"1":2}],"1":[6,29]}""");
        adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");
    }

    private static string StartedFrame(string processId) =>
        $$"""{"processId":"{{processId}}","version":"1.0.0","startedAtUtc":"2026-01-01T00:00:00Z"}""";

    private static async Task AwaitAsync(Task? t)
    {
        t.Should().NotBeNull();
        var done = await Task.WhenAny(t!, Task.Delay(TimeSpan.FromSeconds(10)));
        done.Should().BeSameAs(t, "the launched re-emit must complete promptly with the immediate test backoff");
        await t!;
    }

    [Fact]
    public async Task AdapterStarted_WithNoFailedOpToArmTheEdge_ReissuesTheStoredNodeSubscription()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 910UL;
        ConfigureOnOffLight(harness.Adapter);
        MatterPluginTestSeam.SetSessionReEmitBackoff(harness.Plugin, (_, _) => Task.CompletedTask);

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.FabricStore.SaveNodeAsync(node, CancellationToken.None);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Lamp", CancellationToken.None);

        harness.Adapter.SubscribeRequests.Clear();
        MatterPluginTestSeam.CommandPlaneDown(harness.Plugin).Should().BeFalse(
            "nothing failed — this is the scenario where the down→up edge is unavailable by construction");
        var before = harness.Plugin.LastSessionEstablishedReEmit;

        await harness.Plugin.IngestAdapterDataFrameAsync(
            MatterAdapterSessionFrames.DataKinds.AdapterStarted, StartedFrame(ProcessA));

        var after = harness.Plugin.LastSessionEstablishedReEmit;
        after.Should().NotBeSameAs(before,
            "the adapter announcing a fresh process must launch a session-established re-emit — a new adapter "
            + "process holds no subscriptions, and no failed op exists to arm the reconnect edge");
        await AwaitAsync(after);

        harness.Adapter.SubscribeRequests.Should().Contain(r => r.NodeId == nodeId,
            "the re-emit must re-issue the stored node's wildcard cluster subscription, or the node stays silent "
            + "until an unrelated flap happens to trigger one");
    }

    [Fact]
    public async Task AdapterStarted_RepeatedForTheSameProcess_IsAReconnectThatLaunchesAnotherReEmit()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 911UL;
        ConfigureOnOffLight(harness.Adapter);
        MatterPluginTestSeam.SetSessionReEmitBackoff(harness.Plugin, (_, _) => Task.CompletedTask);

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.FabricStore.SaveNodeAsync(node, CancellationToken.None);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Lamp", CancellationToken.None);

        await harness.Plugin.IngestAdapterDataFrameAsync(
            MatterAdapterSessionFrames.DataKinds.AdapterStarted, StartedFrame(ProcessA));
        var first = harness.Plugin.LastSessionEstablishedReEmit;
        await AwaitAsync(first);

        harness.Adapter.SubscribeRequests.Clear();
        await harness.Plugin.IngestAdapterDataFrameAsync(
            MatterAdapterSessionFrames.DataKinds.AdapterStarted, StartedFrame(ProcessA));
        var again = harness.Plugin.LastSessionEstablishedReEmit;
        again.Should().NotBeSameAs(first, "the same process connecting again missed the frames sent meanwhile");
        await AwaitAsync(again);
        harness.Adapter.SubscribeRequests.Should().Contain(r => r.NodeId == nodeId);

        harness.Adapter.SubscribeRequests.Clear();
        await harness.Plugin.IngestAdapterDataFrameAsync(
            MatterAdapterSessionFrames.DataKinds.AdapterStarted, StartedFrame(ProcessB));
        var second = harness.Plugin.LastSessionEstablishedReEmit;
        second.Should().NotBeSameAs(again, "a different process id is a genuine restart");
        await AwaitAsync(second);
        harness.Adapter.SubscribeRequests.Should().Contain(r => r.NodeId == nodeId);
    }
}
