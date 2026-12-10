using AwesomeAssertions;
using Reeve.Contracts.Devices.Canonical;
using Reeve.PluginAbstractions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterVacuumServiceAreaTests
{
    private const string RunModeJson = """
    {"0":[{"0":"Idle","1":0,"2":[{"1":16384}]},{"0":"Clean","1":7,"2":[{"1":16385}]}],"1":0}
    """;

    private static string Area(int id, string name) =>
        $"{{\"0\":{id},\"1\":null,\"2\":{{\"0\":{{\"0\":\"{name}\",\"1\":null,\"2\":null}},\"1\":null}}}}";

    private static string ServiceAreaJson(string? selected = null, int? current = null)
    {
        var supported = $"\"0\":[{Area(1, "Kitchen")},{Area(2, "Lounge")},{Area(3, "Balcony")}]";
        var parts = new List<string> { supported };
        if (selected is not null) parts.Add($"\"2\":{selected}");
        if (current is not null) parts.Add($"\"3\":{current}");
        return $"{{{string.Join(",", parts)}}}";
    }

    private static Dictionary<uint, string> Snapshot(string? serviceAreaJson)
    {
        var snapshot = new Dictionary<uint, string> { [MatterClusterMapper.ClusterRvcRunMode] = RunModeJson };
        if (serviceAreaJson is not null) snapshot[MatterClusterMapper.ClusterServiceArea] = serviceAreaJson;
        return snapshot;
    }

    [Fact]
    public void A_vacuum_offering_service_areas_advertises_them_as_a_controllable_token_set()
    {
        var vacuum = (DiscoveredVacuumDevice)MatterClusterMapper.Map(
            "src", "Acme Vacuum", Snapshot(ServiceAreaJson()),
            [MatterClusterMapper.DeviceTypeRoboticVacuumCleaner]);

        vacuum.SelectedAreas.Should().NotBeNull();
        vacuum.SelectedAreas!.IsControllable.Should().BeTrue();
        vacuum.SelectedAreas.AllowedValues.Should().Equal("Kitchen", "Lounge", "Balcony");
    }

    [Fact]
    public void Each_room_carries_the_AreaId_the_vacuum_itself_uses()
    {
        var vacuum = (DiscoveredVacuumDevice)MatterClusterMapper.Map(
            "src", "Acme Vacuum", Snapshot(ServiceAreaJson()), [MatterClusterMapper.DeviceTypeRoboticVacuumCleaner]);

        var expected = new[] { new CapabilityOption("Kitchen", "1"), new CapabilityOption("Lounge", "2"), new CapabilityOption("Balcony", "3") };
        vacuum.SelectedAreas!.Options.Should().BeEquivalentTo(expected, o => o.WithStrictOrdering());
        vacuum.CurrentArea!.Options.Should().BeEquivalentTo(expected, o => o.WithStrictOrdering());
    }

    [Fact]
    public void A_vacuum_without_the_cluster_offers_no_room_picker_at_all()
    {
        var vacuum = (DiscoveredVacuumDevice)MatterClusterMapper.Map(
            "src", "Acme Vacuum", Snapshot(null), [MatterClusterMapper.DeviceTypeRoboticVacuumCleaner]);

        vacuum.SelectedAreas.Should().BeNull();
    }

    [Fact]
    public void A_vacuum_that_has_the_cluster_but_names_no_areas_offers_no_picker_either()
    {
        var vacuum = (DiscoveredVacuumDevice)MatterClusterMapper.Map(
            "src", "Acme Vacuum", Snapshot("{\"0\":[]}"),
            [MatterClusterMapper.DeviceTypeRoboticVacuumCleaner]);

        vacuum.SelectedAreas.Should().BeNull();
    }

    [Fact]
    public void The_service_area_cluster_is_read_rather_than_left_unprobed()
    {
        MatterClusterMapper.MappedClusterIds.Should().Contain(MatterClusterMapper.ClusterServiceArea);
        MatterClusterMapper.IsMappedCluster(MatterClusterMapper.ClusterServiceArea).Should().BeTrue();
    }

    [Fact]
    public void The_area_underway_is_advertised_read_only_over_the_same_room_names()
    {
        var vacuum = (DiscoveredVacuumDevice)MatterClusterMapper.Map(
            "src", "Acme Vacuum", Snapshot(ServiceAreaJson()),
            [MatterClusterMapper.DeviceTypeRoboticVacuumCleaner]);

        vacuum.CurrentArea.Should().NotBeNull();
        vacuum.CurrentArea!.IsControllable.Should().BeFalse();
        vacuum.CurrentArea.AllowedValues.Should().Equal("Kitchen", "Lounge", "Balcony");
    }

    [Fact]
    public void What_is_advertised_is_exactly_what_a_command_can_resolve_even_when_rooms_share_a_name()
    {
        var duplicated = $"{{\"0\":[{Area(4, "Bedroom")},{Area(7, "Bedroom")}]}}";

        var vacuum = (DiscoveredVacuumDevice)MatterClusterMapper.Map(
            "src", "Acme Vacuum", Snapshot(duplicated),
            [MatterClusterMapper.DeviceTypeRoboticVacuumCleaner]);

        vacuum.SelectedAreas!.AllowedValues.Should().Equal("Bedroom (4)", "Bedroom (7)");
        vacuum.SelectedAreas.Options.Should().BeEquivalentTo(
            new[] { new CapabilityOption("Bedroom (4)", "4"), new CapabilityOption("Bedroom (7)", "7") },
            o => o.WithStrictOrdering());

        var invokes = SelectAreas(["Bedroom (7)"], duplicated);
        invokes.Should().ContainSingle();
        invokes[0].CommandJson.Should().Be("{\"0\":[7]}");
    }

    private static VacuumDevice Fold(string? serviceAreaJson) =>
        MatterStateTranslator.Translate(
            Guid.NewGuid(), "src", "Acme Vacuum", Snapshot(serviceAreaJson), online: true, lastUpdateUtc: null,
            MatterClusterMapper.DeviceTypeRoboticVacuumCleaner)
            .Should().BeOfType<VacuumDevice>().Subject;

    [Fact]
    public void A_reported_selection_is_named_in_the_order_the_device_lists_its_areas()
    {
        Fold(ServiceAreaJson(selected: "[3,1]")).SelectedAreas.Should().Equal("Kitchen", "Balcony");
    }

    [Fact]
    public void A_reported_EMPTY_selection_is_the_whole_home_and_survives_as_an_empty_list()
    {
        Fold(ServiceAreaJson(selected: "[]")).SelectedAreas.Should().BeEmpty();
    }

    [Fact]
    public void A_device_that_has_never_reported_a_selection_reads_as_null_not_as_the_whole_home()
    {
        Fold(ServiceAreaJson()).SelectedAreas.Should().BeNull();
        Fold(null).SelectedAreas.Should().BeNull();
    }

    [Fact]
    public void A_selection_naming_rooms_the_device_no_longer_lists_reports_only_the_ones_it_offers()
    {
        Fold(ServiceAreaJson(selected: "[1,98]")).SelectedAreas.Should().Equal("Kitchen");
        Fold(ServiceAreaJson(selected: "[98,99]")).SelectedAreas.Should().BeNull();
    }

    [Fact]
    public void Every_token_a_selection_reports_is_one_the_picker_can_send_back()
    {
        var map = MatterServiceAreas.Read(ServiceAreaJson());
        var reported = Fold(ServiceAreaJson(selected: "[1,98,3]")).SelectedAreas!;

        reported.Should().BeSubsetOf(map.Tokens);
        map.IdsFor(reported).Should().Equal(1u, 3u);
    }

    [Fact]
    public void The_current_area_is_reported_as_the_device_names_it()
    {
        Fold(ServiceAreaJson(current: 2)).CurrentArea.Should().Be("Lounge");
        Fold(ServiceAreaJson()).CurrentArea.Should().BeNull();
        Fold(ServiceAreaJson(current: 99)).CurrentArea.Should().BeNull();
    }

    private static IReadOnlyList<MatterCommandTranslator.ClusterInvoke> SelectAreas(
        IReadOnlyList<string> tokens, string? serviceAreaJson)
        => MatterCommandTranslator.TranslateInvokes(
            new DeviceCommand(DeviceType.Vacuum,
                [DeviceCommandValue.TokenSet("vacuum.selectedAreas", tokens)]),
            Snapshot(serviceAreaJson));

    [Fact]
    public void Choosing_rooms_invokes_SelectAreas_with_the_ids_in_the_devices_own_order()
    {
        var invokes = SelectAreas(["Balcony", "Kitchen"], ServiceAreaJson());

        invokes.Should().ContainSingle();
        invokes[0].ClusterId.Should().Be(MatterClusterMapper.ClusterServiceArea);
        invokes[0].CommandId.Should().Be(0x00);
        invokes[0].CommandJson.Should().Be("{\"0\":[1,3]}");
    }

    [Fact]
    public void Choosing_NO_rooms_is_a_real_command_that_sends_an_empty_list_for_the_whole_home()
    {
        var invokes = SelectAreas([], ServiceAreaJson());

        invokes.Should().ContainSingle();
        invokes[0].CommandJson.Should().Be("{\"0\":[]}");
    }

    [Fact]
    public void An_empty_selection_beside_ANY_verb_is_the_picker_echoing_back_what_it_was_shown()
    {
        foreach (var verb in new[] { "locate", "stop", "start", "pause", "return_to_base" })
        {
            var invokes = MatterCommandTranslator.TranslateInvokes(
                new DeviceCommand(DeviceType.Vacuum,
                [
                    new DeviceCommandValue("vacuum.command", CapabilityKind.Enum, TokenValue: verb),
                    DeviceCommandValue.TokenSet("vacuum.selectedAreas", []),
                ]),
                Snapshot(ServiceAreaJson()));

            invokes.Should().NotContain(
                i => i.ClusterId == MatterClusterMapper.ClusterServiceArea,
                $"'{verb}' must not re-arm the whole home on its way past");
        }
    }

    [Fact]
    public void A_request_naming_only_renamed_rooms_reaches_no_wire_and_so_is_refused_by_the_send_path()
    {
        SelectAreas(["Attic", "Cellar"], ServiceAreaJson()).Should().BeEmpty();

        MatterCommandTranslator.ReachesTheWire(
            DeviceType.Vacuum,
            DeviceCommandValue.TokenSet("vacuum.selectedAreas", ["Attic"]),
            Snapshot(ServiceAreaJson())).Should().BeFalse();
    }

    [Fact]
    public void Rooms_are_selected_BEFORE_the_robot_is_told_to_start()
    {
        var invokes = MatterCommandTranslator.TranslateInvokes(
            new DeviceCommand(DeviceType.Vacuum,
            [
                new DeviceCommandValue("vacuum.command", CapabilityKind.Enum, TokenValue: VacuumCommandTokens.Start),
                DeviceCommandValue.TokenSet("vacuum.selectedAreas", ["Kitchen"]),
            ]),
            Snapshot(ServiceAreaJson()));

        invokes.Should().HaveCount(2);
        invokes[0].ClusterId.Should().Be(MatterClusterMapper.ClusterServiceArea);
        invokes[1].ClusterId.Should().Be(MatterClusterMapper.ClusterRvcRunMode);
    }

    [Fact]
    public void The_suction_is_set_BEFORE_the_robot_is_told_to_start()
    {
        var snapshot = Snapshot(ServiceAreaJson());
        snapshot[MatterClusterMapper.ClusterRvcCleanMode] =
            """{"0":[{"0":"Quiet","1":0,"2":[]},{"0":"Turbo","1":9,"2":[]}],"1":0}""";

        var invokes = MatterCommandTranslator.TranslateInvokes(
            new DeviceCommand(DeviceType.Vacuum,
            [
                new DeviceCommandValue("vacuum.command", CapabilityKind.Enum, TokenValue: VacuumCommandTokens.Start),
                new DeviceCommandValue("vacuum.fanSpeed", CapabilityKind.OpenEnum, TextValue: "Turbo"),
            ]),
            snapshot);

        invokes.Should().HaveCount(2);
        invokes[0].ClusterId.Should().Be(MatterClusterMapper.ClusterRvcCleanMode);
        invokes[1].ClusterId.Should().Be(MatterClusterMapper.ClusterRvcRunMode);
    }

    [Fact]
    public async Task A_robot_that_cannot_start_fails_the_command_instead_of_reporting_success()
    {
        var harness = MatterStateHarness.Create();
        const string deviceSourceId = "42:1";
        MatterPluginTestSeam.SeedAccumulatorCluster(
            harness.Plugin, deviceSourceId, MatterClusterMapper.ClusterRvcRunMode, RunModeJson);
        harness.Adapter.InvokeResponseJson = "{\"0\":67}";

        var command = new DeviceCommand(DeviceType.Vacuum,
            [new DeviceCommandValue("vacuum.command", CapabilityKind.Enum, TokenValue: VacuumCommandTokens.Start)]);

        var act = () => harness.Plugin.SendDeviceCommandAsync(deviceSourceId, command, CancellationToken.None);

        (await act.Should().ThrowAsync<MatterCommandFailedException>()).WithMessage("*DustBinFull*");
    }

    [Fact]
    public async Task A_robot_that_cannot_find_its_dock_fails_return_to_base()
    {
        var harness = MatterStateHarness.Create();
        const string deviceSourceId = "42:1";
        MatterPluginTestSeam.SeedAccumulatorCluster(
            harness.Plugin, deviceSourceId, MatterClusterMapper.ClusterRvcOperationalState, "{\"4\":1}");
        harness.Adapter.InvokeResponseJson = "{\"0\":{\"0\":64}}";

        var command = new DeviceCommand(DeviceType.Vacuum,
        [
            new DeviceCommandValue(
                "vacuum.command", CapabilityKind.Enum, TokenValue: VacuumCommandTokens.ReturnToBase),
        ]);

        var act = () => harness.Plugin.SendDeviceCommandAsync(deviceSourceId, command, CancellationToken.None);

        (await act.Should().ThrowAsync<MatterCommandFailedException>()).WithMessage("*FailedToFindChargingDock*");
    }

    private static async Task<MatterStateHarness> SendAsync(
        string? refusalJson, params DeviceCommandValue[] values)
    {
        var harness = MatterStateHarness.Create();
        const string deviceSourceId = "42:1";
        MatterPluginTestSeam.SeedAccumulatorCluster(
            harness.Plugin, deviceSourceId, MatterClusterMapper.ClusterRvcRunMode, RunModeJson);
        MatterPluginTestSeam.SeedAccumulatorCluster(
            harness.Plugin, deviceSourceId, MatterClusterMapper.ClusterServiceArea, ServiceAreaJson());
        harness.Adapter.InvokeResponseJson = refusalJson;
        await harness.FabricStore().SaveNodeAsync(harness.MakeNode(42) with { Endpoints = [1] });

        try
        {
            await harness.Plugin.SendDeviceCommandAsync(
                deviceSourceId, new DeviceCommand(DeviceType.Vacuum, values), CancellationToken.None);
        }
        catch (MatterCommandFailedException)
        {
        }

        return harness;
    }

    private static Task<(MatterStateHarness Harness, Exception? Failure)> SendForOutcomeAsync(
        string? refusalJson, string? operationalStateJson, params DeviceCommandValue[] values) =>
        SendForOutcomeAsync(null, refusalJson, operationalStateJson, values);

    private static async Task<(MatterStateHarness Harness, Exception? Failure)> SendForOutcomeAsync(
        List<(Microsoft.Extensions.Logging.LogLevel Level, string Message)>? log,
        string? refusalJson, string? operationalStateJson, params DeviceCommandValue[] values)
    {
        var harness = log is null
            ? MatterStateHarness.Create()
            : MatterStateHarness.CreateWithLogger(new LevelCapturingLogger(log));
        const string deviceSourceId = "42:1";
        MatterPluginTestSeam.SeedAccumulatorCluster(
            harness.Plugin, deviceSourceId, MatterClusterMapper.ClusterRvcRunMode, RunModeJson);
        MatterPluginTestSeam.SeedAccumulatorCluster(
            harness.Plugin, deviceSourceId, MatterClusterMapper.ClusterServiceArea, ServiceAreaJson());
        if (operationalStateJson is not null)
        {
            MatterPluginTestSeam.SeedAccumulatorCluster(
                harness.Plugin, deviceSourceId, MatterClusterMapper.ClusterRvcOperationalState, operationalStateJson);
        }

        harness.Adapter.InvokeResponseJson = refusalJson;
        await harness.FabricStore().SaveNodeAsync(harness.MakeNode(42) with { Endpoints = [1] });

        var failure = await Record.ExceptionAsync(() => harness.Plugin.SendDeviceCommandAsync(
            deviceSourceId, new DeviceCommand(DeviceType.Vacuum, values), CancellationToken.None));
        return (harness, failure);
    }

    private const string RefusesSelectAreasAcceptsTheVerb = "{\"0\":2}";

    [Theory]
    [InlineData(VacuumCommandTokens.Pause)]
    [InlineData(VacuumCommandTokens.ReturnToBase)]
    public async Task A_halt_the_robot_is_still_running_after_carries_no_settings_out_with_it(string halt)
    {
        var (harness, failure) = await SendForOutcomeAsync(RefusesSelectAreasAcceptsTheVerb, null,
            Verb(halt), DeviceCommandValue.TokenSet("vacuum.selectedAreas", ["Kitchen"]));

        failure.Should().BeNull("the robot halted, and only the settings it cannot take mid-run went unsent");
        harness.Adapter.InvokeRequests.Should().ContainSingle()
            .Which.ClusterId.Should().Be(MatterClusterMapper.ClusterRvcOperationalState);
    }

    [Fact]
    public async Task A_resume_carries_no_settings_out_with_it_either()
    {
        var (harness, failure) = await SendForOutcomeAsync(RefusesSelectAreasAcceptsTheVerb, "{\"4\":2}",
            Verb(VacuumCommandTokens.Start), DeviceCommandValue.TokenSet("vacuum.selectedAreas", ["Kitchen"]));

        failure.Should().BeNull("the resume was accepted; nothing else was worth failing it over");
        harness.Adapter.InvokeRequests.Should().ContainSingle()
            .Which.ClusterId.Should().Be(MatterClusterMapper.ClusterRvcOperationalState);
    }

    [Fact]
    public async Task A_stop_still_takes_its_settings_with_it_because_the_robot_lands_idle()
    {
        var (harness, failure) = await SendForOutcomeAsync(null, null,
            Verb(VacuumCommandTokens.Stop), DeviceCommandValue.TokenSet("vacuum.selectedAreas", ["Kitchen"]));

        failure.Should().BeNull();
        harness.Adapter.InvokeRequests.Select(r => r.ClusterId).Should().Equal(
            MatterClusterMapper.ClusterRvcRunMode, MatterClusterMapper.ClusterServiceArea);
    }

    [Theory]
    [InlineData(VacuumCommandTokens.Pause, null)]
    [InlineData(VacuumCommandTokens.ReturnToBase, null)]
    [InlineData(VacuumCommandTokens.Start, "{\"4\":2}")]
    public void A_setting_the_verb_cannot_carry_out_is_named_rather_than_dropped_without_a_word(
        string verb, string? operationalStateJson)
    {
        var snapshot = Snapshot(ServiceAreaJson());
        if (operationalStateJson is not null)
            snapshot[MatterClusterMapper.ClusterRvcOperationalState] = operationalStateJson;
        var rooms = DeviceCommandValue.TokenSet("vacuum.selectedAreas", ["Kitchen"]);
        var command = new DeviceCommand(DeviceType.Vacuum, [Verb(verb), rooms]);

        MatterCommandTranslator.ReachesTheWire(DeviceType.Vacuum, rooms, snapshot).Should().BeTrue();
        MatterCommandTranslator.TranslateInvokes(command, snapshot).Should().ContainSingle();
        MatterCommandTranslator.ValuesWithheldFromTheWire(command, snapshot)
            .Should().Equal(new WithheldValue("vacuum.selectedAreas", WithheldReason.RefusedMidRun));
    }

    [Fact]
    public async Task A_setting_withheld_mid_run_is_named_in_a_warning_when_the_verb_is_sent()
    {
        var log = new List<(Microsoft.Extensions.Logging.LogLevel Level, string Message)>();

        var (harness, failure) = await SendForOutcomeAsync(log, null, null,
            Verb(VacuumCommandTokens.Pause), DeviceCommandValue.TokenSet("vacuum.selectedAreas", ["Kitchen"]));

        failure.Should().BeNull();
        harness.Adapter.InvokeRequests.Should().ContainSingle()
            .Which.ClusterId.Should().Be(MatterClusterMapper.ClusterRvcOperationalState);
        log.Should().Contain(entry => entry.Level == Microsoft.Extensions.Logging.LogLevel.Warning
            && entry.Message.Contains("withheld vacuum.selectedAreas", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_empty_picker_beside_a_verb_is_noted_and_only_the_verb_is_sent()
    {
        var log = new List<(Microsoft.Extensions.Logging.LogLevel Level, string Message)>();

        var (harness, failure) = await SendForOutcomeAsync(log, null, null,
            Verb(VacuumCommandTokens.Stop), DeviceCommandValue.TokenSet("vacuum.selectedAreas", []));

        failure.Should().BeNull();
        harness.Adapter.InvokeRequests.Should().ContainSingle()
            .Which.ClusterId.Should().NotBe(MatterClusterMapper.ClusterServiceArea);
        log.Should().Contain(entry => entry.Level == Microsoft.Extensions.Logging.LogLevel.Information
            && entry.Message.Contains("carried out its verb without vacuum.selectedAreas", StringComparison.Ordinal));
    }

    [Fact]
    public void An_empty_picker_a_stop_leaves_behind_is_named_too()
    {
        var command = new DeviceCommand(DeviceType.Vacuum,
            [Verb(VacuumCommandTokens.Stop), DeviceCommandValue.TokenSet("vacuum.selectedAreas", [])]);

        MatterCommandTranslator.ValuesWithheldFromTheWire(command, Snapshot(ServiceAreaJson()))
            .Should().Equal(new WithheldValue("vacuum.selectedAreas", WithheldReason.NothingSelected));
    }

    [Fact]
    public void A_command_whose_every_value_reaches_the_device_withholds_nothing()
    {
        var command = new DeviceCommand(DeviceType.Vacuum,
            [Verb(VacuumCommandTokens.Stop), DeviceCommandValue.TokenSet("vacuum.selectedAreas", ["Kitchen"])]);

        MatterCommandTranslator.ValuesWithheldFromTheWire(command, Snapshot(ServiceAreaJson())).Should().BeEmpty();
    }

    private static DeviceCommandValue Verb(string token) =>
        new("vacuum.command", CapabilityKind.Enum, TokenValue: token);

    [Fact]
    public async Task A_setting_the_send_path_withholds_is_named_where_an_operator_can_read_it()
    {
        var warnings = new List<string>();
        var harness = MatterStateHarness.CreateWithLogger(new WarningLog(warnings));
        const string deviceSourceId = "42:1";
        MatterPluginTestSeam.SeedAccumulatorCluster(
            harness.Plugin, deviceSourceId, MatterClusterMapper.ClusterRvcRunMode, RunModeJson);
        MatterPluginTestSeam.SeedAccumulatorCluster(
            harness.Plugin, deviceSourceId, MatterClusterMapper.ClusterServiceArea, ServiceAreaJson());
        await harness.FabricStore().SaveNodeAsync(harness.MakeNode(42) with { Endpoints = [1] });

        await harness.Plugin.SendDeviceCommandAsync(deviceSourceId,
            new DeviceCommand(DeviceType.Vacuum,
                [Verb(VacuumCommandTokens.Pause), DeviceCommandValue.TokenSet("vacuum.selectedAreas", ["Kitchen"])]),
            CancellationToken.None);

        warnings.Should().ContainMatch("*vacuum.selectedAreas*never reached the wire*",
            "the resident is told a command applied in full, so the value that never left the plugin has to be "
            + "recoverable from the log the operator reads when they ask why the rooms did not change");
    }

    [Fact]
    public async Task A_command_that_reaches_the_wire_whole_warns_about_nothing()
    {
        var warnings = new List<string>();
        var harness = MatterStateHarness.CreateWithLogger(new WarningLog(warnings));
        const string deviceSourceId = "42:1";
        MatterPluginTestSeam.SeedAccumulatorCluster(
            harness.Plugin, deviceSourceId, MatterClusterMapper.ClusterRvcRunMode, RunModeJson);
        MatterPluginTestSeam.SeedAccumulatorCluster(
            harness.Plugin, deviceSourceId, MatterClusterMapper.ClusterServiceArea, ServiceAreaJson());
        await harness.FabricStore().SaveNodeAsync(harness.MakeNode(42) with { Endpoints = [1] });

        await harness.Plugin.SendDeviceCommandAsync(deviceSourceId,
            new DeviceCommand(DeviceType.Vacuum,
                [Verb(VacuumCommandTokens.Stop), DeviceCommandValue.TokenSet("vacuum.selectedAreas", ["Kitchen"])]),
            CancellationToken.None);

        warnings.Should().NotContainMatch("*never reached the wire*",
            "a stop ends the run and carries its settings with it; a line on a command that was carried out "
            + "whole trains an operator to ignore the one that matters");
    }

    private sealed class WarningLog : Microsoft.Extensions.Logging.ILogger
    {
        private readonly List<string> _warnings;
        public WarningLog(List<string> warnings) => _warnings = warnings;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;

        public void Log<TState>(
            Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId,
            TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            LoggedSecrets.Check(state);
            if (logLevel == Microsoft.Extensions.Logging.LogLevel.Warning)
                _warnings.Add(formatter(state, exception));
        }
    }

    [Theory]
    [InlineData(VacuumCommandTokens.Stop)]
    [InlineData(VacuumCommandTokens.Pause)]
    [InlineData(VacuumCommandTokens.ReturnToBase)]
    public async Task A_refused_room_change_never_swallows_the_order_to_halt(string halt)
    {
        var harness = await SendAsync("{\"0\":2}", Verb(halt), DeviceCommandValue.TokenSet(
            "vacuum.selectedAreas", ["Kitchen"]));

        harness.Adapter.InvokeRequests[0].ClusterId.Should().NotBe(MatterClusterMapper.ClusterServiceArea,
            "a settings refusal must never be able to swallow a halt");
        harness.Adapter.InvokeRequests.Should().Contain(r =>
            r.ClusterId == MatterClusterMapper.ClusterRvcRunMode ||
            r.ClusterId == MatterClusterMapper.ClusterRvcOperationalState);
    }

    [Fact]
    public async Task A_halt_does_not_re_arm_the_whole_home_on_its_way_out()
    {
        var harness = await SendAsync(null, Verb(VacuumCommandTokens.Stop),
            DeviceCommandValue.TokenSet("vacuum.selectedAreas", []));

        harness.Adapter.InvokeRequests.Should().NotContain(r =>
            r.ClusterId == MatterClusterMapper.ClusterServiceArea);
    }

    [Fact]
    public async Task A_refusal_stops_the_invokes_queued_behind_it()
    {
        var harness = await SendAsync("{\"0\":1}", Verb(VacuumCommandTokens.Start),
            DeviceCommandValue.TokenSet("vacuum.selectedAreas", ["Kitchen"]));

        harness.Adapter.InvokeRequests.Should().ContainSingle()
            .Which.ClusterId.Should().Be(MatterClusterMapper.ClusterServiceArea);
    }

    [Fact]
    public async Task A_refused_verb_still_reads_the_device_back()
    {
        var harness = await SendAsync("{\"0\":1}", Verb(VacuumCommandTokens.Start));

        harness.Sink.TypedStates.Should().NotBeEmpty("a refused command must still leave the tile honest");
    }

    [Fact]
    public void A_vendor_scoped_mode_tag_is_not_the_standard_tag_that_shares_its_number()
    {
        const string modes = """
        {"0":[{"0":"Carpet boost","1":4,"2":[{"0":4477,"1":16385}]},
              {"0":"Clean","1":7,"2":[{"1":16385}]}],"1":0}
        """;
        var snapshot = new Dictionary<uint, string> { [MatterClusterMapper.ClusterRvcRunMode] = modes };

        var invokes = MatterCommandTranslator.TranslateInvokes(
            new DeviceCommand(DeviceType.Vacuum, [Verb(VacuumCommandTokens.Start)]), snapshot);

        invokes.Should().ContainSingle().Which.CommandJson.Should().Be("{\"0\":7}");
    }

    [Fact]
    public async Task What_the_plugin_puts_on_the_wire_is_the_endpoint_command_and_payload_it_translated()
    {
        var harness = MatterStateHarness.Create();
        const string deviceSourceId = "42:1";
        MatterPluginTestSeam.SeedAccumulatorCluster(
            harness.Plugin, deviceSourceId, MatterClusterMapper.ClusterRvcRunMode, RunModeJson);
        MatterPluginTestSeam.SeedAccumulatorCluster(
            harness.Plugin, deviceSourceId, MatterClusterMapper.ClusterServiceArea, ServiceAreaJson());

        await harness.Plugin.SendDeviceCommandAsync(deviceSourceId,
            new DeviceCommand(DeviceType.Vacuum,
            [
                new DeviceCommandValue("vacuum.command", CapabilityKind.Enum, TokenValue: VacuumCommandTokens.Start),
                DeviceCommandValue.TokenSet("vacuum.selectedAreas", ["Kitchen"]),
            ]),
            CancellationToken.None);

        var sent = harness.Adapter.InvokeRequests;
        sent.Should().HaveCount(2);
        sent.Should().OnlyContain(r => r.NodeId == 42UL && r.EndpointId == (ushort)1);

        sent[0].ClusterId.Should().Be(MatterClusterMapper.ClusterServiceArea);
        sent[0].CommandId.Should().Be(0x00u);
        sent[0].CommandJson.Should().Be("{\"0\":[1]}");

        sent[1].ClusterId.Should().Be(MatterClusterMapper.ClusterRvcRunMode);
        sent[1].CommandId.Should().Be(0x00u);
        sent[1].CommandJson.Should().Be("{\"0\":7}");
    }

    [Fact]
    public async Task A_robot_that_REFUSES_the_rooms_fails_the_command_instead_of_reporting_success()
    {
        var harness = MatterStateHarness.Create();
        const string deviceSourceId = "42:1";
        MatterPluginTestSeam.SeedAccumulatorCluster(
            harness.Plugin, deviceSourceId, MatterClusterMapper.ClusterServiceArea, ServiceAreaJson());
        harness.Adapter.InvokeResponseJson = "{\"0\":1,\"1\":\"no such room\"}";

        var command = new DeviceCommand(DeviceType.Vacuum,
            [DeviceCommandValue.TokenSet("vacuum.selectedAreas", ["Kitchen"])]);

        var act = () => harness.Plugin.SendDeviceCommandAsync(deviceSourceId, command, CancellationToken.None);

        (await act.Should().ThrowAsync<MatterCommandFailedException>())
            .WithMessage("*UnsupportedArea*no such room*");
    }

    [Fact]
    public void A_room_request_to_a_vacuum_with_no_service_area_cluster_reaches_no_wire()
    {
        SelectAreas(["Kitchen"], null).Should().BeEmpty();
    }
}
