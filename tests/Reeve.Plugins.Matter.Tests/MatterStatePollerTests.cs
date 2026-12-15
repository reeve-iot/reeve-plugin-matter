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

    [Fact]
    public async Task A_tick_during_a_fleet_wide_re_emit_reads_no_node()
    {
        var host = new PollHost { Walked = 1, StoredNodesInterviewed = true, FleetSweepInFlight = true };
        var poller = Poller(host);

        await poller.PollOnceAsync(CancellationToken.None);

        host.Refreshed.Should().Be(0,
            "the fleet-wide re-emit reads and subscribes every stored node itself; a second walker doubles the reads "
            + "queued behind an unreachable node and races the re-emit to subscribe each node");
    }

    [Fact]
    public async Task Nodes_known_to_be_unreachable_are_refreshed_after_the_others()
    {
        var gone = StoredNodeWithId(1);
        var lamp = StoredNodeWithId(2);
        var plug = StoredNodeWithId(3);
        var host = new PollHost
        {
            Walked = 1,
            StoredNodesInterviewed = true,
            Nodes = [gone, lamp, plug],
            Unreachable = new HashSet<ulong> { gone.NodeId },
        };
        var poller = Poller(host);

        await poller.PollOnceAsync(CancellationToken.None);

        host.RefreshOrder.Should().Equal(lamp.NodeId, plug.NodeId, gone.NodeId);
    }

    private static StoredNode StoredNodeWithId(ulong nodeId) =>
        new(Guid.NewGuid(), nodeId, 0x1234, 0x5678, 0x0100u, null, DateTimeOffset.UnixEpoch, UniqueId: "known", Label: null);

    private static MatterStatePoller Poller(PollHost host) =>
        new(host, new MatterReconnectReEmitIssue(Substitute.For<IPluginHostServices>(), () => CancellationToken.None,
            NullLogger.Instance, Guid.NewGuid()), TimeSpan.FromSeconds(45), NullLogger.Instance, Guid.NewGuid());

    private sealed class PollHost : IMatterStatePollHost
    {
        private static readonly StoredNode Node = new(Guid.NewGuid(), 7, 0x1234, 0x5678, 0x0100u,
            null, DateTimeOffset.UnixEpoch, UniqueId: "known", Label: null);

        public IReadOnlyList<StoredNode> Nodes { get; init; } = [Node];
        public IReadOnlySet<ulong> Unreachable { get; init; } = new HashSet<ulong>();
        public List<ulong> RefreshOrder { get; } = [];
        public bool FleetSweepInFlight { get; init; }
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

        public bool KnownUnreachable(ulong nodeId) => Unreachable.Contains(nodeId);

        public Task<IReadOnlyList<StoredNode>> SweepStoredNodesAsync(CancellationToken ct) => Task.FromResult(Nodes);

        public IReadOnlyList<StoredNode> LastSweptNodes() => Nodes;

        public Task RefreshNodeStateAsync(StoredNode node, bool memoryMayVouch, CancellationToken ct)
        {
            Refreshed++;
            RefreshOrder.Add(node.NodeId);
            return Task.CompletedTask;
        }

        public bool IsIdentityBackfillDue(StoredNode node) => false;

        public Task BackfillIdentityIfUnresolvedAsync(StoredNode node, CancellationToken ct) => Task.CompletedTask;
    }
}
