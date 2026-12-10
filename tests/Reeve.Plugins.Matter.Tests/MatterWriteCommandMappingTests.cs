using AwesomeAssertions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterWriteCommandMappingTests
{
    private const uint OnOff = 0x0006;
    private const uint LevelControl = 0x0008;
    private const uint ColorControl = 0x0300;
    private const uint DoorLock = 0x0101;
    private const uint WindowCovering = 0x0102;
    private const uint Valve = 0x0081;
    private const uint CameraAvSettings = 0x0552;

    [Theory]
    [InlineData(OnOff, 0x0000u, "true", 0x01u, "{}")]
    [InlineData(OnOff, 0x4003u, " FALSE ", 0x00u, "{}")]
    [InlineData(LevelControl, 0x0000u, "128", 0x04u, """{"0":128,"1":0,"2":0,"3":0}""")]
    [InlineData(ColorControl, 0x0007u, "250", 0x0Au, """{"0":250,"1":0,"2":1,"3":1}""")]
    [InlineData(CameraAvSettings, 0x0000u, """{"pan":10}""", 0x00u, """{"pan":10}""")]
    [InlineData(CameraAvSettings, 0x0002u, "3", 0x02u, """{"0":3}""")]
    [InlineData(DoorLock, 0x0000u, "0", 0x00u, "{}")]
    [InlineData(DoorLock, 0x0000u, "1", 0x01u, "{}")]
    [InlineData(DoorLock, 0x0000u, "2", 0x27u, "{}")]
    [InlineData(DoorLock, 0x0000u, "9", 0x01u, "{}")]
    [InlineData(WindowCovering, 0x0001u, "0", 0x00u, "{}")]
    [InlineData(WindowCovering, 0x0001u, "1", 0x01u, "{}")]
    [InlineData(WindowCovering, 0x0001u, "2", 0x02u, "{}")]
    [InlineData(WindowCovering, 0x000Bu, "2500", 0x05u, """{"0":2500}""")]
    [InlineData(WindowCovering, 0x000Cu, "7500", 0x08u, """{"0":7500}""")]
    [InlineData(Valve, 0x0001u, "0", 0x01u, "{}")]
    [InlineData(Valve, 0x0001u, "1", 0x00u, "{}")]
    public void A_write_that_has_a_command_form_is_sent_as_that_command(
        uint clusterId, uint attributeId, string valueJson, uint expectedCommand, string expectedPayload)
    {
        var mapped = MatterWriteCommandMapping.TryMap(clusterId, attributeId, valueJson, out var commandId, out var commandJson);

        mapped.Should().BeTrue();
        commandId.Should().Be(expectedCommand);
        commandJson.Should().Be(expectedPayload);
    }

    [Theory]
    [InlineData(OnOff, 0x0000u, "1")]
    [InlineData(OnOff, 0x0000u, "")]
    [InlineData(LevelControl, 0x0000u, "-1")]
    [InlineData(LevelControl, 0x0011u, "128")]
    [InlineData(ColorControl, 0x0000u, "120")]
    [InlineData(ColorControl, 0x0007u, "warm")]
    [InlineData(CameraAvSettings, 0x0002u, "first")]
    [InlineData(DoorLock, 0x0000u, "locked")]
    [InlineData(WindowCovering, 0x000Bu, " ")]
    [InlineData(Valve, 0x0001u, "-2")]
    [InlineData(0x0402u, 0x0000u, "1")]
    public void A_write_without_a_command_form_stays_a_write(uint clusterId, uint attributeId, string valueJson)
    {
        MatterWriteCommandMapping.TryMap(clusterId, attributeId, valueJson, out _, out _).Should().BeFalse();
    }

    [Theory]
    [InlineData("true", true, 0x01u)]
    [InlineData("False", true, 0x00u)]
    public void An_on_off_write_maps_a_boolean_to_on_or_off(string valueJson, bool expected, uint expectedCommand)
    {
        MatterWriteCommandMapping.TryMapOnOff(valueJson, out var commandId).Should().Be(expected);
        commandId.Should().Be(expectedCommand);
    }

    [Theory]
    [InlineData("on")]
    [InlineData("1")]
    public void An_on_off_write_that_is_not_a_boolean_has_no_command_form(string valueJson) =>
        MatterWriteCommandMapping.TryMapOnOff(valueJson, out _).Should().BeFalse();
}
