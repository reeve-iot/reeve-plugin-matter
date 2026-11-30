using AwesomeAssertions;
using Reeve.Contracts.Devices.Canonical;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterCommandFailureStatusTests
{
    [Fact]
    public async Task InvokeFailure_WithImStatusAndClusterStatus_ExceptionMessageContainsBothCodes()
    {
        var harness = MatterStateHarness.Create();
        harness.Adapter.InvokeSuccess = false;
        harness.Adapter.InvokeImStatus = 0x01;
        harness.Adapter.InvokeClusterStatus = 0x02;

        var command = new DeviceCommand(DeviceType.Switch, new[]
        {
            new DeviceCommandValue("switch.channels[0].isOn", CapabilityKind.Toggle, BoolValue: true),
        });

        var act = async () => await harness.Plugin.SendDeviceCommandAsync("42:1", command, CancellationToken.None);

        var ex = await act.Should().ThrowAsync<MatterCommandFailedException>();
        ex.WithMessage("*0x01*", "IM status 0x01 must be hex-formatted in the exception message");
        ex.WithMessage("*cluster status 0x02*", "cluster status 0x02 must appear with label in the exception message");
    }

    [Fact]
    public async Task WriteFailure_WithImStatusAndClusterStatus_ExceptionMessageContainsBothCodes()
    {
        var harness = MatterStateHarness.Create();
        harness.Adapter.WriteSuccess = false;
        harness.Adapter.WriteImStatus = 0x87;
        harness.Adapter.WriteClusterStatus = 0x10;

        var command = new DeviceCommand(DeviceType.Climate, new[]
        {
            new DeviceCommandValue("climate.targetTemperature", CapabilityKind.Number, NumberValue: 22.0),
        });

        var act = async () => await harness.Plugin.SendDeviceCommandAsync("42:1", command, CancellationToken.None);

        var ex = await act.Should().ThrowAsync<MatterCommandFailedException>();
        ex.WithMessage("*0x87*", "IM status 0x87 must be hex-formatted in the write exception message");
        ex.WithMessage("*cluster status 0x10*", "cluster status 0x10 must appear with label");
    }

    [Fact]
    public async Task InvokeFailure_WithoutStatusCodes_ExceptionMessageUnchanged()
    {
        var harness = MatterStateHarness.Create();
        harness.Adapter.InvokeSuccess = false;

        var command = new DeviceCommand(DeviceType.Switch, new[]
        {
            new DeviceCommandValue("switch.channels[0].isOn", CapabilityKind.Toggle, BoolValue: true),
        });

        var ex = await Assert.ThrowsAsync<MatterCommandFailedException>(
            () => harness.Plugin.SendDeviceCommandAsync("42:1", command, CancellationToken.None));

        ex.Message.Should().NotContain("IM status", "no IM status code → no suffix");
        ex.Message.Should().NotContain("cluster status", "no cluster status code → no suffix");
    }
}
