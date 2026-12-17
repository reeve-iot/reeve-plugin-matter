using System.Text.Json;
using AwesomeAssertions;
using Reeve.Matter.Protocol;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterUnreachableMeshNamesItsCauseTests
{
    private const ulong Node = 0x7B;
    private const string MeshPrefix = "fd00:db8:0:1:0:0:0:0/64";
    private const string InsideMesh = "fd00:db8:0:1:aaaa:bbbb:cccc:dddd";

    [Fact]
    public async Task An_address_in_a_mesh_with_no_route_is_reported_as_a_missing_route()
    {
        var messages = new List<string>();
        var harness = MatterStateHarness.CreateWithLogger(new CapturingLogger(messages));
        await DeliverThreadAsync(harness, routed: false);
        messages.Clear();

        await DeliverReachabilityAsync(harness, InsideMesh);

        messages.Should().Contain(m => m.Contains("no route to its Thread mesh (prefix fd00:db8:0:1::/64)"));
        messages.Should().NotContain(m => m.Contains("has no operational address"));
        var status = await StatusMarkdownAsync(harness);
        status.Should().Contain("no route to its Thread mesh (prefix fd00:db8:0:1::/64)");
        status.Should().NotContain("address unknown");
    }

    [Fact]
    public async Task A_node_with_no_known_address_keeps_the_no_operational_address_message()
    {
        var messages = new List<string>();
        var harness = MatterStateHarness.CreateWithLogger(new CapturingLogger(messages));
        await DeliverThreadAsync(harness, routed: false);
        messages.Clear();

        await DeliverReachabilityAsync(harness, lastKnownAddress: null);

        messages.Should().Contain(m => m.Contains("has no operational address"));
        messages.Should().NotContain(m => m.Contains("no route to its Thread mesh"));
        var status = await StatusMarkdownAsync(harness);
        status.Should().Contain("address unknown");
        status.Should().NotContain("no route to its Thread mesh");
    }

    [Theory]
    [InlineData(true, InsideMesh)]
    [InlineData(null, InsideMesh)]
    [InlineData(false, "fd99:1111:2222:3::1")]
    public async Task A_routed_or_undecided_verdict_or_an_address_outside_the_mesh_invents_no_cause(
        bool? routed, string address)
    {
        var messages = new List<string>();
        var harness = MatterStateHarness.CreateWithLogger(new CapturingLogger(messages));
        await DeliverThreadAsync(harness, routed);
        messages.Clear();

        await DeliverReachabilityAsync(harness, address);

        messages.Should().Contain(m => m.Contains("has no operational address"));
        messages.Should().NotContain(m => m.Contains("no route to its Thread mesh"));
        (await StatusMarkdownAsync(harness)).Should().Contain("address unknown");
    }

    [Fact]
    public async Task A_verdict_that_flips_to_no_route_after_the_warning_names_the_cause_once()
    {
        var messages = new List<string>();
        var harness = MatterStateHarness.CreateWithLogger(new CapturingLogger(messages));
        await DeliverThreadAsync(harness, routed: true);
        await DeliverReachabilityAsync(harness, InsideMesh);
        messages.Should().Contain(m => m.Contains("has no operational address"));
        messages.Should().NotContain(m => m.Contains("no route to its Thread mesh"));
        messages.Clear();

        await DeliverThreadAsync(harness, routed: false);
        var named = messages.Count(m => m.Contains("no route to its Thread mesh (prefix fd00:db8:0:1::/64)"));
        await DeliverThreadAsync(harness, routed: false);

        named.Should().BeGreaterThan(0);
        messages.Count(m => m.Contains("no route to its Thread mesh")).Should().Be(
            named, "the cause is said once, not again by the next heartbeat");
    }

    [Fact]
    public async Task A_node_whose_address_is_outside_the_mesh_is_not_named_when_the_verdict_flips()
    {
        var messages = new List<string>();
        var harness = MatterStateHarness.CreateWithLogger(new CapturingLogger(messages));
        await DeliverThreadAsync(harness, routed: true);
        await DeliverReachabilityAsync(harness, "fd99:1111:2222:3::1");
        messages.Clear();

        await DeliverThreadAsync(harness, routed: false);

        messages.Should().NotContain(m => m.Contains("no route to its Thread mesh"));
    }

    [Fact]
    public async Task The_re_interview_warning_names_the_missing_route_and_not_sleep()
    {
        var messages = new List<string>();
        var harness = MatterStateHarness.CreateWithLogger(new CapturingLogger(messages));
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterDescriptor, """{"0":[{"0":256,"1":2}],"1":[6,29]}""");
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");
        await harness.Plugin.EmitDiscoveryForNodeAsync(
            harness.MakeNode(Node) with { IsIcd = true }, "Thermostat", CancellationToken.None);
        await DeliverThreadAsync(harness, routed: false);
        await DeliverReachabilityAsync(harness, InsideMesh);
        harness.Adapter.ClearClusters();
        messages.Clear();

        await harness.Plugin.EmitDiscoveryForNodeAsync(
            harness.MakeNode(Node) with { IsIcd = true }, "Thermostat", CancellationToken.None);

        var warning = messages.FirstOrDefault(m => m.Contains("exposed no mapped clusters"));
        warning.Should().NotBeNull();
        warning.Should().Contain("no route to its Thread mesh (prefix fd00:db8:0:1::/64)");
        warning.Should().NotContain("sleeping ICD");
    }

    [Fact]
    public void A_prefix_that_is_not_byte_aligned_matches_only_addresses_inside_it()
    {
        var status = new MatterThreadStatusEvent(true, "NEST-PAN", null, DateTimeOffset.UtcNow)
        {
            Source = MatterThreadSources.BorderRouter,
            RouteDiagnostic = new MatterRouteDiagnostic(
                [], [new MatterMeshRoute("8899AABBCCDDEEFF", "NEST-PAN", "fd00:db8:0:1000::/52", [], false, "test")]),
        };
        MatterNodeReachability At(string ip) => new(Node, 0, false, true, 0) { LastKnownAddress = ip };

        MatterPlugin.NoRoutePrefixOf(At("fd00:db8:0:1fff::1"), status).Should().NotBeNull();
        MatterPlugin.NoRoutePrefixOf(At("fd00:db8:0:2000::1"), status).Should().BeNull();
    }

    [Fact]
    public async Task A_peer_replica_renders_the_cause_from_the_published_snapshot()
    {
        var harness = MatterStateHarness.Create();
        await DeliverThreadAsync(harness, routed: false);
        await DeliverReachabilityAsync(harness, InsideMesh);

        var snapshot = harness.Plugin.SnapshotSessionHealth();
        var roundTripped = MatterSessionHealth.Deserialize(MatterSessionHealth.Serialize(snapshot));

        roundTripped!.Nodes[Node.ToString()].NoRoutePrefix.Should().Be("fd00:db8:0:1::/64");
    }

    [Fact]
    public async Task A_heartbeat_does_not_repeat_a_cause_the_warning_already_named()
    {
        var messages = new List<string>();
        var harness = MatterStateHarness.CreateWithLogger(new CapturingLogger(messages));
        await DeliverThreadAsync(harness, routed: false);
        await DeliverReachabilityAsync(harness, InsideMesh);
        var named = CauseLines(messages);
        named.Should().BeGreaterThan(0);

        await DeliverThreadAsync(harness, routed: false);

        CauseLines(messages).Should().Be(named);
    }

    [Fact]
    public async Task Regaining_an_address_starts_a_new_episode_that_names_the_cause_again()
    {
        var messages = new List<string>();
        var harness = MatterStateHarness.CreateWithLogger(new CapturingLogger(messages));
        await DeliverThreadAsync(harness, routed: true);
        await DeliverReachabilityAsync(harness, InsideMesh);
        await DeliverThreadAsync(harness, routed: false);
        var first = CauseLines(messages);
        first.Should().BeGreaterThan(0);

        await DeliverReachabilityAsync(harness, InsideMesh, addressCount: 1);
        await DeliverThreadAsync(harness, routed: true);
        await DeliverReachabilityAsync(harness, InsideMesh);
        await DeliverThreadAsync(harness, routed: false);

        CauseLines(messages).Should().BeGreaterThan(first);
    }

    [Fact]
    public async Task An_episode_closed_while_this_replica_only_observed_still_names_the_cause_next_time()
    {
        var messages = new List<string>();
        var harness = MatterStateHarness.CreateWithLogger(new CapturingLogger(messages));
        await DeliverThreadAsync(harness, routed: true);
        await DeliverReachabilityAsync(harness, InsideMesh);
        await DeliverThreadAsync(harness, routed: false);
        var first = CauseLines(messages);
        first.Should().BeGreaterThan(0);

        await harness.Plugin.ObserveAsync(
            Observed(MatterAdapterSessionFrames.DataKinds.NodeReachability, ReachabilityJson(InsideMesh, addressCount: 1)),
            CancellationToken.None);
        await DeliverThreadAsync(harness, routed: true);
        await DeliverReachabilityAsync(harness, InsideMesh);
        await DeliverThreadAsync(harness, routed: false);

        CauseLines(messages).Should().BeGreaterThan(first);
    }

    [Fact]
    public async Task A_node_the_store_does_not_list_is_named_once_and_never_again_by_the_reports_that_keep_coming()
    {
        var messages = new List<string>();
        var harness = MatterStateHarness.CreateWithManualTime(logger: new CapturingLogger(messages));
        await harness.SaveSettledNodeAsync(Node + 1);
        for (var sweep = 0; sweep < 2; sweep++)
        {
            await DeliverReachabilityAsync(harness, lastKnownAddress: null);
            await harness.Plugin.PollOnceAsync(CancellationToken.None);
            harness.Time!.Advance(MatterPlugin.UnlistedCandidateAge);
        }

        messages.Clear();

        for (var round = 0; round < 6; round++)
        {
            harness.Time!.Advance(TimeSpan.FromSeconds(30));
            await DeliverReachabilityAsync(harness, lastKnownAddress: null);
            await harness.Plugin.PollOnceAsync(CancellationToken.None);
        }

        messages.Should().NotContain(m => IsNoAddressWarning(m));
        messages.Should().NotContain(m => m.Contains("Could not record the first-unresolved stamp"));
        (await StatusMarkdownAsync(harness)).Should().NotContain("address unknown");
    }

    [Fact]
    public async Task A_stored_node_without_an_address_is_named_once_and_not_again_by_later_sweeps()
    {
        var messages = new List<string>();
        var harness = MatterStateHarness.CreateWithManualTime(logger: new CapturingLogger(messages));
        await harness.SaveSettledNodeAsync(Node);
        harness.Adapter.ClearClusters();
        await DeliverReachabilityAsync(harness, lastKnownAddress: null);
        await harness.Plugin.PollOnceAsync(CancellationToken.None);
        var named = messages.Count(IsNoAddressWarning);
        named.Should().BeGreaterThan(0);

        for (var round = 0; round < 6; round++)
        {
            harness.Time!.Advance(TimeSpan.FromSeconds(30));
            await DeliverReachabilityAsync(harness, lastKnownAddress: null);
            await harness.Plugin.PollOnceAsync(CancellationToken.None);
        }

        messages.Count(IsNoAddressWarning).Should().Be(named);
    }

    private static bool IsNoAddressWarning(string message) =>
        message.Contains("has no operational address — the adapter can reach it nowhere");

    private static int CauseLines(List<string> messages) =>
        messages.Count(m => m.Contains("no route to its Thread mesh"));

    private static Reeve.PluginAbstractions.AdapterObservation Observed(string kind, string payloadJson) =>
        new(new Reeve.PluginAbstractions.WorkloadInstanceRef(
                Guid.Parse("11111111-2222-3333-4444-555555555555"), MatterPlugin.AdapterWorkloadId),
            SessionId: Guid.Empty, Sequence: 1, FrameKind: kind, PayloadJson: payloadJson, MessageId: "m1",
            ReceivedAtUtc: DateTimeOffset.UtcNow);

    private static string ReachabilityJson(string lastKnownAddress, int addressCount) =>
        JsonSerializer.Serialize(
            new MatterNodeReachabilityEvent(
                [
                    new MatterNodeReachability(Node, addressCount, addressCount > 0, false, 0)
                    {
                        LastKnownAddress = lastKnownAddress,
                    },
                ],
                DateTimeOffset.UtcNow),
            MatterAdapterSessionFrames.PayloadOptions);

    private static Task DeliverThreadAsync(MatterStateHarness harness, bool? routed)
    {
        var status = new MatterThreadStatusEvent(true, "NEST-PAN", null, DateTimeOffset.UtcNow)
        {
            Source = MatterThreadSources.BorderRouter,
            RouteDiagnostic = new MatterRouteDiagnostic(
                [],
                [new MatterMeshRoute("8899AABBCCDDEEFF", "NEST-PAN", MeshPrefix, [], routed, "test")]),
        };
        return harness.Plugin.IngestAdapterDataFrameAsync(
            MatterAdapterSessionFrames.DataKinds.ThreadStatus,
            JsonSerializer.Serialize(status, MatterAdapterSessionFrames.PayloadOptions));
    }

    private static Task DeliverReachabilityAsync(
        MatterStateHarness harness, string? lastKnownAddress, int addressCount = 0)
    {
        var evt = new MatterNodeReachabilityEvent(
            [
                new MatterNodeReachability(
                    NodeId: Node, AddressCount: addressCount, IsReachable: addressCount > 0, IsResolving: addressCount == 0,
                    TimeOfflineMs: 60_000)
                {
                    LastKnownAddress = lastKnownAddress,
                },
            ],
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
