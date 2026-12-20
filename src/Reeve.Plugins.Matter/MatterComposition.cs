using System.Text.Json;
using Reeve.PluginAbstractions;

namespace Reeve.Plugins.Matter;

internal readonly record struct ComposableEndpoint(
    ushort EndpointId,
    bool IsMeasurement,
    IReadOnlyDictionary<uint, string> Clusters,
    IReadOnlyDictionary<uint, string> Readings,
    Func<IReadOnlyDictionary<uint, string>, TypedDiscoveredDevice> Map);

internal static class MatterComposition
{
    public static bool IsReadingCluster(uint clusterId) =>
        clusterId is not (MatterClusterMapper.ClusterDescriptor or MatterClusterMapper.ClusterPowerSource);

    public static IReadOnlyList<StoredComposition> Decide(IReadOnlyCollection<ComposableEndpoint> group)
    {
        if (!group.Any(e => e.IsMeasurement)) return [];
        var ordered = group.OrderBy(e => e.EndpointId).ToList();
        var applicationDevices = ordered.Where(e => !e.IsMeasurement).Select(ComposedDevice.Host).ToList();
        var hosts = applicationDevices.Where(d => !d.IsSensor).ToList();
        var sensors = applicationDevices.Where(d => d.IsSensor).ToList();

        foreach (var endpoint in ordered.Where(e => e.IsMeasurement))
        {
            foreach (var (cluster, json) in endpoint.Readings.Where(r => IsReadingCluster(r.Key)).OrderBy(r => r.Key))
            {
                if (hosts.Any(device => device.TryTake(endpoint, cluster, json))) continue;
                if (sensors.Any(device => device.TryTake(endpoint, cluster, json))) continue;
                sensors.Add(ComposedDevice.Sensor(endpoint, cluster, json));
            }
        }

        var devices = hosts.Concat(sensors).ToList();
        var anchors = sensors.Select(s => s.Anchor).ToHashSet();
        foreach (var endpoint in ordered.Where(e => e.IsMeasurement && !anchors.Contains(e.EndpointId)))
        {
            if (!endpoint.Clusters.TryGetValue(MatterClusterMapper.ClusterPowerSource, out var battery)) continue;
            devices.Any(device => device.TryTakeBattery(endpoint.EndpointId, battery));
        }

        var members = devices.SelectMany(d => d.Members.Keys).ToHashSet();
        return devices
            .Where(device => device.Members.Count > 0 || members.Contains(device.Anchor))
            .Select(device => new StoredComposition(
                device.Anchor,
                device.Members.OrderBy(m => m.Key).Select(m => new StoredComposedMember(m.Key, m.Value.ToArray())).ToArray()))
            .ToList();
    }

    public static IReadOnlySet<ushort> RetiredEndpoints(IEnumerable<StoredComposition> compositions)
    {
        var all = compositions.ToList();
        var anchors = all.Select(c => c.Anchor).ToHashSet();
        return all.SelectMany(c => c.Members.Select(m => m.EndpointId)).Where(id => !anchors.Contains(id)).ToHashSet();
    }

    public static IReadOnlySet<uint> ReadingsMovedElsewhere(IEnumerable<StoredComposition> compositions, ushort endpointId) =>
        compositions.Where(c => c.Anchor != endpointId)
            .SelectMany(c => c.Members.Where(m => m.EndpointId == endpointId).SelectMany(m => m.Clusters))
            .ToHashSet();

    public static IReadOnlyDictionary<ushort, ushort> BridgedNodeOwners(
        IReadOnlyDictionary<ushort, IReadOnlyList<ushort>> partsOfBridgedNodes) =>
        partsOfBridgedNodes
            .SelectMany(node => node.Value.Append(node.Key).Distinct().Select(endpoint => (Endpoint: endpoint, Owner: node.Key)))
            .GroupBy(claim => claim.Endpoint)
            .Where(claims => claims.Count() == 1)
            .ToDictionary(claims => claims.Key, claims => claims.Single().Owner);

    public static string Shape(TypedDiscoveredDevice device, bool withUnmapped = false) =>
        JsonSerializer.Serialize(
            device with { UnmappedProperties = withUnmapped ? device.UnmappedProperties : null, Replacements = null },
            MatterPluginJson.Default.TypedDiscoveredDevice);

    private sealed class ComposedDevice
    {
        private readonly ComposableEndpoint _head;
        private readonly bool _isSensor;
        private readonly Dictionary<uint, string> _clusters;
        private readonly Type _type;
        private string _shape;

        private ComposedDevice(ComposableEndpoint head, bool isSensor, Dictionary<uint, string> clusters)
        {
            _head = head;
            _isSensor = isSensor;
            _clusters = clusters;
            var device = head.Map(_clusters);
            _type = device.GetType();
            _shape = Shape(device, isSensor);
        }

        public static ComposedDevice Host(ComposableEndpoint head) =>
            new(head, head.Map(head.Clusters) is DiscoveredSensorDevice, new Dictionary<uint, string>(head.Clusters));

        public bool IsSensor => _isSensor;

        public static ComposedDevice Sensor(ComposableEndpoint head, uint cluster, string json)
        {
            var own = head.Clusters.Where(c => !head.Readings.ContainsKey(c.Key) || !IsReadingCluster(c.Key))
                .ToDictionary(c => c.Key, c => c.Value);
            own[cluster] = json;
            return new ComposedDevice(head, true, own);
        }

        public ushort Anchor => _head.EndpointId;

        public Dictionary<ushort, List<uint>> Members { get; } = [];

        public bool TryTake(ComposableEndpoint candidate, uint cluster, string json)
        {
            if (candidate.EndpointId == Anchor)
            {
                _clusters[cluster] = json;
                _shape = Shape(_head.Map(_clusters), _isSensor);
                return true;
            }

            return TryAdd(candidate.EndpointId, cluster, json);
        }

        public bool TryTakeBattery(ushort endpointId, string json) =>
            Members.ContainsKey(endpointId) && TryAdd(endpointId, MatterClusterMapper.ClusterPowerSource, json);

        private bool TryAdd(ushort endpointId, uint cluster, string json)
        {
            if (_clusters.ContainsKey(cluster)) return false;
            var trial = new Dictionary<uint, string>(_clusters) { [cluster] = json };
            var trialDevice = _head.Map(trial);
            if (trialDevice.GetType() != _type) return false;
            var trialShape = Shape(trialDevice, _isSensor);
            if (trialShape == _shape) return false;
            _clusters[cluster] = json;
            _shape = trialShape;
            if (!Members.TryGetValue(endpointId, out var contributed)) Members[endpointId] = contributed = [];
            contributed.Add(cluster);
            return true;
        }
    }
}
