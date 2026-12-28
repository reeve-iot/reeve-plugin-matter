using AwesomeAssertions;
using Reeve.Contracts.Devices.Canonical;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterLightControlRoutingTests
{
    private const uint MoveToLevel = 0x00;
    private const uint MoveToColorTemperature = 0x0A;
    private const uint MoveToColor = 0x07;

    [Fact]
    public async Task Brightness_RoutesToMoveToLevelCommand_NotAttributeWrite()
    {
        var harness = MatterStateHarness.Create();
        var command = new DeviceCommand(DeviceType.Light, new[]
        {
            new DeviceCommandValue("light.brightness", CapabilityKind.Number, NumberValue: 100),
        });

        await harness.Plugin.SendDeviceCommandAsync("9:1", command, CancellationToken.None);

        harness.Adapter.WriteRequests.Should().BeEmpty("CurrentLevel is read-only; brightness must be a command");
        var invoke = harness.Adapter.InvokeRequests.Should().ContainSingle().Subject;
        invoke.ClusterId.Should().Be(MatterClusterMapper.ClusterLevelControl);
        invoke.CommandId.Should().Be(MoveToLevelWithOnOff);
        invoke.CommandJson.Should().Contain("\"0\":254");
        invoke.CommandJson.Should().Contain("\"1\":0").And.Contain("\"2\":0").And.Contain("\"3\":0");
    }

    [Fact]
    public async Task ColorTemperature_RoutesToMoveToColorTemperatureCommand()
    {
        var harness = MatterStateHarness.Create();
        var command = new DeviceCommand(DeviceType.Light, new[]
        {
            new DeviceCommandValue("light.colorTemperature", CapabilityKind.Number, NumberValue: 4000),
        });

        await harness.Plugin.SendDeviceCommandAsync("9:1", command, CancellationToken.None);

        harness.Adapter.WriteRequests.Should().BeEmpty();
        var invoke = harness.Adapter.InvokeRequests.Should().ContainSingle().Subject;
        invoke.ClusterId.Should().Be(MatterClusterMapper.ClusterColorControl);
        invoke.CommandId.Should().Be(MoveToColorTemperature);
        invoke.CommandJson.Should().Contain("\"0\":250");
    }

    [Fact]
    public async Task Color_RoutesToSingleMoveToColorCommand_CoalescingXandY()
    {
        var harness = MatterStateHarness.Create();
        var command = new DeviceCommand(DeviceType.Light, new[]
        {
            new DeviceCommandValue("light.color", CapabilityKind.Color, ColorValue: new ColorValue(255, 0, 0)),
        });

        await harness.Plugin.SendDeviceCommandAsync("9:1", command, CancellationToken.None);

        harness.Adapter.WriteRequests.Should().BeEmpty("CurrentX/Y are read-only; colour must be one MoveToColor command");
        var invoke = harness.Adapter.InvokeRequests.Should().ContainSingle(
            "MoveToColor takes BOTH coordinates in a single command — two separate writes must coalesce").Subject;
        invoke.ClusterId.Should().Be(MatterClusterMapper.ClusterColorControl);
        invoke.CommandId.Should().Be(MoveToColor);
        invoke.CommandJson.Should().Contain("\"0\":").And.Contain("\"1\":");
    }

    public static TheoryData<string, CapabilityKind, uint, string, string> ColourValuesForAnOffLight => new()
    {
        { "light.color", CapabilityKind.Color, MoveToColor, "3", "4" },
        { "light.colorHs", CapabilityKind.Color, 0x06, "3", "4" },
        { "light.colorTemperature", CapabilityKind.Number, MoveToColorTemperature, "2", "3" },
    };

    [Theory]
    [MemberData(nameof(ColourValuesForAnOffLight))]
    public async Task TurningAnOffLightOnInAColour_TheColourCommandTakesEffectWhateverOrderItReachesTheLightIn(
        string key, CapabilityKind kind, uint expectedCommand, string maskField, string overrideField)
    {
        var harness = MatterStateHarness.Create();
        var colour = key == "light.colorHs"
            ? new DeviceCommandValue("light.color", kind,
                ColorValue: new ColorValue(0, 0, 255, ColorModel.HueSaturation, Hue: 0.0, Saturation: 100.0))
            : kind == CapabilityKind.Color
                ? new DeviceCommandValue(key, kind, ColorValue: new ColorValue(255, 0, 0))
                : new DeviceCommandValue(key, kind, NumberValue: 2700);
        var command = new DeviceCommand(DeviceType.Light, [
            new DeviceCommandValue("light.isOn", CapabilityKind.Toggle, BoolValue: true),
            colour,
        ]);

        await harness.Plugin.SendDeviceCommandAsync("9:1", command, CancellationToken.None);

        var colourCommand = harness.Adapter.InvokeRequests.Should().ContainSingle(
            r => r.ClusterId == MatterClusterMapper.ClusterColorControl && r.CommandId == expectedCommand).Subject;
        harness.Adapter.InvokeRequests.Should().Contain(r => r.ClusterId == MatterClusterMapper.ClusterOnOff);
        using var payload = System.Text.Json.JsonDocument.Parse(colourCommand.CommandJson);
        const int executeIfOff = 0x01;
        (payload.RootElement.GetProperty(maskField).GetInt32() & executeIfOff).Should().Be(executeIfOff,
            "a ColorControl command reaching a light that is off is ignored unless ExecuteIfOff is in the mask");
        (payload.RootElement.GetProperty(overrideField).GetInt32() & executeIfOff).Should().Be(executeIfOff);
    }

    private const uint MoveToLevelWithOnOff = 0x04;

    [Fact]
    public async Task Brightness_RoutesToMoveToLevelWithOnOff_Not_MoveToLevel()
    {
        var harness = MatterStateHarness.Create();
        var command = new DeviceCommand(DeviceType.Light, [
            new DeviceCommandValue("light.brightness", CapabilityKind.Number, NumberValue: 80),
        ]);

        await harness.Plugin.SendDeviceCommandAsync("9:1", command, CancellationToken.None);

        harness.Adapter.WriteRequests.Should().BeEmpty();
        var invoke = harness.Adapter.InvokeRequests.Should().ContainSingle().Subject;
        invoke.ClusterId.Should().Be(MatterClusterMapper.ClusterLevelControl);
        invoke.CommandId.Should().Be(MoveToLevelWithOnOff, "brightness must use MoveToLevelWithOnOff (0x04), not MoveToLevel (0x00)");
        invoke.CommandJson.Should().Contain("\"0\":");
    }

    private const uint MoveToHueAndSaturation = 0x06;

    [Fact]
    public async Task Color_HueSaturationModel_RoutesToMoveToHueAndSaturation()
    {
        var harness = MatterStateHarness.Create();
        var color = new ColorValue(0, 0, 128, ColorModel.HueSaturation, Hue: 180.0, Saturation: 50.0);
        var command = new DeviceCommand(DeviceType.Light, [
            new DeviceCommandValue("light.color", CapabilityKind.Color, ColorValue: color),
        ]);

        await harness.Plugin.SendDeviceCommandAsync("9:1", command, CancellationToken.None);

        harness.Adapter.WriteRequests.Should().BeEmpty("HS color must be an invoke, not an attribute write");
        var invoke = harness.Adapter.InvokeRequests.Should().ContainSingle(
            "HS CurrentHue+CurrentSaturation writes must coalesce into one MoveToHueAndSaturation command").Subject;
        invoke.ClusterId.Should().Be(MatterClusterMapper.ClusterColorControl);
        invoke.CommandId.Should().Be(MoveToHueAndSaturation,
            "HS colour must use MoveToHueAndSaturation (0x06), not MoveToColor (0x07)");
        invoke.CommandJson.Should().Contain("\"0\":127", "Hue 180° → ZCL 127");
        invoke.CommandJson.Should().Contain("\"1\":127", "Saturation 50% → ZCL 127");
    }

    [Theory]
    [InlineData(0x18, "[7,8,9,10,71,75,76]", ColorModel.HueSaturation, MoveToColor)]
    [InlineData(0x11, "[0,3,6,10,71,75,76]", ColorModel.Rgb, MoveToHueAndSaturation)]
    public async Task Color_InAModelTheLightDoesNotOffer_IsSentInTheOneItDoes(
        int featureMap, string acceptedCommands, ColorModel model, uint expectedCommand)
    {
        var harness = MatterStateHarness.Create();
        const string deviceSourceId = "9:1";
        MatterPluginTestSeam.SeedAccumulatorCluster(harness.Plugin, deviceSourceId,
            MatterClusterMapper.ClusterColorControl,
            $$"""{"65532": {{featureMap}}, "65529": {{acceptedCommands}}}""");
        var color = new ColorValue(255, 0, 0, model, Hue: 0.0, Saturation: 100.0);
        var command = new DeviceCommand(DeviceType.Light, [
            new DeviceCommandValue("light.color", CapabilityKind.Color, ColorValue: color),
        ]);

        await harness.Plugin.SendDeviceCommandAsync(deviceSourceId, command, CancellationToken.None);

        var invoke = harness.Adapter.InvokeRequests.Should().ContainSingle().Subject;
        invoke.ClusterId.Should().Be(MatterClusterMapper.ClusterColorControl);
        invoke.CommandId.Should().Be(expectedCommand);
    }

    [Fact]
    public async Task Color_FeatureMap_CTOnly_SendsNoColourCommand_AndFails()
    {
        var harness = MatterStateHarness.Create();
        const string deviceSourceId = "9:1";
        MatterPluginTestSeam.SeedAccumulatorCluster(harness.Plugin, deviceSourceId,
            MatterClusterMapper.ClusterColorControl, """{"65532": 16}""");
        var command = new DeviceCommand(DeviceType.Light, [
            new DeviceCommandValue("light.color", CapabilityKind.Color, ColorValue: new ColorValue(255, 0, 0)),
        ]);

        var act = async () => await harness.Plugin.SendDeviceCommandAsync(
            deviceSourceId, command, CancellationToken.None);

        await act.Should().ThrowAsync<MatterCommandNotTranslatableException>();
        var colorInvoke = harness.Adapter.InvokeRequests.FirstOrDefault(
            r => r.ClusterId == MatterClusterMapper.ClusterColorControl &&
                 (r.CommandId == MoveToColor || r.CommandId == MoveToHueAndSaturation));
        colorInvoke.Should().Be(default(MatterClusterInvokeRequest),
            "CT-only device must never receive a color command (UNSUPPORTED_COMMAND would result)");
    }

    [Fact]
    public async Task Color_FeatureMap_CTOnly_BesideAServedValue_LeavesNothing()
    {
        var harness = MatterStateHarness.Create();
        const string deviceSourceId = "9:1";
        MatterPluginTestSeam.SeedAccumulatorCluster(harness.Plugin, deviceSourceId,
            MatterClusterMapper.ClusterColorControl, """{"65532": 16}""");
        var command = new DeviceCommand(DeviceType.Light, [
            new DeviceCommandValue("light.isOn", CapabilityKind.Toggle, BoolValue: true),
            new DeviceCommandValue("light.color", CapabilityKind.Color, ColorValue: new ColorValue(255, 0, 0)),
        ]);

        var act = async () => await harness.Plugin.SendDeviceCommandAsync(
            deviceSourceId, command, CancellationToken.None);

        await act.Should().ThrowAsync<MatterCommandNotTranslatableException>();
        harness.Adapter.InvokeRequests.Should().BeEmpty(
            "turning the light on while silently dropping the colour is the partial success the guard exists to stop");
    }

    [Fact]
    public async Task Color_FeatureMap_XYOnly_RoutesToMoveToColor()
    {
        var harness = MatterStateHarness.Create();
        const string deviceSourceId = "9:1";
        MatterPluginTestSeam.SeedAccumulatorCluster(harness.Plugin, deviceSourceId,
            MatterClusterMapper.ClusterColorControl, """{"65532": 8}""");

        var command = new DeviceCommand(DeviceType.Light, [
            new DeviceCommandValue("light.color", CapabilityKind.Color, ColorValue: new ColorValue(255, 0, 0)),
        ]);

        await harness.Plugin.SendDeviceCommandAsync(deviceSourceId, command, CancellationToken.None);

        harness.Adapter.InvokeRequests
            .Should().ContainSingle(r => r.ClusterId == MatterClusterMapper.ClusterColorControl &&
                                        r.CommandId == MoveToColor,
                "XY-capable device must use MoveToColor (0x07)");
    }

    [Fact]
    public async Task Color_FeatureMap_Absent_FallsBackToMoveToColor()
    {
        var harness = MatterStateHarness.Create();
        var command = new DeviceCommand(DeviceType.Light, [
            new DeviceCommandValue("light.color", CapabilityKind.Color, ColorValue: new ColorValue(255, 0, 0)),
        ]);

        await harness.Plugin.SendDeviceCommandAsync("9:1", command, CancellationToken.None);

        harness.Adapter.InvokeRequests
            .Should().ContainSingle(r => r.ClusterId == MatterClusterMapper.ClusterColorControl &&
                                        r.CommandId == MoveToColor,
                "FeatureMap absent → fall back to MoveToColor (0x07), preserving existing behaviour");
    }

    [Fact]
    public async Task Brightness_Zero_EmitsOnOffOff_NotLevelInvoke()
    {
        var harness = MatterStateHarness.Create();
        var command = new DeviceCommand(DeviceType.Light, [
            new DeviceCommandValue("light.brightness", CapabilityKind.Number, NumberValue: 0),
        ]);

        await harness.Plugin.SendDeviceCommandAsync("9:1", command, CancellationToken.None);

        harness.Adapter.WriteRequests.Should().BeEmpty(
            "OnOff writes are re-routed to invoke commands, so no raw write should land");
        var invoke = harness.Adapter.InvokeRequests.Should().ContainSingle(
            "brightness=0 must emit exactly one Off command").Subject;
        invoke.ClusterId.Should().Be(MatterClusterMapper.ClusterOnOff,
            "brightness=0 must route to the OnOff cluster, not LevelControl");
        invoke.CommandId.Should().Be(MatterPlugin.OnOffCommandOff,
            "brightness=0 must emit the Off (0x00) command");
    }

    private static async Task<(MatterStateHarness Harness, string SourceId)> CommissionXyAndCtBulbAsync(
        params uint[] deviceTypeIds)
    {
        var harness = MatterStateHarness.Create();
        var deviceTypes = string.Join(",", deviceTypeIds.Select(id => $$"""{"0":{{id}},"1":1}"""));
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterDescriptor, $$"""{"0":[{{deviceTypes}}],"1":[6,8,29,768]}""");
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterLevelControl, """{"0": 127}""");
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterColorControl,
            """{"3": 20000, "4": 20000, "7": 250, "8": 1, "65532": 24, "65529": [7,8,9,10,71,75,76]}""");

        await harness.Plugin.EmitDiscoveryAfterCommissionAsync(
            harness.MakeNode(nodeId: 0x5C), "Bulb", CancellationToken.None);

        var sourceId = harness.Sink.Discovered.Should().ContainSingle().Subject.SourceId;
        harness.Adapter.InvokeRequests.Clear();
        return (harness, sourceId);
    }

    private static DeviceCommand Colour() => new(DeviceType.Light,
        [new DeviceCommandValue("light.color", CapabilityKind.Color, ColorValue: new ColorValue(255, 0, 0))]);

    [Fact]
    public async Task ColorTemperatureLight_WithAnXyFeature_HasNoColourAndRefusesOne()
    {
        var (harness, sourceId) = await CommissionXyAndCtBulbAsync(MatterClusterMapper.DeviceTypeColorTemperatureLight);

        harness.Sink.Discovered.Single().Should().BeOfType<DiscoveredLightDevice>().Which.Color.Should().BeNull();
        var state = harness.Sink.TypedStates.Should().ContainSingle().Which.State.Should().BeOfType<LightDevice>().Subject;
        state.Color.Should().BeNull();
        state.ColorTemperature.Should().Be(4000);

        var act = async () => await harness.Plugin.SendDeviceCommandAsync(sourceId, Colour(), CancellationToken.None);

        (await act.Should().ThrowAsync<MatterCommandNotTranslatableException>())
            .WithMessage("*colour temperature only*");
        harness.Adapter.InvokeRequests.Should().BeEmpty();
        harness.Adapter.WriteRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task ColorTemperatureLight_StillTakesAColourTemperature()
    {
        var (harness, sourceId) = await CommissionXyAndCtBulbAsync(MatterClusterMapper.DeviceTypeColorTemperatureLight);
        var command = new DeviceCommand(DeviceType.Light,
            [new DeviceCommandValue("light.colorTemperature", CapabilityKind.Number, NumberValue: 4000)]);

        await harness.Plugin.SendDeviceCommandAsync(sourceId, command, CancellationToken.None);

        harness.Adapter.InvokeRequests.Should().ContainSingle(r =>
            r.ClusterId == MatterClusterMapper.ClusterColorControl && r.CommandId == MoveToColorTemperature);
    }

    [Theory]
    [InlineData(MatterClusterMapper.DeviceTypeExtendedColorLight)]
    [InlineData(MatterClusterMapper.DeviceTypeColorTemperatureLight, MatterClusterMapper.DeviceTypeExtendedColorLight)]
    [InlineData(MatterClusterMapper.DeviceTypeExtendedColorLight, MatterClusterMapper.DeviceTypeColorTemperatureLight)]
    public async Task ExtendedColorLight_IsAColourLight_WhateverElseItsEndpointLists(params uint[] deviceTypeIds)
    {
        var (harness, sourceId) = await CommissionXyAndCtBulbAsync(deviceTypeIds);

        harness.Sink.Discovered.Single().Should().BeOfType<DiscoveredLightDevice>().Which.Color.Should().NotBeNull();
        harness.Sink.TypedStates.Should().ContainSingle().Which.State.Should().BeOfType<LightDevice>()
            .Which.Color.Should().NotBeNull();

        await harness.Plugin.SendDeviceCommandAsync(sourceId, Colour(), CancellationToken.None);

        harness.Adapter.InvokeRequests.Should().ContainSingle(r =>
            r.ClusterId == MatterClusterMapper.ClusterColorControl && r.CommandId == MoveToColor);
    }
}
