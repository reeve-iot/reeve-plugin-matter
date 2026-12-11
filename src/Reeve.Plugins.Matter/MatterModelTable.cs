using System.Text.Json;

namespace Reeve.Plugins.Matter;

internal enum MatterValueKind
{
    Bool,
    Number,
    Enum,
    Bitmap,
    Text,
    FeatureMap,
}

internal sealed record MatterTableAttribute(
    string Name,
    MatterValueKind Kind,
    bool IsList,
    string? Ref,
    string? Unit,
    int Divisor,
    string? Format);

internal sealed record MatterTableBit(int Low, int High, string Name);

internal sealed class MatterModelTable
{
    private const string ResourceName = "matter-model.json";

    private static readonly Lazy<MatterModelTable> Embedded = new(LoadEmbedded, LazyThreadSafetyMode.ExecutionAndPublication);

    private readonly Dictionary<uint, ClusterEntry> _clusters = new();
    private readonly Dictionary<uint, string> _devices = new();
    private readonly Dictionary<string, Dictionary<long, string>> _enums = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IReadOnlyList<MatterTableBit>> _bitmaps = new(StringComparer.Ordinal);

    private sealed record ClusterEntry(
        string Name,
        Dictionary<int, string> Features,
        Dictionary<uint, MatterTableAttribute> Attributes);

    public static MatterModelTable Shared => Embedded.Value;

    public static MatterModelTable Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var table = new MatterModelTable();

        foreach (var device in root.GetProperty("devices").EnumerateObject())
            table._devices[uint.Parse(device.Name)] = device.Value.GetString()!;

        foreach (var set in root.GetProperty("enums").EnumerateObject())
            table._enums[set.Name] = ReadEnum(set.Value);

        foreach (var set in root.GetProperty("bitmaps").EnumerateObject())
            table._bitmaps[set.Name] = ReadBits(set.Value);

        foreach (var cluster in root.GetProperty("clusters").EnumerateObject())
            table._clusters[uint.Parse(cluster.Name)] = ReadCluster(cluster.Value);

        return table;
    }

    private static Dictionary<long, string> ReadEnum(JsonElement set)
    {
        var values = new Dictionary<long, string>();
        foreach (var value in set.EnumerateObject())
            values[long.Parse(value.Name)] = value.Value.GetString()!;
        return values;
    }

    private static List<MatterTableBit> ReadBits(JsonElement set)
    {
        var bits = new List<MatterTableBit>();
        foreach (var bit in set.EnumerateArray())
        {
            var low = bit.GetProperty("bit").GetInt32();
            var high = bit.TryGetProperty("to", out var to) ? to.GetInt32() : low;
            bits.Add(new MatterTableBit(low, high, bit.GetProperty("name").GetString()!));
        }
        return bits;
    }

    private static ClusterEntry ReadCluster(JsonElement cluster)
    {
        var features = new Dictionary<int, string>();
        if (cluster.TryGetProperty("features", out var featureNames))
            foreach (var feature in featureNames.EnumerateObject())
                features[int.Parse(feature.Name)] = feature.Value.GetString()!;

        var attributes = new Dictionary<uint, MatterTableAttribute>();
        foreach (var attribute in cluster.GetProperty("attributes").EnumerateObject())
            attributes[uint.Parse(attribute.Name)] = ReadAttribute(attribute.Value);

        return new ClusterEntry(cluster.GetProperty("name").GetString()!, features, attributes);
    }

    private static MatterTableAttribute ReadAttribute(JsonElement element)
    {
        string? Text(string name) => element.TryGetProperty(name, out var value) ? value.GetString() : null;

        var kind = element.GetProperty("kind").GetString() switch
        {
            "bool" => MatterValueKind.Bool,
            "number" => MatterValueKind.Number,
            "enum" => MatterValueKind.Enum,
            "bitmap" => MatterValueKind.Bitmap,
            "text" => MatterValueKind.Text,
            "featureMap" => MatterValueKind.FeatureMap,
            var other => throw new InvalidOperationException($"Unknown attribute kind '{other}' in the Matter model table."),
        };
        return new MatterTableAttribute(
            element.GetProperty("name").GetString()!,
            kind,
            element.TryGetProperty("list", out var list) && list.GetBoolean(),
            Text("ref"),
            Text("unit"),
            element.TryGetProperty("div", out var div) ? div.GetInt32() : 1,
            Text("format"));
    }

    private static MatterModelTable LoadEmbedded()
    {
        using var stream = typeof(MatterModelTable).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"The embedded resource '{ResourceName}' is missing from the Matter plugin.");
        using var reader = new StreamReader(stream);
        return Parse(reader.ReadToEnd());
    }

    public string? ClusterName(uint clusterId) => _clusters.TryGetValue(clusterId, out var cluster) ? cluster.Name : null;

    public string? DeviceTypeName(uint deviceTypeId) => _devices.GetValueOrDefault(deviceTypeId);

    public MatterTableAttribute? Attribute(uint clusterId, uint attributeId) =>
        _clusters.TryGetValue(clusterId, out var cluster) && cluster.Attributes.TryGetValue(attributeId, out var attribute)
            ? attribute
            : null;

    public string? EnumName(string reference, long value) =>
        _enums.TryGetValue(reference, out var values) && values.TryGetValue(value, out var name) ? name : null;

    public IReadOnlyList<MatterTableBit> Bits(string reference) =>
        _bitmaps.TryGetValue(reference, out var bits) ? bits : [];

    public string? FeatureName(uint clusterId, int bit) =>
        _clusters.TryGetValue(clusterId, out var cluster) && cluster.Features.TryGetValue(bit, out var name) ? name : null;
}
