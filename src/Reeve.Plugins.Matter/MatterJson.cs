using System.Text.Json;

namespace Reeve.Plugins.Matter;

internal static class MatterJson
{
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
}
