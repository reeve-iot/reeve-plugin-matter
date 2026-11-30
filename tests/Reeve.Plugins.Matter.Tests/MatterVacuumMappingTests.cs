using AwesomeAssertions;
using Reeve.Contracts.Devices.Canonical;
using Reeve.PluginAbstractions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterVacuumMappingTests
{
    private static IReadOnlyDictionary<uint, string> ClustersWithJson(params (uint id, string json)[] entries)
        => entries.ToDictionary(e => e.id, e => e.json);

    [Fact]
    public void The_robotic_vacuum_device_type_resolves_to_a_vacuum()
    {
        var result = MatterClusterMapper.Map(
            "src", "Acme Vacuum",
            ClustersWithJson((MatterClusterMapper.ClusterRvcRunMode, "{}")),
            [MatterClusterMapper.DeviceTypeRoboticVacuumCleaner]);

        result.Should().BeOfType<DiscoveredVacuumDevice>();
    }

    [Fact]
    public void The_activity_is_a_read_only_enum_over_the_canonical_vocabulary()
    {
        var vacuum = (DiscoveredVacuumDevice)MatterClusterMapper.Map(
            "src", "Acme Vacuum",
            ClustersWithJson((MatterClusterMapper.ClusterRvcRunMode, "{}")),
            [MatterClusterMapper.DeviceTypeRoboticVacuumCleaner]);

        vacuum.Activity.Should().NotBeNull();
        vacuum.Activity!.IsControllable.Should().BeFalse();
        vacuum.Activity.AllowedValues.Should().BeEquivalentTo(new[]
        {
            VacuumActivityTokens.Cleaning,
            VacuumActivityTokens.Docked,
            VacuumActivityTokens.Idle,
            VacuumActivityTokens.Paused,
            VacuumActivityTokens.Returning,
            VacuumActivityTokens.Error,
        });
    }

    [Fact]
    public void The_command_verbs_are_the_ones_the_node_can_actually_carry_out()
    {
        var runModeOnly = (DiscoveredVacuumDevice)MatterClusterMapper.Map(
            "src", "Acme Vacuum",
            ClustersWithJson((MatterClusterMapper.ClusterRvcRunMode, "{}")),
            [MatterClusterMapper.DeviceTypeRoboticVacuumCleaner]);

        runModeOnly.Command!.AllowedValues.Should()
            .Contain([VacuumCommandTokens.Start, VacuumCommandTokens.Stop])
            .And.NotContain([VacuumCommandTokens.Pause, VacuumCommandTokens.ReturnToBase]);

        runModeOnly.Command.AllowedValues.Should().Contain(VacuumCommandTokens.Locate);
    }

    [Fact]
    public void The_rvc_clusters_are_probed_and_are_declared_mapped()
    {
        MatterClusterMapper.MappedClusterIds.Should().Contain(new[]
        {
            MatterClusterMapper.ClusterRvcRunMode,
            MatterClusterMapper.ClusterRvcCleanMode,
            MatterClusterMapper.ClusterRvcOperationalState,
            MatterClusterMapper.ClusterServiceArea,
        });

        MatterClusterMapper.MappedClusterIds.Should().NotContain(MatterClusterMapper.ClusterIdentify);

        MatterClusterMapper.MappedClusterIds.Should().OnlyContain(id => MatterClusterMapper.IsMappedCluster(id));

    }

    [Fact]
    public void A_vacuum_without_the_clean_mode_cluster_advertises_no_fan_speed()
    {
        var vacuum = (DiscoveredVacuumDevice)MatterClusterMapper.Map(
            "src", "Acme Vacuum",
            ClustersWithJson((MatterClusterMapper.ClusterRvcRunMode, "{}")),
            [MatterClusterMapper.DeviceTypeRoboticVacuumCleaner]);

        vacuum.FanSpeed.Should().BeNull();
    }

    [Fact]
    public void The_clean_modes_are_read_from_SupportedModes_rather_than_assumed()
    {
        var supported = """
        {"0":[{"0":"Vacuum","1":0},{"0":"Mop","1":1},{"0":"Vacuum and mop","1":2}]}
        """;

        var vacuum = (DiscoveredVacuumDevice)MatterClusterMapper.Map(
            "src", "Acme Vacuum",
            ClustersWithJson(
                (MatterClusterMapper.ClusterRvcRunMode, "{}"),
                (MatterClusterMapper.ClusterRvcCleanMode, supported)),
            [MatterClusterMapper.DeviceTypeRoboticVacuumCleaner]);

        vacuum.FanSpeed.Should().NotBeNull();
        vacuum.FanSpeed!.IsControllable.Should().BeTrue();
        vacuum.FanSpeed.AllowedValues.Should().Equal("Vacuum", "Mop", "Vacuum and mop");
    }

    [Fact]
    public void Each_clean_mode_carries_its_own_number_and_standard_tags_as_canonical_meaning()
    {
        var supported = """
        {"0":[{"0":"Vacuum","1":1,"2":[{"1":16385}]},{"0":"Quiet mop","1":7,"2":[{"1":16386},{"1":2}]}]}
        """;

        var vacuum = (DiscoveredVacuumDevice)MatterClusterMapper.Map(
            "src", "Acme Vacuum",
            ClustersWithJson((MatterClusterMapper.ClusterRvcRunMode, "{}"), (MatterClusterMapper.ClusterRvcCleanMode, supported)),
            [MatterClusterMapper.DeviceTypeRoboticVacuumCleaner]);

        vacuum.FanSpeed!.AllowedValues.Should().Equal("Vacuum", "Quiet mop");
        vacuum.FanSpeed.Options.Should().BeEquivalentTo(
            new[]
            {
                new CapabilityOption("Vacuum", "1", [VacuumCleanModeSemanticTokens.Vacuum]),
                new CapabilityOption("Quiet mop", "7", [VacuumCleanModeSemanticTokens.Mop, VacuumCleanModeSemanticTokens.Quiet]),
            },
            o => o.WithStrictOrdering());
    }

    [Fact]
    public void A_manufacturer_tag_has_no_canonical_meaning_and_is_skipped()
    {
        var supported = """
        {"0":[{"0":"Turbo","1":9,"2":[{"0":4447,"1":16385}]},{"0":"Deep","1":3,"2":[{"0":null,"1":16384},{"1":49152}]}]}
        """;

        var vacuum = (DiscoveredVacuumDevice)MatterClusterMapper.Map(
            "src", "Acme Vacuum",
            ClustersWithJson((MatterClusterMapper.ClusterRvcRunMode, "{}"), (MatterClusterMapper.ClusterRvcCleanMode, supported)),
            [MatterClusterMapper.DeviceTypeRoboticVacuumCleaner]);

        vacuum.FanSpeed!.Options.Should().BeEquivalentTo(
            new[] { new CapabilityOption("Turbo", "9"), new CapabilityOption("Deep", "3", [VacuumCleanModeSemanticTokens.DeepClean]) },
            o => o.WithStrictOrdering());
    }

    [Fact]
    public void A_repeated_label_is_offered_once_under_the_first_mode_number_seen()
    {
        var supported = """
        {"0":[{"0":"Vacuum","1":1,"2":[]},{"0":"Vacuum","1":9,"2":[]}]}
        """;

        var vacuum = (DiscoveredVacuumDevice)MatterClusterMapper.Map(
            "src", "Acme Vacuum",
            ClustersWithJson((MatterClusterMapper.ClusterRvcRunMode, "{}"), (MatterClusterMapper.ClusterRvcCleanMode, supported)),
            [MatterClusterMapper.DeviceTypeRoboticVacuumCleaner]);

        vacuum.FanSpeed!.Options.Should().BeEquivalentTo(new[] { new CapabilityOption("Vacuum", "1") }, o => o.WithStrictOrdering());
    }

    [Fact]
    public void A_mode_number_outside_a_byte_publishes_no_SourceId()
    {
        var supported = """
        {"0":[{"0":"Vacuum","1":256,"2":[]}]}
        """;

        var vacuum = (DiscoveredVacuumDevice)MatterClusterMapper.Map(
            "src", "Acme Vacuum",
            ClustersWithJson((MatterClusterMapper.ClusterRvcRunMode, "{}"), (MatterClusterMapper.ClusterRvcCleanMode, supported)),
            [MatterClusterMapper.DeviceTypeRoboticVacuumCleaner]);

        vacuum.FanSpeed!.Options.Should().BeEquivalentTo(new[] { new CapabilityOption("Vacuum", null) }, o => o.WithStrictOrdering());
    }
}
