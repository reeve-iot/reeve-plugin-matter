using System.Text.Json;
using Reeve.PluginAbstractions;

namespace Reeve.Plugins.Matter;

internal readonly record struct ComposableEndpoint(
    ushort EndpointId,
    bool IsMeasurement,
    IReadOnlyDictionary<uint, string> Clusters,
    IReadOnlyDictionary<uint, string> Readings,
    Func<IReadOnlyDictionary<uint, string>, TypedDiscoveredDevice> Map,
    Func<IReadOnlyDictionary<uint, string>, TypedDiscoveredDevice> MapWithoutContext,
    IReadOnlyList<uint>? DeviceTypes = null,
    IReadOnlySet<uint>? Served = null);

internal readonly record struct ComposedMember(ushort EndpointId, IReadOnlyDictionary<uint, string> Clusters);

internal static class MatterComposition
{
    public static bool IsReadingCluster(uint clusterId) =>
        clusterId is not (MatterClusterMapper.ClusterDescriptor or MatterClusterMapper.ClusterPowerSource);

    public static IReadOnlyList<StoredComposition> Decide(IReadOnlyCollection<ComposableEndpoint> group)
    {
        if (!group.Any(e => e.IsMeasurement)) return [];
        var ordered = group.OrderBy(e => e.EndpointId).ToList();
        var byId = ordered.ToDictionary(e => e.EndpointId);
        var applicationDevices = ordered.Where(e => !e.IsMeasurement).Select(e => ComposedDevice.Host(e, byId)).ToList();
        var hosts = applicationDevices.Where(d => !d.IsSensor).ToList();
        var sensors = applicationDevices.Where(d => d.IsSensor).ToList();

        foreach (var endpoint in ordered.Where(e => e.IsMeasurement))
        {
            foreach (var (cluster, json) in endpoint.Readings.Where(r => IsReadingCluster(r.Key)).OrderBy(r => r.Key))
            {
                if (hosts.Any(device => device.TryTake(endpoint, cluster, json))) continue;
                if (sensors.Any(device => device.TryTake(endpoint, cluster, json))) continue;
                sensors.Add(ComposedDevice.Sensor(endpoint, byId, cluster, json));
            }
        }

        var devices = hosts.Concat(sensors).ToList();
        var anchors = sensors.Select(s => s.Anchor).ToHashSet();
        foreach (var endpoint in ordered.Where(e => e.IsMeasurement && !anchors.Contains(e.EndpointId)))
        {
            if (!endpoint.Clusters.TryGetValue(MatterClusterMapper.ClusterPowerSource, out var battery)
                || endpoint.Served is { } served && !served.Contains(MatterClusterMapper.ClusterPowerSource)) continue;
            _ = devices.Any(device => device.TryTakeBattery(endpoint.EndpointId, battery));
        }

        var members = devices.SelectMany(d => d.Members.Select(m => m.Key)).ToHashSet();
        return devices
            .Where(device => device.Members.Any() || members.Contains(device.Anchor))
            .Select(device => new StoredComposition(
                device.Anchor,
                device.Members.OrderBy(m => m.Key)
                    .Select(m => new StoredComposedMember(m.Key, m.Value.ToArray(), byId[m.Key].DeviceTypes?.ToArray()))
                    .ToArray()))
            .ToList();
    }

    public static T? Project<T>(
        Func<ushort, IReadOnlyDictionary<uint, string>, T?> map, Func<T, T, T?> mergeSensors, Func<T, bool> isSensor, ushort anchor,
        IReadOnlyDictionary<uint, string> anchorClusters, IEnumerable<ComposedMember> members) where T : class
    {
        var parts = members.Where(m => m.Clusters.Count > 0).OrderBy(m => m.EndpointId).ToList();
        var own = map(anchor, anchorClusters);
        if (parts.Count == 0) return own;

        if (own is not null && !isSensor(own))
        {
            var merged = new Dictionary<uint, string>(anchorClusters);
            foreach (var (cluster, json) in parts.SelectMany(p => p.Clusters)) merged[cluster] = json;
            return map(anchor, merged);
        }

        return own is null
            ? null
            : parts.Aggregate(own, (device, part) =>
                map(part.EndpointId, part.Clusters) is not { } contribution ? device : mergeSensors(device, contribution) ?? device);
    }

    public static ushort DeviceOf(IEnumerable<StoredComposition> compositions, ushort endpointId, uint clusterId) =>
        compositions.FirstOrDefault(c => c.Members.Any(m => m.EndpointId == endpointId && m.Clusters.Contains(clusterId)))?.Anchor
        ?? endpointId;

    public static bool IsOwnReading(IReadOnlyCollection<StoredComposition> compositions, ushort endpointId, uint clusterId) =>
        DeviceOf(compositions, endpointId, clusterId) == endpointId
        && !(compositions.FirstOrDefault(c => c.Anchor == endpointId)?.Members.Any(m => m.Clusters.Contains(clusterId)) ?? false);

    public static ushort? DeviceShowing(IReadOnlyCollection<StoredComposition> compositions, ushort endpointId, uint clusterId)
    {
        var device = DeviceOf(compositions, endpointId, clusterId);
        if (device != endpointId) return device;
        return IsOwnReading(compositions, endpointId, clusterId) && !RetiredEndpoints(compositions).Contains(endpointId)
            ? endpointId
            : null;
    }

    public static IReadOnlyDictionary<uint, string> OwnReadings(
        IReadOnlyCollection<StoredComposition> compositions, ushort endpointId, IReadOnlyDictionary<uint, string> snapshot) =>
        compositions.Count == 0
            ? snapshot
            : snapshot.Where(c => IsOwnReading(compositions, endpointId, c.Key)).ToDictionary();

    public static IReadOnlySet<ushort> RetiredEndpoints(IEnumerable<StoredComposition> compositions)
    {
        var all = compositions.ToList();
        var anchors = all.Select(c => c.Anchor).ToHashSet();
        return all.SelectMany(c => c.Members.Select(m => m.EndpointId)).Where(id => !anchors.Contains(id)).ToHashSet();
    }

    public static IReadOnlyDictionary<ushort, ushort> BridgedNodeOwners(
        IReadOnlyDictionary<ushort, IReadOnlyList<ushort>> partsOfBridgedNodes) =>
        partsOfBridgedNodes
            .SelectMany(node => node.Value.Append(node.Key).Distinct().Select(endpoint => (Endpoint: endpoint, Owner: node.Key)))
            .GroupBy(claim => claim.Endpoint)
            .Where(claims => claims.Count() == 1)
            .ToDictionary(claims => claims.Key, claims => claims.Single().Owner);

    private sealed class ComposedDevice
    {
        private static string Shape(TypedDiscoveredDevice device, bool withUnmapped) =>
            JsonSerializer.Serialize(
                device with { UnmappedProperties = withUnmapped ? device.UnmappedProperties : null, Replacements = null },
                MatterPluginJson.Default.TypedDiscoveredDevice);

        private readonly ComposableEndpoint _head;
        private readonly IReadOnlyDictionary<ushort, ComposableEndpoint> _endpoints;
        private readonly Dictionary<uint, string> _headClusters;
        private readonly Dictionary<ushort, Dictionary<uint, string>> _taken = [];

        private ComposedDevice(
            ComposableEndpoint head, IReadOnlyDictionary<ushort, ComposableEndpoint> endpoints, Dictionary<uint, string> headClusters)
        {
            _head = head;
            _endpoints = endpoints;
            _headClusters = headClusters;
        }

        public static ComposedDevice Host(ComposableEndpoint head, IReadOnlyDictionary<ushort, ComposableEndpoint> endpoints) =>
            new(head, endpoints, new Dictionary<uint, string>(head.Clusters));

        public static ComposedDevice Sensor(
            ComposableEndpoint head, IReadOnlyDictionary<ushort, ComposableEndpoint> endpoints, uint cluster, string json)
        {
            var own = head.Clusters.Where(c => !head.Readings.ContainsKey(c.Key) || !IsReadingCluster(c.Key))
                .ToDictionary(c => c.Key, c => c.Value);
            own[cluster] = json;
            return new ComposedDevice(head, endpoints, own);
        }

        public bool IsSensor => _head.Map(_headClusters) is DiscoveredSensorDevice;

        private static TypedDiscoveredDevice? MergeSensors(TypedDiscoveredDevice first, TypedDiscoveredDevice second) =>
            first is DiscoveredSensorDevice a && second is DiscoveredSensorDevice b ? MatterDeviceFields.Merge(a, b) : null;

        public ushort Anchor => _head.EndpointId;

        public IEnumerable<KeyValuePair<ushort, List<uint>>> Members =>
            _taken.Select(t => new KeyValuePair<ushort, List<uint>>(t.Key, t.Value.Keys.ToList()));

        public bool TryTake(ComposableEndpoint candidate, uint cluster, string json)
        {
            if (candidate.EndpointId == Anchor)
            {
                _headClusters[cluster] = json;
                return true;
            }

            return IsSensor ? TryMerge(candidate, cluster, json) : TryJoin(candidate, cluster, json);
        }

        public bool TryTakeBattery(ushort endpointId, string json)
        {
            if (!_taken.TryGetValue(endpointId, out var contribution) || contribution.ContainsKey(MatterClusterMapper.ClusterPowerSource))
                return false;
            var before = ProjectTaken(_taken, _headClusters)!;
            var after = ProjectTaken(With(endpointId, MatterClusterMapper.ClusterPowerSource, json), _headClusters)!;
            if (after.GetType() != before.GetType() || Shape(after, IsSensor) == Shape(before, IsSensor)) return false;
            contribution[MatterClusterMapper.ClusterPowerSource] = json;
            return true;
        }

        private bool TryJoin(ComposableEndpoint candidate, uint cluster, string json)
        {
            if (_headClusters.ContainsKey(cluster) || _taken.Values.Any(t => t.ContainsKey(cluster))) return false;
            var lone = new Dictionary<uint, string> { [cluster] = json };
            if (candidate.Map(lone) is not DiscoveredSensorDevice own) return false;
            if (Shape(own, withUnmapped: true) != Shape(candidate.MapWithoutContext(lone), withUnmapped: true)) return false;
            var ownFields = MatterDeviceFields.Typed(own).Count;
            var unmappedOnly = ownFields == 0 && own.UnmappedProperties is { Count: > 0 };
            if (ownFields == 0 && !unmappedOnly) return false;
            var before = ProjectTaken(_taken, _headClusters)!;
            var after = ProjectTaken(With(candidate.EndpointId, cluster, json), _headClusters)!;
            if (after.GetType() != before.GetType()) return false;
            var gained = MatterDeviceFields.Typed(after).Except(MatterDeviceFields.Typed(before)).Count();
            if (unmappedOnly ? gained == 0 : gained != ownFields) return false;
            Take(candidate.EndpointId, cluster, json);
            return true;
        }

        private bool TryMerge(ComposableEndpoint candidate, uint cluster, string json)
        {
            var contribution = _taken.GetValueOrDefault(candidate.EndpointId) ?? [];
            var trial = new Dictionary<uint, string>(contribution) { [cluster] = json };
            if (candidate.Map(trial) is not DiscoveredSensorDevice after) return false;
            var already = contribution.Count == 0
                ? new HashSet<string>()
                : MatterDeviceFields.Taken(candidate.Map(contribution));
            var added = MatterDeviceFields.Taken(after).Except(already).ToList();
            if (added.Count == 0) return false;
            var others = MatterDeviceFields.Taken(ProjectTaken(_taken.Where(t => t.Key != candidate.EndpointId), _headClusters));
            if (added.Any(others.Contains)) return false;
            Take(candidate.EndpointId, cluster, json);
            return true;
        }

        private void Take(ushort endpointId, uint cluster, string json)
        {
            if (!_taken.TryGetValue(endpointId, out var contribution)) _taken[endpointId] = contribution = [];
            contribution[cluster] = json;
        }

        private IEnumerable<KeyValuePair<ushort, Dictionary<uint, string>>> With(ushort endpointId, uint cluster, string json) =>
            _taken.Where(t => t.Key != endpointId)
                .Append(new(endpointId, new Dictionary<uint, string>(_taken.GetValueOrDefault(endpointId) ?? []) { [cluster] = json }));

        private TypedDiscoveredDevice? ProjectTaken(
            IEnumerable<KeyValuePair<ushort, Dictionary<uint, string>>> taken, Dictionary<uint, string> headClusters) =>
            MatterComposition.Project<TypedDiscoveredDevice>(
                (endpoint, clusters) => _endpoints[endpoint].Map(clusters),
                MergeSensors,
                device => device is DiscoveredSensorDevice,
                Anchor, headClusters, taken.Select(t => new ComposedMember(t.Key, t.Value)));
    }
}
