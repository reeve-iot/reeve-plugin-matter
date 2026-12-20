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
        var hosts = ordered.Where(e => !e.IsMeasurement).Select(e => new ComposedDevice(e)).ToList();
        var sensors = new List<ComposedDevice>();

        foreach (var measurement in ordered.Where(e => e.IsMeasurement))
        {
            if (!hosts.Concat(sensors).Any(device => device.TryAbsorb(measurement)))
                sensors.Add(new ComposedDevice(measurement));
        }

        return hosts.Concat(sensors)
            .Where(device => device.Members.Count > 0)
            .Select(device => new StoredComposition(device.Anchor, device.Members.ToArray()))
            .ToList();
    }

    public static IReadOnlyDictionary<ushort, ushort> BridgedNodeOwners(
        IReadOnlyDictionary<ushort, IReadOnlyList<ushort>> partsOfBridgedNodes) =>
        partsOfBridgedNodes
            .SelectMany(node => node.Value.Append(node.Key).Distinct().Select(endpoint => (Endpoint: endpoint, Owner: node.Key)))
            .GroupBy(claim => claim.Endpoint)
            .Where(claims => claims.Count() == 1)
            .ToDictionary(claims => claims.Key, claims => claims.Single().Owner);

    public static string Shape(TypedDiscoveredDevice device) =>
        JsonSerializer.Serialize(
            device with { UnmappedProperties = null, Replacements = null }, MatterPluginJson.Default.TypedDiscoveredDevice);

    private sealed class ComposedDevice
    {
        private readonly ComposableEndpoint _head;
        private Dictionary<uint, string> _clusters;
        private string _shape;

        public ComposedDevice(ComposableEndpoint head)
        {
            _head = head;
            _clusters = new Dictionary<uint, string>(head.Clusters);
            _shape = Shape(head.Map(_clusters));
        }

        public ushort Anchor => _head.EndpointId;

        public List<StoredComposedMember> Members { get; } = [];

        public bool TryAbsorb(ComposableEndpoint candidate)
        {
            var gained = new List<uint>();
            foreach (var (cluster, json) in candidate.Readings.Where(r => IsReadingCluster(r.Key)).OrderBy(r => r.Key))
            {
                if (_clusters.ContainsKey(cluster)) continue;
                var trial = new Dictionary<uint, string>(_clusters) { [cluster] = json };
                var trialShape = Shape(_head.Map(trial));
                if (trialShape == _shape) continue;
                _clusters = trial;
                _shape = trialShape;
                gained.Add(cluster);
            }

            if (gained.Count == 0) return false;
            Members.Add(new StoredComposedMember(candidate.EndpointId, gained.ToArray()));
            return true;
        }
    }
}
