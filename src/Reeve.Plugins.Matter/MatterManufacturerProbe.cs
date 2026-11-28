using System.Globalization;
using System.Text.Json;

namespace Reeve.Plugins.Matter;

public static class MatterManufacturerProbe
{
    public const int MaxValueBytes = 4096;

    private const string AttrGeneratedCommandList = "65528";
    private const string AttrAcceptedCommandList = "65529";
    private const string AttrAttributeList = "65531";

    public static StoredManufacturerCluster? Parse(uint clusterId, string? attributeValuesJson)
    {
        if (string.IsNullOrWhiteSpace(attributeValuesJson)) return null;

        JsonDocument doc;
        try { doc = JsonDocument.Parse(attributeValuesJson); }
        catch (JsonException) { return null; }

        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;

            var observed = new List<uint>();
            var values = new Dictionary<string, JsonElement>();
            foreach (var property in doc.RootElement.EnumerateObject())
            {
                if (!uint.TryParse(property.Name, NumberStyles.None, CultureInfo.InvariantCulture, out var id))
                    continue;
                if (MatterClusterClassification.IsGlobalAttribute(id)) continue;
                observed.Add(id);
                values[property.Name] = property.Value;
            }

            var declared = ReadIdList(doc.RootElement, AttrAttributeList);
            var attributeIds = declared.Count > 0
                ? declared.Where(id => !MatterClusterClassification.IsGlobalAttribute(id)).ToArray()
                : observed.ToArray();

            if (attributeIds.Length == 0 && values.Count == 0
                && ReadIdList(doc.RootElement, AttrAcceptedCommandList).Count == 0
                && ReadIdList(doc.RootElement, AttrGeneratedCommandList).Count == 0)
            {
                return null;
            }

            return new StoredManufacturerCluster(
                clusterId,
                attributeIds,
                ReadIdList(doc.RootElement, AttrAcceptedCommandList).ToArray(),
                ReadIdList(doc.RootElement, AttrGeneratedCommandList).ToArray(),
                SerializeValues(values));
        }
    }

    private static string? SerializeValues(Dictionary<string, JsonElement> values)
    {
        if (values.Count == 0) return null;

        var json = JsonSerializer.Serialize(values, MatterPluginJson.Default.DictionaryStringJsonElement);
        return json.Length > MaxValueBytes ? null : json;
    }

    private static List<uint> ReadIdList(JsonElement root, string attributeKey)
    {
        var ids = new List<uint>();
        if (!root.TryGetProperty(attributeKey, out var element)) return ids;
        if (element.ValueKind != JsonValueKind.Array) return ids;

        foreach (var item in element.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Number && item.TryGetUInt32(out var id))
                ids.Add(id);
            else if (item.ValueKind == JsonValueKind.String
                     && uint.TryParse(item.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out var parsed))
                ids.Add(parsed);
        }
        return ids;
    }
}
