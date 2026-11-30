using AwesomeAssertions;
using Reeve.Adapters.Protocol;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterAdapterRefusalSurfacingTests
{
    [Theory]
    [InlineData("invalid_payload", "discover request could not be deserialised")]
    [InlineData("unknown_command_kind", "Unrecognized command kind \"matter.discover\".")]
    [InlineData("handler_fault", "the controller is not hydrated")]
    public async Task APayloadLessRefusal_ReachesTheCallerAsItsOwnError(string errorCode, string errorMessage)
    {
        var plugin = PluginRefusingWith(errorCode, errorMessage);

        var discover = async () => await plugin.DiscoverAsync(timeoutSeconds: 1, CancellationToken.None);

        var thrown = await discover.Should().ThrowAsync<MatterCommandFailedException>();
        thrown.Which.Message.Should().Contain(errorCode,
            "the error code is what tells an operator whether the adapter refused the request or faulted on it");
        thrown.Which.Message.Should().Contain(errorMessage,
            "and the adapter's own message is the only description of WHICH request it could not take");
        thrown.Which.Message.Should().NotContain("unreadable",
            "the response was perfectly readable — it was a refusal, and reporting it as corruption sends the "
            + "operator looking for a transport fault that is not there");
    }

    [Fact]
    public async Task ASuccessfulResponseWithNoReadablePayload_IsStillReportedAsUnreadable()
    {
        var plugin = PluginAnswering(new AdapterCommandResponse(Guid.NewGuid(), Success: true, PayloadJson: null));

        var discover = async () => await plugin.DiscoverAsync(timeoutSeconds: 1, CancellationToken.None);

        (await discover.Should().ThrowAsync<MatterCommandFailedException>())
            .Which.Message.Should().Contain("unreadable");
    }

    private static MatterPlugin PluginRefusingWith(string errorCode, string errorMessage)
        => PluginAnswering(new AdapterCommandResponse(
            Guid.NewGuid(), Success: false, ErrorCode: errorCode, ErrorMessage: errorMessage, PayloadJson: null));

    private static MatterPlugin PluginAnswering(AdapterCommandResponse response)
    {
        var harness = MatterStateHarness.Create();
        MatterPluginTestSeam.InjectCommandSender(harness.Plugin, new StubSender(response));
        return harness.Plugin;
    }

    private sealed class StubSender : IWorkloadCommandSender
    {
        private readonly AdapterCommandResponse _response;
        public StubSender(AdapterCommandResponse response) => _response = response;

        public ValueTask<WorkloadCommandDispatch> SendAdapterCommandAsync(
            string workloadId, AdapterCommand command, CancellationToken ct = default)
            => ValueTask.FromResult(new WorkloadCommandDispatch(WorkloadCommandDispatchOutcome.Delivered, 1, 1, 0));

        public Task<WorkloadCommandAwaitResult> SendAdapterCommandAndAwaitAsync(
            string workloadId, AdapterCommand command, TimeSpan timeout, CancellationToken ct = default)
            => Task.FromResult(new WorkloadCommandAwaitResult(
                WorkloadCommandAwaitOutcome.Completed, _response with { CorrelationId = command.CorrelationId }));
    }
}
