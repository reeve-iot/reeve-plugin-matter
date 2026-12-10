using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Reeve.PluginAbstractions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterStatePollerTests
{
    [Fact]
    public async Task An_unsettled_fleet_is_re_emitted_by_the_poll_only_up_to_its_retry_budget()
    {
        var host = new PollHost { Walked = 1 };
        var poller = Poller(host);

        for (var pass = 0; pass < 25; pass++)
            await poller.PollOnceAsync(CancellationToken.None);

        host.ReEmits.Should().Be(20);
        host.Drains.Should().Be(20);
        host.Refreshed.Should().Be(25, "every pass still refreshes the nodes once the retry budget is spent");
    }

    [Fact]
    public async Task A_re_emit_that_walked_no_node_does_not_spend_the_budget()
    {
        var host = new PollHost { Walked = 0 };
        var poller = Poller(host);

        for (var pass = 0; pass < 25; pass++)
            await poller.PollOnceAsync(CancellationToken.None);

        host.ReEmits.Should().Be(25);
    }

    [Fact]
    public async Task A_reset_gives_the_poll_a_fresh_retry_budget()
    {
        var host = new PollHost { Walked = 1 };
        var poller = Poller(host);
        for (var pass = 0; pass < 21; pass++)
            await poller.PollOnceAsync(CancellationToken.None);

        poller.ResetBootRaceReEmitAttempts();
        await poller.PollOnceAsync(CancellationToken.None);

        host.ReEmits.Should().Be(21);
    }

    [Fact]
    public async Task A_settled_fleet_with_complete_observation_is_not_re_emitted()
    {
        var host = new PollHost { Walked = 1, StoredNodesInterviewed = true };
        var poller = Poller(host);

        await poller.PollOnceAsync(CancellationToken.None);

        host.ReEmits.Should().Be(0);
        host.Refreshed.Should().Be(1);
    }

    [Fact]
    public async Task A_gap_in_observation_re_emits_even_a_settled_fleet()
    {
        var host = new PollHost { Walked = 1, StoredNodesInterviewed = true, ObservationIncomplete = true };
        var poller = Poller(host);

        await poller.PollOnceAsync(CancellationToken.None);

        host.ReEmits.Should().Be(1);
        host.LastScope.Should().Be(MatterPlugin.ReEmitScope.Unsettled);
    }

    private static MatterStatePoller Poller(PollHost host) =>
        new(host, new MatterReconnectReEmitIssue(Substitute.For<IPluginHostServices>(), () => CancellationToken.None,
            NullLogger.Instance, Guid.NewGuid()), TimeSpan.FromSeconds(45), NullLogger.Instance, Guid.NewGuid());

    private sealed class PollHost : IMatterStatePollHost
    {
        private static readonly StoredNode Node = new(Guid.NewGuid(), 7, 0x1234, 0x5678, 0x0100u,
            null, DateTimeOffset.UnixEpoch, UniqueId: "known", Label: null);

        public int Walked { get; init; }
        public int ReEmits { get; private set; }
        public int Drains { get; private set; }
        public int Refreshed { get; private set; }
        public MatterPlugin.ReEmitScope? LastScope { get; private set; }

        public bool SessionReady => true;
        public int SessionEpoch => 1;
        public bool StoredNodesInterviewed { get; init; }
        public bool ObservationIncomplete { get; init; }

        public Task<int> ReEmitDiscoveryForStoredNodesAsync(int epoch, CancellationToken ct, MatterPlugin.ReEmitScope scope)
        {
            ReEmits++;
            LastScope = scope;
            return Task.FromResult(Walked);
        }

        public Task<WorkloadSessionOwnership> ObserveSessionOwnershipAsync(CancellationToken ct) =>
            Task.FromResult(WorkloadSessionOwnership.Local);

        public Task AdoptSessionOwnerHealthAsync(CancellationToken ct) => Task.CompletedTask;

        public bool ShouldDriveFleetSweep(WorkloadSessionOwnership ownership) => true;

        public void DrainPendingReconnectReEmit(CancellationToken ct) => Drains++;

        public Task<IReadOnlyList<StoredNode>> SweepStoredNodesAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<StoredNode>>([Node]);

        public IReadOnlyList<StoredNode> LastSweptNodes() => [Node];

        public Task RefreshNodeStateAsync(StoredNode node, bool memoryMayVouch, CancellationToken ct)
        {
            Refreshed++;
            return Task.CompletedTask;
        }

        public bool IsIdentityBackfillDue(StoredNode node) => false;

        public Task BackfillIdentityIfUnresolvedAsync(StoredNode node, CancellationToken ct) => Task.CompletedTask;
    }
}
