using System.Text.Json.Nodes;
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

    private static readonly IReadOnlyDictionary<string, (ushort Endpoint, DeviceType Type)[]> Expected =
        new Dictionary<string, (ushort, DeviceType)[]>
    {
        ["all-devices-app/air-purifier"] = [(1, DeviceType.Fan)],
        ["all-devices-app/air-quality-sensor"] = [(2, DeviceType.Sensor)],
        ["all-devices-app/air-quality-sensor-full"] = [(3, DeviceType.Sensor)],
        ["all-devices-app/ambient-context-sensor"] = [],
        ["all-devices-app/chime"] = [(5, DeviceType.Unknown)],
        ["all-devices-app/closure"] = [(67, DeviceType.Light)],
        ["all-devices-app/closure-no-lt"] = [(71, DeviceType.Light)],
        ["all-devices-app/closure-no-ps-no-sp"] = [(75, DeviceType.Light)],
        ["all-devices-app/color-temperature-light"] = [(9, DeviceType.Light)],
        ["all-devices-app/contact-sensor"] = [(10, DeviceType.Sensor)],
        ["all-devices-app/cooktop"] = [(76, DeviceType.Switch)],
        ["all-devices-app/device-energy-management"] = [],
        ["all-devices-app/dimmable-light"] = [(13, DeviceType.Light)],
        ["all-devices-app/dimmable-plug-in-unit"] = [(14, DeviceType.Switch)],
        ["all-devices-app/dishwasher"] = [],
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
        ["all-devices-app/laundry-dryer"] = [],
        ["all-devices-app/laundry-washer"] = [],
        ["all-devices-app/light-sensor"] = [(29, DeviceType.Sensor)],
        ["all-devices-app/microwave-oven"] = [],
        ["all-devices-app/mode-select"] = [],
        ["all-devices-app/mounted-dimmable-load-control"] = [(32, DeviceType.Switch)],
        ["all-devices-app/mounted-on-off-control"] = [(33, DeviceType.Switch)],
        ["all-devices-app/network-infrastructure-manager"] = [],
        ["all-devices-app/occupancy-sensor"] = [(35, DeviceType.Sensor)],
        ["all-devices-app/on-off-light"] = [(36, DeviceType.Light)],
        ["all-devices-app/on-off-light-switch"] = [],
        ["all-devices-app/on-off-plug-in-unit"] = [(38, DeviceType.Switch)],
        ["all-devices-app/oven"] = [(82, DeviceType.Switch)],
        ["all-devices-app/oven-2"] = [(85, DeviceType.Switch)],
        ["all-devices-app/power-source"] = [],
        ["all-devices-app/pressure-sensor"] = [(42, DeviceType.Sensor)],
        ["all-devices-app/proximity-ranger"] = [],
        ["all-devices-app/rain-sensor"] = [(44, DeviceType.Unknown)],
        ["all-devices-app/refrigerator"] = [],
        ["all-devices-app/refrigerator-2"] = [],
        ["all-devices-app/robotic-vacuum-cleaner"] = [(47, DeviceType.Vacuum)],
        ["all-devices-app/room-air-conditioner"] = [(48, DeviceType.Climate)],
        ["all-devices-app/room-air-conditioner-with-sensors"] = [(49, DeviceType.Climate), (89, DeviceType.Sensor), (90, DeviceType.Sensor)],
        ["all-devices-app/smoke-co-alarm"] = [(50, DeviceType.SmokeCoDetector)],
        ["all-devices-app/soil-sensor"] = [(51, DeviceType.Sensor)],
        ["all-devices-app/speaker"] = [(52, DeviceType.MediaPlayer)],
        ["all-devices-app/temperature-sensor"] = [(53, DeviceType.Sensor)],
        ["all-devices-app/thermostat"] = [(54, DeviceType.Climate)],
        ["all-devices-app/thread-border-router"] = [],
        ["all-devices-app/water-freeze-detector"] = [(56, DeviceType.Unknown)],
        ["all-devices-app/water-heater"] = [(57, DeviceType.Climate)],
        ["all-devices-app/water-leak-detector"] = [(58, DeviceType.Sensor)],
        ["all-devices-app/water-valve"] = [(59, DeviceType.Valve)],
        ["all-devices-app/window-covering"] = [(60, DeviceType.Cover)],
        ["all-devices-app/bridged-on-off-light"] = [(63, DeviceType.Light)],
        ["chip-air-purifier-app/air-purifier"] = [(1, DeviceType.Fan), (2, DeviceType.Sensor), (5, DeviceType.Climate)],
        ["chip-camera-app/camera"] = [(1, DeviceType.Camera)],
        ["chip-electrical-protection-app/electrical-protection"] = [(2, DeviceType.Switch)],
        ["chip-energy-gateway-app/energy-gateway"] = [],
        ["chip-evse-app/evse"] = [(1, DeviceType.Sensor)],
        ["chip-lock-app/door-lock"] = [(1, DeviceType.Lock)],
        ["chip-microwave-oven-app/microwave-oven"] = [],
        ["chip-rvc-app/robotic-vacuum-cleaner"] = [(1, DeviceType.Vacuum)],
        ["chip-tv-app/tv"] = [(1, DeviceType.Switch), (2, DeviceType.MediaPlayer)],
        ["closure-app/closure"] = [],
        ["fabric-bridge-app/fabric-bridge"] = [],
        ["lit-icd-app/contact-sensor"] = [(1, DeviceType.Sensor)],
        ["matter-water-heater-app/water-heater"] = [(1, DeviceType.Climate)],
        ["thermostat-app/thermostat"] = [(1, DeviceType.Climate)],
    };

    private static readonly Command[] Commands =
    [
        new(DeviceType.Light, d => true, B("light.isOn", true)),
        new(DeviceType.Light, d => true, B("light.isOn", false)),
        new(DeviceType.Light, d => ((DiscoveredLightDevice)d).Brightness is not null, N("light.brightness", 50)),
        new(DeviceType.Light, d => ((DiscoveredLightDevice)d).ColorTemperature is not null, N("light.colorTemperature", 3000)),
        new(DeviceType.Switch, d => true, B("switch.channels[0].isOn", true)),
        new(DeviceType.Switch, d => true, B("switch.channels[0].isOn", false)),
        new(DeviceType.Cover, d => true, N("cover.position", 40)),
        new(DeviceType.Cover, d => true, T("cover.state", "open")),
        new(DeviceType.Cover, d => true, T("cover.state", "close")),
        new(DeviceType.Cover, d => true, T("cover.state", "stop")),
        new(DeviceType.Cover, d => ((DiscoveredCoverDevice)d).TiltPercent is not null, N("cover.tiltPercent", 30)),
        new(DeviceType.Fan, d => true, B("fan.isOn", true)),
        new(DeviceType.Fan, d => true, T("fan.fanMode", "low")),
        new(DeviceType.Fan, d => ((DiscoveredFanDevice)d).SpeedPercent is not null, N("fan.percent", 40)),
        new(DeviceType.Lock, d => true, T("lock.lockState", "locked")),
        new(DeviceType.Lock, d => true, T("lock.lockState", "unlocked")),
        new(DeviceType.Valve, d => true, B("valve.isOpen", true)),
        new(DeviceType.Valve, d => true, B("valve.isOpen", false)),
        new(DeviceType.Valve, d => ((DiscoveredValveDevice)d).Position is not null, N("valve.position", 50)),
        new(DeviceType.Climate, d => ((DiscoveredClimateDevice)d).TargetTemperature is not null, N("climate.targetTemperature", 21)),
        new(DeviceType.Climate, d => ((DiscoveredClimateDevice)d).HeatingSetpoint is not null, N("climate.heatingSetpoint", 20)),
        new(DeviceType.Climate, d => ((DiscoveredClimateDevice)d).CoolingSetpoint is not null, N("climate.coolingSetpoint", 25)),
        new(DeviceType.Climate, d => ((DiscoveredClimateDevice)d).ChildLock is not null, T("climate.childLock", "locked")),
        new(DeviceType.Climate, d => true, T("climate.mode", "system_off")),
        new(DeviceType.Vacuum, d => true, T("vacuum.command", "start")),
        new(DeviceType.Vacuum, d => true, T("vacuum.command", "pause")),
        new(DeviceType.Vacuum, d => true, T("vacuum.command", "return_to_base")),
        new(DeviceType.Camera, d => ((DiscoveredCameraDevice)d).LivestreamPrivacy is not null, B("camera.livestreamPrivacy", true)),
        new(DeviceType.Camera, d => ((DiscoveredCameraDevice)d).NightVision is not null, T("camera.nightVision", "on")),
        new(DeviceType.Camera, d => ((DiscoveredCameraDevice)d).Pan is not null, N("camera.pan", 10)),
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

        foreach (var device in harness.Sink.Discovered)
        {
            foreach (var command in Commands.Where(c => c.Type == TypeOf(device) && c.Declared(device)))
            {
                harness.Adapter.InvokeRequests.Clear();
                harness.Adapter.WriteRequests.Clear();
                try
                {
                    await harness.Plugin.SendDeviceCommandAsync(
                        device.SourceId, new DeviceCommand(command.Type, [command.Value]), CancellationToken.None);
                }
                catch (MatterCommandNotTranslatableException)
                {
                    harness.Adapter.InvokeRequests.Should().BeEmpty();
                    harness.Adapter.WriteRequests.Should().BeEmpty();
                }

                foreach (var invoke in harness.Adapter.InvokeRequests)
                {
                    Listed(reads, invoke.EndpointId, invoke.ClusterId, AcceptedCommandList)
                        .Should().Contain(invoke.CommandId,
                            $"{device.SourceId} {command.Value.Key} invokes 0x{invoke.CommandId:X2} on cluster 0x{invoke.ClusterId:X4}");
                }

                foreach (var write in harness.Adapter.WriteRequests)
                {
                    Listed(reads, write.EndpointId, write.ClusterId, AttributeList)
                        .Should().Contain(write.AttributeId,
                            $"{device.SourceId} {command.Value.Key} writes 0x{write.AttributeId:X4} of cluster 0x{write.ClusterId:X4}");
                }
            }
        }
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
            $"{NodeId}:1", new DeviceCommand(DeviceType.Climate, [N("climate.heatingSetpoint", 50)]), CancellationToken.None);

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

    private static IEnumerable<uint> Listed(JsonObject reads, ushort endpoint, uint cluster, string list) =>
        reads[$"{endpoint}/{cluster}"]?[list]?.AsArray().Select(id => id!.GetValue<uint>()) ?? [];

    private static ushort Endpoint(TypedDiscoveredDevice device) => ushort.Parse(device.SourceId.Split(':')[1]);

    private static DeviceType TypeOf(TypedDiscoveredDevice device) => device switch
    {
        DiscoveredLightDevice => DeviceType.Light,
        DiscoveredSwitchDevice => DeviceType.Switch,
        DiscoveredSensorDevice => DeviceType.Sensor,
        DiscoveredClimateDevice => DeviceType.Climate,
        DiscoveredCoverDevice => DeviceType.Cover,
        DiscoveredLockDevice => DeviceType.Lock,
        DiscoveredFanDevice => DeviceType.Fan,
        DiscoveredValveDevice => DeviceType.Valve,
        DiscoveredSmokeCoDetectorDevice => DeviceType.SmokeCoDetector,
        DiscoveredVacuumDevice => DeviceType.Vacuum,
        DiscoveredCameraDevice => DeviceType.Camera,
        DiscoveredSceneControllerDevice => DeviceType.SceneController,
        DiscoveredMediaPlayerDevice => DeviceType.MediaPlayer,
        DiscoveredUnknownDevice => DeviceType.Unknown,
        _ => throw new InvalidOperationException($"{device.GetType().Name} has no device type in this test"),
    };

    private static DeviceCommandValue B(string key, bool value) => new(key, CapabilityKind.Toggle, BoolValue: value);

    private static DeviceCommandValue N(string key, double value) => new(key, CapabilityKind.Number, NumberValue: value);

    private static DeviceCommandValue T(string key, string value) => new(key, CapabilityKind.Enum, TokenValue: value);

    private sealed record Command(DeviceType Type, Func<TypedDiscoveredDevice, bool> Declared, DeviceCommandValue Value);
}
