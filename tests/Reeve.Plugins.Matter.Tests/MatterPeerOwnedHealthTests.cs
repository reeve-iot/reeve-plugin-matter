using System.Reflection;
using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Reeve.Adapters.Protocol;
using Reeve.PluginAbstractions;
using Reeve.PluginAbstractions.Repairs;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterPeerOwnedHealthTests
{
    private static PluginHealthStatus GetHealth(MatterPlugin plugin) =>
        (PluginHealthStatus)typeof(MatterPlugin)
            .GetField("_healthStatus", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(plugin)!;

    private static string? GetHealthMessage(MatterPlugin plugin) =>
        (string?)typeof(MatterPlugin)
            .GetField("_healthMessage", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(plugin);

    private static void SetField(MatterPlugin plugin, string name, object? value) =>
        typeof(MatterPlugin).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(plugin, value);

    private static MatterPlugin CreatePlugin(IWorkloadCommandSender sender)
    {
        var host = Substitute.For<IPluginHostServices>();
        host.Logger.Returns(NullLogger.Instance);
        host.AuditSink.Returns(Substitute.For<IPluginAuditSink>());
        host.WithObjectStorage(new FakeObjectStorage());
        host.WithWorkloadCommandSender(sender);
        host.DeviceEvents.Returns(new CapturingDeviceEventSink());

        var issues = Substitute.For<IPluginIssueRegistry>();
        issues.RaiseIssueAsync(Arg.Any<string>(), Arg.Any<IssueSeverity>(), Arg.Any<string>(), Arg.Any<string?>(),
            Arg.Any<string?>(), Arg.Any<IReadOnlyDictionary<string, object?>?>(), Arg.Any<CancellationToken>())
            .Returns(Task.CompletedTask);
        issues.ClearIssueAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        host.IssueRegistry.Returns(issues);

        return new MatterPlugin(Guid.NewGuid(), new Dictionary<string, string>(), host);
    }

    private static MatterPlugin SilentPlugin(WorkloadSessionOwnership ownership)
    {
        var plugin = CreatePlugin(new OwnershipOnlySender { Ownership = ownership });
        MatterPluginTestSeam.InjectCommandSender(plugin, new OwnershipOnlySender { Ownership = ownership });
        SetField(plugin, "_sessionReady", true);
        SetField(plugin, "_adapterMessageEverReceived", true);
        SetField(plugin, "_lastAdapterMessageAt", DateTimeOffset.UtcNow - TimeSpan.FromSeconds(5000));
        return plugin;
    }

    [Fact]
    public async Task A_peer_owned_session_must_not_be_reported_as_a_missing_heartbeat()
    {
        var plugin = SilentPlugin(WorkloadSessionOwnership.Remote);

        await plugin.PollOnceAsync(CancellationToken.None);

        GetHealth(plugin).Should().NotBe(PluginHealthStatus.Degraded,
            "the adapter is heartbeating on the OWNER's socket — this replica simply is not the one holding it");
        GetHealthMessage(plugin).Should().NotContain("No Matter adapter heartbeat",
            "that message tells the operator to go check Matter__InstanceId, which is a wild goose chase here");
    }

    [Fact]
    public async Task The_owning_replica_still_reports_a_genuine_silence()
    {
        var plugin = SilentPlugin(WorkloadSessionOwnership.Local);

        await plugin.PollOnceAsync(CancellationToken.None);

        GetHealth(plugin).Should().Be(PluginHealthStatus.Degraded);
        GetHealthMessage(plugin).Should().Contain("No Matter adapter heartbeat");
    }

    [Fact]
    public async Task An_unanswerable_host_still_reports_a_genuine_silence()
    {
        var plugin = SilentPlugin(WorkloadSessionOwnership.Unknown);

        await plugin.PollOnceAsync(CancellationToken.None);

        GetHealth(plugin).Should().Be(PluginHealthStatus.Degraded);
    }

    private sealed class OwnershipOnlySender : IWorkloadCommandSender
    {
        public WorkloadSessionOwnership Ownership { get; init; } = WorkloadSessionOwnership.Local;

        public ValueTask<WorkloadSessionOwnership> GetSessionOwnershipAsync(string workloadId, CancellationToken ct = default)
            => ValueTask.FromResult(Ownership);

        public ValueTask<WorkloadCommandDispatch> SendAdapterCommandAsync(string workloadId, AdapterCommand command, CancellationToken ct = default)
            => ValueTask.FromResult(new WorkloadCommandDispatch(WorkloadCommandDispatchOutcome.NoSession, 1, 0, 0));

        public Task<WorkloadCommandAwaitResult> SendAdapterCommandAndAwaitAsync(string workloadId, AdapterCommand command, TimeSpan timeout, CancellationToken ct = default)
            => Task.FromResult(WorkloadCommandAwaitResult.NoSession);
    }
}
