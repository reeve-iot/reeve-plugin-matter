using AwesomeAssertions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterApplianceChannelDecisionTests
{
    private const uint Fridge = MatterApplianceChannels.DeviceTypeRefrigerator;
    private const uint Cabinet = MatterApplianceChannels.DeviceTypeTemperatureControlledCabinet;
    private const uint Cooktop = MatterApplianceChannels.DeviceTypeCooktop;
    private const uint Surface = MatterApplianceChannels.DeviceTypeCookSurface;
    private const uint Oven = MatterApplianceChannels.DeviceTypeOven;
    private const uint Control = MatterClusterMapper.ClusterTemperatureControl;
    private const uint Measured = MatterClusterMapper.ClusterTemperatureMeasurement;
    private const uint OnOff = MatterClusterMapper.ClusterOnOff;
    private const uint Level = MatterClusterMapper.ClusterLevelControl;
    private const uint Descriptor = MatterClusterMapper.ClusterDescriptor;

    private static ChannelCandidate Root(params ushort[] parts) => new(0, [0x0016], [Descriptor], parts);

    private static ChannelCandidate Endpoint(ushort id, uint type, ushort[]? parts, params uint[] clusters) =>
        new(id, [type], [Descriptor, .. clusters], parts);

    private static ChannelCandidate FridgeWith(ushort id, params ushort[] parts) => Endpoint(id, Fridge, parts);

    [Fact]
    public void Cabinets_under_a_refrigerator_join_it_as_members_in_endpoint_order()
    {
        var all = new[]
        {
            Root(1, 2, 3), FridgeWith(1, 2, 3), Endpoint(3, Cabinet, [], Control), Endpoint(2, Cabinet, [], Control, Measured),
        };

        var compositions = MatterApplianceChannels.Decide(all);

        var composition = compositions.Should().ContainSingle().Subject;
        composition.Anchor.Should().Be(1);
        composition.Members.Select(m => m.EndpointId).Should().Equal(2, 3);
        composition.Members[0].Clusters.Should().BeEquivalentTo(new[] { Measured, Control });
    }

    [Fact]
    public void The_host_is_the_nearest_ancestor_with_the_fewest_parts_and_never_endpoint_zero()
    {
        var all = new[]
        {
            Root(1, 5, 6), Endpoint(1, Oven, [5, 6], OnOff), Endpoint(5, Oven, [6]), Endpoint(6, Cabinet, [], Control),
        };

        var composition = MatterApplianceChannels.Decide(all).Should().ContainSingle().Subject;

        composition.Anchor.Should().Be(5);
    }

    [Fact]
    public void A_cabinet_with_only_endpoint_zero_as_ancestor_stays_its_own_device()
    {
        MatterApplianceChannels.Decide([Root(2), Endpoint(2, Cabinet, [], Control)]).Should().BeEmpty();
    }

    [Fact]
    public void A_walk_that_could_not_read_an_endpoint_decides_nothing()
    {
        var all = new[]
        {
            Root(1, 2, 3), FridgeWith(1, 2), Endpoint(2, Cabinet, [], Control), Endpoint(3, Surface, null),
        };

        MatterApplianceChannels.Decide(all).Should().BeEmpty();
    }

    [Theory]
    [InlineData(Level)]
    [InlineData(MatterClusterMapper.ClusterRelativeHumidityMeasurement)]
    public void A_cabinet_with_a_typed_feature_no_channel_carries_stays_its_own_device(uint foreign)
    {
        var all = new[] { Root(1, 2), FridgeWith(1, 2), Endpoint(2, Cabinet, [], Control, foreign) };

        MatterApplianceChannels.Decide(all).Should().BeEmpty();
    }

    [Fact]
    public void A_cabinet_with_nothing_a_channel_can_carry_stays_its_own_device()
    {
        var all = new[] { Root(1, 2), FridgeWith(1, 2), Endpoint(2, Cabinet, []) };

        MatterApplianceChannels.Decide(all).Should().BeEmpty();
    }

    [Fact]
    public void A_host_with_a_typed_feature_of_its_own_beyond_the_appliance_slots_is_not_a_host()
    {
        var all = new[]
        {
            Root(1, 2), Endpoint(1, Fridge, [2], MatterClusterMapper.ClusterThermostat), Endpoint(2, Cabinet, [], Control),
        };

        MatterApplianceChannels.Decide(all).Should().BeEmpty();
    }

    [Fact]
    public void A_cooktop_takes_cook_surfaces_and_refuses_a_cabinet()
    {
        var all = new[]
        {
            Root(1, 2, 3), Endpoint(1, Cooktop, [2, 3], OnOff), Endpoint(2, Surface, [], Control), Endpoint(3, Cabinet, [], Control),
        };

        var composition = MatterApplianceChannels.Decide(all).Should().ContainSingle().Subject;

        composition.Members.Select(m => m.EndpointId).Should().Equal(2);
    }
}
