using System.Globalization;
using System.Text.Json;
using Reeve.Contracts.Devices.Canonical;

namespace Reeve.Plugins.Matter;

public static class MatterDeviceModes
{
    private const string AttrSupportedModes = "0";
    private const string FieldLabel = "0";
    private const string FieldMode = "1";
    private const string FieldTags = "2";
    private const string TagFieldMfgCode = "0";
    private const string TagFieldValue = "1";

    private static readonly Dictionary<int, string> StandardTagMeaning = new Dictionary<int, string>
    {
        [0x0000] = VacuumCleanModeSemanticTokens.Auto,
        [0x0001] = VacuumCleanModeSemanticTokens.Quick,
        [0x0002] = VacuumCleanModeSemanticTokens.Quiet,
        [0x0003] = VacuumCleanModeSemanticTokens.LowNoise,
        [0x0004] = VacuumCleanModeSemanticTokens.LowEnergy,
        [0x0005] = VacuumCleanModeSemanticTokens.Vacation,
        [0x0006] = VacuumCleanModeSemanticTokens.Min,
        [0x0007] = VacuumCleanModeSemanticTokens.Max,
        [0x0008] = VacuumCleanModeSemanticTokens.Night,
        [0x0009] = VacuumCleanModeSemanticTokens.Day,
        [0x4000] = VacuumCleanModeSemanticTokens.DeepClean,
        [0x4001] = VacuumCleanModeSemanticTokens.Vacuum,
        [0x4002] = VacuumCleanModeSemanticTokens.Mop,
        [0x4003] = VacuumCleanModeSemanticTokens.VacuumThenMop,
    };

    public static IReadOnlyList<CapabilityOption> Read(string? clusterJson) => Read(clusterJson, withMeaning: true);

    public static IReadOnlyList<CapabilityOption> ReadLabels(string? clusterJson) => Read(clusterJson, withMeaning: false);

    private static IReadOnlyList<CapabilityOption> Read(string? clusterJson, bool withMeaning)
    {
        if (string.IsNullOrEmpty(clusterJson)) return [];
        try
        {
            using var doc = JsonDocument.Parse(clusterJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return [];
            if (!doc.RootElement.TryGetProperty(AttrSupportedModes, out var list) || list.ValueKind != JsonValueKind.Array) return [];

            var options = new List<CapabilityOption>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in list.EnumerateArray())
            {
                var option = ReadOption(entry, withMeaning, seen);
                if (option is not null) options.Add(option);
            }
            return options;
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static CapabilityOption? ReadOption(JsonElement entry, bool withMeaning, HashSet<string> seen)
    {
        if (entry.ValueKind != JsonValueKind.Object) return null;
        if (!entry.TryGetProperty(FieldLabel, out var label) || label.ValueKind != JsonValueKind.String) return null;
        var token = label.GetString();
        if (string.IsNullOrWhiteSpace(token) || !seen.Add(token)) return null;

        return new CapabilityOption(token, ModeNumber(entry), withMeaning ? Meaning(entry) : null);
    }

    private static string? ModeNumber(JsonElement entry) =>
        entry.TryGetProperty(FieldMode, out var mode) && mode.ValueKind == JsonValueKind.Number && mode.TryGetByte(out var value)
            ? value.ToString(CultureInfo.InvariantCulture)
            : null;

    private static List<string>? Meaning(JsonElement entry)
    {
        if (!entry.TryGetProperty(FieldTags, out var tags) || tags.ValueKind != JsonValueKind.Array) return null;

        var meaning = new List<string>();
        foreach (var tag in tags.EnumerateArray())
        {
            if (!TryStandardTagCode(tag, out var code)) continue;
            if (StandardTagMeaning.TryGetValue(code, out var token) && !meaning.Contains(token)) meaning.Add(token);
        }
        return meaning.Count > 0 ? meaning : null;
    }

    private static bool TryStandardTagCode(JsonElement tag, out int code)
    {
        code = 0;
        return tag.ValueKind == JsonValueKind.Object
            && !(tag.TryGetProperty(TagFieldMfgCode, out var mfg) && mfg.ValueKind != JsonValueKind.Null)
            && tag.TryGetProperty(TagFieldValue, out var value)
            && value.ValueKind == JsonValueKind.Number
            && value.TryGetInt32(out code);
    }
}
