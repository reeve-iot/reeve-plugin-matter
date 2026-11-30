using AwesomeAssertions;
using Reeve.Contracts.Devices.Canonical;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterVacuumStateTests
{
    private const string RunModeCleaningSelected = """
    {"0":[{"0":"Idle","1":0,"2":[{"1":16384}]},{"0":"Clean","1":1,"2":[{"1":16385}]}],"1":1}
    """;

    private const string RunModeIdleSelected = """
    {"0":[{"0":"Idle","1":0,"2":[{"1":16384}]},{"0":"Clean","1":1,"2":[{"1":16385}]}],"1":0}
    """;

    private static VacuumDevice Fold(string? operationalStateJson, string runModeJson = RunModeIdleSelected)
    {
        var snapshot = new Dictionary<uint, string> { [MatterClusterMapper.ClusterRvcRunMode] = runModeJson };
        if (operationalStateJson is not null)
        {
            snapshot[MatterClusterMapper.ClusterRvcOperationalState] = operationalStateJson;
        }

        var device = MatterStateTranslator.Translate(
            Guid.NewGuid(), "src", "Acme Vacuum", snapshot, online: true, lastUpdateUtc: null,
            MatterClusterMapper.DeviceTypeRoboticVacuumCleaner);

        return device.Should().BeOfType<VacuumDevice>().Subject;
    }

    [Theory]
    [InlineData(0x00, VacuumActivityTokens.Idle)]
    [InlineData(0x01, VacuumActivityTokens.Cleaning)]
    [InlineData(0x02, VacuumActivityTokens.Paused)]
    [InlineData(0x03, VacuumActivityTokens.Error)]
    [InlineData(0x40, VacuumActivityTokens.Returning)]
    [InlineData(0x43, VacuumActivityTokens.Docked)]
    [InlineData(0x44, VacuumActivityTokens.Docked)]
    [InlineData(0x45, VacuumActivityTokens.Docked)]
    [InlineData(0x46, VacuumActivityTokens.Idle)]
    [InlineData(0x41, VacuumActivityTokens.Docked)]
    [InlineData(0x42, VacuumActivityTokens.Docked)]
    public void The_operational_state_folds_onto_the_canonical_activity(int wire, string expected)
    {
        Fold($"{{\"4\":{wire}}}").Activity.Should().Be(expected);
    }

    [Fact]
    public void An_unknown_operational_state_is_not_guessed_at()
    {
        Fold("{\"4\":200}").Activity.Should().BeNull();
    }

    [Fact]
    public void The_run_mode_stands_in_while_the_operational_state_has_not_arrived()
    {
        Fold(operationalStateJson: null, runModeJson: RunModeCleaningSelected)
            .Activity.Should().Be(VacuumActivityTokens.Cleaning);

        Fold(operationalStateJson: null, runModeJson: RunModeIdleSelected)
            .Activity.Should().Be(VacuumActivityTokens.Idle);
    }

    [Fact]
    public void The_operational_state_wins_over_the_run_mode_when_both_are_present()
    {
        Fold("{\"4\":2}", RunModeCleaningSelected).Activity.Should().Be(VacuumActivityTokens.Paused);
    }

    [Fact]
    public void The_selected_clean_mode_is_reported_by_its_device_given_label()
    {
        var snapshot = new Dictionary<uint, string>
        {
            [MatterClusterMapper.ClusterRvcRunMode] = RunModeIdleSelected,
            [MatterClusterMapper.ClusterRvcCleanMode] = """
            {"0":[{"0":"Quiet","1":0},{"0":"Turbo","1":7}],"1":7}
            """,
        };

        var vacuum = (VacuumDevice)MatterStateTranslator.Translate(
            Guid.NewGuid(), "src", "Acme Vacuum", snapshot, online: true, lastUpdateUtc: null,
            MatterClusterMapper.DeviceTypeRoboticVacuumCleaner)!;

        vacuum.FanSpeed.Should().Be("Turbo");
    }
}
