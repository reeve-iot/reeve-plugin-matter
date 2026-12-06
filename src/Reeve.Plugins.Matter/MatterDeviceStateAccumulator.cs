using System.Collections.Concurrent;
using System.Text.Json;

namespace Reeve.Plugins.Matter;

internal sealed class MatterDeviceStateAccumulator
{
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<uint, ClusterState>> _devices
        = new(StringComparer.Ordinal);

    private sealed class ClusterState
    {
        public ConcurrentDictionary<string, string> Attributes { get; } = new(StringComparer.Ordinal);
        public bool HasValue { get; set; }
        public string? Json { get; set; }
    }

    private readonly ConcurrentDictionary<string, long> _changeStamps = new(StringComparer.Ordinal);
    private long _stampCounter;

    public long Version => Volatile.Read(ref _stampCounter);

    public long VersionOf(string deviceSourceId)
        => _changeStamps.TryGetValue(deviceSourceId, out var stamp) ? stamp : 0;

    public bool HasClusters(string deviceSourceId)
        => _devices.TryGetValue(deviceSourceId, out var clusters) && !clusters.IsEmpty;

    public IEnumerable<string> SourceIds => _devices.Keys;

    private void MarkChanged(string deviceSourceId)
        => _changeStamps[deviceSourceId] = Interlocked.Increment(ref _stampCounter);

    public void Update(string deviceSourceId, uint clusterId, uint attributeId, string valueJson)
    {
        var clusters = _devices.GetOrAdd(deviceSourceId, _ => new ConcurrentDictionary<uint, ClusterState>());
        var state = clusters.GetOrAdd(clusterId, _ => new ClusterState());

        lock (state)
        {
            if (SetIfChanged(state.Attributes, attributeId.ToString(System.Globalization.CultureInfo.InvariantCulture), NormalizeValue(valueJson)))
            {
                state.HasValue = false;
                MarkChanged(deviceSourceId);
            }
        }
    }

    private static bool SetIfChanged(ConcurrentDictionary<string, string> attrs, string attributeId, string value)
    {
        if (attrs.TryGetValue(attributeId, out var held) && string.Equals(held, value, StringComparison.Ordinal))
            return false;
        attrs[attributeId] = value;
        return true;
    }

    public void SeedCluster(string deviceSourceId, uint clusterId, string clusterAttributeJson)
    {
        var clusters = _devices.GetOrAdd(deviceSourceId, _ => new ConcurrentDictionary<uint, ClusterState>());
        var created = !clusters.ContainsKey(clusterId);
        var state = clusters.GetOrAdd(clusterId, _ => new ClusterState());
        var changed = created;

        try
        {
            if (string.IsNullOrWhiteSpace(clusterAttributeJson)) return;
            using var doc = JsonDocument.Parse(clusterAttributeJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return;
            lock (state)
            {
                foreach (var prop in doc.RootElement.EnumerateObject())
                    changed |= SetIfChanged(state.Attributes, prop.Name, prop.Value.GetRawText());
                if (changed) state.HasValue = false;
            }
        }
        catch (JsonException)
        {
        }
        finally
        {
            if (changed) MarkChanged(deviceSourceId);
        }
    }

    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> SnapshotAll(
        Func<uint, bool>? includeCluster = null, Func<uint, uint, bool>? includeAttribute = null)
    {
        var all = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal);
        foreach (var (sourceId, clusters) in _devices)
        {
            var byCluster = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (clusterId, attrJson) in BuildSnapshot(clusters, includeCluster, skipEmpty: true, includeAttribute))
            {
                byCluster[clusterId.ToString(System.Globalization.CultureInfo.InvariantCulture)] = attrJson;
            }

            if (byCluster.Count > 0) all[sourceId] = byCluster;
        }

        return all;
    }

    public void ReplaceAll(IReadOnlyDictionary<string, SortedDictionary<string, string>> snapshot)
    {
        var held = _devices.Keys.ToArray();
        foreach (var sourceId in held) MarkChanged(sourceId);
        _devices.Clear();
        foreach (var (sourceId, clusters) in snapshot)
        {
            foreach (var (clusterId, attributesJson) in clusters)
            {
                if (uint.TryParse(clusterId, System.Globalization.NumberStyles.Integer,
                        System.Globalization.CultureInfo.InvariantCulture, out var parsed))
                {
                    SeedCluster(sourceId, parsed, attributesJson);
                }
            }
        }

        foreach (var sourceId in held)
            if (!snapshot.ContainsKey(sourceId)) _changeStamps.TryRemove(sourceId, out _);
    }

    public IReadOnlyDictionary<uint, string> Snapshot(string deviceSourceId)
        => _devices.TryGetValue(deviceSourceId, out var clusters)
            ? BuildSnapshot(clusters)
            : new Dictionary<uint, string>();

    public void EvictCluster(string deviceSourceId, uint clusterId)
    {
        if (_devices.TryGetValue(deviceSourceId, out var clusters) && clusters.TryRemove(clusterId, out _))
            MarkChanged(deviceSourceId);
    }

    public void Remove(string deviceSourceId)
    {
        if (_devices.TryRemove(deviceSourceId, out _)) MarkChanged(deviceSourceId);
        _changeStamps.TryRemove(deviceSourceId, out _);
    }

    public void RemoveNode(ulong nodeId)
    {
        var prefix = nodeId.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":";
        foreach (var sourceId in _devices.Keys)
            if (sourceId.StartsWith(prefix, StringComparison.Ordinal)) Remove(sourceId);
        foreach (var sourceId in _changeStamps.Keys)
            if (sourceId.StartsWith(prefix, StringComparison.Ordinal)) Remove(sourceId);
    }

    private static IReadOnlyDictionary<uint, string> BuildSnapshot(
        ConcurrentDictionary<uint, ClusterState> clusters,
        Func<uint, bool>? includeCluster = null,
        bool skipEmpty = false,
        Func<uint, uint, bool>? includeAttribute = null)
    {
        var snapshot = new Dictionary<uint, string>(clusters.Count);
        foreach (var (clusterId, attrs) in clusters)
        {
            if (includeCluster is not null && !includeCluster(clusterId))
            {
                if (includeAttribute is not null && TryRenderFiltered(clusterId, attrs, includeAttribute) is { } kept)
                    snapshot[clusterId] = kept;
                continue;
            }

            if (skipEmpty && attrs.Attributes.IsEmpty) continue;

            string? json;
            lock (attrs)
            {
                if (!attrs.HasValue)
                {
                    attrs.Json = TryRenderCluster(attrs.Attributes);
                    attrs.HasValue = true;
                }
                json = attrs.Json;
            }
            if (json is not null) snapshot[clusterId] = json;
        }
        return snapshot;
    }

    private static string? TryRenderFiltered(
        uint clusterId, ClusterState state, Func<uint, uint, bool> includeAttribute)
    {
        var kept = new ConcurrentDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (attrId, rawValue) in state.Attributes)
            if (uint.TryParse(attrId, System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out var id) && includeAttribute(clusterId, id))
                kept[attrId] = rawValue;
        return kept.IsEmpty ? null : TryRenderCluster(kept);
    }

    private static string? TryRenderCluster(ConcurrentDictionary<string, string> attrs)
    {
        try
        {
            using var ms = new System.IO.MemoryStream();
            using (var writer = new Utf8JsonWriter(ms))
            {
                writer.WriteStartObject();
                foreach (var (attrId, rawValue) in attrs.OrderBy(
                             static pair => uint.TryParse(pair.Key, System.Globalization.NumberStyles.None,
                                 System.Globalization.CultureInfo.InvariantCulture, out var id) ? id : uint.MaxValue)
                         .ThenBy(static pair => pair.Key, StringComparer.Ordinal))
                {
                    writer.WritePropertyName(attrId);
                    WriteRaw(writer, rawValue);
                }
                writer.WriteEndObject();
            }
            return System.Text.Encoding.UTF8.GetString(ms.ToArray());
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string NormalizeValue(string valueJson)
    {
        if (string.IsNullOrEmpty(valueJson)) return "null";
        try
        {
            using var doc = JsonDocument.Parse(valueJson);
            return doc.RootElement.GetRawText();
        }
        catch (JsonException)
        {
            return JsonSerializer.Serialize(valueJson, MatterPluginJson.Default.String);
        }
    }

    private static void WriteRaw(Utf8JsonWriter writer, string rawValue)
    {
        try
        {
            using var doc = JsonDocument.Parse(rawValue);
            doc.RootElement.WriteTo(writer);
        }
        catch (JsonException)
        {
            writer.WriteStringValue(rawValue);
        }
    }
}
