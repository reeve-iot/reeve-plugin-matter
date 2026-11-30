using AwesomeAssertions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterTypedCommandAddressTests
{
    [Fact]
    public void DeviceForm_NodeEndpoint_Parses()
    {
        MatterPlugin.TryParseDeviceAddress("12345:1", out var node, out var endpoint).Should().BeTrue();
        node.Should().Be(12345UL);
        endpoint.Should().Be((ushort)1);
    }

    [Fact]
    public void ExtraSegments_AreIgnored()
    {
        MatterPlugin.TryParseDeviceAddress("777:2:6:0", out var node, out var endpoint).Should().BeTrue();
        node.Should().Be(777UL);
        endpoint.Should().Be((ushort)2);
    }

    [Theory]
    [InlineData("")]
    [InlineData("12345")]
    [InlineData("notanumber:1")]
    [InlineData("12345:x")]
    public void InvalidForms_Rejected(string sourceId)
    {
        MatterPlugin.TryParseDeviceAddress(sourceId, out _, out _).Should().BeFalse();
    }
}
