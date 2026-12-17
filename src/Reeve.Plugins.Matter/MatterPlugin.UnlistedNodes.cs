using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Reeve.PluginAbstractions.Repairs;

namespace Reeve.Plugins.Matter;

public sealed partial class MatterPlugin
{
    internal const string UnlistedNodeIssueCode = "matter_node_unlisted_in_reeve";

    private readonly ConcurrentDictionary<ulong, DateTimeOffset> _unlistedNodes = new();

    private HashSet<ulong> _listedAtLastSettle = [];

    private bool IsRemovedOrUnlisted(ulong nodeId) =>
        _removedNodeIds.ContainsKey(nodeId) || _unlistedNodes.ContainsKey(nodeId);

    private static string UnlistedNodeIssueSubject(ulong nodeId) => NoDeviceIssueSubject(nodeId);

    private async Task SettleUnlistedNodesAsync(HashSet<ulong> present, CancellationToken ct)
    {
        var now = _timeProvider.GetUtcNow();
        foreach (var (nodeId, lastReportedAt) in _unlistedNodes)
            if (present.Contains(nodeId) || now - lastReportedAt > NodeReachabilityTtl)
                await ReleaseUnlistedNodeAsync(nodeId, ct).ConfigureAwait(false);

        foreach (var (nodeId, entry) in _nodeReachability)
        {
            if (present.Contains(nodeId) || _listedAtLastSettle.Contains(nodeId) || _removedNodeIds.ContainsKey(nodeId)
                || _unlistedNodes.ContainsKey(nodeId) || now - entry.ReceivedAt > NodeReachabilityTtl)
                continue;
            await AdoptUnlistedNodeAsync(nodeId, entry.ReceivedAt, ct).ConfigureAwait(false);
        }

        _listedAtLastSettle = present;
    }

    private async Task AdoptUnlistedNodeAsync(ulong nodeId, DateTimeOffset lastReportedAt, CancellationToken ct)
    {
        if (!_unlistedNodes.TryAdd(nodeId, lastReportedAt)) return;
        MarkSessionHealthDirty();
        _logger.LogWarning(
            "[MatterPlugin:{InstanceId}] The adapter holds node {NodeId}, which Reeve does not list. Its reachability "
            + "reports are ignored until the node is removed with Remove device (Node ID not listed) or enrolled.",
            _instanceId, nodeId);
        try
        {
            await _host.IssueRegistry.RaiseIssueAsync(
                new IssueReport
                {
                    Code = UnlistedNodeIssueCode,
                    Severity = IssueSeverity.Warning,
                    Subject = UnlistedNodeIssueSubject(nodeId),
                    Message = $"The Matter adapter holds node {nodeId}, which Reeve does not list.",
                    FixHint = $"Node {nodeId} is on the Matter fabric but is not one of Reeve's devices, so it has no "
                        + "device here and its state is not followed. It is left over from a removal that did not "
                        + "reach the adapter.\n\n"
                        + $"To remove it, open Remove device, enter {nodeId} in \"Node ID not listed\" and run the "
                        + "action. The adapter then decommissions the node and this issue clears.",
                }, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
        {
            _logger.LogWarning(ex,
                "[MatterPlugin:{InstanceId}] Could not raise the '{Code}' issue for node {NodeId}.",
                _instanceId, UnlistedNodeIssueCode, nodeId);
        }
    }

    private async Task ReleaseUnlistedNodeAsync(ulong nodeId, CancellationToken ct)
    {
        if (!_unlistedNodes.TryRemove(nodeId, out _)) return;
        MarkSessionHealthDirty();
        try
        {
            await _host.IssueRegistry.ClearIssueAsync(UnlistedNodeIssueCode, UnlistedNodeIssueSubject(nodeId), ct)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
        {
            _logger.LogWarning(ex,
                "[MatterPlugin:{InstanceId}] Could not clear the '{Code}' issue for node {NodeId}.",
                _instanceId, UnlistedNodeIssueCode, nodeId);
        }
    }

    private void RecordUnlistedNodeReport(ulong nodeId, DateTimeOffset receivedAt)
    {
        if (_unlistedNodes.ContainsKey(nodeId)) _unlistedNodes[nodeId] = receivedAt;
    }
}
