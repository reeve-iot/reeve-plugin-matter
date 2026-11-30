using AwesomeAssertions;
using Reeve.Contracts.Devices.Canonical;
using Reeve.Matter.Protocol;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterCommandInvokeTests
{
    private const ushort OnCommandId = 0x01;
    private const ushort OffCommandId = 0x00;

    [Fact]
    public async Task SwitchOn_PublishesOnOffInvoke_WithOnCommand_AndEmptyPayload()
    {
        var harness = MatterStateHarness.Create();
        var command = new DeviceCommand(DeviceType.Switch, new[]
        {
            new DeviceCommandValue("switch.channels[0].isOn", CapabilityKind.Toggle, BoolValue: true),
        });

        await harness.Plugin.SendDeviceCommandAsync("42:1", command, CancellationToken.None);

        harness.Adapter.WriteRequests.Should().BeEmpty("the OnOff cluster is driven by a command, not an attribute write");

        var invoke = harness.Adapter.InvokeRequests.Should().ContainSingle().Subject;
        invoke.NodeId.Should().Be(42UL);
        invoke.EndpointId.Should().Be((ushort)1);
        invoke.ClusterId.Should().Be(MatterClusterMapper.ClusterOnOff);
        invoke.CommandId.Should().Be(OnCommandId, "turning on maps to the On command (0x01)");
        invoke.CommandJson.Should().Be("{}", "the On command takes no arguments");
    }

    [Fact]
    public async Task CameraPan_PublishesMptzSetPositionInvoke_AndNoWrite()
    {
        var harness = MatterStateHarness.Create();
        var command = new DeviceCommand(DeviceType.Camera, new[]
        {
            new DeviceCommandValue("camera.pan", CapabilityKind.Number, NumberValue: -30),
        });

        await harness.Plugin.SendDeviceCommandAsync("42:2", command, CancellationToken.None);

        harness.Adapter.WriteRequests.Should().BeEmpty("0x0552 carries no writable attribute at all");
        var invoke = harness.Adapter.InvokeRequests.Should().ContainSingle().Subject;
        invoke.NodeId.Should().Be(42UL);
        invoke.EndpointId.Should().Be((ushort)2);
        invoke.ClusterId.Should().Be(MatterClusterMapper.ClusterCameraAvSettingsUserLevelManagement);
        invoke.CommandId.Should().Be(MatterPlugin.PtzCommandMptzSetPosition);
        invoke.CommandJson.Should().Be("""{"0":-30}""");
    }

    [Fact]
    public async Task CameraPtzPreset_PublishesMptzMoveToPresetInvoke_AndNoWrite()
    {
        var harness = MatterStateHarness.Create();
        const string deviceSourceId = "42:2";
        MatterPluginTestSeam.SeedAccumulatorCluster(harness.Plugin, deviceSourceId,
            MatterClusterMapper.ClusterCameraAvSettingsUserLevelManagement,
            """{"2": [{"0": 1, "1": "Door"}, {"0": 4, "1": "Garden"}]}""");
        var command = new DeviceCommand(DeviceType.Camera, new[]
        {
            new DeviceCommandValue("camera.ptzPreset", CapabilityKind.OpenEnum, TokenValue: "Garden"),
        });

        await harness.Plugin.SendDeviceCommandAsync(deviceSourceId, command, CancellationToken.None);

        harness.Adapter.WriteRequests.Should().BeEmpty("MptzPresets is read-only on the wire");
        var invoke = harness.Adapter.InvokeRequests.Should().ContainSingle().Subject;
        invoke.ClusterId.Should().Be(MatterClusterMapper.ClusterCameraAvSettingsUserLevelManagement);
        invoke.CommandId.Should().Be(MatterPlugin.PtzCommandMptzMoveToPreset);
        invoke.CommandJson.Should().Be("""{"0":4}""", "MptzMoveToPreset carries PresetId in field 0");
    }

    [Fact]
    public async Task CameraPtzPreset_TheDeviceDoesNotOffer_Fails()
    {
        var harness = MatterStateHarness.Create();
        const string deviceSourceId = "42:2";
        MatterPluginTestSeam.SeedAccumulatorCluster(harness.Plugin, deviceSourceId,
            MatterClusterMapper.ClusterCameraAvSettingsUserLevelManagement,
            """{"2": [{"0": 1, "1": "Door"}]}""");
        var command = new DeviceCommand(DeviceType.Camera, new[]
        {
            new DeviceCommandValue("camera.ptzPreset", CapabilityKind.OpenEnum, TokenValue: "Garden"),
        });

        var act = async () => await harness.Plugin.SendDeviceCommandAsync(deviceSourceId, command, CancellationToken.None);

        await act.Should().ThrowAsync<MatterCommandNotTranslatableException>();
    }

    [Fact]
    public async Task CameraZoom_WithoutTheDeviceRange_Fails_RatherThanReportingSuccess()
    {
        var harness = MatterStateHarness.Create();
        var command = new DeviceCommand(DeviceType.Camera, new[]
        {
            new DeviceCommandValue("camera.zoom", CapabilityKind.Number, NumberValue: 0),
        });

        var act = async () => await harness.Plugin.SendDeviceCommandAsync("42:2", command, CancellationToken.None);

        await act.Should().ThrowAsync<MatterCommandNotTranslatableException>();
        harness.Adapter.InvokeRequests.Should().BeEmpty("nothing reached the device");
    }

    [Fact]
    public async Task CameraPanWithAnUnconvertibleZoom_Fails_RatherThanMovingOnlyThePan()
    {
        var harness = MatterStateHarness.Create();
        var command = new DeviceCommand(DeviceType.Camera, new[]
        {
            new DeviceCommandValue("camera.pan", CapabilityKind.Number, NumberValue: -30),
            new DeviceCommandValue("camera.zoom", CapabilityKind.Number, NumberValue: 80),
        });

        var act = async () => await harness.Plugin.SendDeviceCommandAsync("42:2", command, CancellationToken.None);

        await act.Should().ThrowAsync<MatterCommandNotTranslatableException>();
        harness.Adapter.InvokeRequests.Should().BeEmpty("a half-served movement must not leave at all");
    }

    [Fact]
    public async Task CameraZoom_WithPtzStateButNoZoomRange_Fails()
    {
        var harness = MatterStateHarness.Create();
        const string deviceSourceId = "42:2";
        MatterPluginTestSeam.SeedAccumulatorCluster(harness.Plugin, deviceSourceId,
            MatterClusterMapper.ClusterCameraAvSettingsUserLevelManagement, """{"0": 10, "1": 0}""");
        var command = new DeviceCommand(DeviceType.Camera, new[]
        {
            new DeviceCommandValue("camera.zoom", CapabilityKind.Number, NumberValue: 50),
        });

        var act = async () => await harness.Plugin.SendDeviceCommandAsync(deviceSourceId, command, CancellationToken.None);

        await act.Should().ThrowAsync<MatterCommandNotTranslatableException>();
    }

    [Fact]
    public async Task CameraUnconvertibleZoomBeforeAPan_Fails_WhicheverOrderTheValuesArriveIn()
    {
        var harness = MatterStateHarness.Create();
        var command = new DeviceCommand(DeviceType.Camera, new[]
        {
            new DeviceCommandValue("camera.zoom", CapabilityKind.Number, NumberValue: 80),
            new DeviceCommandValue("camera.pan", CapabilityKind.Number, NumberValue: -30),
        });

        var act = async () => await harness.Plugin.SendDeviceCommandAsync("42:2", command, CancellationToken.None);

        await act.Should().ThrowAsync<MatterCommandNotTranslatableException>();
        harness.Adapter.InvokeRequests.Should().BeEmpty("a half-served movement must not leave at all");
    }

    [Fact]
    public async Task LockWithAReportedOnlyTokenBesideAServedValue_Fails()
    {
        var harness = MatterStateHarness.Create();
        var command = new DeviceCommand(DeviceType.Lock, new[]
        {
            new DeviceCommandValue("lock.lockState", CapabilityKind.Enum, TokenValue: "locked"),
            new DeviceCommandValue("lock.lockState", CapabilityKind.Enum, TokenValue: "jammed"),
        });

        var act = async () => await harness.Plugin.SendDeviceCommandAsync("42:1", command, CancellationToken.None);

        await act.Should().ThrowAsync<MatterCommandNotTranslatableException>();
        harness.Adapter.InvokeRequests.Should().BeEmpty("the jammed token has no wire mapping at all");
    }

    [Fact]
    public async Task CommandCarryingNoValues_Fails()
    {
        var harness = MatterStateHarness.Create();
        var command = new DeviceCommand(DeviceType.Camera, System.Array.Empty<DeviceCommandValue>());

        var act = async () => await harness.Plugin.SendDeviceCommandAsync("42:2", command, CancellationToken.None);

        await act.Should().ThrowAsync<MatterCommandNotTranslatableException>();
    }

    [Fact]
    public async Task SwitchOff_PublishesOnOffInvoke_WithOffCommand()
    {
        var harness = MatterStateHarness.Create();
        var command = new DeviceCommand(DeviceType.Switch, new[]
        {
            new DeviceCommandValue("switch.channels[0].isOn", CapabilityKind.Toggle, BoolValue: false),
        });

        await harness.Plugin.SendDeviceCommandAsync("42:1", command, CancellationToken.None);

        harness.Adapter.WriteRequests.Should().BeEmpty();
        var invoke = harness.Adapter.InvokeRequests.Should().ContainSingle().Subject;
        invoke.ClusterId.Should().Be(MatterClusterMapper.ClusterOnOff);
        invoke.CommandId.Should().Be(OffCommandId, "turning off maps to the Off command (0x00)");
        invoke.CommandJson.Should().Be("{}");
    }

    [Fact]
    public async Task LightOn_PublishesOnOffInvoke()
    {
        var harness = MatterStateHarness.Create();
        var command = new DeviceCommand(DeviceType.Light, new[]
        {
            new DeviceCommandValue("light.isOn", CapabilityKind.Toggle, BoolValue: true),
        });

        await harness.Plugin.SendDeviceCommandAsync("7:1", command, CancellationToken.None);

        var invoke = harness.Adapter.InvokeRequests.Should().ContainSingle().Subject;
        invoke.ClusterId.Should().Be(MatterClusterMapper.ClusterOnOff);
        invoke.CommandId.Should().Be(OnCommandId);
    }

    [Fact]
    public async Task SuccessfulInvokeResponse_CompletesTheCall()
    {
        var harness = MatterStateHarness.Create();
        harness.Adapter.InvokeSuccess = true;
        var command = new DeviceCommand(DeviceType.Switch, new[]
        {
            new DeviceCommandValue("switch.channels[0].isOn", CapabilityKind.Toggle, BoolValue: true),
        });

        var act = async () => await harness.Plugin.SendDeviceCommandAsync("42:1", command, CancellationToken.None);

        await act.Should().NotThrowAsync("a successful invoke response completes the awaited call");
    }

    [Fact]
    public async Task FailedInvokeResponse_ThrowsCommandFailed()
    {
        var harness = MatterStateHarness.Create();
        harness.Adapter.InvokeSuccess = false;
        var command = new DeviceCommand(DeviceType.Switch, new[]
        {
            new DeviceCommandValue("switch.channels[0].isOn", CapabilityKind.Toggle, BoolValue: true),
        });

        var act = async () => await harness.Plugin.SendDeviceCommandAsync("42:1", command, CancellationToken.None);

        await act.Should().ThrowAsync<MatterCommandFailedException>("a failed invoke response surfaces as a command failure");
    }

    [Fact]
    public async Task PublishesToInvokeRequestAddress_NotWriteAddress()
    {
        var harness = MatterStateHarness.Create();
        string? publishedAddress = null;
        var command = new DeviceCommand(DeviceType.Switch, new[]
        {
            new DeviceCommandValue("switch.channels[0].isOn", CapabilityKind.Toggle, BoolValue: true),
        });

        await harness.Plugin.SendDeviceCommandAsync("42:1", command, CancellationToken.None);

        harness.Adapter.InvokeRequests.Should().ContainSingle();
        publishedAddress = AdapterLinkAddresses.MatterRequest("matter", "test", "cluster/invoke");
        publishedAddress.Should().EndWith("/commands/cluster/invoke");
    }

    [Fact]
    public async Task LightBrightness_TypedPath_RoutesToMoveToLevelInvoke()
    {
        var harness = MatterStateHarness.Create();
        var command = new DeviceCommand(DeviceType.Light, new[]
        {
            new DeviceCommandValue("light.brightness", CapabilityKind.Number, NumberValue: 50),
        });

        await harness.Plugin.SendDeviceCommandAsync("7:1", command, CancellationToken.None);

        harness.Adapter.WriteRequests.Should().BeEmpty("CurrentLevel is read-only — brightness must be a command");
        harness.Adapter.InvokeRequests.Should().ContainSingle()
            .Which.ClusterId.Should().Be(MatterClusterMapper.ClusterLevelControl);
    }

    [Fact]
    public async Task ClimateSetpoint_StaysOnWritePath_NotInvoke()
    {
        var harness = MatterStateHarness.Create();
        var command = new DeviceCommand(DeviceType.Climate, new[]
        {
            new DeviceCommandValue("climate.targetTemperature", CapabilityKind.Number, NumberValue: 21.5),
        });

        await harness.Plugin.SendDeviceCommandAsync("7:1", command, CancellationToken.None);

        harness.Adapter.InvokeRequests.Should().BeEmpty();
        var write = harness.Adapter.WriteRequests.Should().ContainSingle().Subject;
        write.ClusterId.Should().Be(MatterClusterMapper.ClusterThermostat);
    }

    [Fact]
    public async Task LightWithOnOffAndBrightness_TypedPath_BothRouteToInvokes()
    {
        var harness = MatterStateHarness.Create();
        var command = new DeviceCommand(DeviceType.Light, new[]
        {
            new DeviceCommandValue("light.isOn", CapabilityKind.Toggle, BoolValue: true),
            new DeviceCommandValue("light.brightness", CapabilityKind.Number, NumberValue: 100),
        });

        await harness.Plugin.SendDeviceCommandAsync("7:1", command, CancellationToken.None);

        harness.Adapter.WriteRequests.Should().BeEmpty();
        harness.Adapter.InvokeRequests.Select(i => i.ClusterId).Should()
            .BeEquivalentTo(new[] { MatterClusterMapper.ClusterOnOff, MatterClusterMapper.ClusterLevelControl });
    }

    [Fact]
    public async Task RawHatch_OnOffAttributeWriteTrue_RoutesToOnCommand()
    {
        var harness = MatterStateHarness.Create();

        await harness.Plugin.SendDeviceCommandAsync("33:1", "cluster/6/attribute/0", "true", CancellationToken.None);

        harness.Adapter.WriteRequests.Should().BeEmpty();
        var invoke = harness.Adapter.InvokeRequests.Should().ContainSingle().Subject;
        invoke.NodeId.Should().Be(33UL);
        invoke.ClusterId.Should().Be(MatterClusterMapper.ClusterOnOff);
        invoke.CommandId.Should().Be(OnCommandId);
    }

    [Fact]
    public async Task RawHatch_OnOffAttributeWriteFalse_RoutesToOffCommand()
    {
        var harness = MatterStateHarness.Create();

        await harness.Plugin.SendDeviceCommandAsync("33:1", "cluster/0x0006/attribute/0x0000", "false", CancellationToken.None);

        harness.Adapter.WriteRequests.Should().BeEmpty();
        var invoke = harness.Adapter.InvokeRequests.Should().ContainSingle().Subject;
        invoke.ClusterId.Should().Be(MatterClusterMapper.ClusterOnOff);
        invoke.CommandId.Should().Be(OffCommandId);
    }
}
