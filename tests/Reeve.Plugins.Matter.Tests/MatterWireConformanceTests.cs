using AwesomeAssertions;
using Reeve.Plugins.Matter;
using Xunit;
using ClusterWrite = Reeve.Plugins.Matter.MatterCommandTranslator.ClusterWrite;
using ClusterInvoke = Reeve.Plugins.Matter.MatterCommandTranslator.ClusterInvoke;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterWireConformanceTests
{
    private static readonly ClusterWrite[] HueAndSaturation =
    [
        new(MatterClusterMapper.ClusterColorControl, MatterPlugin.AttrColorControlCurrentHue, "10"),
        new(MatterClusterMapper.ClusterColorControl, MatterPlugin.AttrColorControlCurrentSaturation, "20"),
    ];

    private static Dictionary<uint, string> ColourControlAccepting(params uint[] commands) => new()
    {
        [MatterClusterMapper.ClusterColorControl] = $$"""{"65529":[{{string.Join(",", commands)}}],"65531":[0,1]}""",
    };

    [Fact]
    public void Hue_and_saturation_are_checked_as_the_MoveToHueAndSaturation_command_they_are_sent_as()
    {
        MatterWireConformance.Refusals(HueAndSaturation, [], false, ColourControlAccepting(0x07))
            .Should().ContainSingle().Which.Should().Contain("command 0x06 on cluster 0x0300");

        MatterWireConformance.Refusals(HueAndSaturation, [], false, ColourControlAccepting(0x06)).Should().BeEmpty();
    }

    [Fact]
    public void Colour_a_temperature_only_light_never_receives_is_not_checked()
    {
        MatterWireConformance.Refusals(HueAndSaturation, [], true, ColourControlAccepting(0x0A)).Should().BeEmpty();
    }

    [Fact]
    public void A_cluster_whose_lists_were_not_read_is_not_checked()
    {
        var invoke = new ClusterInvoke(MatterClusterMapper.ClusterOnOff, 0x01, "{}");

        MatterWireConformance.Refusals([], [invoke], false, new Dictionary<uint, string>
        {
            [MatterClusterMapper.ClusterOnOff] = """{"0":false}""",
        }).Should().BeEmpty();
        MatterWireConformance.Refusals([], [invoke], false, new Dictionary<uint, string>()).Should().BeEmpty();
    }
}
