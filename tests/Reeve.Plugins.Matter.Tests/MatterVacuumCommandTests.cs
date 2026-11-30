using AwesomeAssertions;
using Reeve.Contracts.Devices.Canonical;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterVacuumCommandTests
{
    private const string RunModeJson = """
    {"0":[{"0":"Idle","1":3,"2":[{"1":16384}]},{"0":"Clean","1":7,"2":[{"1":16385}]}],"1":3}
    """;

    private static IReadOnlyDictionary<uint, string> Snapshot(int? operationalState = null) =>
        operationalState is null
            ? new Dictionary<uint, string> { [MatterClusterMapper.ClusterRvcRunMode] = RunModeJson }
            : new Dictionary<uint, string>
            {
                [MatterClusterMapper.ClusterRvcRunMode] = RunModeJson,
                [MatterClusterMapper.ClusterRvcOperationalState] = $"{{\"4\":{operationalState}}}",
            };

    private static IReadOnlyList<MatterCommandTranslator.ClusterInvoke> Invokes(
        string verb, IReadOnlyDictionary<uint, string>? snapshot = null)
        => MatterCommandTranslator.TranslateInvokes(
            new DeviceCommand(DeviceType.Vacuum,
                [new DeviceCommandValue("vacuum.command", CapabilityKind.Enum, TokenValue: verb)]),
            snapshot ?? Snapshot());

    [Fact]
    public void Start_changes_to_the_mode_the_device_tags_as_cleaning()
    {
        var invokes = Invokes(VacuumCommandTokens.Start);

        invokes.Should().ContainSingle();
        invokes[0].ClusterId.Should().Be(MatterClusterMapper.ClusterRvcRunMode);
        invokes[0].CommandId.Should().Be(0x00);
        invokes[0].CommandJson.Should().Be("{\"0\":7}");
    }

    [Fact]
    public void Start_on_a_PAUSED_robot_resumes_instead_of_restarting_the_job()
    {
        var invokes = Invokes(VacuumCommandTokens.Start, Snapshot(operationalState: 0x02));

        invokes.Should().ContainSingle();
        invokes[0].ClusterId.Should().Be(MatterClusterMapper.ClusterRvcOperationalState);
        invokes[0].CommandId.Should().Be(0x03);
    }

    [Fact]
    public void Stop_changes_to_the_mode_the_device_tags_as_idle()
    {
        var invokes = Invokes(VacuumCommandTokens.Stop);

        invokes.Should().ContainSingle();
        invokes[0].ClusterId.Should().Be(MatterClusterMapper.ClusterRvcRunMode);
        invokes[0].CommandJson.Should().Be("{\"0\":3}");
    }

    [Fact]
    public void Pause_and_return_to_base_are_operational_state_commands()
    {
        var pause = Invokes(VacuumCommandTokens.Pause).Should().ContainSingle().Subject;
        pause.ClusterId.Should().Be(MatterClusterMapper.ClusterRvcOperationalState);
        pause.CommandId.Should().Be(0x00u);
        pause.CommandJson.Should().Be("{}");

        var home = Invokes(VacuumCommandTokens.ReturnToBase).Should().ContainSingle().Subject;
        home.ClusterId.Should().Be(MatterClusterMapper.ClusterRvcOperationalState);
        home.CommandId.Should().Be(0x80u);
        home.CommandJson.Should().Be("{}");
    }

    [Fact]
    public void Locate_is_the_Identify_cluster()
    {
        var locate = Invokes(VacuumCommandTokens.Locate).Should().ContainSingle().Subject;
        locate.ClusterId.Should().Be(MatterClusterMapper.ClusterIdentify);
        locate.CommandId.Should().Be(0x00u);
        locate.CommandJson.Should().Be("{\"0\":15}");
    }

    [Fact]
    public void A_verb_whose_mode_the_device_does_not_offer_produces_nothing_rather_than_a_guess()
    {
        var noCleaningMode = new Dictionary<uint, string>
        {
            [MatterClusterMapper.ClusterRvcRunMode] = """
            {"0":[{"0":"Idle","1":0,"2":[{"1":16384}]}],"1":0}
            """,
        };

        Invokes(VacuumCommandTokens.Start, noCleaningMode).Should().BeEmpty();
    }

    [Fact]
    public void A_vacuum_value_counts_as_having_reached_the_wire()
    {
        var start = new DeviceCommandValue("vacuum.command", CapabilityKind.Enum, TokenValue: VacuumCommandTokens.Start);

        MatterCommandTranslator.ReachesTheWire(DeviceType.Vacuum, start, Snapshot()).Should().BeTrue();

        var nonsense = new DeviceCommandValue("vacuum.nowhere", CapabilityKind.Enum, TokenValue: "x");
        MatterCommandTranslator.ReachesTheWire(DeviceType.Vacuum, nonsense, Snapshot()).Should().BeFalse();
    }

    [Fact]
    public void The_clean_mode_is_selected_by_its_label_because_the_ordinal_is_the_vendors()
    {
        var snapshot = new Dictionary<uint, string>
        {
            [MatterClusterMapper.ClusterRvcCleanMode] = """
            {"0":[{"0":"Quiet","1":3},{"0":"Turbo","1":9}],"1":3}
            """,
        };

        var invokes = MatterCommandTranslator.TranslateInvokes(
            new DeviceCommand(DeviceType.Vacuum,
                [new DeviceCommandValue("vacuum.fanSpeed", CapabilityKind.OpenEnum, TextValue: "Turbo")]),
            snapshot);

        invokes.Should().ContainSingle();
        invokes[0].ClusterId.Should().Be(MatterClusterMapper.ClusterRvcCleanMode);
        invokes[0].CommandJson.Should().Be("{\"0\":9}");
    }

    private const string AreasJson = """
    {"0":[{"0":1,"1":null,"2":{"0":{"0":"Kitchen","1":null,"2":null},"1":null}}]}
    """;

    private static Dictionary<uint, string> SnapshotWithAreas(int? operationalState = null)
    {
        var snapshot = new Dictionary<uint, string>(Snapshot(operationalState))
        {
            [MatterClusterMapper.ClusterServiceArea] = AreasJson,
        };
        return snapshot;
    }

    private static DeviceCommand StartWithRooms() =>
        new(DeviceType.Vacuum,
        [
            new DeviceCommandValue("vacuum.command", CapabilityKind.Enum, TokenValue: VacuumCommandTokens.Start),
            DeviceCommandValue.TokenSet("vacuum.selectedAreas", ["Kitchen"]),
        ]);

    [Fact]
    public void A_resume_is_never_queued_behind_a_room_change_the_running_robot_will_refuse()
    {
        var invokes = MatterCommandTranslator.TranslateInvokes(
            StartWithRooms(), SnapshotWithAreas(operationalState: 0x02));

        invokes.Should().NotBeEmpty();
        invokes[0].ClusterId.Should().Be(MatterClusterMapper.ClusterRvcOperationalState,
            "the resume goes out first, ahead of the settings it would otherwise be aborted by");
    }

    [Fact]
    public void A_room_change_that_passed_the_reaches_the_wire_guard_is_not_dropped_behind_a_halt()
    {
        var command = new DeviceCommand(DeviceType.Vacuum,
        [
            new DeviceCommandValue("vacuum.command", CapabilityKind.Enum, TokenValue: VacuumCommandTokens.Stop),
            DeviceCommandValue.TokenSet("vacuum.selectedAreas", ["Kitchen"]),
        ]);
        var snapshot = SnapshotWithAreas();

        MatterCommandTranslator.ReachesTheWire(DeviceType.Vacuum, command.Values[1], snapshot)
            .Should().BeTrue("the guard passes the rooms, so the command reports success either way");

        var invokes = MatterCommandTranslator.TranslateInvokes(command, snapshot);

        invokes.Should().HaveCount(2);
        invokes[0].ClusterId.Should().Be(MatterClusterMapper.ClusterRvcRunMode,
            "the halt leads, so a refusal behind it can no longer swallow it");
        invokes[1].ClusterId.Should().Be(MatterClusterMapper.ClusterServiceArea);
    }

    [Fact]
    public void An_empty_picker_beside_a_halt_is_still_not_an_order_to_clean_the_whole_home()
    {
        var command = new DeviceCommand(DeviceType.Vacuum,
        [
            new DeviceCommandValue("vacuum.command", CapabilityKind.Enum, TokenValue: VacuumCommandTokens.Stop),
            DeviceCommandValue.TokenSet("vacuum.selectedAreas", []),
        ]);

        var invokes = MatterCommandTranslator.TranslateInvokes(command, SnapshotWithAreas());

        invokes.Should().ContainSingle()
            .Which.ClusterId.Should().Be(MatterClusterMapper.ClusterRvcRunMode);
    }
}
