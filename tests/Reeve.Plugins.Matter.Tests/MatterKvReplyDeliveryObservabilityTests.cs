using System.Text.Json;
using AwesomeAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;
using Reeve.Adapters.Protocol;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;
using Reeve.PluginAbstractions.Repairs;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public class MatterKvReplyDeliveryObservabilityTests
{
    [Fact]
    public async Task An_undelivered_kv_reply_is_reported_rather_than_silently_dropped()
    {
        var logs = new List<string>();
        var sender = new UndeliverableCommandSender();
        var plugin = BuildPlugin(logs, sender);

        await plugin.StartAsync(CancellationToken.None, sender);

        var request = new MatterKvRequest(
            Guid.NewGuid(), MatterKvOps.Load, ExpectedGeneration: 0, WriterId: Guid.NewGuid());
        var payloadJson = JsonSerializer.Serialize(request, MatterAdapterSessionFrames.PayloadOptions);

        await plugin.HandleAdapterDataFrameAsync(
            MatterAdapterSessionFrames.DataKinds.KvRequest, payloadJson);

        sender.Sent.Should().ContainSingle(c =>
            c.CommandKind == MatterAdapterSessionFrames.ReverseCommandKinds.KvResponse);

        logs.Should().Contain(
            m => m.Contains("KV", StringComparison.OrdinalIgnoreCase)
                 && (m.Contains("not delivered", StringComparison.OrdinalIgnoreCase)
                     || m.Contains("no session", StringComparison.OrdinalIgnoreCase)
                     || m.Contains("undelivered", StringComparison.OrdinalIgnoreCase)),
            "an adapter parked on this reply sees only a 15 s timeout; the plugin is the ONLY place that "
            + "knows the reply was refused, and today it discards the dispatch outcome");
    }

    private static MatterPlugin BuildPlugin(List<string> logs, IWorkloadCommandSender sender)
    {
        var host = Substitute.For<IPluginHostServices>();
        host.Logger.Returns(new CapturingLogger(logs));
        host.AuditSink.Returns(Substitute.For<IPluginAuditSink>());
        host.WithObjectStorage(new FakeObjectStorage());
        host.WithWorkloadCommandSender(sender);
        host.DeviceEvents.Returns(Substitute.For<IDeviceEventSink>());

        var issues = Substitute.For<IPluginIssueRegistry>();
        issues.RaiseIssueAsync(Arg.Any<string>(), Arg.Any<IssueSeverity>(), Arg.Any<string>(),
            Arg.Any<string?>(), Arg.Any<string?>(),
            Arg.Any<IReadOnlyDictionary<string, object?>?>(), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        issues.ClearIssueAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        host.IssueRegistry.Returns(issues);

        var config = new Dictionary<string, string>();
        return new MatterPlugin(Guid.NewGuid(), config, host);
    }

    private sealed class UndeliverableCommandSender : IWorkloadCommandSender
    {
        public readonly List<AdapterCommand> Sent = new();

        public ValueTask<WorkloadCommandDispatch> SendAdapterCommandAsync(
            string workloadId, AdapterCommand command, CancellationToken ct = default)
        {
            Sent.Add(command);
            return ValueTask.FromResult(
                new WorkloadCommandDispatch(WorkloadCommandDispatchOutcome.NoSession, 1, 0, 0));
        }

        public Task<WorkloadCommandAwaitResult> SendAdapterCommandAndAwaitAsync(
            string workloadId, AdapterCommand command, TimeSpan timeout, CancellationToken ct = default)
            => Task.FromResult(new WorkloadCommandAwaitResult(WorkloadCommandAwaitOutcome.NoSession, null!));
    }
}
