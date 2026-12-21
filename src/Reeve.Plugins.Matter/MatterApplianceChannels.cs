using Reeve.Contracts.Devices.Canonical;

namespace Reeve.Plugins.Matter;

internal readonly record struct ChannelCandidate(
    ushort EndpointId, IReadOnlyList<uint> DeviceTypes, IReadOnlyCollection<uint> Clusters, IReadOnlyList<ushort>? Parts);

internal static class MatterApplianceChannels
{
    public const uint DeviceTypeRefrigerator = 0x0070;
    public const uint DeviceTypeTemperatureControlledCabinet = 0x0071;
    public const uint DeviceTypeCookSurface = 0x0077;
    public const uint DeviceTypeCooktop = 0x0078;
    public const uint DeviceTypeOven = 0x007B;

    public static bool IsHostType(uint deviceType) =>
        deviceType is DeviceTypeRefrigerator or DeviceTypeCooktop or DeviceTypeOven;

    public static bool IsChildType(uint deviceType) =>
        deviceType is DeviceTypeTemperatureControlledCabinet or DeviceTypeCookSurface;

    public static bool Takes(uint hostType, uint childType) => (hostType, childType) switch
    {
        (DeviceTypeRefrigerator, DeviceTypeTemperatureControlledCabinet) => true,
        (DeviceTypeOven, DeviceTypeTemperatureControlledCabinet or DeviceTypeCookSurface) => true,
        (DeviceTypeCooktop, DeviceTypeCookSurface) => true,
        _ => false,
    };

    public static string ClassToken(uint hostType) => hostType switch
    {
        DeviceTypeRefrigerator => ApplianceDeviceClassTokens.Refrigerator,
        DeviceTypeCooktop => ApplianceDeviceClassTokens.Cooktop,
        _ => ApplianceDeviceClassTokens.Oven,
    };

    public static readonly IReadOnlySet<uint> ChannelClusters = new HashSet<uint>
    {
        MatterClusterMapper.ClusterOnOff,
        MatterClusterMapper.ClusterTemperatureMeasurement,
        MatterClusterMapper.ClusterTemperatureControl,
    };

    private static readonly IReadOnlySet<uint> HostOwnClusters = new HashSet<uint>
    {
        MatterClusterMapper.ClusterDescriptor,
        MatterClusterMapper.ClusterOnOff,
        MatterClusterMapper.ClusterPowerSource,
    };

    public static bool IsChannelComposition(StoredComposition composition) =>
        composition.Members.Any(m => m.DeviceTypes?.Any(IsChildType) == true);

    public static bool Absorbs(IReadOnlyCollection<uint> childClusters)
    {
        var typed = childClusters.Where(MatterClusterMapper.IsMappedCluster)
            .Where(c => c is not (MatterClusterMapper.ClusterDescriptor or MatterClusterMapper.ClusterPowerSource))
            .ToList();
        return typed.Count > 0 && typed.All(ChannelClusters.Contains);
    }

    public static bool HostKeepsItsType(IReadOnlyCollection<uint> hostClusters) =>
        hostClusters.Where(MatterClusterMapper.IsMappedCluster).All(HostOwnClusters.Contains);

    public static ushort? NearestHost(ushort child, IReadOnlyCollection<ChannelCandidate> all)
    {
        if (all.Any(e => e.EndpointId != 0 && e.Parts is null)) return null;
        return all
            .Where(e => e.EndpointId != 0 && e.Parts!.Contains(child))
            .OrderBy(e => e.Parts!.Count)
            .ThenBy(e => e.EndpointId)
            .Select(e => (ushort?)e.EndpointId)
            .FirstOrDefault();
    }

    public static IReadOnlyList<StoredComposition> Decide(IReadOnlyCollection<ChannelCandidate> endpoints)
    {
        var byId = endpoints.GroupBy(e => e.EndpointId).ToDictionary(g => g.Key, g => g.First());
        var children = endpoints
            .Where(e => e.EndpointId != 0 && e.DeviceTypes.Any(IsChildType) && Absorbs(e.Clusters))
            .OrderBy(e => e.EndpointId)
            .ToList();

        var members = new Dictionary<ushort, List<StoredComposedMember>>();
        foreach (var child in children)
        {
            if (NearestHost(child.EndpointId, endpoints) is not { } hostId || !byId.TryGetValue(hostId, out var host)) continue;
            if (!host.DeviceTypes.Any(h => child.DeviceTypes.Any(c => Takes(h, c)))) continue;
            if (!HostKeepsItsType(host.Clusters)) continue;
            if (!members.TryGetValue(hostId, out var list)) members[hostId] = list = [];
            list.Add(new StoredComposedMember(
                child.EndpointId,
                child.Clusters.Where(ChannelClusters.Contains).Order().ToArray(),
                child.DeviceTypes.ToArray()));
        }

        return members.OrderBy(m => m.Key).Select(m => new StoredComposition(m.Key, [.. m.Value])).ToList();
    }
}

internal static class MatterApplianceChannelLabels
{
    public static string? TagLabel(string? descriptorJson)
    {
        var root = MatterJson.Root(descriptorJson);
        if (root.ValueKind != System.Text.Json.JsonValueKind.Object || !root.TryGetProperty("4", out var tags)
            || tags.ValueKind != System.Text.Json.JsonValueKind.Array) return null;
        foreach (var tag in tags.EnumerateArray())
        {
            if (tag.ValueKind != System.Text.Json.JsonValueKind.Object) continue;
            var label = tag.TryGetProperty("3", out var byId) ? byId : tag.TryGetProperty("label", out var byName) ? byName : default;
            if (label.ValueKind == System.Text.Json.JsonValueKind.String && !string.IsNullOrWhiteSpace(label.GetString()))
                return label.GetString()!.Trim();
        }

        foreach (var tag in tags.EnumerateArray())
        {
            if (tag.ValueKind == System.Text.Json.JsonValueKind.Object
                && tag.TryGetProperty("1", out var ns) && ns.ValueKind == System.Text.Json.JsonValueKind.Number && ns.GetInt32() == PositionNamespace
                && tag.TryGetProperty("2", out var id) && id.ValueKind == System.Text.Json.JsonValueKind.Number
                && id.TryGetInt32(out var position) && position >= 0 && position < PositionTags.Length)
                return PositionTags[position];
        }

        return null;
    }

    private const int PositionNamespace = 0x08;

    private static readonly string[] PositionTags = ["Left", "Right", "Top", "Bottom", "Middle", "Row", "Column"];
}
