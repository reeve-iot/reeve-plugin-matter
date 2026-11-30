using System.Text.Json;
using System.Text.Json.Nodes;
using AwesomeAssertions;

namespace Reeve.Matter.Protocol.Tests;

public sealed class ThreadStatusFixtureTests
{
    [Fact]
    public void The_full_heartbeat_is_read_with_every_field_including_the_route_diagnostic()
    {
        var status = Read("full");

        status.IsOnline.Should().BeFalse();
        status.Source.Should().Be(MatterThreadSources.BorderRouter);
        status.Transport.Should().Be("rest");
        status.Error.Should().Be("border router is detached");
        status.ErrorReason.Should().Be("untrusted");
        status.NetworkName.Should().Be("reeve-thread");
        status.OtbrVersion.Should().Be("v2026.08.0");
        status.RouterCount.Should().Be(2);
        status.ChildCount.Should().Be(1);
        status.Role.Should().Be("detached");
        status.ConfiguredExtendedPanId.Should().Be("dead00beef00cafe");
        status.ConfiguredBorderAgentId.Should().Be("00112233445566778899aabbccddeeff");
        status.Timestamp.Should().Be(DateTimeOffset.Parse("2026-09-30T09:00:00Z"));

        var router = status.BorderRouters.Should().ContainSingle().Subject;
        router.ExtendedAddress.Should().Be("aabbccddeeff0011");
        router.OmrPrefixStatus.Should().Be("present");
        router.HasActiveTimestamp.Should().BeTrue();
        router.Addresses.Should().Equal("192.0.2.20");
        router.RestUrl.Should().Be("http://192.0.2.20:8081");

        var diagnostic = status.RouteDiagnostic.Should().NotBeNull().And.Subject.As<MatterRouteDiagnostic>();
        var net = diagnostic.Interfaces.Should().ContainSingle().Subject;
        (net.Name, net.AcceptRa, net.Forwarding, net.AcceptRaRtInfoMaxPlen, net.AcceptRaRtrPref).Should().Be(("net1", 1, 0, 64, 0));
        var mesh = diagnostic.Meshes.Should().ContainSingle().Subject;
        (mesh.ExtendedPanId, mesh.Routed, mesh.Reason).Should().Be(("0011223344556677", true, "Route to the mesh prefix is present"));
        mesh.RouterAddresses.Should().Equal("fe80::1");
    }

    [Theory]
    [InlineData("full")]
    [InlineData("minimal")]
    public void Reading_a_heartbeat_loses_nothing_the_adapter_sent(string name)
    {
        var sent = (JsonObject)JsonNode.Parse(File.ReadAllText(PathOf(name)))!;

        var kept = (JsonObject)JsonNode.Parse(JsonSerializer.Serialize(Read(name), MatterAdapterSessionFrames.PayloadOptions))!;

        DateTimeOffset.Parse(kept["timestamp"]!.GetValue<string>())
            .Should().Be(DateTimeOffset.Parse(sent["timestamp"]!.GetValue<string>()));
        sent.Remove("timestamp");
        kept.Remove("timestamp");
        JsonNode.DeepEquals(kept, sent).Should().BeTrue($"the record wrote back {kept.ToJsonString()} for {sent.ToJsonString()}");
    }

    [Fact]
    public void The_record_and_the_adapter_heartbeat_declare_the_same_fields()
    {
        var sent = (JsonObject)JsonNode.Parse(File.ReadAllText(PathOf("full")))!;

        var undeclared = new List<string>();
        WireFixture.CompareKeys(typeof(MatterThreadStatusEvent), [sent], "heartbeat", new HashSet<string>(), undeclared);

        undeclared.Should().BeEmpty("each field is declared by both the record and the adapter's heartbeat");
    }

    [Fact]
    public void A_source_that_knows_nothing_sends_a_heartbeat_with_every_optional_field_absent()
    {
        var status = Read("minimal");

        (status.IsOnline, status.Source).Should().Be((false, MatterThreadSources.None));
        status.BorderRouters.Should().BeNull();
        status.RouteDiagnostic.Should().BeNull();
        status.Error.Should().BeNull();
        status.RouterCount.Should().BeNull();
    }

    private static string PathOf(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "thread-status", name + ".json");

    private static MatterThreadStatusEvent Read(string name) =>
        MatterAdapterSessionFrames.ReadPayload(File.ReadAllText(PathOf(name)), MatterProtocolJson.Default.MatterThreadStatusEvent)
        ?? throw new InvalidOperationException($"the {name} heartbeat did not deserialize into the record");
}
