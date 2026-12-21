using System.Globalization;
using Reeve.Contracts.Devices.Canonical;
using Reeve.PluginAbstractions;

namespace Reeve.Plugins.Matter;

internal static class MatterWaterHeaterBoost
{
    public const string BoostKey = "waterheater.boost";
    public const string BoostDurationKey = "waterheater.boostDuration";
    public const uint CommandBoost = 0x00;
    public const uint CommandCancelBoost = 0x01;
    public const long MinDurationSeconds = 1;
    public const long MaxDurationSeconds = uint.MaxValue;

    private const string AttrBoostState = "5";
    private const int BoostStateActive = 1;

    public static bool IsBoostKey(string key) => key is BoostKey or BoostDurationKey;

    public static (DiscoveredToggleFeature Boost, DiscoveredNumericFeature Duration)? Declare(
        IReadOnlyDictionary<uint, string> clusters)
    {
        var json = clusters.GetValueOrDefault(MatterClusterMapper.ClusterWaterHeaterManagement);
        if (!MatterClusterMapper.ClusterExposesAttribute(json, AttrBoostState)
            || !MatterClusterMapper.ClusterAcceptsCommand(json, CommandBoost))
            return null;
        return (new DiscoveredToggleFeature("boost_state", "Boost", true),
            new DiscoveredNumericFeature("boost_duration", "Boost duration", true, MinDurationSeconds, MaxDurationSeconds, 1, "s"));
    }

    public static bool? ReadBoost(IReadOnlyDictionary<uint, string> snapshot)
    {
        if (!snapshot.TryGetValue(MatterClusterMapper.ClusterWaterHeaterManagement, out var json)) return null;
        var root = MatterJson.Root(json);
        return root.ValueKind == System.Text.Json.JsonValueKind.Object && root.TryGetProperty(AttrBoostState, out var state)
            && state.ValueKind == System.Text.Json.JsonValueKind.Number && state.TryGetInt32(out var value)
                ? value == BoostStateActive
                : null;
    }

    public static MatterCommandTranslator.ClusterInvoke? Plan(
        DeviceCommand command, IReadOnlyDictionary<uint, string> snapshot)
    {
        var boost = command.Values.FirstOrDefault(v => v.Key == BoostKey);
        var duration = command.Values.FirstOrDefault(v => v.Key == BoostDurationKey);
        if (boost is null && duration is null) return null;

        if (!snapshot.ContainsKey(MatterClusterMapper.ClusterWaterHeaterManagement)) return null;
        if (boost?.BoolValue is not { } on)
            throw new MatterCommandNotTranslatableException(
                "A boost duration is sent together with turning the boost on; nothing was sent.");
        if (!on)
            return new MatterCommandTranslator.ClusterInvoke(
                MatterClusterMapper.ClusterWaterHeaterManagement, CommandCancelBoost, MatterWriteCommandMapping.EmptyCommandPayload);

        if (duration?.NumberValue is not { } seconds)
            throw new MatterCommandNotTranslatableException(
                "Turning the boost on needs a boost duration, because the boost command carries one; nothing was sent.");
        if (seconds < MinDurationSeconds || seconds > MaxDurationSeconds || seconds != Math.Floor(seconds))
            throw new MatterCommandNotTranslatableException(
                $"A boost duration is a whole number of seconds from {MinDurationSeconds} to {MaxDurationSeconds}, not {seconds}; nothing was sent.");
        return new MatterCommandTranslator.ClusterInvoke(
            MatterClusterMapper.ClusterWaterHeaterManagement, CommandBoost,
            $"{{\"0\":{{\"0\":{((long)seconds).ToString(CultureInfo.InvariantCulture)}}}}}");
    }
}
