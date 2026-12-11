using AwesomeAssertions;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterStatusPageSectionsTests
{
    private const ulong NodeId = 0x71;

    [Fact]
    public async Task The_page_lists_its_sections_in_order_and_says_when_no_fabric_exists_yet()
    {
        var harness = await DiscoverLightAsync();

        var markdown = await StatusMarkdownAsync(harness);

        SectionOrder(markdown).Should().Equal(
            "# Matter", "## Fabric", "## Thread", "## Reachability", "## Adapter store",
            "## Commissioned devices", "## Fabric admin");
        Section(markdown, "## Fabric").Should().Contain("_No fabric yet — commission a device to create the Matter fabric._");
        Section(markdown, "## Commissioned devices").Should().Contain($"| `{NodeId}` (`0x{NodeId:X}`) |");
        Section(markdown, "## Fabric admin").Should().Contain("_No fabric yet");
    }

    [Fact]
    public async Task With_a_fabric_the_admin_section_counts_the_nodes_and_warns_when_the_controller_is_no_admin()
    {
        var harness = await DiscoverLightAsync();
        var created = new DateTimeOffset(2026, 3, 4, 5, 6, 0, TimeSpan.Zero);
        await harness.FabricStore().SaveFabricAsync(
            new StoredFabric(Guid.NewGuid(), "home", created, created), CancellationToken.None);
        harness.Adapter.SetClusterForEndpoint(0, MatterClusterMapper.ClusterAccessControl,
            """{"0":[{"1":3,"2":2,"3":null,"254":1}]}""");

        var markdown = await StatusMarkdownAsync(harness);

        Section(markdown, "## Fabric").Should().Contain("- **Created:** 2026-03-04 05:06 UTC");
        var admin = Section(markdown, "## Fabric admin");
        admin.Should().Contain("- **Nodes commissioned:** 1");
        admin.Should().Contain("controller admin entry present: **no** ⚠ (ACL entries: 1)");
        admin.Should().Contain("this hub may have lost admin access to the device.");
    }

    [Fact]
    public async Task Without_an_answer_from_the_node_the_admin_section_says_the_access_control_entry_was_not_read()
    {
        var harness = await DiscoverLightAsync();
        var created = new DateTimeOffset(2026, 3, 4, 5, 6, 0, TimeSpan.Zero);
        await harness.FabricStore().SaveFabricAsync(
            new StoredFabric(Guid.NewGuid(), "home", created, created), CancellationToken.None);

        var admin = Section(await StatusMarkdownAsync(harness), "## Fabric admin");

        admin.Should().Contain("- _AccessControl entry not read (node offline or ACL unavailable)._");
    }

    private static async Task<MatterStateHarness> DiscoverLightAsync()
    {
        var harness = MatterStateHarness.Create();
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterDescriptor, """{"0":[{"0":256,"1":2}],"1":[6,29]}""");
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");
        await harness.Plugin.EmitDiscoveryForNodeAsync(harness.MakeNode(NodeId), "Light", CancellationToken.None);
        return harness;
    }

    private static async Task<string> StatusMarkdownAsync(MatterStateHarness harness)
    {
        var content = await harness.Plugin.BuildViewAsync("status", CancellationToken.None);
        content.Should().NotBeNull();
        return content!.Payload;
    }

    private static readonly string[] Headings =
    [
        "# Matter", "## Fabric", "## Thread", "## Reachability", "## Adapter store", "## Commissioned devices",
        "## Fabric admin",
    ];

    private static List<string> Lines(string markdown) => markdown.Split('\n').Select(line => line.TrimEnd('\r')).ToList();

    private static List<string> SectionOrder(string markdown) => Lines(markdown).Where(Headings.Contains).ToList();

    private static string Section(string markdown, string heading)
    {
        var lines = Lines(markdown);
        var start = lines.IndexOf(heading);
        start.Should().BeGreaterThanOrEqualTo(0, $"the page has a '{heading}' section");
        var end = lines.FindIndex(start + 1, line => line.StartsWith("## ", StringComparison.Ordinal));
        return string.Join('\n', lines.Skip(start + 1).Take((end < 0 ? lines.Count : end) - start - 1));
    }
}
