using System.Text.Json.Nodes;
using Reeve.Plugins.Matter;

namespace Reeve.Plugins.Matter.Tests;

internal sealed record ChipCapture(string App, string Role)
{
    private const string RootNode = "root-node";
    private const ushort RootEndpoint = 0;
    private const uint BasicInformation = 0x0028;
    private const string VendorId = "2";
    private const string ProductId = "4";
    private const string PartsList = "3";

    public override string ToString() => $"{App}/{Role}";

    public static IEnumerable<ChipCapture> All() =>
        Directory.EnumerateFiles(Path.Combine(AppContext.BaseDirectory, "Fixtures", "chip"), "*.json")
            .OrderBy(file => file, StringComparer.Ordinal)
            .SelectMany(file =>
            {
                var app = Path.GetFileNameWithoutExtension(file);
                return Load(app).AsObject()
                    .Select(role => role.Key)
                    .Where(role => role != RootNode)
                    .Select(role => new ChipCapture(app, role));
            });

    public JsonObject Reads => Load(App)[Role]!["reads"]!.AsObject();

    public JsonObject RootReads => Load(App)[RootNode]!["reads"]!.AsObject();

    public JsonObject AllReads()
    {
        var reads = Reads;
        foreach (var (path, values) in RootReads) reads[path] = values!.DeepClone();
        return reads;
    }

    public IReadOnlyList<ushort> Endpoints =>
        Reads.Select(entry => ushort.Parse(entry.Key.Split('/')[0])).Distinct().Order().ToArray();

    public StoredNode LoadInto(MatterStateHarness harness, ulong nodeId)
    {
        foreach (var (path, values) in RootReads)
        {
            var (endpoint, cluster) = Split(path);
            var json = values!.AsObject().DeepClone().AsObject();
            if (cluster == MatterClusterMapper.ClusterDescriptor)
            {
                json[PartsList] = new JsonArray(Endpoints.Select(e => (JsonNode)JsonValue.Create(e)!).ToArray());
            }

            harness.Adapter.SetClusterForEndpoint(endpoint, cluster, json.ToJsonString());
        }

        foreach (var (path, values) in Reads)
        {
            var (endpoint, cluster) = Split(path);
            harness.Adapter.SetClusterForEndpoint(endpoint, cluster, values!.ToJsonString());
        }

        var basic = RootReads[$"{RootEndpoint}/{BasicInformation}"]!;
        return new StoredNode(Guid.NewGuid(), nodeId, basic[VendorId]!.GetValue<ushort>(), basic[ProductId]!.GetValue<ushort>(),
            0u, null, DateTimeOffset.UtcNow, UniqueId: null, Label: null);
    }

    private static (ushort Endpoint, uint Cluster) Split(string path)
    {
        var parts = path.Split('/');
        return (ushort.Parse(parts[0]), uint.Parse(parts[1]));
    }

    private static JsonNode Load(string app) =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "chip", app + ".json")))!;
}
