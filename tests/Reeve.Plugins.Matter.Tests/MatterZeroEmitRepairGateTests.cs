using System.Linq;
using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Reeve.PluginAbstractions;
using Reeve.PluginAbstractions.Configuration;
using Reeve.PluginAbstractions.Repairs;
using Microsoft.Extensions.Logging;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterZeroEmitRepairGateTests
{
    private const string RootDescriptorWithTwoChildren = """{"0":[{"0":22,"1":1}],"1":[29],"3":[1,2]}""";

    private const string UtilityOnlyChildDescriptor = """{"0":[{"0":19,"1":1}],"1":[29]}""";

    private const string OnOffChildDescriptor = """{"0":[{"0":256,"1":2}],"1":[6,29]}""";

    [Fact]
    public async Task PartsListWalk_ThatEmittedNothingBecauseNothingAnswered_LeavesTheRepairGateClosed()
    {
        var logger = new LevelRecordingLogger();
        var harness = MatterStateHarness.CreateWithLogger(logger);
        const ulong nodeId = 0x1122335500000001UL;

        harness.Adapter.SetClusterForEndpoint(0, MatterClusterMapper.ClusterDescriptor, RootDescriptorWithTwoChildren);

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.FabricStore.SaveNodeAsync(node, CancellationToken.None);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Remote", CancellationToken.None);

        harness.Sink.Discovered.Should().BeEmpty("the walk must have emitted nothing for this test to mean anything");
        logger.Lines(LogLevel.Warning).Should().ContainMatch("*no endpoint answered its Descriptor read*",
            "and it must have emitted nothing because nothing ANSWERED — not because the node genuinely exposes "
            + "nothing, which is the other zero-emit state and has the opposite correct answer");

        harness.Plugin.IsNodeReadyForReinterview(nodeId).Should().BeFalse(
            "nothing was re-typed and no classification cache was rebuilt for this node, so a destructive re-interview "
            + "would run against exactly the cold state the repair deferral exists to defer past");
    }

    [Fact]
    public async Task PartsListWalk_WhoseEndpointsAnsweredAndExposeNothing_StillOpensTheRepairGate()
    {
        var logger = new LevelRecordingLogger();
        var harness = MatterStateHarness.CreateWithLogger(logger);
        const ulong nodeId = 0x1122335500000002UL;

        harness.Adapter.SetClusterForEndpoint(0, MatterClusterMapper.ClusterDescriptor, RootDescriptorWithTwoChildren);
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterDescriptor, UtilityOnlyChildDescriptor);
        harness.Adapter.SetClusterForEndpoint(2, MatterClusterMapper.ClusterDescriptor, UtilityOnlyChildDescriptor);

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.FabricStore.SaveNodeAsync(node, CancellationToken.None);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Bridge", CancellationToken.None);

        harness.Sink.Discovered.Should().BeEmpty("a utility-only topology produces no device — that is correct");
        logger.Lines(LogLevel.Warning).Should().ContainMatch("*ep1*",
            "precondition: the endpoints must have ANSWERED, which is what the report naming them proves — if they "
            + "had timed out this would be the degraded case above and the assertion below would be wrong");

        harness.Plugin.IsNodeReadyForReinterview(nodeId).Should().BeTrue(
            "the walk reached a verdict on every endpoint this node has; there is no stale classification for a "
            + "re-type to corrupt, and deferring forever would strand the one repair the operator has for a bridge");
    }

    [Fact]
    public async Task PartsListWalk_ThatEmittedADevice_OpensTheRepairGate()
    {
        var harness = MatterStateHarness.Create();
        const ulong nodeId = 0x1122335500000003UL;

        harness.Adapter.SetClusterForEndpoint(0, MatterClusterMapper.ClusterDescriptor, RootDescriptorWithTwoChildren);
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterDescriptor, OnOffChildDescriptor);
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterOnOff, """{"0": true}""");

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.FabricStore.SaveNodeAsync(node, CancellationToken.None);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Lamp", CancellationToken.None);

        harness.Sink.Discovered.Should().NotBeEmpty("precondition: a device must actually have been emitted");
        harness.Plugin.IsNodeReadyForReinterview(nodeId).Should().BeTrue(
            "one endpoint unreadable beside a readable one is a partial interview, not a blind pass — the node was "
            + "genuinely re-typed and re-subscribed");
    }

    [Fact]
    public async Task PartsListWalk_WhoseEndpointAdvertisedClustersAndAnsweredNone_LeavesTheRepairGateClosed()
    {
        var logger = new LevelRecordingLogger();
        var harness = MatterStateHarness.CreateWithLogger(logger);
        const ulong nodeId = 0x1122335500000004UL;

        harness.Adapter.SetClusterForEndpoint(0, MatterClusterMapper.ClusterDescriptor, RootDescriptorWithTwoChildren);
        harness.Adapter.SetClusterForEndpoint(1, MatterClusterMapper.ClusterDescriptor, OnOffChildDescriptor);
        harness.Adapter.SetClusterForEndpoint(2, MatterClusterMapper.ClusterDescriptor, OnOffChildDescriptor);

        var node = harness.MakeNode(nodeId);
        await harness.Plugin.FabricStore.SaveNodeAsync(node, CancellationToken.None);
        await harness.Plugin.EmitDiscoveryForNodeAsync(node, "Lamp", CancellationToken.None);

        harness.Sink.Discovered.Should().BeEmpty("precondition: no cluster answered, so nothing could be emitted");
        logger.Lines(LogLevel.Warning).Should().ContainMatch("*ep1*",
            "precondition: the endpoints ANSWERED their Descriptor — this is the case that looks complete by the "
            + "resolved-endpoint count alone and is not");

        harness.Plugin.IsNodeReadyForReinterview(nodeId).Should().BeFalse(
            "an endpoint that advertises application clusters and returns none of them was unreadable, not utility — "
            + "no classification was rebuilt for this node, so a re-type still has nothing to re-type from");
    }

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
