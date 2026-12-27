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
    private readonly ConcurrentDictionary<ulong, int> _savedDialUses = new();
    private readonly ConcurrentDictionary<ulong, DateTimeOffset> _dialSaveRetryAt = new();
    private readonly ConcurrentDictionary<ulong, Task> _dialSaves = new();
    private volatile Task _lastDialSaveTask = Task.CompletedTask;
    private static readonly TimeSpan DialWalkRetryAfter = TimeSpan.FromMinutes(1);

    private enum DialUse { None, Repeated, Changed }

    internal Task LastDialSaveTask => _lastDialSaveTask;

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
        SyncLastUsedDial(current);
        if (current.Dials is { } dials)
        {
            CommitDials(current.NodeId, dials);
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
        if (_lastUsedDials.TryGetValue(nodeId, out var position) && position > dials.Length)
            _lastUsedDials.TryRemove(nodeId, out _);
        if (stored) _nodesLackingDials.TryRemove(nodeId, out _);
        else _nodesLackingDials[nodeId] = 0;
        _dialStoreVerifiedAt[nodeId] = _timeProvider.GetUtcNow();
    }

    private void WalkForMissingDialRoles(ulong nodeId)
    {
        if (!_nodesLackingDials.ContainsKey(nodeId) || DialWalkRunning(nodeId) || !ClaimDialWalk(nodeId)) return;

        LogWalkingForDialRoles(_logger, _instanceId, nodeId);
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

    private async Task<DialUse> RememberDialUseAsync(
        MatterClusterEventReceived evt, ClusterEventApplication applied, CancellationToken ct)
    {
        if (!applied.SwitchEventIsNew || evt.EventId != SwitchEventInitialPress) return DialUse.None;

        await LoadDialsAsync(evt.NodeId, ct);
        if (!_nodeDials.TryGetValue(evt.NodeId, out var dials)
            || MatterDials.PositionAt(dials, evt.EndpointId) is not { } position)
            return DialUse.None;
        if (_lastUsedDials.TryGetValue(evt.NodeId, out var last) && last == position) return DialUse.Repeated;

        _lastUsedDials[evt.NodeId] = position;
        return DialUse.Changed;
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
        var known = _lastUsedDials.TryGetValue(current.NodeId, out var remembered);
        var read = _savedDialUses.TryGetValue(current.NodeId, out var saved);
        if (current.LastUsedDial is not { } stored)
        {
            _savedDialUses.TryRemove(current.NodeId, out _);
            return;
        }

        _savedDialUses[current.NodeId] = stored;
        if (!known || !read || remembered == saved) Remember(current.NodeId, stored);
    }

    private void Remember(ulong nodeId, int position)
    {
        if (!_lastUsedDials.TryGetValue(nodeId, out var last) || last != position) _lastUsedDials[nodeId] = position;
    }

    private async Task PublishDialUseAsync(ulong nodeId, CancellationToken ct)
    {
        var source = DeviceSourceId(nodeId, RootEndpointId);
        if (!_deviceTypeIds.ContainsKey(source)) return;

        try
        {
            var deviceId = await ResolveDeviceIdAsync(nodeId, ct);
            await EmitTypedStateAsync(source, deviceId, FriendlyNameFor(source, nodeId), rawVendorPayload: null, ct);
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
        {
            _logger.LogWarning(ex,
                "[MatterPlugin:{InstanceId}] Could not publish the last used dial of node {NodeId}.", _instanceId, nodeId);
        }
    }

    private void StartDialSave(ulong nodeId)
    {
        if (!HasUnsavedDialUse(nodeId, out _)
            || (_dialSaveRetryAt.TryGetValue(nodeId, out var notBefore) && _timeProvider.GetUtcNow() < notBefore)
            || (_dialSaves.TryGetValue(nodeId, out var running) && !running.IsCompleted))
            return;

        var ct = _lifetimeCts.Token;
        _dialSaves[nodeId] = _lastDialSaveTask = Task.Run(() => SaveDialUsesAsync(nodeId, ct), CancellationToken.None);
    }

    private bool HasUnsavedDialUse(ulong nodeId, out int position) =>
        _lastUsedDials.TryGetValue(nodeId, out position)
        && (!_savedDialUses.TryGetValue(nodeId, out var saved) || saved != position);

    private async Task SaveDialUsesAsync(ulong nodeId, CancellationToken ct)
    {
        try
        {
            while (HasUnsavedDialUse(nodeId, out var position))
            {
                await _fabricStore.UpdateNodeAsync(
                    nodeId,
                    stored => stored.LastUsedDial == position ? null : stored with { LastUsedDial = position },
                    ct: ct);
                _savedDialUses[nodeId] = position;
            }
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
        {
            _dialSaveRetryAt[nodeId] = _timeProvider.GetUtcNow() + StripStoreRetryAfter;
            _logger.LogWarning(ex,
                "[MatterPlugin:{InstanceId}] Could not store the last used dial of node {NodeId}.", _instanceId, nodeId);
        }
    }

    private async Task<CanonicalDevice> WithLastUsedDialAsync(string sourceId, CanonicalDevice device, CancellationToken ct)
    {
        if (device is not SceneControllerDevice controller
            || !TryParseDeviceAddress(sourceId, out var nodeId, out var endpointId) || endpointId != RootEndpointId)
            return device;

        if (!_lastUsedDials.ContainsKey(nodeId)) await LoadDialsAsync(nodeId, ct);
        return controller with
        {
            LastUsedDial = _lastUsedDials.TryGetValue(nodeId, out var position) ? position : null,
        };
    }

    private void ForgetDials(ulong nodeId)
    {
        _lastUsedDials.TryRemove(nodeId, out _);
        _savedDialUses.TryRemove(nodeId, out _);
        _dialSaveRetryAt.TryRemove(nodeId, out _);
        _dialSaves.TryRemove(nodeId, out _);
        _dialWalks.TryRemove(nodeId, out _);
        _nodeDials.TryRemove(nodeId, out _);
        _nodesLackingDials.TryRemove(nodeId, out _);
        _dialStoreVerifiedAt.TryRemove(nodeId, out _);
        _dialStoreRetryAt.TryRemove(nodeId, out _);
    }
}
