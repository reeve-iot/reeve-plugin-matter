using System.Text.Json;
using Reeve.Contracts.Devices.Canonical;

namespace Reeve.Plugins.Matter;

internal static class MatterThermostatMembers
{
    public const string AttrRunningState = "41";
    public const string AttrActivePresetHandle = "78";
    public const string AttrPresets = "80";
    public const string AttrFeatureMap = "65532";
    public const uint CommandSetActivePreset = 0x06;
    public const string PresetHandleField = "0";
    private const string PresetScenarioField = "1";
    private const uint FeaturePresets = 0x100;

    public const string AttrFanMode = "0";
    public const string AttrFanModeSequence = "1";

    private const int RunningHeat = 0b0001001;
    private const int RunningCool = 0b0010010;
    private const int RunningFan = 0b1100100;

    private static readonly IReadOnlyDictionary<int, string> PresetTokenOfScenario = new Dictionary<int, string>
    {
        [1] = ClimatePresetTokens.Home,
        [2] = ClimatePresetTokens.Away,
        [3] = ClimatePresetTokens.Sleep,
    };

    private static readonly IReadOnlyDictionary<int, string[]> FanModesOfSequence = new Dictionary<int, string[]>
    {
        [0] = [ClimateFanModeTokens.Low, ClimateFanModeTokens.Medium, ClimateFanModeTokens.High],
        [1] = [ClimateFanModeTokens.Low, ClimateFanModeTokens.High],
        [2] = [ClimateFanModeTokens.Low, ClimateFanModeTokens.Medium, ClimateFanModeTokens.High, ClimateFanModeTokens.Auto],
        [3] = [ClimateFanModeTokens.Low, ClimateFanModeTokens.High, ClimateFanModeTokens.Auto],
        [4] = [ClimateFanModeTokens.High, ClimateFanModeTokens.Auto],
        [5] = [ClimateFanModeTokens.High],
    };

    private static readonly IReadOnlyDictionary<string, int> FanModeWireOfToken = new Dictionary<string, int>
    {
        [ClimateFanModeTokens.Low] = 1,
        [ClimateFanModeTokens.Medium] = 2,
        [ClimateFanModeTokens.High] = 3,
        [ClimateFanModeTokens.Auto] = 5,
    };

    private static readonly IReadOnlyDictionary<int, string> FanModeOfWire = new Dictionary<int, string>
    {
        [1] = ClimateFanModeTokens.Low,
        [2] = ClimateFanModeTokens.Medium,
        [3] = ClimateFanModeTokens.High,
        [4] = ClimateFanModeTokens.High,
        [5] = ClimateFanModeTokens.Auto,
    };

    public static readonly IReadOnlyList<string> RunningStateTokens =
    [
        ClimateRunningStateTokens.Idle,
        ClimateRunningStateTokens.Heat,
        ClimateRunningStateTokens.Cool,
        ClimateRunningStateTokens.Fan,
    ];

    public static bool ServesRunningState(JsonElement thermostat) => Has(thermostat, AttrRunningState);

    public static string? RunningState(JsonElement thermostat)
    {
        if (thermostat.ValueKind != JsonValueKind.Object
            || !thermostat.TryGetProperty(AttrRunningState, out var element)
            || element.ValueKind != JsonValueKind.Number
            || !element.TryGetInt32(out var relays)) return null;
        if ((relays & RunningHeat) != 0) return ClimateRunningStateTokens.Heat;
        if ((relays & RunningCool) != 0) return ClimateRunningStateTokens.Cool;
        if ((relays & RunningFan) != 0) return ClimateRunningStateTokens.Fan;
        return ClimateRunningStateTokens.Idle;
    }

    public static IReadOnlyList<(string Handle, string Token)> Presets(JsonElement thermostat)
    {
        var presets = new List<(string Handle, string Token)>();
        if (!ServesPresets(thermostat)
            || !thermostat.TryGetProperty(AttrPresets, out var list)
            || list.ValueKind != JsonValueKind.Array) return presets;
        foreach (var entry in list.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object
                || !entry.TryGetProperty(PresetHandleField, out var handle) || handle.ValueKind != JsonValueKind.String
                || !entry.TryGetProperty(PresetScenarioField, out var scenario) || !scenario.TryGetInt32(out var scenarioId)
                || !PresetTokenOfScenario.TryGetValue(scenarioId, out var token)
                || presets.Any(known => known.Token == token)) continue;
            presets.Add((handle.GetString()!, token));
        }

        return presets;
    }

    public static string? ActivePreset(JsonElement thermostat) =>
        thermostat.ValueKind == JsonValueKind.Object
        && thermostat.TryGetProperty(AttrActivePresetHandle, out var active)
        && active.ValueKind == JsonValueKind.String
            ? Presets(thermostat).Where(preset => string.Equals(preset.Handle, active.GetString(), StringComparison.OrdinalIgnoreCase))
                .Select(preset => preset.Token).FirstOrDefault()
            : null;

    public static string? PresetHandleFor(JsonElement thermostat, string token) =>
        Presets(thermostat).Where(preset => string.Equals(preset.Token, token.Trim(), StringComparison.OrdinalIgnoreCase))
            .Select(preset => preset.Handle).FirstOrDefault();

    public static IReadOnlyList<string> FanModeTokens(JsonElement fan) =>
        Has(fan, AttrFanMode) && Number(fan, AttrFanModeSequence) is { } sequence
        && FanModesOfSequence.TryGetValue(sequence, out var tokens)
            ? tokens
            : [];

    public static string? FanMode(JsonElement fan) =>
        Number(fan, AttrFanMode) is { } wire && FanModeOfWire.TryGetValue(wire, out var token) && FanModeTokens(fan).Contains(token)
            ? token
            : null;

    public static int? FanModeFor(JsonElement fan, string token) =>
        FanModeTokens(fan).Any(offered => string.Equals(offered, token.Trim(), StringComparison.OrdinalIgnoreCase))
        && FanModeWireOfToken.TryGetValue(token.Trim().ToLowerInvariant(), out var wire)
            ? wire
            : null;

    private static bool ServesPresets(JsonElement thermostat) =>
        Has(thermostat, AttrPresets) && Number(thermostat, AttrFeatureMap) is { } features && ((uint)features & FeaturePresets) != 0;

    private static bool Has(JsonElement cluster, string attribute) =>
        cluster.ValueKind == JsonValueKind.Object && cluster.TryGetProperty(attribute, out _);

    private static int? Number(JsonElement cluster, string attribute) =>
        cluster.ValueKind == JsonValueKind.Object
        && cluster.TryGetProperty(attribute, out var element)
        && element.ValueKind == JsonValueKind.Number
        && element.TryGetInt32(out var value)
            ? value
            : null;
}
