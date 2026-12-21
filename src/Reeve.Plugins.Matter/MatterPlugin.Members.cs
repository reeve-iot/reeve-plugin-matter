using Reeve.Contracts.Devices.Canonical;
using Reeve.PluginAbstractions;

namespace Reeve.Plugins.Matter;

public sealed partial class MatterPlugin
{
    private IReadOnlyDictionary<uint, string> MergedWithMembers(
        ulong nodeId, StoredComposition composition, IReadOnlyDictionary<uint, string> hostSnapshot, bool served)
    {
        var merged = hostSnapshot.ToDictionary();
        foreach (var member in composition.Members)
        {
            var held = _stateAccumulator.Snapshot(DeviceSourceId(nodeId, member.EndpointId));
            foreach (var cluster in member.Clusters.Where(c => c != MatterClusterMapper.ClusterPowerSource))
            {
                if (merged.ContainsKey(cluster)) continue;
                if (held.TryGetValue(cluster, out var json)) merged[cluster] = json;
                else if (!served) merged[cluster] = "{}";
            }
        }

        return merged;
    }

    private CanonicalDevice? ComposedMemberState(
        Guid deviceId, string sourceId, string friendlyName, IReadOnlyDictionary<uint, string> snapshot, bool online,
        uint deviceTypeId, ulong nodeId, StoredComposition composition)
    {
        var host = MatterStateTranslator.Translate(
            deviceId, sourceId, friendlyName, MergedWithMembers(nodeId, composition, snapshot, served: true), online,
            DateTimeOffset.UtcNow, deviceTypeId);
        return host is null
            ? null
            : host with
            {
                UnmappedProperties = WithMemberUnmapped(host.UnmappedProperties, MemberUnmappedState(deviceId, friendlyName, online, nodeId, composition)),
            };
    }

    private IReadOnlyList<(ushort Endpoint, IReadOnlyList<DiscoveredUnmappedProperty> Properties)> MemberUnmappedDiscovery(
        ulong nodeId, string friendlyName, StoredComposition composition) =>
        composition.Members
            .Select(m => (m.EndpointId, (IReadOnlyList<DiscoveredUnmappedProperty>)(MapEndpoint(
                DeviceSourceId(nodeId, m.EndpointId), friendlyName, _stateAccumulator.Snapshot(DeviceSourceId(nodeId, m.EndpointId)),
                m.DeviceTypes ?? [], 0).UnmappedProperties?.ToList() ?? [])))
            .ToList();

    private IReadOnlyList<(ushort Endpoint, IReadOnlyList<CanonicalUnmappedProperty> Properties)> MemberUnmappedState(
        Guid deviceId, string friendlyName, bool online, ulong nodeId, StoredComposition composition) =>
        composition.Members
            .Select(m => (m.EndpointId, (IReadOnlyList<CanonicalUnmappedProperty>)(MatterStateTranslator.Translate(
                deviceId, DeviceSourceId(nodeId, m.EndpointId), friendlyName,
                _stateAccumulator.Snapshot(DeviceSourceId(nodeId, m.EndpointId)), online, DateTimeOffset.UtcNow,
                ClassifiedMemberType(m.DeviceTypes ?? []))?.UnmappedProperties ?? [])))
            .ToList();

    private static IReadOnlyCollection<DiscoveredUnmappedProperty>? WithMemberUnmapped(
        IReadOnlyCollection<DiscoveredUnmappedProperty>? own,
        IReadOnlyList<(ushort Endpoint, IReadOnlyList<DiscoveredUnmappedProperty> Properties)> members)
    {
        var all = (own ?? []).ToList();
        foreach (var (endpoint, properties) in members)
        foreach (var property in properties)
            all.Add(all.Any(p => p.Key == property.Key) ? property with { Key = $"{property.Key}_ep{endpoint}" } : property);
        return all.Count > 0 ? all : null;
    }

    private static IReadOnlyList<CanonicalUnmappedProperty>? WithMemberUnmapped(
        IReadOnlyList<CanonicalUnmappedProperty>? own,
        IReadOnlyList<(ushort Endpoint, IReadOnlyList<CanonicalUnmappedProperty> Properties)> members)
    {
        var all = (own ?? []).ToList();
        foreach (var (endpoint, properties) in members)
        foreach (var property in properties)
            all.Add(all.Any(p => p.Key == property.Key) ? property with { Key = $"{property.Key}_ep{endpoint}" } : property);
        return all.Count > 0 ? all : null;
    }

    private IReadOnlyDictionary<uint, ushort> MemberRouting(string deviceSourceId)
    {
        if (!TryParseDeviceAddress(deviceSourceId, out var nodeId, out var endpointId)
            || CompositionAnchoredAt(nodeId, endpointId) is not { } composition || !MatterAbsorption.IsMemberComposition(composition))
            return new Dictionary<uint, ushort>();
        var own = _stateAccumulator.Snapshot(deviceSourceId).Keys.ToHashSet();
        var routing = new Dictionary<uint, ushort>();
        foreach (var member in composition.Members)
            foreach (var cluster in member.Clusters.Where(c => c != MatterClusterMapper.ClusterPowerSource && !own.Contains(c)))
                routing.TryAdd(cluster, member.EndpointId);
        return routing;
    }

    private IReadOnlyDictionary<uint, string> SnapshotWithMembers(string deviceSourceId)
    {
        var snapshot = _stateAccumulator.Snapshot(deviceSourceId);
        return TryParseDeviceAddress(deviceSourceId, out var nodeId, out var endpointId)
            && CompositionAnchoredAt(nodeId, endpointId) is { } composition && MatterAbsorption.IsMemberComposition(composition)
                ? MergedWithMembers(nodeId, composition, snapshot, served: true)
                : snapshot;
    }

    private async Task<ushort?> CameraTakingPressesAsync(ulong nodeId, ushort endpointId, CancellationToken ct)
    {
        await EnsureCompositionLoadedAsync(nodeId, ct);
        if (_compositions.TryGetValue(nodeId, out var all)
            && all.FirstOrDefault(c => MatterAbsorption.IsMemberComposition(c) && c.Members.Any(m => m.EndpointId == endpointId)) is { } held)
            return held.Anchor;
        return _deviceTypeIds.TryGetValue(DeviceSourceId(nodeId, endpointId), out var deviceTypeId)
            && MatterClusterMapper.DeclaredClass(deviceTypeId) == MatterClusterMapper.DeviceClass.Camera
                ? endpointId
                : null;
    }
}
