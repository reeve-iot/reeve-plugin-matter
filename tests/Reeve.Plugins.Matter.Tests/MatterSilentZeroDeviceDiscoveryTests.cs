using System.Linq;
using System.Reflection;
using AwesomeAssertions;
using Microsoft.Extensions.Logging;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterSilentZeroDeviceDiscoveryTests
{
    private const string RootDescriptorWithTwoChildren = """{"0":[{"0":22,"1":1}],"1":[29],"3":[1,2]}""";

    [Fact]
    public async Task PartsListWalk_WithNothingReadableBehindIt_EmitsNoDeviceAndWarnsAboutIt()
    {
        var logger = new LevelRecordingLogger();
        var harness = MatterStateHarness.CreateWithLogger(logger);
        const ulong nodeId = 0x1122334455667780UL;

        harness.Adapter.SetClusterForEndpoint(0, MatterClusterMapper.ClusterDescriptor, RootDescriptorWithTwoChildren);

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.FabricStore.SaveNodeAsync(node, CancellationToken.None);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Button", CancellationToken.None);

        harness.Sink.Discovered.Should().BeEmpty(
            "no endpoint was readable, so the walk emitted nothing — this test is about "
            + "whether that is reported");

        logger.Lines(LogLevel.Warning).Should().ContainMatch($"*{nodeId}*exposes no usable device*",
            "a commissioned node that produces no device is a user-visible failure, and it must be legible in a "
            + "deployment that emits INF and WRN only — otherwise it reads exactly like a commissioning that worked");
    }

    [Fact]
    public async Task PartsListWalk_WithAReadableEndpoint_DoesNotWarn()
    {
        var logger = new LevelRecordingLogger();
        var harness = MatterStateHarness.CreateWithLogger(logger);
        const ulong nodeId = 0x1122334455667781UL;

        harness.Adapter.SetClusterForEndpoint(0, MatterClusterMapper.ClusterDescriptor, RootDescriptorWithTwoChildren);
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterDescriptor, """{"0":[{"0":256,"1":2}],"1":[6,29]}""");
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterOnOff, """{"0": true}""");

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.FabricStore.SaveNodeAsync(node, CancellationToken.None);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Lamp", CancellationToken.None);

        harness.Sink.Discovered.Should().NotBeEmpty();
        logger.Lines(LogLevel.Warning).Should().NotContainMatch("*exposes no usable device*",
            "one unreadable endpoint beside a readable one is a partial interview, not a node that produced "
            + "nothing — a warning here would train the operator to ignore the one that matters");
    }

    [Fact]
    public async Task DiscoveryWithNoLiveSession_Warns()
    {
        var logger = new LevelRecordingLogger();
        var harness = MatterStateHarness.CreateWithLogger(logger);
        const ulong nodeId = 0x1122334455667788UL;

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.FabricStore.SaveNodeAsync(node, CancellationToken.None);
        SetSessionReady(harness.Plugin, false);

        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Lamp", CancellationToken.None);

        harness.Sink.Discovered.Should().BeEmpty();
        var warnings = logger.Lines(LogLevel.Warning);
        warnings.Should().ContainMatch($"*{nodeId}*",
            "a skipped discovery must be visible at a level this deployment emits");
    }

    private static void SetSessionReady(MatterPlugin plugin, bool ready) =>
        typeof(MatterPlugin).GetField("_sessionReady", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(plugin, ready);

    private sealed class LevelRecordingLogger : ILogger
    {
        private readonly List<(LogLevel Level, string Message)> _entries = new();
        private readonly object _gate = new();

        public IReadOnlyList<string> Lines(LogLevel level)
        {
            lock (_gate)
                return _entries.Where(e => e.Level == level).Select(e => e.Message).ToList();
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
