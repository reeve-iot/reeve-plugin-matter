using Microsoft.Extensions.Logging;

namespace Reeve.Plugins.Matter;

public sealed partial class MatterPlugin
{
    internal readonly record struct BatterySource(ushort EndpointId, string PowerSourceJson)
    {
        public bool IsRoot => EndpointId == RootEndpointId;
    }

    internal readonly record struct BatteryCandidate(ushort EndpointId, bool HasOwnPowerSource);

    internal static bool IsPowerSourceEndpoint(IReadOnlyList<uint> deviceTypes, IEnumerable<uint> mappedClusters)
    {
        var clusters = mappedClusters.Where(id => id != MatterClusterMapper.ClusterDescriptor).ToList();
        return MatterClusterMapper.IsPowerSourceDeviceTypeList(deviceTypes)
            && clusters.Contains(MatterClusterMapper.ClusterPowerSource)
            && clusters.All(id => id == MatterClusterMapper.ClusterPowerSource);
    }

    private static bool NodeLooksLikeBridge(StoredNode node, IReadOnlyCollection<StoredEndpointInterview> interviews) =>
        (node.EndpointStructure ?? []).Any(e => e.DeviceTypes.Contains(MatterClusterMapper.DeviceTypeAggregator))
        || interviews.Any(iv => iv.BridgedName is not null
            || iv.DeviceTypes.Contains(MatterClusterMapper.DeviceTypeAggregator)
            || iv.DeviceTypes.Contains(MatterClusterMapper.DeviceTypeBridgedNode)
            || iv.ServerList.Contains(MatterClusterMapper.ClusterBridgedDeviceBasicInformation));

    internal static IReadOnlyList<StoredEndpointInterview> PowerSourceInterviews(
        StoredNode node, IEnumerable<StoredEndpointInterview> interviews)
    {
        var all = interviews.ToList();
        return NodeLooksLikeBridge(node, all)
            ? []
            : all.Where(iv => iv.EndpointId != RootEndpointId
                && IsPowerSourceEndpoint(iv.DeviceTypes, iv.ServerList.Where(MatterClusterMapper.IsMappedCluster)))
                .OrderBy(iv => iv.EndpointId).ToList();
    }

    internal static IReadOnlyList<StoredEndpointInterview> ApplicationInterviews(
        StoredNode node, IEnumerable<StoredEndpointInterview> interviews)
    {
        var all = interviews.ToList();
        var powerSources = PowerSourceInterviews(node, all).Select(iv => iv.EndpointId).ToHashSet();
        return all.Where(iv => iv.EndpointId != RootEndpointId && !powerSources.Contains(iv.EndpointId)).ToList();
    }

    internal static BatterySource? ChooseBatterySource(IEnumerable<BatterySource> sources) =>
        sources
            .OrderBy(s => MatterClusterMapper.ParsePowerSourceOrder(s.PowerSourceJson))
            .ThenBy(s => s.EndpointId)
            .Cast<BatterySource?>()
            .FirstOrDefault();

    internal static HashSet<ushort> BatteryTargetEndpoints(
        BatterySource source, IReadOnlyCollection<BatteryCandidate> applicationEndpoints)
    {
        var targets = applicationEndpoints.Where(e => !e.HasOwnPowerSource).Select(e => e.EndpointId);
        if (!source.IsRoot)
        {
            var named = MatterClusterMapper.ParsePowerSourceEndpointList(source.PowerSourceJson)
                .Where(id => id != source.EndpointId && id != RootEndpointId)
                .ToHashSet();
            if (named.Count > 0) targets = targets.Where(id => named.Contains(id));
        }

        return targets.ToHashSet();
    }

    private void SetBatteryTargets(ulong nodeId, IReadOnlyList<string> targets, ushort sourceEndpoint = RootEndpointId)
    {
        _nodeBatteryTargets[nodeId] = targets;
        _nodesAwaitingBatterySource.TryRemove(nodeId, out _);
        _nodesWithoutBatteryTarget.TryRemove(nodeId, out _);
        if (sourceEndpoint == RootEndpointId)
            _nodeBatterySourceEndpoints.TryRemove(nodeId, out _);
        else
            _nodeBatterySourceEndpoints[nodeId] = sourceEndpoint;
    }

    private void ClearBatteryTargets(ulong nodeId)
    {
        _nodeBatteryTargets.TryRemove(nodeId, out _);
        _nodesAwaitingBatterySource.TryRemove(nodeId, out _);
        _nodesWithoutBatteryTarget.TryRemove(nodeId, out _);
        _nodeBatterySourceEndpoints.TryRemove(nodeId, out _);
    }

    private ushort BatterySourceEndpointOf(ulong nodeId) =>
        _nodeBatterySourceEndpoints.TryGetValue(nodeId, out var endpoint) ? endpoint : RootEndpointId;

    private static IReadOnlyList<StoredEndpointInterview> BatterySourceInterviewsOf(
        StoredNode node, IReadOnlyCollection<StoredEndpointInterview> interviews) =>
        interviews
            .Where(iv => iv.EndpointId == RootEndpointId && iv.ServerList.Contains(MatterClusterMapper.ClusterPowerSource))
            .Concat(PowerSourceInterviews(node, interviews))
            .ToList();

    private readonly record struct UtilityBatteryRead(BatterySource? Source, bool Answered);

    private async Task<UtilityBatteryRead> ReadUtilityBatterySourceAsync(
        ulong nodeId, StoredEndpointInterview interview, CancellationToken ct)
    {
        var json = await ReadClusterOrNullAsync(nodeId, interview.EndpointId, MatterClusterMapper.ClusterPowerSource, ct);
        var source = MatterClusterMapper.PowerSourceHasBattery(json) ? new BatterySource(interview.EndpointId, json!) : (BatterySource?)null;
        return new UtilityBatteryRead(source, MatterClusterMapper.HasAnyAttribute(json));
    }

    private void RepointRememberedBatterySource(StoredNode node, IReadOnlyList<StoredEndpointInterview> sourceInterviews)
    {
        if (sourceInterviews is not [{ EndpointId: not RootEndpointId } only]
            || BatterySourceEndpointOf(node.NodeId) != RootEndpointId
            || !_nodeBatteryTargets.TryGetValue(node.NodeId, out var targets))
            return;

        SetBatteryTargets(node.NodeId, targets, only.EndpointId);
    }

    private async Task DropPowerSourceEndpointsFromApplicationEndpointsAsync(
        StoredNode node, IEnumerable<StoredEndpointInterview> interviews, CancellationToken ct)
    {
        var powerSources = PowerSourceInterviews(node, interviews).Select(iv => iv.EndpointId).ToHashSet();
        if (powerSources.Count == 0 || node.Endpoints?.Any(powerSources.Contains) != true) return;

        try
        {
            await _fabricStore.UpdateNodeAsync(node.NodeId, stored => stored with
            {
                Endpoints = stored.Endpoints?.Where(ep => !powerSources.Contains(ep)).ToArray(),
                EndpointStructure = stored.EndpointStructure?
                    .Select(row => powerSources.Contains(row.EndpointId) && row.Outcome == MatterEndpointOutcomes.Device
                        ? row with { Outcome = MatterEndpointOutcomes.PowerSource }
                        : row)
                    .ToArray(),
            }, createIfNeverHere: node, ct: ct);
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
        {
            _logger.LogWarning(ex,
                "[MatterPlugin:{InstanceId}] Could not persist the endpoint list of node {NodeId} without its power source endpoint.",
                _instanceId, node.NodeId);
        }
    }

    internal async Task RetirePowerSourceEndpointDeviceAsync(string sourceId, CancellationToken ct)
    {
        if (DescribingOnly) return;
        await _host.DeviceEvents.DeviceRemovedAsync(sourceId, ct);
        _stateAccumulator.Remove(sourceId);
        _lastEmitted.TryRemove(sourceId, out _);
        _deviceFriendlyNames.TryRemove(sourceId, out _);
        _deviceTypeIds.TryRemove(sourceId, out _);
        _knownClassifiedSources.TryRemove(sourceId, out _);
        ForgetRoomPublication(sourceId);
    }

    private async Task RetirePowerSourceEndpointDevicesAsync(
        StoredNode node, IEnumerable<StoredEndpointInterview> interviews, CancellationToken ct)
    {
        var nodeId = node.NodeId;
        foreach (var interview in PowerSourceInterviews(node, interviews))
        {
            var sourceId = DeviceSourceId(nodeId, interview.EndpointId);
            if (_stateAccumulator.HasClusters(sourceId))
                await RetirePowerSourceEndpointDeviceAsync(sourceId, ct);
        }
    }
}
