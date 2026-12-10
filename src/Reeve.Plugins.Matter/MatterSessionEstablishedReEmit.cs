using Microsoft.Extensions.Logging;

namespace Reeve.Plugins.Matter;

internal interface IMatterStoredNodeReEmitter
{
    bool SessionReady { get; }

    int SessionEpoch { get; }

    bool StoredNodesInterviewed { get; }

    Task<int> ReEmitDiscoveryForStoredNodesAsync(int epoch, CancellationToken ct, MatterPlugin.ReEmitScope scope);
}

internal interface IMatterSessionReEmitHost : IMatterStoredNodeReEmitter
{
    bool NodesAwaitingFastRetry { get; }

    Task<bool> ShouldDriveFleetSweepAsync(CancellationToken ct);

    void ResumePendingReconnectReEmit(int epoch, CancellationToken ct);
}

internal sealed partial class MatterSessionEstablishedReEmit(
    IMatterSessionReEmitHost host,
    MatterReconnectReEmitIssue unsettledIssue,
    TimeProvider timeProvider,
    ILogger logger,
    Guid instanceId)
{
    internal const int MaxAttempts = 6;

    private static readonly TimeSpan BaseDelay = TimeSpan.FromMilliseconds(500);

    private static readonly TimeSpan MaxDelay = TimeSpan.FromSeconds(8);

    private static readonly EventId UnsettledEvent = new(3401, "MatterReconnectReEmitUnsettled");

#pragma warning disable CS0649
    private Func<int, CancellationToken, Task>? _backoffForTests;
#pragma warning restore CS0649

    public async Task RunAsync(int epoch, CancellationToken ct)
    {
        try
        {
            if (await StoppedBeforeTheBudgetRanOutAsync(epoch, ct).ConfigureAwait(false)) return;

            logger.LogWarning(UnsettledEvent,
                "[MatterPlugin:{InstanceId}] Session-established discovery re-emit did not durably settle every stored "
                + "node after {Attempts} attempts; the state-poll loop keeps retrying at its slower cadence for a limited number of passes.",
                instanceId, MaxAttempts);

            if (!ct.IsCancellationRequested && host.SessionReady && !host.StoredNodesInterviewed)
            {
                await unsettledIssue.RaiseAsync(ct).ConfigureAwait(false);
                if (host.StoredNodesInterviewed) await unsettledIssue.ClearAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            host.ResumePendingReconnectReEmit(epoch, ct);
        }
    }

    private async Task<bool> StoppedBeforeTheBudgetRanOutAsync(int epoch, CancellationToken ct)
    {
        for (var attempt = 0; attempt < MaxAttempts; attempt++)
        {
            if (!await StillDrivingAsync(epoch, ct).ConfigureAwait(false))
                return true;

            if (!await TryReEmitAsync(epoch, attempt, ct).ConfigureAwait(false))
                return true;

            if (host.StoredNodesInterviewed) return true;

            if (!host.NodesAwaitingFastRetry)
            {
                LogReEmitSettledEveryReachableNode(logger, instanceId);
                return true;
            }

            if (attempt + 1 >= MaxAttempts)
                break;

            if (!await TryBackOffAsync(attempt, ct).ConfigureAwait(false))
                return true;
        }

        return false;
    }

    private async Task<bool> StillDrivingAsync(int epoch, CancellationToken ct)
    {
        if (ct.IsCancellationRequested || !host.SessionReady || host.SessionEpoch != epoch)
            return false;

        return await host.ShouldDriveFleetSweepAsync(ct).ConfigureAwait(false);
    }

    private async Task<bool> TryReEmitAsync(int epoch, int attempt, CancellationToken ct)
    {
        try
        {
            await host.ReEmitDiscoveryForStoredNodesAsync(
                epoch, ct, attempt == 0 ? MatterPlugin.ReEmitScope.All : MatterPlugin.ReEmitScope.Retryable).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return false;
        }
        catch (MatterAdapterNotConnectedException ex)
        {
            LogReEmitAttemptNotConnected(logger, ex, instanceId, attempt + 1);
        }
        catch (Exception ex)
        {
            LogReEmitAttemptFailed(logger, ex, instanceId, attempt + 1);
        }

        return true;
    }

    private async Task<bool> TryBackOffAsync(int attempt, CancellationToken ct)
    {
        try
        {
            var backoff = _backoffForTests;
            if (backoff is not null)
                await backoff(attempt, ct).ConfigureAwait(false);
            else
                await Task.Delay(Delay(attempt), timeProvider, ct).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return false;
        }
    }

    private static TimeSpan Delay(int attempt)
    {
        var scaled = TimeSpan.FromTicks(BaseDelay.Ticks * (1L << Math.Min(attempt, 20)));
        return scaled < MaxDelay ? scaled : MaxDelay;
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "[MatterPlugin:{InstanceId}] Session-established re-emit attempt {Attempt} hit a not-connected adapter; backing off.")]
    private static partial void LogReEmitAttemptNotConnected(ILogger logger, Exception exception, Guid instanceId, int attempt);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[MatterPlugin:{InstanceId}] Session-established re-emit attempt {Attempt} failed; backing off.")]
    private static partial void LogReEmitAttemptFailed(ILogger logger, Exception exception, Guid instanceId, int attempt);

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterPlugin:{InstanceId}] Session-established discovery re-emit settled every reachable node; the rest are unreachable and are retried by the state poll on its unreachable backoff.")]
    private static partial void LogReEmitSettledEveryReachableNode(ILogger logger, Guid instanceId);
}
