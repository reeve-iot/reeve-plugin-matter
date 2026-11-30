using AwesomeAssertions;
using Reeve.Matter.Protocol;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterThreadAcceptDecisionTests
{
    [Theory]
    [InlineData("borderRouter", false, "source-configured")]
    [InlineData("none", true, "network-present")]
    [InlineData("dataset", true, "source-configured")]
    public void Existing_sources_take_precedence(string source, bool imported, string expected)
    {
        MatterThreadAcceptDecision.Decide(source, imported, true, true, true).ToString().Should().Be(expected);
    }

    [Fact]
    public void Missing_status_or_browse_capability_cannot_verify_mesh()
    {
        MatterThreadAcceptDecision.Decide("none", false, false, true, false).ToString().Should().Be("cannot-verify");
        MatterThreadAcceptDecision.Decide("none", false, true, false, false).ToString().Should().Be("cannot-verify");
    }

    [Fact]
    public void A_recent_browsed_status_accepts_only_a_mesh_seen_on_the_lan()
    {
        MatterThreadAcceptDecision.Decide("none", false, true, true, true).ToString().Should().Be("accepted");
        MatterThreadAcceptDecision.Decide("none", false, true, true, false).ToString().Should().Be("mesh-not-seen");
    }

    [Fact]
    public void Absence_clock_resets_when_the_mesh_returns()
    {
        var started = DateTimeOffset.Parse("2026-10-13T10:00:00Z");
        var imported = new MatterImportedThreadNetwork("", started, "phone", null, "Home", "0102030405060708");
        var absent = Status([]);
        var seen = Status([Router("Home", "0102030405060708", "unrelated instance")]);
        MatterThreadStaleness.Decide(null, absent, imported, started, false).AbsentSince.Should().Be(started);
        MatterThreadStaleness.Decide(started, absent, imported, started.AddMinutes(29), false).Action
            .Should().Be(MatterThreadStaleness.Action.None);
        MatterThreadStaleness.Decide(started, absent, imported, started.AddMinutes(30), false).Action
            .Should().Be(MatterThreadStaleness.Action.Raise);
        MatterThreadStaleness.Decide(started, seen, imported, started.AddMinutes(40), true)
            .Should().Be(new MatterThreadStaleness.Decision(null, MatterThreadStaleness.Action.Clear, false));
    }

    [Fact]
    public void Non_browsing_status_does_not_start_absence_and_network_name_detects_a_reformed_mesh()
    {
        var started = DateTimeOffset.Parse("2026-10-13T10:00:00Z");
        var imported = new MatterImportedThreadNetwork("", started, "phone", null, "Home", "0102030405060708");
        MatterThreadStaleness.Decide(null, Status(null), imported, started, false).AbsentSince.Should().BeNull();
        var reformed = Status([Router("Home", "1112131415161718", "another hub instance")]);
        MatterThreadStaleness.Decide(started, reformed, imported, started.AddMinutes(30), false)
            .HubMayHaveFormedNewNetwork.Should().BeTrue();
    }

    private static MatterThreadStatusEvent Status(IReadOnlyList<MatterBorderRouter>? routers) =>
        new(false, "Home", null, DateTimeOffset.UtcNow) { BorderRouters = routers };

    private static MatterBorderRouter Router(string name, string pan, string instance) =>
        new(instance, "AABBCCDDEEFF0011", pan) { NetworkName = name };
}
