namespace Reeve.Plugins.Matter;

internal static class MatterTimedInteraction
{
    public const int TimeoutMs = 10_000;

    public static int? TimeoutFor(uint clusterId) => clusterId is
        MatterClusterMapper.ClusterDoorLock
        or MatterClusterMapper.ClusterClosureControl
        or MatterClusterMapper.ClusterClosureDimension
        or MatterClusterMapper.ClusterEnergyEvse
            ? TimeoutMs
            : null;
}
