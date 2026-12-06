using Microsoft.Extensions.Logging;
using Reeve.PluginAbstractions.Devices;

namespace Reeve.Plugins.Matter;

public sealed partial class MatterPlugin
{
    internal const string SourceRemovedReason = "source_removed";

    private static readonly TimeSpan SourceRemovalBudget = TimeSpan.FromSeconds(24);
    private static readonly TimeSpan SourceRemovalDecommissionBound = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan SourceRemovalAuditBound = TimeSpan.FromSeconds(3);

    public string? DescribeSourceRemoval(string sourceId) =>
        TryGetNodeIdFromSourceId(sourceId, out _)
            ? "If this is the device's last Matter source in Reeve, the device is also removed from Reeve's Matter "
              + "fabric and has to be paired again to come back."
            : null;

    public async Task OnSourcesRemovedAsync(DeviceSourcesRemovedNotice notice, CancellationToken cancellationToken)
    {
        var stillPresent = new HashSet<ulong>();
        foreach (var sourceId in notice.RemainingSourceIds)
            if (TryGetNodeIdFromSourceId(sourceId, out var kept)) stillPresent.Add(kept);

        var gone = new HashSet<ulong>();
        foreach (var sourceId in notice.RemovedSourceIds)
            if (TryGetNodeIdFromSourceId(sourceId, out var nodeId) && !stillPresent.Contains(nodeId)) gone.Add(nodeId);
        if (gone.Count == 0) return;

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(SourceRemovalBudget);
        await Task.WhenAll(gone.Select(nodeId => ReleaseNodeOfRemovedSourcesAsync(nodeId, notice.ActorUserId, budget.Token)))
            .ConfigureAwait(false);
    }

    private async Task ReleaseNodeOfRemovedSourcesAsync(ulong nodeId, Guid? actorUserId, CancellationToken ct)
    {
        DecommissionAttempt attempt;
        try
        {
            if (await _fabricStore.GetCurrentNodeAsync(nodeId, ct).ConfigureAwait(false) is null)
            {
                LogNodeAlreadyGone(_logger, _instanceId, nodeId);
                return;
            }

            attempt = await TryDecommissionAsync(nodeId, SourceRemovalDecommissionBound, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await KeepNodeOnFabricAsync(nodeId, actorUserId, adapterReachable: null, ex.GetType().Name, ex).ConfigureAwait(false);
            return;
        }

        if (!attempt.AdapterDroppedNode)
        {
            await KeepNodeOnFabricAsync(nodeId, actorUserId, attempt.AdapterReachable, attempt.Failure).ConfigureAwait(false);
            return;
        }

        try
        {
            await RemoveNodeLocallyAsync(nodeId, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "[MatterPlugin:{InstanceId}] Node {NodeId} left the adapter but is still in Reeve; remove the device again to clear it.",
                _instanceId, nodeId);
            return;
        }

        try
        {
            await _host.AuditSink.WriteAsync(
                "matter.node.removed",
                "MatterNode",
                actorUserId: actorUserId,
                metadata: new
                {
                    nodeId, reason = SourceRemovedReason, removedOnDevice = attempt.RemovedOnDevice,
                    decommConfirmed = attempt.Confirmed, instanceId = _instanceId,
                },
                cancellationToken: ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[MatterPlugin:{InstanceId}] Node {NodeId} was removed but the audit entry was not written.",
                _instanceId, nodeId);
        }
    }

    private async Task KeepNodeOnFabricAsync(
        ulong nodeId, Guid? actorUserId, bool? adapterReachable, string? failure, Exception? error = null)
    {
        _logger.LogWarning(error,
            "[MatterPlugin:{InstanceId}] Node {NodeId} stays on the fabric after its sources were removed in Reeve "
            + "(adapter reachable: {AdapterReachable}, failure: {Failure}); remove the device again to retry.",
            _instanceId, nodeId, adapterReachable, failure);
        try
        {
            using var bound = new CancellationTokenSource(SourceRemovalAuditBound);
            await _host.AuditSink.WriteAsync(
                "matter.node.stays_on_fabric",
                "MatterNode",
                actorUserId: actorUserId,
                metadata: new { nodeId, reason = SourceRemovedReason, adapterReachable, failure, instanceId = _instanceId },
                cancellationToken: bound.Token).ConfigureAwait(false);
        }
        catch (Exception auditError)
        {
            _logger.LogWarning(auditError, "[MatterPlugin:{InstanceId}] Could not audit that node {NodeId} stays on the fabric.",
                _instanceId, nodeId);
        }
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "[MatterPlugin:{InstanceId}] Node {NodeId} is already gone; nothing to release.")]
    private static partial void LogNodeAlreadyGone(ILogger logger, Guid instanceId, ulong nodeId);

}
