using System.Text.Json;
using System.Text.RegularExpressions;
using AwesomeAssertions;
using Reeve.Adapters.Protocol;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterEndpointValuesViewTests
{
    private const ulong NodeId = 0xC3;
    private const uint Descriptor = MatterClusterMapper.ClusterDescriptor;
    private const uint BasicInformation = 0x0028;
    private const uint PowerSource = 0x002F;
    private const uint WiFiDiagnostics = 0x0036;
    private const uint AccessControl = 0x001F;
    private const uint OperationalCredentials = 0x003E;
    private const uint RelativeHumidity = 0x0405;
    private static readonly DateTimeOffset ReceivedAt = new(2026, 9, 19, 12, 0, 0, TimeSpan.Zero);
    private static readonly WorkloadInstanceRef Instance =
        new(Guid.Parse("11111111-2222-3333-4444-555555555555"), MatterPlugin.AdapterWorkloadId);

    private static StoredEndpointStructure Endpoint(ushort id, string outcome, params uint[] clusters) =>
        new(id, [], clusters, DescriptorRead: true, outcome);

    private static async Task<MatterStateHarness> HolderAsync(
        StoredEndpointStructure[] structure)
    {
        var harness = MatterStateHarness.CreateWithTime();
        harness.Host.WithObservationView(new ObservationFreshness(
            ObservationAvailability.Local, Complete: true, BehindOwner: null, OwnerPaused: false));
        await harness.Plugin.FabricStore.SaveNodeAsync(
            harness.MakeNode(NodeId) with { EndpointStructure = structure }, CancellationToken.None);
        return harness;
    }

    private static void Seed(MatterStateHarness harness, ushort endpoint, uint cluster, string attributes) =>
        MatterPluginTestSeam.SeedAccumulatorCluster(harness.Plugin, $"{NodeId}:{endpoint}", cluster, attributes);

    private static async Task<string> EndpointsAsync(MatterStateHarness harness) =>
        (await harness.Plugin.BuildViewAsync(MatterEndpointView.ViewId, CancellationToken.None))!.Payload;

    private static StoredEndpointStructure[] ThermostatNode() =>
    [
        Endpoint(0, MatterEndpointOutcomes.Root, Descriptor, BasicInformation),
        Endpoint(1, MatterEndpointOutcomes.Device, Descriptor, MatterClusterMapper.ClusterThermostat, RelativeHumidity),
    ];

    [Fact]
    public async Task A_thermostat_endpoint_shows_its_decoded_values()
    {
        var harness = await HolderAsync(ThermostatNode());
        Seed(harness, 1, MatterClusterMapper.ClusterThermostat, """{"0":2632,"28":4}""");
        Seed(harness, 1, RelativeHumidity, """{"0":3890}""");

        var payload = await EndpointsAsync(harness);

        payload.Should().Contain("**Thermostat** (0x0201)");
        payload.Should().Contain("| Attribute | Raw | Readable |");
        payload.Should().Contain("| Local temperature | 2632 | 26.32 °C |");
        payload.Should().Contain("| System mode | 4 | Heat |");
        payload.Should().Contain("38.9 %");
    }

    [Fact]
    public async Task Readable_is_left_empty_exactly_when_it_would_repeat_the_raw_value()
    {
        var harness = await HolderAsync(
        [
            Endpoint(0, MatterEndpointOutcomes.Root, Descriptor, OperationalCredentials),
            Endpoint(1, MatterEndpointOutcomes.Device, Descriptor, MatterClusterMapper.ClusterThermostat),
        ]);
        Seed(harness, 0, OperationalCredentials, """{"2":5}""");
        Seed(harness, 1, MatterClusterMapper.ClusterThermostat, """{"0":2632,"28":4}""");

        var payload = await EndpointsAsync(harness);

        var rows = payload.Split('\n')
            .Where(l => l.StartsWith("| ", StringComparison.Ordinal) && !l.StartsWith("| `", StringComparison.Ordinal)
                && !l.StartsWith("| Attribute |", StringComparison.Ordinal) && !l.StartsWith("| Cluster |", StringComparison.Ordinal))
            .Select(l => l.Trim('|').Split('|').Select(c => c.Trim()).ToArray())
            .ToDictionary(c => c[0]);
        rows["Supported fabrics"][1].Should().Be("5");
        rows["Supported fabrics"][2].Should().BeEmpty("nothing was decoded, so there is nothing to read beside it");
        rows["System mode"][2].Should().Be("Heat");
        rows["Local temperature"][2].Should().Be("26.32 °C");
        rows.Values.Should().NotBeEmpty().And.OnlyContain(c => c[2].Length == 0 || c[2] != c[1]);
    }

    [Fact]
    public async Task The_cluster_table_names_each_standard_cluster()
    {
        var harness = await HolderAsync(ThermostatNode());

        var payload = await EndpointsAsync(harness);

        payload.Should().Contain("| Cluster | Name | Class | Owner |");
        payload.Should().Contain("| `0x0201` | Thermostat |");
        payload.Should().Contain("| `0x0028` | Basic information |");
    }

    [Fact]
    public async Task Endpoint_zero_shows_the_values_of_the_node_itself()
    {
        var harness = await HolderAsync(ThermostatNode());
        Seed(harness, 0, BasicInformation, """{"1":"Acme","3":"Thermo 3000"}""");

        var payload = await EndpointsAsync(harness);

        payload.Should().Contain("**Basic information** (0x0028)");
        payload.Should().Contain("| Vendor name | `\"Acme\"` | `Acme` |");
        payload.Should().Contain("| Product name | `\"Thermo 3000\"` | `Thermo 3000` |");
    }

    [Fact]
    public async Task Endpoint_zero_power_source_shows_the_values_held_on_the_battery_target()
    {
        var harness = await HolderAsync(
        [
            Endpoint(0, MatterEndpointOutcomes.Root, Descriptor, PowerSource),
            Endpoint(1, MatterEndpointOutcomes.Device, Descriptor, MatterClusterMapper.ClusterThermostat),
        ]);
        Seed(harness, 1, PowerSource, """{"14":0,"17":true}""");
        BatteryTargets(harness.Plugin)[NodeId] = new[] { $"{NodeId}:1" };

        var payload = await EndpointsAsync(harness);

        var root = payload[payload.IndexOf("### ep0", StringComparison.Ordinal)..payload.IndexOf("### ep1", StringComparison.Ordinal)];
        root.Should().Contain("**Power source** (0x002F)");
        root.Should().Contain("| Bat present | true | yes |");
    }

    [Fact]
    public async Task Secrets_in_the_accumulator_never_reach_the_page()
    {
        var harness = await HolderAsync(
        [
            Endpoint(0, MatterEndpointOutcomes.Root, Descriptor, AccessControl, OperationalCredentials, WiFiDiagnostics),
        ]);
        Seed(harness, 0, OperationalCredentials,
            """{"0":[{"1":"deadbeefnoc"}],"2":5,"4":["cafebabecert"],"6":"feedfacekey"}""");
        Seed(harness, 0, AccessControl, """{"0":[{"1":5,"2":2,"3":["acl-subject-77"]}]}""");
        Seed(harness, 0, WiFiDiagnostics, """{"0":"aabbccddeeff","4":-61}""");

        var payload = await EndpointsAsync(harness);

        payload.Should().Contain("| Supported fabrics | 5 |");
        payload.Should().Contain("| Rssi | -61 ");
        payload.Should().NotContain("deadbeefnoc").And.NotContain("cafebabecert").And.NotContain("feedfacekey")
            .And.NotContain("acl-subject-77").And.NotContain("aabbccddeeff");
        payload.Should().NotContain("Access control");
        payload.Should().Contain("Not shown: 3 attributes (lists, records, raw bytes or restricted)");
        payload.Should().Contain("Not shown: 1 attribute (lists, records, raw bytes or restricted)");
    }

    [Fact]
    public async Task Device_text_cannot_open_a_column_or_a_tag()
    {
        var harness = await HolderAsync(ThermostatNode());
        Seed(harness, 0, BasicInformation, """{"1":"Acme|<b>bold</b>_x"}""");

        var payload = await EndpointsAsync(harness);

        MarkdownProbe.OutsideCodeSpans(payload).Should().NotContain("<b>").And.NotContain("bold");
        var row = payload.Split('\n').Single(l => l.StartsWith("| Vendor name |", StringComparison.Ordinal));
        TablePatterns.UnescapedPipe().Count(row).Should().Be(4, "an unescaped pipe would add a column");
        row.Should().Contain("Acme\\|");
    }

    [Fact]
    public async Task Device_text_with_a_backtick_and_a_tag_stays_inside_its_code_span()
    {
        var harness = await HolderAsync(ThermostatNode());
        Seed(harness, 0, BasicInformation, JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["1"] = "a`b``c<script>alert(1)</script>",
        }));

        var payload = await EndpointsAsync(harness);

        var row = payload.Split('\n').Single(l => l.StartsWith("| Vendor name |", StringComparison.Ordinal));
        MarkdownProbe.OutsideCodeSpans(row).Should().NotContain("script").And.NotContain("alert");
        row.Should().Contain("<script>alert(1)</script>", "inside a code span it is text, not a tag");
    }

    [Fact]
    public async Task Device_text_that_starts_and_ends_with_a_backtick_is_padded_so_it_cannot_fuse_with_the_fence()
    {
        var harness = await HolderAsync(ThermostatNode());
        Seed(harness, 0, BasicInformation, """{"1":"`x`"}""");

        var payload = await EndpointsAsync(harness);

        payload.Should().Contain("| `` `x` `` |");
    }

    [Fact]
    public async Task A_device_supplied_url_is_never_left_where_a_renderer_would_link_it()
    {
        var harness = await HolderAsync(ThermostatNode());
        Seed(harness, 0, BasicInformation, """{"13":"https://vendor.example/setup?x=1"}""");

        var payload = await EndpointsAsync(harness);

        payload.Should().Contain("vendor.example/setup");
        MarkdownProbe.OutsideCodeSpans(payload).Should().NotContain("vendor.example");
    }

    [Fact]
    public async Task Each_endpoint_names_its_device_types_when_the_model_does()
    {
        var harness = await HolderAsync(
        [
            new StoredEndpointStructure(0, [0x0016], [Descriptor], DescriptorRead: true, MatterEndpointOutcomes.Root),
            new StoredEndpointStructure(1, [0x0301, 0x0016, 0xFFF1], [Descriptor], DescriptorRead: true, MatterEndpointOutcomes.Device),
            new StoredEndpointStructure(2, [0xFFF1], [Descriptor], DescriptorRead: true, MatterEndpointOutcomes.Utility),
        ]);

        var payload = await EndpointsAsync(harness);

        var ep0 = payload[payload.IndexOf("### ep0", StringComparison.Ordinal)..payload.IndexOf("### ep1", StringComparison.Ordinal)];
        ep0.Should().Contain("Device type: Root node");
        var ep1 = payload[payload.IndexOf("### ep1", StringComparison.Ordinal)..payload.IndexOf("### ep2", StringComparison.Ordinal)];
        ep1.Should().Contain("Device types: Thermostat, Root node");
        payload[payload.IndexOf("### ep2", StringComparison.Ordinal)..].Should().NotContain("Device type");
    }

    [Fact]
    public async Task The_four_global_lists_are_not_counted_as_hidden_attributes()
    {
        var harness = await HolderAsync(ThermostatNode());
        Seed(harness, 1, MatterClusterMapper.ClusterThermostat,
            """{"0":2632,"65528":[],"65529":[],"65530":[],"65531":[0,1],"65532":1}""");

        var payload = await EndpointsAsync(harness);

        payload.Should().Contain("| Local temperature | 2632 | 26.32 °C |");
        payload.Should().NotContain("Not shown");
    }

    [Fact]
    public async Task Only_the_root_endpoint_borrows_the_power_source_held_on_the_battery_target()
    {
        var harness = await HolderAsync(
        [
            Endpoint(0, MatterEndpointOutcomes.Root, Descriptor, PowerSource),
            Endpoint(1, MatterEndpointOutcomes.Device, Descriptor, MatterClusterMapper.ClusterThermostat),
            Endpoint(2, MatterEndpointOutcomes.Device, Descriptor, PowerSource),
        ]);
        Seed(harness, 1, PowerSource, """{"14":0,"17":true}""");
        BatteryTargets(harness.Plugin)[NodeId] = new[] { $"{NodeId}:1" };

        var payload = await EndpointsAsync(harness);

        var ep0 = payload[payload.IndexOf("### ep0", StringComparison.Ordinal)..payload.IndexOf("### ep1", StringComparison.Ordinal)];
        ep0.Should().Contain("| Bat present | true | yes |");
        payload[payload.IndexOf("### ep2", StringComparison.Ordinal)..].Should().NotContain("Bat present");
    }

    [Fact]
    public async Task A_page_lists_at_most_three_thousand_values_and_counts_the_rest()
    {
        var harness = MatterStateHarness.CreateWithTime();
        int[] ids =
            [.. Enumerable.Range(0, 10), .. Enumerable.Range(16, 13), 30, 35, 36, 37, 41, 48, 49, 50,
             .. Enumerable.Range(52, 7), .. Enumerable.Range(64, 8), .. Enumerable.Range(74, 4), 82, 83, 86, 65532, 65533];
        var attributes = ids.Select(a => (uint)a).ToArray();
        var thermostat = "{" + string.Join(",", attributes.Select(a => $"\"{a}\":0")) + "}";
        var nodes = Enumerable.Range(1, 60).Select(i => harness.MakeNode((ulong)i) with
        {
            EndpointStructure = [Endpoint(1, MatterEndpointOutcomes.Device, MatterClusterMapper.ClusterThermostat)],
        }).ToArray();
        var values = new MatterValueView(
            MatterValueSource.HoldsSession, Complete: true, OwnerPaused: false, ReceivedAt,
            new Dictionary<ulong, DateTimeOffset>(), new Dictionary<ulong, string>(), new Dictionary<ulong, ushort>(),
            _ => new Dictionary<uint, string> { [MatterClusterMapper.ClusterThermostat] = thermostat });

        var payload = MatterEndpointView.Render(nodes, packs: null, values);

        var rows = payload.Split('\n').Count(l =>
            l.StartsWith("| ", StringComparison.Ordinal) && !l.StartsWith("| `", StringComparison.Ordinal)
            && !l.StartsWith("| Attribute |", StringComparison.Ordinal) && !l.StartsWith("| Cluster |", StringComparison.Ordinal));
        rows.Should().Be(3000);
        TablePatterns.MoreValues().Matches(payload).Select(m => int.Parse(m.Groups[1].Value)).Sum()
            .Should().Be(60 * attributes.Length - 3000);
    }

    [Fact]
    public async Task A_replica_that_cannot_hold_values_says_the_owner_shows_them()
    {
        var harness = MatterStateHarness.CreateWithTime();
        harness.Adapter.Ownership = WorkloadSessionOwnership.Remote;
        await harness.Plugin.FabricStore.SaveNodeAsync(
            harness.MakeNode(NodeId) with { EndpointStructure = ThermostatNode() }, CancellationToken.None);
        Seed(harness, 1, MatterClusterMapper.ClusterThermostat, """{"0":2632}""");

        var payload = await EndpointsAsync(harness);

        payload.Should().Contain("Values are shown by the owner replica.");
        payload.Should().NotContain("| Attribute | Raw | Readable |").And.NotContain("26.32");
    }

    [Fact]
    public async Task A_single_replica_that_holds_nothing_replicated_says_it_shows_what_it_last_received()
    {
        var harness = MatterStateHarness.CreateWithTime();
        await harness.Plugin.FabricStore.SaveNodeAsync(
            harness.MakeNode(NodeId) with { EndpointStructure = ThermostatNode() }, CancellationToken.None);
        Seed(harness, 1, MatterClusterMapper.ClusterThermostat, """{"0":2632}""");

        var payload = await EndpointsAsync(harness);

        payload.Should().Contain("Values: what this replica last received.");
        payload.Should().Contain("Complete: yes.");
        payload.Should().Contain("| Local temperature | 2632 | 26.32 °C |");
    }

    [Fact]
    public async Task The_replica_holding_the_session_says_so_and_dates_each_nodes_last_report()
    {
        var harness = await HolderAsync(ThermostatNode());
        await harness.Plugin.ObserveAsync(KeepAlive(), CancellationToken.None);

        var payload = await EndpointsAsync(harness);

        payload.Should().Contain("this replica holds the adapter session");
        payload.Should().Contain("Complete: yes.");
        payload.Should().Contain("- Last report: 2026-09-19 12:00:00 UTC");
    }

    [Fact]
    public async Task A_copy_from_the_owner_says_it_is_a_copy_and_whether_it_is_complete()
    {
        var harness = MatterStateHarness.CreateWithTime();
        harness.Host.WithObservationView(new ObservationFreshness(
            ObservationAvailability.Replicated, Complete: false, BehindOwner: TimeSpan.Zero, OwnerPaused: false));
        harness.Adapter.Ownership = WorkloadSessionOwnership.Remote;
        await harness.Plugin.FabricStore.SaveNodeAsync(
            harness.MakeNode(NodeId) with { EndpointStructure = ThermostatNode() }, CancellationToken.None);
        Seed(harness, 1, MatterClusterMapper.ClusterThermostat, """{"0":2632}""");
        await harness.Plugin.ObserveAsync(KeepAlive(node: NodeId + 1), CancellationToken.None);

        var payload = await EndpointsAsync(harness);

        payload.Should().Contain("a copy from the replica that holds the adapter session");
        payload.Should().Contain("Complete: no — some frames never arrived.");
        payload.Should().Contain("| Local temperature | 2632 | 26.32 °C |");
        payload.Should().Contain("- Last report: none received by this replica");
    }

    private static AdapterObservation KeepAlive(ulong node = NodeId) => new(
        Instance, SessionId: Guid.Empty, Sequence: 1, FrameKind: MatterAdapterSessionFrames.DataKinds.SubscriptionKeepAlive,
        PayloadJson: JsonSerializer.Serialize(
            new MatterSubscriptionKeepAliveEvent(
                CorrelationId: Guid.NewGuid(), SubscriptionId: 42, NodeId: node, EndpointId: 1,
                ClusterId: MatterClusterMapper.ClusterOnOff, Timestamp: ReceivedAt),
            MatterAdapterSessionFrames.PayloadOptions),
        MessageId: "m1", ReceivedAtUtc: ReceivedAt);

    private static CheckpointMap<ulong, IReadOnlyList<string>> BatteryTargets(MatterPlugin plugin) =>
        (CheckpointMap<ulong, IReadOnlyList<string>>)typeof(MatterPlugin)
            .GetField("_nodeBatteryTargets", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .GetValue(plugin)!;
}
