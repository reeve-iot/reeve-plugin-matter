using Microsoft.Extensions.Logging;
using Reeve.PluginAbstractions;

namespace Reeve.Plugins.Matter;

internal interface IMatterStatePollHost : IMatterStoredNodeReEmitter
{
    Task<WorkloadSessionOwnership> ObserveSessionOwnershipAsync(CancellationToken ct);

    Task AdoptSessionOwnerHealthAsync(CancellationToken ct);

    bool ShouldDriveFleetSweep(WorkloadSessionOwnership ownership);

    bool ObservationIncomplete { get; }

    bool FleetSweepInFlight { get; }

    bool KnownUnreachable(ulong nodeId);

    void DrainPendingReconnectReEmit(CancellationToken ct);

    Task<IReadOnlyList<StoredNode>> SweepStoredNodesAsync(CancellationToken ct);

    IReadOnlyList<StoredNode> LastSweptNodes();

    Task RefreshNodeStateAsync(StoredNode node, bool memoryMayVouch, CancellationToken ct);

    bool IsIdentityBackfillDue(StoredNode node);

    Task BackfillIdentityIfUnresolvedAsync(StoredNode node, CancellationToken ct);
}

internal sealed partial class MatterStatePoller(
    IMatterStatePollHost host,
    MatterReconnectReEmitIssue unsettledIssue,
    TimeSpan interval,
    ILogger logger,
    Guid instanceId)
{
    private const int MaxBootRaceReEmitRetries = 20;

    private int _bootRaceReEmitAttempts;

    public void ResetBootRaceReEmitAttempts() => Interlocked.Exchange(ref _bootRaceReEmitAttempts, 0);

    public async Task RunAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(interval);
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
                await PollOnceAsync(ct);
        }
        catch (OperationCanceledException)
        {
        }
    }

    public async Task PollOnceAsync(CancellationToken ct)
    {
        var ownership = await host.ObserveSessionOwnershipAsync(ct).ConfigureAwait(false);

        if (!host.SessionReady)
            return;

        if (ownership == WorkloadSessionOwnership.Remote)
            await host.AdoptSessionOwnerHealthAsync(ct).ConfigureAwait(false);

        if (!host.ShouldDriveFleetSweep(ownership))
            return;

        await RetryBootRaceReEmitAsync(ct);

        if (host.StoredNodesInterviewed && unsettledIssue.IsRaised)
            await unsettledIssue.ClearAsync().ConfigureAwait(false);

        if (host.FleetSweepInFlight)
        {
            LogStatePollLeftToFleetSweep(logger, instanceId);
            return;
        }

        var nodes = await LoadStoredNodesAsync(ct);

        await RefreshEachAsync(nodes, ownership, ct);

        await BackfillOneIdentityAsync(nodes, ct);
    }

    private async Task RetryBootRaceReEmitAsync(CancellationToken ct)
    {
        if ((host.StoredNodesInterviewed && !host.ObservationIncomplete)
            || Volatile.Read(ref _bootRaceReEmitAttempts) >= MaxBootRaceReEmitRetries)
            return;

        Interlocked.Increment(ref _bootRaceReEmitAttempts);
        try
        {
            var walked = await host.ReEmitDiscoveryForStoredNodesAsync(
                host.SessionEpoch, ct, MatterPlugin.ReEmitScope.Unsettled);

            if (walked == 0)
                RefundBootRaceReEmitAttempt();
            host.DrainPendingReconnectReEmit(ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            LogStatePollReEmitRetryFailed(logger, ex, instanceId);
        }
    }

    private void RefundBootRaceReEmitAttempt()
    {
        int seen;
        do
        {
            seen = Volatile.Read(ref _bootRaceReEmitAttempts);
            if (seen <= 0) return;
        }
        while (Interlocked.CompareExchange(ref _bootRaceReEmitAttempts, seen - 1, seen) != seen);
    }

    private async Task<IReadOnlyList<StoredNode>> LoadStoredNodesAsync(CancellationToken ct)
    {
        try
        {
            return await host.SweepStoredNodesAsync(ct);
        }
        catch (Exception ex)
        {
            var nodes = host.LastSweptNodes();
            logger.LogWarning(ex,
                "[MatterPlugin:{InstanceId}] State poll: could not load the stored nodes; sweeping the "
                + "{NodeCount} node(s) the last successful read returned instead.",
                instanceId, nodes.Count);
            return nodes;
        }
    }

    private async Task RefreshEachAsync(
        IReadOnlyList<StoredNode> nodes, WorkloadSessionOwnership ownership, CancellationToken ct)
    {
        foreach (var node in nodes.OrderBy(node => host.KnownUnreachable(node.NodeId)))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await host.RefreshNodeStateAsync(node, ownership != WorkloadSessionOwnership.Unknown, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                LogStatePollRefreshFailed(logger, ex, instanceId, node.NodeId);
            }
        }
    }

    private async Task BackfillOneIdentityAsync(IReadOnlyList<StoredNode> nodes, CancellationToken ct)
    {
        var backfillTarget = nodes.FirstOrDefault(host.IsIdentityBackfillDue);
        if (backfillTarget is null)
            return;

        try
        {
            await host.BackfillIdentityIfUnresolvedAsync(backfillTarget, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            LogStatePollBackfillFailed(logger, ex, instanceId, backfillTarget.NodeId);
        }
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "[MatterPlugin:{InstanceId}] State poll: a fleet-wide discovery re-emit is walking every stored node; this tick reads none of them.")]
    private static partial void LogStatePollLeftToFleetSweep(ILogger logger, Guid instanceId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[MatterPlugin:{InstanceId}] State poll: the retry of the discovery re-emit failed.")]
    private static partial void LogStatePollReEmitRetryFailed(ILogger logger, Exception exception, Guid instanceId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[MatterPlugin:{InstanceId}] State poll: refresh failed for node {NodeId}.")]
    private static partial void LogStatePollRefreshFailed(ILogger logger, Exception exception, Guid instanceId, ulong nodeId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[MatterPlugin:{InstanceId}] State poll: identity backfill failed for node {NodeId}.")]
    private static partial void LogStatePollBackfillFailed(ILogger logger, Exception exception, Guid instanceId, ulong nodeId);
}
