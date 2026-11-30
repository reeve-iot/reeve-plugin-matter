using AwesomeAssertions;
using Reeve.Adapters.Protocol;
using Reeve.Matter.Protocol;
using Reeve.PluginAbstractions;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterNonOwnerViewHonestyTests
{
    private const ulong NodeId = 0x6;

    private const string NotTheOwner = "does not hold the adapter session";

    [Fact]
    public async Task A_peer_owned_session_reports_no_node_as_stale()
    {
        var markdown = await StatusMarkdownAsync(WorkloadSessionOwnership.Remote);

        markdown.Should().NotContain("STALE",
            "this replica receives no subscription frames, so silence here is evidence about the SESSION, not "
            + "about the node — a replica with no session called a fabric of healthy devices stale for two "
            + "hours on exactly this");
        markdown.Should().NotContain("events are being lost");
        markdown.Should().NotContain("no traffic yet",
            "an empty freshness map on a non-owner means 'not observable here', not 'the device has never spoken'");
    }

    [Fact]
    public async Task A_peer_owned_session_does_not_claim_every_device_is_answering()
    {
        var markdown = await StatusMarkdownAsync(WorkloadSessionOwnership.Remote);

        markdown.Should().NotContain("_All commissioned devices are answering._",
            "the reachability map is empty here because no frames arrive, not because every node answered — "
            + "false reassurance is worse than a false alarm, because nobody investigates it");
    }

    [Fact]
    public async Task A_peer_owned_session_does_not_blame_the_adapter_for_thread_silence()
    {
        var markdown = await StatusMarkdownAsync(WorkloadSessionOwnership.Remote);

        markdown.Should().NotContain("no heartbeat received from the adapter yet",
            "the adapter IS sending heartbeats — to the replica that holds the session; this line points the "
            + "operator at the wrong component entirely");
    }

    [Fact]
    public async Task A_peer_owned_session_says_why_each_section_is_blank()
    {
        var markdown = await StatusMarkdownAsync(WorkloadSessionOwnership.Remote);

        markdown.Split(NotTheOwner).Length.Should().BeGreaterThanOrEqualTo(4,
            "Subscription, Reachability and Thread Border Router must each say it, where the data would be");
    }

    [Theory]
    [InlineData(WorkloadSessionOwnership.Unknown)]
    [InlineData(WorkloadSessionOwnership.NoSession)]
    [InlineData(WorkloadSessionOwnership.NoTarget)]
    [InlineData(WorkloadSessionOwnership.Local)]
    public async Task Anything_other_than_a_confirmed_peer_renders_the_view_unchanged(WorkloadSessionOwnership ownership)
    {
        var markdown = await StatusMarkdownAsync(ownership);

        markdown.Should().Contain("no traffic yet",
            "only a CONFIRMED peer is grounds for withholding a verdict; on a single-replica install this page "
            + "is the only diagnostics the operator has");
        markdown.Should().Contain("_All commissioned devices are answering._");
        markdown.Should().NotContain(NotTheOwner);
    }

    [Fact]
    public async Task The_owner_still_reports_real_subscription_traffic()
    {
        var harness = await SettledPluginAsync(WorkloadSessionOwnership.Local);
        await harness.DeliverSubscribeEventAsync(NodeId, 1, MatterClusterMapper.ClusterOnOff, 0, "true");

        var markdown = await StatusMarkdownAsync(harness);

        markdown.Should().Contain("ok (",
            "the owner's column is the one that was always right; nothing here may weaken it");
    }

    private static async Task<string> StatusMarkdownAsync(WorkloadSessionOwnership ownership) =>
        await StatusMarkdownAsync(await SettledPluginAsync(ownership));

    private static async Task<string> StatusMarkdownAsync(MatterStateHarness harness)
    {
        var content = await harness.Plugin.BuildViewAsync("status", CancellationToken.None);
        content.Should().NotBeNull();
        return content!.Payload;
    }

    private static async Task<MatterStateHarness> SettledPluginAsync(WorkloadSessionOwnership ownership)
    {
        var harness = MatterStateHarness.Create();
        MatterPluginTestSeam.InjectCommandSender(harness.Plugin, new OwnershipStubSender { Ownership = ownership });
        await harness.Plugin.FabricStore.SaveNodeAsync(harness.MakeNode(NodeId), CancellationToken.None);
        return harness;
    }

    private sealed class OwnershipStubSender : IWorkloadCommandSender
    {
        public WorkloadSessionOwnership Ownership { get; init; } = WorkloadSessionOwnership.Local;

        public ValueTask<WorkloadSessionOwnership> GetSessionOwnershipAsync(string workloadId, CancellationToken ct = default)
            => ValueTask.FromResult(Ownership);

        public ValueTask<WorkloadCommandDispatch> SendAdapterCommandAsync(string workloadId, AdapterCommand command, CancellationToken ct = default)
            => ValueTask.FromResult(new WorkloadCommandDispatch(WorkloadCommandDispatchOutcome.NoSession, 0, 0, 0));

        public Task<WorkloadCommandAwaitResult> SendAdapterCommandAndAwaitAsync(string workloadId, AdapterCommand command, TimeSpan timeout, CancellationToken ct = default)
            => Task.FromResult(new WorkloadCommandAwaitResult(WorkloadCommandAwaitOutcome.Timeout, null!));
    }
}
