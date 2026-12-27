using System.Collections.Concurrent;

namespace Reeve.Plugins.Matter;

public sealed partial class MatterPlugin
{
    private readonly ConcurrentDictionary<ulong, StoredDial[]> _nodeDials = new();
    private readonly ConcurrentDictionary<ulong, byte> _nodesLackingDials = new();
    private readonly ConcurrentDictionary<ulong, DateTimeOffset> _dialStoreVerifiedAt = new();
    private readonly ConcurrentDictionary<ulong, DateTimeOffset> _dialStoreRetryAt = new();
    private readonly ConcurrentDictionary<ulong, int> _dialWalkEpochs = new();

    private static bool LacksDialRoles(StoredNode node) =>
        node.Dials is null && node.FoldedButtonEndpoints is { Length: > 0 } buttons
        && (buttons.Length >= MatterDials.SwitchEndpointsPerDial || node.WalkComplete == false);

    private async Task<DialRotation?> ResolveDialRotationAsync(ulong nodeId, ushort endpointId, CancellationToken ct)
    {
        await EnsureStoredFoldAsync(
            nodeId, current: false, _dialStoreVerifiedAt, _dialStoreRetryAt, StripStoreRetryAfter, SyncStoredDials,
            "dials", ct);
        return _nodeDials.TryGetValue(nodeId, out var dials) && dials.Length > 0
            ? MatterDials.RotationAt(dials, await ResolveFoldedButtonOrdinalsAsync(nodeId, ct), endpointId)
            : null;
    }

    private void SyncStoredDials(StoredNode current)
    {
        if (current.Dials is { } dials)
        {
            CommitDials(current.NodeId, dials);
            if (dials.Length > 0) RehydrateFoldedButtonOrdinals(current);
            return;
        }

        if (!_nodeDials.ContainsKey(current.NodeId) && LacksDialRoles(current))
            _nodesLackingDials[current.NodeId] = 0;
        else
            _nodesLackingDials.TryRemove(current.NodeId, out _);
        _dialStoreVerifiedAt[current.NodeId] = _timeProvider.GetUtcNow();
    }

    private void CommitDials(ulong nodeId, StoredDial[]? dials)
    {
        if (dials is null)
        {
            _dialStoreVerifiedAt.TryRemove(nodeId, out _);
            return;
        }

        _nodeDials[nodeId] = dials;
        _nodesLackingDials.TryRemove(nodeId, out _);
        _dialStoreVerifiedAt[nodeId] = _timeProvider.GetUtcNow();
    }

    private void WalkForMissingDialRoles(ulong nodeId)
    {
        if (!_nodesLackingDials.ContainsKey(nodeId)) return;

        var epoch = Volatile.Read(ref _sessionEpoch);
        if (_dialWalkEpochs.TryGetValue(nodeId, out var askedIn) && askedIn == epoch) return;

        _dialWalkEpochs[nodeId] = epoch;
        ScheduleReinterview(nodeId);
    }

    private void ForgetDials(ulong nodeId)
    {
        _nodeDials.TryRemove(nodeId, out _);
        _nodesLackingDials.TryRemove(nodeId, out _);
        _dialStoreVerifiedAt.TryRemove(nodeId, out _);
        _dialStoreRetryAt.TryRemove(nodeId, out _);
    }
}
