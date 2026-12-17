using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Reeve.PluginAbstractions;
using Reeve.PluginAbstractions.ObjectStorage;
using Reeve.PluginAbstractions.Repairs;

namespace Reeve.Plugins.Matter;

public sealed partial class MatterPlugin
{
    internal const string UnlistedNodeIssueCode = "matter_node_unlisted_in_reeve";

    private sealed class UnlistedNode
    {
        public DateTimeOffset? FirstOmittedAt;
    }

    private readonly ConcurrentDictionary<ulong, UnlistedNode> _unlistedNodes = new();
    private readonly ConcurrentDictionary<ulong, byte> _unlistedIssueOpen = new();
    private readonly ConcurrentDictionary<ulong, byte> _unlistedClearPending = new();
    private readonly ConcurrentDictionary<ulong, byte> _enrollingNodeIds = new();
    private readonly Lock _unlistedFrameGate = new();
    private HashSet<ulong> _listedAtLastSettle = [];
    private Dictionary<ulong, DateTimeOffset> _unlistedCandidates = [];
    internal static readonly TimeSpan UnlistedCandidateAge = TimeSpan.FromSeconds(90);
    private bool _unlistedLedgerLoaded;
    private DateTimeOffset _lastReachabilityFrameAt;

    private string UnlistedIssueLedgerKey => $"reeve/matter-unlisted-issues/{_instanceId:D}";

    private bool IsRemovedOrUnlisted(ulong nodeId) =>
        _removedNodeIds.ContainsKey(nodeId) || _unlistedNodes.ContainsKey(nodeId);

    private static string UnlistedNodeIssueSubject(ulong nodeId) => NoDeviceIssueSubject(nodeId);

    internal async Task<StoredNode> EnrollNodeAsync(StoredNode node, CancellationToken ct)
    {
        _enrollingNodeIds[node.NodeId] = 0;
        try
        {
            node = await ResolveIdentityAndDedupeAsync(node, ct, isFreshlyCommissioned: true).ConfigureAwait(false);
            _removedNodeIds.TryRemove(node.NodeId, out _);
            await ReleaseUnlistedNodeAsync(node.NodeId, ct).ConfigureAwait(false);
            await _fabricStore.SaveNodeAsync(node, ct).ConfigureAwait(false);
            return node;
        }
        finally
        {
            _enrollingNodeIds.TryRemove(node.NodeId, out _);
        }
    }

    private void ObserveReachabilityFrameForUnlistedNodes(
        IReadOnlyList<Reeve.Matter.Protocol.MatterNodeReachability> reported, DateTimeOffset receivedAt)
    {
        lock (_unlistedFrameGate)
        {
            var afterOutage = _lastReachabilityFrameAt != default && receivedAt - _lastReachabilityFrameAt > NodeReachabilityTtl;
            _lastReachabilityFrameAt = receivedAt;
            if (_unlistedNodes.IsEmpty) return;
            var reportedIds = reported.Select(r => r.NodeId).ToHashSet();
            foreach (var (nodeId, entry) in _unlistedNodes)
            {
                if (reportedIds.Contains(nodeId)) entry.FirstOmittedAt = null;
                else if (afterOutage) entry.FirstOmittedAt = receivedAt;
                else entry.FirstOmittedAt ??= receivedAt;
            }
        }
    }

    private bool OmittedFromReportsForTheTtl(UnlistedNode entry)
    {
        lock (_unlistedFrameGate)
            return entry.FirstOmittedAt is { } since && _lastReachabilityFrameAt - since >= NodeReachabilityTtl;
    }

    private void ForgetUnlistedSweepHistory()
    {
        _unlistedCandidates = [];
        _listedAtLastSettle = [];
    }

    private async Task SettleUnlistedNodesAsync(HashSet<ulong> present, CancellationToken ct)
    {
        await LoadUnlistedLedgerAsync(ct).ConfigureAwait(false);
        foreach (var (nodeId, entry) in _unlistedNodes)
            if (present.Contains(nodeId) || OmittedFromReportsForTheTtl(entry))
                await ReleaseUnlistedNodeAsync(nodeId, ct).ConfigureAwait(false);

        foreach (var (nodeId, _) in _unlistedClearPending)
            if (_unlistedNodes.ContainsKey(nodeId)) _unlistedClearPending.TryRemove(nodeId, out _);
            else await ReleaseUnlistedNodeAsync(nodeId, ct).ConfigureAwait(false);

        foreach (var (nodeId, _) in _unlistedNodes)
            if (!_unlistedIssueOpen.ContainsKey(nodeId))
                await RaiseUnlistedIssueAsync(nodeId, ct).ConfigureAwait(false);

        var now = _timeProvider.GetUtcNow();
        var candidates = new Dictionary<ulong, DateTimeOffset>();
        foreach (var (nodeId, entry) in _nodeReachability)
        {
            if (present.Contains(nodeId) || _listedAtLastSettle.Contains(nodeId) || IsRemovedOrUnlisted(nodeId)
                || _enrollingNodeIds.ContainsKey(nodeId) || now - entry.ReceivedAt > NodeReachabilityTtl)
                continue;
            if (!_unlistedCandidates.TryGetValue(nodeId, out var firstSeenAt)) candidates[nodeId] = now;
            else if (now - firstSeenAt >= UnlistedCandidateAge) await AdoptUnlistedNodeAsync(nodeId, ct).ConfigureAwait(false);
            else candidates[nodeId] = firstSeenAt;
        }

        _unlistedCandidates = candidates;
        _listedAtLastSettle = present;
    }

    private async Task AdoptUnlistedNodeAsync(ulong nodeId, CancellationToken ct)
    {
        if (!_unlistedNodes.TryAdd(nodeId, new UnlistedNode())) return;
        MarkSessionHealthDirty();
        _logger.LogWarning(
            "[MatterPlugin:{InstanceId}] The adapter holds node {NodeId}, which Reeve does not list. Its reachability "
            + "reports are ignored until the node is removed with Remove device (Node ID not listed) or enrolled.",
            _instanceId, nodeId);
        await RaiseUnlistedIssueAsync(nodeId, ct).ConfigureAwait(false);
    }

    private async Task RaiseUnlistedIssueAsync(ulong nodeId, CancellationToken ct)
    {
        try
        {
            await ChangeUnlistedLedgerAsync(nodeId, add: true, ct).ConfigureAwait(false);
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
            _unlistedIssueOpen[nodeId] = 0;
            if (!_unlistedNodes.ContainsKey(nodeId)) await ReleaseUnlistedNodeAsync(nodeId, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
        {
            _logger.LogWarning(ex,
                "[MatterPlugin:{InstanceId}] Could not raise the '{Code}' issue for node {NodeId}; the next sweep tries again.",
                _instanceId, UnlistedNodeIssueCode, nodeId);
        }
    }

    private async Task ReleaseUnlistedNodeAsync(ulong nodeId, CancellationToken ct)
    {
        if (_unlistedNodes.TryRemove(nodeId, out _)) MarkSessionHealthDirty();
        _unlistedIssueOpen.TryRemove(nodeId, out _);
        try
        {
            await _host.IssueRegistry.ClearIssueAsync(UnlistedNodeIssueCode, UnlistedNodeIssueSubject(nodeId), ct)
                .ConfigureAwait(false);
            await ChangeUnlistedLedgerAsync(nodeId, add: false, ct).ConfigureAwait(false);
            _unlistedClearPending.TryRemove(nodeId, out _);
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
        {
            _unlistedClearPending[nodeId] = 0;
            _logger.LogWarning(ex,
                "[MatterPlugin:{InstanceId}] Could not clear the '{Code}' issue for node {NodeId}; the next sweep tries again.",
                _instanceId, UnlistedNodeIssueCode, nodeId);
        }
    }

    private async Task LoadUnlistedLedgerAsync(CancellationToken ct)
    {
        if (_unlistedLedgerLoaded) return;
        try
        {
            foreach (var nodeId in await ReadUnlistedLedgerAsync(ct).ConfigureAwait(false))
                if (_unlistedNodes.TryAdd(nodeId, new UnlistedNode())) MarkSessionHealthDirty();

            _unlistedLedgerLoaded = true;
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
        {
            _logger.LogWarning(ex,
                "[MatterPlugin:{InstanceId}] Could not read the unlisted-node issue ledger; the next sweep tries again.",
                _instanceId);
        }
    }

    private async Task<HashSet<ulong>> ReadUnlistedLedgerAsync(CancellationToken ct)
    {
        var storage = _host.TryGet<IObjectStorageAccess>()?.Storage;
        var bytes = storage is null ? null : await storage.GetBytesAsync(UnlistedIssueLedgerKey, ct).ConfigureAwait(false);
        if (bytes is null) return [];
        try
        {
            return JsonSerializer.Deserialize(bytes, MatterPluginWireJson.Default.HashSetUInt64) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private async Task ChangeUnlistedLedgerAsync(ulong nodeId, bool add, CancellationToken ct)
    {
        var storage = _host.TryGet<IObjectStorageAccess>()?.Storage;
        if (storage is null) return;
        var subjects = await ReadUnlistedLedgerAsync(ct).ConfigureAwait(false);
        if (add ? !subjects.Add(nodeId) : !subjects.Remove(nodeId)) return;
        await storage.PutBytesAsync(UnlistedIssueLedgerKey,
            JsonSerializer.SerializeToUtf8Bytes(subjects, MatterPluginWireJson.Default.HashSetUInt64),
            new PutOptions(Sensitive: false), ct).ConfigureAwait(false);
    }
}
