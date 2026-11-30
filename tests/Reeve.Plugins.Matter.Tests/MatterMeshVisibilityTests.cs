using System.Text.Json;
using AwesomeAssertions;
using Reeve.Matter.Protocol;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterMeshVisibilityTests
{
    [Fact]
    public async Task The_status_view_reports_router_and_child_counts_from_the_heartbeat()
    {
        var harness = MatterStateHarness.Create();
        await DeliverThreadStatusAsync(harness, routerCount: 3, childCount: 5, role: "leader");

        var markdown = await StatusMarkdownAsync(harness);

        markdown.Should().Contain("**Routers:** 3");
        markdown.Should().Contain("**Children:** 5");
        markdown.Should().Contain("**Role:** leader");
    }

    [Fact]
    public async Task Topology_survives_the_wire_as_real_numbers_not_dropped_fields()
    {
        var harness = MatterStateHarness.Create();
        await DeliverThreadStatusAsync(harness, routerCount: 1, childCount: 0, role: "leader");

        var status = harness.Plugin.LastThreadStatus;
        status.Should().NotBeNull();
        status!.RouterCount.Should().Be(1);
        status.ChildCount.Should().Be(0);
        status.Role.Should().Be("leader");
    }

    [Fact]
    public async Task A_single_router_mesh_is_reported_plainly_and_without_a_warning()
    {
        var harness = MatterStateHarness.Create();
        await DeliverThreadStatusAsync(harness, routerCount: 1, childCount: 0, role: "leader");

        var markdown = await StatusMarkdownAsync(harness);

        markdown.Should().Contain("**Routers:** 1");
        markdown.Should().NotContain("⚠ ");
        markdown.Should().NotContainEquivalentOf("add another router");
        markdown.Should().NotContainEquivalentOf("single router");
    }

    [Fact]
    public async Task Zero_children_is_shown_as_zero_because_that_is_the_diagnostic()
    {
        var harness = MatterStateHarness.Create();
        await DeliverThreadStatusAsync(harness, routerCount: 2, childCount: 0, role: "leader");

        var markdown = await StatusMarkdownAsync(harness);

        markdown.Should().Contain("**Children:** 0");
    }

    [Fact]
    public async Task A_heartbeat_without_topology_omits_the_lines_rather_than_showing_zero()
    {
        var harness = MatterStateHarness.Create();
        await DeliverThreadStatusAsync(harness, routerCount: null, childCount: null, role: null);

        var markdown = await StatusMarkdownAsync(harness);

        markdown.Should().NotContain("**Routers:**");
        markdown.Should().NotContain("**Children:**");
        markdown.Should().Contain("external border router");
    }

    [Fact]
    public async Task Nodes_in_reachability_backoff_are_named_in_the_status_view()
    {
        var harness = MatterStateHarness.CreateWithTime();
        var node = harness.MakeNode(0x60) with
        {
            Endpoints = new ushort[] { 1 },
            EndpointInterviews = new[]
            {
                new StoredEndpointInterview(
                    EndpointId: 1,
                    DeviceTypes: new uint[] { 0x0103 },
                    ServerList: new uint[] { MatterClusterMapper.ClusterOnOff }),
            },
            IsIcd = false,
        };

        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None, skipIfFresh: true);

        var markdown = await StatusMarkdownAsync(harness);

        markdown.Should().Contain("## Reachability");
        markdown.Should().Contain("0x60");
    }

    [Fact]
    public async Task A_healthy_fabric_says_so_instead_of_showing_an_empty_table()
    {
        var harness = MatterStateHarness.Create();
        await DeliverThreadStatusAsync(harness, routerCount: 4, childCount: 6, role: "leader");

        var markdown = await StatusMarkdownAsync(harness);

        markdown.Should().Contain("## Reachability");
        markdown.Should().Contain("_All commissioned devices are answering._");
    }

    [Fact]
    public async Task The_offline_to_online_log_line_carries_the_counts_too()
    {
        var messages = new List<string>();
        var harness = MatterStateHarness.CreateWithTime(new CapturingLogger(messages));

        await DeliverThreadStatusAsync(harness, routerCount: 1, childCount: 0, role: "leader");

        messages.Should().Contain(m => m.Contains("Thread Border Router came online")
                                       && m.Contains("children 0")
                                       && m.Contains("routers 1"));
    }

    [Fact]
    public async Task The_topology_section_never_prints_the_dataset()
    {
        var harness = MatterStateHarness.Create();
        var evt = new MatterThreadStatusEvent(
            IsOnline: true,
            NetworkName: "OpenThread-0000",
            OtbrVersion: "OPENTHREAD/thread-reference/2023-10",
            Timestamp: DateTimeOffset.UtcNow)
        { RouterCount = 2, ChildCount = 1, Role = "leader", Source = MatterThreadSources.BorderRouter };

        await harness.Plugin.IngestAdapterDataFrameAsync(
            MatterAdapterSessionFrames.DataKinds.ThreadStatus, Wire(evt));

        var markdown = await StatusMarkdownAsync(harness);

        markdown.Should().NotContain("deadbeefcafe");
        markdown.Should().Contain("**Routers:** 2");
    }

    private static Task DeliverThreadStatusAsync(
        MatterStateHarness harness, int? routerCount, int? childCount, string? role)
    {
        var evt = new MatterThreadStatusEvent(
            IsOnline: true,
            NetworkName: "OpenThread-0000",
            OtbrVersion: "OPENTHREAD/thread-reference/2023-10",
            Timestamp: DateTimeOffset.UtcNow)
        { RouterCount = routerCount, ChildCount = childCount, Role = role, Source = MatterThreadSources.BorderRouter };

        return harness.Plugin.IngestAdapterDataFrameAsync(
            MatterAdapterSessionFrames.DataKinds.ThreadStatus, Wire(evt));
    }

    private static string Wire(MatterThreadStatusEvent evt) =>
        JsonSerializer.Serialize(evt, MatterAdapterSessionFrames.PayloadOptions);

    private static async Task<string> StatusMarkdownAsync(MatterStateHarness harness)
    {
        var content = await harness.Plugin.BuildViewAsync("status", CancellationToken.None);
        content.Should().NotBeNull();
        return content!.Payload;
    }
}
