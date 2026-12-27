using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Reeve.Contracts.Devices.Canonical;
using Reeve.Matter.Protocol;

namespace Reeve.Plugins.Matter;

public sealed partial class MatterPlugin
{
    private readonly ConcurrentDictionary<ulong, StoredDial[]> _nodeDials = new();
    private readonly ConcurrentDictionary<ulong, byte> _nodesLackingDials = new();
    private readonly ConcurrentDictionary<ulong, DateTimeOffset> _dialStoreVerifiedAt = new();
    private readonly ConcurrentDictionary<ulong, DateTimeOffset> _dialStoreRetryAt = new();
    private readonly ConcurrentDictionary<ulong, DateTimeOffset> _dialWalkAskedAt = new();
    private readonly ConcurrentDictionary<ulong, Task> _dialWalks = new();
    private readonly ConcurrentDictionary<ulong, byte> _unsavedDialUses = new();
    private static readonly TimeSpan DialWalkRetryAfter = TimeSpan.FromMinutes(1);

    private static bool LacksDialRoles(StoredNode node) =>
        node.Dials is null && node.FoldedButtonEndpoints is { Length: > 0 } buttons
        && (buttons.Length >= MatterDials.SwitchEndpointsPerDial || node.WalkComplete == false);

    private async Task<DialRotation?> ResolveDialRotationAsync(ulong nodeId, ushort endpointId, CancellationToken ct)
    {
        await LoadDialsAsync(nodeId, ct);
        return _nodeDials.TryGetValue(nodeId, out var dials) && dials.Length > 0
            ? MatterDials.RotationAt(dials, await ResolveFoldedButtonOrdinalsAsync(nodeId, ct), endpointId)
            : null;
    }

    private void SyncStoredDials(StoredNode current)
    {
        if (current.Dials is { } dials)
        {
            CommitDials(current.NodeId, dials);
            SyncLastUsedDial(current);
            if (dials.Length > 0) RehydrateFoldedButtonOrdinals(current);
            return;
        }

        if (_nodeDials.ContainsKey(current.NodeId) || LacksDialRoles(current))
            _nodesLackingDials[current.NodeId] = 0;
        else
            _nodesLackingDials.TryRemove(current.NodeId, out _);
        _dialStoreVerifiedAt[current.NodeId] = _timeProvider.GetUtcNow();
    }

    private void CommitDials(ulong nodeId, StoredDial[]? dials, bool stored = true)
    {
        if (dials is null)
        {
            _dialStoreVerifiedAt.TryRemove(nodeId, out _);
            return;
        }

        _nodeDials[nodeId] = dials;
        if (_lastUsedDials.TryGetValue(nodeId, out var push) && MatterDials.PositionOf(dials, push) is null)
            _lastUsedDials.TryRemove(nodeId, out _);
        if (stored) _nodesLackingDials.TryRemove(nodeId, out _);
        else _nodesLackingDials[nodeId] = 0;
        _dialStoreVerifiedAt[nodeId] = _timeProvider.GetUtcNow();
    }

    private void WalkForMissingDialRoles(ulong nodeId)
    {
        if (!_nodesLackingDials.ContainsKey(nodeId) || DialWalkRunning(nodeId) || !ClaimDialWalk(nodeId)) return;

        _dialWalks[nodeId] = StartReinterview(nodeId);
    }

    private bool DialWalkRunning(ulong nodeId) => _dialWalks.TryGetValue(nodeId, out var walk) && !walk.IsCompleted;

    private bool ClaimDialWalk(ulong nodeId)
    {
        var now = _timeProvider.GetUtcNow();
        return _dialWalkAskedAt.TryAdd(nodeId, now)
            || (_dialWalkAskedAt.TryGetValue(nodeId, out var askedAt) && now - askedAt >= DialWalkRetryAfter
                && _dialWalkAskedAt.TryUpdate(nodeId, now, askedAt));
    }

    private async Task<bool> RememberDialUseAsync(
        MatterClusterEventReceived evt, ClusterEventApplication applied, CancellationToken ct)
    {
        if (!applied.SwitchEventIsNew || evt.EventId != SwitchEventInitialPress) return false;

        await LoadDialsAsync(evt.NodeId, ct);
        if (!_nodeDials.TryGetValue(evt.NodeId, out var dials)
            || MatterDials.PushOfDialAt(dials, evt.EndpointId) is not { } push
            || (_lastUsedDials.TryGetValue(evt.NodeId, out var last) && last == push))
            return false;

        _lastUsedDials[evt.NodeId] = push;
        _dialStoreVerifiedAt[evt.NodeId] = _timeProvider.GetUtcNow();
        return true;
    }

    private Task<bool> LoadDialsAsync(ulong nodeId, CancellationToken ct) =>
        EnsureStoredFoldAsync(
            nodeId, current: false, _dialStoreVerifiedAt, _dialStoreRetryAt, StripStoreRetryAfter, SyncStoredDials,
            "dials", ct);

    private void SeedLastUsedDial(StoredNode node)
    {
        if (!_lastUsedDials.ContainsKey(node.NodeId)) SyncLastUsedDial(node);
    }

    private void SyncLastUsedDial(StoredNode current)
    {
        if (current.LastUsedDial is { } push && !_unsavedDialUses.ContainsKey(current.NodeId)
            && (!_lastUsedDials.TryGetValue(current.NodeId, out var last) || last != push))
            _lastUsedDials[current.NodeId] = push;
    }

    private async Task PublishDialUseAsync(ulong nodeId, CancellationToken ct)
    {
        await SaveLastUsedDialAsync(nodeId, ct);
        var source = DeviceSourceId(nodeId, RootEndpointId);
        if (!_deviceTypeIds.ContainsKey(source)) return;

        var deviceId = await ResolveDeviceIdAsync(nodeId, ct);
        await EmitTypedStateAsync(source, deviceId, FriendlyNameFor(source, nodeId), rawVendorPayload: null, ct);
    }

    private async Task SaveLastUsedDialAsync(ulong nodeId, CancellationToken ct)
    {
        if (!_lastUsedDials.TryGetValue(nodeId, out var push)) return;

        try
        {
            await _fabricStore.UpdateNodeAsync(
                nodeId, stored => stored.LastUsedDial == push ? null : stored with { LastUsedDial = push }, ct: ct);
            _unsavedDialUses.TryRemove(nodeId, out _);
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
        {
            _unsavedDialUses[nodeId] = 0;
            _logger.LogWarning(ex,
                "[MatterPlugin:{InstanceId}] Could not store the last used dial of node {NodeId}.", _instanceId, nodeId);
        }
    }

    private async Task<CanonicalDevice> WithLastUsedDialAsync(string sourceId, CanonicalDevice device, CancellationToken ct)
    {
        if (device is not SceneControllerDevice controller
            || !TryParseDeviceAddress(sourceId, out var nodeId, out var endpointId) || endpointId != RootEndpointId)
            return device;

        await LoadDialsAsync(nodeId, ct);
        return controller with { LastUsedDial = LastUsedDialOf(nodeId) };
    }

    private int? LastUsedDialOf(ulong nodeId) =>
        _lastUsedDials.TryGetValue(nodeId, out var push) && _nodeDials.TryGetValue(nodeId, out var dials)
            ? MatterDials.PositionOf(dials, push)
            : null;

    private void ForgetDials(ulong nodeId)
    {
        _lastUsedDials.TryRemove(nodeId, out _);
        _unsavedDialUses.TryRemove(nodeId, out _);
        _dialWalks.TryRemove(nodeId, out _);
        _nodeDials.TryRemove(nodeId, out _);
        _nodesLackingDials.TryRemove(nodeId, out _);
        _dialStoreVerifiedAt.TryRemove(nodeId, out _);
        _dialStoreRetryAt.TryRemove(nodeId, out _);
    }
}
