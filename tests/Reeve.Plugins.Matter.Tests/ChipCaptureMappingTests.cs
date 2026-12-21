using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AwesomeAssertions;
using Reeve.Contracts.Devices.Canonical;
using Reeve.PluginAbstractions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class ChipCaptureMappingTests
{
    private const ulong NodeId = 77UL;
    private const string AcceptedCommandList = "65529";
    private const string AttributeList = "65531";

    private static readonly Regex RefusedTargets = new(
        @"(?:endpoint (?<endpoint>\d+): )?(?<kind>command|attribute) 0x(?<id>[0-9A-F]+) (?:on|of) cluster 0x(?<cluster>[0-9A-F]+)");

    private static readonly IReadOnlyDictionary<string, (ushort Endpoint, DeviceType Type)[]> Expected =
        new Dictionary<string, (ushort, DeviceType)[]>
    {
        ["all-devices-app/air-purifier"] = [(1, DeviceType.AirPurifier)],
        ["all-devices-app/air-quality-sensor"] = [(2, DeviceType.Sensor)],
        ["all-devices-app/air-quality-sensor-full"] = [(3, DeviceType.Sensor)],
        ["all-devices-app/ambient-context-sensor"] = [],
        ["all-devices-app/chime"] = [(5, DeviceType.Chime)],
        ["all-devices-app/closure"] = [(6, DeviceType.Cover), (64, DeviceType.Cover), (65, DeviceType.Cover), (66, DeviceType.Cover), (67, DeviceType.Light)],
        ["all-devices-app/closure-no-lt"] = [(7, DeviceType.Cover), (68, DeviceType.Cover), (69, DeviceType.Cover), (70, DeviceType.Cover), (71, DeviceType.Light)],
        ["all-devices-app/closure-no-ps-no-sp"] = [(8, DeviceType.Cover), (72, DeviceType.Cover), (73, DeviceType.Cover), (74, DeviceType.Cover), (75, DeviceType.Light)],
        ["all-devices-app/color-temperature-light"] = [(9, DeviceType.Light)],
        ["all-devices-app/contact-sensor"] = [(10, DeviceType.Sensor)],
        ["all-devices-app/cooktop"] = [(11, DeviceType.Appliance)],
        ["all-devices-app/device-energy-management"] = [],
        ["all-devices-app/dimmable-light"] = [(13, DeviceType.Light)],
        ["all-devices-app/dimmable-plug-in-unit"] = [(14, DeviceType.Outlet)],
        ["all-devices-app/dishwasher"] = [(15, DeviceType.Appliance)],
        ["all-devices-app/doorbell"] = [(0, DeviceType.SceneController)],
        ["all-devices-app/electrical-sensor"] = [(17, DeviceType.Sensor)],
        ["all-devices-app/extended-color-light"] = [(18, DeviceType.Light)],
        ["all-devices-app/extractor-hood"] = [(19, DeviceType.Fan)],
        ["all-devices-app/fan"] = [(20, DeviceType.Fan)],
        ["all-devices-app/fan-no-onoff"] = [(21, DeviceType.Fan)],
        ["all-devices-app/flow-sensor"] = [(22, DeviceType.Sensor)],
        ["all-devices-app/generic-switch"] = [(0, DeviceType.SceneController)],
        ["all-devices-app/humidity-conditioner"] = [(24, DeviceType.Switch)],
        ["all-devices-app/humidity-sensor"] = [(25, DeviceType.Sensor)],
        ["all-devices-app/irrigation-system"] = [(26, DeviceType.Sensor), (78, DeviceType.Valve), (79, DeviceType.Valve), (80, DeviceType.Valve)],
        ["all-devices-app/laundry-dryer"] = [(27, DeviceType.Appliance)],
        ["all-devices-app/laundry-washer"] = [(28, DeviceType.Appliance)],
        ["all-devices-app/light-sensor"] = [(29, DeviceType.Sensor)],
        ["all-devices-app/microwave-oven"] = [(30, DeviceType.Appliance)],
        ["all-devices-app/mode-select"] = [],
        ["all-devices-app/mounted-dimmable-load-control"] = [(32, DeviceType.Switch)],
        ["all-devices-app/mounted-on-off-control"] = [(33, DeviceType.Switch)],
        ["all-devices-app/network-infrastructure-manager"] = [],
        ["all-devices-app/occupancy-sensor"] = [(35, DeviceType.Sensor)],
        ["all-devices-app/on-off-light"] = [(36, DeviceType.Light)],
        ["all-devices-app/on-off-light-switch"] = [],
        ["all-devices-app/on-off-plug-in-unit"] = [(38, DeviceType.Outlet)],
        ["all-devices-app/oven"] = [(39, DeviceType.Appliance)],
        ["all-devices-app/oven-2"] = [(40, DeviceType.Appliance)],
        ["all-devices-app/power-source"] = [],
        ["all-devices-app/pressure-sensor"] = [(42, DeviceType.Sensor)],
        ["all-devices-app/proximity-ranger"] = [],
        ["all-devices-app/rain-sensor"] = [(44, DeviceType.Sensor)],
        ["all-devices-app/refrigerator"] = [(45, DeviceType.Appliance)],
        ["all-devices-app/refrigerator-2"] = [(46, DeviceType.Appliance)],
        ["all-devices-app/robotic-vacuum-cleaner"] = [(47, DeviceType.Vacuum)],
        ["all-devices-app/room-air-conditioner"] = [(48, DeviceType.Climate)],
        ["all-devices-app/room-air-conditioner-with-sensors"] = [(49, DeviceType.Climate), (89, DeviceType.Sensor), (90, DeviceType.Sensor)],
        ["all-devices-app/smoke-co-alarm"] = [(50, DeviceType.SmokeCoDetector)],
        ["all-devices-app/soil-sensor"] = [(51, DeviceType.Sensor)],
        ["all-devices-app/speaker"] = [(52, DeviceType.MediaPlayer)],
        ["all-devices-app/temperature-sensor"] = [(53, DeviceType.Sensor)],
        ["all-devices-app/thermostat"] = [(54, DeviceType.Climate)],
        ["all-devices-app/thread-border-router"] = [],
        ["all-devices-app/water-freeze-detector"] = [(56, DeviceType.Sensor)],
        ["all-devices-app/water-heater"] = [(57, DeviceType.WaterHeater)],
        ["all-devices-app/water-leak-detector"] = [(58, DeviceType.Sensor)],
        ["all-devices-app/water-valve"] = [(59, DeviceType.Valve)],
        ["all-devices-app/window-covering"] = [(60, DeviceType.Cover)],
        ["all-devices-app/bridged-on-off-light"] = [(63, DeviceType.Light)],
        ["chip-air-purifier-app/air-purifier"] = [(1, DeviceType.AirPurifier), (2, DeviceType.Sensor), (5, DeviceType.Climate)],
        ["chip-camera-app/camera"] = [(1, DeviceType.Camera)],
        ["chip-electrical-protection-app/electrical-protection"] = [(2, DeviceType.Switch)],
        ["chip-energy-gateway-app/energy-gateway"] = [],
        ["chip-evse-app/evse"] = [(1, DeviceType.EvCharger)],
        ["chip-lock-app/door-lock"] = [(1, DeviceType.Lock)],
        ["chip-microwave-oven-app/microwave-oven"] = [(1, DeviceType.Appliance)],
        ["chip-rvc-app/robotic-vacuum-cleaner"] = [(1, DeviceType.Vacuum)],
        ["chip-tv-app/tv"] = [(1, DeviceType.MediaPlayer), (2, DeviceType.MediaPlayer)],
        ["closure-app/closure"] = [(1, DeviceType.Cover), (2, DeviceType.Cover), (3, DeviceType.Cover)],
        ["fabric-bridge-app/fabric-bridge"] = [],
        ["lit-icd-app/contact-sensor"] = [(1, DeviceType.Sensor)],
        ["matter-water-heater-app/water-heater"] = [(1, DeviceType.WaterHeater)],
        ["thermostat-app/thermostat"] = [(1, DeviceType.Climate)],
    };

    private static readonly IReadOnlyDictionary<string, string[]> RefusedDeclaredCommands =
        new Dictionary<string, string[]>
    {
        ["all-devices-app/cooktop"] = ["11 appliance.channels[76].isOn=True", "11 appliance.channels[77].isOn=True"],
        ["all-devices-app/oven"] = ["39 appliance.channels[82].isOn=True"],
        ["all-devices-app/oven-2"] = ["40 appliance.channels[85].isOn=True"],
        ["chip-electrical-protection-app/electrical-protection"] = ["2 switch.channels[0].isOn=True"],
    };

    private static readonly Command[] Commands =
    [
        new(DeviceType.Light, d => [B("light.isOn", true), B("light.isOn", false)]),
        new(DeviceType.Light, d => Light(d).Brightness is null ? [] : [N("light.brightness", 50)]),
        new(DeviceType.Light, d => Light(d).ColorTemperature is null ? [] : [N("light.colorTemperature", 3000)]),
        new(DeviceType.Light, d => Light(d).Color is null ? [] : [DeviceCommandValue.Color("light.color", new ColorValue(255, 0, 0))]),
        new(DeviceType.Switch, d => Channels(d).SelectMany(c => new[]
            { B($"switch.channels[{c}].isOn", true), B($"switch.channels[{c}].isOn", false) })),
        new(DeviceType.Outlet, d => Channels(d).SelectMany(c => new[]
            { B($"outlet.channels[{c}].isOn", true), B($"outlet.channels[{c}].isOn", false) })),
        new(DeviceType.Cover, d => Cover(d).Position.IsControllable ? [N("cover.position", 40)] : []),
        new(DeviceType.Cover, d => (Cover(d).StateControl?.AllowedValues ?? []).Select(token => T("cover.state", token))),
        new(DeviceType.Cover, d => Cover(d).TiltPercent is null ? [] : [N("cover.tiltPercent", 30)]),
        new(DeviceType.Fan, d => [B("fan.isOn", true), T("fan.fanMode", "low")]),
        new(DeviceType.Fan, d => ((DiscoveredFanDevice)d).SpeedPercent is null ? [] : [N("fan.percent", 40)]),
        new(DeviceType.AirPurifier, d => [B("airpurifier.isOn", true), B("airpurifier.isOn", false)]),
        new(DeviceType.AirPurifier, d => ((DiscoveredAirPurifierDevice)d).Command?.AllowedValues.Select(token => T("airpurifier.command", token)) ?? []),
        new(DeviceType.Lock, d => [T("lock.lockState", "locked"), T("lock.lockState", "unlocked")]),
        new(DeviceType.Valve, d => [B("valve.isOpen", true), B("valve.isOpen", false)]),
        new(DeviceType.Valve, d => ((DiscoveredValveDevice)d).Position is null ? [] : [N("valve.position", 50)]),
        new(DeviceType.Climate, d => Climate(d).TargetTemperature is null ? [] : [N("climate.targetTemperature", 21)]),
        new(DeviceType.Climate, d => Climate(d).HeatingSetpoint is null ? [] : [N("climate.heatingSetpoint", 20)]),
        new(DeviceType.Climate, d => Climate(d).CoolingSetpoint is null ? [] : [N("climate.coolingSetpoint", 25)]),
        new(DeviceType.Climate, d => Climate(d).ChildLock is null ? [] : [T("climate.childLock", "locked")]),
        new(DeviceType.Climate, d => [T("climate.mode", "system_off")]),
        new(DeviceType.Vacuum, d => [T("vacuum.command", "start"), T("vacuum.command", "pause"), T("vacuum.command", "return_to_base")]),
        new(DeviceType.Appliance, d => (((DiscoveredApplianceDevice)d).Channels ?? []).SelectMany(c => (c.Members ?? [])
            .Where(m => m.IsControllable)
            .SelectMany(m => m.Member switch
            {
                "isOn" => new[] { B($"appliance.channels[{c.Index}].isOn", true), B($"appliance.channels[{c.Index}].isOn", false) },
                "targetTemperature" => new[] { N($"appliance.channels[{c.Index}].targetTemperature", ((m.MinValue ?? 0) + (m.MaxValue ?? 0)) / 2) },
                "temperatureLevel" => m.AllowedValues!.Select(t => O($"appliance.channels[{c.Index}].temperatureLevel", t)).ToArray(),
                _ => [],
            }))),
        new(DeviceType.Appliance, d => ((DiscoveredApplianceDevice)d).Command?.AllowedValues.Select(token => T("appliance.command", token)) ?? []),
        new(DeviceType.Appliance, d => ((DiscoveredApplianceDevice)d).Mode is { IsControllable: true } mode
            ? mode.AllowedValues.Select(token => O("appliance.mode", token))
            : []),
        new(DeviceType.Appliance, d => ((DiscoveredApplianceDevice)d).IsOn is null ? [] : [B("appliance.isOn", true), B("appliance.isOn", false)]),
        new(DeviceType.WaterHeater, d => [B("waterheater.isOn", true), B("waterheater.isOn", false)]),
        new(DeviceType.WaterHeater, d => ((DiscoveredWaterHeaterDevice)d).TargetTemperature is null ? [] : [N("waterheater.targetTemperature", 50)]),
        new(DeviceType.WaterHeater, d => ((DiscoveredWaterHeaterDevice)d).Mode is { IsControllable: true } mode
            ? mode.AllowedValues.Select(token => O("waterheater.mode", token))
            : []),
        new(DeviceType.Camera, d => Camera(d).LivestreamPrivacy is null ? [] : [B("camera.livestreamPrivacy", true)]),
        new(DeviceType.Camera, d => Camera(d).NightVision is null ? [] : [T("camera.nightVision", "on")]),
        new(DeviceType.Camera, d => Camera(d).Pan is null ? [] : [N("camera.pan", 10)]),
        new(DeviceType.MediaPlayer, d => MediaPlayer(d).IsMuted is null ? [] : [B("mediaplayer.isMuted", true), B("mediaplayer.isMuted", false)]),
        new(DeviceType.MediaPlayer, d => MediaPlayer(d).Volume is null ? [] : [N("mediaplayer.volume", 30)]),
        new(DeviceType.Chime, d => [T("chime.command", "play")]),
        new(DeviceType.Chime, d => Chime(d).Sound is null ? [] : [O("chime.sound", "Ring Ring")]),
        new(DeviceType.Chime, d => Chime(d).Enabled is null ? [] : [B("chime.enabled", false)]),
    ];

    public static TheoryData<string, string> Captures()
    {
        var captures = new TheoryData<string, string>();
        foreach (var capture in ChipCapture.All()) captures.Add(capture.App, capture.Role);
        return captures;
    }

    [Fact]
    public void Every_recorded_device_has_an_expected_mapping_and_every_expectation_a_recording()
    {
        ChipCapture.All().Select(capture => capture.ToString()).Should().BeEquivalentTo(Expected.Keys);
    }

    [Theory]
    [MemberData(nameof(Captures))]
    public async Task A_recorded_SDK_device_becomes_the_Reeve_devices_its_device_types_call_for(string app, string role)
    {
        var capture = new ChipCapture(app, role);
        var harness = await DiscoveredAsync(capture);

        harness.Sink.Discovered
            .Select(device => (Endpoint(device), TypeOf(device)))
            .Should().BeEquivalentTo(Expected[capture.ToString()]);
    }

    [Theory]
    [MemberData(nameof(Captures))]
    public async Task Every_command_a_recorded_device_declares_reaches_it_only_as_a_command_or_attribute_it_lists(
        string app, string role)
    {
        var capture = new ChipCapture(app, role);
        var harness = await DiscoveredAsync(capture);
        var reads = capture.AllReads();
        var refused = new List<string>();

        foreach (var device in harness.Sink.Discovered)
        {
            foreach (var value in Commands.Where(c => c.Type == TypeOf(device)).SelectMany(c => c.Values(device)))
            {
                harness.Adapter.InvokeRequests.Clear();
                harness.Adapter.WriteRequests.Clear();
                var because = $"{device.SourceId} {value.Key}";
                try
                {
                    await harness.Plugin.SendDeviceCommandAsync(
                        device.SourceId, new DeviceCommand(TypeOf(device), [value]), CancellationToken.None);
                }
                catch (MatterCommandNotTranslatableException refusal) when (RecordedLatched(reads, Endpoint(device)))
                {
                    refusal.Message.Should().Contain("latched", because);
                    harness.Adapter.InvokeRequests.Should().BeEmpty(because);
                    harness.Adapter.WriteRequests.Should().BeEmpty(because);
                }
                catch (MatterCommandNotTranslatableException refusal)
                {
                    refused.Add($"{Endpoint(device)} {value.Key}={value.BoolValue}{value.TokenValue}{value.NumberValue}");
                    harness.Adapter.InvokeRequests.Should().BeEmpty(because);
                    harness.Adapter.WriteRequests.Should().BeEmpty(because);
                    var named = RefusedTargets.Matches(refusal.Message);
                    named.Should().NotBeEmpty($"{because} may only be refused for a target the device does not list: {refusal.Message}");
                    foreach (Match target in named)
                    {
                        var endpoint = target.Groups["endpoint"].Success
                            ? ushort.Parse(target.Groups["endpoint"].Value)
                            : Endpoint(device);
                        var isCommand = target.Groups["kind"].Value == "command";
                        Listed(reads, endpoint, Hex(target.Groups["cluster"].Value), isCommand ? AcceptedCommandList : AttributeList)
                            .Should().NotContain(Hex(target.Groups["id"].Value), $"{because} was refused for a target the device lists");
                    }
                }

                foreach (var invoke in harness.Adapter.InvokeRequests)
                {
                    Listed(reads, invoke.EndpointId, invoke.ClusterId, AcceptedCommandList)
                        .Should().Contain(invoke.CommandId,
                            $"{because} invokes 0x{invoke.CommandId:X2} on cluster 0x{invoke.ClusterId:X4}");
                }

                foreach (var write in harness.Adapter.WriteRequests)
                {
                    Listed(reads, write.EndpointId, write.ClusterId, AttributeList)
                        .Should().Contain(write.AttributeId,
                            $"{because} writes 0x{write.AttributeId:X4} of cluster 0x{write.ClusterId:X4}");
                }
            }
        }

        refused.Should().BeEquivalentTo(RefusedDeclaredCommands.GetValueOrDefault(capture.ToString(), []),
            "a declared command is refused only where the device leaves its target out of its own lists");
    }

    [Fact]
    public async Task The_recorded_air_purifier_holds_the_readings_of_its_sensor_endpoints_and_leaves_the_thermostat_its_own()
    {
        var harness = await DiscoveredAsync(new ChipCapture("chip-air-purifier-app", "air-purifier"));

        var purifier = harness.Sink.Discovered.OfType<DiscoveredAirPurifierDevice>().Should().ContainSingle().Subject;
        purifier.Temperature.Should().NotBeNull();
        purifier.Humidity.Should().NotBeNull();
        purifier.Pm25.Should().NotBeNull();
        purifier.AirQuality.Should().NotBeNull();
        purifier.Replacements!.Select(r => r.OldSourceId).Should().Contain($"{NodeId}:3").And.Contain($"{NodeId}:4");
        harness.Sink.Discovered.OfType<DiscoveredClimateDevice>().Should().ContainSingle()
            .Which.CurrentHumidity.Should().BeNull();
    }

    [Fact]
    public async Task The_recorded_air_purifier_resets_each_filter_on_its_own_cluster()
    {
        var harness = await DiscoveredAsync(new ChipCapture("chip-air-purifier-app", "air-purifier"));
        var purifier = harness.Sink.Discovered.OfType<DiscoveredAirPurifierDevice>().Should().ContainSingle().Subject;
        purifier.Command!.AllowedValues.Should().Equal("reset_hepa_filter", "reset_carbon_filter");

        await harness.Plugin.SendDeviceCommandAsync(
            purifier.SourceId, new DeviceCommand(DeviceType.AirPurifier, [T("airpurifier.command", "reset_carbon_filter")]),
            CancellationToken.None);

        var reset = harness.Adapter.InvokeRequests.Should().ContainSingle().Which;
        (reset.EndpointId, reset.ClusterId, reset.CommandId)
            .Should().Be(((ushort)1, MatterClusterMapper.ClusterActivatedCarbonFilterMonitoring, 0x00u));
    }

    [Fact]
    public async Task The_recorded_rain_sensor_reports_rain_and_nothing_else_from_its_boolean_state()
    {
        var harness = await DiscoveredAsync(new ChipCapture("all-devices-app", "rain-sensor"));

        var sensor = harness.Sink.Discovered.Should().ContainSingle().Which.Should().BeOfType<DiscoveredSensorDevice>().Subject;
        sensor.RainDetected.Should().NotBeNull();
        (sensor.FreezeDetected, sensor.LeakDetected, sensor.ContactOpen).Should().Be((null, null, null));
    }

    [Fact]
    public async Task The_recorded_water_freeze_detector_reports_freezing_and_nothing_else_from_its_boolean_state()
    {
        var harness = await DiscoveredAsync(new ChipCapture("all-devices-app", "water-freeze-detector"));

        var sensor = harness.Sink.Discovered.Should().ContainSingle().Which.Should().BeOfType<DiscoveredSensorDevice>().Subject;
        sensor.FreezeDetected.Should().NotBeNull();
        (sensor.RainDetected, sensor.LeakDetected, sensor.ContactOpen).Should().Be((null, null, null));
    }

    [Fact]
    public async Task The_recorded_chime_plays_with_PlayChimeSound()
    {
        var harness = await DiscoveredAsync(new ChipCapture("all-devices-app", "chime"));
        var chime = harness.Sink.Discovered.Should().ContainSingle().Which.Should().BeOfType<DiscoveredChimeDevice>().Subject;
        chime.Sound!.AllowedValues.Should().Equal("Ding Dong", "Ring Ring");

        await harness.Plugin.SendDeviceCommandAsync(
            chime.SourceId, new DeviceCommand(DeviceType.Chime, [T("chime.command", "play")]), CancellationToken.None);

        var play = harness.Adapter.InvokeRequests.Should().ContainSingle().Which;
        (play.ClusterId, play.CommandId).Should().Be((MatterClusterMapper.ClusterChime, 0x00u));
    }

    [Fact]
    public async Task An_off_only_cook_surface_is_turned_off_and_never_sent_On()
    {
        var harness = await DiscoveredAsync(new ChipCapture("all-devices-app", "oven"));
        var surface = $"{NodeId}:82";

        var turningOn = () => harness.Plugin.SendDeviceCommandAsync(
            surface, new DeviceCommand(DeviceType.Switch, [B("switch.channels[0].isOn", true)]), CancellationToken.None);

        await turningOn.Should().ThrowAsync<MatterCommandNotTranslatableException>().WithMessage("*0x01*0x0006*");
        harness.Adapter.InvokeRequests.Should().BeEmpty();

        await harness.Plugin.SendDeviceCommandAsync(
            surface, new DeviceCommand(DeviceType.Switch, [B("switch.channels[0].isOn", false)]), CancellationToken.None);
        var off = harness.Adapter.InvokeRequests.Should().ContainSingle().Which;
        (off.ClusterId, off.CommandId).Should().Be((MatterClusterMapper.ClusterOnOff, 0x00u));
    }

    [Fact]
    public async Task A_setpoint_the_thermostat_does_not_list_is_refused_before_the_wire()
    {
        var harness = await DiscoveredAsync(new ChipCapture("matter-water-heater-app", "water-heater"));

        var setting = () => harness.Plugin.SendDeviceCommandAsync(
            $"{NodeId}:1", new DeviceCommand(DeviceType.WaterHeater, [N("waterheater.targetTemperature", 50)]), CancellationToken.None);

        await setting.Should().ThrowAsync<MatterCommandNotTranslatableException>().WithMessage("*0x0012*0x0201*");
        harness.Adapter.WriteRequests.Should().BeEmpty();
        harness.Adapter.InvokeRequests.Should().BeEmpty();
    }

    private static async Task<MatterStateHarness> DiscoveredAsync(ChipCapture capture)
    {
        var harness = MatterStateHarness.Create();
        var node = capture.LoadInto(harness, NodeId);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, capture.Role, CancellationToken.None);
        return harness;
    }

    private static bool RecordedLatched(JsonObject reads, ushort endpoint) =>
        reads[$"{endpoint}/{MatterClusterMapper.ClusterClosureControl}"]?[MatterClusterMapper.ClosureControlAttrOverallCurrentState]
            ?[MatterClusterMapper.ClosureStateFieldLatch]?.GetValue<bool>() == true
        || reads[$"{endpoint}/{MatterClusterMapper.ClusterClosureDimension}"]?[MatterClusterMapper.ClosureDimensionAttrCurrentState]
            ?[MatterClusterMapper.ClosureStateFieldLatch]?.GetValue<bool>() == true;

    private static IEnumerable<uint> Listed(JsonObject reads, ushort endpoint, uint cluster, string list) =>
        reads[$"{endpoint}/{cluster}"]?[list]?.AsArray().Select(id => id!.GetValue<uint>()) ?? [];

    private static ushort Endpoint(TypedDiscoveredDevice device) => ushort.Parse(device.SourceId.Split(':')[1]);

    private static DeviceType TypeOf(TypedDiscoveredDevice device) => device switch
    {
        DiscoveredLightDevice => DeviceType.Light,
        DiscoveredSwitchDevice => DeviceType.Switch,
        DiscoveredOutletDevice => DeviceType.Outlet,
        DiscoveredSensorDevice => DeviceType.Sensor,
        DiscoveredClimateDevice => DeviceType.Climate,
        DiscoveredCoverDevice => DeviceType.Cover,
        DiscoveredLockDevice => DeviceType.Lock,
        DiscoveredFanDevice => DeviceType.Fan,
        DiscoveredAirPurifierDevice => DeviceType.AirPurifier,
        DiscoveredValveDevice => DeviceType.Valve,
        DiscoveredSmokeCoDetectorDevice => DeviceType.SmokeCoDetector,
        DiscoveredVacuumDevice => DeviceType.Vacuum,
        DiscoveredApplianceDevice => DeviceType.Appliance,
        DiscoveredWaterHeaterDevice => DeviceType.WaterHeater,
        DiscoveredCameraDevice => DeviceType.Camera,
        DiscoveredChimeDevice => DeviceType.Chime,
        DiscoveredSceneControllerDevice => DeviceType.SceneController,
        DiscoveredMediaPlayerDevice => DeviceType.MediaPlayer,
        DiscoveredEvChargerDevice => DeviceType.EvCharger,
        DiscoveredUnknownDevice => DeviceType.Unknown,
        _ => throw new InvalidOperationException($"{device.GetType().Name} has no device type in this test"),
    };

    private static DeviceCommandValue B(string key, bool value) => new(key, CapabilityKind.Toggle, BoolValue: value);

    private static DeviceCommandValue N(string key, double value) => new(key, CapabilityKind.Number, NumberValue: value);

    private static DeviceCommandValue T(string key, string value) => new(key, CapabilityKind.Enum, TokenValue: value);

    private static DiscoveredCoverDevice Cover(TypedDiscoveredDevice device) => (DiscoveredCoverDevice)device;

    private static DiscoveredLightDevice Light(TypedDiscoveredDevice device) => (DiscoveredLightDevice)device;

    private static DiscoveredClimateDevice Climate(TypedDiscoveredDevice device) => (DiscoveredClimateDevice)device;

    private static DiscoveredCameraDevice Camera(TypedDiscoveredDevice device) => (DiscoveredCameraDevice)device;

    private static DiscoveredChimeDevice Chime(TypedDiscoveredDevice device) => (DiscoveredChimeDevice)device;

    private static DiscoveredMediaPlayerDevice MediaPlayer(TypedDiscoveredDevice device) => (DiscoveredMediaPlayerDevice)device;

    private static IEnumerable<int> Channels(TypedDiscoveredDevice device)
    {
        var channels = device is DiscoveredOutletDevice outlet ? outlet.Channels : ((DiscoveredSwitchDevice)device).Channels;
        return channels.Count == 1 ? [0] : channels.Select(channel => channel.Index);
    }

    private static uint Hex(string digits) => uint.Parse(digits, System.Globalization.NumberStyles.HexNumber);

    private static DeviceCommandValue O(string key, string value) => new(key, CapabilityKind.OpenEnum, TokenValue: value);

    private sealed record Command(DeviceType Type, Func<TypedDiscoveredDevice, IEnumerable<DeviceCommandValue>> Values);
}
