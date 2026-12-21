using System.Text.Json;
using Reeve.Contracts.Devices.Canonical;
using Reeve.PluginAbstractions;

namespace Reeve.Plugins.Matter;

internal static class MatterVideoPlayer
{
    public const string IsOnKey = "mediaplayer.isOn";
    public const string CommandKey = "mediaplayer.command";

    private const string AttrCurrentState = "0";
    private const string AttrDuration = "2";
    private const string AttrSampledPosition = "3";
    private const string FieldPosition = "1";
    private const double MillisecondsPerSecond = 1000.0;

    private static readonly IReadOnlyDictionary<int, string> StateTokens = new Dictionary<int, string>
    {
        [0] = MediaPlayerStateTokens.Playing,
        [1] = MediaPlayerStateTokens.Paused,
        [2] = MediaPlayerStateTokens.Idle,
        [3] = MediaPlayerStateTokens.Buffering,
    };

    private static readonly IReadOnlyList<(uint CommandId, string Verb)> Verbs =
    [
        (0x00, MediaPlayerCommandTokens.Play),
        (0x01, MediaPlayerCommandTokens.Pause),
        (0x02, MediaPlayerCommandTokens.Stop),
        (0x05, MediaPlayerCommandTokens.Next),
        (0x04, MediaPlayerCommandTokens.Previous),
    ];

    public static bool Publishes(IReadOnlyDictionary<uint, string> clusters) =>
        clusters.ContainsKey(MatterClusterMapper.ClusterOnOff) || clusters.ContainsKey(MatterClusterMapper.ClusterMediaPlayback);

    public static List<string> AcceptedVerbs(string? playbackJson) =>
        Verbs.Where(v => MatterClusterMapper.ClusterAcceptsCommand(playbackJson, v.CommandId)).Select(v => v.Verb).ToList();

    public static DiscoveredEnumFeature? DeclareState(string? playbackJson) =>
        MatterClusterMapper.ClusterExposesAttribute(playbackJson, AttrCurrentState)
            ? new DiscoveredEnumFeature("playback_state", "Playback", false, [.. StateTokens.Values])
            : null;

    public static DiscoveredEnumFeature? DeclareCommand(string? playbackJson) =>
        AcceptedVerbs(playbackJson) is { Count: > 0 } verbs ? new DiscoveredEnumFeature("playback_command", "Command", true, verbs) : null;

    public static DiscoveredNumericFeature? DeclarePosition(string? playbackJson) =>
        MatterClusterMapper.ClusterExposesAttribute(playbackJson, AttrSampledPosition)
            ? new DiscoveredNumericFeature("sampled_position", "Position", false, 0, null, 1, "s")
            : null;

    public static DiscoveredNumericFeature? DeclareDuration(string? playbackJson) =>
        MatterClusterMapper.ClusterExposesAttribute(playbackJson, AttrDuration)
            ? new DiscoveredNumericFeature("duration", "Duration", false, 0, null, 1, "s")
            : null;

    public static string? ReadState(IReadOnlyDictionary<uint, string> snapshot) =>
        Number(snapshot, AttrCurrentState) is { } state && StateTokens.TryGetValue((int)state, out var token) ? token : null;

    public static double? ReadDuration(IReadOnlyDictionary<uint, string> snapshot) =>
        Number(snapshot, AttrDuration) is { } ms && ms >= 0 ? ms / MillisecondsPerSecond : null;

    public static double? ReadPosition(IReadOnlyDictionary<uint, string> snapshot)
    {
        var root = MatterJson.Root(snapshot.GetValueOrDefault(MatterClusterMapper.ClusterMediaPlayback));
        return root.ValueKind == JsonValueKind.Object && root.TryGetProperty(AttrSampledPosition, out var sampled)
            && sampled.ValueKind == JsonValueKind.Object && sampled.TryGetProperty(FieldPosition, out var position)
            && position.ValueKind == JsonValueKind.Number && position.TryGetDouble(out var ms) && ms >= 0
                ? ms / MillisecondsPerSecond
                : null;
    }

    public static MatterCommandTranslator.ClusterInvoke? PlanCommand(DeviceCommand command, IReadOnlyDictionary<uint, string>? snapshot)
    {
        var token = command.Values.FirstOrDefault(v => v.Key == CommandKey)?.TokenValue?.Trim();
        if (token is null || snapshot is null || !snapshot.ContainsKey(MatterClusterMapper.ClusterMediaPlayback)) return null;
        return Verbs.Where(v => v.Verb == token).Select(v => (uint?)v.CommandId).FirstOrDefault() is { } id
            ? new MatterCommandTranslator.ClusterInvoke(
                MatterClusterMapper.ClusterMediaPlayback, id, MatterWriteCommandMapping.EmptyCommandPayload)
            : null;
    }

    private static double? Number(IReadOnlyDictionary<uint, string> snapshot, string attribute)
    {
        var root = MatterJson.Root(snapshot.GetValueOrDefault(MatterClusterMapper.ClusterMediaPlayback));
        return root.ValueKind == JsonValueKind.Object && root.TryGetProperty(attribute, out var value)
            && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number)
                ? number
                : null;
    }
}
