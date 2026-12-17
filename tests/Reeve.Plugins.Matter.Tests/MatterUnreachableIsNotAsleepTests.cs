using System.Text.Json;
using AwesomeAssertions;
using Reeve.Matter.Protocol;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterUnreachableIsNotAsleepTests
{
    private const ulong OrphanNode = 0x5A;

    private static readonly (ulong NodeId, int AddressCount, bool IsResolving, long OfflineMs) Orphaned =
        (OrphanNode, 0, true, 600_000);

    private static readonly (ulong NodeId, int AddressCount, bool IsResolving, long OfflineMs) Addressed =
        (OrphanNode, 1, false, 0);

    [Fact]
    public async Task The_adapters_reachability_frame_is_ingested_and_readable_from_the_status_view()
    {
        var harness = MatterStateHarness.Create();

        await DeliverReachabilityAsync(harness, (OrphanNode, 0, true, 3_600_000));

        var markdown = await StatusMarkdownAsync(harness);

        markdown.Should().Contain("## Reachability");
        markdown.Should().Contain("0x5a", "the operator needs the node id to act on it");
        markdown.Should().Contain("no address");
    }

    [Fact]
    public async Task A_removed_node_stops_being_named_in_the_unreachable_table()
    {
        var harness = MatterStateHarness.Create();
        await DeliverReachabilityAsync(harness, Orphaned);
        (await StatusMarkdownAsync(harness)).Should().Contain("no address");

        await harness.DeliverDecommissionResponseAsync(OrphanNode, success: true);

        (await StatusMarkdownAsync(harness)).Should().NotContain("no address");
    }

    [Fact]
    public async Task A_node_the_store_does_not_list_leaves_the_unreachable_table_for_its_own_section()
    {
        var harness = MatterStateHarness.CreateWithManualTime();
        await harness.SaveSettledNodeAsync(OrphanNode + 1);
        await DeliverReachabilityAsync(harness, Orphaned);
        (await StatusMarkdownAsync(harness)).Should().Contain("### No operational address");

        await harness.Plugin.PollOnceAsync(CancellationToken.None);
        harness.Time!.Advance(MatterPlugin.UnlistedCandidateAge);
        await DeliverReachabilityAsync(harness, Orphaned);
        await harness.Plugin.PollOnceAsync(CancellationToken.None);
        await DeliverReachabilityAsync(harness, Orphaned);

        var markdown = await StatusMarkdownAsync(harness);
        markdown.Should().NotContain("### No operational address");
        markdown.Should().Contain("### Held by the adapter, not listed in Reeve");
        markdown.Should().Contain($"`{OrphanNode}` (`0x{OrphanNode:x}`)");
    }

    [Fact]
    public async Task A_stored_node_without_an_address_stays_in_the_unreachable_table_and_out_of_the_unlisted_section()
    {
        var harness = MatterStateHarness.CreateWithManualTime();
        await harness.SaveSettledNodeAsync(OrphanNode);
        await DeliverReachabilityAsync(harness, Orphaned);
        await harness.Plugin.PollOnceAsync(CancellationToken.None);
        await DeliverReachabilityAsync(harness, Orphaned);

        var markdown = await StatusMarkdownAsync(harness);

        markdown.Should().Contain("### No operational address");
        markdown.Should().NotContain("not listed in Reeve");
    }

    [Fact]
    public async Task A_node_with_addresses_is_not_listed_as_unreachable()
    {
        var harness = MatterStateHarness.Create();

        await DeliverReachabilityAsync(harness, (OrphanNode, 2, false, 0));

        (await StatusMarkdownAsync(harness)).Should().NotContain("no address");
    }

    [Fact]
    public async Task A_node_with_no_address_is_not_re_emitted_from_its_stored_interview()
    {
        var harness = await DiscoveredLightAsync(OrphanNode);
        await DeliverReachabilityAsync(harness, Orphaned);

        await harness.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);

        harness.Sink.Discovered.Should().BeEmpty(
            "re-emitting a stored interview for a node with nowhere to send to only refreshes freshness");
    }

    [Fact]
    public async Task The_unreachable_node_is_still_subscribed_so_it_recovers_by_itself()
    {
        var harness = await DiscoveredLightAsync(OrphanNode);
        await DeliverReachabilityAsync(harness, Orphaned);
        harness.Adapter.SubscribeRequests.Clear();

        await harness.Plugin.ReEmitDiscoveryForStoredNodesAsync(
            MatterPluginTestSeam.StartNewAdapterSession(harness.Plugin), CancellationToken.None);

        harness.Adapter.SubscribeRequests.Should().Contain(r => r.NodeId == OrphanNode);
    }

    [Fact]
    public async Task A_node_the_adapter_reports_addresses_for_is_re_emitted_exactly_as_before()
    {
        var harness = await DiscoveredLightAsync(OrphanNode);
        await DeliverReachabilityAsync(harness, Addressed);

        await harness.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);

        harness.Sink.Discovered.Should().ContainSingle();
    }

    [Fact]
    public async Task A_node_the_adapter_said_nothing_about_is_re_emitted_exactly_as_before()
    {
        var harness = await DiscoveredLightAsync(OrphanNode);

        await harness.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);

        harness.Sink.Discovered.Should().ContainSingle();
    }

    [Fact]
    public async Task A_reachability_report_that_has_gone_stale_stops_counting()
    {
        var harness = await DiscoveredLightAsync(OrphanNode, withVirtualClock: true);
        await DeliverReachabilityAsync(harness, Orphaned);

        harness.Time!.Advance(TimeSpan.FromMinutes(30));
        await harness.Plugin.ReEmitDiscoveryForStoredNodesAsync(CancellationToken.None);

        harness.Sink.Discovered.Should().ContainSingle(
            "an unrenewed reachability report decays to 'not reported', which changes nothing");
    }

    [Fact]
    public async Task The_re_interview_warning_names_the_address_and_not_sleep()
    {
        var messages = new List<string>();
        var harness = MatterStateHarness.CreateWithLogger(new CapturingLogger(messages));

        await DiscoverIcdLightOnAsync(harness, OrphanNode);
        await DeliverReachabilityAsync(harness, Orphaned);
        harness.Adapter.ClearClusters();
        messages.Clear();

        await harness.Plugin.EmitDiscoveryForNodeAsync(
            harness.MakeNode(OrphanNode) with { IsIcd = true }, "Thermostat", CancellationToken.None);

        var warning = messages.FirstOrDefault(m => m.Contains("exposed no mapped clusters"));
        warning.Should().NotBeNull("the warning must state the cause");
        warning.Should().Contain("no address");
        warning.Should().NotContain("sleeping ICD",
            "the device is not asleep; saying so is what sent the investigation the wrong way for hours");
    }

    [Fact]
    public async Task A_genuinely_sleeping_icd_is_still_described_as_sleeping()
    {
        var messages = new List<string>();
        var harness = MatterStateHarness.CreateWithLogger(new CapturingLogger(messages));

        await DiscoverIcdLightOnAsync(harness, OrphanNode);
        await DeliverReachabilityAsync(harness, Addressed);
        harness.Adapter.ClearClusters();
        messages.Clear();

        await harness.Plugin.EmitDiscoveryForNodeAsync(
            harness.MakeNode(OrphanNode) with { IsIcd = true }, "Thermostat", CancellationToken.None);

        messages.Should().Contain(m => m.Contains("exposed no mapped clusters") && m.Contains("sleeping ICD"));
    }

    [Fact]
    public async Task A_poll_demotes_an_icd_the_adapter_holds_no_address_for()
    {
        var fixture = await AnsweringIcdAsync();

        await DeliverReachabilityAsync(fixture.Harness, Orphaned);
        await PollAgainAsync(fixture);

        DemotedOffline(fixture).Should().BeTrue();
    }

    [Fact]
    public async Task A_poll_still_does_not_demote_a_sleeping_icd_that_has_an_address()
    {
        var fixture = await AnsweringIcdAsync();

        await DeliverReachabilityAsync(fixture.Harness, Addressed);
        await PollAgainAsync(fixture);

        DemotedOffline(fixture).Should().BeFalse();
    }

    [Fact]
    public async Task A_poll_still_does_not_demote_a_sleeping_icd_the_adapter_said_nothing_about()
    {
        var fixture = await AnsweringIcdAsync();

        await PollAgainAsync(fixture);

        DemotedOffline(fixture).Should().BeFalse();
    }

    private static async Task<(MatterStateHarness Harness, StoredNode Node)> AnsweringIcdAsync()
    {
        var harness = MatterStateHarness.CreateWithTime();
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterOnOff, """{"0": true}""");

        var node = harness.MakeNode(OrphanNode) with
        {
            Endpoints = new ushort[] { 1 },
            EndpointInterviews = new[]
            {
                new StoredEndpointInterview(
                    EndpointId: 1,
                    DeviceTypes: new uint[] { 0x0100 },
                    ServerList: new uint[] { MatterClusterMapper.ClusterOnOff, MatterClusterMapper.ClusterDescriptor }),
            },
            IsIcd = true,
        };

        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None);
        harness.Sink.TypedStates.Should().Contain(s => s.SourceId == SourceId && s.State.Online,
            "the fixture must start from a device that answered — otherwise the demotion proves nothing");
        harness.Sink.TypedStates.Clear();
        harness.Sink.RawStates.Clear();
        return (harness, node);
    }

    private static async Task PollAgainAsync((MatterStateHarness Harness, StoredNode Node) fixture)
    {
        fixture.Harness.Adapter.ClearClusters();
        fixture.Harness.Time!.Advance(TimeSpan.FromSeconds(60));
        await fixture.Harness.Plugin.RefreshNodeStateAsync(fixture.Node, CancellationToken.None);
    }

    private static bool DemotedOffline((MatterStateHarness Harness, StoredNode Node) fixture) =>
        fixture.Harness.Sink.TypedStates.Any(s => s.SourceId == SourceId && !s.State.Online);

    private static readonly string SourceId = MatterPlugin.DeviceSourceId(OrphanNode, 1);

    private static async Task<MatterStateHarness> DiscoveredLightAsync(ulong nodeId, bool withVirtualClock = false)
    {
        var harness = withVirtualClock ? MatterStateHarness.CreateWithTime() : MatterStateHarness.Create();
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterDescriptor, """{"0":[{"0":256,"1":2}],"1":[6,29]}""");
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");

        await harness.Plugin.EmitDiscoveryForNodeAsync(harness.MakeNode(nodeId), "Light", CancellationToken.None);
        harness.Sink.Discovered.Clear();
        return harness;
    }

    private static async Task DiscoverIcdLightOnAsync(MatterStateHarness harness, ulong nodeId)
    {
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterDescriptor, """{"0":[{"0":256,"1":2}],"1":[6,29]}""");
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");
        await harness.Plugin.EmitDiscoveryForNodeAsync(
            harness.MakeNode(nodeId) with { IsIcd = true }, "Thermostat", CancellationToken.None);
        harness.Sink.Discovered.Clear();
    }

    private static Task DeliverReachabilityAsync(
        MatterStateHarness harness,
        params (ulong NodeId, int AddressCount, bool IsResolving, long OfflineMs)[] nodes)
    {
        var evt = new MatterNodeReachabilityEvent(
            nodes.Select(n => new MatterNodeReachability(
                    NodeId: n.NodeId,
                    AddressCount: n.AddressCount,
                    IsReachable: n.AddressCount > 0,
                    IsResolving: n.IsResolving,
                    TimeOfflineMs: n.OfflineMs))
                .ToArray(),
            Timestamp: DateTimeOffset.UtcNow);

        return harness.Plugin.IngestAdapterDataFrameAsync(
            MatterAdapterSessionFrames.DataKinds.NodeReachability,
            JsonSerializer.Serialize(evt, MatterAdapterSessionFrames.PayloadOptions));
    }

    private static async Task<string> StatusMarkdownAsync(MatterStateHarness harness)
    {
        var content = await harness.Plugin.BuildViewAsync("status", CancellationToken.None);
        content.Should().NotBeNull();
        return content!.Payload;
    }
}
