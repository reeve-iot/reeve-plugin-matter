using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace Reeve.Plugins.Matter;

internal interface IMatterDiscoveryReEmitSweepHost
{
    int SessionEpoch { get; }

    bool ObservationIncomplete { get; }

    int ObservationIncompletenessEpoch { get; }

    int ObservationStateRevision { get; }

    IEnumerable<ulong> NodesInUnreachableBackoff { get; }

    bool InUnreachableBackoffWindow(ulong nodeId, DateTimeOffset now);

    bool KnownUnreachable(ulong nodeId);

    bool HasBatteryTarget(ulong nodeId);

    bool NeedsNoBatteryTarget(ulong nodeId);

    bool TryGetUnansweredBatterySource(ulong nodeId, out ushort endpointId);

    Task<IReadOnlyList<StoredNode>> LoadStoredNodesAsync(CancellationToken ct);

    void RehydrateStoredNode(StoredNode node);

    Task<bool> ShouldDriveFleetSweepAsync(CancellationToken ct);

    Task ReEmitStoredNodeAsync(StoredNode node, CancellationToken ct);

    void CloseObservationGapAfterFullReInterview(int epoch, int revision);
}

internal sealed partial class MatterDiscoveryReEmitSweep(
    IMatterDiscoveryReEmitSweepHost host,
    MatterReconnectReEmitIssue unsettledIssue,
    TimeProvider timeProvider,
    ILogger logger,
    Guid instanceId)
{
    internal enum ReEmitOutcome { Settled, Retry, Unreachable }

    private sealed record SweepInFlight(
        int Epoch, MatterPlugin.ReEmitScope Scope, bool CoversFleet, CancellationTokenSource Cts);

    private sealed class ReEmitWalkProbe
    {
        private volatile bool _adapterFailed;
        public bool AdapterFailed => _adapterFailed;
        public void MarkAdapterFailed() => _adapterFailed = true;
    }

    private readonly ConcurrentDictionary<ulong, ReEmitOutcome> _reEmitOutcomes = new();

    private readonly object _sweepInFlightGate = new();

    private readonly AsyncLocal<ReEmitWalkProbe?> _walkProbe = new();

    private readonly AsyncLocal<bool> _inReEmitPass = new();

    private SweepInFlight? _sweepInFlight;

    private int _reEmitInFlight;

    private volatile bool _storedNodesInterviewed;

    private volatile bool _nodesAwaitingFastRetry = true;

    public bool StoredNodesInterviewed => _storedNodesInterviewed;

    public bool NodesAwaitingFastRetry => _nodesAwaitingFastRetry;

    public bool InReEmitPass => _inReEmitPass.Value;

    public bool FleetSweepInFlight => Volatile.Read(ref _reEmitInFlight) != 0 && !NarrowSweepInFlight();

    public IEnumerable<KeyValuePair<ulong, ReEmitOutcome>> OutcomesByNode => _reEmitOutcomes;

    internal bool AnySweepInFlight => Volatile.Read(ref _reEmitInFlight) != 0;

    internal void SetStoredNodesInterviewedForTests(bool value) => _storedNodesInterviewed = value;

    internal void MarkInFlightForTests() => Volatile.Write(ref _reEmitInFlight, 1);

    public void NoteAdapterFailure() => _walkProbe.Value?.MarkAdapterFailed();

    public void NoteSettledUnlessRecorded(ulong nodeId) => _reEmitOutcomes.TryAdd(nodeId, ReEmitOutcome.Settled);

    public void Forget(ulong nodeId) => _reEmitOutcomes.TryRemove(nodeId, out _);

    public void Reset()
    {
        _reEmitOutcomes.Clear();
        _storedNodesInterviewed = false;
        _nodesAwaitingFastRetry = true;
    }

    public async Task<int> RunAsync(int epoch, CancellationToken ct, MatterPlugin.ReEmitScope scope)
    {
        if (!TryClaim(epoch, ref scope, ct, out var superseded, out var linked))
            return 0;

        if (superseded is not null)
        {
            LogReEmitSuperseded(logger, instanceId, epoch);
            try { await superseded.CancelAsync().ConfigureAwait(false); }
            catch (ObjectDisposedException) { }
        }

        try
        {
            return await RunGuardedAsync(epoch, scope, linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (linked.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            LogReEmitStoppedSuperseded(logger, instanceId, epoch);
            return 0;
        }
        finally
        {
            lock (_sweepInFlightGate)
            {
                if (ReferenceEquals(_sweepInFlight?.Cts, linked))
                    _sweepInFlight = null;
            }
            linked.Dispose();
        }
    }

    private bool TryClaim(
        int epoch, ref MatterPlugin.ReEmitScope scope, CancellationToken ct,
        out CancellationTokenSource? superseded, out CancellationTokenSource linked)
    {
        lock (_sweepInFlightGate)
        {
            if (host.ObservationIncomplete)
                scope = MatterPlugin.ReEmitScope.All;

            var running = _sweepInFlight;
            var coversFleet = ScopeCoversEveryNodeOnRecord(scope);
            if (running is not null
                && (epoch < running.Epoch
                    || (epoch == running.Epoch && (running.CoversFleet || !coversFleet))))
            {
                LogReEmitAlreadyWalking(logger, instanceId, running.Scope, running.Epoch, scope, epoch);
                superseded = null;
                linked = null!;
                return false;
            }

            superseded = running?.Cts;
            linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
            _sweepInFlight = new SweepInFlight(epoch, scope, coversFleet, linked);
            return true;
        }
    }

    private bool NarrowSweepInFlight()
    {
        lock (_sweepInFlightGate)
            return _sweepInFlight is { CoversFleet: false };
    }

    private bool ScopeCoversEveryNodeOnRecord(MatterPlugin.ReEmitScope scope)
    {
        if (scope == MatterPlugin.ReEmitScope.All) return true;
        var now = timeProvider.GetUtcNow();
        return _reEmitOutcomes.Keys.Concat(host.NodesInUnreachableBackoff)
            .All(nodeId => ReEmitScopeCovers(scope, nodeId, now));
    }

    private async Task<int> RunGuardedAsync(int epoch, MatterPlugin.ReEmitScope scope, CancellationToken ct)
    {
        Interlocked.Increment(ref _reEmitInFlight);
        var wasInReEmitPass = _inReEmitPass.Value;
        _inReEmitPass.Value = true;
        try
        {
            return await WalkStoredNodesAsync(epoch, scope, ct).ConfigureAwait(false);
        }
        finally
        {
            _walkProbe.Value = null;
            _inReEmitPass.Value = wasInReEmitPass;
            Interlocked.Decrement(ref _reEmitInFlight);
        }
    }

    private async Task<int> WalkStoredNodesAsync(int epoch, MatterPlugin.ReEmitScope scope, CancellationToken ct)
    {
        var observationEpoch = host.ObservationIncompletenessEpoch;
        var observationRevision = host.ObservationStateRevision;

        IReadOnlyList<StoredNode> nodes;
        try
        {
            nodes = await host.LoadStoredNodesAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex,
                "[MatterPlugin:{InstanceId}] Failed to load stored nodes for discovery re-emission.", instanceId);
            return 0;
        }

        foreach (var node in nodes)
            host.RehydrateStoredNode(node);

        var reachableFirst = nodes.OrderBy(node => host.KnownUnreachable(node.NodeId)).ToList();
        var (walked, finished) = await WalkNodesAsync(epoch, scope, reachableFirst, ct).ConfigureAwait(false);
        if (finished && host.SessionEpoch == epoch)
            await SettleAsync(scope, nodes, observationEpoch, observationRevision).ConfigureAwait(false);

        return walked;
    }

    private async Task<(int Walked, bool Finished)> WalkNodesAsync(
        int epoch, MatterPlugin.ReEmitScope scope, IReadOnlyList<StoredNode> nodes, CancellationToken ct)
    {
        var walked = 0;
        var passStartedAt = timeProvider.GetUtcNow();

        foreach (var node in nodes)
        {
            ct.ThrowIfCancellationRequested();

            if (host.SessionEpoch != epoch)
                return (walked, false);

            if (!ReEmitScopeCovers(scope, node.NodeId, passStartedAt))
                continue;

            if (!await host.ShouldDriveFleetSweepAsync(ct).ConfigureAwait(false))
            {
                LogSessionMovedToPeerDuringReEmit(logger, instanceId);
                return (walked, false);
            }
            walked++;
            var probe = new ReEmitWalkProbe();
            _walkProbe.Value = probe;

            await WalkNodeAsync(epoch, node, probe, ct).ConfigureAwait(false);
        }

        return (walked, true);
    }

    private async Task WalkNodeAsync(int epoch, StoredNode node, ReEmitWalkProbe probe, CancellationToken ct)
    {
        var isBatteryNode = node.EndpointInterviews is { Length: > 0 } storedInterviews
            && storedInterviews.Any(iv =>
                iv.EndpointId == MatterPlugin.RootEndpointId
                && iv.ServerList.Contains(MatterClusterMapper.ClusterPowerSource));

        try
        {
            await host.ReEmitStoredNodeAsync(node, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (MatterAdapterNotConnectedException ex)
        {
            RecordReEmitOutcome(epoch, node.NodeId, ReEmitOutcome.Retry);
            logger.LogWarning(ex,
                "[MatterPlugin:{InstanceId}] Adapter not reachable while re-emitting node {NodeId}; retrying once reachable.",
                instanceId, node.NodeId);
            return;
        }
        catch (Exception ex)
        {
            RecordReEmitOutcome(epoch, node.NodeId, ReEmitOutcome.Retry);
            logger.LogWarning(ex,
                "[MatterPlugin:{InstanceId}] Failed to re-emit discovery for node {NodeId}; will retry.",
                instanceId, node.NodeId);
            return;
        }

        if (probe.AdapterFailed)
        {
            RecordReEmitOutcome(epoch, node.NodeId, ReEmitOutcome.Retry);
            logger.LogWarning(
                "[MatterPlugin:{InstanceId}] The adapter could not take node {NodeId}'s commands during the re-emit; "
                + "retrying once it can.",
                instanceId, node.NodeId);
            return;
        }

        var batterySourceUnanswered = host.TryGetUnansweredBatterySource(node.NodeId, out var unansweredEndpoint);
        var batteryTargetMissing = isBatteryNode && !host.HasBatteryTarget(node.NodeId) && !host.NeedsNoBatteryTarget(node.NodeId);
        if (batteryTargetMissing || batterySourceUnanswered)
        {
            RecordReEmitOutcome(epoch, node.NodeId, ReEmitOutcome.Unreachable);
            LogBatteryTargetNotEstablished(
                logger, instanceId, node.NodeId,
                batterySourceUnanswered ? unansweredEndpoint : MatterPlugin.RootEndpointId);
            return;
        }

        RecordReEmitOutcome(epoch, node.NodeId, ReEmitOutcome.Settled);
    }

    private async Task SettleAsync(
        MatterPlugin.ReEmitScope scope, IReadOnlyList<StoredNode> nodes, int observationEpoch, int observationRevision)
    {
        var allNodesDurablySettled = true;
        var anyNodeAwaitingFastRetry = false;
        foreach (var node in nodes)
        {
            var outcome = EffectiveReEmitOutcome(node.NodeId);
            if (outcome == ReEmitOutcome.Settled) continue;
            allNodesDurablySettled = false;
            anyNodeAwaitingFastRetry |= outcome == ReEmitOutcome.Retry;
        }

        _storedNodesInterviewed = allNodesDurablySettled;
        _nodesAwaitingFastRetry = anyNodeAwaitingFastRetry;
        if (allNodesDurablySettled)
            await unsettledIssue.ClearAsync().ConfigureAwait(false);

        if (allNodesDurablySettled && nodes.Count > 0 && scope == MatterPlugin.ReEmitScope.All)
            host.CloseObservationGapAfterFullReInterview(observationEpoch, observationRevision);
    }

    private void RecordReEmitOutcome(int epoch, ulong nodeId, ReEmitOutcome outcome)
    {
        if (host.SessionEpoch == epoch)
            _reEmitOutcomes[nodeId] = outcome;
    }

    private ReEmitOutcome EffectiveReEmitOutcome(ulong nodeId)
    {
        if (!_reEmitOutcomes.TryGetValue(nodeId, out var outcome)) return ReEmitOutcome.Retry;
        return outcome == ReEmitOutcome.Unreachable && host.HasBatteryTarget(nodeId)
            ? ReEmitOutcome.Settled
            : outcome;
    }

    private bool ReEmitScopeCovers(MatterPlugin.ReEmitScope scope, ulong nodeId, DateTimeOffset now) => scope switch
    {
        MatterPlugin.ReEmitScope.All => true,
        MatterPlugin.ReEmitScope.Retryable => EffectiveReEmitOutcome(nodeId) == ReEmitOutcome.Retry,
        _ => EffectiveReEmitOutcome(nodeId) != ReEmitOutcome.Settled && !host.InUnreachableBackoffWindow(nodeId, now),
    };

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterPlugin:{InstanceId}] A {RunningScope} discovery re-emit for session epoch {RunningEpoch} is already walking — the {Scope} pass offered for epoch {Epoch} is dropped, so a node is not subscribed twice.")]
    private static partial void LogReEmitAlreadyWalking(ILogger logger, Guid instanceId, MatterPlugin.ReEmitScope runningScope, int runningEpoch, MatterPlugin.ReEmitScope scope, int epoch);

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterPlugin:{InstanceId}] Session epoch {Epoch} supersedes a discovery re-emit still walking the node list — cancelling it, so the nodes it has not reached are subscribed once by this pass rather than twice by both.")]
    private static partial void LogReEmitSuperseded(ILogger logger, Guid instanceId, int epoch);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[MatterPlugin:{InstanceId}] The discovery re-emit for session epoch {Epoch} stopped where it stood: a newer epoch superseded it.")]
    private static partial void LogReEmitStoppedSuperseded(ILogger logger, Guid instanceId, int epoch);

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterPlugin:{InstanceId}] The adapter session moved to a peer replica while this discovery re-emit was walking the node list — standing down here rather than subscribing the rest through the new owner on top of its own sweep.")]
    private static partial void LogSessionMovedToPeerDuringReEmit(ILogger logger, Guid instanceId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[MatterPlugin:{InstanceId}] Battery node {NodeId} re-emitted but its battery target is not yet established (the power source on endpoint {SourceEndpointId} likely asleep); leaving the retry gate open.")]
    private static partial void LogBatteryTargetNotEstablished(ILogger logger, Guid instanceId, ulong nodeId, ushort sourceEndpointId);
}
