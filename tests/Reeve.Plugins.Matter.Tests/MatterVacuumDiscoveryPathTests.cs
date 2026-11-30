using AwesomeAssertions;
using Reeve.Contracts.Devices.Canonical;
using Reeve.PluginAbstractions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterVacuumDiscoveryPathTests
{
    private const string RunModeJson = """
    {"0":[{"0":"Idle","1":3,"2":[{"1":16384}]},{"0":"Clean","1":7,"2":[{"1":16385}]}],"1":3}
    """;

    private const string CleanModeJson = """
    {"0":[{"0":"Quiet","1":0,"2":[]},{"0":"Turbo","1":1,"2":[]}],"1":0}
    """;

    private const string ServiceAreaJson = """
    {"0":[{"0":1,"1":null,"2":{"0":{"0":"Kitchen","1":null,"2":null},"1":null}},
          {"0":2,"1":null,"2":{"0":{"0":"Lounge","1":null,"2":null},"1":null}}],"2":[2],"3":2}
    """;

    private const string RenamedServiceAreaJson = """
    {"0":[{"0":1,"1":null,"2":{"0":{"0":"Kitchen","1":null,"2":null},"1":null}},
          {"0":2,"1":null,"2":{"0":{"0":"Study","1":null,"2":null},"1":null}}],"2":[2],"3":2}
    """;

    private const string ReorderedServiceAreaJson = """
    {"0":[{"0":2,"1":null,"2":{"0":{"0":"Lounge","1":null,"2":null},"1":null}},
          {"0":1,"1":null,"2":{"0":{"0":"Kitchen","1":null,"2":null},"1":null}}],"2":[2],"3":2}
    """;

    private const string RenumberedServiceAreaJson = """
    {"0":[{"0":2,"1":null,"2":{"0":{"0":"Kitchen","1":null,"2":null},"1":null}},
          {"0":1,"1":null,"2":{"0":{"0":"Lounge","1":null,"2":null},"1":null}}],"2":[2],"3":2}
    """;

    [Fact]
    public async Task Renaming_a_room_republishes_the_picker_instead_of_leaving_a_button_that_always_fails()
    {
        var rig = Rig(out var node);
        var harness = await DiscoveredRig(node, rig);
        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None);

        harness.Adapter.SetCluster(MatterClusterMapper.ClusterServiceArea, """
        {"0":[{"0":1,"1":null,"2":{"0":{"0":"Kitchen","1":null,"2":null},"1":null}},
              {"0":2,"1":null,"2":{"0":{"0":"Study","1":null,"2":null},"1":null}}],"2":[2],"3":2}
        """);
        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None);

        harness.Sink.Discovered.OfType<DiscoveredVacuumDevice>()
            .Should().ContainSingle(d => d.SelectedAreas!.AllowedValues.SequenceEqual(new[] { "Kitchen", "Study" }));
    }

    [Fact]
    public async Task Renumbering_a_room_republishes_the_picker_even_though_its_name_stayed_the_same()
    {
        var rig = Rig(out var node);
        var harness = await DiscoveredRig(node, rig);
        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None);

        harness.Adapter.SetCluster(MatterClusterMapper.ClusterServiceArea, RenumberedServiceAreaJson);
        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None);

        harness.Sink.Discovered.OfType<DiscoveredVacuumDevice>()
            .Should().ContainSingle(d => d.SelectedAreas!.Options!.Contains(new CapabilityOption("Kitchen", "2")));
    }

    [Fact]
    public async Task A_bridged_robot_stays_a_robot_when_its_rooms_change()
    {
        var rig = Rig(out var node, deviceTypes: [0x0013u, MatterClusterMapper.DeviceTypeRoboticVacuumCleaner]);
        var harness = await DiscoveredRig(node, rig);
        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None);

        harness.Adapter.SetCluster(MatterClusterMapper.ClusterServiceArea, """
        {"0":[{"0":1,"1":null,"2":{"0":{"0":"Kitchen","1":null,"2":null},"1":null}}],"2":[1],"3":1}
        """);
        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None);

        harness.Sink.Discovered.Should().NotContain(d => d is DiscoveredUnknownDevice);
        harness.Sink.Discovered.OfType<DiscoveredVacuumDevice>().Should().NotBeEmpty();
    }

    [Fact]
    public async Task A_poll_that_changes_nothing_does_not_republish_the_picker()
    {
        var rig = Rig(out var node);
        var harness = await DiscoveredRig(node, rig);
        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None);
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterServiceArea, """
        {"0":[{"0":1,"1":null,"2":{"0":{"0":"Kitchen","1":null,"2":null},"1":null}}],"2":[1],"3":1}
        """);
        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None);
        var afterChange = harness.Sink.Discovered.OfType<DiscoveredVacuumDevice>().Count();
        afterChange.Should().Be(2, "the change itself must publish exactly once");

        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None);
        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None);

        harness.Sink.Discovered.OfType<DiscoveredVacuumDevice>().Count().Should().Be(afterChange);
    }

    [Fact]
    public async Task An_endpoint_discovery_never_published_is_not_created_by_a_poll()
    {
        var harness = Rig(out var node);

        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None);
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterServiceArea, RenamedServiceAreaJson);
        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None);

        harness.Sink.Discovered.Should().BeEmpty("only discovery may create a device");
    }

    [Fact]
    public async Task A_picker_unreadable_at_discovery_still_reaches_the_backend_later()
    {
        var rig = Rig(out var node);
        await MatterPluginTestSeam.PublishDiscoveredAsync(rig.Plugin, MatterClusterMapper.Map(
            $"{node.NodeId}:1", "Acme Vacuum",
            new Dictionary<uint, string> { [MatterClusterMapper.ClusterRvcRunMode] = RunModeJson },
            [MatterClusterMapper.DeviceTypeRoboticVacuumCleaner]));
        rig.Sink.Discovered.Should().ContainSingle().Which
            .Should().BeOfType<DiscoveredVacuumDevice>().Which.SelectedAreas.Should().BeNull();

        await rig.Plugin.RefreshNodeStateAsync(node, CancellationToken.None);

        rig.Sink.Discovered.OfType<DiscoveredVacuumDevice>()
            .Should().Contain(d => d.SelectedAreas != null);
    }

    [Fact]
    public async Task A_rename_republishes_even_when_the_run_mode_never_answered()
    {
        var rig = Rig(out var node);
        var harness = await DiscoveredRig(node, rig);
        harness.Adapter.RemoveCluster(MatterClusterMapper.ClusterRvcRunMode);

        harness.Adapter.SetCluster(MatterClusterMapper.ClusterServiceArea, RenamedServiceAreaJson);
        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None);

        harness.Sink.Discovered.OfType<DiscoveredVacuumDevice>()
            .Should().Contain(d => d.SelectedAreas!.AllowedValues.Contains("Study"));
    }

    [Fact]
    public async Task A_refused_republish_neither_freezes_the_state_nor_is_remembered_as_sent()
    {
        var rig = Rig(out var node);
        var harness = await DiscoveredRig(node, rig);
        harness.Sink.RefuseDiscovery = _ => new InvalidOperationException("the backend refused the descriptor");
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterServiceArea, RenamedServiceAreaJson);

        var before = harness.Sink.TypedStates.Count;
        var thrown = await Record.ExceptionAsync(() =>
            harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None));

        thrown.Should().BeNull("a refused descriptor must not abort the poll");
        harness.Sink.TypedStates.Count.Should().BeGreaterThan(before,
            "the state emit sits behind the re-publish and must still happen");

        harness.Sink.RefuseDiscovery = null;
        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None);
        harness.Sink.Discovered.OfType<DiscoveredVacuumDevice>()
            .Should().Contain(d => d.SelectedAreas!.AllowedValues.Contains("Study"));
    }

    [Fact]
    public async Task The_same_rooms_listed_in_another_order_do_not_republish()
    {
        var rig = Rig(out var node);
        var harness = await DiscoveredRig(node, rig);
        var baseline = harness.Sink.Discovered.Count;

        harness.Adapter.SetCluster(MatterClusterMapper.ClusterServiceArea, ReorderedServiceAreaJson);
        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None);
        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None);

        harness.Sink.Discovered.Count.Should().Be(baseline, "the room SET never changed");
    }

    private static async Task<(VacuumDevice State, IReadOnlyList<uint> Probed)> PollAsync()
    {
        var harness = Rig(out var node);
        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None);

        var state = harness.Sink.TypedStates.Select(t => t.State).OfType<VacuumDevice>()
            .Should().NotBeEmpty().And.Subject.Last();
        return (state, harness.Adapter.ReadRequests.Select(r => r.ClusterId).Distinct().ToArray());
    }

    private static MatterStateHarness Rig(out StoredNode node, uint[]? deviceTypes = null)
    {
        var harness = MatterStateHarness.CreateWithTime();
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterRvcRunMode, RunModeJson);
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterRvcCleanMode, CleanModeJson);
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterRvcOperationalState, "{\"4\":1}");
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterServiceArea, ServiceAreaJson);

        var interview = new StoredEndpointInterview(
            EndpointId: 1,
            DeviceTypes: deviceTypes ?? [MatterClusterMapper.DeviceTypeRoboticVacuumCleaner],
            ServerList:
            [
                MatterClusterMapper.ClusterRvcRunMode,
                MatterClusterMapper.ClusterRvcCleanMode,
                MatterClusterMapper.ClusterRvcOperationalState,
                MatterClusterMapper.ClusterServiceArea,
                MatterClusterMapper.ClusterIdentify,
            ]);

        node = harness.MakeNode(0x77) with
        {
            Endpoints = [1],
            EndpointInterviews = [interview],
            IsIcd = false,
        };

        return harness;
    }

    private static async Task<MatterStateHarness> DiscoveredRig(StoredNode node, MatterStateHarness harness)
    {
        await MatterPluginTestSeam.PublishDiscoveredAsync(harness.Plugin, MatterClusterMapper.Map(
            $"{node.NodeId}:1", "Acme Vacuum",
            new Dictionary<uint, string>
            {
                [MatterClusterMapper.ClusterRvcRunMode] = RunModeJson,
                [MatterClusterMapper.ClusterServiceArea] = ServiceAreaJson,
            },
            [MatterClusterMapper.DeviceTypeRoboticVacuumCleaner]));
        return harness;
    }

    [Fact]
    public async Task A_robot_polled_through_the_probe_reports_the_room_the_device_actually_named()
    {
        var (state, _) = await PollAsync();

        state.SelectedAreas.Should().Equal("Lounge");
        state.CurrentArea.Should().Be("Lounge");
    }

    [Fact]
    public async Task Every_verb_the_descriptor_offers_reaches_the_wire_from_the_clusters_the_probe_ACTUALLY_read()
    {
        var (_, probed) = await PollAsync();
        probed.Should().NotContain(MatterClusterMapper.ClusterIdentify, "nothing probes 0x0003");

        var probedSnapshot = new Dictionary<uint, string>
        {
            [MatterClusterMapper.ClusterRvcRunMode] = RunModeJson,
            [MatterClusterMapper.ClusterRvcCleanMode] = CleanModeJson,
            [MatterClusterMapper.ClusterRvcOperationalState] = "{\"4\":1}",
            [MatterClusterMapper.ClusterServiceArea] = ServiceAreaJson,
        };
        probedSnapshot.Keys.Should().BeEquivalentTo(probed, "the fixture must be the probe's real output");

        var vacuum = (DiscoveredVacuumDevice)MatterClusterMapper.Map(
            "77:1", "Acme Vacuum", probedSnapshot, [MatterClusterMapper.DeviceTypeRoboticVacuumCleaner]);

        vacuum.SelectedAreas!.AllowedValues.Should().Equal("Kitchen", "Lounge");

        var translatable = VacuumCommandTokens.All
            .Where(verb => MatterCommandTranslator.TranslateInvokes(
                new DeviceCommand(DeviceType.Vacuum,
                    [new DeviceCommandValue("vacuum.command", CapabilityKind.Enum, TokenValue: verb)]),
                probedSnapshot).Count > 0)
            .ToArray();

        vacuum.Command!.AllowedValues.Should().BeEquivalentTo(translatable);
    }
}
