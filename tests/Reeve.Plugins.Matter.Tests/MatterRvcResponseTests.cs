using AwesomeAssertions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterRvcResponseTests
{
    [Fact]
    public void A_standard_error_carries_the_robots_own_words_from_the_details_field()
    {
        MatterRvcResponses.ReadOperationalFailure("{\"0\":{\"0\":65,\"2\":\"left front wheel\"}}")
            .Should().Be("Stuck: left front wheel");
        MatterRvcResponses.ReadOperationalFailure("{\"0\":{\"0\":130,\"1\":\"dock offline\"}}")
            .Should().Be("error 130: dock offline");
    }

    [Fact]
    public void Asking_a_robot_for_a_state_it_already_holds_is_not_a_fault()
    {
        MatterRvcResponses.IsAlreadyInThatState("{\"0\":{\"0\":3}}").Should().BeTrue();
        MatterRvcResponses.IsAlreadyInThatState("{\"0\":{\"0\":65}}").Should().BeFalse();
        MatterRvcResponses.IsAlreadyInThatState("{\"0\":3}").Should().BeFalse();
    }

    [Theory]
    [InlineData("{\"0\":0}", null)]
    [InlineData("{\"0\":3}", "InvalidInMode")]
    [InlineData("{\"0\":1,\"1\":\"no such mode\"}", "UnsupportedMode: no such mode")]
    [InlineData("{\"0\":67}", "DustBinFull")]
    [InlineData("{\"0\":72}", "BatteryLow")]
    [InlineData("{\"0\":64}", "CleaningInProgress")]
    [InlineData("{\"0\":200}", "status 200")]
    [InlineData(null, null)]
    [InlineData("{}", null)]
    public void A_mode_change_says_why_it_was_refused(string? responseJson, string? expected)
    {
        MatterRvcResponses.ReadModeChangeFailure(responseJson).Should().Be(expected);
    }

    [Theory]
    [InlineData("{\"0\":{\"0\":0}}", null)]
    [InlineData("{\"0\":{\"0\":3}}", "CommandInvalidInState")]
    [InlineData("{\"0\":{\"0\":64}}", "FailedToFindChargingDock")]
    [InlineData("{\"0\":{\"0\":65,\"1\":\"wheel jammed\"}}", "Stuck: wheel jammed")]
    [InlineData("{\"0\":{\"0\":72}}", "LowBattery")]
    [InlineData("{\"0\":{\"0\":76}}", "WheelsJammed")]
    [InlineData("{\"0\":{\"0\":78}}", "NavigationSensorObscured")]
    [InlineData("{\"0\":{\"0\":200}}", "error 200")]
    [InlineData(null, null)]
    [InlineData("{}", null)]
    [InlineData("{\"0\":3}", null)]
    public void An_operational_command_says_why_it_was_refused(string? responseJson, string? expected)
    {
        MatterRvcResponses.ReadOperationalFailure(responseJson).Should().Be(expected);
    }

    [Theory]
    [InlineData(1)] [InlineData(2)] [InlineData(3)]
    [InlineData(65)] [InlineData(66)] [InlineData(67)] [InlineData(68)]
    [InlineData(69)] [InlineData(70)] [InlineData(71)] [InlineData(72)]
    public void Every_mode_change_status_the_clusters_define_has_a_name(int code)
    {
        MatterRvcResponses.ReadModeChangeFailure($"{{\"0\":{code}}}").Should().NotStartWith("status ");
    }

    [Theory]
    [InlineData(1)] [InlineData(2)] [InlineData(3)]
    [InlineData(64)] [InlineData(65)] [InlineData(66)] [InlineData(67)] [InlineData(68)]
    [InlineData(69)] [InlineData(70)] [InlineData(71)] [InlineData(72)] [InlineData(73)]
    [InlineData(74)] [InlineData(75)] [InlineData(76)] [InlineData(77)] [InlineData(78)]
    public void Every_error_state_the_RVC_cluster_defines_has_a_name(int code)
    {
        MatterRvcResponses.ReadOperationalFailure($"{{\"0\":{{\"0\":{code}}}}}").Should().NotStartWith("error ");
    }
}
