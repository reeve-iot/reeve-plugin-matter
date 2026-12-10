using System.Text.Json;
using AwesomeAssertions;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterBorderRouterViewTests
{
    private const string Mesh = "dead00beef00cafe";
    private const string OtherMesh = "1111111122222222";
    private const string AgentId = "00112233445566778899aabbccddeeff";

    private static MatterBorderRouter Router(
        string xa, string xp = Mesh, string? partition = "01020304", string? agentId = null, string name = "Acme Hub",
        string? restUrl = null, string? role = "router", string? mesh = "HomeMesh", params string[] addresses) =>
        new(name, xa, xp)
        {
            PartitionId = partition,
            BorderAgentId = agentId,
            RestUrl = restUrl,
            Role = role,
            NetworkName = mesh,
            VendorName = "Acme",
            ModelName = "Hub1",
            HasActiveTimestamp = partition is not null,
            Addresses = addresses.Length == 0 ? ["192.0.2.20"] : addresses,
        };

    private static MatterThreadStatusEvent Status(
        IReadOnlyList<MatterBorderRouter>? routers, string? configuredMesh = null, string? configuredAgent = null,
        string source = MatterThreadSources.None) =>
        new(false, null, null, DateTimeOffset.UnixEpoch)
        {
            Source = source,
            BorderRouters = routers,
            ConfiguredExtendedPanId = configuredMesh,
            ConfiguredBorderAgentId = configuredAgent,
        };

    private static string Render(MatterThreadStatusEvent? status) =>
        string.Join("\n", MatterBorderRouterView.MarkdownLines(status));

    [Fact]
    public void An_adapter_that_does_not_browse_leaves_the_section_out()
    {
        MatterBorderRouterView.MarkdownLines(Status(null)).Should().BeEmpty();
        MatterBorderRouterView.MarkdownLines(null).Should().BeEmpty();
    }

    [Fact]
    public void No_router_on_the_LAN_says_so_and_names_the_configured_mesh_as_unserved()
    {
        Render(Status([])).Should().Contain("No Thread border router");
        Render(Status([])).Should().NotContain("serves the configured mesh");

        Render(Status([], configuredMesh: Mesh)).Should().Contain($"No border router on the LAN serves the configured mesh (`{Mesh}`)");
    }

    [Fact]
    public void Routers_are_grouped_by_mesh_with_their_details()
    {
        var markdown = Render(Status([
            Router("0000000000000001", name: "Hub A", addresses: ["192.0.2.20", "fd00::20"]),
            Router("0000000000000002", name: "Hub B", role: "leader"),
            Router("0000000000000003", xp: OtherMesh, name: "Other", mesh: "Neighbour"),
        ]));

        markdown.Split("### ").Length.Should().Be(3, "two meshes are two groups");
        markdown.Should().Contain($"`{Mesh}`").And.Contain($"`{OtherMesh}`");
        markdown.Should().Contain("Hub A").And.Contain("Hub B").And.Contain("Other");
        markdown.Should().Contain("`0000000000000001`").And.Contain("Acme Hub1").And.Contain("leader");
        markdown.Should().Contain("`192.0.2.20`").And.Contain("`fd00::20`");
    }

    [Fact]
    public void A_routers_active_timestamp_shows_as_seconds_and_non_zero_ticks()
    {
        var markdown = Render(Status([
            Router("0000000000000001") with { ActiveTimestamp = "0000000001230064" },
            Router("0000000000000002") with { ActiveTimestamp = "0000000001240001" },
        ]));

        markdown.Should().Contain("`291 s + 50 ticks`").And.Contain("`292 s`");
    }

    [Theory]
    [InlineData("00000000012300")]
    [InlineData("zzzzzzzzzzzzzzzz")]
    [InlineData("00000000012300640000")]
    [InlineData("<script>alert(1)</script>")]
    [InlineData(null)]
    public void A_malformed_active_timestamp_is_not_rendered(string? value)
    {
        var markdown = Render(Status([Router("0000000000000001") with { ActiveTimestamp = value }]));

        markdown.Should().NotContain(" s`").And.NotContain("ticks").And.NotContain("script");
    }

    [Fact]
    public void The_group_of_the_configured_mesh_says_so_and_comes_first()
    {
        var markdown = Render(Status(
            [Router("0000000000000001", xp: OtherMesh, mesh: "Neighbour"), Router("0000000000000002")],
            configuredMesh: Mesh));

        markdown.Should().Contain("configured Thread source");
        markdown.IndexOf($"`{Mesh}`", StringComparison.Ordinal).Should().BeLessThan(markdown.IndexOf($"`{OtherMesh}`", StringComparison.Ordinal));
        markdown.Should().NotContain("serves the configured mesh");
    }

    [Fact]
    public void An_unserved_configured_mesh_is_reported_even_when_other_meshes_are_present()
    {
        var markdown = Render(Status([Router("0000000000000001", xp: OtherMesh, mesh: "Neighbour")], configuredMesh: Mesh));

        markdown.Should().Contain($"No border router on the LAN serves the configured mesh (`{Mesh}`)");
    }

    [Fact]
    public void Nothing_is_said_about_a_configured_mesh_when_none_is_configured()
    {
        Render(Status([Router("0000000000000001")])).Should().NotContain("configured mesh").And.NotContain("configured Thread source");
    }

    [Fact]
    public void The_configured_border_router_is_matched_by_its_border_agent_id()
    {
        var markdown = Render(Status(
            [Router("0000000000000001", agentId: AgentId, name: "Mine", restUrl: "http://192.0.2.20:8081"),
             Router("0000000000000002", agentId: "ff00ff00ff00ff00ff00ff00ff00ff00", name: "Neighbour hub")],
            configuredAgent: AgentId.ToUpperInvariant(), source: MatterThreadSources.BorderRouter));

        var line = markdown.Split('\n').Single(l => l.Contains("Configured border router"));
        line.Should().Contain("Mine").And.NotContain("Neighbour hub");
    }

    [Fact]
    public void No_router_is_called_configured_when_no_id_matches()
    {
        Render(Status([Router("0000000000000001", agentId: AgentId)], configuredAgent: "ff".PadRight(32, 'f')))
            .Should().NotContain("Configured border router");
    }

    [Fact]
    public void Two_partition_ids_within_one_mesh_are_called_partitioned()
    {
        var markdown = Render(Status([
            Router("0000000000000001", partition: "01020304"),
            Router("0000000000000002", partition: "0a0b0c0d"),
        ]));

        markdown.Should().Contain("Partitioned").And.Contain("2 partition ids").And.Contain("01020304").And.Contain("0a0b0c0d");
    }

    [Fact]
    public void One_partition_id_shared_or_missing_is_not_a_partition()
    {
        Render(Status([Router("0000000000000001"), Router("0000000000000002")])).Should().NotContain("Partitioned");
        Render(Status([Router("0000000000000001"), Router("0000000000000002", partition: null)])).Should().NotContain("Partitioned");
    }

    [Theory]
    [InlineData("detached")]
    [InlineData("disabled")]
    public void A_detached_router_with_its_own_partition_id_is_not_a_partition(string role)
    {
        Render(Status([
            Router("0000000000000001", partition: "01020304", role: "leader"),
            Router("0000000000000002", partition: "0a0b0c0d", role: role),
        ])).Should().NotContain("Partitioned");
    }

    [Fact]
    public void Two_partitions_among_attached_routers_are_still_called_partitioned_beside_a_detached_one()
    {
        Render(Status([
            Router("0000000000000001", partition: "01020304", role: "leader"),
            Router("0000000000000002", partition: "0a0b0c0d", role: "router"),
            Router("0000000000000003", partition: "ffffffff", role: "detached"),
        ])).Should().Contain("2 partition ids").And.NotContain("ffffffff");
    }

    [Fact]
    public void The_same_partition_id_in_two_meshes_is_two_meshes_not_a_partition()
    {
        Render(Status([
            Router("0000000000000001", partition: "01020304"),
            Router("0000000000000002", xp: OtherMesh, partition: "0a0b0c0d"),
        ])).Should().NotContain("Partitioned");
    }

    [Fact]
    public void A_verified_REST_URL_is_shown_for_the_operator_to_copy_and_nothing_unverified_is()
    {
        var markdown = Render(Status([
            Router("0000000000000001", restUrl: "http://192.0.2.20:8081"),
            Router("0000000000000002"),
        ]));

        markdown.Should().Contain("`http://192.0.2.20:8081`").And.Contain("threadBorderRouterUrl");
        Render(Status([Router("0000000000000002")])).Should().NotContain("http://");
    }

    [Fact]
    public void A_REST_URL_that_is_not_the_probe_s_own_shape_is_not_shown()
    {
        Render(Status([Router("0000000000000001", restUrl: "http://evil.example/steal?x=1")])).Should().NotContain("evil");
    }

    [Fact]
    public void Text_a_LAN_host_chose_cannot_become_markdown_structure()
    {
        var markdown = Render(Status([
            Router("0000000000000001", name: "[click](javascript:alert(1))|\n# heading", mesh: "![img](http://x/y.png)"),
        ]));

        markdown.Should().NotContain("[click]").And.NotContain("![").And.NotContain("](");
        markdown.Split('\n').Count(l => l.StartsWith('#')).Should().BeLessThan(5, "a name cannot start a heading of its own");
        markdown.Should().NotContain("javascript:");
    }

    [Fact]
    public void A_name_that_is_all_punctuation_still_leaves_the_router_identifiable_by_its_address()
    {
        Render(Status([Router("0000000000000001", name: "]]]")])).Should().Contain("`0000000000000001`");
    }

    [Fact]
    public void A_stock_name_with_a_hash_reads_as_written_and_still_cannot_start_a_heading()
    {
        var markdown = Render(Status([Router("0000000000000001", name: "OpenThread BorderRouter #F7B3\n# Title")]));

        markdown.Should().Contain("OpenThread BorderRouter #F7B3 # Title");
        markdown.Split('\n').Count(l => l.StartsWith('#')).Should().Be(2, "the section heading and the mesh heading only");
    }

    [Fact]
    public void A_router_with_a_member_missing_from_the_frame_is_shown_with_placeholders_and_does_not_throw()
    {
        var json = """
            {"isOnline":false,"source":"none","timestamp":"2026-09-30T09:00:00Z",
             "borderRouters":[{"instanceName":null,"extendedAddress":"0000000000000001","extendedPanId":null,"addresses":null},
                              null,
                              {"extendedAddress":"0000000000000002","extendedPanId":"dead00beef00cafe","addresses":["192.0.2.20"]}]}
            """;
        var status = JsonSerializer.Deserialize<MatterThreadStatusEvent>(json, MatterAdapterSessionFrames.PayloadOptions);

        var markdown = Render(status);

        markdown.Should().Contain("`0000000000000001`").And.Contain("`0000000000000002`").And.Contain("`192.0.2.20`")
            .And.Contain("unnamed").And.Contain("`unknown`");
    }

    [Fact]
    public async Task A_frame_with_a_null_router_or_null_addresses_reaches_the_plugin_without_throwing()
    {
        var harness = MatterStateHarness.Create();
        const string Frame = """
            {"isOnline":false,"source":"none","timestamp":"2026-09-30T09:00:00Z",
             "borderRouters":[{"instanceName":"Hub","extendedAddress":"0000000000000001","extendedPanId":"dead00beef00cafe","addresses":null},
                              null]}
            """;

        var twice = async () =>
        {
            await harness.Plugin.IngestAdapterDataFrameAsync(MatterAdapterSessionFrames.DataKinds.ThreadStatus, Frame);
            await harness.Plugin.IngestAdapterDataFrameAsync(MatterAdapterSessionFrames.DataKinds.ThreadStatus, Frame);
        };

        await twice.Should().NotThrowAsync("the second frame is compared with the first, router by router");
    }

    [Fact]
    public void Null_routers_are_dropped_and_null_addresses_defaulted_before_anything_reads_them()
    {
        var status = JsonSerializer.Deserialize<MatterThreadStatusEvent>("""
            {"isOnline":false,"source":"none","timestamp":"2026-09-30T09:00:00Z",
             "borderRouters":[null,{"extendedAddress":"0000000000000001","extendedPanId":"dead00beef00cafe","addresses":null}]}
            """, MatterAdapterSessionFrames.PayloadOptions);

        var cleaned = MatterPlugin.WithoutNullBorderRouters(status);

        cleaned!.BorderRouters.Should().ContainSingle().Which.Addresses.Should().BeEmpty();
    }

    [Fact]
    public async Task A_thread_status_that_names_no_source_is_dropped_with_a_warning()
    {
        var log = new List<(Microsoft.Extensions.Logging.LogLevel Level, string Message)>();
        var harness = MatterStateHarness.CreateWithLogger(new LevelCapturingLogger(log));

        await harness.Plugin.IngestAdapterDataFrameAsync(MatterAdapterSessionFrames.DataKinds.ThreadStatus,
            """{"isOnline":true,"source":" ","timestamp":"2026-09-30T09:00:00Z"}""");

        harness.Plugin.LastThreadStatus.Should().BeNull();
        log.Should().Contain(entry => entry.Level == Microsoft.Extensions.Logging.LogLevel.Warning
            && entry.Message.Contains("Dropped a Thread status that names no source.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_reachability_frame_with_a_null_node_reaches_the_plugin_without_throwing()
    {
        var harness = MatterStateHarness.Create();

        var deliver = () => harness.Plugin.IngestAdapterDataFrameAsync(
            MatterAdapterSessionFrames.DataKinds.NodeReachability,
            """{"nodes":[null,{"nodeId":1,"addressCount":1,"isReachable":true}],"timestamp":"2026-09-30T09:00:00Z"}""");

        await deliver.Should().NotThrowAsync();
    }

    private static Task DeliverAsync(MatterStateHarness harness, MatterThreadStatusEvent evt) =>
        harness.Plugin.IngestAdapterDataFrameAsync(
            MatterAdapterSessionFrames.DataKinds.ThreadStatus,
            JsonSerializer.Serialize(evt, MatterAdapterSessionFrames.PayloadOptions));

    [Fact]
    public async Task The_status_page_shows_the_section_and_the_list_changes_neither_health_nor_the_source()
    {
        var harness = MatterStateHarness.Create();
        await DeliverAsync(harness, Status(null, configuredMesh: OtherMesh, source: MatterThreadSources.BorderRouter));
        var before = harness.Plugin.GetHealth();
        var diagnosticsBefore = (await harness.Plugin.CollectAsync(CancellationToken.None))["threadBorderRouterStatus"];

        await DeliverAsync(harness, Status([Router("0000000000000001"), Router("0000000000000002", partition: "0a0b0c0d")],
            configuredMesh: OtherMesh, source: MatterThreadSources.BorderRouter));

        var report = harness.Plugin.GetHealth();
        (report.Status, report.Message).Should().Be((before.Status, before.Message));
        (await harness.Plugin.CollectAsync(CancellationToken.None))["threadBorderRouterStatus"].Should().Be(diagnosticsBefore);
        var markdown = (await harness.Plugin.BuildViewAsync("status", CancellationToken.None))!.Payload;
        markdown.Should().Contain("## Thread border routers on the LAN")
            .And.Contain("Partitioned")
            .And.Contain("No border router on the LAN serves the configured mesh");
    }

    [Fact]
    public async Task A_status_page_for_an_older_adapter_has_no_such_section()
    {
        var harness = MatterStateHarness.Create();
        await DeliverAsync(harness, Status(null));

        (await harness.Plugin.BuildViewAsync("status", CancellationToken.None))!.Payload
            .Should().NotContain("border routers on the LAN");
    }

    [Fact]
    public async Task Diagnostics_still_report_the_border_router_status_as_before()
    {
        var harness = MatterStateHarness.Create();
        await DeliverAsync(harness, Status([Router("0000000000000001")]));

        var data = await harness.Plugin.CollectAsync(CancellationToken.None);

        data["threadBorderRouterStatus"].Should().Be("none");
    }
}
