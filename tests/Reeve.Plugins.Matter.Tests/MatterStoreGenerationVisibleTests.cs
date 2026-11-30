using AwesomeAssertions;
using Reeve.Matter.Protocol;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterStoreGenerationVisibleTests
{
    private static readonly byte[] StoreBytes = "SUPER-SECRET-FABRIC-KEY-MATERIAL"u8.ToArray();

    [Fact]
    public async Task A_fresh_install_says_so_rather_than_showing_generation_zero()
    {
        var harness = MatterStateHarness.Create();

        var markdown = await StatusMarkdownAsync(harness);

        markdown.Should().Contain("## Adapter store");
        markdown.Should().Contain("Nothing persisted yet");
        markdown.Should().NotContain("**Generation:**");
    }

    [Fact]
    public async Task After_a_save_the_view_shows_the_generation_writer_and_size()
    {
        var harness = MatterStateHarness.Create();
        var writer = Guid.NewGuid();
        await SaveAsync(harness, writer, expectedGeneration: 0);

        var markdown = await StatusMarkdownAsync(harness);

        markdown.Should().Contain("**Generation:** 1");
        markdown.Should().Contain(writer.ToString());
        markdown.Should().Contain($"{StoreBytes.Length:N0} bytes");
    }

    [Fact]
    public async Task The_generation_advances_with_each_save_so_a_restore_is_recognisable()
    {
        var harness = MatterStateHarness.Create();
        var writer = Guid.NewGuid();
        await SaveAsync(harness, writer, expectedGeneration: 0);
        await SaveAsync(harness, writer, expectedGeneration: 1);
        await SaveAsync(harness, writer, expectedGeneration: 2);

        (await StatusMarkdownAsync(harness)).Should().Contain("**Generation:** 3");
    }

    [Fact]
    public async Task A_second_writer_is_visible_because_two_alternating_ids_are_split_brain()
    {
        var harness = MatterStateHarness.Create();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        await SaveAsync(harness, first, expectedGeneration: 0);
        await SaveAsync(harness, second, expectedGeneration: 1);

        var markdown = await StatusMarkdownAsync(harness);

        markdown.Should().Contain(second.ToString(), "the LAST writer is the one that won");
        markdown.Should().NotContain(first.ToString());
    }

    [Fact]
    public async Task The_store_bytes_never_reach_the_view()
    {
        var harness = MatterStateHarness.Create();
        await SaveAsync(harness, Guid.NewGuid(), expectedGeneration: 0);

        var markdown = await StatusMarkdownAsync(harness);

        markdown.Should().NotContain("SUPER-SECRET");
        markdown.Should().NotContain(Convert.ToBase64String(StoreBytes));
        typeof(MatterKvStoreStatus).GetProperties()
            .Select(p => p.Name)
            .Should().BeEquivalentTo(["Generation", "WriterId", "UpdatedUtc", "StoreBytes"]);
    }

    private static async Task SaveAsync(MatterStateHarness harness, Guid writerId, long expectedGeneration)
    {
        var response = await harness.Plugin.KvStore.HandleAsync(new MatterKvRequest(
            RequestId: Guid.NewGuid(),
            Op: MatterKvOps.Save,
            WriterId: writerId,
            ExpectedGeneration: expectedGeneration,
            Store: StoreBytes));

        response.Success.Should().BeTrue("the fixture's own save must land, or the assertions below are vacuous");
    }

    private static async Task<string> StatusMarkdownAsync(MatterStateHarness harness)
    {
        var content = await harness.Plugin.BuildViewAsync("status", CancellationToken.None);
        content.Should().NotBeNull();
        return content!.Payload;
    }
}
