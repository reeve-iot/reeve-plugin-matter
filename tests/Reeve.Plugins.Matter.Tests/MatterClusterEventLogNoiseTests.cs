using AwesomeAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;
using Reeve.PluginAbstractions.Repairs;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterClusterEventLogNoiseTests
{
    private const string AdapterType = "matter";
    private const string LinkInstance = "test";

    private const byte PriorityInfo = 1;
    private const byte PriorityCritical = 2;

    private const uint ClusterThreadDiagnostics = 0x0035;
    private const uint ClusterBasicInformation = 0x0028;

    private const uint ClusterSwitch = 0x003b;
    private const uint SwitchMultiPressComplete = 0x06;

    private static string EventAddress =>
        AdapterLinkAddresses.MatterClusterEvent(AdapterType, LinkInstance);

    [Fact]
    public async Task RoutineClusterEvent_IsLoggedAtDebug_NotInformation()
    {
        var log = new LevelRecordingLogger();
        var (plugin, _) = CreatePlugin(log);
        await plugin.StartAsync(CancellationToken.None);

        await DispatchAsync(plugin, ClusterEvent(
            nodeId: 281474976710657, clusterId: ClusterThreadDiagnostics,
            eventId: 0x00, eventNumber: 131221, priority: PriorityInfo));

        log.ClusterEventLines(LogLevel.Information).Should().BeEmpty(
            "a routine Thread-diagnostics event is not operator-facing");
        log.ClusterEventLines(LogLevel.Debug).Should().HaveCount(1,
            "it must still be available when the plugin's log category is turned up");

        await plugin.DisposeAsync();
    }

    [Fact]
    public async Task FirstSightingOfCriticalEvent_IsLoggedAtInformation()
    {
        var log = new LevelRecordingLogger();
        var (plugin, _) = CreatePlugin(log);
        await plugin.StartAsync(CancellationToken.None);

        await DispatchAsync(plugin, ClusterEvent(
            nodeId: 1311768467294899309, clusterId: ClusterBasicInformation,
            eventId: 0x00, eventNumber: 196609, priority: PriorityCritical));

        log.ClusterEventLines(LogLevel.Information).Should().HaveCount(1,
            "a first-seen StartUp is a real reboot and IS operator-facing");

        await plugin.DisposeAsync();
    }

    [Fact]
    public async Task ReplayedCriticalEvent_IsDemotedToDebug()
    {
        var log = new LevelRecordingLogger();
        var (plugin, _) = CreatePlugin(log);
        await plugin.StartAsync(CancellationToken.None);

        var startUp = ClusterEvent(
            nodeId: 1311768467294899309, clusterId: ClusterBasicInformation,
            eventId: 0x00, eventNumber: 196609, priority: PriorityCritical);

        for (var i = 0; i < 10; i++)
            await DispatchAsync(plugin, startUp);

        log.ClusterEventLines(LogLevel.Information).Should().HaveCount(1,
            "a resubscribe replay of an already-reported event must not re-log at Information");
        log.ClusterEventLines(LogLevel.Debug).Should().HaveCount(9,
            "the replays stay available at Debug for Matter diagnosis");

        await plugin.DisposeAsync();
    }

    [Fact]
    public async Task LaterCriticalEventOnSamePath_IsLoggedAtInformationAgain()
    {
        var log = new LevelRecordingLogger();
        var (plugin, _) = CreatePlugin(log);
        await plugin.StartAsync(CancellationToken.None);

        await DispatchAsync(plugin, ClusterEvent(
            nodeId: 1311768467294899323, clusterId: ClusterBasicInformation,
            eventId: 0x00, eventNumber: 1, priority: PriorityCritical));
        await DispatchAsync(plugin, ClusterEvent(
            nodeId: 1311768467294899323, clusterId: ClusterBasicInformation,
            eventId: 0x00, eventNumber: 65537, priority: PriorityCritical));

        log.ClusterEventLines(LogLevel.Information).Should().HaveCount(2,
            "two distinct reboots are two distinct operator-facing facts");

        await plugin.DisposeAsync();
    }

    [Fact]
    public async Task FirstSightingOfSwitchEvent_IsLoggedAtInformation_DespiteInfoPriority()
    {
        var log = new LevelRecordingLogger();
        var (plugin, _) = CreatePlugin(log);
        await plugin.StartAsync(CancellationToken.None);

        await DispatchAsync(plugin, ClusterEvent(
            nodeId: 3, clusterId: ClusterSwitch, endpointId: 1,
            eventId: SwitchMultiPressComplete, eventNumber: 524_360, priority: PriorityInfo));

        log.ClusterEventLines(LogLevel.Information).Should().HaveCount(1,
            "a press that has never been seen before is exactly what an operator asking 'did my button "
            + "reach the system' needs, and priority alone cannot express that");

        await plugin.DisposeAsync();
    }

    [Fact]
    public async Task ReplayedSwitchEvent_IsDemotedToDebug()
    {
        var log = new LevelRecordingLogger();
        var (plugin, _) = CreatePlugin(log);
        await plugin.StartAsync(CancellationToken.None);

        for (var i = 0; i < 5; i++)
        {
            await DispatchAsync(plugin, ClusterEvent(
                nodeId: 3, clusterId: ClusterSwitch, endpointId: 1,
                eventId: SwitchMultiPressComplete, eventNumber: 524_360, priority: PriorityInfo));
        }

        log.ClusterEventLines(LogLevel.Information).Should().HaveCount(1,
            "only the first copy of a press is news; the other four are the resubscribe replaying it");
        log.ClusterEventLines(LogLevel.Debug).Should().HaveCount(4);

        await plugin.DisposeAsync();
    }

    [Fact]
    public async Task CriticalEventsOnDifferentPaths_AreLoggedIndependently()
    {
        var log = new LevelRecordingLogger();
        var (plugin, _) = CreatePlugin(log);
        await plugin.StartAsync(CancellationToken.None);

        await DispatchAsync(plugin, ClusterEvent(
            nodeId: 1311768467294899309, clusterId: ClusterBasicInformation,
            eventId: 0x00, eventNumber: 196609, priority: PriorityCritical));
        await DispatchAsync(plugin, ClusterEvent(
            nodeId: 1311768467294899309, clusterId: 0x0033,
            eventId: 0x03, eventNumber: 196608, priority: PriorityCritical));

        log.ClusterEventLines(LogLevel.Information).Should().HaveCount(2,
            "BootReason and StartUp are separate paths with separate high-water marks");

        await plugin.DisposeAsync();
    }


    private static Task DispatchAsync(MatterPlugin plugin, MatterClusterEventReceived evt) =>
        MatterPluginTestSeam.DispatchAsync(plugin, EventAddress, TestWire.Serialize(evt));

    private static MatterClusterEventReceived ClusterEvent(
        ulong nodeId, uint clusterId, uint eventId, ulong eventNumber, byte priority,
        ushort endpointId = 0) =>
        new(CorrelationId: Guid.Empty, NodeId: nodeId, EndpointId: endpointId,
            ClusterId: clusterId, EventId: eventId,
            EventNumber: eventNumber, Priority: priority, PayloadJson: null,
            Timestamp: DateTimeOffset.UtcNow);

    private static (MatterPlugin plugin, FakeAdapterLink connection) CreatePlugin(ILogger logger)
    {
        var connection = new FakeAdapterLink();
        var host = Substitute.For<IPluginHostServices>();
        host.Logger.Returns(logger);
        host.AuditSink.Returns(Substitute.For<IPluginAuditSink>());
        host.WithObjectStorage(new FakeObjectStorage());
        host.DeviceEvents.Returns(Substitute.For<IDeviceEventSink>());
        var issueReg = Substitute.For<IPluginIssueRegistry>();
        issueReg.RaiseIssueAsync(
            Arg.Any<string>(), Arg.Any<IssueSeverity>(), Arg.Any<string>(),
            Arg.Any<string?>(), Arg.Any<string?>(),
            Arg.Any<IReadOnlyDictionary<string, object?>?>(),
            Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        issueReg.ClearIssueAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        host.IssueRegistry.Returns(issueReg);
        host.WithAdapterLink(connection);

        var config = new Dictionary<string, string>();

        return (new MatterPlugin(Guid.NewGuid(), config, host), connection);
    }

    private sealed class LevelRecordingLogger : ILogger
    {
        private readonly List<(LogLevel Level, string Message)> _entries = new();
        private readonly object _gate = new();

        public IReadOnlyList<string> ClusterEventLines(LogLevel level)
        {
            lock (_gate)
                return _entries
                    .Where(e => e.Level == level && e.Message.Contains("Cluster event:"))
                    .Select(e => e.Message)
                    .ToList();
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            LoggedSecrets.Check(state);
            lock (_gate)
                _entries.Add((logLevel, formatter(state, exception)));
        }
    }
}
