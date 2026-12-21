using Reeve.PluginAbstractions;

namespace Reeve.Plugins.Matter;

internal static class MatterOutletBrightness
{
    public const string Member = "brightness";

    private const string AttrCurrentLevel = "0";
    private const string AttrMinLevel = "2";
    private const string AttrMaxLevel = "3";
    private const int ZclLevelMax = 254;

    public static bool Offers(uint deviceTypeId, IReadOnlyDictionary<uint, string> clusters) =>
        deviceTypeId == MatterClusterMapper.DeviceTypeDimmablePlugInUnit
        && clusters.ContainsKey(MatterClusterMapper.ClusterLevelControl);

    public static DiscoveredChannelMember? Declare(uint deviceTypeId, IReadOnlyDictionary<uint, string> clusters)
    {
        if (!Offers(deviceTypeId, clusters)) return null;
        var (min, max) = Range(clusters);
        return new DiscoveredChannelMember(Member, Member, "Brightness", true, min, max, 1);
    }

    public static (int Min, int Max) Range(IReadOnlyDictionary<uint, string> clusters)
    {
        var minLevel = Level(clusters, AttrMinLevel) ?? 1;
        var maxLevel = Level(clusters, AttrMaxLevel) ?? ZclLevelMax;
        return (MatterStateTranslator.ZclLevelToPercent(minLevel), MatterStateTranslator.ZclLevelToPercent(maxLevel));
    }

    public static int? Percent(uint deviceTypeId, IReadOnlyDictionary<uint, string> clusters) =>
        Offers(deviceTypeId, clusters) && Level(clusters, AttrCurrentLevel) is { } level
            ? MatterStateTranslator.ZclLevelToPercent(level)
            : null;

    public static IReadOnlyList<MatterCommandTranslator.ClusterWrite> Write(
        uint deviceTypeId, IReadOnlyDictionary<uint, string>? clusters, double percent)
    {
        if (clusters is null || !Offers(deviceTypeId, clusters))
            throw new MatterCommandNotTranslatableException(
                "This outlet channel has no brightness; nothing was sent.");

        var (min, max) = Range(clusters);
        if (percent < 0 || percent > 100 || (percent > 0 && (percent < min || percent > max)))
            throw new MatterCommandNotTranslatableException(
                $"Brightness {percent} is outside the channel's range {min} to {max}; nothing was sent.");

        return percent <= 0
            ? [new MatterCommandTranslator.ClusterWrite(MatterClusterMapper.ClusterOnOff, 0, "false")]
            : [new MatterCommandTranslator.ClusterWrite(
                MatterClusterMapper.ClusterLevelControl, 0,
                Math.Max(1, MatterCommandTranslator.PercentToZclLevel(percent)).ToString(System.Globalization.CultureInfo.InvariantCulture))];
    }

    private static double? Level(IReadOnlyDictionary<uint, string> clusters, string attribute)
    {
        if (!clusters.TryGetValue(MatterClusterMapper.ClusterLevelControl, out var json)) return null;
        var root = MatterJson.Root(json);
        return root.ValueKind == System.Text.Json.JsonValueKind.Object
            && root.TryGetProperty(attribute, out var value)
            && value.ValueKind == System.Text.Json.JsonValueKind.Number && value.TryGetDouble(out var number)
                ? number
                : null;
    }
}
