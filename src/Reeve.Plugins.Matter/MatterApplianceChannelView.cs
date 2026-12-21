using System.Globalization;
using System.Text.Json;
using Reeve.Contracts.Devices.Canonical;
using Reeve.PluginAbstractions;

namespace Reeve.Plugins.Matter;

internal readonly record struct ApplianceChannelSource(
    ushort EndpointId, string? Label, IReadOnlyDictionary<uint, string> Clusters);

internal static class MatterApplianceChannelView
{
    public const string IsOn = "isOn";
    public const string TargetTemperature = "targetTemperature";
    public const string CurrentTemperature = "currentTemperature";
    public const string TemperatureLevel = "temperatureLevel";

    public const uint CommandSetTemperature = 0x00;

    private const string AttrSetpoint = "0";
    private const string AttrMinTemperature = "1";
    private const string AttrMaxTemperature = "2";
    private const string AttrStep = "3";
    private const string AttrSelectedLevel = "4";
    private const string AttrSupportedLevels = "5";
    private const string AttrMeasuredValue = "0";
    private const double CentiDegree = 100.0;

    public static string DefaultLabel(ushort endpointId) => MatterStrips.DefaultLabel(endpointId);

    private readonly record struct MemberSource(
        uint ClusterId, bool Controls, Func<IReadOnlyDictionary<uint, string>, IEnumerable<DiscoveredChannelMember>> Declares);

    private static readonly MemberSource[] Sources =
    [
        new(MatterClusterMapper.ClusterOnOff, true, _ => [new DiscoveredChannelMember(IsOn, IsOn, "Is on", true)]),
        new(MatterClusterMapper.ClusterTemperatureMeasurement, false, DeclareCurrentTemperature),
        new(MatterClusterMapper.ClusterTemperatureControl, true, DeclareControl),
    ];

    public static IReadOnlySet<uint> CarriedClusters { get; } = Sources.Select(s => s.ClusterId).ToHashSet();

    public static IReadOnlySet<uint> ControllingClusters { get; } = Sources.Where(s => s.Controls).Select(s => s.ClusterId).ToHashSet();

    public static IReadOnlyList<DiscoveredChannelMember> Declare(IReadOnlyDictionary<uint, string> clusters) =>
        Sources.Where(s => clusters.ContainsKey(s.ClusterId)).SelectMany(s => s.Declares(clusters)).ToList();

    private static IEnumerable<DiscoveredChannelMember> DeclareCurrentTemperature(IReadOnlyDictionary<uint, string> clusters)
    {
        if (MatterClusterMapper.ClusterExposesAttribute(clusters[MatterClusterMapper.ClusterTemperatureMeasurement], AttrMeasuredValue))
            yield return new DiscoveredChannelMember(CurrentTemperature, CurrentTemperature, "Current temperature", false);
    }

    private static IEnumerable<DiscoveredChannelMember> DeclareControl(IReadOnlyDictionary<uint, string> clusters)
    {
        var control = clusters[MatterClusterMapper.ClusterTemperatureControl];
        var writable = MatterClusterMapper.ClusterAcceptsCommand(control, CommandSetTemperature);
        if (MatterClusterMapper.ClusterExposesAttribute(control, AttrSetpoint))
        {
            var (min, max, step) = TemperatureRange(control);
            yield return new DiscoveredChannelMember(
                TargetTemperature, TargetTemperature, "Target temperature", writable, min, max, step);
        }

        if (SupportedLevels(control) is { Count: > 0 } levels)
            yield return new DiscoveredChannelMember(
                TemperatureLevel, TemperatureLevel, "Temperature level", writable, AllowedValues: levels);
    }

    public static IReadOnlyList<DiscoveredApplianceChannel> Channels(IEnumerable<ApplianceChannelSource> sources) =>
        Labelled(sources)
            .Select(s => new DiscoveredApplianceChannel(s.EndpointId, s.Label!)
            {
                SourceId = $"ep{s.EndpointId}",
                Members = Declare(s.Clusters),
            })
            .ToList();

    public static IReadOnlyList<ApplianceChannel> State(IEnumerable<ApplianceChannelSource> sources) =>
        Labelled(sources)
            .Select(s => new ApplianceChannel(s.EndpointId, s.Label)
            {
                TargetTemperature = Setpoint(s.Clusters),
                CurrentTemperature = Measured(s.Clusters),
                TemperatureLevel = Level(s.Clusters),
                IsOn = MatterStrips.ReadOn(s.Clusters),
            })
            .ToList();

    public static IReadOnlyList<ApplianceChannelSource> Labelled(IEnumerable<ApplianceChannelSource> sources)
    {
        var named = sources
            .Select(s => s with { Label = string.IsNullOrWhiteSpace(s.Label) ? DefaultLabel(s.EndpointId) : s.Label.Trim() })
            .OrderBy(s => s.EndpointId)
            .ToList();
        var repeated = named.GroupBy(s => s.Label, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return named.Select(s => repeated.Contains(s.Label!) ? s with { Label = $"{s.Label} ({s.EndpointId})" } : s).ToList();
    }

    private static double? Number(string? json, string attribute)
    {
        var root = MatterJson.Root(json);
        return root.ValueKind == JsonValueKind.Object && root.TryGetProperty(attribute, out var value)
            && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number)
                ? number
                : null;
    }

    private static (double? Min, double? Max, double? Step) TemperatureRange(string? control) =>
        (Number(control, AttrMinTemperature) / CentiDegree, Number(control, AttrMaxTemperature) / CentiDegree,
            Number(control, AttrStep) / CentiDegree);

    private static List<string>? SupportedLevels(string? control)
    {
        var root = MatterJson.Root(control);
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(AttrSupportedLevels, out var list)
            || list.ValueKind != JsonValueKind.Array) return null;
        var levels = list.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!)
            .Where(l => !string.IsNullOrWhiteSpace(l)).ToList();
        return levels.Count == list.GetArrayLength() && levels.Distinct(StringComparer.Ordinal).Count() == levels.Count ? levels : null;
    }

    private static double? Setpoint(IReadOnlyDictionary<uint, string> clusters) =>
        clusters.TryGetValue(MatterClusterMapper.ClusterTemperatureControl, out var control)
            ? Number(control, AttrSetpoint) / CentiDegree
            : null;

    private static double? Measured(IReadOnlyDictionary<uint, string> clusters) =>
        clusters.TryGetValue(MatterClusterMapper.ClusterTemperatureMeasurement, out var measured)
            ? Number(measured, AttrMeasuredValue) / CentiDegree
            : null;

    private static string? Level(IReadOnlyDictionary<uint, string> clusters)
    {
        if (!clusters.TryGetValue(MatterClusterMapper.ClusterTemperatureControl, out var control)) return null;
        var levels = SupportedLevels(control);
        return Number(control, AttrSelectedLevel) is { } index && levels is not null && index >= 0 && index < levels.Count
            && double.IsInteger(index)
                ? levels[(int)index]
                : null;
    }

    private static bool OnStep(double celsius, double? min, double? step)
    {
        if (step is not { } width || width <= 0) return true;
        var stepCenti = (long)Math.Round(width * CentiDegree);
        return stepCenti <= 0 || (long)Math.Round((celsius - (min ?? 0)) * CentiDegree) % stepCenti == 0;
    }

    internal readonly record struct ChannelAction(ushort EndpointId, uint ClusterId, uint? CommandId, string Json);

    private const string ChannelKeyPrefix = "appliance.channels[";

    public static bool IsChannelKey(string key) => key.StartsWith(ChannelKeyPrefix, StringComparison.Ordinal);

    public static IReadOnlyList<ChannelAction> Plan(
        DeviceCommand command, IReadOnlyCollection<ApplianceChannelSource> channels)
    {
        var actions = new List<ChannelAction>();
        var named = new HashSet<(int, string)>();
        foreach (var value in command.Values.Where(v => IsChannelKey(v.Key)))
        {
            if (!CanonicalPropertyKey.TryParseMember(value.Key, out _, out var number, out var descriptor))
                throw new MatterCommandNotTranslatableException($"'{value.Key}' is not a member of an appliance channel; nothing was sent.");
            var member = descriptor.Key[(descriptor.Key.LastIndexOf('.') + 1)..];
            if (channels.Cast<ApplianceChannelSource?>().FirstOrDefault(c => c!.Value.EndpointId == number) is not { } channel)
                throw new MatterCommandNotTranslatableException(
                    $"Channel {number} is not a channel of this appliance (channels: {string.Join(", ", channels.Select(c => c.EndpointId).Order())}); nothing was sent.");
            var declared = Declare(channel.Clusters).FirstOrDefault(m => m.Member == member);
            if (declared is null || !declared.IsControllable)
                throw new MatterCommandNotTranslatableException(
                    $"Channel {number} does not offer '{member}' for writing; nothing was sent.");
            if (!named.Add((number, member)))
                throw new MatterCommandNotTranslatableException($"'{value.Key}' is named twice in one command; nothing was sent.");

            actions.Add(PlanAction(value, channel, declared, member));
        }

        var doubled = actions.Where(a => a.CommandId is not null).GroupBy(a => a.EndpointId).FirstOrDefault(g => g.Count() > 1);
        if (doubled is not null)
            throw new MatterCommandNotTranslatableException(
                $"Channel {doubled.Key} is given a target temperature and a level in one command; nothing was sent.");
        return actions;
    }

    private static ChannelAction PlanAction(
        DeviceCommandValue value, ApplianceChannelSource channel, DiscoveredChannelMember declared, string member)
    {
        var endpoint = channel.EndpointId;
        var number = channel.EndpointId;
        switch (member)
        {
            case IsOn when value.Kind == CapabilityKind.Toggle && value.BoolValue is { } on:
                return new ChannelAction(endpoint, MatterClusterMapper.ClusterOnOff, null, on ? "true" : "false");
            case TargetTemperature when value.Kind == CapabilityKind.Number && value.NumberValue is { } celsius:
                if (celsius < declared.MinValue || celsius > declared.MaxValue)
                    throw new MatterCommandNotTranslatableException(
                        $"{celsius} is outside the range {declared.MinValue} to {declared.MaxValue} of channel {number}; nothing was sent.");
                if (!OnStep(celsius, declared.MinValue, declared.Step))
                    throw new MatterCommandNotTranslatableException(
                        $"{celsius} is not a step of {declared.Step} from {declared.MinValue ?? 0} on channel {number}; nothing was sent.");
                return new ChannelAction(
                    endpoint, MatterClusterMapper.ClusterTemperatureControl, CommandSetTemperature,
                    $"{{\"0\":{Math.Round(celsius * CentiDegree).ToString(CultureInfo.InvariantCulture)}}}");
            case TemperatureLevel when value.TokenValue is { } token:
                var index = declared.AllowedValues!.ToList().IndexOf(token);
                if (index < 0)
                    throw new MatterCommandNotTranslatableException(
                        $"'{token}' is not a temperature level of channel {number}; nothing was sent.");
                return new ChannelAction(
                    endpoint, MatterClusterMapper.ClusterTemperatureControl, CommandSetTemperature,
                    $"{{\"1\":{index.ToString(CultureInfo.InvariantCulture)}}}");
            default:
                throw new MatterCommandNotTranslatableException(
                    $"'{value.Key}' carries a value of the wrong kind; nothing was sent.");
        }
    }
}
