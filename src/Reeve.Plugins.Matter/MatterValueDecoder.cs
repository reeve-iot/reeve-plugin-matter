using System.Globalization;
using System.Text.Json;

namespace Reeve.Plugins.Matter;

internal sealed record MatterDisplayRow(string Name, string Value, string Raw, bool DeviceText = false);

internal static class MatterValueDecoder
{
    public const int MaxListItems = 10;

    public const int MaxTextLength = 200;

    private static readonly DateTime MatterEpoch = new(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    public static MatterDisplayRow? Decode(uint clusterId, uint attributeId, string valueJson) =>
        Decode(MatterModelTable.Shared, clusterId, attributeId, valueJson);

    public static MatterDisplayRow? Decode(MatterModelTable table, uint clusterId, uint attributeId, string valueJson)
    {
        var attribute = table.Attribute(clusterId, attributeId);
        if (attribute is null || string.IsNullOrWhiteSpace(valueJson)) return null;

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(valueJson);
        }
        catch (JsonException)
        {
            return null;
        }

        using (document)
        {
            var root = document.RootElement;
            var name = MatterNames.Humanize(attribute.Name);
            var raw = Truncate(root.GetRawText());

            if (root.ValueKind == JsonValueKind.Null) return new MatterDisplayRow(name, "unknown", raw);

            if (!attribute.IsList)
            {
                var single = DecodeScalar(table, clusterId, attribute, root);
                return single is null ? null : new MatterDisplayRow(name, single, raw, attribute.Kind == MatterValueKind.Text);
            }

            return DecodeList(table, clusterId, attribute, root, name, raw);
        }
    }

    private static MatterDisplayRow? DecodeList(
        MatterModelTable table, uint clusterId, MatterTableAttribute attribute, JsonElement root, string name, string raw)
    {
        if (root.ValueKind != JsonValueKind.Array) return null;

        var shown = new List<string>();
        var count = 0;
        foreach (var item in root.EnumerateArray())
        {
            var text = item.ValueKind == JsonValueKind.Null ? "unknown" : DecodeScalar(table, clusterId, attribute, item);
            if (text is null) return null;
            if (count++ < MaxListItems) shown.Add(text);
        }

        var value = count == 0 ? "none" : string.Join(", ", shown);
        if (count > MaxListItems) value += $", +{count - MaxListItems} more";
        return new MatterDisplayRow(name, value, raw, attribute.Kind == MatterValueKind.Text && count > 0);
    }

    public static bool IsShown(uint clusterId, uint attributeId) =>
        MatterModelTable.Shared.Attribute(clusterId, attributeId) is not null;

    public static string? ClusterDisplayName(uint clusterId) =>
        MatterModelTable.Shared.ClusterName(clusterId) is { } name ? MatterNames.Humanize(name) : null;

    public static string? DeviceTypeDisplayName(uint deviceTypeId) =>
        MatterModelTable.Shared.DeviceTypeName(deviceTypeId) is { } name ? MatterNames.Humanize(name) : null;

    private static string? DecodeScalar(MatterModelTable table, uint clusterId, MatterTableAttribute attribute, JsonElement value)
    {
        switch (attribute.Kind)
        {
            case MatterValueKind.Bool:
                return value.ValueKind switch
                {
                    JsonValueKind.True => "yes",
                    JsonValueKind.False => "no",
                    _ => null,
                };

            case MatterValueKind.Text:
                return value.ValueKind == JsonValueKind.String ? Truncate(value.GetString()!) : null;

            case MatterValueKind.Number:
                return value.ValueKind == JsonValueKind.Number ? DecodeNumber(value, attribute) : null;

            case MatterValueKind.Enum:
                return DecodeEnum(table, attribute, value);

            case MatterValueKind.Bitmap:
                return DecodeBitmap(table, attribute, value);

            case MatterValueKind.FeatureMap:
                return DecodeFeatureMap(table, clusterId, value);

            default:
                return null;
        }
    }

    private static string? DecodeEnum(MatterModelTable table, MatterTableAttribute attribute, JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt64(out var enumValue) || enumValue < 0) return null;
        return (attribute.Ref is null ? null : table.EnumName(attribute.Ref, enumValue)) is { } enumName
            ? MatterNames.Humanize(enumName)
            : $"Unknown ({enumValue.ToString(CultureInfo.InvariantCulture)})";
    }

    private static string? DecodeBitmap(MatterModelTable table, MatterTableAttribute attribute, JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetUInt64(out var bitmap)) return null;
        return NamedBits(
            bitmap,
            (attribute.Ref is null ? [] : table.Bits(attribute.Ref)).Select(b => (b.Low, b.High, MatterNames.Humanize(b.Name))));
    }

    private static string? DecodeFeatureMap(MatterModelTable table, uint clusterId, JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetUInt64(out var features)) return null;
        return NamedBits(
            features,
            Enumerable.Range(0, 64)
                .Select(bit => (Bit: bit, Name: table.FeatureName(clusterId, bit)))
                .Where(f => f.Name is not null)
                .Select(f => (f.Bit, f.Bit, MatterNames.Humanize(f.Name!))));
    }

    private static string? DecodeNumber(JsonElement value, MatterTableAttribute attribute)
    {
        switch (attribute.Format)
        {
            case "duration-s":
                return value.TryGetUInt64(out var seconds) ? Duration(seconds) : null;
            case "epoch-s":
                return value.TryGetUInt64(out var epochSeconds) ? Epoch(epochSeconds, 10_000_000L, value) : null;
            case "epoch-us":
                return value.TryGetUInt64(out var epochMicros) ? Epoch(epochMicros, 10L, value) : null;
            case "lux-log":
                return value.TryGetUInt64(out var encoded) ? Lux(encoded) : null;
        }

        var number = Plain(value, attribute.Divisor);
        return attribute.Unit is null ? number : $"{number} {attribute.Unit}";
    }

    private static string Plain(JsonElement value, int divisor)
    {
        if (decimal.TryParse(value.GetRawText(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
        {
            if (divisor != 1) number /= divisor;
            return Math.Round(number, 6, MidpointRounding.AwayFromZero).ToString("0.######", CultureInfo.InvariantCulture);
        }

        return (value.GetDouble() / divisor).ToString("R", CultureInfo.InvariantCulture);
    }

    private static string Epoch(ulong count, long ticksPer, JsonElement fallback)
    {
        try
        {
            var ticks = checked((long)count * ticksPer);
            return MatterEpoch.AddTicks(ticks).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " UTC";
        }
        catch (Exception ex) when (ex is OverflowException or ArgumentOutOfRangeException)
        {
            return Plain(fallback, 1);
        }
    }

    private static string Duration(ulong total)
    {
        var parts = new List<string>();
        var days = total / 86_400;
        var hours = total % 86_400 / 3_600;
        var minutes = total % 3_600 / 60;
        var seconds = total % 60;
        if (days > 0) parts.Add($"{days} d");
        if (hours > 0) parts.Add($"{hours} h");
        if (minutes > 0) parts.Add($"{minutes} min");
        if (seconds > 0 || parts.Count == 0) parts.Add($"{seconds} s");
        return string.Join(" ", parts);
    }

    private static string Lux(ulong encoded)
    {
        if (encoded == 0) return "too low to measure";
        var lux = Math.Pow(10, (encoded - 1) / 10000.0);
        var places = lux < 10 ? 2 : lux < 100 ? 1 : 0;
        return Math.Round(lux, places, MidpointRounding.AwayFromZero).ToString("0.##", CultureInfo.InvariantCulture) + " lx";
    }

    private static string NamedBits(ulong value, IEnumerable<(int Low, int High, string Name)> bits)
    {
        if (value == 0) return "none";

        var parts = new List<(int Position, string Text)>();
        var covered = 0UL;
        foreach (var (low, high, name) in bits)
        {
            var width = high - low + 1;
            var mask = (width >= 64 ? ulong.MaxValue : (1UL << width) - 1) << low;
            covered |= mask;
            var field = (value & mask) >> low;
            if (field == 0) continue;
            parts.Add((low, width == 1 ? name : $"{name} {field.ToString(CultureInfo.InvariantCulture)}"));
        }

        for (var bit = 0; bit < 64; bit++)
            if ((value & ~covered & (1UL << bit)) != 0)
                parts.Add((bit, $"bit {bit.ToString(CultureInfo.InvariantCulture)}"));

        return string.Join(", ", parts.OrderBy(p => p.Position).Select(p => p.Text));
    }

    private static string Truncate(string text)
    {
        if (text.Length <= MaxTextLength) return text;
        var cut = char.IsHighSurrogate(text[MaxTextLength - 1]) ? MaxTextLength - 1 : MaxTextLength;
        return text[..cut] + "…";
    }
}
