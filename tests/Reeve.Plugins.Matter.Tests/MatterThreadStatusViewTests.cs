using AwesomeAssertions;
using Reeve.Matter.Protocol;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterThreadStatusViewTests
{
    [Theory]
    [InlineData("sharing-code", "imported from a sharing code")]
    [InlineData("phone", "from the phone")]
    public void Imported_network_status_shows_origin_date_identity_and_shadowing(string origin, string expectedOrigin)
    {
        var imported = new MatterImportedThreadNetwork("secret", DateTimeOffset.Parse("2026-10-13T00:00:00Z"),
            origin, Guid.NewGuid(), "Home mesh", "0102030405060708");
        var status = new MatterThreadStatusEvent(true, "Other mesh", null,
            DateTimeOffset.Parse("2026-10-13T00:01:00Z")) { Source = MatterThreadSources.Dataset };

        var lines = MatterThreadStatusView.MarkdownLines(status, imported, shadowed: true);

        lines.Should().Contain(line => line.Contains(expectedOrigin) && line.Contains("2026-10-13"));
        lines.Should().Contain(line => line.Contains("Home mesh"));
        lines.Should().Contain(line => line.Contains("0102030405060708"));
        lines.Should().Contain(line => line.Contains("shadowed"));
    }

    [Fact]
    public void The_same_extended_pan_id_reads_alike_in_the_status_and_the_imported_record()
    {
        var imported = new MatterImportedThreadNetwork("secret", DateTimeOffset.Parse("2026-10-13T00:00:00Z"),
            "phone", Guid.NewGuid(), "Home mesh", "A1B2C3D4E5F60718");
        var status = new MatterThreadStatusEvent(true, "Home mesh", null,
            DateTimeOffset.Parse("2026-10-13T00:01:00Z"))
        { Source = MatterThreadSources.Imported, ConfiguredExtendedPanId = "a1b2c3d4e5f60718" };

        var lines = MatterThreadStatusView.MarkdownLines(status, imported, shadowed: false);

        lines.Where(line => line.Contains("xtended PAN id"))
            .Select(line => line.Split(":** ")[1])
            .Should().HaveCount(2).And.AllBe("a1b2c3d4e5f60718");
    }
}
