using AwesomeAssertions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterApplianceChannelDecisionTests
{
    private const uint Fridge = MatterClusterMapper.DeviceTypeRefrigerator;
    private const uint Cabinet = 0x0071u;
    private const uint Cooktop = MatterClusterMapper.DeviceTypeCooktop;
    private const uint Surface = 0x0077u;
    private const uint Oven = MatterClusterMapper.DeviceTypeOven;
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

        var compositions = MatterAbsorption.Decide(all);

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

        var composition = MatterAbsorption.Decide(all).Should().ContainSingle().Subject;

        composition.Anchor.Should().Be(5);
    }

    [Fact]
    public void A_cabinet_with_only_endpoint_zero_as_ancestor_stays_its_own_device()
    {
        MatterAbsorption.Decide([Root(2), Endpoint(2, Cabinet, [], Control)]).Should().BeEmpty();
    }

    [Fact]
    public void A_walk_that_could_not_read_an_endpoint_decides_nothing()
    {
        var all = new[]
        {
            Root(1, 2, 3), FridgeWith(1, 2), Endpoint(2, Cabinet, [], Control), Endpoint(3, Surface, null),
        };

        MatterAbsorption.Decide(all).Should().BeEmpty();
    }

    [Theory]
    [InlineData(Level)]
    [InlineData(MatterClusterMapper.ClusterRelativeHumidityMeasurement)]
    public void A_cabinet_with_a_typed_feature_no_channel_carries_stays_its_own_device(uint foreign)
    {
        var all = new[] { Root(1, 2), FridgeWith(1, 2), Endpoint(2, Cabinet, [], Control, foreign) };

        MatterAbsorption.Decide(all).Should().BeEmpty();
    }

    [Fact]
    public void A_cabinet_with_nothing_a_channel_can_carry_stays_its_own_device()
    {
        var all = new[] { Root(1, 2), FridgeWith(1, 2), Endpoint(2, Cabinet, []) };

        MatterAbsorption.Decide(all).Should().BeEmpty();
    }

    [Fact]
    public void A_host_whose_own_mapping_is_another_type_is_not_a_host()
    {
        var all = new[]
        {
            Root(1, 2), Endpoint(1, Fridge, [2], MatterClusterMapper.ClusterThermostat), Endpoint(2, Cabinet, [], Control),
        };

        MatterAbsorption.Decide(all).Should().BeEmpty();
    }

    [Fact]
    public void A_refrigerator_with_a_water_filter_still_takes_its_cabinet()
    {
        var all = new[]
        {
            Root(1, 2), Endpoint(1, Fridge, [2], MatterClusterMapper.ClusterActivatedCarbonFilterMonitoring), Endpoint(2, Cabinet, [], Control),
        };

        MatterAbsorption.Decide(all).Should().ContainSingle().Which.Anchor.Should().Be(1);
    }

    [Fact]
    public void Any_endpoint_whose_features_all_fit_a_channel_joins_whatever_its_device_type_is()
    {
        var all = new[]
        {
            Root(1, 2, 3), Endpoint(1, Cooktop, [2, 3], OnOff), Endpoint(2, Surface, [], Control), Endpoint(3, 0x010A, [], OnOff),
        };

        MatterAbsorption.Decide(all).Should().ContainSingle().Which.Members.Select(m => m.EndpointId).Should().Equal(2, 3);
    }

    [Fact]
    public void A_measurement_only_endpoint_is_left_to_the_readings_rule()
    {
        var all = new[] { Root(1, 2), FridgeWith(1, 2), Endpoint(2, 0x0302, [], Measured) };

        MatterAbsorption.Decide(all).Should().BeEmpty();
    }

    [Fact]
    public void An_appliance_inside_an_appliance_stays_its_own_device()
    {
        var all = new[]
        {
            Root(1, 2, 3), Endpoint(1, Oven, [2, 3], OnOff), Endpoint(2, Cooktop, [3], OnOff), Endpoint(3, Surface, [], Control),
        };

        var compositions = MatterAbsorption.Decide(all);

        compositions.Should().ContainSingle().Which.Anchor.Should().Be(2);
    }

    [Fact]
    public void A_bridge_never_composes()
    {
        var all = new[]
        {
            new ChannelCandidate(0, [0x0016], [Descriptor], [1, 2]),
            new ChannelCandidate(1, [MatterClusterMapper.DeviceTypeAggregator], [Descriptor], [2]),
            Endpoint(2, Fridge, [3], OnOff), Endpoint(3, Cabinet, [], Control),
        };

        MatterAbsorption.Decide(all).Should().BeEmpty();
    }

    [Fact]
    public void A_temperature_control_on_a_washer_is_not_a_feature_a_candidate_carries()
    {
        ChannelCandidate.Of(2, [MatterClusterMapper.DeviceTypeLaundryWasher], [Descriptor, Control], []).Clusters
            .Should().NotContain(Control);
        ChannelCandidate.Of(2, [Cabinet], [Descriptor, Control], []).Clusters.Should().Contain(Control);
    }
}
