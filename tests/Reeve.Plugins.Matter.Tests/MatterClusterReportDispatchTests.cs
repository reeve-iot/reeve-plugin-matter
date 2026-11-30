using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NSubstitute.Core;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterClusterReportDispatchTests
{
    private const string AdapterType = "matter";
    private const string LinkInstance = "test";

    private static string Address(Func<string, string, string> b) => b(AdapterType, LinkInstance);
    private static string SubscribeAddress => Address(AdapterLinkAddresses.MatterClusterSubscribe);

    private static (MatterPlugin plugin, FakeAdapterLink connection, IDeviceEventSink deviceEvents) CreatePlugin()
    {
        var connection = new FakeAdapterLink();
        var deviceEvents = Substitute.For<IDeviceEventSink>();
        var host = Substitute.For<IPluginHostServices>();
        host.Logger.Returns(NullLogger.Instance);
        host.AuditSink.Returns(Substitute.For<IPluginAuditSink>());
        host.WithObjectStorage(new FakeObjectStorage());
        host.DeviceEvents.Returns(deviceEvents);
        host.WithAdapterLink(connection);

        var config = new Dictionary<string, string>();

        var plugin = new MatterPlugin(Guid.NewGuid(), config, host);
        return (plugin, connection, deviceEvents);
    }

    private static MatterClusterSubscribeEvent SampleEvent() =>
        new(CorrelationId: Guid.NewGuid(), SubscriptionId: 7, NodeId: 100, EndpointId: 1, ClusterId: 0x0006,
            AttributeId: 0x0000, ValueJson: "true", Timestamp: DateTimeOffset.UtcNow);

    private static MatterClusterSubscribeResponse SampleAck() =>
        new(CorrelationId: Guid.NewGuid(), Success: true, NodeId: 100, EndpointId: 1, ClusterId: 0x0006,
            SubscriptionId: 7, DurationMs: 12.5);

    private static int StateChangeCalls(IDeviceEventSink sink) =>
        sink.ReceivedCalls().Count(c => c.GetMethodInfo().Name == nameof(IDeviceEventSink.DeviceStateChangedAsync));

    [Fact]
    public async Task A_cluster_report_is_processed_once()
    {
        var (plugin, connection, deviceEvents) = CreatePlugin();
        await plugin.StartAsync(CancellationToken.None);

        await MatterPluginTestSeam.DispatchAsync(plugin, SubscribeAddress, TestWire.Serialize(SampleEvent()));

        StateChangeCalls(deviceEvents).Should().Be(1, "a cluster report reaches the device event sink exactly once");

        await plugin.DisposeAsync();
    }

}
