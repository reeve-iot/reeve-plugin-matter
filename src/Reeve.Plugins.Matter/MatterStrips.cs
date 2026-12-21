using System.Globalization;
using System.Text.Json;
using Reeve.Contracts.Devices.Canonical;
using Reeve.PluginAbstractions;

namespace Reeve.Plugins.Matter;

internal readonly record struct MatterStripMember(
    ushort EndpointId, string Label, IReadOnlyList<DiscoveredChannelMember>? Members = null);

internal static class MatterStrips
{
    internal const uint ClusterFixedLabel = 0x0040;
    internal const uint ClusterUserLabel = 0x0041;

    private const int PreFoldChannelNumber = 1;

    public static ushort AnchorOf(IReadOnlyCollection<ushort> endpoints) => endpoints.Min();

    public static DiscoveredSwitchDevice Build(
        ulong nodeId, DiscoveredSwitchDevice anchorTemplate, IReadOnlyList<MatterStripMember> members,
        IReadOnlyCollection<ushort> previous)
    {
        var (anchorSource, channels, replacements) = Plan(nodeId, members, previous);
        return anchorTemplate with { SourceId = anchorSource, Channels = channels, Replacements = replacements };
    }

    public static DiscoveredOutletDevice Build(
        ulong nodeId, DiscoveredOutletDevice anchorTemplate, IReadOnlyList<MatterStripMember> members,
        IReadOnlyCollection<ushort> previous)
    {
        var (anchorSource, channels, replacements) = Plan(nodeId, members, previous);
        return anchorTemplate with
        {
            SourceId = anchorSource, Channels = channels, Replacements = replacements,
            PowerWatts = null, VoltageVolts = null, CurrentAmperes = null, EnergyKWh = null,
        };
    }

    public static DiscoveredOutletDevice BuildAsOutlet(
        ulong nodeId, DiscoveredSwitchDevice anchorTemplate, IReadOnlyList<MatterStripMember> members,
        IReadOnlyCollection<ushort> previous) =>
        Build(nodeId,
            new DiscoveredOutletDevice(anchorTemplate.SourceId, anchorTemplate.FriendlyName, anchorTemplate.SourceTopic,
                anchorTemplate.Channels, UnmappedProperties: anchorTemplate.UnmappedProperties),
            members, previous);

    private static (string AnchorSource, List<DiscoveredSwitchChannel> Channels, List<SourceChannelReplacement> Replacements) Plan(
        ulong nodeId, IReadOnlyList<MatterStripMember> members, IReadOnlyCollection<ushort> previous)
    {
        var ordered = Labelled(members).OrderBy(m => m.EndpointId).ToList();
        var anchor = ordered[0].EndpointId;
        var anchorSource = MatterPlugin.DeviceSourceId(nodeId, anchor);

        var channels = ordered
            .Select(m => new DiscoveredSwitchChannel(m.EndpointId, m.Label, "on_off", true)
            {
                SourceId = $"ep{m.EndpointId}",
                Members = m.Members is { Count: > 0 } ? m.Members : null,
            })
            .ToList();

        var oldAnchor = previous.Count > 0 ? previous.Min() : (ushort?)null;
        var replacements = new List<SourceChannelReplacement>();

        foreach (var m in ordered.Skip(1).Where(m => m.EndpointId != oldAnchor))
            replacements.Add(new SourceChannelReplacement(
                MatterPlugin.DeviceSourceId(nodeId, m.EndpointId), OldChannelSourceId: null, anchorSource, m.EndpointId)
            { OldChannelNumber = PreFoldChannelNumber });

        if (oldAnchor is { } moved && moved != anchor)
        {
            var oldSource = MatterPlugin.DeviceSourceId(nodeId, moved);
            foreach (var m in ordered.Where(m => previous.Contains(m.EndpointId)))
                replacements.Add(new SourceChannelReplacement(oldSource, OldChannelSourceId: null, anchorSource, m.EndpointId)
                { OldChannelNumber = m.EndpointId });
        }

        return (anchorSource, channels, replacements);
    }

    private static List<MatterStripMember> Labelled(IReadOnlyList<MatterStripMember> members)
    {
        var named = members
            .Select(m => m with { Label = string.IsNullOrWhiteSpace(m.Label) ? DefaultLabel(m.EndpointId) : m.Label.Trim() })
            .ToList();
        var repeated = named.GroupBy(m => m.Label, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return named
            .Select(m => repeated.Contains(m.Label) ? m with { Label = $"{m.Label} ({m.EndpointId})" } : m)
            .ToList();
    }

    public static string DefaultLabel(ushort endpointId) => $"Endpoint {endpointId.ToString(CultureInfo.InvariantCulture)}";

    public static string? PickLabel(string? userLabelJson, string? fixedLabelJson) =>
        PickFrom(userLabelJson) ?? PickFrom(fixedLabelJson);

    private static string? PickFrom(string? labelClusterJson)
    {
        var pairs = ReadLabelList(labelClusterJson);
        foreach (var key in new[] { "name", "label", "title" })
        {
            var hit = pairs.FirstOrDefault(p => string.Equals(p.Key, key, StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrWhiteSpace(hit.Value)) return hit.Value.Trim();
        }

        return pairs.Count == 1 && !string.IsNullOrWhiteSpace(pairs[0].Value) ? pairs[0].Value.Trim() : null;
    }

    private static List<KeyValuePair<string, string>> ReadLabelList(string? clusterJson)
    {
        var pairs = new List<KeyValuePair<string, string>>();
        if (string.IsNullOrWhiteSpace(clusterJson)) return pairs;
        try
        {
            using var doc = JsonDocument.Parse(clusterJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("0", out var list)
                || list.ValueKind != JsonValueKind.Array)
                return pairs;
            foreach (var entry in list.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object) continue;
                var key = Field(entry, "0", "label");
                var value = Field(entry, "1", "value");
                if (key is not null && value is not null) pairs.Add(new KeyValuePair<string, string>(key, value));
            }
        }
        catch (JsonException)
        {
        }

        return pairs;
    }

    private static string? Field(JsonElement entry, string id, string name) =>
        (entry.TryGetProperty(id, out var byId) ? byId : entry.TryGetProperty(name, out var byName) ? byName : default)
            is { ValueKind: JsonValueKind.String } text ? text.GetString() : null;

    public static bool? ReadOn(IReadOnlyDictionary<uint, string> snapshot)
    {
        if (!snapshot.TryGetValue(MatterClusterMapper.ClusterOnOff, out var json) || string.IsNullOrEmpty(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                   && doc.RootElement.TryGetProperty("0", out var on)
                   && on.ValueKind is JsonValueKind.True or JsonValueKind.False
                ? on.GetBoolean()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static IReadOnlyList<SwitchChannel>? ChannelsOf(
        IReadOnlyList<ushort> members, Func<ushort, IReadOnlyDictionary<uint, string>> snapshotOf)
    {
        var channels = new List<SwitchChannel>(members.Count);
        foreach (var endpoint in members)
        {
            if (ReadOn(snapshotOf(endpoint)) is not { } on) return null;
            channels.Add(new SwitchChannel(endpoint, on));
        }

        return channels;
    }

    public static IReadOnlyList<OutletChannel>? OutletChannelsOf(
        IReadOnlyList<ushort> members, Func<ushort, IReadOnlyDictionary<uint, string>> snapshotOf,
        Func<ushort, uint> deviceTypeOf)
    {
        var channels = new List<OutletChannel>(members.Count);
        foreach (var endpoint in members)
        {
            var snapshot = snapshotOf(endpoint);
            if (ReadOn(snapshot) is not { } on) return null;
            channels.Add(new OutletChannel(endpoint, on, MatterStateTranslator.ReadPowerSpec(snapshot), null)
            {
                Brightness = MatterOutletBrightness.Percent(deviceTypeOf(endpoint), snapshot),
            });
        }

        return channels;
    }

    public readonly record struct StripWrite(ushort EndpointId, bool? On, double? Brightness);

    public static IReadOnlyList<StripWrite> ResolveCommand(DeviceCommand command, IReadOnlyCollection<ushort> members)
    {
        if (command.Values.Count == 0)
            throw new MatterCommandNotTranslatableException("The switch command carries no value.");

        var targets = new Dictionary<ushort, StripWrite>();
        foreach (var value in command.Values)
        {
            var isOn = value.Kind == CapabilityKind.Toggle && value.BoolValue is not null
                && CanonicalPropertyKey.TryParse(value.Key, out var onPath, out var onChannel, out _)
                && onPath is "switch" or "outlet";
            var isBrightness = value.Kind == CapabilityKind.Number && value.NumberValue is not null
                && CanonicalPropertyKey.TryParseMember(value.Key, out var brightnessPath, out var brightnessChannel, out var member)
                && brightnessPath == "outlet" && member.Key.EndsWith("." + MatterOutletBrightness.Member, StringComparison.Ordinal);
            if (!isOn && !isBrightness)
                throw new MatterCommandNotTranslatableException(
                    $"'{value.Key}' is not an on/off or brightness channel of this switch; nothing was sent.");

            CanonicalPropertyKey.TryParseMember(value.Key, out _, out var channel, out _);
            if (isOn) CanonicalPropertyKey.TryParse(value.Key, out _, out channel, out _);

            if (channel < 0 || channel > ushort.MaxValue || !members.Contains((ushort)channel))
                throw new MatterCommandNotTranslatableException(
                    $"Channel {channel} is not a channel of this switch (channels: {string.Join(", ", members.Order())}); nothing was sent.");

            var endpoint = (ushort)channel;
            var held = targets.GetValueOrDefault(endpoint, new StripWrite(endpoint, null, null));
            if (isOn ? held.On is not null : held.Brightness is not null)
                throw new MatterCommandNotTranslatableException(
                    $"Channel {channel} is named twice in one command; nothing was sent.");
            targets[endpoint] = isOn ? held with { On = value.BoolValue } : held with { Brightness = value.NumberValue };
        }

        return [.. targets.Values];
    }
}
