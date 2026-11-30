using System.Reflection;
using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Reeve.Adapters.Protocol;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;
using Reeve.PluginAbstractions.Diagnostics;
using Reeve.PluginAbstractions.Repairs;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public class AdapterWatchdogTests
{
    private const string LinkInstance = "test";

    private static (MatterPlugin plugin, ManualTimeProvider timeProvider, FakeAdapterLink connection)
        CreateWatchdogPlugin()
    {
        var timeProvider = new ManualTimeProvider();
        var connection = new FakeAdapterLink();

        var host = Substitute.For<IPluginHostServices>();
        host.Logger.Returns(NullLogger.Instance);
        host.AuditSink.Returns(Substitute.For<IPluginAuditSink>());
        host.WithObjectStorage(new FakeObjectStorage());
        host.WithAdapterLink(connection);
        host.DeviceEvents.Returns(Substitute.For<IDeviceEventSink>());
        var issueReg = Substitute.For<IPluginIssueRegistry>();
        issueReg.RaiseIssueAsync(Arg.Any<string>(), Arg.Any<IssueSeverity>(), Arg.Any<string>(),
            Arg.Any<string?>(), Arg.Any<string?>(),
            Arg.Any<IReadOnlyDictionary<string, object?>?>(), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        issueReg.ClearIssueAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        host.IssueRegistry.Returns(issueReg);

        var config = new Dictionary<string, string>();

        var plugin = new MatterPlugin(Guid.NewGuid(), config, host, timeProvider);
        return (plugin, timeProvider, connection);
    }

    private static Task DeliverAdapterMessageAsync(MatterPlugin plugin, FakeAdapterLink connection)
    {
        var address = AdapterLinkAddresses.MatterClusterSubscribe("matter", LinkInstance);
        var evt = new MatterClusterSubscribeEvent(
            Guid.Empty, 1u, 100uL, 1, 6, 0, "true", DateTimeOffset.UtcNow, Seq: null);
        var payload = TestWire.Serialize(evt);
        return MatterPluginTestSeam.DispatchAsync(plugin, address, payload);
    }

    private static PluginHealthStatus GetHealth(MatterPlugin plugin)
    {
        var f = typeof(MatterPlugin)
            .GetField("_healthStatus", BindingFlags.NonPublic | BindingFlags.Instance)!;
        return (PluginHealthStatus)f.GetValue(plugin)!;
    }

    private static string? GetHealthMessage(MatterPlugin plugin)
    {
        var f = typeof(MatterPlugin)
            .GetField("_healthMessage", BindingFlags.NonPublic | BindingFlags.Instance)!;
        return (string?)f.GetValue(plugin);
    }

    private static void ForceWatchdogCheck(MatterPlugin plugin)
    {
        plugin.CheckAdapterWatchdog();
    }

    [Fact]
    public async Task Watchdog_After90sSilence_FlipsToDegraded_WithExactMessage()
    {
        var (plugin, timeProvider, connection) = CreateWatchdogPlugin();
        await plugin.StartAsync(CancellationToken.None);

        await DeliverAdapterMessageAsync(plugin, connection);

        timeProvider.Advance(TimeSpan.FromSeconds(91));

        ForceWatchdogCheck(plugin);

        GetHealth(plugin).Should().Be(PluginHealthStatus.Degraded,
            "90 s of silence must flip the plugin to Degraded (watchdog)");

        GetHealthMessage(plugin).Should().Be(
            "No Matter adapter heartbeat. Check that the adapter workload is running and connected.",
            "the watchdog Degraded message tells the operator what to check");

        await plugin.DisposeAsync();
    }

    [Fact]
    public async Task Watchdog_InboundMessageAfterSilence_ClearsDegrade()
    {
        var (plugin, timeProvider, connection) = CreateWatchdogPlugin();
        await plugin.StartAsync(CancellationToken.None);

        await DeliverAdapterMessageAsync(plugin, connection);
        timeProvider.Advance(TimeSpan.FromSeconds(91));
        ForceWatchdogCheck(plugin);
        GetHealth(plugin).Should().Be(PluginHealthStatus.Degraded, "precondition: watchdog must have fired");

        await DeliverAdapterMessageAsync(plugin, connection);

        GetHealth(plugin).Should().NotBe(PluginHealthStatus.Degraded,
            "receiving an adapter message after the watchdog fired must clear the Degraded state");

        await plugin.DisposeAsync();
    }

    [Fact]
    public async Task Watchdog_Before90s_DoesNotFireDegraded()
    {
        var (plugin, timeProvider, connection) = CreateWatchdogPlugin();
        await plugin.StartAsync(CancellationToken.None);

        await DeliverAdapterMessageAsync(plugin, connection);

        timeProvider.Advance(TimeSpan.FromSeconds(89));
        ForceWatchdogCheck(plugin);

        var msg = GetHealthMessage(plugin);
        var isWatchdogMessage = msg is not null &&
            msg.StartsWith("No Matter adapter heartbeat for instance '", StringComparison.Ordinal);
        isWatchdogMessage.Should().BeFalse(
            "silence of < 90 s must NOT trigger the watchdog; watchdog only fires at >= 90 s");

        await plugin.DisposeAsync();
    }

    [Fact]
    public async Task Watchdog_NeverReceivedMessage_DoesNotFire()
    {
        var (plugin, timeProvider, _) = CreateWatchdogPlugin();
        await plugin.StartAsync(CancellationToken.None);

        timeProvider.Advance(TimeSpan.FromSeconds(120));
        ForceWatchdogCheck(plugin);

        var msg = GetHealthMessage(plugin);
        var isWatchdogMessage = msg is not null &&
            msg.StartsWith("No Matter adapter heartbeat for instance '", StringComparison.Ordinal);
        isWatchdogMessage.Should().BeFalse(
            "the watchdog must NOT fire before any adapter message has ever been received " +
            "(cold start — the adapter may simply not have started yet)");

        await plugin.DisposeAsync();
    }

    [Fact]
    public async Task SuccessfulAdapterOp_RecoversFromAwaitingFirstHeartbeatDegraded()
    {
        var harness = MatterStateHarness.Create();
        SetField(harness.Plugin, "_healthStatus", PluginHealthStatus.Degraded);
        SetField(harness.Plugin, "_healthMessage", "Matter adapter session ready; awaiting first adapter heartbeat.");
        SetField(harness.Plugin, "_adapterMessageEverReceived", false);
        MatterPluginTestSeam.InjectCommandSender(harness.Plugin, new CompletedCommandSender());

        try { await harness.Plugin.DiscoverAsync(30, CancellationToken.None); }
        catch { }

        GetHealth(harness.Plugin).Should().Be(PluginHealthStatus.Healthy,
            "a successful correlated adapter op proves reachability and must clear the awaiting-first-heartbeat Degraded");
        GetHealthMessage(harness.Plugin).Should().NotContain("awaiting",
            "the awaiting-heartbeat message must be replaced once the adapter is proven reachable");
    }

    private static void SetField(MatterPlugin plugin, string name, object? value)
    {
        var f = typeof(MatterPlugin).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!;
        f.SetValue(plugin, value);
    }

    private sealed class CompletedCommandSender : IWorkloadCommandSender
    {
        public ValueTask<WorkloadCommandDispatch> SendAdapterCommandAsync(string workloadId, AdapterCommand command, CancellationToken ct)
            => ValueTask.FromResult(new WorkloadCommandDispatch(WorkloadCommandDispatchOutcome.Delivered, 1, 1, 0));

        public Task<WorkloadCommandAwaitResult> SendAdapterCommandAndAwaitAsync(string workloadId, AdapterCommand command, TimeSpan timeout, CancellationToken ct)
            => Task.FromResult(new WorkloadCommandAwaitResult(WorkloadCommandAwaitOutcome.Completed, null!));
    }
}
