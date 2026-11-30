using AwesomeAssertions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public class MatterDescriptorParsingTests
{
    [Fact]
    public void TryParseDescriptorDeviceType_ReadsFirstDeviceTypeListEntry()
    {
        var ok = MatterClusterMapper.TryParseDescriptorDeviceType(
            """{"0":[{"0":268,"1":2}],"1":[6,29],"3":[]}""", out var deviceTypeId);

        ok.Should().BeTrue();
        deviceTypeId.Should().Be(268u);
    }

    [Fact]
    public void TryParseDescriptorDeviceType_ContactSensor()
    {
        var ok = MatterClusterMapper.TryParseDescriptorDeviceType(
            """{"0":[{"0":21,"1":1}],"1":[69,29]}""", out var deviceTypeId);

        ok.Should().BeTrue();
        deviceTypeId.Should().Be(MatterClusterMapper.DeviceTypeContactSensor);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("""{"1":[6,29]}""")]
    [InlineData("""{"0":[]}""")]
    [InlineData("""{"0":[{"1":2}]}""")]
    public void TryParseDescriptorDeviceType_ReturnsFalseWhenAbsentOrMalformed(string? json)
    {
        MatterClusterMapper.TryParseDescriptorDeviceType(json, out var deviceTypeId).Should().BeFalse();
        deviceTypeId.Should().Be(0u);
    }

    [Fact]
    public void ParseServerList_ReadsClusterIdArray()
    {
        var clusters = MatterClusterMapper.ParseServerList("""{"0":[{"0":268,"1":2}],"1":[6,8,29,768]}""");

        clusters.Should().BeEquivalentTo(new uint[] { 6u, 8u, 29u, 768u });
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("garbage")]
    [InlineData("""{"0":[{"0":268}]}""")]
    public void ParseServerList_EmptyWhenAbsentOrMalformed(string? json)
    {
        MatterClusterMapper.ParseServerList(json).Should().BeEmpty();
    }

    [Fact]
    public void ParsePartsList_ReadsEndpointIdArray()
    {
        var parts = MatterClusterMapper.ParsePartsList("""{"1":[29],"3":[1,2,3]}""");

        parts.Should().BeEquivalentTo(new ushort[] { 1, 2, 3 });
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("""{"1":[29]}""")]
    [InlineData("""{"3":[]}""")]
    public void ParsePartsList_EmptyWhenAbsentOrEmpty(string? json)
    {
        MatterClusterMapper.ParsePartsList(json).Should().BeEmpty();
    }

}
