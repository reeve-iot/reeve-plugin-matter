using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Reeve.Adapters.Protocol;
using Reeve.PluginAbstractions;
using Reeve.PluginAbstractions.Cameras;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterCameraOwnershipFreshnessTests
{
    private static readonly CameraWebRtcSessionOptions Options = new();

    private const string UnknownCamera = "7:1";

    [Fact]
    public async Task A_replica_that_has_never_probed_ownership_refuses_rather_than_assuming_it_owns()
    {
        var (plugin, _) = Plugin(WorkloadSessionOwnership.Remote);

        var opening = await plugin.OpenWebRtcSessionAsync(UnknownCamera, Options, new SilentSink());

        opening.Session.Should().BeNull();
        opening.Reason.Should().Be(CameraEndReason.Unknown);
        opening.Detail.Should().Contain("not the one holding");
        (await plugin.CanNegotiateAsync(UnknownCamera)).Should().BeFalse();
    }

    [Fact]
    public async Task A_replica_that_has_just_inherited_the_session_does_not_refuse_on_the_last_polls_answer()
    {
        var (plugin, sender) = Plugin(WorkloadSessionOwnership.Remote);
        await plugin.PollOnceAsync(CancellationToken.None);

        sender.Ownership = WorkloadSessionOwnership.Local;
        var opening = await plugin.OpenWebRtcSessionAsync(UnknownCamera, Options, new SilentSink());

        opening.Reason.Should().Be(
            CameraEndReason.Unsupported,
            "the negotiation got past the ownership gate and was answered by the lookup instead");
    }

    [Fact]
    public async Task A_replica_that_has_just_lost_the_session_stops_accepting_viewers()
    {
        var (plugin, sender) = Plugin(WorkloadSessionOwnership.Local);
        await plugin.PollOnceAsync(CancellationToken.None);

        sender.Ownership = WorkloadSessionOwnership.Remote;
        var opening = await plugin.OpenWebRtcSessionAsync(UnknownCamera, Options, new SilentSink());

        opening.Session.Should().BeNull();
        opening.Detail.Should().Contain("not the one holding");
    }

    private static (MatterPlugin Plugin, MutableOwnershipSender Sender) Plugin(WorkloadSessionOwnership ownership)
    {
        var harness = MatterStateHarness.CreateWithLogger(NullLogger.Instance);
        var sender = new MutableOwnershipSender { Ownership = ownership };
        MatterPluginTestSeam.InjectCommandSender(harness.Plugin, sender);
        return (harness.Plugin, sender);
    }

    private sealed class MutableOwnershipSender : IWorkloadCommandSender
    {
        public WorkloadSessionOwnership Ownership { get; set; } = WorkloadSessionOwnership.Local;

        public ValueTask<WorkloadSessionOwnership> GetSessionOwnershipAsync(string workloadId, CancellationToken ct = default)
            => ValueTask.FromResult(Ownership);

        public ValueTask<WorkloadCommandDispatch> SendAdapterCommandAsync(
            string workloadId, AdapterCommand command, CancellationToken ct = default)
            => ValueTask.FromResult(new WorkloadCommandDispatch(WorkloadCommandDispatchOutcome.NoSession, 0, 0, 0));

        public Task<WorkloadCommandAwaitResult> SendAdapterCommandAndAwaitAsync(
            string workloadId, AdapterCommand command, TimeSpan timeout, CancellationToken ct = default)
            => Task.FromResult(new WorkloadCommandAwaitResult(WorkloadCommandAwaitOutcome.Timeout, null!));
    }
}
