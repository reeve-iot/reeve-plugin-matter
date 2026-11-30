using System.Text.Json;
using AwesomeAssertions;
using Reeve.Matter.Protocol;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterValueEncodingTests
{
    private static JsonElement MatterAdapterWorkload(JsonDocument doc)
        => doc.RootElement
            .GetProperty("deployment").GetProperty("workloads").EnumerateArray()
            .Single(w => w.GetProperty("id").GetString() == "matter-adapter");

    private static JsonDocument Manifest()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "reeve-plugin.json")))
            dir = dir.Parent;
        dir.Should().NotBeNull("reeve-plugin.json must be findable from the test output directory");

        return JsonDocument.Parse(File.ReadAllText(Path.Combine(dir!.FullName, "reeve-plugin.json")));
    }

    private static JsonElement ReeveNamespace(JsonDocument doc)
        => MatterAdapterWorkload(doc).GetProperty("extensions").GetProperty("reeve");

    private static string? ManifestApiSchema()
    {
        using var doc = Manifest();
        return ReeveNamespace(doc).TryGetProperty("apiSchema", out var apiSchema)
            ? apiSchema.GetString()
            : null;
    }

    private static (string Version, string MinSupported) ManifestProtocol()
    {
        using var doc = Manifest();
        var protocol = ReeveNamespace(doc).GetProperty("protocol");
        return (protocol.GetProperty("version").GetString()!, protocol.GetProperty("minSupported").GetString()!);
    }

    [Theory]
    [InlineData("true")]
    [InlineData("  128 ")]
    [InlineData("{\"x\":1}")]
    public void Attribute_values_are_written_as_plain_JSON(string valueJson)
    {
        MatterCommandTranslator.WrapAttributeValueForWrite(MatterClusterMapper.ClusterOnOff, 0x0000, valueJson)
            .Should().Be(valueJson.Trim());
    }

    [Fact]
    public void Manifest_declares_the_value_encoding_the_plugin_emits()
    {
        ManifestApiSchema().Should().Be(MatterValueEncoding.Normalized.PairContract,
            "the plugin emits plain JSON values, so the workload must declare the pair contract that says so");
    }

    [Fact]
    public void Manifest_declares_the_session_envelope_the_backend_speaks()
    {
        var (version, minSupported) = ManifestProtocol();

        version.Should().Be("1", "the adapter speaks the gateway envelope Reeve speaks");
        minSupported.Should().Be("1", "a floor above the backend's own version would stop the adapter from connecting");
    }
}
