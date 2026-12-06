using System.Text.RegularExpressions;
using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Reeve.Adapters.Protocol;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterOtaViewSectionTests
{
    private const string Heading = "## Firmware updates";

    [Fact]
    public async Task Every_node_with_an_update_is_listed_with_the_versions_involved()
    {
        var plugin = BuildPlugin();
        Respond(plugin, new MatterOtaAvailableResponse(Guid.NewGuid(), true, [
            new MatterOtaAvailableUpdate(7UL, 1, "1.0.1.0", 2, "1.0.2.0", null, "dcl-prod", 640_000),
            new MatterOtaAvailableUpdate(9UL, 3, "1.0.3.0", 4, "1.0.4.0", null, "dcl-prod", null),
        ]));

        var markdown = await RenderAsync(plugin);

        markdown.Should().Contain(Heading);
        markdown.Should().Contain("1.0.1.0").And.Contain("1.0.2.0");
        markdown.Should().Contain("1.0.3.0").And.Contain("1.0.4.0");
    }

    [Fact]
    public async Task The_section_points_at_the_action_that_installs_them()
    {
        var plugin = BuildPlugin();
        Respond(plugin, new MatterOtaAvailableResponse(Guid.NewGuid(), true, [
            new MatterOtaAvailableUpdate(7UL, 1, "1.0.1.0", 2, "1.0.2.0", null, "dcl-prod", null),
        ]));

        var markdown = await RenderAsync(plugin);

        markdown.Should().Contain(new MatterOtaActionFlow(plugin).Label);
    }

    [Fact]
    public async Task A_release_notes_link_is_carried_through_when_the_ledger_published_one()
    {
        var plugin = BuildPlugin();
        Respond(plugin, new MatterOtaAvailableResponse(Guid.NewGuid(), true, [
            new MatterOtaAvailableUpdate(
                7UL, 1, "1.0.1.0", 2, "1.0.2.0", "https://example.invalid/notes", "dcl-prod", null),
        ]));

        (await RenderAsync(plugin)).Should().Contain("https://example.invalid/notes");
    }

    [Fact]
    public async Task An_empty_answer_is_not_reported_as_every_device_being_current()
    {
        var plugin = BuildPlugin();
        Respond(plugin, new MatterOtaAvailableResponse(Guid.NewGuid(), true, []));

        var markdown = await RenderAsync(plugin);

        markdown.Should().Contain(Heading);
        markdown.ToLowerInvariant().Should().NotContain("up to date");
        markdown.ToLowerInvariant().Should().Contain("no updates known");
    }

    [Fact]
    public async Task An_empty_answer_says_which_three_things_it_could_mean()
    {
        var plugin = BuildPlugin();
        Respond(plugin, new MatterOtaAvailableResponse(Guid.NewGuid(), true, []));

        var markdown = (await RenderAsync(plugin)).ToLowerInvariant();

        markdown.Should().Contain("newest");
        markdown.Should().Contain("published");
        markdown.Should().Contain("checked");
    }

    [Fact]
    public async Task An_adapter_that_cannot_be_reached_degrades_the_section_and_leaves_the_page_standing()
    {
        var plugin = BuildPlugin();

        var markdown = await RenderAsync(plugin);

        markdown.Should().Contain(Heading);
        markdown.Should().Contain("## Reachability", "one unreachable section must not take the page down");
    }

    [Fact]
    public async Task An_adapter_that_never_answers_degrades_the_section_rather_than_stalling_the_page()
    {
        var plugin = BuildPlugin();
        MatterPluginTestSeam.InjectAutoResponder(plugin, _ => null);

        var markdown = await RenderAsync(plugin);

        markdown.Should().Contain(Heading);
        markdown.Should().Contain("## Reachability");
    }

    [Fact]
    public async Task A_degraded_section_says_it_is_unknown_rather_than_showing_an_empty_list()
    {
        var plugin = BuildPlugin();
        MatterPluginTestSeam.InjectAutoResponder(plugin, _ => null);

        var section = SectionOf(await RenderAsync(plugin)).ToLowerInvariant();

        section.Should().Contain("unavailable");
        section.Should().Contain("says nothing about", "silence about firmware is not a fact about firmware");
        section.Should().NotContain("no updates known");
    }

    [Fact]
    public async Task A_vendor_version_string_carrying_a_pipe_cannot_shift_the_table_columns()
    {
        var plugin = BuildPlugin();
        Respond(plugin, new MatterOtaAvailableResponse(Guid.NewGuid(), true, [
            new MatterOtaAvailableUpdate(7UL, 1, "1.4.2 | RC", 2, "1.5.0", null, "dcl-prod", 3_145_728),
        ]));

        var row = SectionOf(await RenderAsync(plugin))
            .Split('\n')
            .Single(line => line.StartsWith("| 7 ", StringComparison.Ordinal));

        CellsOf(row).Should().HaveCount(7, "five cells, and the row's own leading and trailing bar");
        row.Should().Contain("1.4.2");
    }

    [Fact]
    public async Task A_release_notes_link_carrying_a_pipe_cannot_shift_them_either()
    {
        var plugin = BuildPlugin();
        Respond(plugin, new MatterOtaAvailableResponse(Guid.NewGuid(), true, [
            new MatterOtaAvailableUpdate(
                7UL, 1, "1.0.1", 2, "1.0.2", "https://example.invalid/n?a=1|b=2", "dcl-prod", null),
        ]));

        var row = SectionOf(await RenderAsync(plugin))
            .Split('\n')
            .Single(line => line.StartsWith("| 7 ", StringComparison.Ordinal));

        CellsOf(row).Should().HaveCount(7);
    }

    private static string[] CellsOf(string row) => TablePatterns.UnescapedPipe().Split(row);

    private static string SectionOf(string markdown)
    {
        var start = markdown.IndexOf(Heading, StringComparison.Ordinal);
        start.Should().BeGreaterThanOrEqualTo(0, "the section must always render");
        var next = markdown.IndexOf("\n## ", start + Heading.Length, StringComparison.Ordinal);
        return next < 0 ? markdown[start..] : markdown[start..next];
    }

    private static async Task<string> RenderAsync(MatterPlugin plugin)
    {
        var view = await plugin.BuildViewAsync("status", CancellationToken.None);
        return view!.Payload!;
    }

    private static void Respond(MatterPlugin plugin, MatterOtaAvailableResponse response) =>
        MatterPluginTestSeam.InjectAutoResponder(plugin, command =>
            command.CommandKind == MatterAdapterSessionFrames.CommandKinds.OtaAvailable
                ? TestWire.Serialize(response with { CorrelationId = command.CorrelationId })
                : null);

    private static MatterPlugin BuildPlugin()
    {
        var auditSink = Substitute.For<IPluginAuditSink>();
        auditSink.WriteAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Guid?>(), Arg.Any<Guid?>(),
            Arg.Any<object?>(), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);

        var host = Substitute.For<IPluginHostServices>();
        host.Logger.Returns(NullLogger.Instance);
        host.AuditSink.Returns(auditSink);
        host.WithObjectStorage(new FakeObjectStorage());

        return new MatterPlugin(
            Guid.NewGuid(),
            new Dictionary<string, string>(),
            host);
    }
}
