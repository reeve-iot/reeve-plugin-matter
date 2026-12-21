using AwesomeAssertions;
using Reeve.Contracts.Devices.Canonical;
using Reeve.PluginAbstractions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterWaterHeaterBoostTests
{
    private const uint Management = MatterClusterMapper.ClusterWaterHeaterManagement;
    private const uint HeaterType = MatterClusterMapper.DeviceTypeWaterHeater;
    private const string SourceId = "1:1";

    private const string Full = """{"5":0,"65529":[0,1],"65531":[5]}""";
    private const string NoBoost = """{"5":0,"65529":[1],"65531":[5]}""";

    private static Dictionary<uint, string> Heater(string? management) =>
        new Dictionary<uint, string>
        {
            [MatterClusterMapper.ClusterOnOff] = """{"0":true}""",
            [MatterClusterMapper.ClusterThermostat] = """{"0":4000,"28":4,"65531":[0,28]}""",
            [Management] = management ?? "{}",
        }.Where(p => management is not null || p.Key != Management).ToDictionary();

    private static DeviceCommand Command(params DeviceCommandValue[] values) => new(DeviceType.WaterHeater, values);

    private static DeviceCommandValue Boost(bool on) =>
        new(MatterWaterHeaterBoost.BoostKey, CapabilityKind.Toggle, BoolValue: on);

    private static DeviceCommandValue Duration(double seconds) =>
        new(MatterWaterHeaterBoost.BoostDurationKey, CapabilityKind.Number, NumberValue: seconds);

    [Fact]
    public void A_heater_that_accepts_Boost_declares_boost_and_its_duration_with_the_range_of_the_command()
    {
        var device = MatterClusterMapper.Map(SourceId, "Heater", Heater(Full), [HeaterType])
            .Should().BeOfType<DiscoveredWaterHeaterDevice>().Subject;

        device.Boost!.IsControllable.Should().BeTrue();
        (device.BoostDuration!.MinValue, device.BoostDuration.MaxValue, device.BoostDuration.IsControllable)
            .Should().Be((1d, 4294967295d, true));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(NoBoost)]
    public void A_heater_that_cannot_be_boosted_declares_neither(string? management)
    {
        var device = MatterClusterMapper.Map(SourceId, "Heater", Heater(management), [HeaterType])
            .Should().BeOfType<DiscoveredWaterHeaterDevice>().Subject;

        (device.Boost, device.BoostDuration).Should().Be((null, null));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    public void The_boost_state_follows_BoostState(int state, bool expected)
    {
        var clusters = Heater($$"""{"5":{{state}},"65529":[0,1],"65531":[5]}""");

        var device = MatterStateTranslator.Translate(Guid.Empty, SourceId, "Heater", clusters, true, null, HeaterType)
            .Should().BeOfType<WaterHeaterDevice>().Subject;

        device.Boost.Should().Be(expected);
    }

    [Fact]
    public void Turning_boost_on_sends_Boost_with_the_duration_and_off_sends_CancelBoost()
    {
        var snapshot = Heater(Full);

        MatterCommandTranslator.TranslateInvokes(Command(Boost(true), Duration(1800)), snapshot, HeaterType).Should().ContainSingle()
            .Which.Should().Be(new MatterCommandTranslator.ClusterInvoke(Management, 0x00, """{"0":{"0":1800}}"""));
        MatterCommandTranslator.TranslateInvokes(Command(Boost(false)), snapshot, HeaterType).Should().ContainSingle()
            .Which.Should().Be(new MatterCommandTranslator.ClusterInvoke(Management, 0x01, MatterWriteCommandMapping.EmptyCommandPayload));
    }

    [Fact]
    public void Boost_and_its_duration_in_one_command_both_reach_the_wire()
    {
        var snapshot = Heater(Full);
        var command = Command(Boost(true), Duration(60));

        foreach (var value in command.Values)
            MatterCommandTranslator.ReachesTheWire(
                DeviceType.WaterHeater, value, snapshot, MatterClusterMapper.CoverFlavour.WindowCovering, HeaterType, command)
                .Should().BeTrue(value.Key);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4294967296)]
    [InlineData(1.5)]
    public void A_duration_outside_the_range_of_the_command_is_refused(double seconds)
    {
        var send = () => MatterCommandTranslator.TranslateInvokes(Command(Boost(true), Duration(seconds)), Heater(Full), HeaterType);

        send.Should().Throw<MatterCommandNotTranslatableException>();
    }

    [Fact]
    public void Boost_on_without_a_duration_and_a_duration_without_boost_are_refused()
    {
        var snapshot = Heater(Full);

        var noDuration = () => MatterCommandTranslator.TranslateInvokes(Command(Boost(true)), snapshot, HeaterType);
        var noBoost = () => MatterCommandTranslator.TranslateInvokes(Command(Duration(60)), snapshot, HeaterType);

        noDuration.Should().Throw<MatterCommandNotTranslatableException>().Which.Message.Should().Contain("duration");
        noBoost.Should().Throw<MatterCommandNotTranslatableException>();
    }

    [Fact]
    public void A_command_the_heater_does_not_list_is_refused_before_the_wire()
    {
        var snapshot = Heater(NoBoost);
        var invokes = MatterCommandTranslator.TranslateInvokes(Command(Boost(true), Duration(60)), snapshot, HeaterType);

        MatterWireConformance.Refusals([], invokes, false, snapshot).Should().ContainSingle().Which.Should().Contain("0x00");
    }
}
