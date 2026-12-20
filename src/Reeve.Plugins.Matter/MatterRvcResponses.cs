using System.Text.Json;

namespace Reeve.Plugins.Matter;

public static class MatterRvcResponses
{
    private static readonly Dictionary<int, string> ModeChangeStatusNames = new()
    {
        [1] = "UnsupportedMode", [2] = "GenericFailure", [3] = "InvalidInMode",
        [65] = "Stuck", [66] = "DustBinMissing", [67] = "DustBinFull", [68] = "WaterTankEmpty",
        [69] = "WaterTankMissing", [70] = "WaterTankLidOpen", [71] = "MopCleaningPadMissing",
        [72] = "BatteryLow",
        [64] = "CleaningInProgress",
    };

    private static readonly Dictionary<int, string> ErrorStateNames = new()
    {
        [1] = "UnableToStartOrResume", [2] = "UnableToCompleteOperation", [3] = "CommandInvalidInState",
        [64] = "FailedToFindChargingDock", [65] = "Stuck", [66] = "DustBinMissing", [67] = "DustBinFull",
        [68] = "WaterTankEmpty", [69] = "WaterTankMissing", [70] = "WaterTankLidOpen",
        [71] = "MopCleaningPadMissing", [72] = "LowBattery", [73] = "CannotReachTargetArea",
        [74] = "DirtyWaterTankFull", [75] = "DirtyWaterTankMissing", [76] = "WheelsJammed",
        [77] = "BrushJammed", [78] = "NavigationSensorObscured",
    };

    private static readonly Dictionary<int, string> BaseModeChangeStatusNames = new()
    {
        [1] = "UnsupportedMode", [2] = "GenericFailure", [3] = "InvalidInMode",
    };

    private static readonly Dictionary<int, string> BaseErrorStateNames = new()
    {
        [1] = "UnableToStartOrResume", [2] = "UnableToCompleteOperation", [3] = "CommandInvalidInState",
    };

    public static string? ReadModeChangeFailure(string? responseJson) =>
        Describe(Field(responseJson, "0"), responseJson, "1", ModeChangeStatusNames, "status");

    public static string? ReadOperationalFailure(string? responseJson) =>
        ReadOperationalFailure(responseJson, ErrorStateNames);

    internal static string? ReadBaseModeChangeFailure(string? responseJson) =>
        Describe(Field(responseJson, "0"), responseJson, "1", BaseModeChangeStatusNames, "status");

    internal static string? ReadBaseOperationalFailure(string? responseJson) =>
        ReadOperationalFailure(responseJson, BaseErrorStateNames);

    private static string? ReadOperationalFailure(string? responseJson, Dictionary<int, string> names)
    {
        var state = Field(responseJson, "0");
        if (state is not { ValueKind: JsonValueKind.Object } wrapper) return null;

        wrapper.TryGetProperty("0", out var id);
        var label = wrapper.TryGetProperty("1", out var labelled) &&
                    labelled is { ValueKind: JsonValueKind.String, } ? labelled
            : wrapper.TryGetProperty("2", out var detailed) ? detailed : default;
        return Describe(id, label, names, "error");
    }

    public static bool IsAlreadyInThatState(string? responseJson)
    {
        if (Field(responseJson, "0") is not { ValueKind: JsonValueKind.Object } wrapper) return false;
        return wrapper.TryGetProperty("0", out var id) &&
               id.ValueKind == JsonValueKind.Number && id.TryGetInt32(out var value) && value == 3;
    }

    private static string? Describe(
        JsonElement? code, string? json, string labelKey, Dictionary<int, string> names, string unknownWord)
        => Describe(code, Field(json, labelKey), names, unknownWord);

    private static string? Describe(
        JsonElement? code, JsonElement? label, Dictionary<int, string> names, string unknownWord)
    {
        if (code is not { ValueKind: JsonValueKind.Number } number || !number.TryGetInt32(out var value))
        {
            return null;
        }

        if (value == 0) return null;

        var name = names.GetValueOrDefault(value, $"{unknownWord} {value}");
        return label is { ValueKind: JsonValueKind.String } text && text.GetString() is { Length: > 0 } detail
            ? $"{name}: {detail}"
            : name;
    }

    private static JsonElement? Field(string? json, string key)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;

        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object) return null;
            return document.RootElement.TryGetProperty(key, out var field) ? field.Clone() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
