using Reeve.Contracts.Devices.Canonical;
using Reeve.Contracts;
using Reeve.PluginAbstractions;

namespace Reeve.Plugins.Matter;

internal static class MatterCameraMembers
{
    public const string LightFeatureId = MatterClusterMapper.OnOffFeatureId;
    public const string LightBrightnessFeatureId = MatterClusterMapper.CurrentLevelFeatureId;
    public const string LightKey = "camera.light";
    public const string LightBrightnessKey = "camera.lightBrightness";

    private static readonly uint[] Carries =
    [
        MatterClusterMapper.ClusterOnOff,
        MatterClusterMapper.ClusterLevelControl,
        MatterClusterMapper.ClusterSwitch,
    ];

    public static IReadOnlySet<uint> CarriedClusters { get; } = Carries.ToHashSet();

    public static IReadOnlySet<uint> ControllingClusters { get; } =
        new HashSet<uint> { MatterClusterMapper.ClusterOnOff, MatterClusterMapper.ClusterSwitch };

    public static IReadOnlySet<MatterClusterMapper.DeviceClass> ChildClasses { get; } =
        new HashSet<MatterClusterMapper.DeviceClass>
        {
            MatterClusterMapper.DeviceClass.Light,
            MatterClusterMapper.DeviceClass.SceneController,
        };

    public static IReadOnlySet<uint> ConsumedByHost { get; } =
        new HashSet<uint> { MatterClusterMapper.ClusterOccupancySensing };

    public static DiscoveredToggleFeature? DeclareLight(IReadOnlyDictionary<uint, string> clusters) =>
        clusters.ContainsKey(MatterClusterMapper.ClusterOnOff)
            ? new DiscoveredToggleFeature(LightFeatureId, "Light", true)
            : null;

    public static DiscoveredNumericFeature? DeclareLightBrightness(IReadOnlyDictionary<uint, string> clusters)
    {
        if (!clusters.ContainsKey(MatterClusterMapper.ClusterOnOff) || !clusters.ContainsKey(MatterClusterMapper.ClusterLevelControl))
            return null;
        var (min, max) = MatterOutletBrightness.Range(clusters);
        return new DiscoveredNumericFeature(LightBrightnessFeatureId, "Light brightness", true, min, max, 1, "%");
    }

    public static IReadOnlyList<string>? AvailableEventTypes(IReadOnlyDictionary<uint, string> clusters) =>
        clusters.ContainsKey(MatterClusterMapper.ClusterSwitch) ? [DeviceEventTypeTokens.CameraDoorbellPressed] : null;

    public static bool? ReadLight(IReadOnlyDictionary<uint, string> clusters) =>
        clusters.ContainsKey(MatterClusterMapper.ClusterOnOff)
            ? MatterStateTranslator.ReadBool(clusters, MatterClusterMapper.ClusterOnOff, "0")
            : null;

    public static int? ReadBrightness(IReadOnlyDictionary<uint, string> clusters) =>
        clusters.ContainsKey(MatterClusterMapper.ClusterOnOff) ? MatterOutletBrightness.Percent(clusters) : null;

    public static IReadOnlyList<MatterCommandTranslator.ClusterWrite> Write(
        DeviceCommand command, IReadOnlyDictionary<uint, string>? clusters)
    {
        var writes = new List<MatterCommandTranslator.ClusterWrite>();
        foreach (var value in command.Values)
        {
            if (value.Key == LightKey && value.BoolValue is { } on)
            {
                RefuseWithoutLight(clusters, "light");
                writes.Add(new MatterCommandTranslator.ClusterWrite(MatterClusterMapper.ClusterOnOff, 0, on ? "true" : "false"));
            }
            else if (value.Key == LightBrightnessKey && value.NumberValue is { } percent)
            {
                RefuseWithoutLight(clusters, "light brightness");
                if (!clusters!.ContainsKey(MatterClusterMapper.ClusterLevelControl))
                    throw new MatterCommandNotTranslatableException("This camera's light has no brightness; nothing was sent.");
                writes.AddRange(MatterOutletBrightness.Write(clusters, percent));
            }
        }

        return writes;
    }

    private static void RefuseWithoutLight(IReadOnlyDictionary<uint, string>? clusters, string what)
    {
        if (clusters is null || !clusters.ContainsKey(MatterClusterMapper.ClusterOnOff))
            throw new MatterCommandNotTranslatableException($"This camera has no {what}; nothing was sent.");
    }
}
