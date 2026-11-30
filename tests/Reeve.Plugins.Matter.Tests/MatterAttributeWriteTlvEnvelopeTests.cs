using AwesomeAssertions;
using Reeve.Contracts.Devices.Canonical;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterAttributeWriteTlvEnvelopeTests
{
    private const uint Thermostat = MatterClusterMapper.ClusterThermostat;
    private const uint FanControl = MatterClusterMapper.ClusterFanControl;
    private const uint OccupiedCoolingSetpoint = 0x0011;
    private const uint OccupiedHeatingSetpoint = 0x0012;
    private const uint SystemMode = 0x001C;
    private const uint FanMode = 0x0000;
    private const uint PercentSetting = 0x0002;

    [Fact]
    public void HeatingSetpoint_IsWrappedAsSignedInt()
        => MatterCommandTranslator.WrapAttributeValueForWrite(Thermostat, OccupiedHeatingSetpoint, "2100")
            .Should().Be("2100");

    [Fact]
    public void CoolingSetpoint_IsWrappedAsSignedInt()
        => MatterCommandTranslator.WrapAttributeValueForWrite(Thermostat, OccupiedCoolingSetpoint, "2600")
            .Should().Be("2600");

    [Fact]
    public void Setpoint_BelowZero_IsWrappedAsSignedInt()
        => MatterCommandTranslator.WrapAttributeValueForWrite(Thermostat, OccupiedHeatingSetpoint, "-500")
            .Should().Be("-500");

    [Fact]
    public void SystemMode_IsWrappedAsUnsignedInt()
        => MatterCommandTranslator.WrapAttributeValueForWrite(Thermostat, SystemMode, "4")
            .Should().Be("4");

    [Fact]
    public void FanMode_IsWrappedAsUnsignedInt()
        => MatterCommandTranslator.WrapAttributeValueForWrite(FanControl, FanMode, "2")
            .Should().Be("2");

    [Fact]
    public void FanPercentSetting_IsWrappedAsUnsignedInt()
        => MatterCommandTranslator.WrapAttributeValueForWrite(FanControl, PercentSetting, "80")
            .Should().Be("80");

    [Fact]
    public void UnknownAttribute_NonNegativeInteger_DefaultsToUnsigned()
        => MatterCommandTranslator.WrapAttributeValueForWrite(MatterClusterMapper.ClusterLevelControl, 0x0000, "200")
            .Should().Be("200");

    [Fact]
    public void UnknownAttribute_NegativeInteger_DefaultsToSigned()
        => MatterCommandTranslator.WrapAttributeValueForWrite(0x1234, 0x0000, "-3")
            .Should().Be("-3");

    [Fact]
    public void BooleanTrue_IsWrappedAsBool()
        => MatterCommandTranslator.WrapAttributeValueForWrite(MatterClusterMapper.ClusterLevelControl, 0x0000, "true")
            .Should().Be("true");

    [Fact]
    public void BooleanFalse_IsWrappedAsBool()
        => MatterCommandTranslator.WrapAttributeValueForWrite(MatterClusterMapper.ClusterLevelControl, 0x0000, "false")
            .Should().Be("false");

    [Fact]
    public void AlreadyStructured_PassesThroughUnchanged()
        => MatterCommandTranslator.WrapAttributeValueForWrite(Thermostat, OccupiedHeatingSetpoint, "{\"0\":2100}")
            .Should().Be("{\"0\":2100}");

    [Fact]
    public void Payload_IsTrimmed_BeforeWrapping()
        => MatterCommandTranslator.WrapAttributeValueForWrite(FanControl, PercentSetting, "  80  ")
            .Should().Be("80");
}

public sealed class MatterAttributeWriteWireEnvelopeTests
{
    [Fact]
    public async Task Thermostat_TargetTemperature_PublishesSignedSetpointEnvelope()
    {
        var harness = MatterStateHarness.Create();
        var command = new DeviceCommand(DeviceType.Climate, new[]
        {
            new DeviceCommandValue("climate.targetTemperature", CapabilityKind.Number, NumberValue: 21.0),
        });

        await harness.Plugin.SendDeviceCommandAsync("9:1", command, CancellationToken.None);

        var write = harness.Adapter.WriteRequests.Should().ContainSingle().Subject;
        write.ClusterId.Should().Be(MatterClusterMapper.ClusterThermostat);
        write.AttributeId.Should().Be(0x0012u);
        write.ValueJson.Should().Be("2100");
    }

    [Fact]
    public async Task Thermostat_SubZeroSetpoint_PublishesNegativeSignedEnvelope()
    {
        var harness = MatterStateHarness.Create();
        var command = new DeviceCommand(DeviceType.Climate, new[]
        {
            new DeviceCommandValue("climate.coolingSetpoint", CapabilityKind.Number, NumberValue: -5.0),
        });

        await harness.Plugin.SendDeviceCommandAsync("9:1", command, CancellationToken.None);

        var write = harness.Adapter.WriteRequests.Should().ContainSingle().Subject;
        write.ClusterId.Should().Be(MatterClusterMapper.ClusterThermostat);
        write.AttributeId.Should().Be(0x0011u);
        write.ValueJson.Should().Be("-500");
    }

    [Fact]
    public async Task Thermostat_SystemMode_PublishesUnsignedEnumEnvelope()
    {
        var harness = MatterStateHarness.Create();
        var command = new DeviceCommand(DeviceType.Climate, new[]
        {
            DeviceCommandValue.Enum("climate.mode", ClimateModeTokens.Heat),
        });

        await harness.Plugin.SendDeviceCommandAsync("9:1", command, CancellationToken.None);

        var write = harness.Adapter.WriteRequests.Should().ContainSingle().Subject;
        write.ClusterId.Should().Be(MatterClusterMapper.ClusterThermostat);
        write.AttributeId.Should().Be(0x001Cu);
        write.ValueJson.Should().Be("4");
    }

    [Fact]
    public async Task Fan_Percent_PublishesUnsignedEnvelope()
    {
        var harness = MatterStateHarness.Create();
        var command = new DeviceCommand(DeviceType.Fan, new[]
        {
            new DeviceCommandValue("fan.percent", CapabilityKind.Number, NumberValue: 65),
        });

        await harness.Plugin.SendDeviceCommandAsync("9:1", command, CancellationToken.None);

        var write = harness.Adapter.WriteRequests.Should().ContainSingle().Subject;
        write.ClusterId.Should().Be(MatterClusterMapper.ClusterFanControl);
        write.AttributeId.Should().Be(0x0002u);
        write.ValueJson.Should().Be("65");
    }

    [Fact]
    public async Task WireJson_Thermostat_HeatingSetpoint_MatchesSignedEnvelope()
    {
        var harness = MatterStateHarness.Create();
        await harness.Plugin.SendDeviceCommandAsync("9:1",
            new DeviceCommand(DeviceType.Climate,
                [new DeviceCommandValue("climate.targetTemperature", CapabilityKind.Number, NumberValue: 20.0)]),
            CancellationToken.None);

        var write = harness.Adapter.WriteRequests.Should().ContainSingle().Subject;
        write.ValueJson.Should().Be(WireJson.Int(2000), "20.00 °C → centi-°C 2000, signed (int16)");
    }

    [Fact]
    public async Task WireJson_Thermostat_SystemMode_MatchesUnsignedEnvelope()
    {
        var harness = MatterStateHarness.Create();
        await harness.Plugin.SendDeviceCommandAsync("9:1",
            new DeviceCommand(DeviceType.Climate,
                [DeviceCommandValue.Enum("climate.mode", ClimateModeTokens.Cool)]),
            CancellationToken.None);

        var write = harness.Adapter.WriteRequests.Should().ContainSingle().Subject;
        write.ValueJson.Should().Be(WireJson.Uint(3), "Cool=3 is an unsigned enum8");
    }

    [Fact]
    public async Task WireJson_OnOff_Bool_MatchesBoolEnvelope()
    {
        var harness = MatterStateHarness.Create();
        var writes = MatterCommandTranslator.Translate(
            new DeviceCommand(DeviceType.Light,
                [DeviceCommandValue.Toggle("light.isOn", true)]));
        var w = writes.Should().ContainSingle().Subject;
        MatterCommandTranslator.WrapAttributeValueForWrite(w.ClusterId, w.AttributeId, w.ValueJson)
            .Should().Be(WireJson.Bool(true), "the normalized contract carries the bare value");
    }
}
