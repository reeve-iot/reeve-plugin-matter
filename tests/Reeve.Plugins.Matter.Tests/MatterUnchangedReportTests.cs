using AwesomeAssertions;
using Reeve.Contracts.Devices.Canonical;
using Reeve.Matter.Protocol;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterUnchangedReportTests
{
    private const ulong Lamp = 0x2277UL;
    private const string LampSource = "8823:1";

    private static async Task<MatterStateHarness> LampWithStateEmitted()
    {
        var harness = MatterStateHarness.CreateWithTime();
        harness.Adapter.SetCluster(MatterClusterMapper.ClusterOnOff, """{"0": false}""");
        var node = harness.MakeNode(Lamp);
        await harness.Plugin.FabricStore.SaveNodeAsync(node, CancellationToken.None);
        await harness.Plugin.RefreshNodeStateAsync(node, CancellationToken.None);
        await harness.DeliverSubscribeEventAsync(Lamp, 1, MatterClusterMapper.ClusterOnOff, 0, "true");
        return harness;
    }

    private static int StatesOf(MatterStateHarness harness) =>
        harness.Sink.TypedStates.Count(s => s.SourceId == LampSource);

    [Fact]
    public async Task AReportThatRepeatsTheHeldValue_PublishesNothing_AndAChangedValueStillDoes()
    {
        var harness = await LampWithStateEmitted();
        var before = StatesOf(harness);
        before.Should().BeGreaterThan(0);

        await harness.DeliverSubscribeEventAsync(Lamp, 1, MatterClusterMapper.ClusterOnOff, 0, "true");
        StatesOf(harness).Should().Be(before, "nothing the device reported differs from what was published");

        await harness.DeliverSubscribeEventAsync(Lamp, 1, MatterClusterMapper.ClusterOnOff, 0, "false");
        StatesOf(harness).Should().Be(before + 1);
        (harness.Sink.TypedStates.Last(s => s.SourceId == LampSource).State switch
        {
            LightDevice light => light.IsOn,
            SwitchDevice sw => sw.Channels[0].IsOn,
            _ => (bool?)null,
        }).Should().BeFalse();
    }

    [Fact]
    public async Task ARepeatedValue_IsPublishedAgainOnceThePublishedStateIsNearlyStale()
    {
        var harness = await LampWithStateEmitted();
        harness.Time!.Advance(TimeSpan.FromMinutes(5));
        var before = StatesOf(harness);

        await harness.DeliverSubscribeEventAsync(Lamp, 1, MatterClusterMapper.ClusterOnOff, 0, "true");

        StatesOf(harness).Should().Be(before + 1, "a report keeps the device's state fresh at the host");
    }
}
