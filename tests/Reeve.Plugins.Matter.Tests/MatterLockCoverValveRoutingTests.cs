using AwesomeAssertions;
using Reeve.Contracts.Devices.Canonical;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterLockCoverValveRoutingTests
{
    private const uint LockDoor = 0x00;
    private const uint UnlockDoor = 0x01;
    private const uint UnboltDoor = 0x27;
    private const string LockWithUnbolting = """{"0": 1, "65532": 4097}""";
    private const string LockWithoutUnbolting = """{"0": 1, "65532": 1}""";

    private const uint UpOrOpen = 0x00;
    private const uint DownOrClose = 0x01;
    private const uint StopMotion = 0x02;
    private const uint GoToLiftPercentage = 0x05;
    private const uint GoToTiltPercentage = 0x08;

    private const uint ValveOpen = 0x00;
    private const uint ValveClose = 0x01;

    [Fact]
    public async Task Lock_Locked_RoutesToLockDoorCommand_NotWrite()
    {
        var harness = MatterStateHarness.Create();
        var command = new DeviceCommand(DeviceType.Lock, new[]
        {
            new DeviceCommandValue("lock.lockState", CapabilityKind.Enum, TokenValue: LockStateTokens.Locked),
        });

        await harness.Plugin.SendDeviceCommandAsync("7:1", command, CancellationToken.None);

        harness.Adapter.WriteRequests.Should().BeEmpty("a lock is command-driven, not an attribute write");
        var invoke = harness.Adapter.InvokeRequests.Should().ContainSingle().Subject;
        invoke.ClusterId.Should().Be(MatterClusterMapper.ClusterDoorLock);
        invoke.CommandId.Should().Be(LockDoor, "locking maps to LockDoor (0x00)");
        invoke.CommandJson.Should().Be("{}", "LockDoor with no PIN takes no arguments");
    }

    private static DeviceCommand LockCommand(string target) => new(DeviceType.Lock, new[]
    {
        new DeviceCommandValue("lock.lockState", CapabilityKind.Enum, TokenValue: target),
    });

    private static MatterStateHarness LockHarness(string? doorLockJson)
    {
        var harness = MatterStateHarness.Create();
        if (doorLockJson is not null)
            MatterPluginTestSeam.SeedAccumulatorCluster(harness.Plugin, "7:1", MatterClusterMapper.ClusterDoorLock, doorLockJson);
        return harness;
    }

    [Theory]
    [InlineData(LockWithoutUnbolting, LockStateTokens.Unlocked, UnlockDoor)]
    [InlineData(LockWithUnbolting, LockStateTokens.Unlocked, UnboltDoor)]
    [InlineData(LockWithUnbolting, LockStateTokens.Unlatched, UnlockDoor)]
    public async Task Lock_Unlocking_SendsTheCommandThatLeavesTheLatchAsAsked(
        string doorLockJson, string target, uint expectedCommand)
    {
        var harness = LockHarness(doorLockJson);

        await harness.Plugin.SendDeviceCommandAsync("7:1", LockCommand(target), CancellationToken.None);

        harness.Adapter.WriteRequests.Should().BeEmpty();
        var invoke = harness.Adapter.InvokeRequests.Should().ContainSingle().Subject;
        invoke.ClusterId.Should().Be(MatterClusterMapper.ClusterDoorLock);
        invoke.CommandId.Should().Be(expectedCommand,
            "on a lock with the Unbolting feature UnlockDoor also pulls the latch, so a plain unlock is UnboltDoor");
    }

    [Theory]
    [InlineData(LockWithoutUnbolting, LockStateTokens.Unlatched)]
    [InlineData(null, LockStateTokens.Unlocked)]
    [InlineData(null, LockStateTokens.Unlatched)]
    public async Task Lock_Unlocking_IsRefusedWhenTheLockCannotDoWhatWasAsked(string? doorLockJson, string target)
    {
        var harness = LockHarness(doorLockJson);

        var act = async () => await harness.Plugin.SendDeviceCommandAsync("7:1", LockCommand(target), CancellationToken.None);

        await act.Should().ThrowAsync<MatterCommandNotTranslatableException>();
        harness.Adapter.InvokeRequests.Should().BeEmpty(
            "without the Unbolting feature, or without knowing it, any unlock command may pull the latch");
    }

    [Fact]
    public async Task Cover_Open_RoutesToUpOrOpenCommand()
    {
        var harness = MatterStateHarness.Create();
        var command = new DeviceCommand(DeviceType.Cover, new[]
        {
            new DeviceCommandValue("cover.state", CapabilityKind.Enum, TokenValue: CoverStateTokens.Open),
        });

        await harness.Plugin.SendDeviceCommandAsync("8:1", command, CancellationToken.None);

        harness.Adapter.WriteRequests.Should().BeEmpty();
        var invoke = harness.Adapter.InvokeRequests.Should().ContainSingle().Subject;
        invoke.ClusterId.Should().Be(MatterClusterMapper.ClusterWindowCovering);
        invoke.CommandId.Should().Be(UpOrOpen, "open maps to UpOrOpen (0x00)");
        invoke.CommandJson.Should().Be("{}");
    }

    [Fact]
    public async Task Cover_Close_RoutesToDownOrCloseCommand()
    {
        var harness = MatterStateHarness.Create();
        var command = new DeviceCommand(DeviceType.Cover, new[]
        {
            new DeviceCommandValue("cover.state", CapabilityKind.Enum, TokenValue: CoverStateTokens.Close),
        });

        await harness.Plugin.SendDeviceCommandAsync("8:1", command, CancellationToken.None);

        var invoke = harness.Adapter.InvokeRequests.Should().ContainSingle().Subject;
        invoke.ClusterId.Should().Be(MatterClusterMapper.ClusterWindowCovering);
        invoke.CommandId.Should().Be(DownOrClose, "close maps to DownOrClose (0x01)");
    }

    [Fact]
    public async Task Cover_Stop_RoutesToStopMotionCommand()
    {
        var harness = MatterStateHarness.Create();
        var command = new DeviceCommand(DeviceType.Cover, new[]
        {
            new DeviceCommandValue("cover.state", CapabilityKind.Enum, TokenValue: CoverStateTokens.Stop),
        });

        await harness.Plugin.SendDeviceCommandAsync("8:1", command, CancellationToken.None);

        var invoke = harness.Adapter.InvokeRequests.Should().ContainSingle().Subject;
        invoke.ClusterId.Should().Be(MatterClusterMapper.ClusterWindowCovering);
        invoke.CommandId.Should().Be(StopMotion, "stop maps to StopMotion (0x02)");
    }

    [Fact]
    public async Task Cover_PositionOpen_RoutesToGoToLiftPercentage_WithInvertedPercent()
    {
        var harness = MatterStateHarness.Create();
        var command = new DeviceCommand(DeviceType.Cover, new[]
        {
            new DeviceCommandValue("cover.position", CapabilityKind.Number, NumberValue: 100),
        });

        await harness.Plugin.SendDeviceCommandAsync("8:1", command, CancellationToken.None);

        harness.Adapter.WriteRequests.Should().BeEmpty("lift position is set by GoToLiftPercentage, not a write");
        var invoke = harness.Adapter.InvokeRequests.Should().ContainSingle().Subject;
        invoke.ClusterId.Should().Be(MatterClusterMapper.ClusterWindowCovering);
        invoke.CommandId.Should().Be(GoToLiftPercentage, "position maps to GoToLiftPercentage (0x05)");
        invoke.CommandJson.Should().Contain("\"0\":0", "open 100% inverts to lift 0");
    }

    [Fact]
    public async Task Cover_PositionClosed_RoutesToGoToLiftPercentage_At10000()
    {
        var harness = MatterStateHarness.Create();
        var command = new DeviceCommand(DeviceType.Cover, new[]
        {
            new DeviceCommandValue("cover.position", CapabilityKind.Number, NumberValue: 0),
        });

        await harness.Plugin.SendDeviceCommandAsync("8:1", command, CancellationToken.None);

        var invoke = harness.Adapter.InvokeRequests.Should().ContainSingle().Subject;
        invoke.CommandId.Should().Be(GoToLiftPercentage);
        invoke.CommandJson.Should().Contain("\"0\":10000", "closed 0% inverts to lift 10000 (hundredths)");
    }

    [Fact]
    public async Task Cover_Tilt_RoutesToGoToTiltPercentage_NotInverted()
    {
        var harness = MatterStateHarness.Create();
        var command = new DeviceCommand(DeviceType.Cover, new[]
        {
            new DeviceCommandValue("cover.tiltPercent", CapabilityKind.Number, NumberValue: 50),
        });

        await harness.Plugin.SendDeviceCommandAsync("8:1", command, CancellationToken.None);

        var invoke = harness.Adapter.InvokeRequests.Should().ContainSingle().Subject;
        invoke.ClusterId.Should().Be(MatterClusterMapper.ClusterWindowCovering);
        invoke.CommandId.Should().Be(GoToTiltPercentage, "tilt maps to GoToTiltPercentage (0x08)");
        invoke.CommandJson.Should().Contain("\"0\":5000", "50% tilt → 5000 hundredths (no inversion)");
    }

    [Fact]
    public async Task Valve_Open_RoutesToOpenCommand()
    {
        var harness = MatterStateHarness.Create();
        var command = new DeviceCommand(DeviceType.Valve, new[]
        {
            new DeviceCommandValue("valve.isOpen", CapabilityKind.Toggle, BoolValue: true),
        });

        await harness.Plugin.SendDeviceCommandAsync("9:1", command, CancellationToken.None);

        harness.Adapter.WriteRequests.Should().BeEmpty("a valve is command-driven, not an attribute write");
        var invoke = harness.Adapter.InvokeRequests.Should().ContainSingle().Subject;
        invoke.ClusterId.Should().Be(MatterClusterMapper.ClusterValveConfigurationAndControl);
        invoke.CommandId.Should().Be(ValveOpen, "open maps to Open (0x00)");
        invoke.CommandJson.Should().Be("{}", "Open with no duration/level takes no arguments");
    }

    [Fact]
    public async Task Valve_Close_RoutesToCloseCommand()
    {
        var harness = MatterStateHarness.Create();
        var command = new DeviceCommand(DeviceType.Valve, new[]
        {
            new DeviceCommandValue("valve.isOpen", CapabilityKind.Toggle, BoolValue: false),
        });

        await harness.Plugin.SendDeviceCommandAsync("9:1", command, CancellationToken.None);

        var invoke = harness.Adapter.InvokeRequests.Should().ContainSingle().Subject;
        invoke.ClusterId.Should().Be(MatterClusterMapper.ClusterValveConfigurationAndControl);
        invoke.CommandId.Should().Be(ValveClose, "close maps to Close (0x01)");
    }

    [Fact]
    public async Task Valve_Position_RoutesToOpenWithTargetLevel()
    {
        var harness = MatterStateHarness.Create();
        var command = new DeviceCommand(DeviceType.Valve, new[]
        {
            new DeviceCommandValue("valve.position", CapabilityKind.Number, NumberValue: 40),
        });

        await harness.Plugin.SendDeviceCommandAsync("9:1", command, CancellationToken.None);

        var invoke = harness.Adapter.InvokeRequests.Should().ContainSingle().Subject;
        invoke.ClusterId.Should().Be(MatterClusterMapper.ClusterValveConfigurationAndControl);
        invoke.CommandId.Should().Be(ValveOpen, "a level is carried by Open's TargetLevel field, not by a write");
        invoke.CommandJson.Should().Be("{\"1\":40}", "Open field 1 is TargetLevel, a percent");
    }

    [Fact]
    public async Task Valve_PositionZero_RoutesToClose()
    {
        var harness = MatterStateHarness.Create();
        var command = new DeviceCommand(DeviceType.Valve, new[]
        {
            new DeviceCommandValue("valve.position", CapabilityKind.Number, NumberValue: 0),
        });

        await harness.Plugin.SendDeviceCommandAsync("9:1", command, CancellationToken.None);

        var invoke = harness.Adapter.InvokeRequests.Should().ContainSingle().Subject;
        invoke.CommandId.Should().Be(ValveClose);
        invoke.CommandJson.Should().Be("{}");
    }
}
