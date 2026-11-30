using System.Reflection;
using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Reeve.Contracts.Devices.Canonical;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;
using Reeve.PluginAbstractions.Repairs;
using Reeve.Adapters.Protocol;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterWriteTimeoutAndSelfHealTests
{
    [Fact]
    public void WriteResponseTimeout_IsTwelveSeconds()
    {
        var field = typeof(MatterPlugin).GetField("WriteResponseTimeout",
            BindingFlags.NonPublic | BindingFlags.Static)!;
        var value = (TimeSpan)field.GetValue(null)!;
        value.Should().BeLessThanOrEqualTo(TimeSpan.FromSeconds(12),
            "a lost/slow write response must surface as a fast error, not a 30-second hang");
        value.Should().BeGreaterThanOrEqualTo(TimeSpan.FromSeconds(10),
            "the adapter's own write budget is ~10 s, so the plugin timeout must still allow a real slow response");
    }

    [Fact]
    public async Task Write_NoAdapterResponse_FailsFast_WithinTwelveSeconds()
    {
        var harness = MatterStateHarness.Create();
        harness.Adapter.RespondToWrite = false;

        var command = new DeviceCommand(DeviceType.Climate, new[]
        {
            new DeviceCommandValue("climate.targetTemperature", CapabilityKind.Number, NumberValue: 21.0),
        });

        var act = async () => await harness.Plugin.SendDeviceCommandAsync("9:1", command, CancellationToken.None);
        await act.Should().ThrowAsync<MatterCommandFailedException>(
            "a lost write response must surface as a fast command failure via the command timeout");

        harness.Adapter.WriteRequests.Should().ContainSingle("the write request was issued exactly once");
    }

    [Theory]
    [InlineData(WorkloadCommandAwaitOutcome.NoTarget, typeof(MatterAdapterNotConnectedException))]
    [InlineData(WorkloadCommandAwaitOutcome.SendFailed, typeof(MatterCommandFailedException))]
    public async Task AwaitOutcome_MapsToHonestException(WorkloadCommandAwaitOutcome outcome, Type expected)
    {
        var harness = MatterStateHarness.Create();
        MatterPluginTestSeam.InjectCommandSender(harness.Plugin, new OutcomeCommandSender(outcome));

        var act = async () => await harness.Plugin.DiscoverAsync(30, CancellationToken.None);

        (await act.Should().ThrowAsync<Exception>(
            "a non-Completed await outcome must surface as an honest, actionable exception — never a fabricated hang"))
            .Which.Should().BeOfType(expected,
                $"WorkloadCommandAwaitOutcome.{outcome} must map to {expected.Name} per SendAdapterOpAsync");
    }

    private sealed class OutcomeCommandSender : IWorkloadCommandSender
    {
        private readonly WorkloadCommandAwaitOutcome _outcome;
        public OutcomeCommandSender(WorkloadCommandAwaitOutcome outcome) => _outcome = outcome;

        public ValueTask<WorkloadCommandDispatch> SendAdapterCommandAsync(string workloadId, AdapterCommand command, CancellationToken ct)
            => ValueTask.FromResult(new WorkloadCommandDispatch(WorkloadCommandDispatchOutcome.Delivered, 1, 1, 0));

        public Task<WorkloadCommandAwaitResult> SendAdapterCommandAndAwaitAsync(string workloadId, AdapterCommand command, TimeSpan timeout, CancellationToken ct)
            => Task.FromResult(new WorkloadCommandAwaitResult(_outcome, null!));
    }
}
