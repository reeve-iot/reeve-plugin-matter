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
    string Kind, MatterClusterMapper.DeviceClass HostClass, IReadOnlySet<uint> Carried, IReadOnlySet<uint> Controlling,
    bool OneOfEach, IReadOnlySet<uint> HostConsumes, IReadOnlySet<MatterClusterMapper.DeviceClass>? ChildClasses,
    bool HostServesItsClass)
{
    public bool IsHostType(IReadOnlyList<uint> deviceTypes) => MatterClusterMapper.ClassifiesAs(deviceTypes, HostClass);

    public bool Hosts(ChannelCandidate candidate) =>
        IsHostType(candidate.DeviceTypes) && KeepsItsType(candidate) && (!HostServesItsClass || ServesItsClass(candidate));

    public bool IsFeaturelessHost(ChannelCandidate candidate) =>
        HostServesItsClass && IsHostType(candidate.DeviceTypes) && !ServesItsClass(candidate);

    public bool AcceptsChild(ChannelCandidate candidate) =>
        ChildClasses is null
        || !MatterClusterMapper.TryResolveClassifyingDeviceType(candidate.DeviceTypes, out var classifying)
        || MatterClusterMapper.DeclaredClass(classifying) is not { } declared
        || ChildClasses.Contains(declared);

    private bool ServesItsClass(ChannelCandidate candidate) => MatterClusterMapper.ClassOfClusters(Own(candidate)) == HostClass;

    private static List<uint> Own(ChannelCandidate candidate) =>
        candidate.Clusters
            .Where(MatterClusterMapper.IsMappedCluster)
            .Where(c => c is not (MatterClusterMapper.ClusterDescriptor or MatterClusterMapper.ClusterPowerSource))
            .ToList();

    private bool KeepsItsType(ChannelCandidate host)
    {
        var own = Own(host);
        return !own.Any(c => MatterClusterMapper.ProjectsTypedField(c) && !HostConsumes.Contains(c))
            && (OneOfEach || MatterClusterMapper.ClassOfClusters(own) is null || own.All(Carried.Contains));
    }
}

internal static class MatterAbsorption
{
    public const string ChannelsKind = "channels";
    public const string MembersKind = "members";

    private static readonly IReadOnlyList<AbsorptionMode> Modes =
    [
        new(ChannelsKind,
            MatterClusterMapper.DeviceClass.Appliance,
            MatterApplianceChannelView.CarriedClusters,
            MatterApplianceChannelView.ControllingClusters,
            false,
            new HashSet<uint>(),
            null,
            false),
        new(MembersKind,
            MatterClusterMapper.DeviceClass.Camera,
            MatterCameraMembers.CarriedClusters,
            MatterCameraMembers.ControllingClusters,
            true,
            MatterCameraMembers.ConsumedByHost,
            MatterCameraMembers.ChildClasses,
            true),
    ];

    public static bool IsChannelComposition(StoredComposition composition) => composition.Kind == ChannelsKind;

    public static bool IsMemberComposition(StoredComposition composition) => composition.Kind == MembersKind;

    public static bool IsAbsorbed(StoredComposition composition) => composition.Kind is not null;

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
        if (mode.IsHostType(candidate.DeviceTypes) || !mode.AcceptsChild(candidate)) return false;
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

    private static ChannelCandidate? SoleServingPart(
        AbsorptionMode mode, ChannelCandidate featureless, IReadOnlyCollection<ChannelCandidate> endpoints)
    {
        var serving = endpoints
            .Where(e => e.EndpointId != 0 && featureless.Parts is { } parts && parts.Contains(e.EndpointId) && mode.Hosts(e))
            .Take(2)
            .ToList();
        return serving.Count == 1 ? serving[0] : null;
    }

    private static bool TryPlace(
        AbsorptionMode mode, ChannelCandidate child, IReadOnlyCollection<ChannelCandidate> endpoints,
        Dictionary<ushort, ChannelCandidate> byId, Dictionary<(ushort Host, string Kind), List<StoredComposedMember>> members,
        Dictionary<(ushort Host, string Kind), HashSet<uint>> used)
    {
        if (NearestHost(child.EndpointId, endpoints) is not { } nearestId || !byId.TryGetValue(nearestId, out var host)) return false;
        if (mode.IsFeaturelessHost(host) && SoleServingPart(mode, host, endpoints) is { } served) host = served;
        if (!mode.Hosts(host)) return false;
        var hostId = host.EndpointId;
        var typed = TypedFeatures(child);
        if (!used.TryGetValue((hostId, mode.Kind), out var taken))
            used[(hostId, mode.Kind)] = taken = mode.OneOfEach ? [.. TypedFeatures(host)] : [];
        if (mode.OneOfEach && typed.Any(taken.Contains)) return false;
        taken.UnionWith(typed);
        if (!members.TryGetValue((hostId, mode.Kind), out var list)) members[(hostId, mode.Kind)] = list = [];
        var carried = child.Clusters.Contains(MatterClusterMapper.ClusterPowerSource)
            ? typed.Append(MatterClusterMapper.ClusterPowerSource).ToArray()
            : typed.ToArray();
        list.Add(new StoredComposedMember(child.EndpointId, carried, child.DeviceTypes.ToArray()));
        return true;
    }

    public static IReadOnlyList<StoredComposition> Decide(IReadOnlyCollection<ChannelCandidate> endpoints)
    {
        if (endpoints.Any(e => e.DeviceTypes.Any(t => t is MatterClusterMapper.DeviceTypeAggregator or MatterClusterMapper.DeviceTypeBridgedNode)))
            return [];

        var byId = endpoints.GroupBy(e => e.EndpointId).ToDictionary(g => g.Key, g => g.First());
        var members = new Dictionary<(ushort Host, string Kind), List<StoredComposedMember>>();
        var used = new Dictionary<(ushort Host, string Kind), HashSet<uint>>();
        foreach (var child in endpoints.Where(e => e.EndpointId != 0).OrderBy(e => e.EndpointId))
        {
            foreach (var mode in Modes.Where(m => Takes(m, child)))
            {
                if (TryPlace(mode, child, endpoints, byId, members, used)) break;
            }
        }

        return members.OrderBy(m => m.Key.Host)
            .Select(m => new StoredComposition(m.Key.Host, [.. m.Value], m.Key.Kind))
            .ToList();
    }
}
