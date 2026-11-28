namespace Reeve.Plugins.Matter.Tests;

internal static class AdapterLinkAddresses
{
    public const string Root = "link";

    public static string MatterClusterSubscribe(string adapterType, string instanceId) => Path(adapterType, instanceId, "matter/cluster/subscribe");
    public static string MatterClusterEvent(string adapterType, string instanceId) => Path(adapterType, instanceId, "matter/cluster/event");
    public static string MatterThreadStatus(string adapterType, string instanceId) => Path(adapterType, instanceId, "matter/thread/status");
    public static string MatterIcdCheckin(string adapterType, string instanceId) => Path(adapterType, instanceId, "matter/icd/checkin");
    public static string MatterRequest(string adapterType, string instanceId, string command) => Path(adapterType, instanceId, $"commands/{command}");

    private static string Path(string adapterType, string instanceId, string sub) =>
        $"{Root}/{adapterType}/{instanceId}/{sub}";
}
