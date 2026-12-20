using System.Text.Json;

namespace Reeve.Plugins.Matter;

internal static class MatterFanMembers
{
    public const string AttrRockSupport = "7";
    public const string AttrRockSetting = "8";
    public const string AttrWindSupport = "9";
    public const string AttrWindSetting = "10";
    public const uint RockSettingAttributeId = 8;
    public const uint WindSettingAttributeId = 10;

    private const int RockBits = 0b111;

    private static readonly (int Bit, string Token)[] WindBits = [(0b01, "sleep_wind"), (0b10, "natural_wind")];

    public static JsonElement Root(string? clusterJson)
    {
        if (string.IsNullOrEmpty(clusterJson)) return default;
        try
        {
            using var doc = JsonDocument.Parse(clusterJson);
            return doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            return default;
        }
    }

    public static bool ServesRocking(JsonElement fan) => RockSupport(fan) != 0;

    public static IReadOnlyList<string> WindTokens(JsonElement fan)
    {
        var support = Bitmap(fan, AttrWindSupport);
        return WindBits.Where(wind => (support & wind.Bit) != 0).Select(wind => wind.Token).ToList();
    }

    public static bool? Oscillating(JsonElement fan) =>
        ServesRocking(fan) && Bitmap(fan, AttrRockSetting, out var setting)
            ? (setting & RockSupport(fan)) != 0
            : null;

    public static string? WindPreset(JsonElement fan)
    {
        var support = Bitmap(fan, AttrWindSupport);
        if (support == 0 || !Bitmap(fan, AttrWindSetting, out var setting)) return null;
        var active = WindBits.Where(wind => (support & setting & wind.Bit) != 0).ToList();
        return active.Count == 1 ? active[0].Token : null;
    }

    public static int? RockSettingFor(JsonElement fan, bool oscillating) =>
        ServesRocking(fan) ? (oscillating ? RockSupport(fan) : 0) : null;

    public static int? WindSettingFor(JsonElement fan, string token)
    {
        var support = Bitmap(fan, AttrWindSupport);
        foreach (var wind in WindBits)
        {
            if ((support & wind.Bit) != 0 && string.Equals(wind.Token, token.Trim(), StringComparison.OrdinalIgnoreCase))
                return wind.Bit;
        }

        return null;
    }

    private static int RockSupport(JsonElement fan) => Bitmap(fan, AttrRockSupport) & RockBits;

    private static int Bitmap(JsonElement cluster, string attribute) => Bitmap(cluster, attribute, out var value) ? value : 0;

    private static bool Bitmap(JsonElement cluster, string attribute, out int value)
    {
        value = 0;
        return cluster.ValueKind == JsonValueKind.Object
            && cluster.TryGetProperty(attribute, out var element)
            && element.ValueKind == JsonValueKind.Number
            && element.TryGetInt32(out value);
    }
}
