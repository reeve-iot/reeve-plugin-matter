namespace Reeve.Plugins.Matter;

internal readonly record struct ChannelCandidate(
    ushort EndpointId, IReadOnlyList<uint> DeviceTypes, IReadOnlyCollection<uint> Clusters, IReadOnlyList<ushort>? Parts)
{
    public static ChannelCandidate Of(
        ushort endpointId, IReadOnlyList<uint> deviceTypes, IEnumerable<uint> advertised, IReadOnlyList<ushort>? parts) =>
        new(endpointId, deviceTypes,
            MatterClusterMapper.ClustersUsedBy(advertised.Where(MatterClusterMapper.IsMappedCluster), deviceTypes).ToHashSet(),
            parts);
}

internal sealed record AbsorptionMode(
    string Kind, Func<IReadOnlyList<uint>, bool> IsHostType, IReadOnlySet<uint> Carried, IReadOnlySet<uint> Controlling)
{
    public bool Hosts(ChannelCandidate candidate) => IsHostType(candidate.DeviceTypes) && KeepsItsType(candidate);

    private bool KeepsItsType(ChannelCandidate host)
    {
        var own = host.Clusters
            .Where(MatterClusterMapper.IsMappedCluster)
            .Where(c => c is not (MatterClusterMapper.ClusterDescriptor or MatterClusterMapper.ClusterPowerSource))
            .ToList();
        return !own.Any(MatterClusterMapper.ProjectsTypedField)
            && (MatterClusterMapper.ClassOfClusters(own) is null || own.All(Carried.Contains));
    }
}

internal static class MatterAbsorption
{
    public const string ChannelsKind = "channels";

    private static readonly IReadOnlyList<AbsorptionMode> Modes =
    [
        new(ChannelsKind,
            types => MatterClusterMapper.ClassifiesAs(types, MatterClusterMapper.DeviceClass.Appliance),
            MatterApplianceChannelView.CarriedClusters,
            MatterApplianceChannelView.ControllingClusters),
    ];

    public static bool IsChannelComposition(StoredComposition composition) => composition.Kind == ChannelsKind;

    public static bool IsHostType(IReadOnlyList<uint> deviceTypes) => Modes.Any(m => m.IsHostType(deviceTypes));

    public static bool Participates(ChannelCandidate candidate) =>
        candidate.EndpointId != 0 && (IsHostType(candidate.DeviceTypes) || Modes.Any(m => Takes(m, candidate)));

    private static IReadOnlyList<uint> TypedFeatures(ChannelCandidate candidate) =>
        candidate.Clusters
            .Where(MatterClusterMapper.IsMappedCluster)
            .Where(c => c is not (MatterClusterMapper.ClusterDescriptor or MatterClusterMapper.ClusterPowerSource))
            .Order()
            .ToList();

    private static bool Takes(AbsorptionMode mode, ChannelCandidate candidate)
    {
        if (mode.IsHostType(candidate.DeviceTypes)) return false;
        var typed = TypedFeatures(candidate);
        return typed.Any(mode.Controlling.Contains) && typed.All(mode.Carried.Contains);
    }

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
        if (endpoints.Any(e => e.DeviceTypes.Any(t => t is MatterClusterMapper.DeviceTypeAggregator or MatterClusterMapper.DeviceTypeBridgedNode)))
            return [];

        var byId = endpoints.GroupBy(e => e.EndpointId).ToDictionary(g => g.Key, g => g.First());
        var members = new Dictionary<(ushort Host, string Kind), List<StoredComposedMember>>();
        foreach (var child in endpoints.Where(e => e.EndpointId != 0).OrderBy(e => e.EndpointId))
        {
            foreach (var mode in Modes.Where(m => Takes(m, child)))
            {
                if (NearestHost(child.EndpointId, endpoints) is not { } hostId || !byId.TryGetValue(hostId, out var host)) break;
                if (!mode.Hosts(host)) break;
                if (!members.TryGetValue((hostId, mode.Kind), out var list)) members[(hostId, mode.Kind)] = list = [];
                list.Add(new StoredComposedMember(
                    child.EndpointId, TypedFeatures(child).ToArray(), child.DeviceTypes.ToArray()));
                break;
            }
        }

        return members.OrderBy(m => m.Key.Host)
            .Select(m => new StoredComposition(m.Key.Host, [.. m.Value], m.Key.Kind))
            .ToList();
    }
}
