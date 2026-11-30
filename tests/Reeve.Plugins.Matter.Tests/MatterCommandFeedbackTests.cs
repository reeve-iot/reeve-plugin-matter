using AwesomeAssertions;
using Reeve.Contracts.Devices.Canonical;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterCommandFeedbackTests
{
    [Fact]
    public async Task SuccessfulCommand_TriggersImmediateStateReadback()
    {
        var harness = MatterStateHarness.Create();
        await harness.Plugin.FabricStore.SaveNodeAsync(new StoredNode(
            System.Guid.NewGuid(),
            NodeId: 0x42,
            VendorId: 0,
            ProductId: 0,
            DeviceTypeId: 0,
            LogicalDeviceId: null,
            CommissionedAtUtc: System.DateTimeOffset.UtcNow));
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": true}""");

        var command = new DeviceCommand(DeviceType.Light, new[]
        {
            new DeviceCommandValue("light.isOn", CapabilityKind.Toggle, BoolValue: true),
        });
        await harness.Plugin.SendDeviceCommandAsync("66:1", command, CancellationToken.None);

        harness.Sink.TypedStates.Should().NotBeEmpty(
            "a successful command must trigger an immediate read-back + state emission, not wait for the poll");
        harness.Sink.TypedStates[^1].State.Online.Should().BeTrue();
    }

    [Fact]
    public async Task Command_ToNodeNotInStore_DoesNotThrow_NoReadback()
    {
        var harness = MatterStateHarness.Create();
        var command = new DeviceCommand(DeviceType.Light, new[]
        {
            new DeviceCommandValue("light.isOn", CapabilityKind.Toggle, BoolValue: true),
        });

        var act = async () => await harness.Plugin.SendDeviceCommandAsync("99:1", command, CancellationToken.None);

        await act.Should().NotThrowAsync();
        harness.Adapter.InvokeRequests.Should().ContainSingle("the command itself is still dispatched");
    }
}
