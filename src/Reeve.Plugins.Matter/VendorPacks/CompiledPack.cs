using System.Text.Json;
using Reeve.Matter.Protocol;

namespace Reeve.Plugins.Matter.VendorPacks;

public sealed record CompiledPack(
    string Url, string Name, string Version, string Hash, string SchemaHash, ushort VendorId,
    IReadOnlyList<VendorSchemaCluster> Clusters,
    IReadOnlyList<CompiledBinding> Bindings,
    CompiledProfiles? Profiles,
    IReadOnlyList<VendorPackIssue> Issues);

public sealed record VendorPackCompileResult(CompiledPack? Pack, IReadOnlyList<VendorPackIssue> Issues);

public sealed record CompiledField(uint Id, VendorSchemaType Type, JsonElement? Constant);

public sealed record CompiledBinding(
    string Canonical, CanonicalSlot Slot, uint ClusterId, string ClusterName, uint CommandId, string CommandName,
    IReadOnlyList<CompiledField> Fields, string? Table, CompiledScale? Scale, uint? StateAttributeId,
    CompiledClear? Clear);

public sealed record CompiledClear(
    uint CommandId, string CommandName, IReadOnlyList<CompiledField> Fields, IReadOnlyList<long> States);

public sealed record CompiledProfiles(
    uint SelectorClusterId, uint SelectorAttributeId, IReadOnlyDictionary<string, CompiledProfile> Entries);

public sealed record CompiledProfile(string Key, string Name, IReadOnlyDictionary<string, CompiledTable> Tables);

public sealed class CompiledTable
{
    private readonly Dictionary<string, long> send = new(StringComparer.Ordinal);
    private readonly Dictionary<long, string> read = [];

    public CompiledTable(IReadOnlyList<KeyValuePair<string, long[]>> entries)
    {
        Tokens = entries.Select(e => e.Key).ToArray();
        foreach (var (token, values) in entries)
        {
            if (values.Length > 0) send.TryAdd(token, values[0]);
            foreach (var value in values) read.TryAdd(value, token);
        }
    }

    public IReadOnlyList<string> Tokens { get; }

    public bool IsEmpty => Tokens.Count == 0;

    public long? Send(string token) => send.TryGetValue(token, out var value) ? value : null;

    public string? TokenFor(long value) => read.GetValueOrDefault(value);
}

public sealed record CompiledScale
{
    private CompiledScale(double canonicalMin, double canonicalMax, double deviceMin, double deviceMax)
    {
        CanonicalMin = canonicalMin;
        CanonicalMax = canonicalMax;
        DeviceMin = deviceMin;
        DeviceMax = deviceMax;
    }

    public double CanonicalMin { get; }
    public double CanonicalMax { get; }
    public double DeviceMin { get; }
    public double DeviceMax { get; }

    public static CompiledScale? TryCreate(double canonicalMin, double canonicalMax, double deviceMin, double deviceMax) =>
        canonicalMin < canonicalMax && deviceMin != deviceMax
            && double.IsFinite(canonicalMax - canonicalMin) && double.IsFinite(deviceMax - deviceMin)
            && Math.Abs(deviceMin) <= VendorPackManifestReader.MaxSafeInteger
            && Math.Abs(deviceMax) <= VendorPackManifestReader.MaxSafeInteger
            ? new CompiledScale(canonicalMin, canonicalMax, deviceMin, deviceMax)
            : null;

    public long ToDevice(double canonical) =>
        (long)Math.Round(Lerp(DeviceMin, DeviceMax, Fraction(canonical, CanonicalMin, CanonicalMax)),
            MidpointRounding.AwayFromZero);

    public double ToCanonical(double device) =>
        Math.Round(Lerp(CanonicalMin, CanonicalMax, Fraction(device, DeviceMin, DeviceMax)),
            MidpointRounding.AwayFromZero);

    private static double Fraction(double value, double from, double to)
    {
        var t = (value - from) / (to - from);
        return double.IsNaN(t) ? 0 : Math.Clamp(t, 0, 1);
    }

    private static double Lerp(double from, double to, double t) => from * (1 - t) + to * t;
}
