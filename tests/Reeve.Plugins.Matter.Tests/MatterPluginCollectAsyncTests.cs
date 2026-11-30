using AwesomeAssertions;
using Reeve.Matter.Protocol;
using System.Reflection;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterPluginCollectAsyncTests
{
    private static readonly string[] RequiredDiagFields =
    [
        "fabricId",
        "commissionedNodeCount",
        "threadBorderRouterStatus",
        "lastEventAt",
        "otBrPosixVersion",
    ];

    [Fact]
    public async Task CollectAsync_ReturnsAllRequiredDiagFields()
    {
        var harness = MatterStateHarness.Create();

        var result = await harness.Plugin.CollectAsync(CancellationToken.None);

        foreach (var field in RequiredDiagFields)
        {
            result.Should().ContainKey(field,
                $"The diagnostics shape requires '{field}' in the diagnostics shape");
        }
    }

    [Fact]
    public async Task CollectAsync_FabricId_IsNull_InCurrentImplementation()
    {
        var harness = MatterStateHarness.Create();

        var result = await harness.Plugin.CollectAsync(CancellationToken.None);

        result["fabricId"].Should().BeNull(
            "the live CollectAsync does not call the fabric store — fabricId is null");
    }

    [Fact]
    public async Task CollectAsync_CommissionedNodeCount_IsZero_WhenNoNodesCommissioned()
    {
        var harness = MatterStateHarness.Create();

        var result = await harness.Plugin.CollectAsync(CancellationToken.None);

        result["commissionedNodeCount"].Should().Be(0,
            "CollectAsync reads the fabric store for commissionedNodeCount; empty store → 0");
    }

    [Fact]
    public async Task CollectAsync_WhenNoHeartbeat_ThreadBorderRouterStatus_IsUnknown()
    {
        var harness = MatterStateHarness.Create();

        var result = await harness.Plugin.CollectAsync(CancellationToken.None);

        result["threadBorderRouterStatus"].Should().Be("unknown",
            "no heartbeat received → status must be the string 'unknown' (not null, not empty)");
    }

    [Fact]
    public async Task CollectAsync_WhenOnlineHeartbeat_ThreadBorderRouterStatus_IsOnline()
    {
        var harness = MatterStateHarness.Create();
        InjectThreadStatus(harness.Plugin, new MatterThreadStatusEvent(
            IsOnline: true,
            NetworkName: "HomeNet",
            OtbrVersion: "OPENTHREAD/2023-10",
            Timestamp: DateTimeOffset.UtcNow) { Source = MatterThreadSources.BorderRouter });

        var result = await harness.Plugin.CollectAsync(CancellationToken.None);

        result["threadBorderRouterStatus"].Should().Be("online");
    }

    [Fact]
    public async Task CollectAsync_WhenOfflineHeartbeat_ThreadBorderRouterStatus_IsOffline()
    {
        var harness = MatterStateHarness.Create();
        InjectThreadStatus(harness.Plugin, new MatterThreadStatusEvent(
            IsOnline: false,
            NetworkName: null,
            OtbrVersion: null,
            Timestamp: DateTimeOffset.UtcNow) { Source = MatterThreadSources.BorderRouter });

        var result = await harness.Plugin.CollectAsync(CancellationToken.None);

        result["threadBorderRouterStatus"].Should().Be("offline");
    }

    [Fact]
    public async Task CollectAsync_OtBrPosixVersion_IsNull_WhenNoHeartbeat()
    {
        var harness = MatterStateHarness.Create();

        var result = await harness.Plugin.CollectAsync(CancellationToken.None);

        result["otBrPosixVersion"].Should().BeNull();
    }

    [Fact]
    public async Task CollectAsync_OtBrPosixVersion_PropagatesFromHeartbeat()
    {
        var harness = MatterStateHarness.Create();
        const string version = "OPENTHREAD/thread-reference/2023-10";
        InjectThreadStatus(harness.Plugin, new MatterThreadStatusEvent(
            IsOnline: true,
            NetworkName: null,
            OtbrVersion: version,
            Timestamp: DateTimeOffset.UtcNow));

        var result = await harness.Plugin.CollectAsync(CancellationToken.None);

        result["otBrPosixVersion"].Should().Be(version);
    }

    [Fact]
    public async Task CollectAsync_LastEventAt_IsNull_WhenNoEventsEmitted()
    {
        var harness = MatterStateHarness.Create();

        var result = await harness.Plugin.CollectAsync(CancellationToken.None);

        result["lastEventAt"].Should().BeNull(
            "no events have been emitted — lastEventAt should be null, not DateTimeOffset.MinValue");
    }

    private static void InjectThreadStatus(MatterPlugin plugin, MatterThreadStatusEvent status)
    {
        var field = typeof(MatterPlugin)
            .GetField("_lastThreadStatus", BindingFlags.NonPublic | BindingFlags.Instance)!;
        field.SetValue(plugin, status);
    }
}
