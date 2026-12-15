using AwesomeAssertions;
using Reeve.Matter.Protocol;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterOneLiveSubscriptionPerNodeTests
{
    private const ulong Gone = 0x10UL;
    private const ulong Lamp = 0x20UL;
    private const ulong Plug = 0x30UL;
    private const uint Descriptor = MatterClusterMapper.ClusterDescriptor;
    private const uint PowerSource = MatterClusterMapper.ClusterPowerSource;
    private const uint Thermostat = MatterClusterMapper.ClusterThermostat;
    private const string NewProcess = "00000003-0000-4000-8000-000000000007";

    private static void ConfigureOnOffLight(FakeMatterAdapter adapter)
    {
        adapter.SetCluster(MatterClusterMapper.ClusterDescriptor, """{"0":[{"0":256,"1":2}],"1":[6,29]}""");
        adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");
    }

    private static async Task<MatterStateHarness> DiscoveredAsync(params ulong[] nodeIds)
    {
        var harness = MatterStateHarness.CreateWithTime();
        ConfigureOnOffLight(harness.Adapter);
        MatterPluginTestSeam.SetSessionReEmitBackoff(harness.Plugin, (_, _) => Task.CompletedTask);
        foreach (var nodeId in nodeIds)
        {
            var node = harness.MakeNode(nodeId) with { UniqueId = $"unique-{nodeId}" };
            await harness.Plugin.FabricStore.SaveNodeAsync(node, CancellationToken.None);
            await harness.Plugin.EmitDiscoveryForNodeAsync(node, $"Lamp {nodeId}", CancellationToken.None);
        }
        harness.Adapter.SubscribeRequests.Clear();
        harness.Adapter.ReadRequests.Clear();
        return harness;
    }

    private static int Subscribes(MatterStateHarness harness, ulong nodeId) =>
        harness.Adapter.SubscribeRequests.Count(r => r.NodeId == nodeId);

    private static async Task<MatterStateHarness> NodeTheRetryReWalksEveryTickAsync()
    {
        var harness = MatterStateHarness.CreateWithTime();
        harness.Adapter.SetClusterForEndpoint(0, Descriptor,
            $$"""{"0":[{"0":22,"1":1}],"1":[{{Descriptor}},{{PowerSource}}],"3":[1]}""");
        harness.Adapter.SetClusterForEndpoint(0, PowerSource, """{"12": 200, "14": 0}""");
        harness.Adapter.SetClusterForEndpoint(1, Descriptor,
            $$"""{"0":[{"0":769,"1":1}],"1":[{{Descriptor}},{{Thermostat}}]}""");
        harness.Adapter.SetClusterForEndpoint(1, Thermostat, """{"0": 2100}""");
        MatterPluginTestSeam.SetSessionReEmitBackoff(harness.Plugin, (_, _) => Task.CompletedTask);

        var node = harness.MakeNode(Lamp) with { UniqueId = "unique-thermostat" };
        await harness.Plugin.FabricStore.SaveNodeAsync(node, CancellationToken.None);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Thermostat", CancellationToken.None);
        MatterPluginTestSeam.ClearNodeBatteryTargets(harness.Plugin);
        harness.Adapter.SetClusterFailFirstNReadsForEndpoint(0, PowerSource, 100_000);
        await harness.Plugin.ReEmitDiscoveryForStoredNodesAsync(
            MatterPluginTestSeam.StartNewAdapterSession(harness.Plugin), CancellationToken.None);
        MatterPluginTestSeam.StoredNodesInterviewed(harness.Plugin).Should().BeFalse(
            "the arrangement depends on a node the poll's retry keeps walking");
        harness.Adapter.SubscribeRequests.Clear();
        harness.Sink.Discovered.Clear();
        return harness;
    }

    private static Task PushThermostatAsync(MatterStateHarness harness) =>
        harness.DeliverSubscribeEventAsync(Lamp, 1, Thermostat, 0, "2100");

    [Fact]
    public async Task A_node_re_walked_every_tick_keeps_the_one_subscription_it_pushes_on()
    {
        var harness = await NodeTheRetryReWalksEveryTickAsync();
        await PushThermostatAsync(harness);

        for (var tick = 0; tick < 20; tick++)
        {
            harness.Time!.Advance(TimeSpan.FromSeconds(45));
            await PushThermostatAsync(harness);
            await harness.Plugin.PollOnceAsync(CancellationToken.None);
        }

        harness.Sink.Discovered.Should().NotBeEmpty("the arrangement depends on the retry walking the node");
        Subscribes(harness, Lamp).Should().Be(0,
            "Matter has no unsubscribe: every further subscribe replaces a live subscription in the adapter while the "
            + "device keeps the replaced one until its next report, so read handlers pile up on the device");
    }

    [Fact]
    public async Task A_re_walked_node_that_stops_pushing_is_subscribed_again_once_per_throttle()
    {
        var harness = await NodeTheRetryReWalksEveryTickAsync();

        for (var tick = 0; tick < 10; tick++)
        {
            harness.Time!.Advance(TimeSpan.FromSeconds(45));
            await harness.Plugin.PollOnceAsync(CancellationToken.None);
        }

        Subscribes(harness, Lamp).Should().Be(1,
            "seven and a half minutes of re-walks without a report give one retry once the subscribe is five "
            + "minutes old, not one per walk");
    }

    [Fact]
    public async Task A_discovery_re_emit_racing_the_state_poll_subscribes_each_node_once()
    {
        var harness = await DiscoveredAsync(Lamp, Plug);
        var epoch = MatterPluginTestSeam.StartNewAdapterSession(harness.Plugin);

        var polls = new List<Task>();
        var launched = false;
        harness.Adapter.OnCommand = _ =>
        {
            if (launched) return;
            launched = true;
            foreach (var nodeId in new[] { Lamp, Plug })
                polls.Add(harness.Plugin.RefreshNodeStateAsync(
                    harness.MakeNode(nodeId), CancellationToken.None, skipIfFresh: true));
        };
        await harness.Plugin.ReEmitDiscoveryForStoredNodesAsync(epoch, CancellationToken.None);
        harness.Adapter.OnCommand = null;
        polls.Should().NotBeEmpty("the arrangement depends on the poll running while the re-emit walks the fleet");
        await Task.WhenAll(polls);

        Subscribes(harness, Lamp).Should().Be(1);
        Subscribes(harness, Plug).Should().Be(1,
            "the re-emit and the poll both decided this node needs a subscribe; the second one replaces the first "
            + "a few milliseconds later and leaves it on the device");
    }

    [Fact]
    public async Task A_state_poll_tick_during_a_fleet_wide_re_emit_subscribes_nothing_itself()
    {
        var harness = await DiscoveredAsync(Lamp, Plug);
        var epoch = MatterPluginTestSeam.StartNewAdapterSession(harness.Plugin);

        Task? poll = null;
        var readsByPoll = -1;
        var launched = false;
        harness.Adapter.OnCommand = _ =>
        {
            if (launched) return;
            launched = true;
            poll = PollCountingReadsAsync();
        };
        await harness.Plugin.ReEmitDiscoveryForStoredNodesAsync(epoch, CancellationToken.None);
        harness.Adapter.OnCommand = null;
        poll.Should().NotBeNull();
        await poll!;

        readsByPoll.Should().Be(0,
            "the re-emit reads every stored node itself; a second walker queues a second read per node behind any "
            + "node that does not answer");
        Subscribes(harness, Lamp).Should().Be(1);
        Subscribes(harness, Plug).Should().Be(1);

        async Task PollCountingReadsAsync()
        {
            var before = harness.Adapter.ReadRequests.Count;
            await harness.Plugin.PollOnceAsync(CancellationToken.None);
            readsByPoll = harness.Adapter.ReadRequests.Count - before;
        }
    }

    [Fact]
    public async Task An_adapter_restart_subscribes_each_node_once()
    {
        var harness = await DiscoveredAsync(Lamp, Plug);

        await harness.Plugin.IngestAdapterDataFrameAsync(
            MatterAdapterSessionFrames.DataKinds.AdapterStarted,
            $$"""{"processId":"{{NewProcess}}","version":"1.0.0","startedAtUtc":"2026-01-01T00:00:00Z"}""");
        await harness.Plugin.LastSessionEstablishedReEmit!.WaitAsync(TimeSpan.FromSeconds(10));

        for (var tick = 0; tick < 4; tick++)
        {
            harness.Time!.Advance(TimeSpan.FromSeconds(45));
            await harness.Plugin.PollOnceAsync(CancellationToken.None);
        }

        Subscribes(harness, Lamp).Should().Be(1,
            "the new process holds no subscriptions, so each node needs exactly one, and the poll's retry waits for "
            + "the throttle instead of replacing the one the re-emit just sent");
        Subscribes(harness, Plug).Should().Be(1);
    }

    [Fact]
    public async Task An_adapter_restart_while_a_re_emit_pass_runs_subscribes_each_node_once()
    {
        var harness = await DiscoveredAsync(Lamp, Plug);
        var epoch = MatterPluginTestSeam.StartNewAdapterSession(harness.Plugin);
        harness.Adapter.SubscribeRequests.Clear();

        Task? announced = null;
        var launched = false;
        harness.Adapter.OnCommand = _ =>
        {
            if (launched) return;
            launched = true;
            announced = harness.Plugin.IngestAdapterDataFrameAsync(
                MatterAdapterSessionFrames.DataKinds.AdapterStarted,
                $$"""{"processId":"{{NewProcess}}","version":"1.0.0","startedAtUtc":"2026-01-01T00:00:00Z"}""");
        };
        await MatterPluginTestSeam.RunSessionEstablishedReEmit(harness.Plugin, epoch, CancellationToken.None);
        harness.Adapter.OnCommand = null;
        announced.Should().NotBeNull("the arrangement depends on the announcement arriving while the pass walks");
        await announced!;
        await harness.Plugin.LastSessionEstablishedReEmit!.WaitAsync(TimeSpan.FromSeconds(10));

        Subscribes(harness, Lamp).Should().Be(1,
            "the pass that was walking subscribes the node on the new process, so the pass the announcement left "
            + "pending has nothing to add");
        Subscribes(harness, Plug).Should().Be(1);
    }

    [Fact]
    public async Task A_removed_node_is_not_subscribed()
    {
        var harness = await DiscoveredAsync(Lamp);
        ((System.Collections.Concurrent.ConcurrentDictionary<ulong, byte>)typeof(MatterPlugin)
            .GetField("_removedNodeIds", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .GetValue(harness.Plugin)!).TryAdd(Lamp, 0);
        MatterPluginTestSeam.StartNewAdapterSession(harness.Plugin);
        harness.Adapter.SubscribeRequests.Clear();

        await harness.Plugin.SubscribeNodeAsync(Lamp, CancellationToken.None);

        harness.Adapter.SubscribeRequests.Should().BeEmpty(
            "a walk still in flight when the node was removed must not subscribe a node that left the fabric");
    }

    [Fact]
    public async Task A_fleet_re_emit_reads_reachable_nodes_before_one_known_to_be_unreachable()
    {
        var harness = MatterStateHarness.CreateWithTime();
        ConfigureOnOffLight(harness.Adapter);
        var gone = harness.MakeNode(Gone) with { FirstUnresolvedAtUtc = harness.Time!.GetUtcNow() };
        await harness.Plugin.FabricStore.SaveNodeAsync(gone, CancellationToken.None);
        foreach (var nodeId in new[] { Lamp, Plug })
            await harness.Plugin.FabricStore.SaveNodeAsync(harness.MakeNode(nodeId), CancellationToken.None);

        await harness.Plugin.ReEmitDiscoveryForStoredNodesAsync(
            MatterPluginTestSeam.StartNewAdapterSession(harness.Plugin), CancellationToken.None);

        var order = harness.Adapter.ReadRequests.Select(r => r.NodeId).Distinct().ToList();
        order.Should().EndWith(Gone,
            "the adapter serves one client command at a time, and a read to a node that does not answer holds every "
            + "command queued behind it until it times out");
        order.Should().Contain([Lamp, Plug]);
    }
}
