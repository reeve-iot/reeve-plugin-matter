using System.Text.Json;

namespace Reeve.Plugins.Matter;

internal static class MatterApplianceChannelLabels
{
    private const int PositionNamespace = 0x08;
    private const int RefrigeratorNamespace = 0x41;

    private static readonly string[] PositionTags = ["Left", "Right", "Top", "Bottom", "Middle", "Row", "Column"];
    private static readonly string[] RefrigeratorTags = ["Refrigerator", "Freezer"];

    public static string? TagLabel(string? descriptorJson)
    {
        var root = MatterJson.Root(descriptorJson);
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("4", out var tags) || tags.ValueKind != JsonValueKind.Array)
            return null;
        var objects = tags.EnumerateArray().Where(t => t.ValueKind == JsonValueKind.Object).ToList();
        foreach (var tag in objects)
        {
            var label = tag.TryGetProperty("3", out var byId) ? byId : tag.TryGetProperty("label", out var byName) ? byName : default;
            if (label.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(label.GetString()))
                return label.GetString()!.Trim();
        }

        var names = objects.Select(SemanticName).OfType<string>().ToList();
        return names.Count == 0 ? null : string.Join(' ', names);
    }

    private static string? SemanticName(JsonElement tag)
    {
        if (tag.TryGetProperty("0", out var manufacturer) && manufacturer.ValueKind != JsonValueKind.Null) return null;
        if (!tag.TryGetProperty("1", out var ns) || ns.ValueKind != JsonValueKind.Number || !ns.TryGetInt32(out var space)
            || !tag.TryGetProperty("2", out var id) || id.ValueKind != JsonValueKind.Number || !id.TryGetInt32(out var index))
            return null;
        var names = space switch { PositionNamespace => PositionTags, RefrigeratorNamespace => RefrigeratorTags, _ => null };
        return names is not null && index >= 0 && index < names.Length ? names[index] : null;
    }
}
