using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using AwesomeAssertions;

namespace Reeve.Matter.Protocol.Tests;

internal static class WireFixture
{
    private static string PathOf(string file) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "wire", file + ".json");

    public static JsonObject Cases(string file) => (JsonObject)JsonNode.Parse(File.ReadAllText(PathOf(file)))!;

    public static T Read<T>(string file, string name) =>
        MatterAdapterSessionFrames.ReadPayload(Cases(file)[name]!.ToJsonString(),
            (JsonTypeInfo<T>)MatterAdapterSessionFrames.PayloadOptions.GetTypeInfo(typeof(T)))
        ?? throw new InvalidOperationException($"{file}/{name} did not deserialize into {typeof(T).Name}");

    public static string[] Strings(string file, string name) =>
        Cases(file)[name]!.AsArray().Select(n => n!.GetValue<string>()).ToArray();

    public static void AssertAdapterPayload<T>(string file, params string[] neverSent)
    {
        var cases = Cases(file);
        foreach (var (name, sent) in cases)
        {
            var kept = (JsonObject)JsonNode.Parse(JsonSerializer.Serialize(Read<T>(file, name), MatterAdapterSessionFrames.PayloadOptions))!;
            Normalize(kept);
            var expected = (JsonObject)sent!.DeepClone();
            Normalize(expected);
            JsonNode.DeepEquals(kept, expected).Should().BeTrue($"{file}/{name}: the record wrote back {kept.ToJsonString()} for {expected.ToJsonString()}");
        }

        var problems = new List<string>();
        CompareKeys(typeof(T), cases.Select(c => (JsonObject)c.Value!).ToList(), typeof(T).Name, neverSent.ToHashSet(), problems);
        problems.Should().BeEmpty($"{file}: each is declared by only one side, the record or the adapter's payload");
    }

    public static void AssertPluginPayloads<T>(string file, params (string Name, T Request)[] requests)
    {
        var cases = Cases(file);
        foreach (var (name, request) in requests)
        {
            var written = JsonSerializer.Serialize(request, MatterAdapterSessionFrames.PayloadOptions);
            JsonNode.DeepEquals(JsonNode.Parse(written), cases[name]).Should().BeTrue($"{file}/{name}: the record writes {written}");
        }

        var problems = new List<string>();
        CompareKeys(typeof(T), requests.Select(r => (JsonObject)cases[r.Name]!).ToList(), typeof(T).Name, new HashSet<string>(), problems);
        problems.Should().BeEmpty($"{file}: each is declared by only one side, the record or the cases");
    }

    public static void CompareKeys(Type type, IReadOnlyList<JsonObject> sent, string path, ISet<string> neverSent, List<string> problems)
    {
        var properties = MatterAdapterSessionFrames.PayloadOptions.GetTypeInfo(type).Properties;
        foreach (var property in properties)
        {
            if (neverSent.Contains(property.Name)) continue;
            var values = sent.Select(o => o.TryGetPropertyValue(property.Name, out var v) ? v : null).Where(v => v is not null).ToList();
            if (values.Count == 0)
            {
                problems.Add($"{path}.{property.Name}");
                continue;
            }

            var nested = Unwrap(property.PropertyType);
            if (nested.Namespace != type.Namespace) continue;
            var objects = values.SelectMany(v => v switch
            {
                JsonObject o => [o],
                JsonArray a => a.OfType<JsonObject>().ToArray(),
                _ => Array.Empty<JsonObject>(),
            }).ToList();
            if (objects.Count > 0) CompareKeys(nested, objects, $"{path}.{property.Name}", neverSent, problems);
        }

        foreach (var key in sent.SelectMany(o => o.Select(kv => kv.Key)).Distinct().Where(k => !properties.Any(p => p.Name == k)))
            problems.Add($"{path}.{key} (sent, not declared)");
    }

    private static Type Unwrap(Type type) =>
        type.IsGenericType ? type.GetGenericArguments()[0] : Nullable.GetUnderlyingType(type) ?? type;

    private static void Normalize(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject o:
                foreach (var key in o.Select(kv => kv.Key).ToList())
                {
                    if (key == "timestamp" && o[key] is JsonValue v && v.TryGetValue<string>(out var text))
                        o[key] = DateTimeOffset.Parse(text).UtcDateTime.ToString("O");
                    else
                        Normalize(o[key]);
                }
                break;
            case JsonArray a:
                foreach (var item in a) Normalize(item);
                break;
        }
    }
}
